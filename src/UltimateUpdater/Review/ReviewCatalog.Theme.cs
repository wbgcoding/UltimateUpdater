#if DEBUG
using UltimateUpdater.Services.Sources;

namespace UltimateUpdater.Review;

internal static partial class ReviewCatalog
{
    private const string ThemeArea = "theme";

    private static void AddTheme(List<ReviewSurface> list)
    {
        // Applies dark and then light on a live window with rows, then shoots: a brush that was resolved by hand and
        // kept its dark colour, or a key a theme step failed to overwrite, shows as a dark leftover on the light page.
        // The scene always ends in light, whatever theme the run asked for.
        Add(list, "theme.switch-dark-to-light", ThemeArea, "Main window with rows switched from dark to light while open", s =>
            MainScene(s, MockUpdateSource.CreateAll(), async (vm, _, scene) =>
            {
                scene.AddCleanup(() => s.ThemeService.Apply(s.Theme));
                await ScanAsync(vm);
                s.ThemeService.Apply("dark");
                await ReviewPump.SettleAsync();
                s.ThemeService.Apply("light");
                await ReviewPump.SettleAsync();
            }));
    }
}
#endif
