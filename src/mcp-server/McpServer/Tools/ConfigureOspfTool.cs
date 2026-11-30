using System.ComponentModel;
using System.Net;
using System.Net.Sockets;
using System.Text.Json;
using McpServer.Models;
using McpServer.Services;
using Microsoft.Extensions.Logging;
using ModelContextProtocol;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;

/// <summary>
/// Развёртывание и удаление OSPF-процесса на Cisco IOS-XE через RESTCONF.
/// PATCH — создать/обновить процесс; DELETE — удалить по process-id.
/// </summary>
[McpServerToolType]
public class ConfigureOspfTool
{
    private readonly IRestconfClient _restconf;
    private readonly DeviceRegistry _registry;
    private readonly ILogger<ConfigureOspfTool> _logger;

    public ConfigureOspfTool(
        IRestconfClient restconf,
        DeviceRegistry registry,
        ILogger<ConfigureOspfTool> logger)
    {
        _restconf = restconf;
        _registry = registry;
        _logger = logger;
    }

    [McpServerTool(Name = "cisco-restconf_configure_ospf")]
    [Description(
        "Развёртывает, обновляет или удаляет OSPF-процесс. " +
        "Для create обязательны routerId и минимум одна network-запись " +
        "(ip + wildcard mask + area). mask — WILDCARD (0.0.0.255), не subnet-mask. " +
        "Для delete достаточно processId.")]
    public async Task<IEnumerable<ContentBlock>> ConfigureOspfAsync(
        [Description("Бизнес-имя устройства, например Router-A")]
        string routerName,

        [Description("Действие: 'create' (PATCH/PUT) или 'delete' (DELETE)")]
        string action,

        [Description("OSPF process-id (1..65535)")]
        int processId,

        [Description("OSPF router-id (IPv4), обязателен для create. Например 1.1.1.1")]
        string? routerId = null,

        [Description("Список сетей для анонса. Обязателен для create. " +
                     "mask — WILDCARD (0.0.0.255). area — '0' или '0.0.0.1'.")]
        OspfNetwork[]? networks = null,

        [Description("true → PUT (заменить сети процесса), false → PATCH (merge, добавить). " +
                     "По умолчанию false.")]
        bool replace = false)
    {
        if (!_registry.TryResolve(routerName, out var card))
        {
            return Error($"Устройство '{routerName}' не найдено. " +
                         $"Доступные: [{string.Join(", ", _registry.All().Select(d => d.Name))}]");
        }


        if (string.IsNullOrWhiteSpace(card.MgmtIp))
            return Error($"У устройства '{card.Name}' нет management IP.");

        action = (action ?? "").Trim().ToLowerInvariant();
        if (action != "create" && action != "delete")
            return Error($"action должен быть 'create' или 'delete', получено '{action}'.");

        if (processId < 1 || processId > 65535)
            return Error($"processId должен быть в диапазоне 1..65535, получено {processId}.");

        var baseUrl = $"https://{card.MgmtIp}/restconf";
        string dataPath;

        if (action == "delete")
        {
            dataPath = $"Cisco-IOS-XE-native:native/router/ospf={processId}";

            _logger.LogInformation(
                "cisco-restconf_configure_ospf DELETE: {Router} process={ProcessId}",
                card.Name, processId);

            try
            {
                var raw = await _restconf.DeleteAsync(baseUrl, dataPath);

                return Ok(new
                {
                    action = "delete",
                    router = card.Name,
                    mgmt_ip = card.MgmtIp,
                    process_id = processId,
                    path = dataPath,
                    result = raw,
                    success = true
                });
            }
            catch (HttpRequestException ex)
            {
                bool notFound = ex.Message.Contains("404", StringComparison.OrdinalIgnoreCase)
                    || ex.Message.Contains("Not Found", StringComparison.OrdinalIgnoreCase);

                _logger.LogWarning(ex, "delete OSPF failed on {Router}", card.Name);

                return Ok(new
                {
                    action = "delete",
                    router = card.Name,
                    process_id = processId,
                    success = notFound,
                    already_absent = notFound,
                    note = notFound
                        ? $"OSPF process {processId} уже отсутствует — изменений не потребовалось."
                        : null,
                    error = notFound ? null : ex.Message
                });
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "delete OSPF error on {Router}", card.Name);
                return Error($"DELETE на {card.Name}: {ex.Message}");
            }
        }


