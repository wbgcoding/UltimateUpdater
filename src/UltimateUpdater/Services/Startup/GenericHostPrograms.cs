using System.Collections.Frozen;
using System.IO;

namespace UltimateUpdater.Services.Startup;

/// <summary>
/// Programs that run whatever their arguments say instead of one fixed program of their own: shells, script hosts,
/// the Windows binaries that load or fetch code (the usual living-off-the-land set) and common language runtimes. An
/// entry that starts one of them says nothing about WHICH program it starts, so the startup guard never recognises an
/// entry by such a file, and the all-users startup folder editor refuses one as the target of a shortcut every account
/// would run.
/// </summary>
internal static class GenericHostPrograms
{
    private static readonly FrozenSet<string> Names = new[]
    {
        // Shells and script hosts.
        "cmd", "powershell", "powershell_ise", "pwsh", "wscript", "cscript", "mshta", "bash", "wsl", "wslhost", "conhost",
        "wt", "forfiles", "explorer", "hh", "mmc", "sh", "zsh", "mintty", "git-bash", "autohotkey", "autohotkey32", "autohotkey64",
        "autohotkeyu32", "autohotkeyu64", "autohotkeya32",
        // Windows binaries that load, install or fetch code.
        "rundll32", "regsvr32", "regasm", "regsvcs", "msiexec", "msbuild", "installutil", "cmstp", "certutil", "bitsadmin",
        "curl", "wget", "ftp", "tftp", "schtasks", "sc", "reg", "at", "pcalua", "wmic", "msdt", "odbcconf", "ieexec",
        "csc", "vbc", "jsc", "msxsl", "mavinject", "atbroker", "esentutl", "expand", "extrac32", "xwizard", "ttdinject",
        "finger", "winrm", "control", "runonce", "infdefaultinstall", "syncappvpublishingserver", "presentationhost", "netsh", "dllhost", "svchost",
        // Language runtimes that run a script or inline code from their arguments.
        "java", "javaw", "javaws", "node", "electron", "deno", "bun", "python", "pythonw", "py", "ruby", "perl", "php", "dotnet",
    }.ToFrozenSet(StringComparer.OrdinalIgnoreCase);

    private static readonly FrozenSet<string> ScriptExtensions = new[]
    {
        ".vbs", ".vbe", ".js", ".jse", ".wsf", ".wsh", ".ps1", ".hta", ".msi", ".msc", ".cpl", ".jar", ".scr", ".pif", ".com",
        ".reg", ".inf", ".sct",
    }.ToFrozenSet(StringComparer.OrdinalIgnoreCase);

    /// <summary>True when the file is a host program, or a script or installer type that needs one.</summary>
    internal static bool IsGenericHost(string? path)
    {
        if (string.IsNullOrWhiteSpace(path))
            return false;

        var file = path.Trim().Trim('"');
        var extension = Path.GetExtension(file);
        if (ScriptExtensions.Contains(extension))
            return true;

        var name = Path.GetFileNameWithoutExtension(file);
        return string.Equals(extension, ".exe", StringComparison.OrdinalIgnoreCase) && Names.Contains(name);
    }
}
