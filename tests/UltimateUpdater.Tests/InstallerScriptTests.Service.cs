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
        Assert.Contains("Root := Base + '\\UltimateUpdater';", remove);
        Assert.Contains("Folder := Root + '\\service';", remove);
        Assert.Equal(1, Regex.Matches(remove, @"DelTree\(").Count);
        Assert.Contains("DelTree(Folder, True, True, True)", remove);
        Assert.Single(Regex.Matches(script, @"ExpandConstant\('\{commonappdata\}"));
    }

    [Fact]
    public void Both_levels_of_the_service_folder_pass_the_link_owner_and_final_path_checks_before_any_delete()
    {
        var script = Script();
        var remove = Procedure(script, "procedure RemoveServiceFolder");

        // Both levels, the parent first, and the delete only after both checks (an early Exit leaves it alone).
        var rootCheck = remove.IndexOf("FolderLevelIsTrusted(Root, FinalBase + '\\UltimateUpdater')", StringComparison.Ordinal);
        var folderCheck = remove.IndexOf("FolderLevelIsTrusted(Folder, FinalBase + '\\UltimateUpdater\\service')", StringComparison.Ordinal);
        var delete = remove.IndexOf("DelTree(", StringComparison.Ordinal);
        Assert.True(rootCheck >= 0 && folderCheck > rootCheck && delete > folderCheck);
        Assert.Matches(@"(?s)FolderLevelIsTrusted\(Folder.*?begin\s+Log\([^\r\n]*\r?\n\s+Exit;\s+end;\s+if not DelTree\(", remove);
        Assert.Contains("FolderFinalPath(Base, False)", remove);

        var level = Procedure(script, "function FolderLevelIsTrusted");
        Assert.Contains("IsPlainFolder(Path)", level);
        Assert.Contains("FolderFinalPath(Path, True)", level);
        Assert.Contains("CompareText(", level);

        var plain = Procedure(script, "function IsPlainFolder");
        Assert.Contains("(Attributes and $400) = 0", plain);

        // The final path comes from a handle opened on the link itself (never through it), as a directory, and the
        // owner must be Administrators or SYSTEM.
        var final = Procedure(script, "function FolderFinalPath");
        Assert.Contains("FILE_FLAG_BACKUP_SEMANTICS or FILE_FLAG_OPEN_REPARSE_POINT", final);
        Assert.Contains("GetFinalPathNameByHandleW(", final);
        Assert.Contains("GetSecurityInfo(", final);
        Assert.Contains("WinBuiltinAdministratorsSid", final);
        Assert.Contains("WinLocalSystemSid", final);
        Assert.Contains("FILE_FLAG_OPEN_REPARSE_POINT = $00200000;", script);
        Assert.Contains("FILE_FLAG_BACKUP_SEMANTICS = $02000000;", script);
    }

    [Fact]
    public void Every_delete_of_a_folder_tree_is_either_the_checked_service_folder_or_the_per_user_data_purge()
    {
        var script = Script();
        var calls = Regex.Matches(script, @"\bDelTree\(").Select(m => m.Index).ToList();
        Assert.Equal(3, calls.Count);

        var remove = Procedure(script, "procedure RemoveServiceFolder");
        var step = Procedure(script, "procedure CurUninstallStepChanged");
        var removeStart = script.IndexOf(remove, StringComparison.Ordinal);
        var stepStart = script.IndexOf(step, StringComparison.Ordinal);
        foreach (var call in calls)
        {
            var inRemove = call >= removeStart && call < removeStart + remove.Length;
            var inStep = call >= stepStart && call < stepStart + step.Length;
            Assert.True(inRemove || inStep, "a DelTree outside RemoveServiceFolder and the user data purge");
        }

        // The purge runs only for a per-user (non elevated) install and only on a checked per-user folder.
        Assert.Contains("(not IsAdminInstallMode)", step);
        Assert.Equal(2, Regex.Matches(step, @"if SafeUserDataPath\((?:SettingsPath|LogsPath)\) then DelTree\(").Count);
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

    [Fact]
    public void A_service_folder_level_must_also_have_an_admin_only_write_list()
    {
        var script = Script();

        // FolderFinalPath refuses a level whose DACL lets anyone but the trusted principals change it,
        // read from the same handle as the owner and the final path.
        var final = Procedure(script, "function FolderFinalPath");
        Assert.Matches(@"if not DaclIsAdminOnly\(Handle\) then\s+Exit;", final);

        var dacl = Procedure(script, "function DaclIsAdminOnly");
        Assert.Contains("GetSecurityInfoDacl", dacl);
        Assert.Contains("GetAclInformation", dacl);
        Assert.Contains("ReadAceHead", dacl);
        // A missing DACL grants everyone full control.
        Assert.Contains("if Dacl = 0 then Exit;", dacl);

        // Same rights and principals as AdminOnlyDirectory.OnlyTrustedCanChange.
        Assert.Contains("$500D0046", script);
        foreach (var sid in new[] { "S-1-5-32-544", "S-1-5-18", "S-1-5-80-956008885-3418522649-1831038044-1853292631-2271478464", "S-1-3-0" })
            Assert.Contains("'" + sid + "'", script);
    }
}
