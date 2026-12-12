using System.Diagnostics;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.Win32.SafeHandles;
using UltimateUpdater.Services.Cleanup;

namespace UltimateUpdater.Services.Processes;

/// <summary>An elevated launch was refused because the executable is not signed (see ProcessRunner).</summary>
public sealed class UntrustedToolException(string path, string? reason = null)
    : Exception($"Refusing to run an unsigned executable with administrator rights: {path}"
        + (string.IsNullOrEmpty(reason) ? string.Empty : $" ({reason})"))
{
    public string Path { get; } = path;
}

/// <summary>
/// A call given an idle timeout (see <see cref="ProcessRunner.RunAsync"/>) went that long without any
/// stdout/stderr activity. Distinct from the hard-timeout result so a caller can tell a hung tool from one
/// that ran past the overall deadline.
/// </summary>
public sealed class ProcessIdleTimeoutException(TimeSpan idleTimeout)
    : Exception($"No output for {idleTimeout.TotalSeconds:0} seconds.")
{
    public TimeSpan IdleTimeout { get; } = idleTimeout;
}

/// <summary>
/// An executable resolved for a launch, together with the open handle its trust check was made against.
/// The caller holds the checked file open until the process has started: dispose it only after
/// <see cref="Process.Start()"/>, never between the check and the launch.
/// <see cref="Pin"/> is null when the path itself was not pinned: an unelevated launch (not trust-checked),
/// or the winget app-execution alias, whose own handle is <see cref="AliasPin"/> and whose verified target
/// is held in <see cref="ShimTargetPin"/>. Pin stays null for the alias on purpose: a pinned tool launches
/// from its own folder, and the alias folder is user-writable.
/// </summary>
internal sealed class ResolvedExecutable(
    string path, FileStream? pin, FileStream? shimTargetPin = null, SafeFileHandle? aliasPin = null) : IDisposable
{
    public string Path { get; } = path;

    public FileStream? Pin { get; } = pin;

    /// <summary>The image a known shim starts (chocolatey's bin\choco.exe starts the real choco.exe, the winget
    /// alias starts the App Installer's winget.exe), pinned and trust-checked like the shim itself; null when
    /// the tool is not such a shim.</summary>
    public FileStream? ShimTargetPin { get; } = shimTargetPin;

    /// <summary>The open reparse-point handle of a verified app-execution alias; null for everything else.</summary>
    public SafeFileHandle? AliasPin { get; } = aliasPin;

    public void Dispose()
    {
        Pin?.Dispose();
        ShimTargetPin?.Dispose();
        AliasPin?.Dispose();
    }
}

/// <summary>
/// Launches external tools safely (SECURITY.md trust boundary): argument arrays only, never a
/// shell-interpolated command string; no shell, no window, explicit UTF-8, hard timeout, output size cap.
/// Callers treat everything returned here as hostile input.
/// </summary>
public static partial class ProcessRunner
{
    /// <param name="environment">
    /// Extra environment variables for the child. Use this to hand a value to a script instead of
    /// interpolating it into the command text: an interpolated value is an injection surface.
    /// </param>
    /// <param name="idleTimeout">
    /// When given, the call fails with <see cref="ProcessIdleTimeoutException"/> once this much time passes
    /// with no stdout/stderr activity, even while <paramref name="timeout"/> has not elapsed. A tool that
    /// keeps producing output, however slowly, is never cut off by this. Null: <paramref name="timeout"/>
    /// alone decides.
    /// </param>
    /// <param name="outputEncoding">
    /// Overrides the UTF-8 decode. The one legitimate reason is <see cref="Encoding.Latin1"/>, which keeps a
    /// tool's raw bytes (1:1 byte-to-char) for a caller that decodes them itself, such as
    /// <see cref="Cleanup.OemTextRecovery"/>.
    /// </param>
    /// <param name="killOnTimeout">
    /// False: when <paramref name="timeout"/> runs out the tool is not killed. The call returns a timed-out
    /// result, the tool finishes on its own, and its handle is released once it exits. For a tool that must
    /// not be cut off mid-work (a cache clean that would leave half a cache). A caller-requested cancel leaves
    /// it running the same way, then surfaces as cancellation.
    /// </param>
    public static Task<ProcessResult> RunAsync(
        string fileName,
        IReadOnlyList<string> arguments,
        TimeSpan timeout,
        CancellationToken cancellationToken,
        IReadOnlyDictionary<string, string>? environment = null,
        TimeSpan? idleTimeout = null,
        Encoding? outputEncoding = null,
        bool killOnTimeout = true) =>
        ExecuteAsync(fileName, arguments, timeout, cancellationToken, environment, onOutput: null, idleTimeout, outputEncoding,
            killOnTimeout: killOnTimeout);

