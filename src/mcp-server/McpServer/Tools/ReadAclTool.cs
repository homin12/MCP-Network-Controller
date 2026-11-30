using System.ComponentModel;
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
public class ReadAclTool
{
    private readonly IRestconfClient _restconf;
    private readonly DeviceRegistry _registry;
    private readonly ILogger<ReadAclTool> _logger;

    private static readonly Regex InterfaceRegex =
        new(@"^([A-Za-z\-]+?)(\d[\d/\.]*)$", RegexOptions.Compiled);

    public ReadAclTool(
        IRestconfClient restconf,
        DeviceRegistry registry,
        ILogger<ReadAclTool> logger)
    {
        _restconf = restconf;
        _registry = registry;
        _logger = logger;
    }

    [McpServerTool(Name = "cisco-restconf_get_acl")]
    [Description(
        "Возвращает extended ACL и их привязки к интерфейсам. " +
        "Режимы: " +
        "1) без параметров — все ACL с привязками; " +
        "2) aclName — только указанный ACL; " +
        "3) interfaceName — что привязано к интерфейсу (in/out). " +
        "Фильтры: boundOnly=true — только привязанные ACL (что реально работает); " +
        "unusedOnly=true — только непривязанные ACL (кандидаты на удаление). ")]
    public async Task<IEnumerable<ContentBlock>> ReadAclAsync(
        [Description("Бизнес-имя устройства, например Router-A")]
        string routerName,

        [Description("Имя ACL для чтения только его (опционально).")]
        string? aclName = null,

        [Description("Имя интерфейса для чтения привязок (опционально). ")]
        string? interfaceName = null,

        [Description("true — вернуть только ACL, привязанные к интерфейсам.")]
        bool boundOnly = false,

        [Description("true — вернуть только ACL, не привязанные ни к одному интерфейсу. ")]
        bool unusedOnly = false,

        [Description("true — включить сырой YANG-ответ (escape hatch для отладки).")]
        bool includeRaw = false)
    {
        if (!_registry.TryResolve(routerName, out var card))
            return Error($"Устройство '{routerName}' не найдено. Доступные: " +
                         $"[{string.Join(", ", _registry.All().Select(d => d.Name))}]");

        if (string.IsNullOrWhiteSpace(card.MgmtIp))
            return Error($"У устройства '{card.Name}' нет management IP.");

        if (boundOnly && unusedOnly)
            return Error("boundOnly и unusedOnly взаимоисключающие.");

        var baseUrl = $"https://{card.MgmtIp}/restconf";

        if (!string.IsNullOrWhiteSpace(interfaceName))
            return await ReadInterfaceBindingsAsync(card, baseUrl, interfaceName, includeRaw);

        try
        {
            var aclJson = await SafeGetAsync(baseUrl, "Cisco-IOS-XE-native:native/ip/access-list");
            var allAcls = ParseAllAcls(aclJson);

            var bindings = new Dictionary<string, List<AclBinding>>(StringComparer.OrdinalIgnoreCase);
            string? ifaceRaw = null;
            try
            {
                ifaceRaw = await _restconf.GetAsync(baseUrl, "Cisco-IOS-XE-native:native/interface");
                bindings = ParseAllInterfaceBindings(ifaceRaw);
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Не удалось прочитать привязки ACL к интерфейсам");
            }

            var aclToBindings = new Dictionary<string, List<AclBinding>>(StringComparer.OrdinalIgnoreCase);
            foreach (var (iface, list) in bindings)
            {
                foreach (var b in list)
                {
                    if (string.IsNullOrWhiteSpace(b.AclName)) continue;
                    if (!aclToBindings.TryGetValue(b.AclName, out var lst))
                    {
                        lst = new List<AclBinding>();
                        aclToBindings[b.AclName] = lst;
                    }
                    lst.Add(new AclBinding
                    {
                        Interface = iface,
                        Direction = b.Direction,
                        AclName = b.AclName
                    });
                }
            }

            var selected = string.IsNullOrWhiteSpace(aclName)
                ? allAcls
                : allAcls.Where(a => string.Equals(a.Name, aclName, StringComparison.OrdinalIgnoreCase)).ToList();

            if (boundOnly)
                selected = selected.Where(a => aclToBindings.ContainsKey(a.Name)).ToList();
            if (unusedOnly)
                selected = selected.Where(a => !aclToBindings.ContainsKey(a.Name)).ToList();

            var aclObjects = new List<object>();
            foreach (var acl in selected)
            {
                var bound = aclToBindings.TryGetValue(acl.Name, out var lst) ? lst : new List<AclBinding>();

                aclObjects.Add(new
                {
                    name = acl.Name,
                    type = acl.Type,
                    rule_count = acl.Rules.Count,
                    is_bound = bound.Count > 0,
                    bindings = bound.Select(b => new
                    {
                        @interface = b.Interface,
                        direction = b.Direction
                    }),
                    rules = acl.Rules.Select(r => new
                    {
                        sequence = r.Sequence,
                        action = r.Action,
                        protocol = r.Protocol,
                        source = r.Source,
                        destination = r.Destination,
                        port = r.Port,
                        established = r.Established,
                        log = r.Log,
                        extra = r.Extra,
                        human = r.Human
                    })
                });
            }

            var allBindingsList = aclToBindings.SelectMany(kv =>
                kv.Value.Select(b => new
                {
                    acl_name = kv.Key,
                    @interface = b.Interface,
                    direction = b.Direction
                })).ToList();

            object result = new
            {
                router = card.Name,
                mgmt_ip = card.MgmtIp,
                acl_count = aclObjects.Count,
                total_acl_count = allAcls.Count,
                bound_acl_count = aclToBindings.Count,
                all_bindings = allBindingsList,
                acls = aclObjects,
                raw = includeRaw ? new
                {
                    access_list = TryParseJson(aclJson),
                    interfaces = TryParseJson(ifaceRaw)
                } : null
            };

            return Ok(result);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "read_acl failed on {Router}", card.Name);
            return Error($"read_acl на {card.Name}: {ex.Message}");
        }
    }


    private async Task<IEnumerable<ContentBlock>> ReadInterfaceBindingsAsync(
        DeviceCard card, string baseUrl, string interfaceName, bool includeRaw)
    {
        var m = InterfaceRegex.Match(interfaceName.Trim());
        if (!m.Success)
            return Error(
                $"Некорректное имя интерфейса '{interfaceName}'. " +
                $"Ожидается формат <Type><Number>, например GigabitEthernet2, FastEthernet0/0.");

        var ifType = m.Groups[1].Value;
        var ifNumber = Uri.EscapeDataString(m.Groups[2].Value);
        var path = $"Cisco-IOS-XE-native:native/interface/{ifType}={ifNumber}/ip/access-group";

        try
        {
            string raw;
            try
            {
                raw = await _restconf.GetAsync(baseUrl, path);
            }
            catch (HttpRequestException ex)
            {
                bool notFound = ex.Message.Contains("404", StringComparison.OrdinalIgnoreCase)
                    || ex.Message.Contains("Not Found", StringComparison.OrdinalIgnoreCase);

                if (notFound)
                {
                    return Ok(new
                    {
                        router = card.Name,
                        @interface = interfaceName,
                        access_groups = new { @in = (string?)null, @out = (string?)null },
                        note = "К интерфейсу не привязан ни один ACL."
                    });
                }
                throw;
            }

            var (inAcl, outAcl) = ParseInterfaceAccessGroup(raw);

            var acls = new List<object>();
            var names = new[] { inAcl, outAcl }.Where(n => !string.IsNullOrWhiteSpace(n)).Distinct().ToList();
            foreach (var name in names)
            {
                var aclJson = await SafeGetAsync(baseUrl, "Cisco-IOS-XE-native:native/ip/access-list");
                var all = ParseAllAcls(aclJson);
                var one = all.FirstOrDefault(a =>
                    string.Equals(a.Name, name, StringComparison.OrdinalIgnoreCase));
                if (one != null)
                {
                    acls.Add(new
                    {
                        name = one.Name,
                        type = one.Type,
                        rule_count = one.Rules.Count,
                        rules = one.Rules.Select(r => new
                        {
                            sequence = r.Sequence,
                            action = r.Action,
                            protocol = r.Protocol,
                            source = r.Source,
                            destination = r.Destination,
                            port = r.Port,
                            human = r.Human
                        })
                    });
                }
            }

            return Ok(new
            {
                router = card.Name,
                @interface = interfaceName,
                access_groups = new { @in = inAcl, @out = outAcl },
                acl_definitions = acls,
                raw = includeRaw ? TryParseJson(raw) : null
            });
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "read_acl (interface) failed on {Router}", card.Name);
            return Error($"read_acl для интерфейса {interfaceName} на {card.Name}: {ex.Message}");
        }
    }


    private sealed class ParsedAcl
    {
        public string Name { get; set; } = "";
        public string Type { get; set; } = "extended";
        public List<ParsedRule> Rules { get; set; } = new();
    }

    private sealed class ParsedRule
    {
        public int Sequence { get; set; }
        public string Action { get; set; } = "";
        public string Protocol { get; set; } = "";
        public string Source { get; set; } = "any";
        public string Destination { get; set; } = "any";
        public string? Port { get; set; }
        public bool Established { get; set; }
        public bool Log { get; set; }
        public Dictionary<string, object?>? Extra { get; set; }
        public string Human { get; set; } = "";
    }

    private sealed class AclBinding
    {
        public string AclName { get; set; } = "";
        public string Interface { get; set; } = "";
        public string Direction { get; set; } = "";
    }

    private List<ParsedAcl> ParseAllAcls(string? json)
    {
        var result = new List<ParsedAcl>();
        if (string.IsNullOrWhiteSpace(json)) return result;

        try
        {
            using var doc = JsonDocument.Parse(json);
            if (!doc.RootElement.TryGetProperty("Cisco-IOS-XE-native:access-list", out var root))
                return result;

            if (root.TryGetProperty("Cisco-IOS-XE-acl:extended", out var ext)
                && ext.ValueKind == JsonValueKind.Array)
            {
                foreach (var acl in ext.EnumerateArray())
                {
                    result.Add(ParseOneAcl(acl, "extended"));
                }
            }
            if (root.TryGetProperty("Cisco-IOS-XE-acl:standard", out var std)
                && std.ValueKind == JsonValueKind.Array)
            {
                foreach (var acl in std.EnumerateArray())
                {
                    result.Add(ParseOneAcl(acl, "standard"));
                }
            }
        }
        catch (JsonException) { }

        return result;
    }

    private ParsedAcl ParseOneAcl(JsonElement acl, string type)
    {
        var parsed = new ParsedAcl
        {
            Name = GetString(acl, "name"),
            Type = type
        };

        if (!acl.TryGetProperty("access-list-seq-rule", out var seqList)
            || seqList.ValueKind != JsonValueKind.Array)
            return parsed;

        foreach (var seq in seqList.EnumerateArray())
        {
            var seqStr = GetString(seq, "sequence");
            if (!int.TryParse(seqStr, out var seqNum)) continue;

            if (!seq.TryGetProperty("ace-rule", out var ace)
                || ace.ValueKind != JsonValueKind.Object) continue;

            parsed.Rules.Add(ParseRule(seqNum, ace));
        }

        parsed.Rules = parsed.Rules.OrderBy(r => r.Sequence).ToList();
        return parsed;
    }

    private ParsedRule ParseRule(int sequence, JsonElement ace)
    {
        var rule = new ParsedRule
        {
            Sequence = sequence,
            Action = GetString(ace, "action"),
            Protocol = GetString(ace, "protocol")
        };

        rule.Source = ParseEndpoint(ace, "source", "any", "host",
            "source-address", "source-wildcard");

        rule.Destination = ParseEndpoint(ace, "dst", "dst-any", "dst-host",
            "dst-source-address", "dst-wildcard");

        if (ace.TryGetProperty("dst-port", out var port) && port.ValueKind == JsonValueKind.Object)
        {
            if (port.TryGetProperty("eq", out var eq) && eq.ValueKind == JsonValueKind.String)
                rule.Port = $"eq {eq.GetString()}";
            else if (port.TryGetProperty("range", out var rng) && rng.ValueKind == JsonValueKind.Object)
            {
                var lo = GetString(rng, "lower");
                var hi = GetString(rng, "upper");
                if (!string.IsNullOrEmpty(lo) && !string.IsNullOrEmpty(hi))
                    rule.Port = $"range {lo} {hi}";
            }
        }

        rule.Established = ace.TryGetProperty("established", out _);
        rule.Log = ace.TryGetProperty("log", out _);

        var standardKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "action", "protocol", "any", "host", "source-address", "source-wildcard",
            "dst-any", "dst-host", "dst-source-address", "dst-wildcard",
            "dst-port", "established", "log"
        };
        Dictionary<string, object?>? extra = null;
        foreach (var prop in ace.EnumerateObject())
        {
            if (standardKeys.Contains(prop.Name)) continue;
            extra ??= new Dictionary<string, object?>();
            extra[prop.Name] = prop.Value.ValueKind == JsonValueKind.String
                ? prop.Value.GetString()
                : prop.Value.GetRawText();
        }
        rule.Extra = extra;

        rule.Human = BuildHumanReadable(rule);
        return rule;
    }

    private static string ParseEndpoint(JsonElement ace, string role,
        string anyKey, string hostKey, string netAddrKey, string netWildcardKey)
    {
        if (ace.TryGetProperty(anyKey, out _)) return "any";

        if (ace.TryGetProperty(hostKey, out var host) && host.ValueKind == JsonValueKind.String)
            return $"host {host.GetString()}";

        if (ace.TryGetProperty(netAddrKey, out var addr) && addr.ValueKind == JsonValueKind.String)
        {
            var wildcard = GetString(ace, netWildcardKey);
            if (!string.IsNullOrEmpty(wildcard))
                return $"{addr.GetString()} {wildcard}";
            return addr.GetString()!;
        }

        return "any";
    }

    private static string BuildHumanReadable(ParsedRule r)
    {
        var parts = new List<string> { r.Action, r.Protocol, r.Source, "->", r.Destination };
        if (!string.IsNullOrEmpty(r.Port)) parts.Add(r.Port);
        if (r.Established) parts.Add("established");
        if (r.Log) parts.Add("log");
        return string.Join(' ', parts);
    }

    private Dictionary<string, List<AclBinding>> ParseAllInterfaceBindings(string? json)
    {
        var result = new Dictionary<string, List<AclBinding>>(StringComparer.OrdinalIgnoreCase);
        if (string.IsNullOrWhiteSpace(json)) return result;

        try
        {
            using var doc = JsonDocument.Parse(json);
            if (!doc.RootElement.TryGetProperty("Cisco-IOS-XE-native:interface", out var root))
                return result;

            foreach (var prop in root.EnumerateObject())
            {
                var typeName = prop.Name;
                if (prop.Value.ValueKind != JsonValueKind.Array) continue;

                foreach (var iface in prop.Value.EnumerateArray())
                {
                    var number = GetString(iface, "name");
                    if (string.IsNullOrEmpty(number)) continue;

                    var fullName = $"{typeName}{number}";
                    if (!iface.TryGetProperty("ip", out var ip)) continue;
                    if (!ip.TryGetProperty("access-group", out var ag)) continue;

                    var list = new List<AclBinding>();

                    if (ag.TryGetProperty("in", out var inObj))
                    {
                        var name = ExtractAclName(inObj);
                        if (!string.IsNullOrEmpty(name))
                            list.Add(new AclBinding { AclName = name, Interface = fullName, Direction = "in" });
                    }
                    if (ag.TryGetProperty("out", out var outObj))
                    {
                        var name = ExtractAclName(outObj);
                        if (!string.IsNullOrEmpty(name))
                            list.Add(new AclBinding { AclName = name, Interface = fullName, Direction = "out" });
                    }

                    if (list.Count > 0) result[fullName] = list;
                }
            }
        }
        catch (JsonException) { }

        return result;
    }

    private (string? inAcl, string? outAcl) ParseInterfaceAccessGroup(string json)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            if (!doc.RootElement.TryGetProperty("Cisco-IOS-XE-native:access-group", out var ag))
                return (null, null);

            var inName = ag.TryGetProperty("in", out var inObj) ? ExtractAclName(inObj) : null;
            var outName = ag.TryGetProperty("out", out var outObj) ? ExtractAclName(outObj) : null;
            return (inName, outName);
        }
        catch (JsonException)
        {
            return (null, null);
        }
    }

    private static string? ExtractAclName(JsonElement obj)
    {
        if (obj.ValueKind != JsonValueKind.Object) return null;

        if (obj.TryGetProperty("acl", out var acl) && acl.ValueKind == JsonValueKind.Object)
        {
            var name = GetString(acl, "acl-name");
            return string.IsNullOrEmpty(name) ? null : name;
        }

        // { "acl-name": "NAME" }
        var directName = GetString(obj, "acl-name");
        return string.IsNullOrEmpty(directName) ? null : directName;
    }


    private async Task<string> SafeGetAsync(string baseUrl, string path)
    {
        try { return await _restconf.GetAsync(baseUrl, path); }
        catch (HttpRequestException ex)
        {
            if (ex.Message.Contains("404", StringComparison.OrdinalIgnoreCase)
                || ex.Message.Contains("Not Found", StringComparison.OrdinalIgnoreCase))
            {
                return "{}";
            }
            throw;
        }
    }

    private static object? TryParseJson(string? json)
    {
        if (string.IsNullOrWhiteSpace(json)) return null;
        try { return JsonDocument.Parse(json).RootElement; }
        catch { return null; }
    }

    private static string GetString(JsonElement el, string key)
        => el.TryGetProperty(key, out var v) && v.ValueKind == JsonValueKind.String
            ? v.GetString() ?? "" : "";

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