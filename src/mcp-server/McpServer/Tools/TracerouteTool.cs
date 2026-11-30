using System.ComponentModel;
using System.Text.Json;
using McpServer.Models;
using McpServer.Services;
using Microsoft.Extensions.Logging;
using ModelContextProtocol;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;

[McpServerToolType]
public class TracerouteTool
{
    private readonly ICliClient _cli;
    private readonly DeviceRegistry _registry;
    private readonly ILogger<TracerouteTool> _logger;

    public TracerouteTool(
        ICliClient cli,
        DeviceRegistry registry,
        ILogger<TracerouteTool> logger)
    {
        _cli = cli;
        _registry = registry;
        _logger = logger;
    }

    [McpServerTool(Name = "cli_traceroute_from_device")]
    [Description(
    "Выполняет traceroute с устройства. Показывает фактический " +
    "путь до target и точку обрыва. Автоматически прерывает процесс " +
    "после N подряд идущих timeout.")]
    public async Task<IEnumerable<ContentBlock>> TracerouteAsync(
    [Description("Бизнес-имя устройства-источника")] string routerName,
    [Description("Цель: IP или бизнес-имя")] string target,
    [Description("Максимум хопов (по умолчанию 15)")] int maxHops = 15,
    [Description("Таймаут на пробу в секундах (по умолчанию 1)")] int timeoutSec = 1,
    [Description("Проб на хоп (по умолчанию 1)")] int probes = 1,
    [Description("Сколько подряд timeout-хопов считать обрывом (по умолчанию 3)")] int breakThreshold = 3,
    [Description("Source IP или имя интерфейса. Опционально; по умолчанию — " +
                 "автоматический выбор по таблице маршрутизации.")] string? source = null)
    {
        if (!_registry.TryResolve(routerName, out var srcCard))
        {
            return Error($"Устройство '{routerName}' не найдено. " +
                         $"Доступные: [{string.Join(", ", _registry.All().Select(d => d.Name))}]");
        }

        string targetIp = target;
        string? targetDeviceName = null;
        if (_registry.TryResolve(target, out var dstCard) && !string.IsNullOrWhiteSpace(dstCard.MgmtIp))
        {
            targetDeviceName = dstCard.Name;
            targetIp = SelectAddress(dstCard, useManagement: false, preferDataPlane: true)
                       ?? dstCard.MgmtIp;
        }

        if (!System.Net.IPAddress.TryParse(targetIp, out _))
            return Error($"'{target}' не IP и не известное устройство.");

        string? sourceArg = string.IsNullOrWhiteSpace(source) ? null : source;

        _logger.LogInformation(
            "cli_traceroute_from_device: {Src} → {Tgt}, source={Source}, " +
            "maxHops={MaxHops}, breakThreshold={BT}",
            srcCard.Name, targetIp, sourceArg, maxHops, breakThreshold);

        try
        {
            var result = await _cli.TracerouteAsync(
                host: srcCard.MgmtIp,
                target: targetIp,
                maxHops: maxHops,
                timeoutSec: timeoutSec,
                probes: probes,
                breakThreshold: breakThreshold,
                source: sourceArg);

            result.TargetIp = targetIp;
            if (!string.IsNullOrEmpty(targetDeviceName)) result.Target = targetDeviceName;

            var payload = new
            {
                source = srcCard.Name,
                source_ip = sourceArg ?? "(auto)",
                target = result.Target,
                target_ip = result.TargetIp,
                command = result.Command,
                success = result.Success,
                reached = result.Reached,
                interrupted = result.Interrupted,
                break_hop = result.BreakHop,
                hop_count = result.HopCount,
                hops = result.Hops.Select(h => new
                {
                    hop = h.Hop,
                    address = h.Address,
                    hostname = h.Hostname,
                    status = h.Status,
                    probes_ms = h.ProbesMs,
                    rtt_avg_ms = h.RttAvgMs,
                }),
                summary = result.Summary,
                diagnostic_hints = result.DiagnosticHints,
                error = result.Error,
            };

            return result.Success ? Ok(payload) : Error(payload);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "cli_traceroute_from_device failed");
            return Error(new { source = srcCard.Name, target = targetIp, error = ex.Message });
        }
    }

    private static string? SelectAddress(DeviceCard card, bool useManagement, bool preferDataPlane)
    {
        var wantedRole = useManagement ? IpRole.Management : IpRole.DataPlane;
        var addr = card.Addresses.FirstOrDefault(a => a.Role == wantedRole)?.Address;
        if (!string.IsNullOrWhiteSpace(addr)) return addr;

        if (!useManagement && preferDataPlane)
        {
            return card.Addresses
                .FirstOrDefault(a => a.Role == IpRole.Management)?.Address
                ?? card.MgmtIp;
        }
        return null;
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
}