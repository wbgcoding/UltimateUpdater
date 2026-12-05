using System.Diagnostics;

namespace UltimateUpdater.Services.Cleanup;

/// <summary>
/// How long each named phase of a scan took, summed over every time the phase ran. Optional: the scans take a
/// null instance and measure nothing. It exists so a slow scan can be taken apart on a real machine (see the
/// opt-in measurement tests) instead of guessed at.
/// </summary>
internal sealed class ScanPhaseTimes
{
    private readonly List<string> _order = [];
    private readonly Dictionary<string, (TimeSpan Total, int Count)> _phases = new(StringComparer.Ordinal);

    internal IReadOnlyList<(string Phase, TimeSpan Total, int Count)> Phases =>
        [.. _order.Select(name => (name, _phases[name].Total, _phases[name].Count))];

    internal void Add(string phase, TimeSpan elapsed)
    {
        if (!_phases.TryGetValue(phase, out var known))
            _order.Add(phase);

        _phases[phase] = (known.Total + elapsed, known.Count + 1);
    }

    internal static T Run<T>(ScanPhaseTimes? timing, string phase, Func<T> work)
    {
        if (timing is null)
            return work();

        var watch = Stopwatch.StartNew();
        try
        {
            return work();
        }
        finally
        {
            timing.Add(phase, watch.Elapsed);
        }
    }

    internal static void Run(ScanPhaseTimes? timing, string phase, Action work) =>
        Run<object?>(timing, phase, () =>
        {
            work();
            return null;
        });
}
