using System.Globalization;

namespace UltimateUpdater.Tests;

/// <summary>
/// The finished ring's figure is written from an animation callback, not from a binding, so the thread it runs
/// on can still carry the Windows language. It has to follow the language the app applied anyway: English UI
/// with a German decimal comma in the ring, while every other size in the window had a period, was the defect.
/// </summary>
[Collection("UiLanguage")]
public class CleanupFreedCultureTests
{
    private const long ThreePointThreeGb = 3_543_348_019;

    /// <summary>Formats on a thread whose own UI culture is the opposite of the applied language.</summary>
    private static string FormatOnThreadWithCulture(string threadCulture)
    {
        string? text = null;
        Exception? failure = null;
        var thread = new Thread(() =>
        {
            try
            {
                Thread.CurrentThread.CurrentUICulture = new CultureInfo(threadCulture);
                text = CleanupViewModel.FormatFreed(ThreePointThreeGb);
            }
            catch (Exception ex)
            {
                failure = ex;
            }
        });
        thread.Start();
        thread.Join();

        if (failure is not null)
            throw new InvalidOperationException("Thread body failed.", failure);

        return text!;
    }

    [Fact]
    public void The_freed_figure_uses_the_applied_english_even_on_a_thread_still_in_german()
    {
        LocalizationService.Instance.Apply("en");

        Assert.Equal("+3.3 GB", FormatOnThreadWithCulture("de-DE"));
    }

    [Fact]
    public void The_freed_figure_keeps_the_german_comma_when_german_is_applied()
    {
        LocalizationService.Instance.Apply("de");
        try
        {
            Assert.Equal("+3,3 GB", FormatOnThreadWithCulture("en-US"));
        }
        finally
        {
            LocalizationService.Instance.Apply("en");
        }
    }
}
