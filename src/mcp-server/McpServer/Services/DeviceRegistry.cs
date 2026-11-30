// Services/DeviceRegistry.cs
using System.Collections.Concurrent;
using McpServer.Models;
using McpServer.Utilities;

namespace McpServer.Services;

public class DeviceRegistry
{
    private readonly ConcurrentDictionary<string, DeviceCard> _byName =
        new(StringComparer.OrdinalIgnoreCase);

    private readonly ConcurrentDictionary<string, string> _ipToName =
        new(StringComparer.OrdinalIgnoreCase);

    public IReadOnlyCollection<DeviceCard> All() => _byName.Values.ToList();

    public bool TryResolve(string nameOrIp, out DeviceCard card)
    {
        var key = HostnameNormalizer.Normalize(nameOrIp);

        if (_byName.TryGetValue(key, out card!)) return true;
        if (_byName.TryGetValue(nameOrIp, out card!)) return true;

        if (_ipToName.TryGetValue(nameOrIp, out var name)
            && _byName.TryGetValue(name, out card!)) return true;

        card = null!;
        return false;
    }

    public bool TryGetByHostname(string hostname, out DeviceCard card) =>
        _byName.TryGetValue(HostnameNormalizer.Normalize(hostname), out card!);

    public bool TryGetByNameOrIp(string nameOrIp, out DeviceCard card)
    {
        if (_byName.TryGetValue(nameOrIp, out card!)) return true;
        if (_ipToName.TryGetValue(nameOrIp, out var name)
            && _byName.TryGetValue(name, out card!)) return true;

        card = null!;
        return false;
    }

    public void ReplaceAll(IEnumerable<DeviceCard> devices)
    {
        _byName.Clear();
        _ipToName.Clear();
        foreach (var d in devices) Upsert(d);
    }

    public void Upsert(DeviceCard card)
    {
        if (card == null) return;

        var normalized = HostnameNormalizer.Normalize(card.Name);
        if (string.IsNullOrWhiteSpace(normalized)) return;

        card.Name = normalized;
        _byName[normalized] = card;

        if (!string.IsNullOrWhiteSpace(card.MgmtIp))
            _ipToName[card.MgmtIp] = normalized;

        foreach (var addr in card.Addresses)
        {
            if (!string.IsNullOrWhiteSpace(addr.Address) && addr.Address != "0.0.0.0")
            {
                _ipToName[addr.Address] = normalized;
            }
        }

    }

    public void ReplaceByPlatform(string platform, IEnumerable<DeviceCard> devices)
    {
        if (string.IsNullOrWhiteSpace(platform))
            return;

        var toRemove = _byName
            .Where(kv => string.Equals(kv.Value.Platform, platform, StringComparison.OrdinalIgnoreCase))
            .Select(kv => kv.Key)
            .ToList();

        foreach (var name in toRemove)
            _byName.TryRemove(name, out _);

        foreach (var kv in _ipToName.ToList())
        {
            if (!_byName.ContainsKey(kv.Value))
                _ipToName.TryRemove(kv.Key, out _);
        }

        if (devices != null)
        {
            foreach (var d in devices)
            {
                if (d == null) continue;

                var normalized = HostnameNormalizer.Normalize(d.Name);
                if (string.IsNullOrWhiteSpace(normalized)) continue;

                d.Name = normalized;
                d.Platform = platform;
                _byName[normalized] = d;

                if (!string.IsNullOrWhiteSpace(d.MgmtIp))
                    _ipToName[d.MgmtIp] = normalized;

                foreach (var addr in d.Addresses)
                    if (!string.IsNullOrWhiteSpace(addr.Address))
                        _ipToName[addr.Address] = normalized;
            }
        }
    }

    public bool Contains(string name) =>
        _byName.ContainsKey(HostnameNormalizer.Normalize(name));
}