using System.Text;

namespace UltimateUpdater.Tests;

/// <summary>An elevated Python never loads the user's site-packages (a .pth file there runs code), PYTHON* variables or the current directory.</summary>
public class ElevatedPythonIsolationTests
{
    private static System.Diagnostics.ProcessStartInfo BuildFor(string path, bool elevated, IReadOnlyDictionary<string, string>? environment = null) =>
        ProcessRunner.BuildStartInfo(
            new ResolvedExecutable(path, null), ["-m", "pip", "list"], environment, Encoding.UTF8, elevated, () => null, _ => true,
            machineVariable: _ => null);

    [Theory]
    [InlineData(@"C:\Program Files\Python312\python.exe")]
    [InlineData(@"C:\Python\python3.exe")]
    [InlineData(@"C:\Python\python3.12.exe")]
    [InlineData(@"C:\Python\pythonw.exe")]
    public void An_elevated_python_starts_isolated_without_the_user_site(string path)
    {
        Environment.SetEnvironmentVariable("PYTHONSTARTUP", @"C:\planted\start.py");
        try
        {
            var elevated = BuildFor(path, elevated: true);

            Assert.Equal(["-I", "-m", "pip", "list"], elevated.ArgumentList);
            Assert.Equal("1", elevated.Environment["PYTHONNOUSERSITE"]);
            Assert.False(elevated.Environment.ContainsKey("PYTHONSTARTUP"));
        }
        finally
        {
            Environment.SetEnvironmentVariable("PYTHONSTARTUP", null);
        }
    }

    [Fact]
    public void An_unelevated_python_and_any_other_elevated_tool_are_left_alone()
    {
        var unelevated = BuildFor(@"C:\Python\python.exe", elevated: false);
        var other = BuildFor(@"C:\Windows\System32\cmd.exe", elevated: true);

        Assert.Equal(["-m", "pip", "list"], unelevated.ArgumentList);
        Assert.False(unelevated.Environment.ContainsKey("PYTHONNOUSERSITE"));
        Assert.Equal(["-m", "pip", "list"], other.ArgumentList);
    }
}
