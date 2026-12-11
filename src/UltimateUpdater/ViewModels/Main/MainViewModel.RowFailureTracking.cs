using System.Collections.ObjectModel;
using System.ComponentModel;
using System.IO;
using System.Net.Http;
using System.Windows;
using System.Windows.Data;
using System.Windows.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using UltimateUpdater.Models;
using UltimateUpdater.Models.Settings;
using UltimateUpdater.Services.Sources;

namespace UltimateUpdater.ViewModels.Main;

// Persistent failure tracking: rows whose install keeps failing or keeps leaving the version unchanged.
public partial class MainViewModel
{
    /// <summary>Called after every terminal install or uninstall result. A success clears the package's tally. A Failed or Stuck result counts only when <see cref="InstallErrorExplainer"/> can classify it: an unclassified failure has no signature to compare, and raw text never matches twice (paths, timestamps and versions change). Three matching signatures in a row promote the live row to NeedsManualWork; anything else records the new tally and leaves the row's state as ApplyInstallStatus set it.</summary>
    private void TrackPersistentFailure(UpdateRowViewModel row)
    {
        var key = PackageKey(row.Item);

        // An uninstall's outcome must not feed or clear the install tally for the same package (see _uninstallingKeys).
        if (_uninstallingKeys.Contains(key))
            return;

        if (row.InstallState == RowInstallState.Succeeded)
        {
            // An install whose version stayed the same counts like a failure of one reason: the same from-to pair repeating means more retries will not change it. Never ignored on its own.
            if (row.VersionUnchanged)
            {
                // A Store app waiting for its window to close is not a vendor quirk to ignore the package for.
                if (!row.IsPackagedApp)
                    TrackRepeatedUnchanged(row, key);
                return;
            }

            if (_settings.Current.PersistentFailures.Remove(key))
                Persist();
            return;
        }

        if (row.InstallState is not (RowInstallState.Failed or RowInstallState.Stuck))
            return;

        var explanation = InstallErrorExplainer.Explain(row.SourceId, row.InstallErrorDetail);
        if (explanation is not { CountsAsFailure: true })
            return;

        var signature = $"{explanation.WhatHappenedKey}:{string.Join(",", explanation.WhatHappenedArgs)}";

        // Capped and redacted like HistoryService.Append's Detail field: this is raw tool output of up to 10 M chars, which would sit unbounded in settings.json (an oversized file falls back to defaults on load) and could carry a token or profile path onto disk.
        var cappedErrorText = HistoryService.CapDetail(row.InstallErrorDetail);

        if (_settings.Current.PersistentFailures.TryGetValue(key, out var record) && record.Signature == signature)
        {
            record.Count++;
            record.LastAt = DateTimeOffset.UtcNow;
            record.LastErrorText = cappedErrorText;
        }
        else
        {
            record = new PersistentFailureRecord
            {
                Signature = signature,
                Count = 1,
                LastAt = DateTimeOffset.UtcNow,
                LastErrorText = cappedErrorText,
            };
            _settings.Current.PersistentFailures[key] = record;
        }

        // A refusal that comes back identical on every run until the user acts (winget's different install
        // technology) is flagged at once: three more automatic tries would only repeat it. The count is raised
        // to the threshold so the flag also survives a restart (ApplyPersistentFailureState reads it).
        if (explanation.NeedsHandWorkAtOnce && record.Count < 3)
            record.Count = 3;

        if (record.Count >= 3)
            row.InstallState = RowInstallState.NeedsManualWork;

        Persist();
    }

    /// <summary>Signature prefix of a tally that counts "installed, version unchanged" results.</summary>
    internal const string UnchangedSignaturePrefix = "unchanged:";

    private void TrackRepeatedUnchanged(UpdateRowViewModel row, string key)
    {
        var signature = $"{UnchangedSignaturePrefix}{row.Item.InstalledVersion}->{row.Item.AvailableVersion}";

        if (_settings.Current.PersistentFailures.TryGetValue(key, out var record) && record.Signature == signature)
        {
            record.Count++;
            record.LastAt = DateTimeOffset.UtcNow;
        }
        else
        {
            record = new PersistentFailureRecord
            {
                Signature = signature,
                Count = 1,
                LastAt = DateTimeOffset.UtcNow,
            };
            _settings.Current.PersistentFailures[key] = record;
        }

        if (record.Count >= 3)
            row.InstallState = RowInstallState.NeedsManualWork;

        Persist();
    }

    /// <summary>Applies a persisted 3-strike flag to a freshly scanned row, at the level <see cref="ApplySnoozeState"/> applies a snooze, so the flag survives a restart.</summary>
    private void ApplyPersistentFailureState(UpdateRowViewModel row)
    {
        if (_settings.Current.PersistentFailures.TryGetValue(PackageKey(row.Item), out var record) && record.Count >= 3)
        {
            row.InstallState = RowInstallState.NeedsManualWork;
            row.InstallErrorDetail = record.LastErrorText;
            row.PersistentTallyIsUnchanged = record.Signature.StartsWith(UnchangedSignaturePrefix, StringComparison.Ordinal);
        }

        foreach (var child in row.Children)
            ApplyPersistentFailureState(child);
    }

    /// <summary>Whether this row can offer "back to the previous version", and which one. Only a source whose <see cref="Services.Sources.IUpdateSource.SupportsVersionPinning"/> is true is offered one. Applied at the same level as <see cref="ApplyPersistentFailureState"/>, so the row reads as rollback-capable the moment it appears.</summary>
    private void ApplyDowngradeState(UpdateRowViewModel row, IReadOnlyDictionary<string, HistoryEntry> lastSuccessfulInstalls)
    {
        // A target equal to what is installed now (already rolled back, or reinstalled at that version) would offer a no-op.
        row.DowngradeTargetVersion =
            SourceFor(row.Item)?.SupportsVersionPinning == true
            && lastSuccessfulInstalls.TryGetValue(PackageKey(row.Item), out var entry)
            && !string.Equals(entry.FromVersion, row.Item.InstalledVersion, StringComparison.OrdinalIgnoreCase)
                ? entry.FromVersion
                : null;

        foreach (var child in row.Children)
            ApplyDowngradeState(child, lastSuccessfulInstalls);
    }

    void IRowActions.RetryDowngrade(UpdateRowViewModel row, string targetVersion) =>
        _ = Background.Run(DowngradeAsync(row, targetVersion), _logging, "downgrade");

    // The row menu's "back to the previous version" entry.
    void IRowActions.Downgrade(UpdateRowViewModel row)
    {
        if (row.DowngradeTargetVersion is not { Length: > 0 } targetVersion)
            return;

        _ = Background.Run(DowngradeAsync(row, targetVersion), _logging, "downgrade");
    }

    /// <summary>A second entry point for downgrade: the History window's button, offered for a package that may have no live row (it is fully current, so no source lists it). Reuses a live row for the same package rather than creating a second one that would race it for status updates (<see cref="FindRow"/> matches by source and id, never by row instance).</summary>
    internal void DowngradeFromHistory(string sourceId, string itemId, string name, string? installedVersion, string targetVersion)
    {
        var existing = FindRow(sourceId, itemId);
        var row = existing ?? CreateTransientRow(sourceId, itemId, name, installedVersion);
        _ = Background.Run(DowngradeAsync(row, targetVersion, removeRowIfNotStarted: existing is null), _logging, "downgrade");
    }
}
