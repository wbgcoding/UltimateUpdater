using System.IO.Compression;
using System.Runtime.InteropServices;
using UltimateUpdater.Services.Cleanup;
using UltimateUpdater.Services.Cleanup.CustomTasks;

namespace UltimateUpdater.Tests;

[Trait("Layer", "Integration")]
public partial class CustomCleanupExecutorTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("uu-custom-cleanup").FullName;
    private readonly List<string> _outputRoots = [];
    private readonly List<string> _junctions = [];
    private readonly bool? _previousElevation = ElevationService.IsElevatedForTest.Value;
    private readonly CustomCleanupExecutor _executor = new(new LoggingService(_ => { }));

    public CustomCleanupExecutorTests() => ElevationService.IsElevatedForTest.Value = false;

    [Fact]
    public async Task OlderThan_keeps_young_files()
    {
        var task = NewTask();
        task.AgeValue = 30;
        task.AgeUnit = CustomTaskAgeUnit.Minutes;
        var old = AddFile(task.SourceFolder, "old.txt");
        var young = AddFile(task.SourceFolder, "young.txt");
        File.SetLastWriteTimeUtc(old, DateTime.UtcNow.AddHours(-2));

        var preview = await _executor.MeasureAsync(task, CancellationToken.None);
        Assert.Null(preview.RefusedReasonKey);
        Assert.Equal(1, preview.Files);
        Assert.True(File.Exists(old));
        Assert.True(File.Exists(young));

        AssertDone(await Run(task), 1);
        Assert.False(File.Exists(old));
        Assert.True(File.Exists(young));
    }

    [Fact]
    public async Task NamePattern_matches_only_pdf()
    {
        var task = NewTask();
        task.NamePatterns = "*.pdf";
        var pdf = AddFile(task.SourceFolder, "paper.PDF");
        var note = AddFile(task.SourceFolder, "note.txt");

        AssertDone(await Run(task), 1);
        Assert.False(File.Exists(pdf));
        Assert.True(File.Exists(note));
    }

    [Fact]
    public async Task LargerThan_and_SmallerThan_split_correctly()
    {
        var task = NewTask();
        var small = AddFile(task.SourceFolder, "small.bin", 2);
        var equal = AddFile(task.SourceFolder, "equal.bin", 3);
        var large = AddFile(task.SourceFolder, "large.bin", 4);
        task.LargerThanBytes = 3;

        AssertDone(await Run(task), 1);
        Assert.False(File.Exists(large));
        Assert.True(File.Exists(small));

        task.LargerThanBytes = null;
        task.SmallerThanBytes = 3;
        AssertDone(await Run(task), 1);
        Assert.False(File.Exists(small));
        Assert.True(File.Exists(equal));
    }

    [Fact]
    public async Task Age_name_and_size_conditions_all_have_to_match()
    {
        var task = NewTask();
        task.AgeValue = 30;
        task.AgeUnit = CustomTaskAgeUnit.Minutes;
        task.NamePatterns = "*.pdf";
        task.LargerThanBytes = 3;
        task.SmallerThanBytes = 100;
        var hit = AddFile(task.SourceFolder, "hit.pdf", 10);
        var young = AddFile(task.SourceFolder, "young.pdf", 10);
        var otherName = AddFile(task.SourceFolder, "other.txt", 10);
        var tiny = AddFile(task.SourceFolder, "tiny.pdf", 2);
        var huge = AddFile(task.SourceFolder, "huge.pdf", 200);
        var equalLarger = AddFile(task.SourceFolder, "equal-larger.pdf", 3);
        var equalSmaller = AddFile(task.SourceFolder, "equal-smaller.pdf", 100);
        foreach (var path in new[] { hit, otherName, tiny, huge, equalLarger, equalSmaller })
            File.SetLastWriteTimeUtc(path, DateTime.UtcNow.AddHours(-2));

        var preview = await _executor.MeasureAsync(task, CancellationToken.None);
        Assert.Null(preview.RefusedReasonKey);
        Assert.Equal(1, preview.Files);

        AssertDone(await Run(task), 1);
        Assert.False(File.Exists(hit));
        foreach (var kept in new[] { young, otherName, tiny, huge, equalLarger, equalSmaller })
            Assert.True(File.Exists(kept), kept);
    }

    [Fact]
    public async Task No_condition_at_all_hits_every_file()
    {
        var task = NewTask();
        var first = AddFile(task.SourceFolder, "a.txt");
        var second = AddFile(task.SourceFolder, "b.bin", 7);

        AssertDone(await Run(task), 2);
        Assert.False(File.Exists(first));
        Assert.False(File.Exists(second));
    }

    [Fact]
    public async Task A_name_condition_made_only_of_separators_matches_nothing()
    {
        var task = NewTask();
        task.NamePatterns = " ; ;";
        var file = AddFile(task.SourceFolder, "a.txt");

        AssertDone(await Run(task), 0);
        Assert.True(File.Exists(file));
    }

    [Fact]
    public async Task Delete_never_follows_a_junction_inside_the_folder()
    {
        var task = NewTask();
        var elsewhere = Directory.CreateDirectory(Path.Combine(_root, "outside")).FullName;
        var protectedFile = AddFile(elsewhere, "keep.txt");
        var actual = AddFile(task.SourceFolder, "delete.txt");
        var link = AddJunction(Path.Combine(task.SourceFolder, "link"), elsewhere);
        task.RemoveEmptySubfolders = true;

        AssertDone(await Run(task), 1);
        Assert.True(File.Exists(protectedFile));
        Assert.False(File.Exists(actual));
        Assert.NotNull(new DirectoryInfo(link).LinkTarget);
    }

    [Fact]
    public async Task Move_with_one_archive_deletes_sources_only_after_the_archive_is_complete()
    {
        var task = NewMove(CustomTaskZipMode.OneArchive);
        task.Name = "Weekly.files";
        task.NamePattern = "{name}";
        var first = AddFile(task.SourceFolder, "root.txt", 5);
        var nestedFolder = Directory.CreateDirectory(Path.Combine(task.SourceFolder, "inner")).FullName;
        var second = AddFile(nestedFolder, "nested.txt", 13);
        var archivePath = Path.Combine(task.DestinationFolder!, "Weekly.files.zip");
        var archiveObserved = false;
        var progress = new InlineProgress(_ =>
        {
            if (File.Exists(first) && File.Exists(second))
                return;
            using var archive = ZipFile.OpenRead(archivePath);
            Assert.Equal(5L, archive.GetEntry("root.txt")?.Length);
            Assert.Equal(13L, archive.GetEntry("inner/nested.txt")?.Length);
            archiveObserved = true;
        });

        AssertDone(await _executor.RunAsync(task, progress, CancellationToken.None), 2);
        Assert.True(archiveObserved);
        Assert.False(File.Exists(first));
        Assert.False(File.Exists(second));
        Assert.Equal(archivePath, Assert.Single(Directory.GetFiles(task.DestinationFolder!)));
    }

    [Fact]
    public async Task Move_per_file_zip_names_follow_the_pattern()
    {
        var task = NewMove(CustomTaskZipMode.PerFile);
        task.Name = "Export";
        task.NamePattern = "{task}_{name}{ext}";
        task.CompressionLevel = CompressionLevel.NoCompression;
        var original = AddFile(task.SourceFolder, "report.pdf", 18);

        AssertDone(await Run(task), 1);

        Assert.False(File.Exists(original));
        var output = Assert.Single(Directory.GetFiles(task.DestinationFolder!));
        Assert.Equal("Export_report.pdf.zip", Path.GetFileName(output));
        using var archive = ZipFile.OpenRead(output);
        var entry = Assert.Single(archive.Entries);
        Assert.Equal("report.pdf", entry.FullName);
        Assert.Equal(18L, entry.Length);
    }

    [Fact]
    public async Task A_name_clash_gets_a_counter()
    {
        var task = NewMove(CustomTaskZipMode.None);
        var original = AddFile(task.SourceFolder, "report.pdf", 18);
        Directory.CreateDirectory(task.DestinationFolder!);
        var existing = AddFile(task.DestinationFolder!, "report.pdf", 9);

        AssertDone(await Run(task), 1);

        Assert.False(File.Exists(original));
        Assert.Equal(9L, new FileInfo(existing).Length);
        Assert.Equal(18L, new FileInfo(Path.Combine(task.DestinationFolder!, "report (2).pdf")).Length);
    }

    [Fact]
    public async Task A_folder_swapped_for_a_junction_after_validation_is_refused()
    {
        var task = NewTask();
        var elsewhere = Directory.CreateDirectory(Path.Combine(_root, "outside")).FullName;
        var protectedFile = AddFile(elsewhere, "keep.txt");
        Assert.True(CustomCleanupPathValidator.Validate(task.SourceFolder, CustomPathRole.Source).Allowed);
        Directory.Delete(task.SourceFolder);
        AddJunction(task.SourceFolder, elsewhere);

        var result = await Run(task);

        Assert.Equal("CustomTaskPathHasLink", result.RefusedReasonKey);
        Assert.Equal(0, result.Files);
        Assert.True(File.Exists(protectedFile));
    }

    [Fact]
    public async Task An_elevated_process_refuses_to_run_a_task()
    {
        var task = NewTask();
        var original = AddFile(task.SourceFolder, "keep.txt");
        ElevationService.IsElevatedForTest.Value = true;

        Assert.Equal("CustomTaskRunRequiresUnelevated", (await Run(task)).RefusedReasonKey);
        Assert.Equal("CustomTaskRunRequiresUnelevated", (await _executor.MeasureAsync(task, CancellationToken.None)).RefusedReasonKey);
        Assert.True(File.Exists(original));
    }

    [Fact]
    public async Task An_elevated_entry_without_RunElevated_refuses()
    {
        var task = NewTask();
        var original = AddFile(task.SourceFolder, "keep.txt");
        ElevationService.IsElevatedForTest.Value = true;

        var result = await _executor.RunElevatedAsync(task, CancellationToken.None);

        Assert.NotNull(result.RefusedReasonKey);
        Assert.Equal(0, result.Files);
        Assert.True(File.Exists(original));
    }

    [Fact]
    public async Task The_elevated_entry_refuses_a_process_without_administrator_rights()
    {
        var task = NewTask();
        task.RunElevated = true;
        var original = AddFile(task.SourceFolder, "keep.txt");

        var result = await _executor.RunElevatedAsync(task, CancellationToken.None);

        Assert.NotNull(result.RefusedReasonKey);
        Assert.True(File.Exists(original));
    }

    [Fact]
    public async Task The_elevated_entry_runs_a_RunElevated_task_and_still_refuses_the_recycle_route()
    {
        var task = NewTask();
        task.RunElevated = true;
        var original = AddFile(task.SourceFolder, "gone.txt");
        ElevationService.IsElevatedForTest.Value = true;

        task.Action = CustomTaskAction.RecycleBin;
        Assert.Equal("CustomTaskElevatedNoRecycle", (await _executor.RunElevatedAsync(task, CancellationToken.None)).RefusedReasonKey);
        Assert.True(File.Exists(original));

        task.Action = CustomTaskAction.Delete;
        AssertDone(await _executor.RunElevatedAsync(task, CancellationToken.None), 1);
        Assert.False(File.Exists(original));
    }

    [Fact]
    public async Task Root_is_never_removed()
    {
        var task = NewTask();
        task.RemoveEmptySubfolders = true;
        var directory = Directory.CreateDirectory(Path.Combine(task.SourceFolder, "outer", "inner")).FullName;
        AddFile(directory, "delete.txt");

        AssertDone(await Run(task), 1);
        Assert.True(Directory.Exists(task.SourceFolder));
        Assert.Empty(Directory.GetFileSystemEntries(task.SourceFolder));
    }

    [Fact]
    public async Task Locked_files_are_counted_and_kept_out_of_the_completed_archive()
    {
        var task = NewMove(CustomTaskZipMode.OneArchive);
        task.NamePattern = "output";
        var locked = AddFile(task.SourceFolder, "locked.bin", 42);
        AddFile(task.SourceFolder, "free.bin", 10);
        using var held = File.Open(locked, FileMode.Open, FileAccess.Read, FileShare.None);

        var result = await Run(task);

        Assert.Null(result.RefusedReasonKey);
        Assert.Equal(1, result.Files);
        Assert.Equal(1, result.SkippedFiles);
        Assert.Equal(TestSizes.Allocated(locked), result.SkippedBytes);
        Assert.True(File.Exists(locked));
        using var archive = ZipFile.OpenRead(Path.Combine(task.DestinationFolder!, "output.zip"));
        Assert.Equal("free.bin", Assert.Single(archive.Entries).FullName);
    }

    [Fact]
    public async Task A_file_released_before_the_retry_is_deleted()
    {
        var task = NewTask();
        var busy = AddFile(task.SourceFolder, "busy.bin", 42);
        AddFile(task.SourceFolder, "free.bin", 10);
        var held = File.Open(busy, FileMode.Open, FileAccess.Read, FileShare.None);
        var previousDelay = CleanupService.RetryDelay;
        CleanupService.RetryDelay = TimeSpan.Zero;
        CleanupService.BeforeRetryForTest.Value = () => held.Dispose();
        try
        {
            var result = await Run(task);

            AssertDone(result, 2);
            Assert.False(File.Exists(busy));
        }
        finally
        {
            CleanupService.BeforeRetryForTest.Value = null;
            CleanupService.RetryDelay = previousDelay;
            held.Dispose();
        }
    }

    [Fact]
    public async Task A_file_still_held_at_the_retry_stays_skipped_once()
    {
        var task = NewTask();
        var busy = AddFile(task.SourceFolder, "busy.bin", 42);
        AddFile(task.SourceFolder, "free.bin", 10);
        using var held = File.Open(busy, FileMode.Open, FileAccess.Read, FileShare.None);
        var previousDelay = CleanupService.RetryDelay;
        CleanupService.RetryDelay = TimeSpan.Zero;
        try
        {
            var result = await Run(task);

            Assert.Null(result.RefusedReasonKey);
            Assert.Equal(1, result.Files);
            Assert.Equal(1, result.SkippedFiles);
            Assert.Equal(TestSizes.Allocated(busy), result.SkippedBytes);
            Assert.True(File.Exists(busy));
        }
        finally
        {
            CleanupService.RetryDelay = previousDelay;
        }
    }

    [Fact]
    public async Task A_closed_pause_gate_holds_the_run_until_it_opens()
    {
        var task = NewTask();
        var file = AddFile(task.SourceFolder, "held.txt");
        var gate = new PauseGate();
        gate.Pause();

        var run = _executor.RunAsync(task, null, CancellationToken.None, pause: gate);
        await Task.Delay(400);

        Assert.False(run.IsCompleted);
        Assert.True(File.Exists(file));

        gate.Resume();
        AssertDone(await run.WaitAsync(TimeSpan.FromSeconds(30)), 1);
        Assert.False(File.Exists(file));
    }

    [Fact]
    public async Task The_cleanup_service_hands_the_window_pause_gate_to_a_custom_task()
    {
        var task = NewTask();
        var file = AddFile(task.SourceFolder, "held.txt");
        var gate = new PauseGate();
        gate.Pause();
        var service = new CleanupService(new LoggingService(_ => { }));

        var run = service.CleanAsync(CleanupCatalog.CustomTaskTarget(task), null, CancellationToken.None, gate);
        await Task.Delay(400);
        Assert.False(run.IsCompleted);
        Assert.True(File.Exists(file));

        gate.Resume();
        Assert.Equal(1, (await run.WaitAsync(TimeSpan.FromSeconds(30))).DeletedFiles);
        Assert.False(File.Exists(file));
    }

    [Fact]
    public async Task A_closed_pause_gate_holds_the_elevated_entry_and_a_stop_leaves_the_wait()
    {
        var task = NewTask();
        task.RunElevated = true;
        var file = AddFile(task.SourceFolder, "held.txt");
        ElevationService.IsElevatedForTest.Value = true;
        var gate = new PauseGate();
        gate.Pause();
        using var cts = new CancellationTokenSource();

        var run = _executor.RunElevatedAsync(task, cts.Token, gate);
        await Task.Delay(400);
        Assert.False(run.IsCompleted);
        Assert.True(File.Exists(file));

        cts.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => run.WaitAsync(TimeSpan.FromSeconds(30)));
        Assert.True(File.Exists(file));
    }

    [Fact]
    public async Task A_closed_pause_gate_holds_a_one_archive_move()
    {
        var task = NewMove(CustomTaskZipMode.OneArchive);
        task.NamePattern = "output";
        var source = AddFile(task.SourceFolder, "keep.bin", 16);
        var gate = new PauseGate();
        gate.Pause();

        var run = _executor.RunAsync(task, null, CancellationToken.None, pause: gate);
        await Task.Delay(400);
        Assert.False(run.IsCompleted);
        Assert.True(File.Exists(source));
        Assert.DoesNotContain(Directory.GetFiles(task.DestinationFolder!), path => path.EndsWith(".zip", StringComparison.OrdinalIgnoreCase));

        gate.Resume();
        AssertDone(await run.WaitAsync(TimeSpan.FromSeconds(30)), 1);
        Assert.False(File.Exists(source));
    }

    [Fact]
    public async Task Cancelling_before_archive_publication_keeps_sources_and_removes_the_partial_file()
    {
        var task = NewMove(CustomTaskZipMode.OneArchive);
        task.NamePattern = "output";
        var source = AddFile(task.SourceFolder, "keep.bin", 16);
        using var cts = new CancellationTokenSource();
        var progress = new InlineProgress(state =>
        {
            if (state.Percent is > 0 and <= 50)
                cts.Cancel();
        });

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => _executor.RunAsync(task, progress, cts.Token));

        Assert.True(File.Exists(source));
        Assert.Empty(Directory.GetFiles(task.DestinationFolder!));
    }

    [Fact]
    public async Task A_non_recursive_preview_and_run_leave_subfolders_alone()
    {
        var task = NewTask();
        task.IncludeSubfolders = false;
        task.RemoveEmptySubfolders = true;
        var folder = Directory.CreateDirectory(Path.Combine(task.SourceFolder, "child")).FullName;
        var kept = AddFile(folder, "keep.txt");
        AddFile(task.SourceFolder, "delete.txt");

        AssertDone(await _executor.MeasureAsync(task, CancellationToken.None), 1);
        AssertDone(await Run(task), 1);
        Assert.True(File.Exists(kept));
    }

    [Fact]
    public async Task An_elevated_zip_skips_hard_linked_files()
    {
        var task = NewMove(CustomTaskZipMode.OneArchive);
        task.RunElevated = true;
        task.NamePattern = "output";
        var plain = AddFile(task.SourceFolder, "plain.txt", 4);
        var original = AddFile(task.SourceFolder, "linked.txt", 4);
        TestLinks.CreateHardLink(Path.Combine(task.SourceFolder, "alias.txt"), original);
        ElevationService.IsElevatedForTest.Value = true;

        var result = await _executor.RunElevatedAsync(task, CancellationToken.None);

        Assert.Null(result.RefusedReasonKey);
        Assert.Equal(1, result.Files);
        Assert.Equal(2, result.SkippedFiles);
        Assert.False(File.Exists(plain));
        Assert.True(File.Exists(original));
        Assert.True(File.Exists(Path.Combine(task.SourceFolder, "alias.txt")));
        using var archive = ZipFile.OpenRead(Path.Combine(task.DestinationFolder!, "output.zip"));
        Assert.Equal("plain.txt", Assert.Single(archive.Entries).Name);
    }

    [Fact]
    public async Task An_unelevated_zip_still_takes_hard_linked_files()
    {
        var task = NewMove(CustomTaskZipMode.OneArchive);
        var original = AddFile(task.SourceFolder, "linked.txt", 4);
        TestLinks.CreateHardLink(Path.Combine(task.SourceFolder, "alias.txt"), original);

        AssertDone(await Run(task), 2);
    }

    [Fact]
    public async Task A_per_file_copy_is_taken_back_when_its_source_cannot_be_deleted()
    {
        var task = NewMove(CustomTaskZipMode.PerFile);
        using var image = LoadedImage.Create(task.SourceFolder, "busy.dll");
        var previousDelay = CleanupService.RetryDelay;
        CleanupService.RetryDelay = TimeSpan.Zero;
        try
        {
            var result = await Run(task);

            Assert.Null(result.RefusedReasonKey);
            Assert.Equal(0, result.Files);
            Assert.Equal(1, result.SkippedFiles);
            Assert.True(File.Exists(image.Path));
            Assert.Empty(Directory.GetFileSystemEntries(task.DestinationFolder!));
        }
        finally
        {
            CleanupService.RetryDelay = previousDelay;
        }
    }

    [Fact]
    public async Task An_archive_whose_every_source_stayed_is_taken_back()
    {
        var task = NewMove(CustomTaskZipMode.OneArchive);
        task.NamePattern = "output";
        using var image = LoadedImage.Create(task.SourceFolder, "busy.dll");

        var result = await Run(task);

        Assert.Equal(0, result.Files);
        Assert.Equal(1, result.SkippedFiles);
        Assert.True(File.Exists(image.Path));
        Assert.Empty(Directory.GetFileSystemEntries(task.DestinationFolder!));
    }

    [Fact]
    public async Task An_archive_that_holds_the_only_copy_of_a_deleted_file_stays()
    {
        var task = NewMove(CustomTaskZipMode.OneArchive);
        task.NamePattern = "output";
        using var image = LoadedImage.Create(task.SourceFolder, "busy.dll");
        var gone = AddFile(task.SourceFolder, "gone.bin", 8);

        var result = await Run(task);

        Assert.Equal(1, result.Files);
        Assert.Equal(1, result.SkippedFiles);
        Assert.False(File.Exists(gone));
        using var archive = ZipFile.OpenRead(Path.Combine(task.DestinationFolder!, "output.zip"));
        Assert.Contains(archive.Entries, entry => entry.Name == "gone.bin");
    }

    [Fact]
    public async Task A_file_that_changes_size_after_listing_nets_the_skipped_bytes_to_its_real_size()
    {
        var task = NewTask();
        var path = AddFile(task.SourceFolder, "grows.bin", 40);
        var previousDelay = CleanupService.RetryDelay;
        CleanupService.RetryDelay = TimeSpan.Zero;
        // The delete of the pinned file is refused on both attempts.
        CustomCleanupExecutor.DeleteOutcomeForTest.Value = _ => VerifiedDelete.Outcome.Refused;
        var gate = new PauseGate();
        gate.Pause();
        try
        {
            var run = _executor.RunAsync(task, null, CancellationToken.None, pause: gate);
            await Task.Delay(400);
            // The run has listed the file by now; it grows before the run pins it.
            using (var append = new FileStream(path, FileMode.Append, FileAccess.Write))
                append.Write(new byte[100]);
            gate.Resume();

            var result = await run.WaitAsync(TimeSpan.FromSeconds(30));

            Assert.Equal(1, result.SkippedFiles);
            Assert.Equal(TestSizes.Allocated(path), result.SkippedBytes);
        }
        finally
        {
            gate.Resume();
            CustomCleanupExecutor.DeleteOutcomeForTest.Value = null;
            CleanupService.RetryDelay = previousDelay;
        }
    }

    private Task<CustomTaskRunResult> Run(CustomCleanupTask task) => _executor.RunAsync(task, null, CancellationToken.None);

    private CustomCleanupTask NewTask() => new()
    {
        SourceFolder = Directory.CreateDirectory(Path.Combine(_root, "source")).FullName,
        Action = CustomTaskAction.Delete
    };

    private CustomCleanupTask NewMove(CustomTaskZipMode zip)
    {
        var task = NewTask();
        task.Action = CustomTaskAction.Move;
        task.Zip = zip;
        // A system temp folder can be inside a protected profile. Use a disposable folder in another
        // writable location when the validator excludes the machine's usual temp location.
        var parents = new[]
        {
            _root, Path.GetDirectoryName(Path.TrimEndingDirectorySeparator(AppContext.BaseDirectory)),
            Path.GetPathRoot(AppContext.BaseDirectory), Path.GetPathRoot(_root)
        };
        foreach (var parent in parents.OfType<string>().Distinct(StringComparer.OrdinalIgnoreCase))
        {
            var outputRoot = Path.Combine(parent, "uu-custom-output-" + Guid.NewGuid().ToString("N"));
            var destination = Path.Combine(outputRoot, "destination");
            if (!CustomCleanupPathValidator.Validate(destination, CustomPathRole.Destination,
                    task.IsFiltered, task.Action, sourcePath: task.SourceFolder).Allowed)
                continue;
            _outputRoots.Add(outputRoot);
            task.DestinationFolder = destination;
            return task;
        }

        throw new InvalidOperationException("No writable temporary destination outside the protected folders was found.");
    }

    private static string AddFile(string folder, string name, int length = 1)
    {
        var path = Path.Combine(folder, name);
        File.WriteAllBytes(path, new byte[length]);
        return path;
    }

    private string AddJunction(string path, string target)
    {
        TestLinks.CreateJunction(path, target);
        _junctions.Add(path);
        return path;
    }

    private static void AssertDone(CustomTaskRunResult result, int files)
    {
        Assert.Null(result.RefusedReasonKey);
        Assert.Equal(files, result.Files);
        Assert.Equal(0, result.SkippedFiles);
    }

    public void Dispose()
    {
        ElevationService.IsElevatedForTest.Value = _previousElevation;
        foreach (var junction in _junctions)
            Directory.Delete(junction, recursive: false);
        foreach (var output in _outputRoots)
            if (Directory.Exists(output))
                Directory.Delete(output, recursive: true);
        Directory.Delete(_root, recursive: true);
    }

    /// <summary>A copy of a system DLL loaded into this process: it opens for delete but cannot be deleted.</summary>
    private sealed class LoadedImage : IDisposable
    {
        private readonly nint _module;
        public string Path { get; }

        private LoadedImage(string path, nint module)
        {
            Path = path;
            _module = module;
        }

        public static LoadedImage Create(string folder, string name)
        {
            var path = System.IO.Path.Combine(folder, name);
            File.Copy(System.IO.Path.Combine(Environment.SystemDirectory, "version.dll"), path);
            return new(path, NativeLibrary.Load(path));
        }

        public void Dispose() => NativeLibrary.Free(_module);
    }

    private sealed class InlineProgress(Action<CleanupProgress> report) : IProgress<CleanupProgress>
    {
        public void Report(CleanupProgress value) => report(value);
    }
}
