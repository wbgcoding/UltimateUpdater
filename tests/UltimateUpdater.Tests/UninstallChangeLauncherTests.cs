using UltimateUpdater.Services.Uninstall;

namespace UltimateUpdater.Tests;

public class UninstallChangeLauncherTests
{
    [Theory]
    [InlineData("/modify")]
    [InlineData("a b")]
    [InlineData("say \"hi\"")]
    [InlineData("C:\\Program Files\\Foo\\")]
    [InlineData("C:\\dir with space\\\\")]
    [InlineData("tail\\\\\"quote")]
    [InlineData("")]
    public void The_arguments_survive_a_round_trip_through_the_windows_split(string argument)
    {
        IReadOnlyList<string> arguments = ["/f", argument, "{12345678-ABCD-4EF0-9A1B-0123456789AB}"];

        var line = UninstallChangeLauncher.JoinArguments(arguments);

        Assert.Equal(arguments, UninstallCommandLine.SplitArguments(line));
    }

    [Fact]
    public void The_start_goes_to_one_absolute_program_with_no_shell_in_between()
    {
        var plan = new UninstallPlan
        {
            Method = UninstallMethod.Change, Executable = @"C:\Program Files\Foo\setup.exe", Arguments = ["/modify", "a b"], Interactive = true,
        };

        var start = UninstallChangeLauncher.BuildStartInfo(plan);

        Assert.Equal(plan.Executable, start.FileName);
        Assert.Equal("/modify \"a b\"", start.Arguments);
        Assert.Equal(@"C:\Program Files\Foo", start.WorkingDirectory);
    }

    [Fact]
    public async Task A_plan_that_is_not_a_change_or_repair_or_is_elevated_is_never_started()
    {
        var logging = new LoggingService(_ => { });
        var removal = new UninstallPlan { Method = UninstallMethod.QuietString, Executable = @"C:\Windows\System32\notepad.exe" };
        var elevated = new UninstallPlan { Method = UninstallMethod.Change, Executable = @"C:\Windows\System32\notepad.exe", Elevated = true };
        var relative = new UninstallPlan { Method = UninstallMethod.Change, Executable = "notepad.exe" };

        Assert.False(await UninstallChangeLauncher.RunAsync(removal, logging, CancellationToken.None));
        Assert.False(await UninstallChangeLauncher.RunAsync(elevated, logging, CancellationToken.None));
        Assert.False(await UninstallChangeLauncher.RunAsync(relative, logging, CancellationToken.None));
        Assert.False(await UninstallChangeLauncher.RunAsync(new UninstallPlan { Method = UninstallMethod.Refused }, logging, CancellationToken.None));
    }
}
