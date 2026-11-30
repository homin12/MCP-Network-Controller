using System.ComponentModel;
using System.Text.Json;
using McpServer.Models;
using McpServer.Services;
using Microsoft.Extensions.Logging;
using ModelContextProtocol;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;

/// <summary>
/// Читает оперативную таблицу маршрутизации (RIB) через RESTCONF
/// (ietf-routing:routing-state, NMDA operational store).
/// </summary>
[McpServerToolType]
public class GetRoutingTableTool
{
    private readonly IRestconfClient _restconf;
    private readonly DeviceRegistry _registry;
    private readonly ILogger<GetRoutingTableTool> _logger;

    public GetRoutingTableTool(
        IRestconfClient restconf,
        DeviceRegistry registry,
        ILogger<GetRoutingTableTool> logger)
    {
        _restconf = restconf;
        _registry = registry;
        _logger = logger;
    }

    [McpServerTool(Name = "cisco-restconf_get_routing_table")]
    [Description(
        "Читает оперативную таблицу маршрутизации (RIB) устройства. Возвращает маршруты " +
        "с префиксами, next-hop, source-protocol и метриками. " +
        "Это состояние (state), а не конфигурация — только чтение.")]
    public async Task<IEnumerable<ContentBlock>> GetRoutingTableAsync(
        [Description("Бизнес-имя устройства, например Router-A")]
        string routerName,
        [Description("Имя routing-instance (по умолчанию 'default')")]
        string routingInstance = "default",
        [Description("Address family: ipv4 | ipv6 | all (по умолчанию ipv4)")]
        string addressFamily = "ipv4",
        [Description("Включать внутренние iVRF вида __Platform_iVRF:* (по умолчанию false)")]
        bool includeInternal = false,
        [Description("Фильтр по началу префикса, например '10.0.' (опционально)")]
        string? filterPrefix = null)
    {
        if (!_registry.TryResolve(routerName, out var card))
        {
            return Error(
                $"Устройство '{routerName}' не найдено. Доступные: " +
                $"[{string.Join(", ", _registry.All().Select(d => d.Name))}]");
        }

        if (string.IsNullOrWhiteSpace(card.MgmtIp))
            return Error($"У устройства '{card.Name}' нет management IP.");

        var baseUrl = $"https://{card.MgmtIp}/restconf";
        const string dataPath = "ietf-routing:routing-state";

        _logger.LogInformation(
            "cisco-restconf_get_routing_table: router={Router}, instance={Instance}, af={AF}",
            card.Name, routingInstance, addressFamily);

        try
        {
            var json = await _restconf.GetAsync(baseUrl, dataPath);

            var normalized = ParseRoutingState(
                json,
                routerName: card.Name,
                mgmtIp: card.MgmtIp,
                routingInstance: routingInstance,
                addressFamily: addressFamily,
                includeInternal: includeInternal,
                filterPrefix: filterPrefix);

            return Ok(normalized);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "get_routing_table failed on {Router}", card.Name);
            return Error($"cisco-restconf_get_routing_table на {card.Name}: {ex.Message}");
        }
    }

    private static object ParseRoutingState(
        string json,
        string routerName,
        string mgmtIp,
        string routingInstance,
        string addressFamily,
        bool includeInternal,
        string? filterPrefix)
    {
        using var doc = JsonDocument.Parse(json);

        if (!doc.RootElement.TryGetProperty("ietf-routing:routing-state", out var root))
        {
            return new
            {
                router = routerName,
                mgmt_ip = mgmtIp,
                error = "В ответе RESTCONF отсутствует ietf-routing:routing-state",
                raw_preview = json.Length > 400 ? json[..400] + "..." : json
            };
        }

        if (!root.TryGetProperty("routing-instance", out var instances)
            || instances.ValueKind != JsonValueKind.Array)
        {
            return new
            {
                router = routerName,
                mgmt_ip = mgmtIp,
                routing_instances = Array.Empty<object>(),
                note = "Ответ не содержит routing-instance"
            };
        }

        var resultInstances = new List<object>();

        foreach (var inst in instances.EnumerateArray())
        {
            var instName = GetString(inst, "name");
            if (string.IsNullOrEmpty(instName)) continue;

            if (!string.Equals(instName, routingInstance, StringComparison.OrdinalIgnoreCase))
                continue;

            if (!includeInternal
                && instName.StartsWith("__Platform_", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            var instType = StripPrefix(GetString(inst, "type"));
            var routerId = GetString(inst, "router-id");
            var protocols = ExtractProtocols(inst);
            var ribs = ExtractRibs(inst, addressFamily, filterPrefix);

            resultInstances.Add(new
            {
                name = instName,
                type = instType,
                router_id = routerId,
                protocols,
                ribs
            });
        }

        return new
        {
            router = routerName,
            mgmt_ip = mgmtIp,
            routing_instances = resultInstances
        };
    }

    private static List<string> ExtractProtocols(JsonElement inst)
    {
        var protocols = new List<string>();

        if (!inst.TryGetProperty("routing-protocols", out var rp)
            || !rp.TryGetProperty("routing-protocol", out var list)
            || list.ValueKind != JsonValueKind.Array)
        {
            return protocols;
        }

        foreach (var proto in list.EnumerateArray())
        {
            var ptype = GetString(proto, "type");
            if (!string.IsNullOrEmpty(ptype))
            {
                var name = StripPrefix(ptype);
                if (!protocols.Contains(name)) protocols.Add(name);
            }
        }

        return protocols;
    }

    private static List<object> ExtractRibs(
        JsonElement inst, string addressFamily, string? filterPrefix)
    {
        var ribs = new List<object>();

        if (!inst.TryGetProperty("ribs", out var ribsObj)
            || !ribsObj.TryGetProperty("rib", out var ribList)
            || ribList.ValueKind != JsonValueKind.Array)
        {
            return ribs;
        }

        foreach (var rib in ribList.EnumerateArray())
        {
            var ribName = GetString(rib, "name");
            var afRaw = GetString(rib, "address-family");
            var af = StripPrefix(afRaw);

            if (!MatchesAddressFamily(af, addressFamily)) continue;

            var routes = ExtractRoutes(rib, filterPrefix);

            ribs.Add(new
            {
                name = ribName,
                address_family = af,
                route_count = routes.Count,
                routes
            });
        }

        return ribs;
    }

    private static List<object> ExtractRoutes(JsonElement rib, string? filterPrefix)
    {
        var routes = new List<object>();

        if (!rib.TryGetProperty("routes", out var routesObj)
            || !routesObj.TryGetProperty("route", out var list)
            || list.ValueKind != JsonValueKind.Array)
        {
            return routes;
        }

        foreach (var route in list.EnumerateArray())
        {
            var prefix = GetString(route, "destination-prefix");
            if (string.IsNullOrEmpty(prefix)) continue;

            if (!string.IsNullOrEmpty(filterPrefix)
                && !prefix.StartsWith(filterPrefix, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            var nextHopIface = "";
            var nextHopAddr = "";
            if (route.TryGetProperty("next-hop", out var nh))
            {
                nextHopIface = GetString(nh, "outgoing-interface");
                nextHopAddr = GetString(nh, "next-hop-address");
            }

            var srcProto = StripPrefix(GetString(route, "source-protocol"));

            var metric = TryGetInt(route, "metric");
            var preference = TryGetInt(route, "route-preference");
            var active = route.TryGetProperty("active", out _);

            routes.Add(new
            {
                prefix,
                next_hop_interface = nextHopIface,
                next_hop_address = nextHopAddr,
                source_protocol = srcProto,
                metric,
                preference,
                active
            });
        }

        return routes;
    }


    private static string GetString(JsonElement el, string key)
    {
        if (el.TryGetProperty(key, out var v) && v.ValueKind == JsonValueKind.String)
            return v.GetString() ?? "";
        return "";
    }

    private static int TryGetInt(JsonElement el, string key)
    {
        if (el.TryGetProperty(key, out var v) && v.ValueKind == JsonValueKind.Number
            && v.TryGetInt32(out var i))
            return i;
        return 0;
    }

    private static string StripPrefix(string raw)
    {
        if (string.IsNullOrEmpty(raw)) return "";
        var idx = raw.IndexOf(':');
        return idx >= 0 ? raw[(idx + 1)..] : raw;
    }

    private static bool MatchesAddressFamily(string ribAf, string requested)
    {
        if (string.Equals(requested, "all", StringComparison.OrdinalIgnoreCase))
            return true;
        return ribAf.Contains(requested, StringComparison.OrdinalIgnoreCase);
    }

    private static IEnumerable<ContentBlock> Ok(object payload) =>
    [
        new TextContentBlock
        {
            Text = JsonSerializer.Serialize(payload,
                new JsonSerializerOptions { WriteIndented = true })
        }
    ];

    private static IEnumerable<ContentBlock> Error(string message) =>
    [
        new TextContentBlock
        {
            Text = JsonSerializer.Serialize(new { error = message },
                new JsonSerializerOptions { WriteIndented = true })
        }
    ];
}