using System.Text.RegularExpressions;

namespace ScriptGPT;

/// <summary>
/// Classifies shell/SSH commands. Only genuinely risky commands need approval;
/// ordinary commands run without prompting.
/// </summary>
public static class CommandRisk
{
    private static readonly (string Label, string Pattern)[] Rules =
    {
        ("deletes files", @"\b(rm|rmdir|del|erase|shred|truncate)\b"),
        ("formats or overwrites a disk", @"\b(mkfs(\.\w+)?|format|dd)\b"),
        ("shuts down or restarts the machine", @"\b(shutdown|reboot|poweroff|halt)\b"),
        ("kills processes", @"\b(kill(all)?|pkill|killall)\b"),
        ("changes system services", @"\b(systemctl|service)\s+(\S+\s+)?(stop|disable|mask|restart|kill)\b"),
        ("installs or removes software", @"\b(apt(-get)?|dpkg|pacman|dnf|yum|zypper|brew|winget|choco)\s+(install|remove|purge|uninstall|upgrade|update)\b"),
        ("changes permissions or ownership", @"\b(chmod|chown|chgrp)\b"),
        ("uses elevated privileges", @"\b(sudo|doas|runas|su)\b"),
        ("rewrites git history or discards work", @"\bgit\s+(reset\s+--hard|clean\s+-[a-z]*f|push\s+--force|checkout\s+--\s+\.)"),
        ("pipes a download into a shell", @"\b(curl|wget)\b[^\n|]*\|\s*(sh|bash|zsh|python[0-9.]*)"),
        ("writes raw device data", @">\s*/dev/(sd|nvme|mmcblk|disk)"),
        ("changes users or passwords", @"\b(user(add|del|mod)|passwd|visudo)\b"),
        ("edits the Windows registry", @"\b(reg\s+delete|Remove-Item)\b"),
        ("removes Windows files or services", @"\b(Remove-Item|del|rd|rmdir|Stop-Service|Set-Service|sc\.exe\s+(stop|delete))\b"),
        ("modifies disks", @"\b(Format-Volume|Clear-Disk|Remove-Partition|diskpart|format)\b"),
        ("restarts the computer", @"\b(Restart-Computer|Stop-Computer)\b"),
        ("changes the execution policy", @"\bSet-ExecutionPolicy\b"),
        ("runs downloaded content", @"\b(Invoke-Expression|iex)\b.*\b(DownloadString|Invoke-WebRequest|curl|wget)\b"),
        ("stops processes", @"\b(Stop-Process|taskkill)\b"),
    };

    private static readonly (string Label, string Pattern)[] AdminRules =
    {
        ("uses sudo", @"\b(sudo|doas|runas|pkexec|gsudo)\b"),
        ("switches to another user", @"\bsu\b(\s|$)"),
        ("requests an elevated Windows process", @"Start-Process[^\n]*-Verb\s+RunAs"),
        ("manages system services", @"\b(systemctl|service)\s+(\S+\s+)?(start|stop|restart|enable|disable|mask)\b"),
        ("mounts or swaps filesystems", @"\b(mount|umount|swapon|swapoff)\b"),
        ("manages users or passwords", @"\b(useradd|usermod|userdel|passwd|visudo|chpasswd)\b"),
        ("writes to system directories", @">\s*/(etc|usr|boot|var|opt)/"),
        ("edits system settings", @"\b(reg\s+(add|delete)\b[^\n]*HKLM|Set-Service\b|Stop-Service\b|Add-WindowsCapability\b|\bdism\b|\bbcdedit\b)"),
        ("modifies disks", @"\b(diskpart|Format-Volume|Clear-Disk|Remove-Partition)\b"),
        ("manages Windows accounts", @"\bnet\s+(user|localgroup)\b"),
        ("installs system packages", @"\b(apt-get|apt|dnf|yum|pacman|zypper)\s+(install|remove|purge|upgrade|dist-upgrade)\b"),
        ("installs with Chocolatey", @"\bchoco\s+install\b"),
    };

    public static bool RequiresAdmin(string command)
    {
        if (string.IsNullOrWhiteSpace(command))
            return false;
        foreach (var (_, pattern) in AdminRules)
        {
            try
            {
                if (Regex.IsMatch(command, pattern, RegexOptions.IgnoreCase, TimeSpan.FromSeconds(1)))
                    return true;
            }
            catch (RegexMatchTimeoutException)
            {
                return true;
            }
        }
        return false;
    }

    public static string? Match(string command)
    {
        if (string.IsNullOrWhiteSpace(command))
            return null;
        foreach (var (label, pattern) in Rules)
        {
            try
            {
                if (Regex.IsMatch(command, pattern, RegexOptions.IgnoreCase, TimeSpan.FromSeconds(1)))
                    return label;
            }
            catch (RegexMatchTimeoutException)
            {
                // Treat pathological input as risky.
                return "could not be safely analysed";
            }
        }
        return null;
    }

    public static bool IsRisky(string command) => Match(command) is not null;
}
