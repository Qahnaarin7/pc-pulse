using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using Microsoft.AspNetCore.Server.Kestrel.Core;
using Microsoft.AspNetCore.WebUtilities;
using System.Text.Json;

static class MonitorServer
{
    public static async Task<WebApplication> StartAsync(IPAddress address, int port,
        PairingIdentity identity, MetricsSampler sampler, ThermalProtection protection,
        CancellationToken cancellationToken = default, PhonePresence? phones = null)
    {
        var expected = Encoding.ASCII.GetBytes("Bearer " + PairingIdentity.Encode(identity.Token));
        var builder = WebApplication.CreateSlimBuilder();
        builder.Logging.ClearProviders();
        builder.WebHost.ConfigureKestrel(server =>
        {
            server.AddServerHeader = false;
            server.Limits.KeepAliveTimeout = TimeSpan.FromSeconds(30);
            server.Limits.RequestHeadersTimeout = TimeSpan.FromSeconds(5);
            server.Limits.MaxRequestHeadersTotalSize = 4096;
            server.Limits.MaxRequestBodySize = 0;
            server.Listen(address, port, listener =>
            {
                listener.Protocols = HttpProtocols.Http1;
                listener.UseHttps(identity.Certificate);
            });
        });
        var app = builder.Build();
        app.Use(async (context, next) =>
        {
            context.Response.Headers.CacheControl = "no-store";
            if (address.Equals(IPAddress.Any) &&
                (context.Connection.RemoteIpAddress is not { } remote || !IsPrivate(remote)))
            {
                context.Response.StatusCode = StatusCodes.Status403Forbidden;
                return;
            }
            var authorization = context.Request.Headers.Authorization;
            if (authorization.Count != 1 ||
                !CryptographicOperations.FixedTimeEquals(
                    Encoding.UTF8.GetBytes(authorization.ToString()), expected))
            {
                context.Response.StatusCode = StatusCodes.Status401Unauthorized;
                return;
            }
            await next(context);
            if (phones is not null && context.Response.StatusCode == StatusCodes.Status200OK &&
                context.Request.Headers.TryGetValue("X-PC-Pulse-Phone", out var mobile))
            {
                var loopback = context.Connection.RemoteIpAddress is { } source && IPAddress.IsLoopback(source);
                var route = mobile.ToString() switch
                {
                    "cloudflare" when loopback => "Cloudflare",
                    "bluetooth" when loopback => "Bluetooth",
                    "lan" => "Wi-Fi / VPN",
                    _ => null
                };
                if (route is not null)
                    phones.Seen(route);
            }
        });
        app.MapGet("/v1/overview", (bool? sensors) => sampler.ReadOverview(sensors ?? true));
        app.MapGet("/v1/processes", (CancellationToken token) => sampler.ReadProcessesAsync(token));
        app.MapPost("/v1/processes/{pid:int}/terminate", (int pid, ulong started, CancellationToken token) =>
            sampler.TerminateProcessAsync(pid, started, token));
        app.MapGet("/v1/temperatures", () => sampler.ReadTemperatures());
        app.MapPost("/v1/cooling/{mode}", (string mode) =>
        {
            if (mode is not ("automatic" or "maximum"))
                return Results.BadRequest();
            var cooling = protection.SetManualMode(mode == "maximum");
            return cooling is null ? Results.Conflict() : Results.Ok(cooling);
        });
        app.MapGet("/v1/thermal-protection", () => protection.GetStatus());
        app.MapGet("/v1/keyboard-temperature", () => protection.GetKeyboardStatus());
        app.MapGet("/v1/system-controls", () => WindowsControls.Read());
        app.MapPost("/v1/system-controls", (string control, int value) =>
            value is >= 0 and <= 100 && control is "brightness" or "volume"
                ? Results.Ok(WindowsControls.Apply(new SystemChange(control, value))) : Results.BadRequest());
        app.MapGet("/v1/gigabyte", () => Results.Ok(sampler.ReadOemControls() ?? new OemControls(null, null, null, [])));
        app.MapPost("/v1/gigabyte", (string payload) =>
        {
            if (payload.Length > 4096)
                return Results.BadRequest();
            try
            {
                var change = JsonSerializer.Deserialize<OemChange>(WebEncoders.Base64UrlDecode(payload), JsonSerializerOptions.Web);
                return change is null ? Results.BadRequest() : Results.Ok(protection.ConfigureOem(change));
            }
            catch (Exception error) when (error is FormatException or JsonException)
            {
                return Results.BadRequest();
            }
        });
        app.MapGet("/v1/keyboard-lighting", () => protection.GetLighting());
        app.MapGet("/v1/preferences", () => sampler.ReadPreferences() is { } preferences ? Results.Ok(preferences) : Results.NotFound());
        app.MapPost("/v1/keyboard-lighting", (string payload) =>
        {
            if (payload.Length > 4096)
                return Results.BadRequest();
            try
            {
                var change = JsonSerializer.Deserialize<KeyboardLightingChange>(WebEncoders.Base64UrlDecode(payload), JsonSerializerOptions.Web);
                if (change is null)
                    return Results.BadRequest();
                var status = protection.ConfigureLighting(change);
                return status is null ? Results.Conflict() : Results.Ok(status);
            }
            catch (Exception error) when (error is FormatException or JsonException)
            {
                return Results.BadRequest();
            }
        });
        app.MapPost("/v1/keyboard-temperature", (bool enabled, int cpuWarm, int cpuHot, int gpuWarm, int gpuHot, bool? threeDOnly) =>
        {
            var requested = new KeyboardThresholds(enabled, cpuWarm, cpuHot, gpuWarm, gpuHot, threeDOnly);
            if (!requested.IsValid)
                return Results.BadRequest();
            var changed = protection.ConfigureKeyboard(requested);
            return changed is null ? Results.Conflict() : Results.Ok(changed);
        });
        app.MapPost("/v1/thermal-protection", (bool enabled, int cpuCritical, int gpuCritical) =>
        {
            var requested = new ProtectionSettings(enabled, cpuCritical, gpuCritical);
            if (!requested.IsValid)
                return Results.BadRequest();
            var configured = protection.Configure(requested);
            return configured is null ? Results.Conflict() : Results.Ok(configured);
        });
        try
        {
            await app.StartAsync(cancellationToken);
            return app;
        }
        catch
        {
            await app.DisposeAsync();
            throw;
        }
    }

