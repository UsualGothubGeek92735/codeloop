using System.Text.RegularExpressions;

namespace ScriptGPT;

/// <summary>
/// Hard, non-configurable protection against damaging the host's network.
/// Enforced before permission checks, so no profile, allow-list or --yes can
/// override it. This is defense in depth: the app runs unprivileged, and
/// No Admin mode additionally removes sudo.
/// </summary>
public static class NetworkGuard
{
    private static readonly (string Reason, string Pattern)[] CommandRules =
    {
        ("change interfaces, addresses or routes", @"\bip\s+(link|addr|address|route|rule|neigh)\s+(add|del|delete|set|change|replace|flush|up|down)\b"),
        ("change interfaces", @"\b(ifconfig|iwconfig|iw)\b[^\n]*\b(up|down|add|del|set|essid|channel|txpower)\b"),
        ("use NetworkManager", @"\b(nmcli|nmtui)\b"),
        ("apply network configuration", @"\bnetplan\s+(apply|generate|try)\b"),
        ("renew DHCP leases", @"\b(dhclient|dhcpcd|udhcpc)\b"),
        ("change Wi-Fi", @"\b(wpa_supplicant|hostapd|wpa_cli)\b"),
        ("change routing or ARP", @"\b(route|arp)\s+(add|del|delete|flush)\b"),
        ("change firewall rules", @"\b(iptables|ip6tables|nft|ufw|firewall-cmd)\b"),
        ("change kernel network settings", @"\bsysctl\s+-w\s+net\."),
        ("restart or disable network services", @"\b(systemctl|service)\b[^\n]*\b(restart|stop|start|disable|enable|mask|kill)\b[^\n]*\b(NetworkManager|networking|systemd-networkd|dhcpcd|wpa_supplicant|hostapd|firewalld|ufw|nftables)\b"),
        ("kill network services", @"\b(kill|killall|pkill)\b[^\n]*(NetworkManager|dhcpcd|wpa_supplicant|systemd-networkd)"),
        ("change the MAC address", @"\bmacchanger\b"),
        ("change DNS settings", @"\b(resolvconf|systemd-resolve|resolvectl)\b[^\n]*\b(set|add|del|delete|flush|revert)\b"),
        ("change Windows network settings", @"\b(netsh|ipconfig\s+/(release|renew))\b"),
        ("change Windows adapters", @"\b(Disable|Restart|Set|Remove)-(NetAdapter|NetIPInterface|NetRoute|NetFirewall|DnsClient|NetConnection|NetTCPIP)\w*\b"),
        ("change Windows firewall", @"\b(New|Set|Remove)-NetFirewall\w*\b"),
    };

    private static readonly string[] UnixProtectedPaths =
    {
        "/etc/network",
        "/etc/netplan",
        "/etc/NetworkManager",
        "/etc/systemd/network",
        "/etc/resolv.conf",
        "/etc/dhcpcd.conf",
        "/etc/wpa_supplicant",
        "/etc/iptables",
        "/etc/ufw",
        "/etc/firewalld",
        "/etc/sysconfig/network",
        "/etc/sysconfig/network-scripts",
        "/etc/ppp",
        "/run/systemd/resolve",
        "/etc/hosts",
        "/etc/nsswitch.conf",
    };

    public static string? CommandReason(string command)
    {
        if (string.IsNullOrWhiteSpace(command))
            return null;
        foreach (var (reason, pattern) in CommandRules)
        {
            try
            {
                if (Regex.IsMatch(command, pattern, RegexOptions.IgnoreCase, TimeSpan.FromSeconds(1)))
                    return reason;
            }
            catch (RegexMatchTimeoutException)
            {
                return "the command could not be analysed safely";
            }
        }
        return null;
    }

    public static string? PathReason(string path)
    {
        string full;
        try
        {
            full = Path.GetFullPath(path);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return null;
        }

        if (OperatingSystem.IsWindows())
        {
            var system = Environment.GetFolderPath(Environment.SpecialFolder.System);
            var hosts = Path.Combine(system, "drivers", "etc", "hosts");
            return full.Equals(hosts, StringComparison.OrdinalIgnoreCase)
                ? "the Windows hosts file is protected"
                : null;
        }

        foreach (var protectedPath in UnixProtectedPaths)
        {
            if (full.Equals(protectedPath, StringComparison.Ordinal) ||
                full.StartsWith(protectedPath + "/", StringComparison.Ordinal))
                return $"{protectedPath} is protected";
        }
        return null;
    }
}
