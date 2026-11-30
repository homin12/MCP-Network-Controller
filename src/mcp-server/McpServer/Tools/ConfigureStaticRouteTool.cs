using System.ComponentModel;
using System.Net;
using System.Text.Json;
using McpServer.Models;
using McpServer.Services;
using Microsoft.Extensions.Logging;
using ModelContextProtocol;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;

/// <summary>
/// Управление статическими маршрутами Cisco IOS-XE через RESTCONF.
/// PATCH — создать/обновить маршрут, DELETE — удалить.
/// </summary>
[McpServerToolType]
public class ConfigureStaticRouteTool
{
    private readonly IRestconfClient _restconf;
    private readonly DeviceRegistry _registry;
    private readonly ILogger<ConfigureStaticRouteTool> _logger;

    public ConfigureStaticRouteTool(
        IRestconfClient restconf,
        DeviceRegistry registry,
        ILogger<ConfigureStaticRouteTool> logger)
    {
        _restconf = restconf;
        _registry = registry;
        _logger = logger;
    }

    [McpServerTool(Name = "cisco-restconf_configure_static_route")]
    [Description(
        "Создаёт, обновляет или удаляет статический маршрут на устройстве. " +
        "Параметры prefix и mask должны быть валидными IPv4; mask — только contiguous " +
        "(например, 255.255.255.0). next_hop — валидный IPv4-адрес. " +
        "Для удаления передайте action='delete' и достаточно prefix+mask.")]
    public async Task<IEnumerable<ContentBlock>> ConfigureStaticRouteAsync(
        [Description("Бизнес-имя устройства, например Router-A")]
        string routerName,

        [Description("Действие: 'create' (PATCH) или 'delete' (DELETE)")]
        string action,

        [Description("Целевой префикс, например 10.50.0.0")]
        string prefix,

        [Description("Маска подсети, например 255.255.255.0 (contiguous)")]
        string mask,

        [Description("Next-hop IPv4, например 10.0.0.2. Для delete не требуется.")]
        string? nextHop = null,

        [Description("Administrative distance (1..255), опционально")]
        int? distance = null,

        [Description("Описание маршрута, опционально")]
        string? name = null)
    {
        if (!_registry.TryResolve(routerName, out var card))
        {
            return Error($"Устройство '{routerName}' не найдено. Доступные: " +
                         $"[{string.Join(", ", _registry.All().Select(d => d.Name))}]");
        }

        if (string.IsNullOrWhiteSpace(card.MgmtIp))
            return Error($"У устройства '{card.Name}' нет management IP.");

        action = (action ?? "").Trim().ToLowerInvariant();
        if (action != "create" && action != "delete")
        {
            return Error($"action должен быть 'create' или 'delete', получено '{action}'.");
        }

        if (!IPAddress.TryParse(prefix, out var prefixIp)
            || prefixIp.AddressFamily != System.Net.Sockets.AddressFamily.InterNetwork)
        {
            return Error($"Некорректный IPv4-префикс: '{prefix}'.");
        }

        if (!IsValidSubnetMask(mask))
        {
            return Error(
                $"Некорректная маска подсети '{mask}'. Маска должна быть contiguous " +
                $"(например 255.255.255.0, 255.255.255.252). Wildcard-mask не поддерживается.");
        }

        string? normalizedNextHop = null;
        if (action == "create")
        {
            if (string.IsNullOrWhiteSpace(nextHop)
                || !IPAddress.TryParse(nextHop, out var nh)
                || nh.AddressFamily != System.Net.Sockets.AddressFamily.InterNetwork
                || nextHop == "0.0.0.0")
            {
                return Error(
                    $"Для create требуется валидный next-hop IPv4 (не 0.0.0.0). " +
                    $"Получено: '{nextHop}'.");
            }
            normalizedNextHop = nextHop;

            if (distance.HasValue && (distance.Value < 1 || distance.Value > 255))
                return Error($"distance должен быть в диапазоне 1..255, получено {distance}.");

            if (!string.IsNullOrWhiteSpace(name))
            {
                if (name.Length > 63)
                    return Error("name не должен превышать 63 символа.");
                name = name.Replace(' ', '_');
            }
        }

        var baseUrl = $"https://{card.MgmtIp}/restconf";

        if (action == "delete")
        {
            var dataPath =
                $"Cisco-IOS-XE-native:native/ip/route/" +
                $"ip-route-interface-forwarding-list={prefix},{mask}";

            _logger.LogInformation(
                "cisco-restconf_configure_static_route DELETE: {Router} {Prefix}/{Mask}",
                card.Name, prefix, mask);

            try
            {
                var raw = await _restconf.DeleteAsync(baseUrl, dataPath);

                return Ok(new
                {
                    action = "delete",
                    router = card.Name,
                    mgmt_ip = card.MgmtIp,
                    prefix,
                    mask,
                    path = dataPath,
                    result = raw,
                    success = true
                });
            }
            catch (HttpRequestException ex)
            {
                bool notFound = ex.Message.Contains("404", StringComparison.OrdinalIgnoreCase)
                    || ex.Message.Contains("Not Found", StringComparison.OrdinalIgnoreCase);

                _logger.LogWarning(ex, "delete static route failed on {Router}", card.Name);

                return Ok(new
                {
                    action = "delete",
                    router = card.Name,
                    prefix,
                    mask,
                    success = notFound,
                    already_absent = notFound,
                    note = notFound
                        ? "Маршрут уже отсутствует на устройстве — изменений не потребовалось."
                        : null,
                    error = notFound ? null : ex.Message
                });
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "delete static route error on {Router}", card.Name);
                return Error($"DELETE на {card.Name}: {ex.Message}");
            }
        }

