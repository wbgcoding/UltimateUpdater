using System.IO;
using System.Text;
using System.Text.Json;
using UltimateUpdater.Services.BackgroundService;

namespace UltimateUpdater.Tests;

public class ServiceRegistrationTests
{
    private sealed class FakeManager : IServiceManager
    {
        public List<string> Calls { get; } = [];
        public ServiceDefinition? Created { get; private set; }

        public ServiceInfo Query(string name)
        {
            Calls.Add("query " + name);
            return new ServiceInfo(ServiceLookup.Missing, null);
        }

        public bool CreateOrReconfigure(ServiceDefinition definition, out string? error)
        {
            Calls.Add("create " + definition.Name);
            Created = definition;
            error = null;
            return true;
        }

        public bool Start(string name, out string? error)
        {
            Calls.Add("start " + name);
            error = null;
            return true;
        }

        public bool StopAndDelete(string name, TimeSpan stopWait, out string? error)
        {
            Calls.Add("delete " + name);
            error = null;
            return true;
        }
    }

    private static JsonElement Json(string text) => JsonDocument.Parse(text).RootElement.Clone();

    [Fact]
    public void The_binary_path_is_the_quoted_image_and_the_fixed_argument()
    {
        const string image = @"C:\Program Files\Ultimate Updater\UltimateUpdater.exe";
        Assert.Equal("\"C:\\Program Files\\Ultimate Updater\\UltimateUpdater.exe\" --service", ServiceRegistration.BuildBinaryPath(image));

        var definition = ServiceRegistration.Define(image);
        Assert.Equal("UltimateUpdaterService", definition.Name);
        Assert.Equal("Ultimate Updater Background Service", definition.DisplayName);
        Assert.Equal(ServiceRegistration.BuildBinaryPath(image), definition.BinaryPath);
        Assert.Equal(
            ["SeTcbPrivilege", "SeAssignPrimaryTokenPrivilege", "SeIncreaseQuotaPrivilege", "SeImpersonatePrivilege", "SeChangeNotifyPrivilege"],
            definition.RequiredPrivileges);
    }

    [Theory]
    [InlineData(@"C:\Program Files\Ultimate Updater\UltimateUpdater.exe", true)]
    [InlineData(@"c:\program files\ultimate updater\app\UltimateUpdater.exe", true)]
    [InlineData(@"C:\Program Files Evil\UltimateUpdater.exe", false)]
    [InlineData(@"C:\Users\someone\AppData\Local\Programs\UltimateUpdater\UltimateUpdater.exe", false)]
    [InlineData(@"C:\Program Files\..\Users\x\UltimateUpdater.exe", false)]
    [InlineData(@"D:\Program Files\UltimateUpdater.exe", false)]
    [InlineData(@"UltimateUpdater.exe", false)]
    [InlineData("", false)]
    public void Only_an_image_below_program_files_is_allowed(string image, bool allowed)
    {
        Assert.Equal(allowed, ServiceRegistration.IsImageInsideProgramFiles(image, @"C:\Program Files"));
    }

    [Fact]
    public void The_service_runs_the_image_only_when_the_whole_binary_path_matches()
    {
        const string exe = @"C:\Program Files\Ultimate Updater\UltimateUpdater.exe";
        Assert.True(ServiceRegistration.RunsImage(ServiceRegistration.BuildBinaryPath(exe), exe));
        Assert.True(ServiceRegistration.RunsImage(ServiceRegistration.BuildBinaryPath(exe.ToUpperInvariant()), exe));
        Assert.False(ServiceRegistration.RunsImage(ServiceRegistration.BuildBinaryPath(@"C:\Other\UltimateUpdater.exe"), exe));
        Assert.False(ServiceRegistration.RunsImage("\"" + exe + "\" --service --extra", exe));
        Assert.False(ServiceRegistration.RunsImage(exe, exe));
        Assert.False(ServiceRegistration.RunsImage(null, exe));
    }

