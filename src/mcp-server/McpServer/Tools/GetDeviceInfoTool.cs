// Tools/GetDeviceInfoTool.cs
using System.ComponentModel;
using System.Text.Json;
using McpServer.Services;
using ModelContextProtocol;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;

namespace McpServer.Tools;

[McpServerToolType]
public class GetDeviceInfoTool
{
    private readonly ICiscoDeviceInfoClient _client;
    private readonly DeviceRegistry _registry;
    private readonly ILogger<GetDeviceInfoTool> _logger;

    public GetDeviceInfoTool(
        ICiscoDeviceInfoClient client,
        DeviceRegistry registry,
        ILogger<GetDeviceInfoTool> logger)
    {
        _client = client;
        _registry = registry;
        _logger = logger;
    }

    [McpServerTool(Name = "cisco-restconf_get_device_info")]
    [Description("Возвращает информацию об устройстве. " +
        "Устройство задаётся бизнес-именем из get_network_topology.")]
    public async Task<CallToolResult> GetDeviceInfoAsync(
        [Description("Бизнес-имя устройства, например Router-A")] string routerName)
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

        try
        {
            var info = await _client.GetDeviceInfoAsync(card.MgmtIp);
            if (string.IsNullOrWhiteSpace(info.Name)) info.Name = card.Name;

            var payload = new
            {
                router = info.Name,
                mgmt_ip = info.MgmtIp,
                version = info.Version,
                interface_count = info.Interfaces.Count,
                interfaces = info.Interfaces.Select(i => new
                {
                    name = i.Name,
                    description = i.Description,
                    type = i.Type,
                    enabled = i.Enabled,
                    ip_address = i.IpAddress,
                    prefix_length = i.PrefixLength
                })
            };

            return new CallToolResult
            {
                IsError = false,
                Content = [new TextContentBlock { Text = JsonSerializer.Serialize(payload,
                new JsonSerializerOptions { WriteIndented = true }) }]
            };
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "get_device_info {Router}", card.Name);
            return new CallToolResult
            {
                IsError = true,
                Content = [new TextContentBlock { Text = $"get_device_info на {card.Name}: {ex.Message}" }]
            };
        }
    }
}