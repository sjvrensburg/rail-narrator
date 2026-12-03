using System.Net;
using System.Net.Sockets;

namespace RailNarrator.Infrastructure;

/// <summary>
/// Whether an OpenAI-compatible endpoint is a model on this machine or the reader's own network,
/// which serves one request at a time, or a hosted service, which answers several at once.
/// </summary>
/// <remarks>
/// Decided by the address alone, without a lookup. An address that cannot be read counts as
/// local: asking it one passage at a time is slower, never wrong.
/// </remarks>
public static class EndpointLocality
{
    private static readonly string[] LocalSuffixes = [".localhost", ".local", ".lan", ".internal", ".home.arpa"];

    public static bool IsLocal(string? address)
    {
        if (string.IsNullOrWhiteSpace(address) || !Uri.TryCreate(address.Trim(), UriKind.Absolute, out var uri)) return true;
        if (uri.IsLoopback) return true;
        string host = uri.IdnHost.Trim('[', ']').TrimEnd('.');
        if (host.Equals("localhost", StringComparison.OrdinalIgnoreCase)) return true;
        if (LocalSuffixes.Any(s => host.EndsWith(s, StringComparison.OrdinalIgnoreCase))) return true;
        if (IPAddress.TryParse(host, out var ip)) return IsPrivate(ip);
        return !host.Contains('.');   // a name of one label is a machine on the network
    }

    /// <summary>Loopback, private, link-local and shared (carrier-grade NAT, Tailscale) addresses.</summary>
    private static bool IsPrivate(IPAddress ip)
    {
        if (IPAddress.IsLoopback(ip)) return true;
        if (ip.IsIPv4MappedToIPv6) ip = ip.MapToIPv4();
        if (ip.AddressFamily == AddressFamily.InterNetworkV6)
            return ip.IsIPv6LinkLocal || ip.IsIPv6UniqueLocal || ip.IsIPv6SiteLocal;
        byte[] b = ip.GetAddressBytes();
        return b[0] == 10
            || (b[0] == 172 && b[1] >= 16 && b[1] <= 31)
            || (b[0] == 192 && b[1] == 168)
            || (b[0] == 169 && b[1] == 254)
            || (b[0] == 100 && b[1] >= 64 && b[1] <= 127)
            || b[0] == 0;
    }

    /// <summary>
    /// How many maths passages to ask about at once: several for a hosted service, one for a model
    /// on this machine or the local network.
    /// </summary>
    public static int MathsConcurrency(LlmProvider provider, string? address)
        => provider is LlmProvider.Anthropic or LlmProvider.OpenAi || !EndpointLocality.IsLocal(address) ? 3 : 1;
}
