using System.IO;
using System.Text.Json;
using UltimateUpdater.Models;
using UltimateUpdater.Services.Platform;
using UltimateUpdater.Services.Sources.Windows;
using UltimateUpdater.Services.Uninstall;

namespace UltimateUpdater.Tests;

/// <summary>The gone check and the elevated executor's reading of the worker's result line.</summary>
public class UninstallExecutorsTests
{
    private const string Key = FakeUninstallRegistry.Hklm64 + @"\Foo";

    private sealed class ThrowingRegistry(Exception error) : IRegistryView
    {
        public IReadOnlyList<string> SubKeyNames(string keyPath) => throw error;

        public string? Value(string keyPath, string valueName) => null;
    }

    private sealed class UnreadableRegistry : IRegistryView
    {
        public IReadOnlyList<string> SubKeyNames(string keyPath) => [];

        public IReadOnlyList<string>? TrySubKeyNames(string keyPath) => null;

        public string? Value(string keyPath, string valueName) => null;
    }

    private sealed class NoApps : IAppxPackageSource
    {
        public Task<IReadOnlyList<InstalledProgramEntry>?> ReadAsync(CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<InstalledProgramEntry>?>([]);
    }

    private static InstalledProgramEntry Entry() => new() { Key = Key, Name = "Foo" };

    [Fact]
    public async Task A_registry_that_cannot_be_read_does_not_count_as_removed()
    {
        var check = new UninstallGoneCheck(new UnreadableRegistry(), new NoApps(), attempts: 1);

        Assert.False(await check.IsGoneAsync(Entry(), CancellationToken.None));
    }

    [Theory]
    [InlineData(typeof(UnauthorizedAccessException))]
    [InlineData(typeof(IOException))]
    [InlineData(typeof(System.Security.SecurityException))]
    public async Task A_registry_read_that_throws_does_not_count_as_removed(Type error)
    {
        var check = new UninstallGoneCheck(new ThrowingRegistry((Exception)Activator.CreateInstance(error)!), new NoApps(), attempts: 1);

        Assert.False(await check.IsGoneAsync(Entry(), CancellationToken.None));
    }

    [Fact]
    public async Task A_readable_registry_without_the_key_is_gone_and_with_it_is_not()
    {
        var present = new FakeUninstallRegistry().Program(FakeUninstallRegistry.Hklm64, "Foo", "Foo");
        var absent = new FakeUninstallRegistry().Program(FakeUninstallRegistry.Hklm64, "Other", "Other");

        Assert.False(await new UninstallGoneCheck(present, new NoApps(), attempts: 1).IsGoneAsync(Entry(), CancellationToken.None));
        Assert.True(await new UninstallGoneCheck(absent, new NoApps(), attempts: 1).IsGoneAsync(Entry(), CancellationToken.None));
    }

    [Fact]
    public void A_timed_out_worker_result_reads_as_no_exit_code_and_the_timeout_reason()
    {
        // As it arrives over the pipe: the worker sets the flag and sends no code of the setup's own.
        const string line =
            """{"type":"result","sourceId":"program","itemId":"k","success":false,"timedOut":true,"error":"timed out","exitCode":null}""";
        var message = JsonSerializer.Deserialize<InstallProgressMessage>(
            line, new JsonSerializerOptions { PropertyNamingPolicy = JsonNamingPolicy.CamelCase })!;

        var result = ElevatedUninstallExecutor.ToExecutionResult(message);

        Assert.Null(result.ExitCode);
        Assert.Equal(ElevatedUninstallExecutor.TimedOutDetail, result.Detail);
        Assert.False(result.Stalled);
    }

    [Fact]
    public void A_worker_result_with_an_exit_code_keeps_it()
    {
        var result = ElevatedUninstallExecutor.ToExecutionResult(
            new InstallProgressMessage { Type = "result", ExitCode = 1603, Detail = "boom" });

        Assert.Equal(1603, result.ExitCode);
        Assert.Equal("boom", result.Detail);
    }
}