        if (string.IsNullOrWhiteSpace(routerId)
            || !IPAddress.TryParse(routerId, out var rid)
            || rid.AddressFamily != AddressFamily.InterNetwork
            || routerId == "0.0.0.0"
            || routerId == "255.255.255.255")
        {
            return Error(
                $"Для create требуется валидный router-id IPv4 (не 0.0.0.0 / 255.255.255.255). " +
                $"Получено: '{routerId}'.");
        }

        if (networks == null || networks.Length == 0)
            return Error("Для create требуется минимум одна network-запись.");


        for (int i = 0; i < networks.Length; i++)
        {
            var n = networks[i];
            if (n == null) return Error($"networks[{i}] = null.");

            if (!IPAddress.TryParse(n.Ip, out var nip)
                || nip.AddressFamily != AddressFamily.InterNetwork)
            {
                return Error($"networks[{i}].ip некорректен: '{n.Ip}'.");
            }

            if (!IsValidWildcardMask(n.Mask))
            {
                return Error(
                    $"networks[{i}].mask = '{n.Mask}' — не wildcard mask. " +
                    $"Ожидается инвертированная contiguous-маска (например 0.0.0.255, 0.0.255.255). " +
                    $"Subnet-mask (255.255.255.0) здесь не подходит.");
            }

            if (!IsValidArea(n.Area))
            {
                return Error(
                    $"networks[{i}].area = '{n.Area}' — некорректна. " +
                    $"Ожидается число 0..4294967295 или dotted-decimal (например 0.0.0.1).");
            }
        }


        var networkList = networks.Select(n => new Dictionary<string, object>
        {
            ["ip"] = n.Ip,
            ["mask"] = n.Mask,
            ["area"] = n.Area
        }).ToList();

        var ospfEntry = new Dictionary<string, object>
        {
            ["id"] = processId,
            ["router-id"] = routerId,
            ["network"] = networkList
        };

        var payloadObj = new Dictionary<string, object>
        {
            ["Cisco-IOS-XE-ospf:ospf"] = new List<Dictionary<string, object>> { ospfEntry }
        };
        var payload = JsonSerializer.Serialize(payloadObj);

        string method;
        if (replace)
        {
            dataPath = $"Cisco-IOS-XE-native:native/router/ospf={processId}";
            method = "PUT";
        }
        else
        {
            dataPath = "Cisco-IOS-XE-native:native/router/ospf";
            method = "PATCH";
        }

        _logger.LogInformation(
            "cisco-restconf_configure_ospf {Method}: {Router} process={Pid} router-id={Rid} networks={Count}",
            method, card.Name, processId, routerId, networks.Length);

        try
        {
            var raw = method == "PUT"
                ? await _restconf.PutAsync(baseUrl, dataPath, payload)
                : await _restconf.PatchAsync(baseUrl, dataPath, payload);

            return Ok(new
            {
                action = "create",
                method,
                router = card.Name,
                mgmt_ip = card.MgmtIp,
                process_id = processId,
                router_id = routerId,
                networks = networks,
                path = dataPath,
                payload = JsonDocument.Parse(payload).RootElement,
                result = raw,
                success = true
            });
        }
        catch (Exception ex)
        {
            _logger.LogError(ex,
                "configure_ospf failed on {Router} process={Pid}",
                card.Name, processId);
            return Error(
                $"configure_ospf на {card.Name} (process {processId}): {ex.Message}");
        }
    }


    private static bool IsValidWildcardMask(string mask)
    {
        if (string.IsNullOrWhiteSpace(mask)) return false;
        if (!IPAddress.TryParse(mask, out var ip)
            || ip.AddressFamily != AddressFamily.InterNetwork)
            return false;

        var b = ip.GetAddressBytes();
        uint w = ((uint)b[0] << 24) | ((uint)b[1] << 16) | ((uint)b[2] << 8) | b[3];

        // wildcard должен быть contiguous (нули слева, единицы справа).
        return (w & (w + 1)) == 0;
    }


    private static bool IsValidArea(string area)
    {
        if (string.IsNullOrWhiteSpace(area)) return false;

        if (long.TryParse(area, out var num))
            return num >= 0 && num <= 4294967295L;

        if (IPAddress.TryParse(area, out var ip)
            && ip.AddressFamily == AddressFamily.InterNetwork)
            return true;

        return false;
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