using System.ComponentModel;
using System.Net;
using System.Net.Sockets;
using System.Text.Json;
using System.Text.RegularExpressions;
using McpServer.Models;
using McpServer.Services;
using Microsoft.Extensions.Logging;
using ModelContextProtocol;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;

[McpServerToolType]
public class ManageAclTool
{
    private readonly IRestconfClient _restconf;
    private readonly DeviceRegistry _registry;
    private readonly ILogger<ManageAclTool> _logger;

    private static readonly Regex AclNameRegex =
        new(@"^[A-Za-z0-9_\-\.]{1,64}$", RegexOptions.Compiled);

    private static readonly Regex InterfaceRegex =
        new(@"^([A-Za-z\-]+?)(\d[\d/\.]*)$", RegexOptions.Compiled);

    private static readonly HashSet<string> ValidProtocols = new(StringComparer.OrdinalIgnoreCase)
    {
        "ip", "ipv6", "tcp", "udp", "icmp", "igmp", "gre", "esp", "ahp",
        "eigrp", "ospf", "pim", "sctp", "nos"
    };

    public ManageAclTool(
        IRestconfClient restconf,
        DeviceRegistry registry,
        ILogger<ManageAclTool> logger)
    {
        _restconf = restconf;
        _registry = registry;
        _logger = logger;
    }

    [McpServerTool(Name = "cisco-restconf_manage_acl")]
    [Description(
    "Управляет extended ACL через RESTCONF. " +
    "Действия: " +
    "create — создать ACL (или обновить/заменить) с набором правил; " +
    "delete — удалить ACL по имени (нужно сначала detach от всех интерфейсов); " +
    "delete_rule — удалить одно конкретное правило по sequence из существующего ACL; " +
    "attach — привязать ACL к интерфейсу (in/out); " +
    "detach — отвязать ACL от интерфейса (in/out). " +
    "Правила: source/dest = any | host | network; для tcp/udp можно задать dest_port.")]
    public async Task<IEnumerable<ContentBlock>> ManageAclAsync(
    [Description("Бизнес-имя устройства, например Router-A")]
    string routerName,

    [Description("Действие: create | delete | delete_rule | attach | detach")]
    string action,

    [Description("Имя ACL, например BLOCK-MALICIOUS-TRAFFIC. ")]
    string aclName,

    [Description("Правила ACL — обязательны только для action=create.")]
    AclRuleInput[]? rules = null,

    [Description("Номер правила (sequence) — обязателен только для action=delete_rule. " +
                 "Например 20.")]
    int? ruleSequence = null,

    [Description("Имя интерфейса — обязательно для action=attach/detach. ")]
    string? interfaceName = null,

    [Description("Направление: in | out. Обязательно для attach/detach, по умолчанию in.")]
    string? direction = null,

    [Description("Для action=create: true → сначала удалить ACL (если существует), " +
                 "затем создать заново. По умолчанию false (merge-семантика).")]
    bool replace = false)
    {
        if (!_registry.TryResolve(routerName, out var card))
            return Error($"Устройство '{routerName}' не найдено. Доступные: " +
                         $"[{string.Join(", ", _registry.All().Select(d => d.Name))}]");

        if (string.IsNullOrWhiteSpace(card.MgmtIp))
            return Error($"У устройства '{card.Name}' нет management IP.");

        action = (action ?? "").Trim().ToLowerInvariant();
        if (action is not ("create" or "delete" or "delete_rule" or "attach" or "detach"))
            return Error(
                $"action должен быть create|delete|delete_rule|attach|detach, " +
                $"получено '{action}'.");

        if (string.IsNullOrWhiteSpace(aclName) || !AclNameRegex.IsMatch(aclName))
            return Error($"Некорректное имя ACL '{aclName}'. Допустимы A-Z, a-z, 0-9, _, -, . (1..64).");

        var baseUrl = $"https://{card.MgmtIp}/restconf";

        return action switch
        {
            "create" => await HandleCreateAsync(card, baseUrl, aclName, rules, replace),
            "delete" => await HandleDeleteAsync(card, baseUrl, aclName),
            "delete_rule" => await HandleDeleteRuleAsync(card, baseUrl, aclName, ruleSequence),
            "attach" => await HandleAttachAsync(card, baseUrl, aclName, interfaceName, direction, attach: true),
            "detach" => await HandleAttachAsync(card, baseUrl, aclName, interfaceName, direction, attach: false),
            _ => Error($"unreachable: {action}")
        };
    }