    /// <summary>
    /// Same safety contract as <see cref="RunAsync"/>, but stdout is streamed segment by segment to
    /// <paramref name="onOutput"/>. Segments split on both '\n' and '\r' because package managers animate
    /// their progress line with a carriage return and never a newline. The full output is still captured and
    /// returned as <see cref="RunAsync"/> does. With <paramref name="pseudoConsole"/> the tool runs in a hidden
    /// pseudo console (see <see cref="PseudoConsoleHost"/>) so one that prints its progress bar only to a
    /// console (winget) does; terminal sequences are removed from the output, there is no separate error
    /// stream, and where no pseudo console can be made the run uses pipes.
    /// </summary>
    public static Task<ProcessResult> RunStreamingAsync(
        string fileName,
        IReadOnlyList<string> arguments,
        TimeSpan timeout,
        Action<string> onOutput,
        CancellationToken cancellationToken,
        IReadOnlyDictionary<string, string>? environment = null,
        TimeSpan? idleTimeout = null,
        StallWatchOptions? stallWatch = null,
        bool pseudoConsole = false,
        Encoding? outputEncoding = null,
        bool stallIsUninstall = false,
        CancellationToken stopWhenIdle = default) =>
        ExecuteAsync(fileName, arguments, timeout, cancellationToken, environment, onOutput, idleTimeout, outputEncoding, stallWatch,
            pseudoConsole: pseudoConsole, stallIsUninstall: stallIsUninstall, stopWhenIdle: stopWhenIdle);

    private static async Task<ProcessResult> ExecuteAsync(
        string fileName,
        IReadOnlyList<string> arguments,
        TimeSpan timeout,
        CancellationToken cancellationToken,
        IReadOnlyDictionary<string, string>? environment,
        Action<string>? onOutput,
        TimeSpan? idleTimeout = null,
        Encoding? outputEncoding = null,
        StallWatchOptions? stallWatch = null,
        bool killOnTimeout = true,
        bool pseudoConsole = false,
        bool stallIsUninstall = false,
        CancellationToken stopWhenIdle = default)
    {
        // Defense in depth, checked before anything else and regardless of elevation or caller
        // (Security.CommandDenyList); every current caller only issues package-manager commands.
        if (Security.CommandDenyList.IsDenied(fileName, arguments, out var deniedReason))
            throw new Security.DeniedCommandException(deniedReason);

        // The untrusted-binary gate below keys off IsElevatedWorkerProcess, never IsElevated.
        var elevated = ElevationService.IsElevatedWorkerProcess;
        if (elevated && Security.CommandDenyList.IsDeniedWhenElevated(fileName, arguments, out var elevatedReason))
            throw new Security.DeniedCommandException(elevatedReason);

        // Any elevated process builds its environment from places the unelevated user can write, so the
        // child scrub applies to an app started with "Run as administrator" as well, not only to the worker.
        var scrubEnvironment = elevated || ElevationService.IsElevated;

        // Pinned from before the signature check until after the launch below, so the file that was
        // checked is provably the file that runs (see ResolveForPrivilege). FileShare.Read denies write
        // and delete while still letting the loader read the image.
        using var executable = ResolveForPrivilege(fileName, elevated);

        return await RunResolvedAsync(
            executable, arguments, timeout, cancellationToken, environment, onOutput, idleTimeout, outputEncoding, elevated,
            scrubEnvironment, stallWatch, killOnTimeout, pseudoConsole, stallIsUninstall: stallIsUninstall,
            stopWhenIdle: stopWhenIdle);
    }

