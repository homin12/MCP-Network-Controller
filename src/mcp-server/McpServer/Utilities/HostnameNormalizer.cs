// Utilities/HostnameNormalizer.cs
namespace McpServer.Utilities;

public static class HostnameNormalizer
{
    /// <summary>
    /// Router-B.nirdomain.local → Router-B
    /// </summary>
    public static string Normalize(string raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return "";
        var trimmed = raw.Trim();
        var dotIdx = trimmed.IndexOf('.');
        return dotIdx > 0 ? trimmed.Substring(0, dotIdx) : trimmed;
    }

    /// <summary>
    /// Проверяет, принадлежит ли IP management-подсети.
    /// </summary>
    public static bool IsInSubnet(string ip, string cidr)
    {
        if (string.IsNullOrWhiteSpace(ip) || string.IsNullOrWhiteSpace(cidr)) return false;
        var parts = cidr.Split('/');
        if (parts.Length != 2 || !int.TryParse(parts[1], out var prefix)) return false;

        if (!System.Net.IPAddress.TryParse(ip, out var ipAddr)) return false;
        if (!System.Net.IPAddress.TryParse(parts[0], out var netAddr)) return false;

        var ipBytes = ipAddr.GetAddressBytes();
        var netBytes = netAddr.GetAddressBytes();
        if (ipBytes.Length != netBytes.Length) return false;

        int fullBytes = prefix / 8;
        int remainingBits = prefix % 8;

        for (int i = 0; i < fullBytes; i++)
            if (ipBytes[i] != netBytes[i]) return false;

        if (remainingBits > 0)
        {
            int mask = 0xFF << (8 - remainingBits);
            if ((ipBytes[fullBytes] & mask) != (netBytes[fullBytes] & mask)) return false;
        }
        return true;
    }
}