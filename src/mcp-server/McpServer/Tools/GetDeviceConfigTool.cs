using System.ComponentModel;
using System.Text.Json;
using McpServer.Models;
using McpServer.Services;
using Microsoft.Extensions.Logging;
using ModelContextProtocol;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;

/// <summary>
/// Инструмент для получения конфигурации устройства в GNS3.
/// </summary>
[McpServerToolType]
public class GetDeviceConfigTool
{
    private readonly IGns3Client _gns3Client;
    private readonly ILogger<GetDeviceConfigTool> _logger;

    public GetDeviceConfigTool(IGns3Client gns3Client, ILogger<GetDeviceConfigTool> logger)
    {
        _gns3Client = gns3Client;
        _logger = logger;
    }

    [McpServerTool(Name = "gns3_get_device_config")]
    [Description(
        "Получает текущий running-config устройства из GNS3 по его бизнес-имени " +
        "(например, R1, R2, R3).")]
    public async Task<IEnumerable<ContentBlock>> GetDeviceConfigAsync(
        [Description("ID проекта в GNS3")] string projectId,
        [Description("Бизнес-имя устройства в GNS3, например R2")] string routerName)
    {
        _logger.LogInformation(
            "gns3_get_device_config: project={ProjectId}, router={RouterName}",
            projectId, routerName);

        string nodeId;
        string resolvedName;
        try
        {
            var nodes = await _gns3Client.GetProjectNodesAsync(projectId);

            var match = nodes.FirstOrDefault(n =>
                string.Equals(n.Name, routerName, StringComparison.OrdinalIgnoreCase));

            if (match == null)
            {
                var available = string.Join(", ", nodes.Select(n => n.Name));
                return Error(new
                {
                    project_id = projectId,
                    router_name = routerName,
                    available_devices = nodes.Select(n => n.Name).ToArray(),
                    message = $"Устройство '{routerName}' не найдено в проекте {projectId}. " +
                              $"Доступные: [{available}]"
                });
            }

            nodeId = match.NodeId;
            resolvedName = match.Name;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Не удалось получить список нод проекта {ProjectId}", projectId);
            return Error(new
            {
                project_id = projectId,
                router_name = routerName,
                error = $"Не удалось получить список нод через GNS3 API: {ex.Message}"
            });
        }

        try
        {
            var output = await _gns3Client.ExecuteCommandAsync(
                projectId, nodeId, "show running-config");
            var config = ExtractRunningConfig(output);

            return Ok(new
            {
                router = resolvedName,
                node_id = nodeId,
                config,
                raw_output = output,
                success = true
            });
        }
        catch (Exception ex)
        {
            _logger.LogError(ex,
                "Ошибка выполнения show running-config на {Router} ({NodeId})",
                resolvedName, nodeId);

            return Error(new
            {
                router = resolvedName,
                node_id = nodeId,
                success = false,
                error = ex.Message
            });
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
            Text = JsonSerializer.Serialize(payload,
                new JsonSerializerOptions { WriteIndented = true })
        }];

    private string ExtractRunningConfig(string output)
    {
        if (string.IsNullOrEmpty(output)) return "!\n";

        var lines = output.Split(new[] { "\r\n", "\r", "\n" }, StringSplitOptions.None);
        var configLines = new List<string>();
        bool inConfig = false;

        for (int i = 0; i < lines.Length; i++)
        {
            var line = lines[i].Trim();

            if (line.Contains("Current configuration") || line.Contains("Building configuration"))
            {
                inConfig = true;
                continue;
            }

            if (inConfig && (line.Equals("end") || line.Equals("! end")))
            {
                configLines.Add("end");
                break;
            }

            if (inConfig)
                configLines.Add(lines[i]);
        }

        if (configLines.Count == 0) return output;

        return string.Join("\n", configLines);
    }
}