    /// <summary>The launch and the wait for an already resolved executable. Separate from
    /// <see cref="ExecuteAsync"/> so a test can drive the elevated route without being an elevated worker.</summary>
    internal static async Task<ProcessResult> RunResolvedAsync(
        ResolvedExecutable executable,
        IReadOnlyList<string> arguments,
        TimeSpan timeout,
        CancellationToken cancellationToken,
        IReadOnlyDictionary<string, string>? environment,
        Action<string>? onOutput,
        TimeSpan? idleTimeout,
        Encoding? outputEncoding,
        bool elevated,
        bool? scrubEnvironment = null,
        StallWatchOptions? stallWatch = null,
        bool killOnTimeout = true,
        bool pseudoConsole = false,
        bool waitForTree = false,
        bool stallIsUninstall = false,
        CancellationToken stopWhenIdle = default,
        bool endTreeWhenIdle = true)
    {
        var startInfo = BuildStartInfo(executable, arguments, environment, outputEncoding, elevated, scrubEnvironment: scrubEnvironment);

        var stdout = new StringBuilder();
        var stderr = new StringBuilder();

        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeoutCts.CancelAfter(timeout);

        // Owns the child, and with killOnTimeout false its own pump token source too: both outlive this call
        // when the tool is left running. Not linked to the caller's token, or a cancel would stop the readers
        // while the tool still writes.
        var (lowPriority, efficiency) = LaunchPriority();
        var process = ChildFactoryForTest.Value?.Invoke()
            ?? StartChild(executable, startInfo, lowPriority, pseudoConsole, waitForTree, efficiency);
        using var lease = new ChildLease(process, killOnTimeout ? null : new CancellationTokenSource());
        var pumpCts = lease.PumpCts ?? timeoutCts;

        // Ticks, not a DateTime: written from whichever pump last saw a byte and read from the idle watchdog,
        // so it must be a single value both sides can read atomically.
        var lastActivityTicks = Environment.TickCount64;
        void OnActivity() => Interlocked.Exchange(ref lastActivityTicks, Environment.TickCount64);

        // Both streams go through the same bounded, awaitable reader. DataReceived's line reader has no cap on
        // a line's length (a tool redrawing with '\b' and no '\r'/'\n' could grow its buffer unbounded), and
        // CancelOutputRead does not guarantee a dispatched callback has finished appending before the caller
        // reads the StringBuilder. An awaited Task does.
        var stdoutPump = PumpAsync(process.StandardOutput, stdout, onOutput ?? NoOp, pumpCts.Token, OnActivity);
        var stderrPump = PumpAsync(process.StandardError, stderr, NoOp, pumpCts.Token, OnActivity);
        var pumps = Task.WhenAll(stdoutPump, stderrPump);

        // Runs only when the caller asked for idle detection; stopped in the finally below.
        using var idleWatchStopCts = new CancellationTokenSource();
        var idleTriggered = false;
        var idleWatchdog = idleTimeout is { } idle
            ? WatchForIdleAsync(idle, () => Interlocked.Read(ref lastActivityTicks), () => idleTriggered = true, timeoutCts, idleWatchStopCts.Token)
            : Task.CompletedTask;

        // Same lifetime as the idle watchdog. Judges the whole tree below the tool, not its output: an
        // installer that prints nothing for minutes but works is alive.
        var stallTriggered = false;
        var stallWatchTask = stallWatch is { } stall
            ? WatchForStallAsync(stall, process.ProcessId, () => stallTriggered = true, timeoutCts, idleWatchStopCts.Token, stopWhenIdle,
                watchInstallerService: stallIsUninstall)
            : Task.CompletedTask;

        try
        {
            try
            {
                await (waitForTree ? process.WaitForTreeAsync(timeoutCts.Token, endTreeWhenIdle) : process.WaitForExitAsync(timeoutCts.Token));

                // WaitForExitAsync does not drain the pumps; EOF must flush the last segment of each before the
                // output is read. Bounded: EOF never arrives if a grandchild (an MSI custom action, a vendor updater,
                // node behind npm.cmd) inherited a handle, and the wait would run to the full install timeout.
                await DrainPumpsAsync(pumps, pumpCts, DrainTimeout, CancelDrainTimeout);
            }
            catch (OperationCanceledException)
            {
                if (!killOnTimeout && !idleTriggered && !stallTriggered)
                {
                    // Out of time or asked to stop: the tool keeps running and the pumps keep draining so it never
                    // blocks on a full pipe.
                    lease.Detach();
                    _ = FinishDetachedAsync(lease, pumps, executable.Path);

                    // a caller-requested cancel must surface as cancellation; a timeout is a normal result
                    cancellationToken.ThrowIfCancellationRequested();
                    return new ProcessResult(-1, ReadSink(stdout), ReadSink(stderr)) { TimedOut = true };
                }

                process.Kill();

                // Killing the process does not drain the async readers: without this the pumps can still be appending
                // while ToString() walks the same StringBuilder.
                await StopPumpsAsync(pumps, process, CancelDrainTimeout, executable.Path);

                // a caller-requested cancel must surface as cancellation; a timeout is a normal result
                cancellationToken.ThrowIfCancellationRequested();

                if (idleTriggered)
                    throw new ProcessIdleTimeoutException(idleTimeout!.Value);

                if (stallTriggered)
                    throw new InstallerStalledException(Path.GetFileNameWithoutExtension(executable.Path), stallIsUninstall);

                return new ProcessResult(-1, ReadSink(stdout), ReadSink(stderr)) { TimedOut = true };
            }

            return new ProcessResult(process.ExitCode, ReadSink(stdout), ReadSink(stderr))
            {
                TreeLeftRunning = waitForTree && process.ActiveJobProcesses > 0,
            };
        }
        finally
        {
            await idleWatchStopCts.CancelAsync();
            await SwallowAsync(idleWatchdog);
            await SwallowAsync(stallWatchTask);
        }
    }

