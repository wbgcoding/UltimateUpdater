using UltimateUpdater.Services.Security;
using Xunit;

namespace UltimateUpdater.Tests;

/// <summary>
/// ProcessRunner's hard backstop: this app must never issue a command that formats/partitions
/// a drive, touches boot config, disables Defender, or deletes inside the Windows system directory,
/// regardless of caller. Every current caller only ever issues package-manager-style commands, so none
/// of this should fire in practice; these tests exist so it is proven, not assumed.
/// </summary>
public class CommandDenyListTests
{
    [Theory]
    [InlineData(@"C:\Windows\System32\format.com")]
    [InlineData("format.exe")]
    [InlineData(@"C:\Windows\System32\diskpart.exe")]
    [InlineData("bcdedit.exe")]
    [InlineData("bootrec.exe")]
    [InlineData("vssadmin.exe")]
    public void Always_denied_executables_are_refused_regardless_of_arguments(string executable)
    {
        Assert.True(CommandDenyList.IsDenied(executable, ["/help"], out var reason));
        Assert.NotEmpty(reason);
    }

    [Theory]
    [InlineData("powershell.exe", "Set-MpPreference -DisableRealtimeMonitoring $true")]
    [InlineData("pwsh.exe", "Set-MpPreference -DisableIOAVProtection $true")]
    [InlineData("sc.exe", "config WinDefend start= disabled")]
    [InlineData("sc.exe", "stop WinDefend")]
    [InlineData("sc.exe", "delete WinDefend")]
    [InlineData("sc", "DELETE windefend")]
    public void Defender_disabling_command_lines_are_refused(string executable, string argument)
    {
        Assert.True(CommandDenyList.IsDenied(executable, [argument], out var reason));
        Assert.Contains("defender", reason, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Deleting_inside_the_windows_directory_via_powershell_is_refused()
    {
        var windir = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
        Assert.True(CommandDenyList.IsDenied(
            "powershell.exe", [$"Remove-Item -Recurse -Force {windir}\\System32"], out var reason));
        Assert.Contains("system directory", reason, StringComparison.OrdinalIgnoreCase);
    }

    [Theory]
    [InlineData(@"rm -Recurse -Force C:\Windows\System32")]
    [InlineData(@"ri -Force C:\Windows\System32\drivers")]
    [InlineData(@"erase C:\Windows\System32\kernel32.dll")]
    [InlineData(@"del C:\Windows\System32\kernel32.dll")]
    [InlineData(@"Remove-Item -Recurse c:/windows/system32")]
    [InlineData(@"rm -r C:/Windows/System32")]
    [InlineData(@"Remove-Item -Recurse $env:windir\System32")]
    [InlineData(@"rm -r $env:windir/System32")]
    [InlineData(@"del %windir%\System32\drivers\etc\hosts")]
    [InlineData(@"rd /s /q %SystemRoot%\System32")]
    [InlineData(@"rm -r ${env:windir}\System32")]
    [InlineData(@"Remove-Item -Recurse ${env:SystemRoot}/System32")]
    public void Short_delete_verbs_and_other_windows_folder_spellings_are_refused(string argumentLine)
    {
        // One joined argument line, as -Command carries it: the verb may open the line.
        Assert.True(CommandDenyList.IsDenied("powershell.exe", [argumentLine], out var reason));
        Assert.Contains("system directory", reason, StringComparison.OrdinalIgnoreCase);
        Assert.True(CommandDenyList.IsDenied("pwsh.exe", ["-Command", argumentLine], out _));
    }

    [Theory]
    [InlineData(@"/c rd /s /q C:\Windows\System32")]
    [InlineData(@"/c rmdir /s /q C:\Windows\Temp\x")]
    [InlineData(@"/c del /f /q C:\Windows\System32\kernel32.dll")]
    [InlineData(@"/c erase C:\Windows\System32\drivers\etc\hosts")]
    [InlineData(@"/c del C:/Windows/System32/kernel32.dll")]
    [InlineData(@"/c rd /s /q %windir%\System32")]
    [InlineData(@"/c del %SystemRoot%\System32\drivers\etc\hosts")]
    [InlineData(@"/c rd /s /q %SystemDrive%\Windows\System32")]
    [InlineData(@"/c ""rd /s /q C:\Windows\System32""")]
    [InlineData(@"/cdel C:\Windows\System32\kernel32.dll")]
    [InlineData(@"/c d^el C:\Windows\System32\kernel32.dll")]
    [InlineData(@"/k echo hi & del C:\Windows\notepad.exe")]
    public void Deleting_inside_the_windows_directory_via_cmd_is_refused(string argumentLine)
    {
        Assert.True(CommandDenyList.IsDenied("cmd.exe", [argumentLine], out var reason));
        Assert.Contains("system directory", reason, StringComparison.OrdinalIgnoreCase);
        Assert.True(CommandDenyList.IsDenied("cmd", argumentLine.Split(' '), out _));
        Assert.True(CommandDenyList.IsDenied(@"C:\Windows\System32\CMD.EXE", [argumentLine], out _));
    }

    [Theory]
    [InlineData(@"/c del C:\Users\Someone\AppData\Local\Temp\update.tmp")]
    [InlineData(@"/c rd /s /q C:\Users\Someone\AppData\Local\Temp\wu-stage")]
    [InlineData(@"/c echo %windir%")]
    [InlineData(@"/c dir C:\Windows\System32")]
    [InlineData(@"/c npm update -g eslint")]
    [InlineData(@"/c winget upgrade --id Mozilla.Firefox --silent")]
    [InlineData(@"/d /c ""C:\Program Files\nodejs\npm.cmd"" install")]
    public void Ordinary_cmd_command_lines_are_not_denied(string argumentLine)
    {
        Assert.False(CommandDenyList.IsDenied("cmd.exe", [argumentLine], out _));
        Assert.False(CommandDenyList.IsDenied("cmd", argumentLine.Split(' '), out _));
    }

    [Theory]
    [InlineData(@"rm C:\Users\Someone\AppData\Local\Temp\update.tmp")]
    [InlineData(@"del C:/Users/Someone/Temp/update.tmp")]
    [InlineData(@"Get-ChildItem $env:TEMP -Filter *-rm-*")]
    [InlineData(@"Write-Output $env:windir")]
    public void Short_delete_verbs_outside_the_windows_folder_are_not_denied(string argumentLine)
    {
        Assert.False(CommandDenyList.IsDenied("powershell.exe", [argumentLine], out _));
    }

    [Theory]
    [InlineData("winget.exe", "upgrade --id Mozilla.Firefox --silent")]
    [InlineData("choco.exe", "upgrade firefox -y")]
    [InlineData("powershell.exe", "Update-Module -Name PSReadLine")]
    [InlineData("npm.cmd", "update -g eslint")]
    public void Ordinary_package_manager_commands_are_never_denied(string executable, string argumentLine)
    {
        Assert.False(CommandDenyList.IsDenied(executable, argumentLine.Split(' '), out _));
    }

    [Fact]
    public void Removing_an_ordinary_user_file_via_powershell_is_not_denied()
    {
        // "remove-item" alone must not be enough, only the combination with a Windows-directory path.
        Assert.False(CommandDenyList.IsDenied(
            "powershell.exe", [@"Remove-Item -Force C:\Users\Someone\AppData\Local\Temp\update.tmp"], out _));
    }

    [Theory]
    [InlineData("diskpart")]
    [InlineData("DISKPART")]
    [InlineData("diskpart.exe")]
    [InlineData("diskpart.exe.")]
    [InlineData("diskpart.exe::$DATA")]
    [InlineData(@"C:\Windows\System32\diskpart")]
    [InlineData(" diskpart")]
    [InlineData("\"diskpart.exe\"")]
    [InlineData("\"C:\\Windows\\System32\\diskpart.exe\"")]
    [InlineData("format")]
    [InlineData("format.com")]
    [InlineData("vssadmin")]
    [InlineData("bcdedit")]
    public void Denied_names_match_with_or_without_an_extension_or_trailing_noise(string executable)
    {
        Assert.True(CommandDenyList.IsDenied(executable, ["/help"], out _));
    }

    [Theory]
    [InlineData("sc", "stop WinDefend")]
    [InlineData("sc.exe", "stop WinDefend")]
    [InlineData("powershell", "Set-MpPreference -DisableRealtimeMonitoring $true")]
    [InlineData("pwsh.exe", "Set-MpPreference -DisableRealtimeMonitoring $true")]
    public void Defender_disabling_is_refused_for_names_without_an_extension(string executable, string argument)
    {
        Assert.True(CommandDenyList.IsDenied(executable, [argument], out _));
    }

    [Theory]
    [InlineData("diskpartx.exe", "/help")]
    [InlineData("format-helper.exe", "/help")]
    [InlineData("winget", "upgrade --all")]
    [InlineData("scoop.cmd", "update")]
    [InlineData("sc.exe", "query")]
    public void Look_alike_names_are_not_denied(string executable, string argumentLine)
    {
        Assert.False(CommandDenyList.IsDenied(executable, argumentLine.Split(' '), out _));
    }

    [Theory]
    [InlineData("powershell.exe", "-NoProfile -EncodedCommand SQBFAFgA")]
    [InlineData("pwsh", "-enc SQBFAFgA")]
    [InlineData("powershell", "-e SQBFAFgA")]
    [InlineData("powershell", "-ec SQBFAFgA")]
    [InlineData("powershell", "/Enc SQBFAFgA")]
    [InlineData("pwsh.exe", "--encodedcommand SQBFAFgA")]
    [InlineData("powershell", "-encodedcommand:SQBFAFgA")]
    [InlineData(@"C:\Windows\System32\WindowsPowerShell\v1.0\powershell.exe", "-noni -EnCo SQBFAFgA")]
    [InlineData("cmd.exe", "/c powershell -enc SQBFAFgA")]
    [InlineData("cmd.exe", "/c \"pow^ershell.exe\" -e^nc SQBFAFgA")]
    public void An_elevated_powershell_with_an_encoded_script_is_refused(string executable, string argumentLine)
    {
        Assert.True(CommandDenyList.IsDeniedWhenElevated(executable, [argumentLine], out var reason));
        Assert.Contains("encoded", reason, StringComparison.OrdinalIgnoreCase);
    }

    [Theory]
    [InlineData("powershell.exe", "-NoProfile -NonInteractive -ExecutionPolicy Bypass -Command Get-Package")]
    [InlineData("powershell", "-ep Bypass -ex Bypass -File C:\\x.ps1")]
    [InlineData("powershell", "-Command Select-String -e foo -Encoding utf8")]
    [InlineData("powershell", "-File script.ps1 -enc whatever")]
    [InlineData("winget.exe", "upgrade --id Some.App -e")]
    [InlineData("cmd.exe", "/c echo -enc")]
    public void Ordinary_elevated_commands_are_not_refused(string executable, string argumentLine)
    {
        Assert.False(CommandDenyList.IsDeniedWhenElevated(executable, [argumentLine], out _));
    }
}
