using System.Globalization;
using UltimateUpdater.Resources;
using UltimateUpdater.Services.Cleanup;

namespace UltimateUpdater.Services.Cli;

// --cleanup: one profile, through the same headless runner the scheduled cleanups use.
internal sealed partial class CliRunner
{
    private static readonly CultureInfo English = CultureInfo.GetCultureInfo("en");

    private async Task<int> CleanupAsync(CliCommand command, CancellationToken cancellationToken)
    {
        var profiles = Need(Deps.Profiles, "profile store");
        var runner = Need(Deps.Cleanup, "cleanup runner");

        var profile = profiles.Find(command.Profile);
        if (profile is null)
        {
            output.WriteErrorLine($"unknown profile: {CliText.Field(command.Profile)}");
            output.WriteErrorLine("profiles: " + string.Join(", ", profiles.All().Select(p => CliText.Field(p.Id))));
            return ExitUsage;
        }

        // The user asked for this run on purpose, so the administrator areas may raise the one Windows prompt.
        var request = new CleanupRunRequest(profile.Id, null, CleanupElevationPolicy.PromptAllowed, false, "cli");
        var report = await runner.RunAsync(request, cancellationToken);

        switch (report.Outcome)
        {
            case CleanupRunOutcome.Busy:
                output.WriteErrorLine("another cleanup is running");
                return ExitFailed;
            case CleanupRunOutcome.ProfileNotFound:
                output.WriteErrorLine($"unknown profile: {CliText.Field(command.Profile)}");
                return ExitUsage;
            case CleanupRunOutcome.NothingSelected:
                output.WriteLine("nothing to clean");
                return ExitDone;
        }

        foreach (var id in report.DoneTargetIds)
            output.WriteLine($"ok {CliText.Field(id)}");

        foreach (var skipped in report.NotDone)
            output.WriteLine($"skipped {CliText.Field(skipped.TargetId)}: {CliText.Field(Strings.Get(skipped.ReasonKey, English))}");

        if (report.Outcome == CleanupRunOutcome.Failed)
        {
            output.WriteErrorLine("cleanup failed, see the log");
            return ExitFailed;
        }

        if (report.Outcome == CleanupRunOutcome.Stopped)
        {
            output.WriteErrorLine("cleanup stopped");
            return ExitFailed;
        }

        output.WriteLine($"Freed {ByteSize.FormatInvariant(report.FreedBytes)} in total.");
        return ExitDone;
    }
}
