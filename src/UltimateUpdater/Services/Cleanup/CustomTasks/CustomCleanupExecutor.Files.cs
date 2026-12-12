using System.Buffers;
using System.IO;
using System.IO.Compression;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;
using UltimateUpdater.Services.Elevation;
using UltimateUpdater.Services.Install;
using UltimateUpdater.Services.Uninstall;
using static UltimateUpdater.Services.Cleanup.CleanupNative;

namespace UltimateUpdater.Services.Cleanup.CustomTasks;

public sealed partial class CustomCleanupExecutor
{
    private const uint DeleteAccess = 0x00010000;
    private const uint ReadAttributes = 0x80;
    private const uint WriteAttributes = 0x100;
    private const uint ReadData = 0x01;
    private const uint GenericWrite = 0x40000000;
    private const uint ShareRead = 0x01;
    private const uint CreateNew = 1;
    private const uint OpenExisting = 3;
    private const uint OpenReparsePoint = 0x00200000;

    /// <summary>Test seam: wraps the stream a copy or archive is written to, so a failing disk can be simulated.</summary>
    internal static readonly AsyncLocal<Func<Stream, Stream>?> OutputWrapperForTest = new();

    /// <summary>Writes and publishes the copy. The caller keeps the returned output open until the source delete is
    /// settled and takes the published copy back through it when the source stays.</summary>
    private static PendingOutput WriteAndPublishFile(CustomCleanupTask task, ListedFile file, PinnedFile source,
        MoveTarget destination, DateTime now, CancellationToken ct)
    {
        var zip = task.Zip == CustomTaskZipMode.PerFile;
        var name = zip
            ? CustomCleanupNamePattern.Render(task.NamePattern, file.Name, now, task.Name, zip: true, wholeTask: false)
            : file.Name;

        var output = PendingOutput.Create(destination, name, zip, ct);
        try
        {
            if (zip)
            {
                var archive = new ZipArchive(output.Stream, ZipArchiveMode.Create, leaveOpen: true);
                try
                {
                    WriteEntry(archive, file.Name, task.CompressionLevel, source, ct);
                }
                catch
                {
                    DisposeQuietly(archive);
                    throw;
                }
                archive.Dispose();
            }
            else
            {
                source.CopyTo(output.Stream, ct);
                if (output.Stream.Length != source.Length)
                    throw new IOException("The copy length does not match the source.");
            }

            output.Publish(ct);
            return output;
        }
        catch
        {
            output.Dispose();
            throw;
        }
    }

    private static void MoveIntoOneArchive(CustomCleanupTask task, string root, string rootFinal, IReadOnlyList<ListedFile> files,
        TaskFilter filter, MoveTarget destination, DateTime now, RunTally tally, PauseGate? pause, CancellationToken ct)
    {
        var included = new List<PinnedFile>();
        PendingOutput? output = null;
        var deleted = 0;
        try
        {
            var next = 0;
            try
            {
                var name = CustomCleanupNamePattern.Render(task.NamePattern, task.Name, now, task.Name, zip: true, wholeTask: true);
                output = PendingOutput.Create(destination, name, zip: true, ct);
                var archive = new ZipArchive(output.Stream, ZipArchiveMode.Create, leaveOpen: true);
                try
                {
                    while (next < files.Count)
                    {
                        pause?.Wait(ct);
                        ct.ThrowIfCancellationRequested();
                        var file = files[next++];
                        var source = TryOpenForArchive(rootFinal, file, tally);
                        if (source is not null)
                        {
                            if (filter.Matches(file.Name, source.Length, source.LastWriteUtc))
                            {
                                included.Add(source);
                                var entryName = file.Path[(root.Length+1)..].Replace('\\', '/');
                                WriteEntry(archive, entryName, task.CompressionLevel, source, ct);
                            }
                            else
                            {
                                source.Dispose();
                            }
                        }
                        tally.ReportArchiveEntry(file.Name, next);
                    }
                }
                catch
                {
                    DisposeQuietly(archive);
                    throw;
                }
                archive.Dispose();

                if (included.Count > 0)
                    output.Publish(ct);
            }
            catch (Exception ex) when (IsFileFailure(ex))
            {
                // A Stop that shows up as a failure of closing the archive is still a Stop.
                ct.ThrowIfCancellationRequested();
                // A failed entry can leave a partly written ZIP. Keep every source if publication fails.
                foreach (var source in included)
                    tally.Skip(source.Allocated);
                for (; next < files.Count; next++)
                    tally.Skip(files[next].Length);
                return;
            }

            foreach (var source in included)
            {
                ct.ThrowIfCancellationRequested();
                try
                {
                    if (DeletePinned(rootFinal, source, tally))
                        deleted++;
                }
                catch (Exception ex) when (IsFileFailure(ex))
                {
                    tally.Skip(source.Allocated);
                }
                tally.Advance(Path.GetFileName(source.Path), afterArchive: true);
            }
        }
        finally
        {
            // An archive whose every source stayed would be zipped again by the next run: take it back. Once one
            // source is gone the archive is its only copy and stays.
            if (output is not null && deleted == 0 && included.Count > 0)
                output.RemovePublished();
            output?.Dispose();
            foreach (var source in included)
                source.Dispose();
        }
    }