        var fwdEntry = new Dictionary<string, object>
        {
            ["fwd"] = normalizedNextHop!
        };
        var fwdList = new List<Dictionary<string, object>> { fwdEntry };

        var routeEntry = new Dictionary<string, object>
        {
            ["prefix"] = prefix,
            ["mask"] = mask,
            ["fwd-list"] = fwdList
        };
        if (distance.HasValue) routeEntry["distance"] = distance.Value;
        if (!string.IsNullOrWhiteSpace(name)) routeEntry["name"] = name;

        var payloadObj = new Dictionary<string, object>
        {
            ["Cisco-IOS-XE-native:route"] = new Dictionary<string, object>
            {
                ["ip-route-interface-forwarding-list"] = new List<Dictionary<string, object>> { routeEntry }
            }
        };
        var payload = JsonSerializer.Serialize(payloadObj);

        const string patchPath = "Cisco-IOS-XE-native:native/ip/route";

        _logger.LogInformation(
            "cisco-restconf_configure_static_route PATCH: {Router} {Prefix}/{Mask} via {NH}",
            card.Name, prefix, mask, normalizedNextHop);

        try
        {
            var raw = await _restconf.PatchAsync(baseUrl, patchPath, payload);

            return Ok(new
            {
                action = "create",
                router = card.Name,
                mgmt_ip = card.MgmtIp,
                prefix,
                mask,
                next_hop = normalizedNextHop,
                distance,
                name,
                path = patchPath,
                payload = JsonDocument.Parse(payload).RootElement,
                result = raw,
                success = true
            });
        }
        catch (Exception ex)
        {
            _logger.LogError(ex,
                "PATCH static route failed on {Router} {Prefix}/{Mask}",
                card.Name, prefix, mask);
            return Error($"PATCH на {card.Name} ({prefix}/{mask} via {normalizedNextHop}): {ex.Message}");
        }
    }


    private static bool IsValidSubnetMask(string mask)
    {
        if (!IPAddress.TryParse(mask, out var ip)
            || ip.AddressFamily != System.Net.Sockets.AddressFamily.InterNetwork)
            return false;

        var b = ip.GetAddressBytes();
        uint v = ((uint)b[0] << 24) | ((uint)b[1] << 16) | ((uint)b[2] << 8) | b[3];

        if (v == 0) return false;
        if (v == 0xFFFFFFFF) return true;

        uint inv = ~v;
        return (inv & (inv + 1)) == 0;
    }

    private static IEnumerable<ContentBlock> Ok(object payload) =>
        [new TextContentBlock
        {
            Text = JsonSerializer.Serialize(payload,
                new JsonSerializerOptions { WriteIndented = true })
        }];

    private static IEnumerable<ContentBlock> Error(object payload) =>
        [new TextContentBlock
        {
            Text = JsonSerializer.Serialize(
                payload is string s ? new { error = s } : payload,
                new JsonSerializerOptions { WriteIndented = true })
        }];
}