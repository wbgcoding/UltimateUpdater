using System.Globalization;
using System.IO;
using System.Security;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml;
using UltimateUpdater.Models.Settings;

namespace UltimateUpdater.Services.Automation;

/// <summary>What one Task Scheduler task needs: the job, its schedule, the conditions and who runs what.</summary>
/// <param name="JobId">A background job id ("scan", "cleanup-&lt;id&gt;"...), passed on as <c>--background &lt;JobId&gt;</c>.</param>
/// <param name="ExePath">Full path of the running exe; the XML escapes it.</param>
/// <param name="Sid">The current user's SID: the task runs as this user, only while signed in.</param>
internal sealed record AutomationTaskRequest(
    string JobId, AutomationSchedule Schedule, bool OnlyOnAc, string ExePath, string Sid);

/// <summary>
/// Task Scheduler 1.2 XML for one background job, pure text. The task runs as the signed-in user with the
/// interactive token and the lowest run level, never stored credentials, never "highest privileges". The
/// action starts the app with <c>--background &lt;job&gt;</c>.
/// </summary>
internal static partial class AutomationTaskXml
{
    internal const string Namespace = "http://schemas.microsoft.com/windows/2004/02/mit/task";
    internal const string Author = "Ultimate Updater";

    /// <summary>The fixed moment the fingerprint is built from, so it does not follow the clock.</summary>
    private static readonly DateTime FingerprintStart = new(2026, 1, 1, 0, 0, 0, DateTimeKind.Unspecified);

    [GeneratedRegex("^[a-z0-9-]{1,40}$")]
    private static partial Regex IdPattern();

    /// <summary>True for an id fragment that may appear in a task name or an argument.</summary>
    internal static bool IsSafeId(string? id) => id is not null && IdPattern().IsMatch(id);

    /// <summary>The English name of a job for the task's description; never user text.</summary>
    internal static string DescribeJob(string jobId) => jobId switch
    {
        "scan" => "Checks for updates in the background.",
        "update" => "Installs updates in the background.",
        "startup-guard" => "Keeps pinned startup entries switched off.",
        _ when jobId.StartsWith("cleanup-", StringComparison.Ordinal) => "Runs a scheduled cleanup.",
        _ when jobId.StartsWith("task-", StringComparison.Ordinal) => "Runs a scheduled task.",
        _ => "Runs a scheduled job.",
    };

    /// <summary>
    /// The task XML. <paramref name="start"/> (local time) anchors the first run of an interval schedule and the date
    /// a daily or weekly schedule starts counting from; the rest is a pure function of the request. The finished text
    /// carries <see cref="Fingerprint"/> in <c>RegistrationInfo/Version</c>, which Task Scheduler keeps, so a later sync
    /// can tell an unchanged task from a changed one without comparing Windows' own re-formatted XML.
    /// </summary>
    internal static string Build(AutomationTaskRequest request, DateTime start) =>
        Compose(request, start, Fingerprint(request));

    /// <summary>A short hash of everything in the task except the start date.</summary>
    internal static string Fingerprint(AutomationTaskRequest request)
    {
        var bytes = SHA256.HashData(Encoding.UTF8.GetBytes(Compose(request, FingerprintStart, version: null)));
        return Convert.ToHexString(bytes, 0, 12).ToLowerInvariant();
    }

