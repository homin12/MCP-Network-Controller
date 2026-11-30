using System.ComponentModel;
using System.Text.Json;
using McpServer.Models;
using McpServer.Services;
using Microsoft.Extensions.Logging;
using ModelContextProtocol;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;

/// <summary>
/// Инструмент для применения конфигурации на устройствах.
/// </summary>
[McpServerToolType]
public class ConfigApplierTool
{
    private readonly IGns3Client _gns3Client;
    private readonly ILogger<ConfigApplierTool> _logger;

    public ConfigApplierTool(IGns3Client gns3Client, ILogger<ConfigApplierTool> logger)
    {
        _gns3Client = gns3Client;
        _logger = logger;
    }

    [McpServerTool(Name = "gns3_apply_config")]
    [Description("Применяет CLI-команды к устройствам GNS3 по их бизнес-именам.")]
    public async Task<IEnumerable<ContentBlock>> ApplyConfigAsync(
        [Description("Список команд для выполнения в формате: [{\"device\": \"R1\", \"cli\": \"show running-config\"}]")]
        DeviceCommand[] commands,
        [Description("ID проекта в GNS3")]
        string projectId)
    {
        _logger.LogInformation(
            "gns3_apply_config: project={ProjectId}, raw_entries={Count}",
            projectId, commands.Length);

        var byDevice = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);

        foreach (var cmd in commands)
        {
            if (string.IsNullOrWhiteSpace(cmd.Cli) || string.IsNullOrWhiteSpace(cmd.Device))
                continue;

            if (!byDevice.TryGetValue(cmd.Device, out var list))
            {
                list = new List<string>();
                byDevice[cmd.Device] = list;
            }

            var parts = cmd.Cli
                .Replace("\r\n", "\n")
                .Replace("\r", "\n")
                .Split('\n', StringSplitOptions.RemoveEmptyEntries);

            foreach (var part in parts)
            {
                var trimmed = part.Trim();
                if (trimmed.Length == 0) continue;
                list.Add(trimmed);
            }
        }

        var results = new List<CommandResult>();

        foreach (var (device, rawCmds) in byDevice)
        {
            var sequence = BuildModeAwareSequence(rawCmds);

            _logger.LogInformation(
                "Device {Device}: {Raw} raw commands → {Seq} sequenced (с переключением режимов)",
                device, rawCmds.Count, sequence.Count);

            foreach (var cli in sequence)
            {
                _logger.LogInformation("Exec on {Device}: {Command}", device, cli);

                try
                {
                    var output = await _gns3Client.ExecuteCommandOnDeviceAsync(
                        projectId, device, cli);

                    var isDeviceError =
                        output?.Contains("% Invalid input") == true ||
                        output?.Contains("% Incomplete command") == true ||
                        output?.Contains("% Ambiguous command") == true ||
                        output?.Contains("% Unknown command") == true;

                    if (isDeviceError)
                    {
                        _logger.LogWarning(
                            "Device {Device} rejected '{Command}': {Output}",
                            device, cli, output);

                        results.Add(new CommandResult
                        {
                            Device = device,
                            Command = cli,
                            Success = false,
                            Output = output,
                            Error = "Cisco IOS отклонил команду"
                        });
                    }
                    else
                    {
                        results.Add(new CommandResult
                        {
                            Device = device,
                            Command = cli,
                            Success = true,
                            Output = output
                        });
                    }
                }
                catch (Exception ex)
                {
                    _logger.LogError(ex, "Error on {Device}: {Command}", device, cli);
                    results.Add(new CommandResult
                    {
                        Device = device,
                        Command = cli,
                        Success = false,
                        Error = ex.Message
                    });
                }
            }
        }

        var summary = new
        {
            project_id = projectId,
            total = results.Count,
            success = results.Count(r => r.Success),
            failed = results.Count(r => !r.Success),
            results
        };

        return Ok(summary);
    }

    private static List<string> BuildModeAwareSequence(List<string> commands)
    {
        var seq = new List<string>();
        bool inConfigMode = false;

        foreach (var cli in commands)
        {
            if (cli.Equals("configure terminal", StringComparison.OrdinalIgnoreCase) ||
                cli.Equals("conf t", StringComparison.OrdinalIgnoreCase))
            {
                if (!inConfigMode)
                {
                    seq.Add("configure terminal");
                    inConfigMode = true;
                }
                continue;
            }

            if (cli.Equals("end", StringComparison.OrdinalIgnoreCase) ||
                cli.Equals("exit", StringComparison.OrdinalIgnoreCase))
            {
                if (inConfigMode)
                {
                    seq.Add("end");
                    inConfigMode = false;
                }
                continue;
            }

            bool needsConfigMode = !IsExecCommand(cli);

            if (needsConfigMode && !inConfigMode)
            {
                seq.Add("configure terminal");
                inConfigMode = true;
            }
            else if (!needsConfigMode && inConfigMode)
            {
                seq.Add("end");
                inConfigMode = false;
            }

            seq.Add(cli);
        }

        if (inConfigMode) seq.Add("end");

        return seq;
    }

    private static bool IsExecCommand(string cli)
    {
        var tokens = cli.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (tokens.Length == 0) return true;

        return tokens[0].ToLowerInvariant() switch
        {
            "show" or "ping" or "traceroute" or "trace" or "copy" or "write" or "wr"
                or "clear" or "debug" or "undebug" or "terminal" or "dir" or "more"
                or "telnet" or "ssh" or "reload" or "verify" or "enable" or "disable"
                or "exit" or "end" or "configure" or "conf" or "do" => true,
            _ => false
        };
    }

    private static IEnumerable<ContentBlock> Ok(object payload) =>
        [
            new TextContentBlock
            {
                Text = JsonSerializer.Serialize(payload,
                    new JsonSerializerOptions { WriteIndented = true })
            }
        ];
}