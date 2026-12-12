using System.Diagnostics;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace UltimateUpdater.Tests;

[Collection(WpfRenderCollection.Name)]
[Trait("Layer", "UI")]
public class BindingPathTests
{
    [Fact]
    public void Window_bindings_have_valid_paths()
    {
        var violations = new HashSet<string>();
        var count = 0;
        WpfHarness.OnUiThread(() =>
        {
            var source = PresentationTraceSources.DataBindingSource;
            var level = source.Switch.Level;
            var listeners = source.Listeners.Cast<TraceListener>().ToArray();
            var listener = new PathListener();
            try
            {
                // Enable WPF binding tracing without an attached debugger.
                PresentationTraceSources.Refresh();
                source.Listeners.Add(listener);
                source.Switch.Level = SourceLevels.Error;
                var probe = new TextBlock { DataContext = new object() };
                probe.SetBinding(TextBlock.TextProperty, new System.Windows.Data.Binding("NoSuchProperty"));
                Assert.Contains(listener.Errors, error => error == "path 'NoSuchProperty' on 'Object'");
                listener.Errors.Clear();
                LocalizationService.Instance.Apply("en");
                ((App)Application.Current).StyleTitleBarButtons();
                // Drain the listener after each layout so errors during construction belong to the same window.
                foreach (var (name, window) in AutomationNameTests.BuildWindows())
                {
                    count++;
                    var root = AutomationNameTests.Arrange(window);
                    Expand(root);
                    AutomationNameTests.Arrange(window);
                    foreach (var error in listener.Errors)
                        violations.Add($"{name}: {error}");
                    listener.Errors.Clear();
                }
            }
            finally
            {
                source.Switch.Level = level;
                source.Listeners.Clear();
                source.Listeners.AddRange(listeners);
            }
        });
        Assert.True(count >= 27, $"only {count} windows were built");
        Assert.True(violations.Count == 0, string.Join(Environment.NewLine, violations));
    }

    private static void Expand(DependencyObject node)
    {
        if (node is Expander { IsExpanded: false } expander)
            expander.SetCurrentValue(Expander.IsExpandedProperty, true);
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(node); i++)
            Expand(VisualTreeHelper.GetChild(node, i));
    }

    private sealed class PathListener : TraceListener
    {
        private const string ErrorHeader = "System.Windows.Data Error: 40 :";
        private static readonly Regex MissingProperty = new(
            @"BindingExpression path error: '(?<property>[^']+)' property not found on 'object' ''(?<type>[^']+)'");
        private static readonly Regex BindingPath = new(@"BindingExpression:Path=(?<path>.*?); DataItem=");

        private string _prefix = string.Empty;
        public List<string> Errors { get; } = [];

        public override void Write(string? message) => _prefix += message;

        public override void WriteLine(string? message)
        {
            var trace = _prefix + message;
            _prefix = string.Empty;
            if (!trace.Contains(ErrorHeader, StringComparison.Ordinal)
                || trace.Contains("data item is null", StringComparison.OrdinalIgnoreCase)
                || trace.Contains("; DataItem=null;", StringComparison.Ordinal))
                return;

            var match = MissingProperty.Match(trace);
            if (match.Success)
            {
                var path = BindingPath.Match(trace).Groups["path"];
                var property = match.Groups["property"].Value;
                var type = match.Groups["type"].Value;
                Errors.Add($"path '{(path.Success ? path.Value : property)}' on '{type}'");
            }
            else
                Errors.Add(trace);
        }
    }
}