    /// <summary>How long a tool left running after a timeout keeps its handle and pumps (the tool itself is
    /// never ended).</summary>
    private static readonly TimeSpan DetachedLifetime = TimeSpan.FromHours(1);

    /// <summary>Test seam for <see cref="DetachedLifetime"/>, per async flow.</summary>
    internal static readonly AsyncLocal<TimeSpan?> DetachedLifetimeForTest = new();

    /// <summary>The child of one run, plus its own pump token source when the run may leave the child
    /// running. Disposed with the run unless <see cref="Detach"/> handed it to the background release.</summary>
    private sealed class ChildLease(IChildProcess child, CancellationTokenSource? pumpCts) : IDisposable
    {
        private bool _detached;
        private int _released;

        public IChildProcess Child => child;

        public CancellationTokenSource? PumpCts => pumpCts;

        public void Detach() => _detached = true;

        public void Dispose()
        {
            if (!_detached)
                Release();
        }

        public void Release()
        {
            if (Interlocked.Exchange(ref _released, 1) != 0)
                return;

            try
            {
                child.Dispose();
            }
            catch
            {
                // best effort: the child may be gone already
            }

            pumpCts?.Dispose();
        }
    }

    /// <summary>
    /// Lets a tool that ran past its timeout finish on its own: waits for it to exit (at most
    /// <see cref="DetachedLifetime"/>), drains its output, then releases the handle and the readers.
    /// Never throws, never ends the tool.
    /// </summary>
    private static async Task FinishDetachedAsync(ChildLease lease, Task pumps, string tool)
    {
        try
        {
            using var lifetime = new CancellationTokenSource(DetachedLifetimeForTest.Value ?? DetachedLifetime);
            try
            {
                await lease.Child.WaitForExitAsync(lifetime.Token);
                await DrainPumpsAsync(pumps, lease.PumpCts!, DrainTimeout, CancelDrainTimeout);
            }
            catch (OperationCanceledException)
            {
                await lease.PumpCts!.CancelAsync();
                await StopPumpsAsync(pumps, lease.Child, CancelDrainTimeout, tool);
            }
        }
        catch
        {
            // nobody waits for this task; the release below is all that is left to do
        }
        finally
        {
            lease.Release();
        }
    }

