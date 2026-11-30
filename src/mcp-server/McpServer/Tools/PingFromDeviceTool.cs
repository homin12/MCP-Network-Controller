// Tools/PingFromDeviceTool.cs
using System.ComponentModel;
using System.Net;
using System.Text.Json;
using System.Text.RegularExpressions;
using McpServer.Models;
using McpServer.Services;
using ModelContextProtocol;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;

namespace McpServer.Tools;

[McpServerToolType]
public class PingFromDeviceTool
{
    private readonly ICliClient _cli;
    private readonly DeviceRegistry _registry;
    private readonly ILogger<PingFromDeviceTool> _logger;

    public PingFromDeviceTool(ICliClient cli, DeviceRegistry registry, ILogger<PingFromDeviceTool> logger)
    {
        _cli = cli;
        _registry = registry;
        _logger = logger;
    }


    [McpServerTool(Name = "cisco-restconf_ping_from_device")]
    [Description("Выполняет ping с устройства. По умолчанию использует data-plane адреса " +
        "Если data-plane адрес не найден — использует management.")]
    public async Task<CallToolResult> PingFromDeviceAsync(
        [Description("Бизнес-имя устройства-источника, например Router-A")] string routerName,
        [Description("Цель: IP-адрес или бизнес-имя другого устройства")] string target,
        [Description("Количество пакетов (по умолчанию 5)")] int count = 5,
        [Description("Явный source IP или имя интерфейса (опционально; по умолчанию — data-plane IP)")] string? source = null,
        [Description("true — использовать management IP (для проверки доступности устройства, а не data-plane)")] bool useManagement = false)
    {
        if (!_registry.TryResolve(routerName, out var srcCard))
            return new CallToolResult
            {
                IsError = true,
                Content = [new TextContentBlock { Text = $"Устройство '{routerName}' не найдено. Доступные: [{string.Join(", ", _registry.All().Select(d => d.Name))}]" }]
            };

        string targetIp = target;
        string? targetDeviceName = null;
        DeviceCard? dstCard = null;
        if (_registry.TryResolve(target, out dstCard) && !string.IsNullOrWhiteSpace(dstCard.MgmtIp))
        {
            targetDeviceName = dstCard.Name;
            targetIp = SelectAddress(dstCard, useManagement, preferDataPlane: true) ?? dstCard.MgmtIp;
        }

        if (!IPAddress.TryParse(targetIp, out _))
            return new CallToolResult
            {
                IsError = true,
                Content = [new TextContentBlock { Text = $"Не удалось интерпретировать '{target}' как IP или известное устройство." }]
            };

        string? sourceArg = source;
        string? sourceRole = null;

        if (string.IsNullOrWhiteSpace(sourceArg))
        {
            sourceArg = SelectAddress(srcCard, useManagement, preferDataPlane: true);
            if (sourceArg == null)
            {
                _logger.LogWarning(
                    "{Router}: нет подходящего source IP для ping", srcCard.Name);
                return new CallToolResult
                {
                    IsError = true,
                    Content = [new TextContentBlock { Text = $"У устройства '{srcCard.Name}' нет адреса для ping " +
                    $"(management={srcCard.MgmtIp}). Укажите source явно." }]
                };
            }
            sourceRole = ResolveRole(srcCard, sourceArg);
        }

        var cli = $"ping {targetIp} repeat {count} source {sourceArg}";

        CliResult result;
        try
        {
            result = await _cli.ExecuteAsync(srcCard.MgmtIp, cli);
            if (!result.Success && string.IsNullOrWhiteSpace(result.Output))
            {
                _logger.LogInformation(
                    "exec-канал не сработал на {Host}, используем shell", srcCard.Name);
                result = await _cli.ExecuteViaShellAsync(srcCard.MgmtIp, cli);
            }
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "ping {Src} → {Target}", srcCard.Name, targetIp);
            return new CallToolResult
            {
                IsError = true,
                Content = [new TextContentBlock { Text = $"ping_from_device {srcCard.Name} → {targetIp}: {ex.Message}" }]
            };
        }

        var parsed = ParsePing(result.Output);

        var targetRole = dstCard != null
            ? ResolveRole(dstCard, targetIp)
            : "explicit";

