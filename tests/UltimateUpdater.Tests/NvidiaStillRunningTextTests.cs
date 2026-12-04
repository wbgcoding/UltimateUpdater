using UltimateUpdater.Services.Install;

namespace UltimateUpdater.Tests;

/// <summary>
/// The NVIDIA installer runs silently, so no installer window ever exists: the hint after the wait ends
/// must say it keeps running in the background and not send the user looking for a window.
/// </summary>
[Collection("UiLanguage")]
public class NvidiaStillRunningTextTests
{
    private const string StillRunning =
        "The NVIDIA installer is still running in the background and no longer reports its progress; its result shows in the next scan.";

    [Theory]
    [InlineData("en", "background", "own installer window")]
    [InlineData("de", "Hintergrund", "Fenster des NVIDIA-Installers")]
    [InlineData("fr", "arrière-plan", "Consultez la fenêtre")]
    [InlineData("es", "segundo plano", "la propia ventana")]
    [InlineData("it", "background", "Controllare la finestra")]
    [InlineData("nl", "achtergrond", "eigen installatievenster")]
    public void The_hint_after_the_wait_ends_says_it_runs_in_the_background(string language, string expected, string oldWording)
    {
        try
        {
            LocalizationService.Instance.Apply(language);

            var explanation = InstallErrorExplainer.Explain("nvidia-driver", StillRunning);

            Assert.NotNull(explanation);
            Assert.Equal("InstallErrorNvidiaStillRunningNow", explanation!.WhatNowKey);
            var hint = LocalizationService.Instance[explanation.WhatNowKey];
            Assert.Contains(expected, hint);
            Assert.DoesNotContain(oldWording, hint);
        }
        finally
        {
            LocalizationService.Instance.Apply("en");
        }
    }
}