    /// <summary>The fingerprint stored in a task's XML, or null when it has none or the text is no XML.</summary>
    internal static string? ReadFingerprint(string? xml)
    {
        if (string.IsNullOrWhiteSpace(xml))
            return null;

        try
        {
            var settings = new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null };
            using var text = new StringReader(xml);
            using var reader = XmlReader.Create(text, settings);
            var document = new XmlDocument { XmlResolver = null };
            document.Load(reader);
            var manager = new XmlNamespaceManager(document.NameTable);
            manager.AddNamespace("t", Namespace);
            var node = document.SelectSingleNode("/t:Task/t:RegistrationInfo/t:Version", manager);
            return node?.InnerText is { Length: > 0 } value ? value : null;
        }
        catch (XmlException)
        {
            return null;
        }
    }

    private static string Compose(AutomationTaskRequest request, DateTime start, string? version)
    {
        var builder = new StringBuilder();
        builder.Append("<?xml version=\"1.0\" encoding=\"UTF-16\"?>\n");
        builder.Append("<Task version=\"1.2\" xmlns=\"").Append(Namespace).Append("\">\n");
        builder.Append("  <RegistrationInfo>\n");
        builder.Append("    <Author>").Append(Escape(Author)).Append("</Author>\n");
        builder.Append("    <Description>").Append(Escape(DescribeJob(request.JobId))).Append("</Description>\n");
        if (version is not null)
            builder.Append("    <Version>").Append(Escape(version)).Append("</Version>\n");
        builder.Append("  </RegistrationInfo>\n");
        builder.Append("  <Triggers>\n");
        AppendTrigger(builder, request.Schedule, start, request.Sid);
        builder.Append("  </Triggers>\n");
        builder.Append("  <Principals>\n");
        builder.Append("    <Principal id=\"Author\">\n");
        builder.Append("      <UserId>").Append(Escape(request.Sid)).Append("</UserId>\n");
        builder.Append("      <LogonType>InteractiveToken</LogonType>\n");
        builder.Append("      <RunLevel>LeastPrivilege</RunLevel>\n");
        builder.Append("    </Principal>\n");
        builder.Append("  </Principals>\n");
        builder.Append("  <Settings>\n");
        builder.Append("    <MultipleInstancesPolicy>IgnoreNew</MultipleInstancesPolicy>\n");
        // Never refused by Task Scheduler: a slot that fires on battery would be skipped for good (StartWhenAvailable does
        // not catch it up on AC). The run itself waits for AC when the setting asks for it.
        builder.Append("    <DisallowStartIfOnBatteries>false</DisallowStartIfOnBatteries>\n");
        builder.Append("    <StopIfGoingOnBatteries>false</StopIfGoingOnBatteries>\n");
        builder.Append("    <AllowHardTerminate>true</AllowHardTerminate>\n");
        builder.Append("    <StartWhenAvailable>true</StartWhenAvailable>\n");
        builder.Append("    <RunOnlyIfNetworkAvailable>false</RunOnlyIfNetworkAvailable>\n");
        builder.Append("    <IdleSettings>\n");
        builder.Append("      <StopOnIdleEnd>false</StopOnIdleEnd>\n");
        builder.Append("      <RestartOnIdle>false</RestartOnIdle>\n");
        builder.Append("    </IdleSettings>\n");
        builder.Append("    <AllowStartOnDemand>true</AllowStartOnDemand>\n");
        builder.Append("    <Enabled>true</Enabled>\n");
        builder.Append("    <Hidden>false</Hidden>\n");
        builder.Append("    <RunOnlyIfIdle>false</RunOnlyIfIdle>\n");
        builder.Append("    <WakeToRun>false</WakeToRun>\n");
        builder.Append("    <ExecutionTimeLimit>PT0S</ExecutionTimeLimit>\n");
        builder.Append("    <Priority>7</Priority>\n");
        builder.Append("  </Settings>\n");
        builder.Append("  <Actions Context=\"Author\">\n");
        builder.Append("    <Exec>\n");
        builder.Append("      <Command>").Append(Escape(request.ExePath)).Append("</Command>\n");
        builder.Append("      <Arguments>--background ").Append(Escape(request.JobId)).Append("</Arguments>\n");
        builder.Append("    </Exec>\n");
        builder.Append("  </Actions>\n");
        builder.Append("</Task>\n");
        return builder.ToString();
    }

    private static void AppendTrigger(StringBuilder builder, AutomationSchedule schedule, DateTime start, string sid)
    {
        var time = ParseTime(schedule.TimeOfDay);
        switch (schedule.Kind)
        {
            case ScheduleKind.Interval:
                var hours = Math.Clamp(schedule.IntervalHours, 1, 720);
                builder.Append("    <TimeTrigger>\n");
                builder.Append("      <Repetition>\n");
                builder.Append("        <Interval>PT").Append(hours.ToString(CultureInfo.InvariantCulture)).Append("H</Interval>\n");
                builder.Append("        <StopAtDurationEnd>false</StopAtDurationEnd>\n");
                builder.Append("      </Repetition>\n");
                builder.Append("      <StartBoundary>").Append(Boundary(start)).Append("</StartBoundary>\n");
                builder.Append("      <Enabled>true</Enabled>\n");
                builder.Append("    </TimeTrigger>\n");
                break;
            case ScheduleKind.Daily:
                builder.Append("    <CalendarTrigger>\n");
                builder.Append("      <StartBoundary>").Append(Boundary(start.Date + time)).Append("</StartBoundary>\n");
                builder.Append("      <Enabled>true</Enabled>\n");
                builder.Append("      <ScheduleByDay>\n");
                builder.Append("        <DaysInterval>1</DaysInterval>\n");
                builder.Append("      </ScheduleByDay>\n");
                builder.Append("    </CalendarTrigger>\n");
                break;
            case ScheduleKind.Weekly:
                builder.Append("    <CalendarTrigger>\n");
                builder.Append("      <StartBoundary>").Append(Boundary(start.Date + time)).Append("</StartBoundary>\n");
                builder.Append("      <Enabled>true</Enabled>\n");
                builder.Append("      <ScheduleByWeek>\n");
                builder.Append("        <DaysOfWeek>\n");
                builder.Append("          <").Append(DayName(schedule.Day)).Append(" />\n");
                builder.Append("        </DaysOfWeek>\n");
                builder.Append("        <WeeksInterval>1</WeeksInterval>\n");
                builder.Append("      </ScheduleByWeek>\n");
                builder.Append("    </CalendarTrigger>\n");
                break;
            case ScheduleKind.AtLogon:
                builder.Append("    <LogonTrigger>\n");
                builder.Append("      <Enabled>true</Enabled>\n");
                // Without a user the trigger means "any user": a standard user cannot register it, and an elevated registration
                // would fire this account's job at every account's sign-in.
                builder.Append("      <UserId>").Append(Escape(sid)).Append("</UserId>\n");
                builder.Append("      <Delay>PT").Append(Math.Clamp(schedule.LogonDelayMinutes, 0, 240).ToString(CultureInfo.InvariantCulture)).Append("M</Delay>\n");
                builder.Append("    </LogonTrigger>\n");
                break;
        }
    }

    private static string DayName(DayOfWeek day) => Enum.IsDefined(day) ? day.ToString() : nameof(DayOfWeek.Monday);

    private static TimeSpan ParseTime(string? text) =>
        TimeOnly.TryParseExact(text, "HH:mm", CultureInfo.InvariantCulture, DateTimeStyles.None, out var time)
            ? time.ToTimeSpan()
            : new TimeSpan(8, 0, 0);

    private static string Boundary(DateTime local) =>
        local.ToString("yyyy-MM-dd'T'HH:mm:ss", CultureInfo.InvariantCulture);

    private static string Escape(string value) => SecurityElement.Escape(value) ?? string.Empty;
}
