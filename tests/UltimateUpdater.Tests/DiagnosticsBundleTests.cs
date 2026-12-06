using System.IO.Compression;
using System.Text;
using UltimateUpdater.Models.Settings;
using UltimateUpdater.ViewModels.Popups;

namespace UltimateUpdater.Tests;

/// <summary>The diagnostics package: exactly four parts, no user path in any of them, a zip that holds what the preview shows, a capped log, and nothing written before the user picks a path.</summary>
public class DiagnosticsBundleTests : IDisposable
{
    private readonly string _tempDir = Directory.CreateTempSubdirectory("uu-diagnostics-").FullName;

    public void Dispose() => Directory.Delete(_tempDir, true);

    private static DiagnosticsInput Input(
        AppSettings? settings = null, IReadOnlyList<DiagnosticsSourceInfo>? sources = null, IReadOnlyList<string>? log = null) =>
        new("2.4.1", false, "default", "10.0.26100.4652", "X64", ".NET 10.0.0", "de", "dark",
            sources ?? [new DiagnosticsSourceInfo("winget", true, ProviderScanState.Done, 4, null, null)],
            settings ?? new AppSettings(),
            log ?? ["10:00:00 I start"]);

    [Fact]
    public void Bundle_has_exactly_four_parts()
    {
        var parts = DiagnosticsBundle.Collect(Input());

        Assert.Equal(
            [DiagnosticsBundle.SystemFileName, DiagnosticsBundle.SourcesFileName, DiagnosticsBundle.SettingsFileName, DiagnosticsBundle.LogFileName],
            parts.Select(part => part.FileName));
        Assert.Equal(["system.txt", "sources.txt", "settings.json", "log.txt"], parts.Select(part => part.FileName));
        Assert.All(parts, part => Assert.False(string.IsNullOrWhiteSpace(part.Content)));
    }