        var payload = new
        {
            source = srcCard.Name,
            source_ip = sourceArg,
            source_role = sourceRole ?? "explicit",
            target = targetDeviceName ?? targetIp,
            target_ip = targetIp,
            target_role = targetRole,
            path = $"{sourceRole ?? "explicit"} → {targetRole}",
            command = cli,
            success = parsed.Success,
            sent = parsed.Sent,
            received = parsed.Received,
            loss_percent = parsed.LossPercent,
            min_ms = parsed.MinMs,
            avg_ms = parsed.AvgMs,
            max_ms = parsed.MaxMs,
            raw_output = result.Output
        };

        return parsed.Success
            ? new CallToolResult
            {
                IsError = false,
                Content = [new TextContentBlock { Text = JsonSerializer.Serialize(payload,
                        new JsonSerializerOptions { WriteIndented = true }) }]
            }
            : new CallToolResult
            {
                IsError = true,
                Content = [new TextContentBlock { Text = JsonSerializer.Serialize(payload,
                        new JsonSerializerOptions { WriteIndented = true }) }]
            };
    }


    /// <summary>
    /// Выбирает IP нужной роли. Если useManagement=true — Management.
    /// Иначе — DataPlane (приоритет), при отсутствии — Management (fallback).
    /// </summary>
    private static string? SelectAddress(DeviceCard card, bool useManagement, bool preferDataPlane)
    {
        var wantedRole = useManagement ? IpRole.Management : IpRole.DataPlane;

        var addr = card.Addresses.FirstOrDefault(a => a.Role == wantedRole)?.Address;
        if (!string.IsNullOrWhiteSpace(addr)) return addr;

        // Fallback на management, если data-plane не найден
        if (!useManagement && preferDataPlane)
        {
            var mgmt = card.Addresses.FirstOrDefault(a => a.Role == IpRole.Management)?.Address
                       ?? card.MgmtIp;
            return string.IsNullOrWhiteSpace(mgmt) ? null : mgmt;
        }

        return null;
    }

    /// <summary>
    /// Определяет роль IP в карточке устройства.
    /// </summary>
    private static string ResolveRole(DeviceCard card, string ip)
    {
        var addr = card.Addresses.FirstOrDefault(a => a.Address == ip);
        if (addr == null) return "unknown";
        return addr.Role switch
        {
            IpRole.Management => "management",
            IpRole.DataPlane => "dataplane",
            _ => "unknown"
        };
    }

    private record PingResult(bool Success, int Sent, int Received,
        double LossPercent, double? MinMs, double? AvgMs, double? MaxMs);

    private static PingResult ParsePing(string output)
    {
        if (string.IsNullOrWhiteSpace(output))
            return new PingResult(false, 0, 0, 100, null, null, null);

        int sent = 0, received = 0;
        double loss = 100;
        double? min = null, avg = null, max = null;

        var m1 = Regex.Match(output,
            @"(\d+)\s+packets?\s+transmitted,\s+(\d+)\s+packets?\s+received,\s+(\d+)%",
            RegexOptions.IgnoreCase);
        if (m1.Success)
        {
            sent = int.Parse(m1.Groups[1].Value);
            received = int.Parse(m1.Groups[2].Value);
            loss = double.Parse(m1.Groups[3].Value);
        }
        else
        {
            var m2 = Regex.Match(output,
                @"Success rate is (\d+) percent \((\d+)/(\d+)\)",
                RegexOptions.IgnoreCase);
            if (m2.Success)
            {
                loss = 100 - double.Parse(m2.Groups[1].Value);
                received = int.Parse(m2.Groups[2].Value);
                sent = int.Parse(m2.Groups[3].Value);
            }
        }

        var m3 = Regex.Match(output,
            @"(?:round-trip|rtt)\s+min/avg/max\s*=\s*([0-9.]+)/([0-9.]+)/([0-9.]+)\s*ms",
            RegexOptions.IgnoreCase);
        if (m3.Success)
        {
            min = double.Parse(m3.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture);
            avg = double.Parse(m3.Groups[2].Value, System.Globalization.CultureInfo.InvariantCulture);
            max = double.Parse(m3.Groups[3].Value, System.Globalization.CultureInfo.InvariantCulture);
        }

        bool success = received > 0 && loss < 100;
        return new PingResult(success, sent, received, loss, min, avg, max);
    }
}