    /// <summary>
    /// The launch description, built without starting anything so the elevated shape can be tested. An
    /// ELEVATED child inherits neither the working directory nor PATH: both are writable by the user, and a
    /// phantom or delay-loaded DLL lookup, or a .cmd tool resolving its sub-commands, ends up in them. It
    /// starts in the verified tool's own directory (System32 when nothing was pinned, i.e. the
    /// app-execution alias, whose folder is user-writable) and gets the MACHINE path cut down to directories
    /// only administrators can change. The caller's variables apply on top, except PATH, which an elevated
    /// launch never takes from anywhere else.
    /// </summary>
    internal static ProcessStartInfo BuildStartInfo(
        ResolvedExecutable executable,
        IReadOnlyList<string> arguments,
        IReadOnlyDictionary<string, string>? environment,
        Encoding? outputEncoding,
        bool elevated,
        Func<string?>? machinePath = null,
        Func<string, bool>? trustedDirectory = null,
        bool? scrubEnvironment = null,
        Func<string, string?>? machineVariable = null)
    {
        var startInfo = new ProcessStartInfo
        {
            // A full path with extension: without UseShellExecute, Process.Start only resolves bare names to
            // an .exe, so shim-based tools (npm.cmd, scoop.cmd) would fail to start.
            FileName = executable.Path,
            UseShellExecute = false,
            CreateNoWindow = true,
            // Standard input is ours and closed right after the start (StartChild): left alone, the child would be handed
            // this process's own, which on a command line run is the caller's terminal or pipe.
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = outputEncoding ?? Encoding.UTF8,
            StandardErrorEncoding = outputEncoding ?? Encoding.UTF8,
        };

        // An elevated Python never reads the user's site-packages, PYTHON* variables or the current directory
        // (a .pth file there runs code with the worker's rights): isolated mode, on top of the environment below.
        foreach (var argument in (scrubEnvironment ?? elevated) ? IsolatePython(executable.Path, arguments) : arguments)
            startInfo.ArgumentList.Add(argument);

        if (scrubEnvironment ?? elevated)
            RemoveCodeLoadingVariables(startInfo.Environment);

        if (environment is not null)
        {
            foreach (var (key, value) in environment)
                startInfo.Environment[key] = value;
        }

        // Also for a pip.exe launcher, which starts the interpreter without -I.
        if (scrubEnvironment ?? elevated)
            startInfo.Environment["PYTHONNOUSERSITE"] = "1";

        // Applied after the caller's variables: nothing may name the install root of a package manager
        // that runs scripts from it, whoever supplies it.
        if (scrubEnvironment ?? elevated)
        {
            ApplyChocolateyInstallRoot(startInfo.Environment, machineVariable ?? ElevatedPathTrust.ReadMachineVariable, trustedDirectory ?? ElevatedPathTrust.IsTrustedDirectory);

            // SystemRoot, windir and ComSpec come from HKCU\Environment in an elevated child, a key the
            // unelevated user can write; installers and scripts run "%SystemRoot%\System32\msiexec.exe" or
            // %ComSpec% from them, so they are pinned to the known folders, never to the environment.
            var windows = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
            if (windows.Length > 0)
            {
                startInfo.Environment["SystemRoot"] = windows;
                startInfo.Environment["windir"] = windows;
            }

            startInfo.Environment["ComSpec"] = Path.Combine(Environment.SystemDirectory, "cmd.exe");

            PinLocationVariables(startInfo.Environment, machineVariable ?? ElevatedPathTrust.ReadMachineVariable);

            // PSModulePath also comes from HKCU\Environment, so it is pinned to the Windows default (the
            // all-users module folder and the one inside the Windows PowerShell folder). This is only a
            // partial pin: Windows PowerShell 5.1 still appends the user's Documents\WindowsPowerShell\Modules
            // folder itself, so a script that runs elevated must set $env:PSModulePath as its first statement.
            startInfo.Environment["PSModulePath"] = BuildSystemPowerShellModulePath();
        }

        if (elevated)
        {
            startInfo.WorkingDirectory = executable.Pin is not null && Path.GetDirectoryName(executable.Path) is { Length: > 0 } toolDirectory
                ? toolDirectory
                : Environment.SystemDirectory;
            startInfo.Environment["PATH"] = ElevatedPathTrust.BuildTrustedPath(
                (machinePath ?? ElevatedPathTrust.ReadMachinePath)(), trustedDirectory ?? ElevatedPathTrust.IsTrustedDirectory);
        }

        return startInfo;
    }

