using System.IO;
using UltimateUpdater.Services.Cleanup;

namespace UltimateUpdater.Tests;

/// <summary>Maven's local repository: only what Maven downloaded is cleaned, never what a build installed there.</summary>
public partial class CleanupDeveloperCacheTests
{
    private string Repository => Path.Combine(_profile, ".m2", "repository");

    private string Artifact(string group, string artifact, string version, string? remoteRecord, bool localMetadata = false, bool metadataAbove = false)
    {
        var folder = Path.Combine(Repository, group, artifact, version);
        var jar = AgedFile(folder, $"{artifact}-{version}.jar", TimeSpan.FromDays(3), 500);
        AgedFile(folder, $"{artifact}-{version}.pom", TimeSpan.FromDays(3), 100);
        if (remoteRecord is not null)
            File.WriteAllText(Path.Combine(folder, "_remote.repositories"), "#NOTE: managed by Maven\n" + remoteRecord);

        if (localMetadata)
            File.WriteAllText(Path.Combine(folder, "maven-metadata-local.xml"), "<metadata/>");

        if (metadataAbove)
            File.WriteAllText(Path.Combine(Repository, group, artifact, "maven-metadata-local.xml"), "<metadata/>");

        return jar;
    }

    [Fact]
    public void Only_artifacts_Maven_downloaded_are_left_out_of_the_kept_folders()
    {
        Artifact("org.dl", "fetched", "1.0", "fetched-1.0.jar>central=\nfetched-1.0.pom>central=\n");
        Artifact("org.me", "installed", "1.0", "installed-1.0.jar>=\ninstalled-1.0.pom>=\n");
        Artifact("org.me", "noRecord", "2.0", null);
        Artifact("org.me", "meta", "3.0", "meta-3.0.jar>central=\n", metadataAbove: true);
        Artifact("org.me", "snapshot", "1.0-SNAPSHOT", "snapshot-1.0-SNAPSHOT.jar>central=\n", localMetadata: true);

        var kept = MavenLocalArtifacts.FindKeptFolders(Repository).Select(Path.GetFileName).Order().ToList();

        Assert.Equal(["installed", "meta", "noRecord", "snapshot"], kept);
    }

    [Fact]
    public async Task A_clean_takes_the_downloaded_jars_and_keeps_every_locally_installed_artifact()
    {
        var fetched = Artifact("org.dl", "fetched", "1.0", "fetched-1.0.jar>central=\n");
        var installed = Artifact("org.me", "installed", "1.0", "installed-1.0.jar>=\n");
        var noRecord = Artifact("org.me", "noRecord", "2.0", null);
        var installedOldVersion = Artifact("org.me", "installed", "0.9", "installed-0.9.jar>central=\n", metadataAbove: true);
        var service = ServiceWith(new FakeTool(), null);
        var row = ExtraRow();

        var scan = await service.ScanAsync(row, CancellationToken.None);
        await service.CleanAsync(row, progress: null, CancellationToken.None);

        Assert.False(File.Exists(fetched));
        Assert.True(File.Exists(installed));
        Assert.True(File.Exists(noRecord));
        Assert.True(File.Exists(installedOldVersion));
        Assert.True(File.Exists(Path.Combine(Repository, "org.me", "installed", "maven-metadata-local.xml")));
        // The scan counts what the clean can take: the downloaded jar and its pom, nothing of the kept folders.
        Assert.Equal(2, scan.Files);
    }

    [Fact]
    public async Task An_artifact_installed_after_the_catalogue_was_built_is_still_kept()
    {
        Artifact("org.dl", "seed", "1.0", "seed-1.0.jar>central=\n");
        var row = ExtraRow();
        var late = Artifact("org.me", "late", "1.0", "late-1.0.jar>=\n");

        await ServiceWith(new FakeTool(), null).CleanAsync(row, progress: null, CancellationToken.None);

        Assert.True(File.Exists(late));
    }

    [Fact]
    public void An_unreadable_remote_record_keeps_the_folder_and_a_repository_that_cannot_be_listed_is_kept_whole()
    {
        Assert.False(MavenLocalArtifacts.NamesARemoteRepository(Path.Combine(_root, "missing", "_remote.repositories")));
        Assert.Equal([Path.Combine(_root, "missing")], MavenLocalArtifacts.FindKeptFolders(Path.Combine(_root, "missing")));
    }
}
