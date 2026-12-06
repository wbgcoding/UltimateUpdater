using System.Diagnostics;

namespace UltimateUpdater.Services.BackgroundService;

/// <summary>
/// The service's log: the app's own <see cref="LoggingService"/> (same redaction) on the service log folder, every
/// line prefixed <c>service:</c>. Without a folder it could trust, it writes nothing to disk and the few lines that
/// matter go to the Windows event log.
/// </summary>
internal sealed class ServiceLog(LoggingService? logging)
{
    internal const int RetentionDays = 14;

    /// <summary>A log that writes nowhere (tests, and a service without a trusted log folder).</summary>
    internal static ServiceLog Silent { get; } = new(null);

    internal void Info(string message) => logging?.Info("service: " + message);

    internal void Warn(string message) => logging?.Warn("service: " + message);

    internal void Error(string message, Exception? exception = null) => logging?.Error("service: " + message, exception);

    internal void Flush() => logging?.Flush();

    /// <summary>One Windows event log line, the place of last resort when no safe log folder exists. Never throws.</summary>
    internal static void WriteEvent(string message, EventLogEntryType type)
    {
        try
        {
            EventLog.WriteEntry(AutomationService.Name, message, type);
        }
        catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception
                                       or UnauthorizedAccessException or System.Security.SecurityException or ArgumentException
                                       or PlatformNotSupportedException)
        {
            // nowhere left to say it
        }
    }
}
