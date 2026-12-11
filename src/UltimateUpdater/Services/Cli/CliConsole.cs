using System.Runtime.InteropServices;
using System.Text;

namespace UltimateUpdater.Services.Cli;

/// <summary>Where a command line run writes: one line at a time to standard output or standard error.</summary>
public interface ICliOutput
{
    /// <summary>A line of the result (standard output).</summary>
    void WriteLine(string line);

    /// <summary>A line of diagnostics (standard error).</summary>
    void WriteErrorLine(string line);
}

/// <summary>
/// The console of a command line run. The exe has no console of its own (it is a window program), so the output goes to
/// what the caller gave it: a file or pipe when standard output is redirected (UTF-8, no byte order mark), otherwise the
/// console of the parent process (attached, never created: a new console would pop up a window), written as UTF-16
/// through <c>WriteConsoleW</c> so umlauts survive any code page and the parent's code page stays untouched. When
/// neither exists (started from the Explorer) the lines are dropped; the run is logged anyway.
/// Every line is stripped of control characters first: a package name from a scan is untrusted text and must not be
/// able to steer the terminal.
/// </summary>
public sealed class CliConsole : ICliOutput, IDisposable
{
    private const int StdInputHandle = -10;
    private const uint HandleFlagInherit = 1;
    private const int StdOutputHandle = -11;
    private const int StdErrorHandle = -12;
    private const int AttachParentProcess = -1;
    private const uint FileTypeDisk = 1;
    private const uint FileTypeChar = 2;
    private const uint FileTypePipe = 3;
    private const uint GenericRead = 0x80000000;
    private const uint GenericWrite = 0x40000000;
    private const uint FileShareRead = 1;
    private const uint FileShareWrite = 2;
    private const uint OpenExisting = 3;

    private readonly Sink _out;
    private readonly Sink _error;

    private CliConsole(Sink output, Sink error)
    {
        _out = output;
        _error = error;
    }

    /// <summary>
    /// Opens standard output and standard error. A redirected stream is used as it is; the others are tried against the
    /// parent's console. Never allocates a console.
    /// </summary>
    public static CliConsole Open()
    {
        var attached = false;
        Sink Create(int which, string devicePath)
        {
            var handle = GetStdHandle(which);
            if (handle != IntPtr.Zero && handle != new IntPtr(-1))
            {
                var type = GetFileType(handle);
                if (type is FileTypeDisk or FileTypePipe)
                    return new StreamSink(handle);

                // A character device that really is a console (not NUL).
                if (type == FileTypeChar && GetConsoleMode(handle, out _))
                    return new ConsoleSink(handle, owned: false);
            }

            if (!attached)
            {
                // Fails when no parent console exists, or when this process already has one: both fine, the open below decides.
                _ = AttachConsole(AttachParentProcess);
                attached = true;
            }

            var device = CreateFile(devicePath, GenericRead | GenericWrite, FileShareRead | FileShareWrite, IntPtr.Zero, OpenExisting, 0, IntPtr.Zero);
            return device == new IntPtr(-1) || device == IntPtr.Zero
                ? new NullSink()
                : new ConsoleSink(device, owned: true);
        }

        var console = new CliConsole(Create(StdOutputHandle, "CONOUT$"), Create(StdErrorHandle, "CONOUT$"));

        // Redirected output never needed the parent's console, but Ctrl+C is only delivered to a process that is attached to
        // it. Attaching writes nothing and shows nothing; a start without a parent console simply fails here.
        if (!attached)
            _ = AttachConsole(AttachParentProcess);

        MakeStandardHandlesPrivate();
        return console;
    }

    /// <summary>
    /// Takes the inherit flag off this process's own standard handles. A tool the run starts must never be handed the
    /// caller's output pipe, file or terminal (it could write into it, or hold it open after the run ends so the caller's
    /// pipeline never sees the end); every child gets pipes of its own instead. Returns how many handles were changed.
    /// </summary>
    internal static int MakeStandardHandlesPrivate()
    {
        var changed = 0;
        foreach (var which in new[] { StdInputHandle, StdOutputHandle, StdErrorHandle })
        {
            if (MakeNotInheritable(GetStdHandle(which)))
                changed++;
        }

        return changed;
    }

    /// <summary>Clears the inherit flag of one handle; false for an invalid or unsuitable handle.</summary>
    internal static bool MakeNotInheritable(IntPtr handle) =>
        handle != IntPtr.Zero && handle != new IntPtr(-1) && SetHandleInformation(handle, HandleFlagInherit, 0);

