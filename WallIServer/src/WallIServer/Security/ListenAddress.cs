using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Text.RegularExpressions;

namespace WallIServer.Security;

/// <summary>
/// Checks the address to listen on. Kestrel takes a host it doesn't know for "all networks" and a port it
/// can't read for 80, so a typo would silently open a server that was meant for one machine.
/// </summary>
public static partial class ListenAddress
{
    public const string ConfigKey = "Kestrel:Endpoints:Http:Url";

    [GeneratedRegex(@"^https?://(?<host>\[[^\]]+\]|[^:/\s]+):(?<port>[0-9]{1,5})/?$", RegexOptions.IgnoreCase)]
    private static partial Regex Pattern();

    /// <summary>What is wrong with the address, or null.</summary>
    public static string? Problem(string url)
    {
        var match = Pattern().Match(url);
        if (match.Success
            && IsKnownHost(match.Groups["host"].Value)
            && int.Parse(match.Groups["port"].Value, CultureInfo.InvariantCulture) is > 0 and <= IPEndPoint.MaxPort)
            return null;
        return $"Can't listen on '{url}'. The address must be an IP address (IPv6 in brackets) or localhost, and the port a "
            + "number from 1 to 65535. An installed server takes both from /etc/walliserver/walliserver.env.";
    }

    private static bool IsKnownHost(string host)
    {
        if (host is "*" or "+" || host.Equals("localhost", StringComparison.OrdinalIgnoreCase)) return true;
        if (host[0] == '[') return IPAddress.TryParse(host[1..^1], out var v6) && v6.AddressFamily == AddressFamily.InterNetworkV6;
        return IPAddress.TryParse(host, out var ip) && ip.ToString() == host; // no shorthands such as 127.1
    }
}
