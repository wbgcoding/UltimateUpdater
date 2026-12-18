using System.IO.Compression;
using System.Text;
using UltimateUpdater.Services.Cleanup;
using UltimateUpdater.Services.Cleanup.CustomTasks;

namespace UltimateUpdater.Tests;

public sealed class CustomCleanupTaskStoreTests : IDisposable
{
    private readonly string _tempDir = Directory.CreateTempSubdirectory("uu-custom-tasks-test-").FullName;

    public void Dispose()
    {
        try { Directory.Delete(_tempDir, recursive: true); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    [Fact]
    public void Save_and_reload_round_trip_every_field()
    {
        var storage = new FileSettings(_tempDir);
        var store = storage.NewStore(storage.Open());
        var task = new CustomCleanupTask
        {
            Id = Guid.NewGuid(),
            Name = "Archiv für Berichte",
            SourceFolder = @"D:\Berichte",
            IncludeSubfolders = false,
            AgeValue = 15,
            AgeUnit = CustomTaskAgeUnit.Hours,
            NamePatterns = "*.pdf;*.tmp",
            LargerThanBytes = 5_000_000,
            SmallerThanBytes = 5_000_000_000,
            Action = CustomTaskAction.Move,
            DestinationFolder = @"D:\Archiv",
            Zip = CustomTaskZipMode.OneArchive,
            CompressionLevel = CompressionLevel.SmallestSize,
            NamePattern = "{task}-{yyyy}",
            RemoveEmptySubfolders = true,
            CreatedAt = new DateTimeOffset(2025, 5, 12, 14, 30, 0, TimeSpan.FromHours(2))
        };

        Assert.Null(store.Save(task));

        var reloaded = storage.NewStore(storage.Open());
        var saved = Assert.Single(reloaded.All());
        Assert.Equal(task.Id, saved.Id);
        Assert.Equal(task.Name, saved.Name);
        Assert.Equal(task.SourceFolder, saved.SourceFolder);
        Assert.Equal(task.IncludeSubfolders, saved.IncludeSubfolders);
        Assert.Equal(task.AgeValue, saved.AgeValue);
        Assert.Equal(task.AgeUnit, saved.AgeUnit);
        Assert.Equal(task.NamePatterns, saved.NamePatterns);
        Assert.Equal(task.LargerThanBytes, saved.LargerThanBytes);
        Assert.Equal(task.SmallerThanBytes, saved.SmallerThanBytes);
        Assert.Null(saved.LegacyFilter);
        Assert.Null(saved.LegacySizeBytes);
        Assert.Equal(task.Action, saved.Action);
        Assert.Equal(task.DestinationFolder, saved.DestinationFolder);
        Assert.Equal(task.Zip, saved.Zip);
        Assert.Equal(task.CompressionLevel, saved.CompressionLevel);
        Assert.Equal(task.NamePattern, saved.NamePattern);
        Assert.Equal(task.RemoveEmptySubfolders, saved.RemoveEmptySubfolders);
        Assert.True(task.CreatedAt.EqualsExact(saved.CreatedAt));
        Assert.Equal(saved.Name, reloaded.Find(saved.Id)?.Name);
    }

    [Fact]
    public void Reset_clears_tasks()
    {
        var storage = new FileSettings(_tempDir);
        var settings = storage.Open();
        var store = storage.NewStore(settings);
        Assert.Null(store.Save(NewTask()));

        settings.Reset();
        settings.Save();

        Assert.Empty(store.All());
        Assert.Empty(storage.NewStore(storage.Open()).All());
    }

    [Fact]
    public void Normalize_drops_broken_entries_and_clamps_numbers()
    {
        var storage = new FileSettings(_tempDir)
        {
            Json = """
            {
              "customCleanupTasks": [
                null,
                {"sourceFolder":"D:\\NoId"},
                {"id":"11111111-1111-1111-1111-111111111111","sourceFolder":" "},
                {"id":"22222222-2222-2222-2222-222222222222","sourceFolder":null},
                {"id":"33333333-3333-3333-3333-333333333333","sourceFolder":"D:\\Logs",
                 "ageValue":-10,"largerThanBytes":-25,"smallerThanBytes":-1,"ageUnit":99,"action":99,"zip":99,"compressionLevel":99},
                {"id":"44444444-4444-4444-4444-444444444444","sourceFolder":"D:\\Reports",
                 "ageValue":100001,"smallerThanBytes":42}
              ]
            }
            """
        };

        var tasks = storage.NewStore(storage.Open()).All();
        Assert.Collection(tasks, low =>
        {
            Assert.Equal(@"D:\Logs", low.SourceFolder);
            Assert.Equal(0, low.AgeValue);
            Assert.Equal(0L, low.LargerThanBytes);
            Assert.Equal(0L, low.SmallerThanBytes);
            Assert.Equal(string.Empty, low.NamePatterns);
            Assert.Equal(CustomTaskAgeUnit.Days, low.AgeUnit);
            Assert.Equal(CustomTaskAction.RecycleBin, low.Action);
            Assert.Equal(CustomTaskZipMode.None, low.Zip);
            Assert.Equal(CompressionLevel.Optimal, low.CompressionLevel);
        }, high =>
        {
            Assert.Equal(@"D:\Reports", high.SourceFolder);
            Assert.Equal(100000, high.AgeValue);
            Assert.Equal(42L, high.SmallerThanBytes);
            Assert.Null(high.LargerThanBytes);
        });
    }

    [Fact]
    public void Tasks_without_conditions_stay_without_conditions()
    {
        var storage = new FileSettings(_tempDir)
        {
            Json = """
            {"customCleanupTasks":[{"id":"55555555-5555-5555-5555-555555555555","sourceFolder":"D:\\Logs"}]}
            """
        };

        var task = Assert.Single(storage.NewStore(storage.Open()).All());
        Assert.False(task.IsFiltered);
        Assert.Null(task.AgeValue);
        Assert.Null(task.LargerThanBytes);
        Assert.Null(task.SmallerThanBytes);
    }

    [Theory]
    [InlineData("All", 0, null, null, null, "")]
    [InlineData("OlderThan", 0, 14, null, null, "")]
    [InlineData("NamePattern", 0, null, null, null, "*.pdf;*.tmp")]
    [InlineData("LargerThan", 3, null, 5_000_000L, null, "")]
    [InlineData("SmallerThan", 3, null, null, 5_000_000L, "")]
    public void A_version_3_file_with_the_old_single_filter_becomes_the_matching_conditions(
        string filter, int ageValue, int? expectedAge, long? expectedLarger, long? expectedSmaller, string expectedNames)
    {
        // The old model always wrote every field: the age value and the name patterns stay behind when another filter is chosen.
        var oldAge = filter == "OlderThan" ? 14 : ageValue;
        var storage = new FileSettings(_tempDir)
        {
            Json = $$"""
            {
              "schemaVersion": 3,
              "customCleanupTasks": [
                {"id":"66666666-6666-6666-6666-666666666666","name":"Old","sourceFolder":"D:\\Logs",
                 "filter":{{(int)Enum.Parse<CustomTaskFilterKind>(filter)}},"ageValue":{{oldAge}},"ageUnit":1,"namePatterns":"*.pdf;*.tmp","sizeBytes":5000000}
              ]
            }
            """
        };

        var settings = storage.Open();
        var task = Assert.Single(storage.NewStore(settings).All());
        Assert.Equal(expectedAge, task.AgeValue);
        Assert.Equal(CustomTaskAgeUnit.Hours, task.AgeUnit);
        Assert.Equal(expectedLarger, task.LargerThanBytes);
        Assert.Equal(expectedSmaller, task.SmallerThanBytes);
        Assert.Equal(filter == "NamePattern" ? expectedNames : string.Empty, task.NamePatterns);
        Assert.Equal(expectedAge is not null || expectedLarger is not null || expectedSmaller is not null || expectedNames.Length > 0, task.IsFiltered);
        Assert.Null(task.LegacyFilter);
        Assert.Null(task.LegacySizeBytes);
        Assert.Equal(UltimateUpdater.Models.Settings.AppSettings.CurrentSchemaVersion, settings.Current.SchemaVersion);
    }

    [Fact]
    public void A_migrated_task_is_written_in_the_new_format_only()
    {
        var storage = new FileSettings(_tempDir)
        {
            Json = """
            {"schemaVersion":3,"customCleanupTasks":[{"id":"77777777-7777-7777-7777-777777777777","name":"Old","sourceFolder":"D:\\Logs",
             "filter":3,"ageValue":0,"sizeBytes":1048576}]}
            """
        };
        var settings = storage.Open();
        var store = storage.NewStore(settings);
        var task = Assert.Single(store.All());
        Assert.Null(store.Save(task));

        var json = storage.Json!;
        Assert.DoesNotContain("\"filter\"", json);
        Assert.DoesNotContain("sizeBytes", json);
        var reloaded = Assert.Single(storage.NewStore(storage.Open()).All());
        Assert.Equal(1048576L, reloaded.LargerThanBytes);
        Assert.Null(reloaded.AgeValue);
        Assert.Null(reloaded.SmallerThanBytes);
    }

    [Fact]
    public void Normalize_replaces_a_null_task_list()
    {
        var storage = new FileSettings(_tempDir) { Json = """{"customCleanupTasks":null}""" };
        Assert.Empty(storage.NewStore(storage.Open()).All());
    }

    [Fact]
    public void Delete_removes_the_task_from_every_profile()
    {
        var storage = new FileSettings(_tempDir);
        var settings = storage.Open();
        var store = storage.NewStore(settings);
        var task = NewTask();
        Assert.Null(store.Save(task));
        var selectionId = "custom:" + task.Id;
        settings.Current.CleanupProfiles =
        [
            new() { Id = CleanupProfileIds.NewUserId(), Name = "First", Selection = new() { [selectionId] = true, ["user-temp"] = true } },
            new() { Id = CleanupProfileIds.NewUserId(), Name = "Second", Selection = new() { [selectionId] = false } }
        ];
        var changeCount = 0;
        store.Changed += (_, _) => changeCount++;

        Assert.True(store.Delete(task.Id));
        Assert.False(store.Delete(task.Id));

        var reloaded = storage.Open();
        Assert.Equal(1, changeCount);
        Assert.Null(storage.NewStore(reloaded).Find(task.Id));
        Assert.Equal(2, reloaded.Current.CleanupProfiles.Count);
        Assert.All(reloaded.Current.CleanupProfiles, profile => Assert.False(profile.Selection.ContainsKey(selectionId)));
        Assert.True(reloaded.Current.CleanupProfiles[0].Selection["user-temp"]);
    }

    [Fact]
    public void Save_of_a_changed_definition_unticks_the_task_in_every_profile_but_a_rename_does_not()
    {
        var storage = new FileSettings(_tempDir);
        var settings = storage.Open();
        var store = storage.NewStore(settings);
        var task = NewTask();
        Assert.Null(store.Save(task));
        var selectionId = "custom:" + task.Id;
        settings.Current.CleanupProfiles =
        [
            new() { Id = CleanupProfileIds.NewUserId(), Name = "First", Selection = new() { [selectionId] = true, ["user-temp"] = true } },
            new() { Id = CleanupProfileIds.NewUserId(), Name = "Second", Selection = new() { [selectionId] = false } }
        ];

        var renamed = task.Copy();
        renamed.Name = "Other name";
        Assert.Null(store.Save(renamed));
        Assert.All(settings.Current.CleanupProfiles, profile => Assert.True(profile.Selection.ContainsKey(selectionId)));

        var edited = task.Copy();
        edited.SourceFolder = @"D:\Elsewhere";
        Assert.Null(store.Save(edited));

        var reloaded = storage.Open();
        Assert.All(reloaded.Current.CleanupProfiles, profile => Assert.False(profile.Selection.ContainsKey(selectionId)));
        Assert.True(reloaded.Current.CleanupProfiles[0].Selection["user-temp"]);
    }

    [Fact]
    public void Save_refuses_a_blocked_folder()
    {
        var storage = new FileSettings(_tempDir);
        var store = storage.NewStore(storage.Open());
        var task = NewTask(@"C:\Windows\Temp");
        var changeCount = 0;
        store.Changed += (_, _) => changeCount++;

        Assert.Equal("CustomTaskPathBlocked", store.Save(task));

        Assert.Empty(store.All());
        Assert.Null(storage.Json);
        Assert.Equal(Guid.Empty, task.Id);
        Assert.Equal(0, changeCount);
    }

    [Theory]
    [InlineData(@"D:\Archive\Target", "CustomTaskDestinationInsideSource")]
    [InlineData(@"C:\Windows\Temp", "CustomTaskPathBlocked")]
    [InlineData(null, "CustomTaskPathNotAbsolute")]
    public void Save_validates_a_move_destination(string? destination, string reason)
    {
        var storage = new FileSettings(_tempDir);
        var store = storage.NewStore(storage.Open());
        var task = NewTask();
        task.Action = CustomTaskAction.Move;
        task.DestinationFolder = destination;

        Assert.Equal(reason, store.Save(task));
        Assert.Empty(store.All());
        Assert.Null(storage.Json);
    }

    [Fact]
    public void Save_updates_the_same_id_and_keeps_unvalidated_edits_out_of_settings()
    {
        var storage = new FileSettings(_tempDir);
        var store = storage.NewStore(storage.Open());
        var newTask = NewTask();
        var changeCount = 0;
        store.Changed += (_, _) => changeCount++;

        Assert.Null(store.Save(newTask));
        Assert.NotEqual(Guid.Empty, newTask.Id);
        Assert.NotEqual(default, newTask.CreatedAt);
        newTask.SourceFolder = @"C:\Windows";
        var edit = Assert.Single(store.All());
        Assert.Equal(@"D:\Archive", edit.SourceFolder);
        edit.SourceFolder = @"C:\Windows";
        Assert.Equal("CustomTaskPathBlocked", store.Save(edit));
        Assert.Equal(@"D:\Archive", store.Find(newTask.Id)?.SourceFolder);

        edit.SourceFolder = @"D:\Logs";
        Assert.Null(store.Save(edit));

        var saved = Assert.Single(storage.NewStore(storage.Open()).All());
        Assert.Equal(newTask.Id, saved.Id);
        Assert.Equal(newTask.CreatedAt, saved.CreatedAt);
        Assert.Equal(@"D:\Logs", saved.SourceFolder);
        Assert.Equal(2, changeCount);
    }

    private static CustomCleanupTask NewTask(string source = @"D:\Archive") =>
        new() { Name = "Archive", SourceFolder = source };

    /// <summary>One settings.json in the test's temp folder; <see cref="Json"/> is null until something wrote it.</summary>
    private sealed class FileSettings(string directory)
    {
        private readonly LoggingService _logging = new(_ => { });
        private readonly string _path = Path.Combine(directory, Guid.NewGuid().ToString("N") + ".json");

        public string? Json
        {
            get => File.Exists(_path) ? File.ReadAllText(_path, Encoding.UTF8) : null;
            set => File.WriteAllText(_path, value, Encoding.UTF8);
        }

        public SettingsService Open() => new(_logging, _path);

        public CustomCleanupTaskStore NewStore(SettingsService settings) => new(settings, _logging, new LocalPaths());
    }

    private sealed class LocalPaths : ICustomPathProbe
    {
        public FileAttributes? ReadAttributes(string path) => FileAttributes.Directory;
        public DriveType DriveType(string root) => System.IO.DriveType.Fixed;
        public string? LongPath(string path) => path;
        public bool HasLink(string path) => false;
        public bool CanListAndDelete(string path) => true;
        public bool CanCreateDirectory(string path) => true;
        public bool IsOwnPath(string path) => false;
        public IReadOnlyList<string> ReadProfileRoots(string windows) => [];
        public IReadOnlyList<string> ReadOtherAccountProfileRoots(string windows) => [];

        public string? GetFolder(CustomProtectedFolder folder) => folder switch
        {
            CustomProtectedFolder.Windows => @"C:\Windows",
            CustomProtectedFolder.ProgramFiles => @"C:\Program Files",
            CustomProtectedFolder.ProgramData => @"C:\ProgramData",
            CustomProtectedFolder.UserProfiles => @"C:\Users",
            CustomProtectedFolder.Profile => @"C:\Users\someone",
            _ => null
        };
    }
}
