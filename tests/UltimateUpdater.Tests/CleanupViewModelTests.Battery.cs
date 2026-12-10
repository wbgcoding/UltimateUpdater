using System.Windows.Forms;
using UltimateUpdater.Services.Cleanup;

namespace UltimateUpdater.Tests;

public partial class CleanupViewModelTests
{
    private static T WithBattery<T>(bool onBatteryOnly, Func<T> body)
    {
        CleanupPowerCheck.Override = () => onBatteryOnly;
        try
        {
            return body();
        }
        finally
        {
            CleanupPowerCheck.Override = null;
        }
    }

    [Theory]
    [InlineData(BatteryChargeStatus.NoSystemBattery, PowerLineStatus.Online, false)]
    [InlineData(BatteryChargeStatus.NoSystemBattery, PowerLineStatus.Offline, false)]
    [InlineData(BatteryChargeStatus.High, PowerLineStatus.Online, false)]
    [InlineData(BatteryChargeStatus.High, PowerLineStatus.Unknown, false)]
    [InlineData(BatteryChargeStatus.High, PowerLineStatus.Offline, true)]
    [InlineData(BatteryChargeStatus.Low, PowerLineStatus.Offline, true)]
    public void Battery_hint_only_on_battery_without_cable(BatteryChargeStatus charge, PowerLineStatus line, bool expected)
    {
        // The reading itself: no battery, battery with the cable, battery alone.
        Assert.Equal(expected, CleanupPowerCheck.IsBatteryOnly(charge, line));

        // The row follows that reading, and only for a long step that is ticked.
        var viewModel = CreateWithTargets(RepairTarget("system-repair-sfc"), FolderTarget("one", @"C:\wu-battery-one"));
        var repair = viewModel.Items.Single(i => i.Target.Kind == CleanupKind.SystemRepair);
        var folder = viewModel.Items.Single(i => i.Target.Kind == CleanupKind.Directories);

        var shown = WithBattery(CleanupPowerCheck.IsBatteryOnly(charge, line), () =>
        {
            Assert.False(repair.ShowsBatteryHint);
            repair.IsSelected = true;
            folder.IsSelected = true;
            Assert.False(folder.ShowsBatteryHint);
            return repair.ShowsBatteryHint;
        });

        Assert.Equal(expected, shown);
        Assert.Equal(LocalizationService.Instance["CleanupBatteryRowHint"], repair.BatteryHintText);
    }

    [Fact]
    public void Only_a_hard_disk_optimisation_counts_as_long()
    {
        Assert.True(CleanupPowerCheck.IsLongStep(RepairTarget("component-cleanup")));
        Assert.True(CleanupPowerCheck.IsLongStep(DefragTarget("D") with { MediaType = DriveMediaType.Hdd }));
        Assert.False(CleanupPowerCheck.IsLongStep(DefragTarget("D") with { MediaType = DriveMediaType.Ssd }));
        Assert.False(CleanupPowerCheck.IsLongStep(FolderTarget("one", @"C:\wu-battery-two")));
    }

    [Fact]
    public void Clean_asks_once_on_battery_with_a_long_step()
    {
        var viewModel = CreateWithTargets(RepairTarget("system-repair-dism"), RepairTarget("system-repair-sfc"));
        TickAll(viewModel);
        var asked = 0;
        string? headline = null;
        viewModel.BatteryConfirmOverride = (h, _) =>
        {
            asked++;
            headline = h;
            return false;
        };

        var go = WithBattery(true, viewModel.ConfirmBatteryBeforeRun);

        Assert.False(go);
        Assert.Equal(1, asked);
        Assert.Equal(LocalizationService.Instance["CleanupBatteryHeadline"], headline);
    }

    [Fact]
    public void Clean_never_asks_off_battery_without_a_long_step_or_unattended()
    {
        var asked = 0;

        var offBattery = CreateWithTargets(RepairTarget("system-repair-sfc"));
        TickAll(offBattery);
        offBattery.BatteryConfirmOverride = (_, _) => { asked++; return false; };
        Assert.True(WithBattery(false, offBattery.ConfirmBatteryBeforeRun));

        var shortOnly = CreateWithTargets(FolderTarget("one", @"C:\wu-battery-three"));
        TickAll(shortOnly);
        shortOnly.BatteryConfirmOverride = (_, _) => { asked++; return false; };
        Assert.True(WithBattery(true, shortOnly.ConfirmBatteryBeforeRun));

        var headless = CreateWithTargets(RepairTarget("system-repair-sfc"));
        TickAll(headless);
        headless.Unattended = true;
        headless.BatteryConfirmOverride = (_, _) => { asked++; return false; };
        Assert.True(WithBattery(true, headless.ConfirmBatteryBeforeRun));

        // Answering "start anyway" lets the run go on.
        var agreed = CreateWithTargets(RepairTarget("system-repair-sfc"));
        TickAll(agreed);
        agreed.BatteryConfirmOverride = (_, _) => true;
        Assert.True(WithBattery(true, agreed.ConfirmBatteryBeforeRun));

        Assert.Equal(0, asked);
    }
}