    private static PinnedFile? TryOpenForArchive(string rootFinal, ListedFile file, RunTally tally)
    {
        try
        {
            var source = PinnedFile.Open(rootFinal, file.Path, readData: true);
            if (source is not null)
                return source;
        }
        catch (Exception ex) when (IsFileFailure(ex))
        {
        }
        tally.Skip(file.Length);
        return null;
    }

    private static void WriteEntry(ZipArchive archive, string entryName, CompressionLevel level, PinnedFile source, CancellationToken ct)
    {
        // Windows preserves trailing spaces and dots in some extended paths. Keep the listed relative name.
        var stream = archive.CreateEntry(entryName, level).Open();
        try
        {
            source.CopyTo(stream, ct);
        }
        catch
        {
            DisposeQuietly(stream);
            throw;
        }
        stream.Dispose();
    }

    /// <summary>
    /// Closes a half-written archive or entry while an exception is already on its way out. Closing writes the rest
    /// of the ZIP and can fail too (disk full); that must not replace the reason we are leaving, a Stop above all.
    /// </summary>
    private static void DisposeQuietly(IDisposable writer)
    {
        try { writer.Dispose(); }
        catch (Exception ex) when (IsFileFailure(ex)) { }
    }

    private static void RenameToFreeName(SafeFileHandle source, string destination, string name, bool zip, CancellationToken ct)
    {
        foreach (var path in OutputNames(destination, name, zip, ct))
        {
            if (IsOccupied(path))
                continue;
            // The caller holds the destination and the exact source handle. The rename cannot overwrite.
            if (QuarantineMove.Rename(source, path, out var failure))
                return;
            if (!IsOccupied(path))
                throw new IOException(failure);
        }
        throw new IOException("No free destination name was found.");
    }

    private static IEnumerable<string> OutputNames(string destination, string name, bool zip, CancellationToken ct)
    {
        for (var counter = 1; counter < int.MaxValue; counter++)
        {
            ct.ThrowIfCancellationRequested();
            var leaf = counter == 1 ? name : CustomCleanupNamePattern.WithCounter(name, counter, zip ? 120 : 255);
            yield return Path.Combine(destination, leaf);
        }
    }

    private static bool IsOccupied(string path)
    {
        try
        {
            File.GetAttributes(Extended(path));
            return true;
        }
        catch (FileNotFoundException) { return false; }
        catch (DirectoryNotFoundException) { return false; }
    }

    private static string Extended(string path) => @"\\?\" + path;