    private async Task<IEnumerable<ContentBlock>> HandleCreateAsync(
        DeviceCard card, string baseUrl, string aclName,
        AclRuleInput[]? rules, bool replace)
    {
        if (rules == null || rules.Length == 0)
            return Error("Для action=create требуется минимум одно правило в rules.");

        for (int i = 0; i < rules.Length; i++)
        {
            var r = rules[i];
            if (r == null) return Error($"rules[{i}] = null.");

            if (r.Sequence <= 0)
                return Error($"rules[{i}].sequence должен быть > 0.");

            var act = (r.Action ?? "").ToLowerInvariant();
            if (act != "permit" && act != "deny")
                return Error($"rules[{i}].action = '{r.Action}', ожидается permit|deny.");

            if (string.IsNullOrWhiteSpace(r.Protocol) || !ValidProtocols.Contains(r.Protocol))
                return Error($"rules[{i}].protocol = '{r.Protocol}'. " +
                             $"Поддерживается: {string.Join(", ", ValidProtocols)}.");

            var srcErr = ValidateEndpoint("source", r.SourceType, r.SourceValue);
            if (srcErr != null) return Error($"rules[{i}]: {srcErr}");

            var dstErr = ValidateEndpoint("dest", r.DestType, r.DestValue);
            if (dstErr != null) return Error($"rules[{i}]: {dstErr}");

            if (r.DestPort.HasValue && (r.DestPort.Value < 1 || r.DestPort.Value > 65535))
                return Error($"rules[{i}].dest_port должен быть 1..65535.");

            if (r.DestPort.HasValue
                && !string.Equals(r.Protocol, "tcp", StringComparison.OrdinalIgnoreCase)
                && !string.Equals(r.Protocol, "udp", StringComparison.OrdinalIgnoreCase))
                return Error($"rules[{i}].dest_port применим только для protocol=tcp|udp.");
        }

        if (replace)
        {
            _logger.LogInformation("manage_acl create replace=true: pre-delete {Acl}", aclName);
            try { await _restconf.DeleteAsync(baseUrl, AclDeletePath(aclName)); }
            catch { }
        }

        var seqRules = rules.OrderBy(r => r.Sequence).Select(r => new Dictionary<string, object?>
        {
            ["sequence"] = r.Sequence,
            ["ace-rule"] = BuildAceRule(r)
        }).ToList();

        var payload = JsonSerializer.Serialize(new Dictionary<string, object?>
        {
            ["Cisco-IOS-XE-native:access-list"] = new Dictionary<string, object?>
            {
                ["Cisco-IOS-XE-acl:extended"] = new List<Dictionary<string, object?>>
                {
                    new()
                    {
                        ["name"] = aclName,
                        ["access-list-seq-rule"] = seqRules
                    }
                }
            }
        });

        const string path = "Cisco-IOS-XE-native:native/ip/access-list";

        _logger.LogInformation("manage_acl create {Acl} ({N} rules) on {Router}",
            aclName, rules.Length, card.Name);

        try
        {
            var raw = await _restconf.PatchAsync(baseUrl, path, payload);

            return Ok(new
            {
                action = "create",
                router = card.Name,
                acl_name = aclName,
                rule_count = rules.Length,
                replaced = replace,
                path,
                result = raw,
                success = true,
                diagnostic_hints = new[]
                {
                    "ACL создан, но пока не применён ни к одному интерфейсу.",
                    "Для активации вызовите action=attach с interfaceName и direction (in|out)."
                }
            });
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "manage_acl create failed on {Router}", card.Name);
            return Error($"create ACL '{aclName}' на {card.Name}: {ex.Message}");
        }
    }

    private async Task<IEnumerable<ContentBlock>> HandleDeleteRuleAsync(
        DeviceCard card, string baseUrl, string aclName, int? ruleSequence)
    {
        if (!ruleSequence.HasValue)
            return Error("Для action=delete_rule обязателен ruleSequence.");

        if (ruleSequence.Value < 1 || ruleSequence.Value > 2147483647)
            return Error(
                $"ruleSequence должен быть > 0, получено {ruleSequence.Value}.");

        var seq = ruleSequence.Value;
        var path =
            $"Cisco-IOS-XE-native:native/ip/access-list/" +
            $"Cisco-IOS-XE-acl:extended={Uri.EscapeDataString(aclName)}/" +
            $"access-list-seq-rule={seq}";

        _logger.LogInformation(
            "manage_acl delete_rule: {Acl} seq={Seq} on {Router}",
            aclName, seq, card.Name);

        try
        {
            var raw = await _restconf.DeleteAsync(baseUrl, path);

            return Ok(new
            {
                action = "delete_rule",
                router = card.Name,
                acl_name = aclName,
                sequence = seq,
                path,
                result = raw,
                success = true
            });
        }
        catch (HttpRequestException ex)
        {
            bool notFound = ex.Message.Contains("404", StringComparison.OrdinalIgnoreCase)
                || ex.Message.Contains("Not Found", StringComparison.OrdinalIgnoreCase);

            bool aclNotFound =
                ex.Message.Contains("access-list", StringComparison.OrdinalIgnoreCase)
                && ex.Message.Contains("not found", StringComparison.OrdinalIgnoreCase);

            return Ok(new
            {
                action = "delete_rule",
                router = card.Name,
                acl_name = aclName,
                sequence = seq,
                success = notFound,
                already_absent = notFound,
                acl_not_found = aclNotFound,
                note = notFound
                    ? $"Правило с sequence={seq} в ACL '{aclName}' уже отсутствует — изменений не потребовалось."
                    : null,
                diagnostic_hints = notFound
                    ? new[]
                    {
                    $"Убедитесь, что ACL '{aclName}' существует.",
                    "Проверить текущие правила можно через cisco-restconf_get_config " +
                    $"(dataPath=Cisco-IOS-XE-native:native/ip/access-list)."
                    }
                    : null,
                error = notFound ? null : ex.Message
            });
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "delete_rule failed on {Router}", card.Name);
            return Error(
                $"delete_rule из ACL '{aclName}' seq={seq} на {card.Name}: {ex.Message}");
        }
    }

    private static Dictionary<string, object?> BuildAceRule(AclRuleInput r)
    {
        var ace = new Dictionary<string, object?>
        {
            ["action"] = r.Action.ToLowerInvariant(),
            ["protocol"] = r.Protocol.ToLowerInvariant()
        };

        var st = (r.SourceType ?? "any").ToLowerInvariant();
        switch (st)
        {
            case "any":
                ace["any"] = new List<object?> { null };
                break;
            case "host":
                ace["host"] = r.SourceValue;
                break;
            case "network":
                var p = r.SourceValue!.Split(' ', 2);
                ace["source-address"] = p[0];
                ace["source-wildcard"] = p[1];
                break;
        }

        var dt = (r.DestType ?? "any").ToLowerInvariant();
        switch (dt)
        {
            case "any":
                ace["dst-any"] = new List<object?> { null };
                break;
            case "host":
                ace["dst-host"] = r.DestValue;
                break;
            case "network":
                var dp = r.DestValue!.Split(' ', 2);
                ace["dst-source-address"] = dp[0];
                ace["dst-wildcard"] = dp[1];
                break;
        }

        if (r.DestPort.HasValue)
        {
            ace["dst-port"] = new Dictionary<string, object>
            {
                ["eq"] = r.DestPort.Value.ToString()
            };
        }

        if (r.Log == true)
            ace["log"] = new List<object?> { null };

        if (r.ExtraFields != null)
        {
            foreach (var kv in r.ExtraFields)
                ace[kv.Key] = kv.Value;
        }

        return ace;
    }

    private static string? ValidateEndpoint(string role, string? type, string? value)
    {
        var t = (type ?? "any").ToLowerInvariant();
        switch (t)
        {
            case "any":
                return null;
            case "host":
                if (string.IsNullOrWhiteSpace(value)
                    || !IPAddress.TryParse(value, out var ip)
                    || ip.AddressFamily != AddressFamily.InterNetwork)
                    return $"{role}_type=host требует валидный IPv4 в {role}_value.";
                return null;
            case "network":
                if (string.IsNullOrWhiteSpace(value))
                    return $"{role}_type=network требует '{role}_value' = \"<ip> <wildcard>\".";
                var parts = value.Split(' ', 2);
                if (parts.Length != 2) return $"{role}_value должен содержать ip и wildcard через пробел.";
                if (!IPAddress.TryParse(parts[0], out _)) return $"{role}_value: некорректный IP.";
                if (!IsValidWildcard(parts[1])) return $"{role}_value: некорректная wildcard mask.";
                return null;
            default:
                return $"{role}_type = '{type}', ожидается any|host|network.";
        }
    }

    private static bool IsValidWildcard(string mask)
    {
        if (!IPAddress.TryParse(mask, out var ip)
            || ip.AddressFamily != AddressFamily.InterNetwork) return false;
        var b = ip.GetAddressBytes();
        uint w = ((uint)b[0] << 24) | ((uint)b[1] << 16) | ((uint)b[2] << 8) | b[3];
        return (w & (w + 1)) == 0;
    }


    private async Task<IEnumerable<ContentBlock>> HandleDeleteAsync(
        DeviceCard card, string baseUrl, string aclName)
    {
        var path = AclDeletePath(aclName);

        _logger.LogInformation("manage_acl delete {Acl} on {Router}", aclName, card.Name);

        try
        {
            var raw = await _restconf.DeleteAsync(baseUrl, path);
            return Ok(new
            {
                action = "delete",
                router = card.Name,
                acl_name = aclName,
                path,
                result = raw,
                success = true
            });
        }
        catch (HttpRequestException ex)
        {
            bool notFound = ex.Message.Contains("404", StringComparison.OrdinalIgnoreCase)
                || ex.Message.Contains("Not Found", StringComparison.OrdinalIgnoreCase);

            bool inUse = ex.Message.Contains("in use", StringComparison.OrdinalIgnoreCase)
                || ex.Message.Contains("attached", StringComparison.OrdinalIgnoreCase);

            return Ok(new
            {
                action = "delete",
                router = card.Name,
                acl_name = aclName,
                success = notFound,
                already_absent = notFound,
                in_use = inUse,
                diagnostic_hints = inUse
                    ? new[]
                    {
                        "ACL привязан к одному или нескольким интерфейсам.",
                        "Сначала вызовите action=detach для каждого интерфейса, где ACL применён.",
                        "После detach повторите delete."
                    }
                    : null,
                error = notFound || inUse ? null : ex.Message
            });
        }
    }

    private static string AclDeletePath(string aclName)
        => $"Cisco-IOS-XE-native:native/ip/access-list/Cisco-IOS-XE-acl:extended={Uri.EscapeDataString(aclName)}";


    private async Task<IEnumerable<ContentBlock>> HandleAttachAsync(
        DeviceCard card, string baseUrl, string aclName,
        string? interfaceName, string? direction, bool attach)
    {
        if (string.IsNullOrWhiteSpace(interfaceName))
            return Error($"Для action={(attach ? "attach" : "detach")} обязателен interfaceName.");

        var m = InterfaceRegex.Match(interfaceName.Trim());
        if (!m.Success)
            return Error(
                $"Некорректное имя интерфейса '{interfaceName}'. " +
                $"Ожидается формат <Type><Number>, например GigabitEthernet2, FastEthernet0/0, Loopback1.");

        var ifType = m.Groups[1].Value;
        var ifNumber = m.Groups[2].Value;
        var escapedNumber = Uri.EscapeDataString(ifNumber);

        direction = string.IsNullOrWhiteSpace(direction) ? "in" : direction.Trim().ToLowerInvariant();
        if (direction != "in" && direction != "out")
            return Error($"direction должен быть in|out, получено '{direction}'.");

        if (!attach)
        {
            var delPath =
                $"Cisco-IOS-XE-native:native/interface/{ifType}={escapedNumber}/ip/access-group/{direction}";

            _logger.LogInformation("manage_acl detach {Acl} from {Iface} {Dir} on {Router}",
                aclName, interfaceName, direction, card.Name);

            try
            {
                var raw = await _restconf.DeleteAsync(baseUrl, delPath);
                return Ok(new
                {
                    action = "detach",
                    router = card.Name,
                    acl_name = aclName,
                    @interface = interfaceName,
                    direction,
                    path = delPath,
                    result = raw,
                    success = true
                });
            }
            catch (HttpRequestException ex)
            {
                bool notFound = ex.Message.Contains("404", StringComparison.OrdinalIgnoreCase)
                    || ex.Message.Contains("Not Found", StringComparison.OrdinalIgnoreCase);

                return Ok(new
                {
                    action = "detach",
                    router = card.Name,
                    acl_name = aclName,
                    @interface = interfaceName,
                    direction,
                    success = notFound,
                    already_absent = notFound,
                    note = notFound ? "ACL уже не привязан к этому интерфейсу." : null,
                    error = notFound ? null : ex.Message
                });
            }
        }

        var payloadObj = new Dictionary<string, object?>
        {
            [$"Cisco-IOS-XE-native:{ifType}"] = new Dictionary<string, object?>
            {
                ["name"] = ifNumber,
                ["ip"] = new Dictionary<string, object?>
                {
                    ["access-group"] = new Dictionary<string, object?>
                    {
                        [direction] = new Dictionary<string, object?>
                        {
                            ["acl"] = new Dictionary<string, object?>
                            {
                                ["acl-name"] = aclName,
                                [direction] = new List<object?> { null }
                            }
                        }
                    }
                }
            }
        };
        var payload = JsonSerializer.Serialize(payloadObj);
        var patchPath =
            $"Cisco-IOS-XE-native:native/interface/{ifType}={escapedNumber}";

        _logger.LogInformation("manage_acl attach {Acl} to {Iface} {Dir} on {Router}",
            aclName, interfaceName, direction, card.Name);

        try
        {
            var raw = await _restconf.PatchAsync(baseUrl, patchPath, payload);
            return Ok(new
            {
                action = "attach",
                router = card.Name,
                acl_name = aclName,
                @interface = interfaceName,
                direction,
                path = patchPath,
                payload = JsonDocument.Parse(payload).RootElement,
                result = raw,
                success = true,
                diagnostic_hints = new[]
                {
                    $"ACL {aclName} применён на {interfaceName} {direction}. " +
                    $"Проверить трафик можно через cisco-restconf_get_interface_stats."
                }
            });
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "manage_acl attach failed on {Router}", card.Name);
            return Error(
                $"attach ACL '{aclName}' к {interfaceName} {direction} на {card.Name}: {ex.Message}");
        }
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