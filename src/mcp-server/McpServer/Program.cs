using McpServer.Models;
using McpServer.Services;
using McpServer.Tools;
using Microsoft.Extensions.Options;
using ModelContextProtocol;
using ModelContextProtocol.AspNetCore;
using Microsoft.AspNetCore.Server.Kestrel.Core;
using Serilog;

class Program
{
    static async Task Main(string[] args)
    {
        Log.Logger = new LoggerConfiguration()
            .WriteTo.Console(outputTemplate: "[{Timestamp:HH:mm:ss} {Level:u3}] {Message:lj}{NewLine}{Exception}")
            .CreateLogger();

        try
        {
            var builder = WebApplication.CreateBuilder(args);

            builder.WebHost.ConfigureKestrel(o =>
                o.ListenAnyIP(5000, lo => lo.Protocols = HttpProtocols.Http1AndHttp2));

            builder.Logging.ClearProviders();
            builder.Logging.AddSerilog();

            builder.Services.Configure<TopologyDiscoveryOptions>(
                builder.Configuration.GetSection("TopologyDiscovery"));
            builder.Services.Configure<RestconfOptions>(
                builder.Configuration.GetSection("Restconf"));

            builder.Services.AddHttpClient<IRestconfClient, RestconfClient>((sp, client) =>
            {
                var opts = sp.GetRequiredService<IOptions<RestconfOptions>>().Value;
                client.Timeout = TimeSpan.FromSeconds(opts.TimeoutSeconds);
            })
            .ConfigurePrimaryHttpMessageHandler(sp =>
            {
                var opts = sp.GetRequiredService<IOptions<TopologyDiscoveryOptions>>().Value;
                var handler = new HttpClientHandler();
                if (!opts.VerifySsl)
                {
                    handler.ServerCertificateCustomValidationCallback =
                        HttpClientHandler.DangerousAcceptAnyServerCertificateValidator;
                }
                return handler;
            });

            builder.Services.AddSingleton<ICiscoDeviceInfoClient, CiscoDeviceInfoClient>();

            builder.Services.AddSingleton<ICliClient, SshCliClient>();
            builder.Services.AddSingleton<ICiscoDeviceInfoClient, CiscoDeviceInfoClient>();

            builder.Services.AddSingleton<GetNetworkTopologyTool>();
            builder.Services.AddSingleton<GetDeviceInfoTool>();
            builder.Services.AddSingleton<ConfigureInterfaceTool>();
            builder.Services.AddSingleton<PatchConfigTool>();
            builder.Services.AddSingleton<PingFromDeviceTool>();

            builder.Services.AddSingleton<DeviceRegistry>();
            builder.Services.AddSingleton<ICiscoTopologyClient, CiscoTopologyClient>();
            builder.Services.AddSingleton<ITopologyDiscoveryService, TopologyDiscoveryService>();
            builder.Services.AddSingleton<GetNetworkTopologyTool>();

            builder.Services.AddHttpClient<IGns3Client, Gns3Client>((sp, client) =>
            {
                var url = Environment.GetEnvironmentVariable("Gns3__BaseUrl")
                          ?? builder.Configuration["Gns3:BaseUrl"]
                          ?? "http://host.docker.internal:3080";
                client.BaseAddress = new Uri(url);
                client.Timeout = TimeSpan.FromSeconds(60);
            });
            builder.Services.AddSingleton<Gns3Client>();
            builder.Services.AddSingleton<InventoryTool>();
            builder.Services.AddSingleton<ConfigApplierTool>();
            builder.Services.AddSingleton<GetDeviceConfigTool>();
            builder.Services.AddSingleton<GetRoutingTableTool>();
            builder.Services.AddSingleton<GetInterfaceStatsTool>();
            builder.Services.AddSingleton<TracerouteTool>();
            builder.Services.AddSingleton<ConfigureStaticRouteTool>();
            builder.Services.AddSingleton<ConfigureOspfTool>();
            builder.Services.AddSingleton<ManageAclTool>();
            builder.Services.AddSingleton<SaveConfigurationTool>();
            builder.Services.AddSingleton<GetDeviceLogsTool>();
            builder.Services.AddSingleton<RollbackCheckpointTool>();
            builder.Services.AddSingleton<ListCheckpointsTool>();
            builder.Services.AddSingleton<CreateCheckpointTool>();

            builder.Services
                .AddMcpServer()
                .WithHttpTransport(o => o.Stateless = false)
                .WithToolsFromAssembly()
                .WithResourcesFromAssembly()
                .WithPromptsFromAssembly();

            builder.Services.AddHealthChecks();

            var app = builder.Build();
            app.MapHealthChecks("/health");
            app.MapMcp("/mcp");

            Log.Information("MCP server is running on :5000 (seed: {Seeds})",
                string.Join(", ", builder.Configuration
                    .GetSection("TopologyDiscovery:SeedDevices")
                    .Get<List<string>>() ?? new()));

            await app.RunAsync();
        }
        catch (Exception ex)
        {
            Log.Fatal(ex, "Fatal startup error");
            throw;
        }
        finally
        {
            Log.CloseAndFlush();
        }
    }
}