    private sealed class FolderPins : IDisposable
    {
        private readonly List<SafeFileHandle> _handles = [];
        public string FinalPath { get; private set; } = string.Empty;

        public static FolderPins? TryOpen(string directory, bool create, CancellationToken ct)
        {
            var folders = new Stack<string>();
            for (string? path = directory; path is not null; path = Path.GetDirectoryName(path))
                folders.Push(path);

            var pins = new FolderPins();
            var complete = false;
            try
            {
                while (folders.TryPop(out var folder))
                {
                    ct.ThrowIfCancellationRequested();
                    if (create && !IsOccupied(folder))
                        Directory.CreateDirectory(Extended(folder));
                    var handle = CleanupSafety.TryLockForUse(folder, allowEntriesToBeAdded: true);
                    if (handle is null)
                        return null;
                    pins._handles.Add(handle);
                    if (VerifiedDelete.FinalPathOf(handle) is not { } final)
                        return null;
                    pins.FinalPath = final;
                }

                complete = true;
                return pins;
            }
            catch (Exception ex) when (IsFileFailure(ex))
            {
                return null;
            }
            finally
            {
                if (!complete)
                    pins.Dispose();
            }
        }

        public void Dispose()
        {
            for (var index = _handles.Count; index > 0;)
                _handles[--index].Dispose();
            _handles.Clear();
        }
    }

    private sealed class PinnedFile(string path, SafeFileHandle handle, long length, DateTime? lastWriteUtc) : IDisposable
    {
        public string Path => path;
        public SafeFileHandle Handle => handle;
        public long Length => length;
        /// <summary>What the file takes up on the drive (0 with a second name), read when it was pinned; the
        /// unit every figure of a custom task counts in.</summary>
        public long Allocated { get; private init; }
        public DateTime? LastWriteUtc => lastWriteUtc;

        public static PinnedFile? Open(string rootFinal, string path, bool readData)
        {
            var access = DeleteAccess | ReadAttributes | (readData ? ReadData : 0);
            // The legacy delete route has to clear a read-only bit first, which takes this right. A file that
            // refuses it is still opened for the rest, as before.
            var handle = CreateFileW(Extended(path), access | WriteAttributes, ShareRead, IntPtr.Zero, OpenExisting, OpenReparsePoint, IntPtr.Zero);
            if (handle.IsInvalid)
            {
                handle.Dispose();
                handle = CreateFileW(Extended(path), access, ShareRead, IntPtr.Zero, OpenExisting, OpenReparsePoint, IntPtr.Zero);
            }
            var keep = false;
            try
            {
                if (handle.IsInvalid || !GetFileInformationByHandle(handle, out var info)
                    || (info.FileAttributes & (uint)(FileAttributes.ReparsePoint | FileAttributes.Directory)) != 0
                    || VerifiedDelete.FinalPathOf(handle) is not { } final || !VerifiedDelete.IsInsideRoot(rootFinal, final)
                    || !string.Equals(final, Extended(path), StringComparison.OrdinalIgnoreCase))
                    return null;

                // With administrator rights a second name for the file can lead to data the user could not read
                // (a hard link to a protected file); copying or zipping it would hand that data over.
                if (readData && info.NumberOfLinks > 1 && ElevationService.IsElevated)
                    return null;

                var size = ((long)info.FileSizeHigh << 32) | info.FileSizeLow;
                var stamp = ((long)info.LastWriteTimeHigh << 32) | info.LastWriteTimeLow;
                var file = new PinnedFile(path, handle, size, ReadTimestamp(stamp)) { Allocated = VerifiedDelete.FreedBytes(handle) };
                keep = true;
                return file;
            }
            finally
            {
                if (!keep)
                    handle.Dispose();
            }
        }

        private static DateTime? ReadTimestamp(long stamp)
        {
            if (stamp <= 0)
                return null;
            try { return DateTime.FromFileTimeUtc(stamp); }
            catch (ArgumentOutOfRangeException) { return null; }
        }

