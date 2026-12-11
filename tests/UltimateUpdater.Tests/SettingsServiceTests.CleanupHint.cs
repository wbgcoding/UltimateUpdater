using System.Text.Json;

namespace UltimateUpdater.Tests;

public partial class SettingsServiceTests
{
    [Fact]
    public void The_old_never_again_flag_switches_the_cleanup_hint_off_once()
    {
        File.WriteAllText(SettingsPath, "{\"cleanupReminderOff\":true,\"cleanupReminderDays\":30}");

        var service = new SettingsService(_logging, SettingsPath);

        Assert.True(service.Current.CleanupHintOff);
        Assert.Null(service.Current.LegacyCleanupReminderOff);

        // Saved again, the old keys are gone and the new one carries the choice.
        service.Save();
        using var saved = JsonDocument.Parse(File.ReadAllText(SettingsPath));
        Assert.False(saved.RootElement.TryGetProperty("cleanupReminderOff", out _));
        Assert.False(saved.RootElement.TryGetProperty("cleanupReminderDays", out _));
        Assert.True(saved.RootElement.GetProperty("cleanupHintOff").GetBoolean());
    }

    [Fact]
    public void An_old_reminder_that_was_left_on_keeps_the_cleanup_hint_on()
    {
        File.WriteAllText(SettingsPath, "{\"cleanupReminderOff\":false}");

        var service = new SettingsService(_logging, SettingsPath);

        Assert.False(service.Current.CleanupHintOff);
        Assert.Null(service.Current.LegacyCleanupReminderOff);
    }

    [Fact]
    public void A_new_settings_file_has_the_cleanup_hint_on_and_a_reset_restores_that()
    {
        var service = new SettingsService(_logging, SettingsPath);
        Assert.False(service.Current.CleanupHintOff);

        service.Current.CleanupHintOff = true;
        service.Reset();

        Assert.False(service.Current.CleanupHintOff);
    }
}
