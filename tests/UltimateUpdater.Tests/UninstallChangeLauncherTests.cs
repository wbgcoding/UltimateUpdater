using System.Runtime.InteropServices;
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
    [InlineData("x　y")]
    [InlineData("")]
    public void The_arguments_survive_a_round_trip_through_the_windows_split(string argument)
    {
        IReadOnlyList<string> arguments = ["/f", argument, "{12345678-ABCD-4EF0-9A1B-0123456789AB}"];

        var line = UninstallChangeLauncher.JoinArguments(arguments);

        Assert.Equal(arguments, UninstallCommandLine.SplitArguments(line));

        // The program that is started splits the line with the real shell32 routine; the first entry is the dummy program name.
        Assert.Equal(["prog", .. arguments], ShellSplit("prog " + line));
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr CommandLineToArgvW(string commandLine, out int argumentCount);

    [DllImport("kernel32.dll")]
    private static extern IntPtr LocalFree(IntPtr memory);

    private static string[] ShellSplit(string commandLine)
    {
        var list = CommandLineToArgvW(commandLine, out var count);
        Assert.NotEqual(IntPtr.Zero, list);
        try
        {
            var result = new string[count];
            for (var i = 0; i < count; i++)
                result[i] = Marshal.PtrToStringUni(Marshal.ReadIntPtr(list, i * IntPtr.Size)) ?? string.Empty;

            return result;
        }
        finally
        {
            LocalFree(list);
        }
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

        Assert.False((await UninstallChangeLauncher.RunAsync(removal, logging, CancellationToken.None)).Started);
        Assert.False((await UninstallChangeLauncher.RunAsync(elevated, logging, CancellationToken.None)).Started);
        Assert.False((await UninstallChangeLauncher.RunAsync(relative, logging, CancellationToken.None)).Started);
        Assert.False((await UninstallChangeLauncher.RunAsync(new UninstallPlan { Method = UninstallMethod.Refused }, logging, CancellationToken.None)).Started);
    }
}