    [Theory]
    [InlineData("{}", true)]
    [InlineData("{\"path\":\"C:\\\\x.exe\"}", false)]
    [InlineData("{\"name\":\"Spooler\"}", false)]
    [InlineData("{\"args\":\"--x\"}", false)]
    [InlineData("[]", false)]
    [InlineData("null", false)]
    [InlineData("\"x\"", false)]
    public void A_job_with_any_field_is_refused(string payload, bool accepted)
    {
        Assert.Equal(accepted, ServiceRegistration.IsEmptyPayload(Json(payload)));
    }

    private static async Task<(bool Success, bool Done)> RunAsync(string kind, string payload, FakeManager manager, string programFiles)
    {
        using var stream = new MemoryStream();
        await using (var writer = new StreamWriter(stream, new UTF8Encoding(false), leaveOpen: true) { AutoFlush = true })
        {
            await ServiceWorker.RunJobAsync(kind, Json(payload), writer, "job1", new LoggingService(), manager, programFiles);
        }

        var lines = Encoding.UTF8.GetString(stream.ToArray()).Split('\n', StringSplitOptions.RemoveEmptyEntries);
        var success = lines.Any(line => line.Contains("\"result\"", StringComparison.Ordinal)
                                        && line.Contains("\"success\":true", StringComparison.Ordinal));
        return (success, lines.Any(line => line.Contains("\"done\"", StringComparison.Ordinal)));
    }

    [Fact]
    public async Task An_install_from_outside_program_files_creates_nothing()
    {
        var manager = new FakeManager();
        var (success, done) = await RunAsync(
            ServiceWorker.InstallKind, "{}", manager, Path.Combine(Path.GetTempPath(), "NotProgramFiles"));

        Assert.False(success);
        Assert.True(done);
        Assert.DoesNotContain(manager.Calls, call => call.StartsWith("create", StringComparison.Ordinal) || call.StartsWith("start", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData(ServiceWorker.InstallKind)]
    [InlineData(ServiceWorker.RemoveKind)]
    public async Task A_job_with_an_extra_field_does_nothing(string kind)
    {
        var manager = new FakeManager();
        var (success, done) = await RunAsync(kind, "{\"name\":\"Spooler\"}", manager, @"C:\Program Files");

        Assert.False(success);
        Assert.True(done);
        Assert.Empty(manager.Calls);
    }

    [Fact]
    public async Task A_removal_names_only_the_apps_own_service()
    {
        var manager = new FakeManager();
        var (success, done) = await RunAsync(ServiceWorker.RemoveKind, "{}", manager, @"C:\Program Files");

        Assert.True(success);
        Assert.True(done);
        Assert.Equal(["delete UltimateUpdaterService"], manager.Calls);
    }

    [Fact]
    public void An_install_creates_then_starts_the_service()
    {
        var manager = new FakeManager();
        const string image = @"C:\Program Files\Ultimate Updater\UltimateUpdater.exe";

        Assert.True(ServiceRegistration.Install(manager, image, new LoggingService(), out var error));
        Assert.Null(error);
        Assert.Equal(["create UltimateUpdaterService", "start UltimateUpdaterService"], manager.Calls);
        Assert.Equal(ServiceRegistration.BuildBinaryPath(image), manager.Created!.BinaryPath);
    }

    [Theory]
    [InlineData("service-install")]
    [InlineData("service-remove")]
    public void The_worker_accepts_the_two_service_kinds(string kind)
    {
        Assert.True(UltimateUpdater.Services.Elevation.ElevatedWorker.IsRecognizedKind(kind));
    }

    [Fact]
    public void The_worker_refuses_any_other_service_looking_kind()
    {
        Assert.False(UltimateUpdater.Services.Elevation.ElevatedWorker.IsRecognizedKind("service-delete"));
        Assert.False(UltimateUpdater.Services.Elevation.ElevatedWorker.IsRecognizedKind("service"));
    }
}
