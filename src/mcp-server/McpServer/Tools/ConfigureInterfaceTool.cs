using System.ComponentModel;
using System.Text.Json;
using System.Text.RegularExpressions;
using McpServer.Services;
using ModelContextProtocol;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;

namespace McpServer.Tools;

[McpServerToolType]
public class ConfigureInterfaceTool
{
    private readonly IRestconfClient _restconf;
    private readonly DeviceRegistry _registry;
    private readonly ILogger<ConfigureInterfaceTool> _logger;

    public ConfigureInterfaceTool(
        IRestconfClient restconf,
        DeviceRegistry registry,
        ILogger<ConfigureInterfaceTool> logger)
    {
        _restconf = restconf;
        _registry = registry;
        _logger = logger;
    }

    [McpServerTool(Name = "cisco-restconf_configure_interface")]
    [Description("Настраивает интерфейс устройства с нуля или изменяет его параметры: " +
        "описание, enabled/shutdown, IPv4-адрес, MTU, speed, duplex. " +
        "Все поля опциональны, кроме routerName и interfaceName. ")]
    public async Task<CallToolResult> ConfigureInterfaceAsync(
        [Description("Бизнес-имя устройства")] string routerName,
        [Description("Имя интерфейса, например GigabitEthernet2")] string interfaceName,
        [Description("Описание (опционально)")] string? description = null,
        [Description("true — включить интерфейс, false — выключить (shutdown)")] bool? enabled = null,
        [Description("IPv4-адрес, например 10.0.0.5. Передайте 'delete' для удаления IP.")] string? ipv4Address = null,
        [Description("Длина префикса IPv4, например 24")] int? ipv4PrefixLength = null,
        [Description("Номер VLAN (опционально, для L2 портов)")] int? vlanId = null,
        [Description("true — настроить как Trunk порт, false — как Access порт (опционально)")] bool? isTrunk = null,
        [Description("MTU (опционально)")] int? mtu = null,
        [Description("Тип интерфейса по IANA (по умолчанию ethernetCsmacd)")] string? interfaceType = "iana-if-type:ethernetCsmacd")
    {

        if (!_registry.TryResolve(routerName, out var card))
            return new CallToolResult
            {
                IsError = true,
                Content = [new TextContentBlock { Text = $"Устройство '{routerName}' не найдено. Доступные: [{string.Join(", ", _registry.All().Select(d => d.Name))}]" }]
            };

        if (string.IsNullOrWhiteSpace(card.MgmtIp))
            return new CallToolResult
            {
                IsError = true,
                Content = [new TextContentBlock { Text = $"У устройства '{card.Name}' нет management IP." }]
            };

        var match = Regex.Match(interfaceName, @"(?<type>^[a-zA-Z\-]+)(?<number>\d+(\/\d+)*(\.\d+)?)");

        if (!match.Success)
        {
            return new CallToolResult
            {
                IsError = true,
                Content = [new TextContentBlock { Text = $"Не удалось распознать интерфейс '{interfaceName}'." }]
            };
        }

        string rawType = match.Groups["type"].Value;
        string interfaceTypeKey = char.ToUpper(rawType[0]) + rawType.Substring(1);
        string interfaceNumber = match.Groups["number"].Value;


        var path = $"Cisco-IOS-XE-native:native/interface/{interfaceTypeKey}={interfaceNumber}";
        var baseUrl = $"https://{card.MgmtIp}/restconf";

        if (ipv4Address == "delete")
        {
            var ipPath = $"{path}/ip/address/primary";

            _logger.LogInformation("Удаление IP-адреса через RESTCONF DELETE на {Router}/{If}", card.Name, interfaceName);
            try
            {
                await _restconf.DeleteAsync(baseUrl, ipPath);
            }
            catch (Exception ex)
            {
                _logger.LogWarning("Запрос DELETE на IP вернул: {Message}. Возможно, IP уже был удален.", ex.Message);
            }
        }

        if (enabled.HasValue && enabled.Value == true)
        {
            var shutdownPath = $"{path}/shutdown";
            _logger.LogInformation("Включение интерфейса через RESTCONF DELETE на {Router}/{If}", card.Name, interfaceName);
            try
            {
                await _restconf.DeleteAsync(baseUrl, shutdownPath);
            }
            catch (Exception ex)
            {
                // Если порт и так был включен, Cisco вернет 404, это нормально.
                _logger.LogWarning("Запрос DELETE на shutdown вернул: {Message}.", ex.Message);
            }
        }

        var nativeIface = new Dictionary<string, object?> { ["name"] = interfaceNumber };

        if (enabled.HasValue && enabled.Value == false)
        {
            nativeIface["shutdown"] = "";
        }

        if (description != null) nativeIface["description"] = description;


        if (ipv4Address != "delete" && !string.IsNullOrWhiteSpace(ipv4Address) && ipv4PrefixLength.HasValue)
        {
            string subnetMask = ConvertPrefixLengthToSubnetMask(ipv4PrefixLength.Value);
            nativeIface["ip"] = new Dictionary<string, object?>
            {
                ["address"] = new Dictionary<string, object?>
                {
                    ["primary"] = new Dictionary<string, string>
                    {
                        ["address"] = ipv4Address,
                        ["mask"] = subnetMask
                    }
                }
            };
        }

        if (vlanId.HasValue || isTrunk.HasValue)
        {
            var switchportConfig = new Dictionary<string, object?>();

            if (isTrunk.HasValue && isTrunk.Value == true)
            {
                switchportConfig["mode"] = new Dictionary<string, object?> { ["trunk"] = new Dictionary<string, object?>() };
                if (vlanId.HasValue)
                {
                    switchportConfig["trunk"] = new Dictionary<string, object?>
                    {
                        ["allowed"] = new Dictionary<string, object?> { ["vlan"] = vlanId.Value.ToString() }
                    };
                }
            }
            else if (vlanId.HasValue)
            {
                switchportConfig["mode"] = new Dictionary<string, object?> { ["access"] = new Dictionary<string, object?>() };
                switchportConfig["access"] = new Dictionary<string, object?> { ["vlan"] = new Dictionary<string, object?> { ["vlan-id"] = vlanId.Value } };
            }

            nativeIface["switchport"] = switchportConfig;

            nativeIface["ip"] = null;
        }

        if (mtu.HasValue) nativeIface["mtu"] = mtu.Value;

        if (description == null && !enabled.HasValue && !mtu.HasValue && !vlanId.HasValue && ipv4Address == "delete")
        {
            return new CallToolResult
            {
                IsError = false,
                Content = [new TextContentBlock { Text = $"{{ \"router\": \"{card.Name}\", \"interface\": \"{interfaceName}\", \"status\": \"IP-address deleted successfully via HTTP DELETE\" }}" }]
            };
        }

        var payloadData = new Dictionary<string, object?>
        {
            [$"Cisco-IOS-XE-native:{interfaceTypeKey}"] = nativeIface
        };

        var payload = JsonSerializer.Serialize(payloadData);

        _logger.LogInformation("configure_interface native {Router}/{If}: {Payload}", card.Name, interfaceName, payload);

        try
        {
            var result = await _restconf.PatchAsync(baseUrl, path, payload);

            var response = new
            {
                router = card.Name,
                @interface = interfaceName,
                path,
                payload = JsonDocument.Parse(payload).RootElement,
                result,
                success = true
            };
            return new CallToolResult
            {
                IsError = false,
                Content = [new TextContentBlock { Text = JsonSerializer.Serialize(response, new JsonSerializerOptions { WriteIndented = true }) }]
            };
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "configure_interface native failed на {Router}/{If}", card.Name, interfaceName);
            return new CallToolResult
            {
                IsError = true,
                Content = [new TextContentBlock { Text = $"configure_interface (native) на {card.Name}/{interfaceName}: {ex.Message}" }]
            };
        }
    }

    // Хелпер-метод для конвертации CIDR префикса в маску подсети (например, 24 -> "255.255.255.0").
    private string ConvertPrefixLengthToSubnetMask(int prefixLength)
    {
        if (prefixLength < 0 || prefixLength > 32)
            throw new ArgumentException("Длина префикса IPv4 должна быть от 0 до 32.");

        uint mask = 0xFFFFFFFF << (32 - prefixLength);
        return $"{(mask >> 24) & 0xFF}.{(mask >> 16) & 0xFF}.{(mask >> 8) & 0xFF}.{mask & 0xFF}";
    }
}