    public static IReadOnlyList<MonitorAddress> PrivateAddresses() =>
        (from adapter in NetworkInterface.GetAllNetworkInterfaces()
         where adapter.OperationalStatus == OperationalStatus.Up
            && adapter.NetworkInterfaceType != NetworkInterfaceType.Loopback
         let properties = adapter.GetIPProperties()
         let gateway = properties.GatewayAddresses.Any(entry =>
             entry.Address.AddressFamily == AddressFamily.InterNetwork &&
             !entry.Address.Equals(IPAddress.Any))
         from entry in properties.UnicastAddresses
         let ip = entry.Address
         where ip.AddressFamily == AddressFamily.InterNetwork && IsPrivate(ip) && !IPAddress.IsLoopback(ip)
         let vpn = adapter.Name.Contains("Tailscale", StringComparison.OrdinalIgnoreCase) ||
             adapter.Description.Contains("WireGuard", StringComparison.OrdinalIgnoreCase) ||
             adapter.Description.Contains("ZeroTier", StringComparison.OrdinalIgnoreCase) || IsShared(ip)
         orderby gateway descending, vpn descending
         select new MonitorAddress(ip, adapter.Name, vpn))
        .DistinctBy(entry => entry.Address).Take(6).ToArray();

    private static bool IsShared(IPAddress address)
    {
        var bytes = address.GetAddressBytes();
        return bytes[0] == 100 && bytes[1] >= 64 && bytes[1] <= 127;
    }

    private static bool IsPrivate(IPAddress address)
    {
        if (address.IsIPv4MappedToIPv6)
            address = address.MapToIPv4();
        if (address.AddressFamily != AddressFamily.InterNetwork)
            return false;
        var bytes = address.GetAddressBytes();
        return IPAddress.IsLoopback(address) || bytes[0] == 10 ||
            bytes[0] == 172 && bytes[1] is >= 16 and <= 31 ||
            bytes[0] == 192 && bytes[1] == 168 || IsShared(address);
    }
}

sealed record MonitorAddress(IPAddress Address, string Adapter, bool IsVpn);