    /// <summary>
    /// The location variables an elevated child also takes from HKCU\Environment, which the unelevated user can
    /// write: a package script that runs <c>"$env:ProgramFiles\Vendor\tool.exe"</c> or joins a path onto
    /// <c>$env:ProgramData</c> would run what the user planted. They are set from the known folders, never from
    /// the environment, and PATHEXT from the machine value cut to plain extensions.
    /// </summary>
    internal static void PinLocationVariables(IDictionary<string, string?> environment, Func<string, string?> machineVariable)
    {
        void Pin(string name, string? value)
        {
            if (!string.IsNullOrEmpty(value))
                environment[name] = value;
        }

        // The app is 64-bit native (x64 or ARM64), so its Program Files is the 64-bit one.
        var programFiles = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
        var commonFiles = Environment.GetFolderPath(Environment.SpecialFolder.CommonProgramFiles);
        var programData = Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData);

        Pin("ProgramFiles", programFiles);
        Pin("ProgramW6432", programFiles);
        Pin("ProgramFiles(x86)", Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86));
        Pin("CommonProgramFiles", commonFiles);
        Pin("CommonProgramW6432", commonFiles);
        Pin("CommonProgramFiles(x86)", Environment.GetFolderPath(Environment.SpecialFolder.CommonProgramFilesX86));
        Pin("ProgramData", programData);
        Pin("ALLUSERSPROFILE", programData);

        // "C:" without the backslash, the shape Windows itself sets; scripts join paths onto it.
        Pin("SystemDrive", Path.GetPathRoot(Environment.GetFolderPath(Environment.SpecialFolder.Windows))?.TrimEnd('\\'));

        if (KnownFolderPaths.UserProfiles() is { Length: > 0 } profiles)
            Pin("PUBLIC", Path.Combine(profiles, "Public"));

        environment["PATHEXT"] = PlainPathExtensions(machineVariable("PATHEXT"));
    }

    private static readonly Regex PlainExtension = new(
        @"^\.[A-Za-z0-9]{1,8}$", RegexOptions.CultureInvariant | RegexOptions.Compiled);

    private const string DefaultPathExtensions = ".COM;.EXE;.BAT;.CMD";

    /// <summary>The entries of a PATHEXT value that are a dot and up to eight letters or digits; the Windows default
    /// when nothing is left.</summary>
    internal static string PlainPathExtensions(string? machineValue)
    {
        var plain = (machineValue ?? string.Empty).Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Where(entry => PlainExtension.IsMatch(entry))
            .ToList();

        return plain.Count > 0 ? string.Join(';', plain) : DefaultPathExtensions;
    }

    /// <summary>The Windows default PSModulePath, expanded from the known folders:
    /// <c>%ProgramFiles%\WindowsPowerShell\Modules;%SystemRoot%\system32\WindowsPowerShell\v1.0\Modules</c>.</summary>
    internal static string BuildSystemPowerShellModulePath()
    {
        var programFiles = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
        var systemModules = Path.Combine(Environment.SystemDirectory, "WindowsPowerShell", "v1.0", "Modules");
        return programFiles.Length > 0
            ? Path.Combine(programFiles, "WindowsPowerShell", "Modules") + ";" + systemModules
            : systemModules;
    }

    /// <summary>
    /// Inherited variables that make a runtime load code named by the user: .NET profilers and startup hooks,
    /// Node's preload options, Python's module path, the JVM's agent options. An elevated process builds its
    /// environment from HKCU\Environment, which every unelevated program of the same user can write, so an
    /// elevated child must never take them over. Variables the caller sets explicitly still apply.
    /// </summary>
    private static readonly string[] CodeLoadingVariablePrefixes = ["COR_", "CORECLR_", "COMPlus_", "DOTNET_"];

    private static readonly HashSet<string> CodeLoadingVariables = new(StringComparer.OrdinalIgnoreCase)
    {
        "NODE_OPTIONS", "NODE_PATH", "PYTHONPATH", "PYTHONHOME", "PYTHONSTARTUP", "PYTHONUSERBASE",
        "PERL5OPT", "PERL5LIB", "RUBYOPT", "RUBYLIB", "JAVA_TOOL_OPTIONS", "_JAVA_OPTIONS", "JDK_JAVA_OPTIONS",
    };

    private static readonly Regex PythonInterpreterName = new(
        @"^pythonw?(\d+(\.\d+)*)?\.exe$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled);

    /// <summary>
    /// The arguments of a Python interpreter start with <c>-I</c> in front (isolated mode: no user site, no PYTHON*
    /// variables, no current directory on the module path). Any other program, or interpreter options that already
    /// isolate, come back unchanged. Only the interpreter's own options count: an <c>-I</c> after the module, the
    /// <c>-c</c> code or the script is that program's argument (<c>pip install -I x</c> is pip's ignore-installed), so
    /// it must not stop the interpreter from being isolated.
    /// </summary>
    internal static IReadOnlyList<string> IsolatePython(string executablePath, IReadOnlyList<string> arguments) =>
        PythonInterpreterName.IsMatch(Path.GetFileName(executablePath)) && !InterpreterIsIsolated(arguments)
            ? ["-I", .. arguments]
            : arguments;

    /// <summary>True when an option cluster before the first <c>-m</c>, <c>-c</c> or script argument holds <c>-I</c>.</summary>
    private static bool InterpreterIsIsolated(IReadOnlyList<string> arguments)
    {
        for (var i = 0; i < arguments.Count; i++)
        {
            var argument = arguments[i];

            // a script, "-" (stdin) or "--": everything after is the program's
            if (argument.Length < 2 || argument[0] != '-' || argument[1] == '-')
                return false;

            for (var c = 1; c < argument.Length; c++)
            {
                switch (argument[c])
                {
                    case 'I':
                        return true;
                    case 'm' or 'c':
                        return false;
                    case 'W' or 'X' or 'Q':
                        // the rest of the cluster, or the next argument, is this option's value
                        if (c == argument.Length - 1)
                            i++;
                        c = argument.Length;
                        break;
                }
            }
        }

        return false;
    }

    internal static void RemoveCodeLoadingVariables(IDictionary<string, string?> environment)
    {
        var doomed = environment.Keys
            .Where(key => CodeLoadingVariables.Contains(key)
                || CodeLoadingVariablePrefixes.Any(prefix => key.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)))
            .ToList();

        foreach (var key in doomed)
            environment.Remove(key);
    }

    /// <summary>
    /// Chocolatey takes its install root (lib, helpers, extensions: PowerShell it runs as the caller) from
    /// ChocolateyInstall, its tools folder from ChocolateyToolsLocation, and falls back to ChocolateyBinRoot
    /// for that one. All normally come from HKCU\Environment, which any unelevated program of the user can
    /// write, so every inherited Chocolatey variable is dropped. The two folder variables are then set again,
    /// each only to its MACHINE value and only when that is a fully qualified path without variables and
    /// every directory on its chain passes <paramref name="isTrustedDirectory"/>; otherwise it stays unset
    /// and Chocolatey uses its own default.
    /// </summary>
    internal static void ApplyChocolateyInstallRoot(
        IDictionary<string, string?> environment, Func<string, string?> machineVariable, Func<string, bool> isTrustedDirectory)
    {
        foreach (var key in environment.Keys.Where(key => key.StartsWith("Chocolatey", StringComparison.OrdinalIgnoreCase)).ToList())
            environment.Remove(key);

        foreach (var name in new[] { "ChocolateyInstall", "ChocolateyToolsLocation" })
        {
            var folder = machineVariable(name)?.Trim().Trim('"');
            if (string.IsNullOrEmpty(folder) || folder.Contains('%') || !Path.IsPathFullyQualified(folder))
                continue;

            folder = Path.TrimEndingDirectorySeparator(folder);
            if (isTrustedDirectory(folder))
                environment[name] = folder;
        }
    }

    /// <summary>Test seam: supplies the child instead of starting a real process.</summary>
    internal static readonly AsyncLocal<Func<IChildProcess>?> ChildFactoryForTest = new();

    /// <summary>Serialises every launch that inherits handles. The framework's own start lock is private, so
    /// a parallel launch could inherit the write ends of a suspended launch's pipes and that launch's reader
    /// would never see the end of its output. Any launcher that inherits handles must take it too.</summary>
    internal static readonly object ChildStartLock = new();

    /// <summary>Test seam: the stand-in image of a suspended-launch test has no package identity.</summary>
    internal static readonly AsyncLocal<bool> UnpackagedImageForTest = new();

    /// <summary>
    /// Starts the child. The verified winget alias is the one thing never handed to
    /// <see cref="Process.Start()"/>: the alias is a reparse point that can be rewritten between the check
    /// and the launch even while the verified handle is held, so it is started suspended and the image the
    /// system mapped is compared with the pinned, verified target before it may run
    /// (<see cref="SuspendedChildProcess"/>).
    /// </summary>
    private static IChildProcess StartChild(
        ResolvedExecutable executable, ProcessStartInfo startInfo, bool lowPriority, bool pseudoConsole = false,
        bool inJob = false, bool efficiency = false)
    {
        if (pseudoConsole)
        {
            try
            {
                return StartSuspended(executable, startInfo, lowPriority, pseudoConsole: true, efficiency);
            }
            catch (Exception ex) when (ex is not UntrustedToolException)
            {
                // Old Windows or any failure of the console route: the pipe launch below still works, only
                // without the progress bar.
                Diagnostics?.Invoke($"No pseudo console for '{Path.GetFileName(executable.Path)}' ({ex.GetType().Name}: {ex.Message}); using pipes.");
            }
        }

        // The job is what tells a wait for the whole tree when it is over; only the suspended launch has one.
        if (executable.AliasPin is not null || inJob)
            return StartSuspended(executable, startInfo, lowPriority, pseudoConsole: false, efficiency);

        var process = new Process { StartInfo = startInfo };
        try
        {
            // Process.Start hands every inheritable handle of this process to the child. The suspended
            // launch briefly owns inheritable pipe ends, so the two never overlap.
            lock (ChildStartLock)
                process.Start();
        }
        catch
        {
            process.Dispose();
            throw;
        }

        CloseStandardInput(process);

        if (lowPriority)
        {
            // Right after the start rather than at creation, which the managed route cannot express; what
            // the tool starts afterwards inherits it. The process may already be gone or refuse the change,
            // and neither is worth failing a scan for.
            try
            {
                process.PriorityClass = ProcessPriorityClass.BelowNormal;
            }
            catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception)
            {
            }
        }

        if (efficiency)
        {
            // Efficiency mode (EcoQoS) for background work; a refusal is logged once and never fails the run.
            try
            {
                _ = ProcessPowerThrottling.TryEnable(process.SafeHandle, null);
            }
            catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception)
            {
            }
        }

        return new ManagedChildProcess(process);
    }

    /// <summary>
    /// What a launch started right now should get: a scan the user clicked and every background run lower the
    /// priority; only work the app starts by itself (<see cref="BackgroundScope"/>) also gets efficiency mode.
    /// </summary>
    internal static (bool LowPriority, bool Efficiency) LaunchPriority() =>
        (ScanScope.IsActive || BackgroundScope.IsActive, BackgroundScope.IsActive);

    /// <summary>The start through <see cref="SuspendedChildProcess"/>. For the verified alias the image the
    /// system maps is checked against the pinned target; any other executable was resolved and pinned by the
    /// caller already, so only the alias carries that check.</summary>
    private static IChildProcess StartSuspended(
        ResolvedExecutable executable, ProcessStartInfo startInfo, bool lowPriority, bool pseudoConsole,
        bool efficiency)
    {
        if (executable.AliasPin is null)
            return SuspendedChildProcess.Start(startInfo, null, null, lowPriority, pseudoConsole, efficiency);

        var expected = executable.ShimTargetPin is { } targetPin
            ? SuspendedChildProcess.PlainFinalPath(targetPin.SafeFileHandle)
            : null;
        if (expected is null)
            throw new UntrustedToolException(executable.Path, "the verified target cannot be identified");

        // The seam lets a test run an unpackaged stand-in image through the same route; production
        // always demands the App Installer's identity.
        (string Family, string Aumid)? expectedPackage = UnpackagedImageForTest.Value
            ? null
            : (AppExecutionAlias.WingetPackageFamily, AppExecutionAlias.WingetAppUserModelId);

        return SuspendedChildProcess.Start(startInfo, expected, expectedPackage, lowPriority, pseudoConsole, efficiency);
    }
}
