using System.Text.RegularExpressions;

namespace CodeLoop;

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
    };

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
