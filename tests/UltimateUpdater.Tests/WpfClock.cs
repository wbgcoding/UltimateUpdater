using System.Reflection;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;

namespace UltimateUpdater.Tests;

/// <summary>
/// What the animation tests share. Nothing composites an unshown window on a test machine, so WPF's render
/// loop never runs by itself: a Pause, a Resume or a Stop stays pending for ever unless the time manager is
/// driven by hand, and no test could tell a working one from a broken one.
/// </summary>
internal static class WpfClock
{
    /// <summary>Drives WPF's own time manager one step.</summary>
    internal static void Tick()
    {
        var mediaContextType = typeof(Visual).Assembly.GetType("System.Windows.Media.MediaContext")
            ?? throw new InvalidOperationException("WPF's MediaContext is no longer where it was.");
        var context = mediaContextType
            .GetMethod("From", BindingFlags.NonPublic | BindingFlags.Static)
            ?.Invoke(null, [Dispatcher.CurrentDispatcher])
            ?? throw new InvalidOperationException("WPF's MediaContext could not be reached.");
        var timeManager = context.GetType()
            .GetField("_timeManager", BindingFlags.NonPublic | BindingFlags.Instance)
            ?.GetValue(context)
            ?? throw new InvalidOperationException("WPF's TimeManager could not be reached.");

        timeManager.GetType()
            .GetMethod("Tick", BindingFlags.NonPublic | BindingFlags.Public | BindingFlags.Instance)!
            .Invoke(timeManager, null);
    }

    /// <summary>
    /// Ticks until <paramref name="condition"/> holds, or gives up. Pausing and resuming are pending
    /// operations WPF applies on a tick, and the animations are capped at 30 or 60 fps, so a single tick can
    /// land inside the frame that has already been dealt with.
    /// </summary>
    internal static bool TickUntil(Func<bool> condition)
    {
        for (var attempt = 0; attempt < 40; attempt++)
        {
            Tick();

            if (condition())
                return true;

            Thread.Sleep(20);
        }

        return false;
    }

    /// <summary>Lets the dispatcher run what is queued: a binding's first read is deferred, so a freshly built window only has its values after this.</summary>
    internal static void Flush() =>
        Dispatcher.CurrentDispatcher.Invoke(DispatcherPriority.Background, () => { });

    /// <summary>The property's own value, ignoring any animation on top of it. Two kinds declare it: the
    /// transforms are Freezables, the shapes and the window are elements.</summary>
    internal static object? BaseValue(DependencyObject target, DependencyProperty property) => target switch
    {
        Animatable animatable => animatable.GetAnimationBaseValue(property),
        UIElement element => element.GetAnimationBaseValue(property),
        _ => target.GetValue(property),
    };

    /// <summary>Every listed property stands on its own value: a stop that left one of them mid-stroke is the bug this catches.</summary>
    internal static void AssertNothingAnimated(IEnumerable<(DependencyObject Target, DependencyProperty Property, string Name)> properties)
    {
        foreach (var (target, property, name) in properties)
        {
            Assert.True(
                Equals(target.GetValue(property), BaseValue(target, property)),
                $"{name} still carries an animated value: {target.GetValue(property)} instead of {BaseValue(target, property)}");
        }
    }
}
