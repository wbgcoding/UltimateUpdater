using System.Diagnostics;
using System.IO;
using System.Text.Json;
using UltimateUpdater.Services.Platform;

namespace UltimateUpdater.Tests;

/// <summary>
/// Work the app starts by itself runs below normal priority in efficiency mode; a scan the user clicks only gets
/// the lower priority, and every other launch gets neither.
/// </summary>
public class BackgroundScopeTests
{
    private static readonly string Cmd = Path.Combine(Environment.SystemDirectory, "cmd.exe");

    [Fact]
    public async Task The_scope_is_off_by_default_on_inside_and_flows_into_started_work_but_not_back_out()
    {
        Assert.False(BackgroundScope.IsActive);

        using (BackgroundScope.Enter())
        {
            Assert.True(BackgroundScope.IsActive);
            Assert.True(await Task.Run(() => BackgroundScope.IsActive));
            await Task.Delay(1);
            Assert.True(BackgroundScope.IsActive);
        }

        Assert.False(BackgroundScope.IsActive);
    }

    [Fact]
    public void Nested_scopes_leave_the_outer_one_active()
    {
        using (BackgroundScope.Enter())
        {
            using (BackgroundScope.Enter())
                Assert.True(BackgroundScope.IsActive);

            Assert.True(BackgroundScope.IsActive);
        }

        Assert.False(BackgroundScope.IsActive);
    }

    [Fact]
    public async Task Suppress_ends_the_mark_for_the_work_started_inside_it_and_restores_it_after()
    {
        using (BackgroundScope.Enter())
        {
            using (BackgroundScope.Suppress())
            {
                Assert.False(BackgroundScope.IsActive);
                Assert.False(await Task.Run(() => BackgroundScope.IsActive));
            }

            Assert.True(BackgroundScope.IsActive);
        }
    }

    [Fact]
    public async Task A_scope_entered_inside_an_async_method_does_not_leak_to_its_caller()
    {
        await EnterAndAwaitAsync();

        Assert.False(BackgroundScope.IsActive);
    }

    private static async Task EnterAndAwaitAsync()
    {
        using var scope = BackgroundScope.Enter();
        await Task.Delay(1);
        Assert.True(BackgroundScope.IsActive);
    }

    [Fact]
    public void A_launch_outside_every_scope_gets_neither_the_low_priority_nor_the_efficiency_mode()
    {
        Assert.Equal((false, false), ProcessRunner.LaunchPriority());
    }

    [Fact]
    public void A_launch_inside_the_background_scope_gets_both()
    {
        using (BackgroundScope.Enter())
            Assert.Equal((true, true), ProcessRunner.LaunchPriority());
    }

    [Fact]
    public void A_launch_inside_only_the_scan_scope_gets_the_low_priority_without_efficiency_mode()
    {
        using (ScanScope.Enter())
            Assert.Equal((true, false), ProcessRunner.LaunchPriority());
    }

    [Fact]
    public void The_background_scope_inside_the_scan_scope_still_gets_both()
    {
        using (ScanScope.Enter())
        using (BackgroundScope.Enter())
            Assert.Equal((true, true), ProcessRunner.LaunchPriority());
    }

    [Fact]
    public void A_job_sent_to_the_worker_carries_its_background_flag_and_defaults_to_off()
    {
        var options = new JsonSerializerOptions { PropertyNamingPolicy = JsonNamingPolicy.CamelCase };

        var background = JsonSerializer.Deserialize<ElevatedJob>("""{"id":"a","kind":"cleanup","background":true}""", options);
        var plain = JsonSerializer.Deserialize<ElevatedJob>("""{"id":"b","kind":"cleanup"}""", options);

        Assert.True(background!.Background);
        Assert.False(plain!.Background);
    }

    [Fact]
    [Trait("Layer", "Integration")]
    public async Task A_child_started_inside_the_scope_runs_and_the_efficiency_call_works_on_windows_11()
    {
        using var executable = new ResolvedExecutable(Cmd, null);

        using (BackgroundScope.Enter())
        {
            var result = await ProcessRunner.RunResolvedAsync(
                executable, ["/c", "exit 0"], TimeSpan.FromSeconds(60), CancellationToken.None, null, null, null, null, false);
            Assert.Equal(0, result.ExitCode);
        }

        if (!OperatingSystem.IsWindowsVersionAtLeast(10, 0, 22000))
            return;

        var info = new ProcessStartInfo(Cmd)
        {
            CreateNoWindow = true,
            UseShellExecute = false,
            RedirectStandardOutput = true,
        };
        info.ArgumentList.Add("/c");
        info.ArgumentList.Add("ping -n 3 127.0.0.1 >nul");
        using var child = Process.Start(info)!;
        try
        {
            Assert.True(ProcessPowerThrottling.TryEnable(child.SafeHandle, null));
        }
        finally
        {
            child.Kill(entireProcessTree: true);
            child.WaitForExit();
        }
    }
}
