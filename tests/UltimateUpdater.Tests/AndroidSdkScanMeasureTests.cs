using System.Diagnostics;
using System.Net.Http;
using System.IO;
using UltimateUpdater.Services.Processes;
using UltimateUpdater.Services.Sources.DevTools;

namespace UltimateUpdater.Tests;

/// <summary>
/// Opt-in host measurement of the Android SDK scan, read-only: it only lists packages. Does nothing unless
/// the environment variable <c>UU_MEASURE</c> is <c>1</c>. <c>UU_MEASURE_SDK_ROOT</c> names the SDK to list (its
/// <c>cmdline-tools\latest\bin</c> folder must hold <c>android.exe</c> and <c>sdkmanager.bat</c>). Timings and the
/// row sets of both tools go to the test output and are appended to <c>uu-measure-android.txt</c> in the temp folder.
/// </summary>
[Trait("Layer", "Integration")]
public class AndroidSdkScanMeasureTests(Xunit.Abstractions.ITestOutputHelper output)
{
    private static readonly TimeSpan Limit = TimeSpan.FromMinutes(3);

    [Fact]
    public async Task Time_both_listing_tools_and_compare_their_rows()
    {
        if (Environment.GetEnvironmentVariable("UU_MEASURE") != "1"
            || Environment.GetEnvironmentVariable("UU_MEASURE_SDK_ROOT") is not { Length: > 0 } sdkRoot)
        {
            return;
        }

        var bin = Path.Combine(sdkRoot, "cmdline-tools", "latest", "bin");
        var java = Environment.GetEnvironmentVariable("JAVA_HOME");
        // The app has no terminal type, so the tool prints plain text; a developer shell's TERM would colour it.
        var environment = new Dictionary<string, string> { ["TERM"] = "dumb", ["NO_COLOR"] = "1" };
        if (java is { Length: > 0 })
            environment["JAVA_HOME"] = java;
        var source = new AndroidSdkSource(new LoggingService(), new HttpClient());
        var lines = new List<string>();

        var cli = await Time(
            Path.Combine(bin, "android.exe"), [$"--sdk={sdkRoot}", "sdk", "list"], environment);
        var bat = await Time(
            Path.Combine(bin, "sdkmanager.bat"), [$"--sdk_root={sdkRoot}", "--list"], environment);

        foreach (var (name, run) in new[] { ("android.exe sdk list", cli), ("sdkmanager.bat --list", bat) })
        {
            lines.Add($"{name}: {run.Seconds:0.0} s, exit {run.Result.ExitCode}, timedOut {run.Result.TimedOut}, " +
                      $"{run.Result.StandardOutput.Split('\n').Length} stdout lines");
        }

        var cliRows = Rows(source, cli.Result);
        var batRows = Rows(source, bat.Result);
        lines.Add($"rows: android.exe {cliRows.Count}, sdkmanager.bat {batRows.Count}, same set {cliRows.SequenceEqual(batRows)}");
        lines.AddRange(cliRows.Select(row => "  " + row));

        foreach (var line in lines)
            output.WriteLine(line);

        File.AppendAllLines(Path.Combine(Path.GetTempPath(), "uu-measure-android.txt"), lines);
        Assert.Equal(batRows, cliRows);
    }

    private static List<string> Rows(AndroidSdkSource source, ProcessResult result)
    {
        try
        {
            return [.. source.BuildScanResult(result)
                .Select(item => $"{item.Id} {item.InstalledVersion} -> {item.AvailableVersion}")
                .Order(StringComparer.Ordinal)];
        }
        catch (Exception ex)
        {
            var head = result.StandardOutput.Length > 160 ? result.StandardOutput[..160] : result.StandardOutput;
            return [$"scan failed: {ex.GetType().Name}: {ex.Message}; output starts {head.Replace('\u001b', '^').Replace("\r", "").Replace("\n", "\\n")}"];
        }
    }

    private static async Task<(double Seconds, ProcessResult Result)> Time(
        string executable, IReadOnlyList<string> arguments, IReadOnlyDictionary<string, string>? environment)
    {
        var watch = Stopwatch.StartNew();
        var result = await ProcessRunner.RunAsync(executable, arguments, Limit, CancellationToken.None, environment);
        return (watch.Elapsed.TotalSeconds, result);
    }
}
