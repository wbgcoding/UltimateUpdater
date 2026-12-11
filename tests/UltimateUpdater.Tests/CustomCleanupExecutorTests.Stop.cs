using UltimateUpdater.Services.Cleanup.CustomTasks;

namespace UltimateUpdater.Tests;

public partial class CustomCleanupExecutorTests
{
    [Fact]
    public async Task A_stop_stays_a_stop_when_closing_the_half_written_archive_fails()
    {
        var task = NewMove(CustomTaskZipMode.OneArchive);
        task.NamePattern = "output";
        var first = AddFile(task.SourceFolder, "a.bin", 16);
        var second = AddFile(task.SourceFolder, "b.bin", 16);
        using var cts = new CancellationTokenSource();
        FailingWriteStream? output = null;
        CustomCleanupExecutor.OutputWrapperForTest.Value = inner => output = new FailingWriteStream(inner);
        var progress = new InlineProgress(state =>
        {
            if (state.Percent > 0)
            {
                // The disk fills up at the very moment the user presses Stop.
                output!.Fail = true;
                cts.Cancel();
            }
        });
        try
        {
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => _executor.RunAsync(task, progress, cts.Token));
        }
        finally
        {
            CustomCleanupExecutor.OutputWrapperForTest.Value = null;
        }

        Assert.True(File.Exists(first));
        Assert.True(File.Exists(second));
        Assert.Empty(Directory.GetFileSystemEntries(task.DestinationFolder!));
    }

    /// <summary>Passes everything through until <see cref="Fail"/> is set, then every write and flush throws like a full disk.</summary>
    private sealed class FailingWriteStream(Stream inner) : Stream
    {
        public bool Fail { get; set; }

        public override bool CanRead => inner.CanRead;
        public override bool CanSeek => inner.CanSeek;
        public override bool CanWrite => inner.CanWrite;
        public override long Length => inner.Length;
        public override long Position { get => inner.Position; set => inner.Position = value; }

        public override void Flush()
        {
            Check();
            inner.Flush();
        }

        public override int Read(byte[] buffer, int offset, int count) => inner.Read(buffer, offset, count);
        public override long Seek(long offset, SeekOrigin origin) => inner.Seek(offset, origin);
        public override void SetLength(long value) => inner.SetLength(value);

        public override void Write(byte[] buffer, int offset, int count)
        {
            Check();
            inner.Write(buffer, offset, count);
        }

        public override void Write(ReadOnlySpan<byte> buffer)
        {
            Check();
            inner.Write(buffer);
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
                inner.Dispose();
            base.Dispose(disposing);
        }

        private void Check()
        {
            if (Fail)
                throw new IOException("There is not enough space on the disk.");
        }
    }
}
