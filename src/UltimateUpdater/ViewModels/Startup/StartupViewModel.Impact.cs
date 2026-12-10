using System.Windows;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using UltimateUpdater.Models;
using UltimateUpdater.Services.Startup;

namespace UltimateUpdater.ViewModels.Startup;

/// <summary>Everything the window needs to show and refresh the startup impact figures.</summary>
/// <param name="Coordinator">Holds the stored figures and takes new ones.</param>
/// <param name="Host">The elevated session the button measures through.</param>
/// <param name="ServiceRoute">True when the background service answers by itself; the button is hidden then.</param>
/// <param name="ReadFromService">Asks the service for the figures (no prompt).</param>
internal sealed record StartupImpactLink(
    StartupImpactCoordinator Coordinator,
    IStartupImpactHost Host,
    Func<bool> ServiceRoute,
    Func<CancellationToken, Task<StartupImpactSnapshot?>> ReadFromService);

// The startup impact column and the last boot time: through the service when it runs (asked on open, no button), else by a button
// that measures once through the elevated helper.
public sealed partial class StartupViewModel
{
    private bool? _serviceRoute;

    private bool OnServiceRoute => _serviceRoute ??= _impactLink?.ServiceRoute() ?? false;

    /// <summary>Whether the "Measure" button shows: there is something to measure with and the service does not do it by itself.</summary>
    public bool CanMeasure => _impactLink is not null && !OnServiceRoute && !IsMeasuring;

    /// <summary>The button's place in the layout: hidden on the service route and without a coordinator.</summary>
    public bool ShowsMeasureButton => _impactLink is not null && !OnServiceRoute;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanMeasure))]
    private bool isMeasuring;

    partial void OnIsMeasuringChanged(bool value) => MeasureImpactCommand.NotifyCanExecuteChanged();

    /// <summary>"Last startup took N s", or empty when Windows has not reported one.</summary>
    public string LastBootText
    {
        get
        {
            if (_impactLink?.Coordinator.Cached?.LastBootMs is not { } ms || ms <= 0)
                return string.Empty;

            var seconds = ms / 1000.0;
            var number = seconds >= 10 ? Math.Round(seconds).ToString("0", System.Globalization.CultureInfo.CurrentCulture)
                : seconds.ToString("0.0", System.Globalization.CultureInfo.CurrentCulture);
            return string.Format(System.Globalization.CultureInfo.CurrentCulture, Loc["StartupLastBoot"], number);
        }
    }

    public bool HasLastBoot => LastBootText.Length > 0;

    [RelayCommand(CanExecute = nameof(CanMeasure))]
    private async Task MeasureImpactAsync()
    {
        if (_impactLink is not { } link || OnServiceRoute || IsMeasuring)
            return;

        IsMeasuring = true;
        try
        {
            switch (await link.Coordinator.MeasureWithWorkerAsync(link.Host, _lifetime.Token))
            {
                case StartupImpactOutcome.Measured:
                    ClearStatus();
                    break;
                case StartupImpactOutcome.Declined:
                    SetStatus(Loc["StartupNeedsAdminCancelled"], error: true);
                    break;
                default:
                    SetStatus(Loc["StartupMeasureNoData"], error: false);
                    break;
            }
        }
        catch (OperationCanceledException)
        {
            // the window closed during the measurement
        }
        finally
        {
            IsMeasuring = false;
        }
    }

    /// <summary>On the service route the service is asked once per boot (no prompt); the figures it returns show at once.</summary>
    private async Task RefreshImpactOnOpenAsync()
    {
        OnPropertyChanged(nameof(ShowsMeasureButton));
        OnPropertyChanged(nameof(CanMeasure));
        MeasureImpactCommand.NotifyCanExecuteChanged();
        if (_impactLink is not { } link || !OnServiceRoute)
        {
            UpdateImpacts();
            return;
        }

        try
        {
            if (link.Coordinator.NeedsMeasurement)
                await link.Coordinator.RefreshFromServiceAsync(link.ReadFromService, _lifetime.Token);
        }
        catch (OperationCanceledException)
        {
            // the window closed meanwhile
        }

        UpdateImpacts();
    }

    private StartupImpact ImpactOf(StartupEntry entry) =>
        _impactLink is { } link && entry.Kind == StartupKind.App && entry.Impact == StartupImpact.NotMeasured
            ? link.Coordinator.ImpactOf(entry.ExecutablePath)
            : entry.Impact;

    private void UpdateImpacts()
    {
        foreach (var row in Sections.SelectMany(section => section.All))
            row.Impact = ImpactOf(row.Entry);

        OnPropertyChanged(nameof(LastBootText));
        OnPropertyChanged(nameof(HasLastBoot));
    }

    /// <summary>A new measurement was stored, on whatever thread finished it.</summary>
    private void OnImpactChanged()
    {
        var dispatcher = Application.Current?.Dispatcher;
        if (dispatcher is not null && !dispatcher.CheckAccess())
            dispatcher.BeginInvoke(UpdateImpacts);
        else
            UpdateImpacts();
    }
}