        public void CopyTo(Stream destination, CancellationToken ct)
        {
            var buffer = ArrayPool<byte>.Shared.Rent(65536);
            try
            {
                for (long offset = 0; offset < Length;)
                {
                    ct.ThrowIfCancellationRequested();
                    var read = RandomAccess.Read(Handle, buffer.AsSpan(0, (int)Math.Min(buffer.Length, Length-offset)), offset);
                    if (read == 0)
                        throw new IOException("The source ended before its reported length.");
                    destination.Write(buffer, 0, read);
                    offset += read;
                }
            }
            finally
            {
                ArrayPool<byte>.Shared.Return(buffer);
            }
        }

        public void Dispose() => handle.Dispose();
    }

    private sealed class PendingOutput(MoveTarget destination, string name, bool zip, string partialPath, FileStream stream) : IDisposable
    {
        private bool _published;
        private bool _taken;
        private readonly Stream _writer = OutputWrapperForTest.Value?.Invoke(stream) ?? stream;
        public Stream Stream => _writer;

        public static PendingOutput Create(MoveTarget destination, string name, bool zip, CancellationToken ct)
        {
            foreach (var candidate in OutputNames(destination.Path, name, zip, ct))
            {
                // Reserve space for the suffix on file systems that limit the length of one component.
                var partial = candidate + ".partial";
                if (Path.GetFileName(partial).Length > 255)
                    partial = Path.Combine(destination.Path, Guid.NewGuid().ToString("N") + ".partial");
                if (IsOccupied(candidate) || IsOccupied(partial))
                    continue;

                var handle = CreateFileW(Extended(partial), GenericWrite | DeleteAccess | ReadAttributes,
                    ShareRead, IntPtr.Zero, CreateNew, OpenReparsePoint, IntPtr.Zero);
                if (handle.IsInvalid)
                {
                    var error = Marshal.GetLastWin32Error();
                    handle.Dispose();
                    if (error is 80 or 183)
                        continue;
                    throw new IOException("Could not create the partial output.", unchecked((int)(0x80070000u | (uint)error)));
                }
                try
                {
                    return new(destination, name, zip, partial, new FileStream(handle, FileAccess.Write));
                }
                catch
                {
                    using (handle)
                    {
                        try { VerifiedDelete.TryDeletePinnedFile(destination.FinalPath, partial, handle, out _); }
                        catch (Exception ex) when (IsFileFailure(ex)) { }
                    }
                    throw;
                }
            }
            throw new IOException("No free partial output name was found.");
        }

        public void Publish(CancellationToken ct)
        {
            stream.Flush(flushToDisk: true);
            ct.ThrowIfCancellationRequested();
            RenameToFreeName(stream.SafeFileHandle, destination.Path, name, zip, ct);
            _published = true;
        }

        /// <summary>
        /// Takes the published copy back, through the handle that wrote it, when its source could not be removed:
        /// the next run would copy the same file again. Never throws; a copy that cannot be removed stays.
        /// </summary>
        public void RemovePublished()
        {
            if (!_published || _taken)
                return;
            _taken = true;
            try
            {
                VerifiedDelete.TryDeletePinnedFile(destination.FinalPath, partialPath, stream.SafeFileHandle, out _);
            }
            catch (Exception ex) when (IsFileFailure(ex))
            {
                // Nothing more can be done for a copy that refuses to go.
            }
        }

        public void Dispose()
        {
            try
            {
                if (!_published)
                    VerifiedDelete.TryDeletePinnedFile(destination.FinalPath, partialPath, stream.SafeFileHandle, out _);
            }
            catch (Exception ex) when (IsFileFailure(ex))
            {
                // A partial output that cannot be removed never becomes a completed archive.
            }
            finally
            {
                try { stream.Dispose(); }
                catch (Exception ex) when (IsFileFailure(ex)) { }
            }
        }
    }
}
