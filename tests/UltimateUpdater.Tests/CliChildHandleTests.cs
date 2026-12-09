using System.IO;
using System.Text;
using UltimateUpdater.Services.Cli;
using UltimateUpdater.Services.Processes;

namespace UltimateUpdater.Tests;

/// <summary>A tool the command line starts gets no input and none of the caller's output handles.</summary>
public sealed class CliChildHandleTests
{
    private static readonly string Cmd = Path.Combine(Environment.SystemDirectory, "cmd.exe");

    [Fact]
    public void A_child_launch_redirects_standard_input_so_the_callers_stays_out_of_reach()
    {
        using var executable = new ResolvedExecutable(Cmd, null);

        var info = ProcessRunner.BuildStartInfo(executable, ["/c", "exit 0"], null, Encoding.UTF8, elevated: false);

        Assert.True(info.RedirectStandardInput);
        Assert.True(info.RedirectStandardOutput);
        Assert.True(info.RedirectStandardError);
    }

    [Trait("Layer", "Integration")]
    [Fact]
    public async Task A_tool_that_reads_standard_input_meets_end_of_file_at_once()
    {
        using var executable = new ResolvedExecutable(Cmd, null);

        // findstr reads until end of file: a pipe left open would hold it until the timeout.
        var result = await ProcessRunner.RunResolvedAsync(
            executable, ["/c", "findstr x"], TimeSpan.FromSeconds(30), CancellationToken.None, null, null, null, null, false);

        Assert.False(result.TimedOut);
        Assert.NotEqual(0, result.ExitCode);
    }

    [Trait("Layer", "Integration")]
    [Fact]
    public void An_inheritable_handle_stops_being_inheritable()
    {
        var path = Path.Combine(Path.GetTempPath(), "uu-handle-" + Guid.NewGuid().ToString("N"));
        try
        {
            using var stream = new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.Inheritable);
            var handle = stream.SafeFileHandle.DangerousGetHandle();
            Assert.True(CliConsole.IsInheritable(handle));

            Assert.True(CliConsole.MakeNotInheritable(handle));

            Assert.False(CliConsole.IsInheritable(handle));
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    public void An_invalid_handle_is_left_alone(long value)
    {
        Assert.False(CliConsole.MakeNotInheritable(new IntPtr(value)));
    }
}
