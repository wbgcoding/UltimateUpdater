using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using UltimateUpdater.Services.Platform;
using UltimateUpdater.Services.Processes;

namespace UltimateUpdater.Tests;

/// <summary>
/// A tool the app starts for a background run (and whatever that tool starts in turn) carries the low priority, and
/// the efficiency-mode state is looked at on both. A plain launch carries neither.
/// </summary>
[Trait("Layer", "Integration")]
public class BackgroundPriorityInheritanceTests
{
    private static readonly string Cmd = Path.Combine(Environment.SystemDirectory, "cmd.exe");

    [StructLayout(LayoutKind.Sequential)]
    private struct PowerThrottlingState
    {
        public uint Version;
        public uint ControlMask;
        public uint StateMask;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetProcessInformation(
        SafeHandle process, int informationClass, ref PowerThrottlingState information, uint size);

    private static bool? EfficiencyMode(Process process)
    {
        var state = new PowerThrottlingState { Version = 1 };
        return GetProcessInformation(process.SafeHandle, 4, ref state, (uint)Marshal.SizeOf<PowerThrottlingState>())
            ? (state.StateMask & 1) != 0
            : null;
    }

    /// <summary>Runs <c>cmd /c ping</c> (cmd is the tool, ping its child) and reads both while it runs.</summary>
    private static async Task<(ProcessPriorityClass? Tool, ProcessPriorityClass? Child, bool? ToolEco, bool? ChildEco)> Observe(bool background)
    {
        using var executable = new ResolvedExecutable(Cmd, null);
        var marker = background ? "127.0.0.2" : "127.0.0.3";
        ProcessPriorityClass? tool = null, child = null;
        bool? toolEco = null, childEco = null;

        using var scope = background ? BackgroundScope.Enter() : null;
        var run = ProcessRunner.RunResolvedAsync(
            executable, ["/c", $"ping -n 8 {marker} >nul"], TimeSpan.FromSeconds(60), CancellationToken.None,
            null, null, null, null, false);

        var deadline = DateTime.UtcNow.AddSeconds(6);
        while (DateTime.UtcNow < deadline && child is null)
        {
            await Task.Delay(100);
            foreach (var ping in Process.GetProcessesByName("PING"))
            {
                using (ping)
                {
                    try
                    {
                        if (!CommandLineOf(ping).Contains(marker, StringComparison.Ordinal))
                            continue;

                        child = ping.PriorityClass;
                        childEco = EfficiencyMode(ping);
                        var parent = ParentOf(ping);
                        if (parent is not null)
                        {
                            using (parent)
                            {
                                tool = parent.PriorityClass;
                                toolEco = EfficiencyMode(parent);
                            }
                        }
                    }
                    catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception)
                    {
                    }
                }
            }
        }

        _ = await run;
        return (tool, child, toolEco, childEco);
    }

    [Fact]
    public async Task A_background_launch_and_its_child_run_below_normal_a_plain_launch_does_not()
    {
        // The test run itself may sit below normal (a queued build slot does that); children inherit it, which would hide the difference.
        using var self = Process.GetCurrentProcess();
        var original = self.PriorityClass;
        self.PriorityClass = ProcessPriorityClass.Normal;
        (ProcessPriorityClass? Tool, ProcessPriorityClass? Child, bool? ToolEco, bool? ChildEco) plain, background;
        try
        {
            plain = await Observe(background: false);
            background = await Observe(background: true);
        }
        finally
        {
            self.PriorityClass = original;
        }

        var note = $"background: tool={background.Tool} (eco {background.ToolEco}) child={background.Child} (eco {background.ChildEco})"
            + $" | plain: tool={plain.Tool} (eco {plain.ToolEco}) child={plain.Child} (eco {plain.ChildEco})";
        var path = Environment.GetEnvironmentVariable("UU_PERF_FILE");
        if (!string.IsNullOrEmpty(path))
            File.AppendAllText(path, "priority " + note + Environment.NewLine);

        Assert.True(background.Child is not null, "the ping child was never seen. " + note);
        Assert.Equal(ProcessPriorityClass.BelowNormal, background.Tool);
        Assert.Equal(ProcessPriorityClass.BelowNormal, background.Child);
        Assert.Equal(ProcessPriorityClass.Normal, plain.Tool);
        Assert.Equal(ProcessPriorityClass.Normal, plain.Child);
        Assert.NotEqual(true, plain.ToolEco);
        Assert.NotEqual(true, plain.ChildEco);
        if (OperatingSystem.IsWindowsVersionAtLeast(10, 0, 22000))
            Assert.True(background.ToolEco, "the tool itself runs in efficiency mode. " + note);
    }

    private static string CommandLineOf(Process process)
    {
        using var searcher = new System.Management.ManagementObjectSearcher(
            $"SELECT CommandLine FROM Win32_Process WHERE ProcessId = {process.Id}");
        foreach (var item in searcher.Get())
            return item["CommandLine"] as string ?? string.Empty;
        return string.Empty;
    }

    private static Process? ParentOf(Process process)
    {
        using var searcher = new System.Management.ManagementObjectSearcher(
            $"SELECT ParentProcessId FROM Win32_Process WHERE ProcessId = {process.Id}");
        foreach (var item in searcher.Get())
        {
            try
            {
                return Process.GetProcessById(Convert.ToInt32(item["ParentProcessId"]));
            }
            catch (ArgumentException)
            {
                return null;
            }
        }

        return null;
    }
}
