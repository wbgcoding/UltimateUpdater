using System.Text.RegularExpressions;

namespace UltimateUpdater.Tests;

/// <summary>
/// Guards how Setup and the uninstaller deal with the background service and the Task Scheduler tasks.
/// </summary>
public partial class InstallerScriptTests
{
    private static string Procedure(string script, string header)
    {
        var match = Regex.Match(script, Regex.Escape(header) + @".*?\r?\nend;", RegexOptions.Singleline);
        Assert.True(match.Success, header + " is missing");
        return match.Value;
    }

    [Fact]
    public void The_uninstall_step_removes_the_service_and_the_background_tasks()
    {
        var script = Script();
        var step = Procedure(script, "procedure CurUninstallStepChanged");
        Assert.Contains("RemoveOwnService;", step);
        Assert.Contains("RemoveBackgroundTasks;", step);
        Assert.Matches(@"if CurUninstallStep = usUninstall then\s+begin\s+RemoveOwnService;\s+RemoveBackgroundTasks;", step);
    }

    [Fact]
    public void The_tasks_are_removed_through_the_task_scheduler_object_by_name_and_action_path()
    {
        var script = Script();
        Assert.Contains("CreateOleObject('Schedule.Service')", script);
        Assert.Contains("GetFolder('\\')", script);
        Assert.Contains("Folder.DeleteTask(", script);

        var runs = Procedure(script, "function TaskRunsThisExe");
        Assert.Contains("Actions.Item(1).Path", runs);
        Assert.Contains("ExpandConstant('{app}\\{#AppExeName}')", runs);
        Assert.Contains("CompareText(", runs);

        var remove = Procedure(script, "procedure RemoveBackgroundTasks");
        Assert.Contains("Pos('UltimateUpdater ', TaskName) = 1", remove);
        Assert.Contains("TaskRunsThisExe(Task)", remove);
        Assert.Contains("Log('The background tasks could not be listed", remove);
        Assert.Contains("Log('A background task could not be deleted", remove);
    }

    [Fact]
    public void No_uninstall_run_entry_starts_the_app()
    {
        Assert.DoesNotMatch(@"(?m)^\[UninstallRun\]", Script());
    }

    [Fact]
    public void Every_sc_call_uses_the_system_folder_and_the_fixed_service_name()
    {
        var script = Script();
        Assert.Contains("OwnServiceName = 'UltimateUpdaterService';", script);
        foreach (Match mention in Regex.Matches(script, @"(?<!\{sys\}\\)sc\.exe"))
        {
            var lineStart = script.LastIndexOf('\n', mention.Index) + 1;
            var line = script[lineStart..script.IndexOf('\n', mention.Index)].TrimStart();
            Assert.True(line.StartsWith('{') || line.StartsWith("Log('sc.exe ", StringComparison.Ordinal),
                "sc.exe outside the system folder: " + line);
        }

        var run = Procedure(script, "function RunSc");
        Assert.Contains("ExpandConstant('{sys}\\sc.exe')", run);
        Assert.Contains("Verb + ' ' + OwnServiceName", run);
        Assert.Contains("SW_HIDE", run);
        Assert.Contains("ewWaitUntilTerminated", run);
        Assert.Contains("PrepareElevatedPowerShell;", run);

        // The only Exec of sc.exe is inside RunSc; every other call goes through it with a fixed verb.
        var withoutRun = script.Replace(run, "");
        Assert.DoesNotContain("sc.exe'", withoutRun);
        foreach (Match call in Regex.Matches(script, @"RunSc\('([a-z]+)'"))
            Assert.Contains(call.Groups[1].Value, new[] { "query", "stop", "start", "delete" });
    }

    [Fact]
    public void The_only_service_folder_removed_is_the_services_own_folder_under_program_data()
    {
        var script = Script();
        var remove = Procedure(script, "procedure RemoveServiceFolder");
        Assert.Contains("ExpandConstant('{commonappdata}\\UltimateUpdater\\service')", remove);
        Assert.Equal(1, Regex.Matches(remove, @"DelTree\(").Count);
        Assert.Contains("DelTree(Folder, True, True, True)", remove);
        Assert.Contains("(Attributes and $400) = 0", remove);
        Assert.Single(Regex.Matches(script, @"ExpandConstant\('\{commonappdata\}"));
    }

    [Fact]
    public void Setup_stops_the_service_before_the_copies_and_starts_it_again_only_if_it_ran()
    {
        var script = Script();

        var setup = Procedure(script, "function PrepareToInstall");
        Assert.True(setup.IndexOf("StopOwnServiceForFiles;", StringComparison.Ordinal)
            < setup.IndexOf("if not StopRunningCopies then", StringComparison.Ordinal));
        Assert.Contains("StartOwnServiceAgain;", setup);

        var uninstall = Procedure(script, "function InitializeUninstall");
        Assert.True(uninstall.IndexOf("StopOwnServiceForFiles;", StringComparison.Ordinal)
            < uninstall.IndexOf("if not StopRunningCopies then", StringComparison.Ordinal));

        var step = Procedure(script, "procedure CurStepChanged");
        Assert.Contains("CurStep = ssPostInstall", step);
        Assert.Contains("StartOwnServiceAgain;", step);

        var again = Procedure(script, "procedure StartOwnServiceAgain");
        Assert.Contains("if ServiceWasRunning then", again);

        // Setup never creates or configures the service.
        Assert.DoesNotContain("RunSc('create'", script);
        Assert.DoesNotContain("RunSc('config'", script);
    }

    [Fact]
    public void The_service_is_touched_for_a_per_machine_install_only()
    {
        var script = Script();
        var scope = Procedure(script, "function ServiceInScope");
        Assert.Contains("IsAdminInstallMode and (not IsPortableMode)", scope);
        Assert.Contains("if ServiceInScope and OwnServiceExists then", Procedure(script, "procedure StopOwnServiceForFiles"));
        Assert.Contains("if not ServiceInScope then Exit;", Procedure(script, "procedure RemoveOwnService"));
    }
}
