// Tools/PatchConfigTool.cs
using System.ComponentModel;
using System.Text.Json;
using McpServer.Services;
using ModelContextProtocol;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;

namespace McpServer.Tools;

[McpServerToolType]
public class PatchConfigTool
{
    private readonly IRestconfClient _restconf;
    private readonly DeviceRegistry _registry;
    private readonly ILogger<PatchConfigTool> _logger;

    public PatchConfigTool(
        IRestconfClient restconf,
        DeviceRegistry registry,
        ILogger<PatchConfigTool> logger)
    {
        _restconf = restconf;
        _registry = registry;
        _logger = logger;
    }

    [McpServerTool(Name = "cisco-restconf_patch_config")]
    [Description("Универсальное изменение конфигурации устройства через RESTCONF PATCH. " +
        "Принимает произвольный YANG-путь и JSON payload. " +
        "Устройство задаётся бизнес-именем из get_network_topology.")]
    public async Task<CallToolResult> PatchConfigAsync(
        [Description("Бизнес-имя устройства, например Router-A")] string routerName,
        [Description("YANG-путь относительно /restconf/data/, например ietf-interfaces:interfaces/interface=GigabitEthernet2 или Cisco-IOS-XE-native:native/interface/GigabitEthernet=2")] string dataPath,
        [Description("JSON payload в формате application/yang-data+json")] string jsonPayload,
        [Description("HTTP-метод: PATCH (merge) или PUT (replace)")] string method = "PATCH")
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

        try { using var _ = JsonDocument.Parse(jsonPayload); }
        catch (JsonException ex) 
        {
            return new CallToolResult
            {
                IsError = true,
                Content = [new TextContentBlock { Text = $"jsonPayload не валиден: {ex.Message}" }]
            };
        }

        var baseUrl = $"https://{card.MgmtIp}/restconf";

        try
        {
            var result = method.ToUpperInvariant() switch
            {
                "PATCH" => await _restconf.PatchAsync(baseUrl, dataPath, jsonPayload),
                "PUT" => await _restconf.PutAsync(baseUrl, dataPath, jsonPayload),
                _ => throw new ArgumentException($"Не поддерживается: {method}")
            };

            var response = new
            {
                router = card.Name,
                mgmt_ip = card.MgmtIp,
                method = method.ToUpperInvariant(),
                path = dataPath,
                result,
                success = true
            };
            return new CallToolResult
            {
                IsError = false,
                Content = [new TextContentBlock { Text = JsonSerializer.Serialize(response,
                new JsonSerializerOptions { WriteIndented = true }) }]
            };
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "patch_config {Router} {Path}", card.Name, dataPath);
            return new CallToolResult
            {
                IsError = true,
                Content = [new TextContentBlock { Text = $"patch_config на {card.Name} ({dataPath}): {ex.Message}" }]
            };
        }
    }
}