    [Fact]
    public void System_part_names_the_runtime_install_kind_and_data_folder_kind_without_a_path()
    {
        var system = DiagnosticsBundle.Collect(Input() with { DataFolderKind = "moved" })[0].Content;

        Assert.Contains("App version: 2.4.1", system);
        Assert.Contains("Install kind: installed", system);
        Assert.Contains("Data folder: moved", system);
        Assert.Contains("Windows: 10.0.26100.4652", system);
        Assert.Contains(".NET runtime: .NET 10.0.0", system);
        Assert.DoesNotContain(@":\", system);
    }

    [Fact]
    public void Sources_part_states_enabled_result_rows_and_the_condensed_failure()
    {
        var sources = new[]
        {
            new DiagnosticsSourceInfo("winget", true, ProviderScanState.Done, 4, TimeSpan.FromSeconds(2.5), null),
            new DiagnosticsSourceInfo("scoop", true, ProviderScanState.Error, 0, null, "scoop crashed\r\nwith a long\r\nmessage (exit code 5)"),
            new DiagnosticsSourceInfo("npm", true, ProviderScanState.NotInstalled, 0, null, null),
            new DiagnosticsSourceInfo("pip", false, null, 0, null, null),
        };

        var text = DiagnosticsBundle.Collect(Input(sources: sources))[1].Content;

        Assert.Contains("winget: enabled, last scan ok, 4 rows, 2.5 s", text);
        Assert.Contains("scoop: enabled, last scan failed, 0 rows", text);
        Assert.Contains("npm: enabled, last scan absent", text);
        Assert.Contains("pip: disabled, last scan not scanned", text);
        Assert.Contains("scoop crashed", text);
        Assert.DoesNotContain("\r\n    with", text);
    }

    [Fact]
    public void No_user_profile_path_in_any_part()
    {
        var settings = new AppSettings();
        settings.CleanupPermanentlyExcludedPaths.Add(@"C:\Users\Someone\Documents\keep.txt");
        settings.PersistentFailures[@"winget:C:\Users\Someone\pkg"] = new PersistentFailureRecord
        {
            Signature = "x",
            LastErrorText = @"Could not write C:\Users\Someone\AppData\Local\Temp\a.msi",
        };
        settings.CleanupProfiles.Add(new UltimateUpdater.Services.Cleanup.CleanupProfile { Id = "user:1", Name = @"D:\Users\Someone\profile" });

        var sources = new[]
        {
            new DiagnosticsSourceInfo("scoop", true, ProviderScanState.Error, 0, null, @"failed to open C:\Users\Someone\scoop\apps (exit code 1)"),
        };
        var log = new[]
        {
            @"2026-12-06 10:00:00 W copy C:\Users\Someone\Documents\a.txt not found",
            @"2026-12-06 10:00:01 W same with forward slashes C:/Users/Someone/Documents/b.txt",
        };

        var parts = DiagnosticsBundle.Collect(Input(settings, sources, log));

        foreach (var part in parts)
        {
            Assert.DoesNotContain("Someone", part.Content);
            Assert.DoesNotContain(@"C:\Users\", part.Content, StringComparison.OrdinalIgnoreCase);
        }

        Assert.Contains("%USERPROFILE%", parts[2].Content);
        Assert.Contains("%USERPROFILE%", parts[3].Content);
    }

    [Fact]
    public void The_current_user_name_is_replaced_in_a_path_outside_the_profile()
    {
        var user = Environment.UserName;
        if (user.Length < 3)
            return; // a short user name is deliberately not replaced

        var parts = DiagnosticsBundle.Collect(Input(log: [$@"10:00:00 W opened D:\Share\{user}\notes.txt"]));

        Assert.DoesNotContain(user, parts[3].Content, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Log_part_is_capped()
    {
        var lines = Enumerable.Range(1, DiagnosticsBundle.MaxLogLines + 500).Select(i => $"10:00:00 I line {i}").ToList();

        var log = DiagnosticsBundle.Collect(Input(log: lines))[3].Content;
        var kept = log.Split(Environment.NewLine, StringSplitOptions.RemoveEmptyEntries);

        Assert.Equal(DiagnosticsBundle.MaxLogLines, kept.Length);
        Assert.Equal("10:00:00 I line 501", kept[0]);
        Assert.Equal($"10:00:00 I line {DiagnosticsBundle.MaxLogLines + 500}", kept[^1]);
    }

    [Fact]
    public void Zip_contains_what_the_preview_shows()
    {
        var parts = DiagnosticsBundle.Collect(Input(log: ["10:00:00 I umlaut ä ö ü and a dash-free line"]));
        var path = Path.Combine(_tempDir, "out.zip");

        DiagnosticsBundle.WriteZip(parts, path);

        using var zip = ZipFile.OpenRead(path);
        Assert.Equal(parts.Select(part => part.FileName), zip.Entries.Select(entry => entry.FullName));
        foreach (var part in parts)
        {
            using var stream = zip.GetEntry(part.FileName)!.Open();
            using var memory = new MemoryStream();
            stream.CopyTo(memory);
            Assert.Equal(Encoding.UTF8.GetBytes(part.Content), memory.ToArray());
        }

        Assert.False(File.Exists(path + ".tmp"));
    }

    [Fact]
    public void The_preview_saves_the_same_parts_only_after_a_path_is_picked()
    {
        var parts = DiagnosticsBundle.Collect(Input());
        var path = Path.Combine(_tempDir, "picked.zip");
        var viewModel = new DiagnosticsPreviewViewModel(parts, new LoggingService(_ => { }))
        {
            PathPicker = _ => null,
        };

        viewModel.SaveCommand.Execute(null);

        Assert.False(File.Exists(path));
        Assert.False(viewModel.HasSaved);
        Assert.Empty(Directory.GetFiles(_tempDir));

        string? offered = null;
        viewModel.PathPicker = name => { offered = name; return path; };
        viewModel.SaveCommand.Execute(null);

        Assert.Matches(@"^UltimateUpdater-diagnostics-\d{8}-\d{4}\.zip$", offered);
        Assert.True(File.Exists(path));
        Assert.True(viewModel.HasSaved);
        Assert.Equal(parts.Select(part => part.Content), viewModel.Parts.Select(part => part.Content));
    }

    [Fact]
    public void A_save_into_a_missing_folder_is_reported_and_leaves_nothing()
    {
        var parts = DiagnosticsBundle.Collect(Input());
        var viewModel = new DiagnosticsPreviewViewModel(parts, new LoggingService(_ => { }))
        {
            PathPicker = _ => Path.Combine(_tempDir, "missing", "out.zip"),
        };

        viewModel.SaveCommand.Execute(null);

        Assert.True(viewModel.HasFailed);
        Assert.False(viewModel.HasSaved);
        Assert.Empty(Directory.GetFileSystemEntries(_tempDir));
    }
}
