using System.Net;
using System.Net.Sockets;

namespace OpenSMB.Core.Security;

public static class IpFilterModes
{
    public const string Disabled = "Disabled";
    public const string AllowList = "AllowList";
    public const string BlockList = "BlockList";
    public const string Hybrid = "Hybrid";
}

/// <summary>
/// Evaluates IPv4/IPv6 client addresses against single-IP or CIDR subnet allow and block rules.
/// Block rules always take precedence over allow rules.
/// </summary>
public static class IpFilterEvaluator
{
    public static bool IsAllowed(IPAddress? address, bool enableIpFilter, IEnumerable<string>? allowedRules, IEnumerable<string>? blockedRules)
    {
        if (!enableIpFilter)
        {
            return true;
        }

        if (address is null)
        {
            return false;
        }

        var normalizedAddr = address.IsIPv4MappedToIPv6 ? address.MapToIPv4() : address;
        if (IPAddress.IsLoopback(normalizedAddr))
        {
            // Never lock out local diagnostics/stress tests on loopback
            return true;
        }

        var blocked = NormalizeRules(blockedRules);
        if (blocked.Any(rule => MatchesRule(normalizedAddr, rule)))
        {
            return false;
        }

        var allowed = NormalizeRules(allowedRules);
        if (allowed.Count > 0)
        {
            return allowed.Any(rule => MatchesRule(normalizedAddr, rule));
        }

        return true;
    }

    public static bool IsAllowed(IPAddress? address, string mode, IEnumerable<string>? rules)
    {
        if (string.Equals(mode, IpFilterModes.Disabled, StringComparison.OrdinalIgnoreCase) ||
            string.IsNullOrWhiteSpace(mode))
        {
            return true;
        }

        if (string.Equals(mode, IpFilterModes.AllowList, StringComparison.OrdinalIgnoreCase))
        {
            return IsAllowed(address, enableIpFilter: true, allowedRules: rules, blockedRules: null);
        }

        if (string.Equals(mode, IpFilterModes.BlockList, StringComparison.OrdinalIgnoreCase))
        {
            return IsAllowed(address, enableIpFilter: true, allowedRules: null, blockedRules: rules);
        }

        return true;
    }

    private static List<string> NormalizeRules(IEnumerable<string>? rules) =>
        rules?
            .Where(r => !string.IsNullOrWhiteSpace(r))
            .Select(r => r.Trim())
            .ToList() ?? new List<string>();

    public static bool IsValidRule(string? rule)
    {
        if (string.IsNullOrWhiteSpace(rule)) return false;
        return TryParseCidr(rule.Trim(), out _, out _);
    }

    public static bool MatchesRule(IPAddress address, string rule)
    {
        if (!TryParseCidr(rule, out var network, out var prefixLength))
        {
            return false;
        }

        var addr = address.IsIPv4MappedToIPv6 ? address.MapToIPv4() : address;
        var net = network.IsIPv4MappedToIPv6 ? network.MapToIPv4() : network;

        if (addr.AddressFamily != net.AddressFamily)
        {
            return false;
        }

        var addrBytes = addr.GetAddressBytes();
        var netBytes = net.GetAddressBytes();

        int fullBytes = prefixLength / 8;
        int remainingBits = prefixLength % 8;

        for (int i = 0; i < fullBytes; i++)
        {
            if (addrBytes[i] != netBytes[i]) return false;
        }

        if (remainingBits > 0)
        {
            int mask = 0xFF << (8 - remainingBits);
            if ((addrBytes[fullBytes] & mask) != (netBytes[fullBytes] & mask))
            {
                return false;
            }
        }

        return true;
    }

    private static bool TryParseCidr(string rule, out IPAddress network, out int prefixLength)
    {
        network = IPAddress.None;
        prefixLength = 0;

        var parts = rule.Split('/', StringSplitOptions.TrimEntries);
        if (parts.Length is < 1 or > 2)
        {
            return false;
        }

        if (!IPAddress.TryParse(parts[0], out var parsedIp))
        {
            return false;
        }

        var normalized = parsedIp.IsIPv4MappedToIPv6 ? parsedIp.MapToIPv4() : parsedIp;
        int maxBits = normalized.AddressFamily == AddressFamily.InterNetwork ? 32 : 128;

        if (parts.Length == 1)
        {
            network = normalized;
            prefixLength = maxBits;
            return true;
        }

        if (!int.TryParse(parts[1], out int parsedPrefix) || parsedPrefix < 0 || parsedPrefix > maxBits)
        {
            return false;
        }

        network = normalized;
        prefixLength = parsedPrefix;
        return true;
    }
}
