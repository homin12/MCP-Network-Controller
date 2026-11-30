using System.ComponentModel;
using System.Globalization;
using System.Text.Json;
using McpServer.Models;
using McpServer.Services;
using Microsoft.Extensions.Logging;
using ModelContextProtocol;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;

/// <summary>
/// Диагностика интерфейсов Cisco IOS-XE: счётчики, ошибки, дропы, состояние линка.
/// Читает ietf-interfaces:interfaces-state (operational store) через RESTCONF.
/// </summary>
[McpServerToolType]
public class GetInterfaceStatsTool
{
    private readonly IRestconfClient _restconf;
    private readonly DeviceRegistry _registry;
    private readonly ILogger<GetInterfaceStatsTool> _logger;

    private const int MaxSampleIntervalSeconds = 30;
    private const int RecentlyCameUpThresholdSeconds = 60;

    public GetInterfaceStatsTool(
        IRestconfClient restconf,
        DeviceRegistry registry,
        ILogger<GetInterfaceStatsTool> logger)
    {
        _restconf = restconf;
        _registry = registry;
        _logger = logger;
    }

    [McpServerTool(Name = "cisco-restconf_get_interface_stats")]
    [Description(
        "Читает оперативную статистику интерфейсов. Возвращает счётчики in/out, errors, " +
        "discards, admin/oper status, время последнего изменения и диагностические флаги. " +
        "При sampleIntervalSeconds > 0 делает второй сэмпл и возвращает дельты и скорости.")]
    public async Task<IEnumerable<ContentBlock>> GetInterfaceStatsAsync(
        [Description("Бизнес-имя устройства, например Router-A")]
        string routerName,

        [Description("Имя интерфейса. Если не задано — вернуть все.")]
        string? interfaceName = null,

        [Description("Включать интерфейсы с admin или oper = down (по умолчанию true — нужно для диагностики)")]
        bool includeDown = true,

        [Description("Включать виртуальные интерфейсы (Loopback, Control Plane, Tunnel и т.п.)")]
        bool includeVirtual = false,

        [Description("Вернуть только интерфейсы с проблемами (cable down, errors > 0, discards > 0)")]
        bool onlyWithProblems = false,

        [Description("Интервал повторного сэмпла в секундах (0 = без сэмплирования; максимум 30). " +
                     "При значении > 0 инструмент возвращает дельты и скорости.")]
        int sampleIntervalSeconds = 0)
    {
        if (!_registry.TryResolve(routerName, out var card))
        {
            return Error(
                $"Устройство '{routerName}' не найдено. Доступные: " +
                $"[{string.Join(", ", _registry.All().Select(d => d.Name))}]");
        }

        if (string.IsNullOrWhiteSpace(card.MgmtIp))
            return Error($"У устройства '{card.Name}' нет management IP.");

        sampleIntervalSeconds = Math.Clamp(sampleIntervalSeconds, 0, MaxSampleIntervalSeconds);

        var baseUrl = $"https://{card.MgmtIp}/restconf";
        const string dataPath = "ietf-interfaces:interfaces-state";

        _logger.LogInformation(
            "cisco-restconf_get_interface_stats: router={Router}, iface={Iface}, sample={Sample}s",
            card.Name, interfaceName ?? "all", sampleIntervalSeconds);

        try
        {
            var raw1 = await _restconf.GetAsync(baseUrl, dataPath);
            var snapshot1 = ParseInterfaces(raw1);

            InterfacesSnapshot? snapshot2 = null;
            if (sampleIntervalSeconds > 0)
            {
                await Task.Delay(sampleIntervalSeconds * 1000);
                var raw2 = await _restconf.GetAsync(baseUrl, dataPath);
                snapshot2 = ParseInterfaces(raw2);
            }

            var result = BuildResult(
                card, snapshot1, snapshot2, sampleIntervalSeconds,
                interfaceName, includeDown, includeVirtual, onlyWithProblems);

            return Ok(result);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "get_interface_stats failed on {Router}", card.Name);
            return Error($"cisco-restconf_get_interface_stats на {card.Name}: {ex.Message}");
        }
    }


    private InterfacesSnapshot ParseInterfaces(string json)
    {
        var snapshot = new InterfacesSnapshot();

        using var doc = JsonDocument.Parse(json);

        if (!doc.RootElement.TryGetProperty("ietf-interfaces:interfaces-state", out var root))
            return snapshot;

        if (!root.TryGetProperty("interface", out var list)
            || list.ValueKind != JsonValueKind.Array)
            return snapshot;

        foreach (var iface in list.EnumerateArray())
        {
            var name = GetString(iface, "name");
            if (string.IsNullOrEmpty(name)) continue;

            var parsed = new InterfaceSnapshot
            {
                Name = name,
                Type = StripPrefix(GetString(iface, "type")),
                AdminStatus = GetString(iface, "admin-status"),
                OperStatus = GetString(iface, "oper-status"),
                LastChange = GetString(iface, "last-change"),
                IfIndex = TryGetInt(iface, "if-index"),
                PhysAddress = GetString(iface, "phys-address"),
                SpeedBps = TryGetLong(iface, "speed"),
            };

            if (iface.TryGetProperty("statistics", out var stats)
                && stats.ValueKind == JsonValueKind.Object)
            {
                parsed.Statistics = ParseStatistics(stats);
            }

            snapshot.Interfaces[name] = parsed;
        }

        return snapshot;
    }

    private InterfaceStatistics ParseStatistics(JsonElement stats)
    {
        return new InterfaceStatistics
        {
            DiscontinuityTime = GetString(stats, "discontinuity-time"),
            InOctets = TryGetLong(stats, "in-octets"),
            InUnicastPkts = TryGetLong(stats, "in-unicast-pkts"),
            InBroadcastPkts = TryGetLong(stats, "in-broadcast-pkts"),
            InMulticastPkts = TryGetLong(stats, "in-multicast-pkts"),
            InDiscards = TryGetLong(stats, "in-discards"),
            InErrors = TryGetLong(stats, "in-errors"),
            InUnknownProtos = TryGetLong(stats, "in-unknown-protos"),
            OutOctets = TryGetLong(stats, "out-octets"),
            OutUnicastPkts = TryGetLong(stats, "out-unicast-pkts"),
            OutBroadcastPkts = TryGetLong(stats, "out-broadcast-pkts"),
            OutMulticastPkts = TryGetLong(stats, "out-multicast-pkts"),
            OutDiscards = TryGetLong(stats, "out-discards"),
            OutErrors = TryGetLong(stats, "out-errors"),
        };
    }


    private object BuildResult(
        DeviceCard card,
        InterfacesSnapshot s1,
        InterfacesSnapshot? s2,
        int sampleIntervalSeconds,
        string? interfaceName,
        bool includeDown,
        bool includeVirtual,
        bool onlyWithProblems)
    {
        var now = DateTime.UtcNow;
        var collectedAt = now.ToString("O", CultureInfo.InvariantCulture);
        var resultInterfaces = new List<object>();

        foreach (var (name, iface) in s1.Interfaces)
        {
            if (!string.IsNullOrWhiteSpace(interfaceName)
                && !string.Equals(name, interfaceName, StringComparison.OrdinalIgnoreCase))
                continue;

            if (!includeVirtual && IsVirtual(iface)) continue;

            if (!includeDown
                && (!string.Equals(iface.AdminStatus, "up", StringComparison.OrdinalIgnoreCase)
                    || !string.Equals(iface.OperStatus, "up", StringComparison.OrdinalIgnoreCase)))
                continue;

            InterfaceSnapshot? second = null;
            if (s2 != null) s2.Interfaces.TryGetValue(name, out second);

            var diag = BuildDiagnostics(iface, second, now);
            var deltas = BuildDeltas(iface, second, sampleIntervalSeconds);

            if (onlyWithProblems && !diag.HasAnyProblem) continue;

            resultInterfaces.Add(new
            {
                name = iface.Name,
                type = iface.Type,
                is_virtual = IsVirtual(iface),
                admin_status = iface.AdminStatus,
                oper_status = iface.OperStatus,
                link_state = diag.LinkState,
                last_change = iface.LastChange,
                seconds_since_last_change = diag.SecondsSinceLastChange,
                if_index = iface.IfIndex,
                phys_address = iface.PhysAddress,
                speed_mbps = iface.SpeedBps > 0 ? iface.SpeedBps.Value / 1_000_000 : (long?)null,
                statistics = BuildStatistics(iface),
                deltas,
                diagnostics = new
                {
                    admin_up_oper_down = diag.AdminUpOperDown,
                    has_errors = diag.HasErrors,
                    has_discards = diag.HasDiscards,
                    has_unknown_protos = diag.HasUnknownProtos,
                    recently_came_up = diag.RecentlyCameUp,
                    flapping_detected = diag.FlappingDetected,
                    in_error_ppm = diag.InErrorPpm,
                    out_error_ppm = diag.OutErrorPpm,
                    in_discard_ppm = diag.InDiscardPpm,
                    out_discard_ppm = diag.OutDiscardPpm,
                },
            });
        }

        return new
        {
            router = card.Name,
            mgmt_ip = card.MgmtIp,
            collected_at = collectedAt,
            sample_interval_seconds = sampleIntervalSeconds,
            interface_count = resultInterfaces.Count,
            interfaces = resultInterfaces,
        };
    }

    private object BuildStatistics(InterfaceSnapshot iface)
    {
        var s = iface.Statistics ?? new InterfaceStatistics();
        return new
        {
            discontinuity_time = s.DiscontinuityTime,
            in_octets = s.InOctets,
            in_unicast_pkts = s.InUnicastPkts,
            in_broadcast_pkts = s.InBroadcastPkts,
            in_multicast_pkts = s.InMulticastPkts,
            in_discards = s.InDiscards,
            in_errors = s.InErrors,
            in_unknown_protos = s.InUnknownProtos,
            out_octets = s.OutOctets,
            out_unicast_pkts = s.OutUnicastPkts,
            out_broadcast_pkts = s.OutBroadcastPkts,
            out_multicast_pkts = s.OutMulticastPkts,
            out_discards = s.OutDiscards,
            out_errors = s.OutErrors,
        };
    }

    private object? BuildDeltas(InterfaceSnapshot s1, InterfaceSnapshot? s2, int intervalSec)
    {
        if (s2 == null || intervalSec <= 0) return null;
        if (s1.Statistics == null || s2.Statistics == null) return null;

        var a = s1.Statistics;
        var b = s2.Statistics;

        long dInOctets = b.InOctets - a.InOctets;
        long dOutOctets = b.OutOctets - a.OutOctets;
        long dInPkts = b.InUnicastPkts - a.InUnicastPkts;
        long dOutPkts = b.OutUnicastPkts - a.OutUnicastPkts;
        long dInErrors = b.InErrors - a.InErrors;
        long dOutErrors = b.OutErrors - a.OutErrors;
        long dInDiscards = b.InDiscards - a.InDiscards;
        long dOutDiscards = b.OutDiscards - a.OutDiscards;

        double inMbps = dInOctets * 8.0 / intervalSec / 1_000_000.0;
        double outMbps = dOutOctets * 8.0 / intervalSec / 1_000_000.0;
        double inPps = dInPkts / (double)intervalSec;
        double outPps = dOutPkts / (double)intervalSec;

        return new
        {
            in_octets_delta = dInOctets,
            out_octets_delta = dOutOctets,
            in_unicast_pkts_delta = dInPkts,
            out_unicast_pkts_delta = dOutPkts,
            in_errors_delta = dInErrors,
            out_errors_delta = dOutErrors,
            in_discards_delta = dInDiscards,
            out_discards_delta = dOutDiscards,
            in_mbps = Math.Round(inMbps, 3),
            out_mbps = Math.Round(outMbps, 3),
            in_pps = Math.Round(inPps, 2),
            out_pps = Math.Round(outPps, 2),
        };
    }

    private Diagnostics BuildDiagnostics(
        InterfaceSnapshot iface,
        InterfaceSnapshot? second,
        DateTime nowUtc)
    {
        var diag = new Diagnostics();

        bool adminUp = string.Equals(iface.AdminStatus, "up", StringComparison.OrdinalIgnoreCase);
        bool operUp = string.Equals(iface.OperStatus, "up", StringComparison.OrdinalIgnoreCase);

        diag.AdminUpOperDown = adminUp && !operUp;

        if (!adminUp) diag.LinkState = "admin_down";
        else if (!operUp) diag.LinkState = "down";
        else diag.LinkState = "up";

        if (DateTimeOffset.TryParse(iface.LastChange, CultureInfo.InvariantCulture,
            DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal,
            out var lastChange))
        {
            var seconds = (long)(nowUtc - lastChange.UtcDateTime).TotalSeconds;
            if (seconds >= 0) diag.SecondsSinceLastChange = seconds;

            if (adminUp && operUp && seconds >= 0 && seconds < RecentlyCameUpThresholdSeconds)
            {
                diag.RecentlyCameUp = true;
                diag.LinkState = "recently_came_up";
            }
        }

        if (second != null)
        {
            var oper1 = iface.OperStatus;
            var oper2 = second.OperStatus;
            if (!string.Equals(oper1, oper2, StringComparison.OrdinalIgnoreCase))
            {
                diag.FlappingDetected = true;
                diag.LinkState = "flapping";
            }
        }

        var s = iface.Statistics;
        if (s != null)
        {
            diag.HasErrors = s.InErrors > 0 || s.OutErrors > 0;
            diag.HasDiscards = s.InDiscards > 0 || s.OutDiscards > 0;
            diag.HasUnknownProtos = s.InUnknownProtos > 0;

            long inTotal = s.InUnicastPkts + s.InBroadcastPkts + s.InMulticastPkts;
            long outTotal = s.OutUnicastPkts + s.OutBroadcastPkts + s.OutMulticastPkts;

            diag.InErrorPpm = Ppm(s.InErrors, inTotal);
            diag.OutErrorPpm = Ppm(s.OutErrors, outTotal);
            diag.InDiscardPpm = Ppm(s.InDiscards, inTotal);
            diag.OutDiscardPpm = Ppm(s.OutDiscards, outTotal);
        }

        diag.HasAnyProblem =
            diag.AdminUpOperDown || diag.HasErrors || diag.HasDiscards
            || diag.FlappingDetected;

        return diag;
    }

    private static long Ppm(long errors, long total)
    {
        if (total <= 0) return 0;
        return (long)Math.Round(errors * 1_000_000.0 / total);
    }

    private static bool IsVirtual(InterfaceSnapshot iface)
    {
        var t = iface.Type ?? "";
        if (t.Contains("Loopback", StringComparison.OrdinalIgnoreCase)) return true;
        if (t.Equals("softwareLoopback", StringComparison.OrdinalIgnoreCase)) return true;
        if (t.Equals("tunnel", StringComparison.OrdinalIgnoreCase)) return true;
        if (t.Equals("l2vlan", StringComparison.OrdinalIgnoreCase)) return true;
        if (t.Equals("propVirtual", StringComparison.OrdinalIgnoreCase)) return true;
        if (t.Equals("other", StringComparison.OrdinalIgnoreCase)) return true;
        if (iface.Name.Contains("Control Plane", StringComparison.OrdinalIgnoreCase)) return true;
        if (iface.Name.StartsWith("Loopback", StringComparison.OrdinalIgnoreCase)) return true;
        return false;
    }


    private static string GetString(JsonElement el, string key)
        => el.TryGetProperty(key, out var v) && v.ValueKind == JsonValueKind.String
            ? v.GetString() ?? "" : "";

    private static int TryGetInt(JsonElement el, string key)
    {
        if (!el.TryGetProperty(key, out var v)) return 0;
        if (v.ValueKind == JsonValueKind.Number && v.TryGetInt32(out var n)) return n;
        if (v.ValueKind == JsonValueKind.String
            && int.TryParse(v.GetString(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var s))
            return s;
        return 0;
    }

    private static long TryGetLong(JsonElement el, string key)
    {
        if (!el.TryGetProperty(key, out var v)) return 0L;
        if (v.ValueKind == JsonValueKind.Number)
        {
            if (v.TryGetInt64(out var n)) return n;
            if (v.TryGetDouble(out var d)) return (long)d;
        }
        if (v.ValueKind == JsonValueKind.String
            && long.TryParse(v.GetString(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var s))
            return s;
        return 0L;
    }

    private static long? TryGetLongNullable(JsonElement el, string key)
        => el.TryGetProperty(key, out _) ? TryGetLong(el, key) : null;

    private static string StripPrefix(string raw)
    {
        if (string.IsNullOrEmpty(raw)) return "";
        var idx = raw.IndexOf(':');
        return idx >= 0 ? raw[(idx + 1)..] : raw;
    }

    private static IEnumerable<ContentBlock> Ok(object payload) =>
        [new TextContentBlock { Text = JsonSerializer.Serialize(payload,
            new JsonSerializerOptions { WriteIndented = true }) }];

    private static IEnumerable<ContentBlock> Error(string message) =>
        [new TextContentBlock { Text = JsonSerializer.Serialize(new { error = message },
            new JsonSerializerOptions { WriteIndented = true }) }];


    private sealed class InterfacesSnapshot
    {
        public Dictionary<string, InterfaceSnapshot> Interfaces { get; } =
            new(StringComparer.OrdinalIgnoreCase);
    }

    private sealed class InterfaceSnapshot
    {
        public string Name { get; set; } = "";
        public string Type { get; set; } = "";
        public string AdminStatus { get; set; } = "";
        public string OperStatus { get; set; } = "";
        public string LastChange { get; set; } = "";
        public int IfIndex { get; set; }
        public string PhysAddress { get; set; } = "";
        public long? SpeedBps { get; set; }
        public InterfaceStatistics? Statistics { get; set; }
    }

    private sealed class InterfaceStatistics
    {
        public string DiscontinuityTime { get; set; } = "";
        public long InOctets { get; set; }
        public long InUnicastPkts { get; set; }
        public long InBroadcastPkts { get; set; }
        public long InMulticastPkts { get; set; }
        public long InDiscards { get; set; }
        public long InErrors { get; set; }
        public long InUnknownProtos { get; set; }
        public long OutOctets { get; set; }
        public long OutUnicastPkts { get; set; }
        public long OutBroadcastPkts { get; set; }
        public long OutMulticastPkts { get; set; }
        public long OutDiscards { get; set; }
        public long OutErrors { get; set; }
    }

    private sealed class Diagnostics
    {
        public string LinkState { get; set; } = "unknown";
        public long? SecondsSinceLastChange { get; set; }
        public bool AdminUpOperDown { get; set; }
        public bool HasErrors { get; set; }
        public bool HasDiscards { get; set; }
        public bool HasUnknownProtos { get; set; }
        public bool RecentlyCameUp { get; set; }
        public bool FlappingDetected { get; set; }
        public long InErrorPpm { get; set; }
        public long OutErrorPpm { get; set; }
        public long InDiscardPpm { get; set; }
        public long OutDiscardPpm { get; set; }
        public bool HasAnyProblem { get; set; }
    }
}