    /// <summary>True when a child started with inherited handles would get this one.</summary>
    internal static bool IsInheritable(IntPtr handle) =>
        GetHandleInformation(handle, out var flags) && (flags & HandleFlagInherit) != 0;

    public void WriteLine(string line) => _out.Write(Clean(line));

    public void WriteErrorLine(string line) => _error.Write(Clean(line));

    public void Dispose()
    {
        _out.Dispose();
        _error.Dispose();
    }

    /// <summary>One line without control characters (a tab becomes a space, anything else a question mark) and without
    /// the characters that reorder text on screen.</summary>
    internal static string Clean(string line)
    {
        if (line.All(c => !NeedsCleaning(c)))
            return line;

        var builder = new StringBuilder(line.Length);
        foreach (var c in line)
        {
            builder.Append(c == '\t' ? ' ' : NeedsCleaning(c) ? '?' : c);
        }

        return builder.ToString();
    }

    /// <summary>Control characters and the invisible direction marks: LRM, RLM, ALM (U+200E, U+200F, U+061C), the embeddings and overrides (U+202A to U+202E) and the isolates (U+2066 to U+2069).</summary>
    private static bool NeedsCleaning(char c) =>
        char.IsControl(c) || c is '\u200E' or '\u200F' or '\u061C' || (c >= '\u202A' && c <= '\u202E') || (c >= '\u2066' && c <= '\u2069');

    private abstract class Sink : IDisposable
    {
        public abstract void Write(string line);

        public virtual void Dispose()
        {
        }
    }

    private sealed class NullSink : Sink
    {
        public override void Write(string line)
        {
        }
    }

    /// <summary>A redirected handle (file or pipe), written as UTF-8 without a byte order mark straight through
    /// <c>WriteFile</c>: standard output and standard error may be one file (<c>2&gt;&amp;1</c>), and only the
    /// system's shared file position keeps the two from overwriting each other. The handle belongs to the caller
    /// and stays open.</summary>
    private sealed class StreamSink(IntPtr handle) : Sink
    {
        private static readonly UTF8Encoding Utf8 = new(false);

        public override void Write(string line)
        {
            var bytes = Utf8.GetBytes(line + "\n");
            var offset = 0;
            while (offset < bytes.Length)
            {
                var chunk = new byte[Math.Min(bytes.Length - offset, 32_768)];
                Array.Copy(bytes, offset, chunk, 0, chunk.Length);
                if (!WriteFile(handle, chunk, chunk.Length, out var written, IntPtr.Zero) || written == 0)
                    return; // The reader went away (a closed pipe): nobody is left to tell.

                offset += (int)written;
            }
        }
    }

    private sealed class ConsoleSink(IntPtr handle, bool owned) : Sink
    {
        public override void Write(string line)
        {
            var text = line + "\r\n";
            var offset = 0;
            while (offset < text.Length)
            {
                var chunk = Math.Min(text.Length - offset, 8_000);

                // Never split a surrogate pair.
                if (offset + chunk < text.Length && char.IsHighSurrogate(text[offset + chunk - 1]))
                    chunk--;

                if (!WriteConsole(handle, text.Substring(offset, chunk), chunk, out var written, IntPtr.Zero) || written == 0)
                    return;

                offset += (int)written;
            }
        }

        public override void Dispose()
        {
            if (owned)
                _ = CloseHandle(handle);
        }
    }

    // DllImport rather than LibraryImport: the source generator would require unsafe code to be enabled.
    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr GetStdHandle(int standardHandle);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern uint GetFileType(IntPtr handle);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetHandleInformation(IntPtr handle, uint mask, uint flags);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetHandleInformation(IntPtr handle, out uint flags);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetConsoleMode(IntPtr handle, out uint mode);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool AttachConsole(int processId);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr CreateFile(
        string fileName, uint access, uint share, IntPtr security, uint creation, uint flags, IntPtr template);

    [DllImport("kernel32.dll", EntryPoint = "WriteConsoleW", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool WriteConsole(IntPtr handle, string buffer, int length, out uint written, IntPtr reserved);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool WriteFile(IntPtr handle, byte[] buffer, int length, out uint written, IntPtr overlapped);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CloseHandle(IntPtr handle);
}
