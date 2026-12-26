using System.Diagnostics;
using System.Net;
using System.Net.Http;
using System.Net.NetworkInformation;
using System.Net.Sockets;

namespace DTNetworkMonitor;

public sealed record Adapter(string Id, string Name, string Type, string Address, string? Gateway,
    string[] Dns, double? LinkMbps);
public sealed record Rate(double? Current, double? Minimum, double Peak);
public sealed record Reading(Adapter? Adapter, Rate? Download, Rate? Upload);
public sealed record Probe(double? Ms, string Status);
public sealed record Checks(Probe Gateway, Probe A, Probe B);

internal sealed class NetworkMonitor
{
    private readonly TrafficHistory traffic = new();
    private (string Id, long In, long Out, long Time)? previous;
    private NetworkInterface? active;
    private Adapter? details;
    private long checkedAt;

    public Reading Read()
    {
        long now = Stopwatch.GetTimestamp();
        try
        {
            if (active is null || active.OperationalStatus != OperationalStatus.Up ||
                Stopwatch.GetElapsedTime(checkedAt, now).TotalSeconds >= 3)
            {
                (active, details) = SelectAdapter();
                checkedAt = now;
            }
            if (active is null)
            {
                previous = null;
                traffic.ClearRecent();
                return traffic.WithoutSample(null);
            }
            var counters = active.GetIPStatistics();
            var baseline = previous;
            previous = (active.Id, counters.BytesReceived, counters.BytesSent, now);
            if (baseline is not { } last || last.Id != active.Id ||
                counters.BytesReceived < last.In || counters.BytesSent < last.Out)
            {
                traffic.ClearRecent();
                return traffic.WithoutSample(details);
            }
            double seconds = Stopwatch.GetElapsedTime(last.Time, now).TotalSeconds;
            if (seconds <= 0) return traffic.WithoutSample(details);
            double down = (counters.BytesReceived - last.In) * 8d / seconds / 1_000_000;
            double up = (counters.BytesSent - last.Out) * 8d / seconds / 1_000_000;
            return traffic.Record(details, now, down, up);
        }
        catch (NetworkInformationException)
        {
            active = null;
            previous = null;
            traffic.ClearRecent();
            return traffic.WithoutSample(null);
        }
    }

    private static (NetworkInterface?, Adapter?) SelectAdapter()
    {
        var adapters = NetworkInterface.GetAllNetworkInterfaces()
            .Where(item => item.OperationalStatus == OperationalStatus.Up &&
                item.NetworkInterfaceType != NetworkInterfaceType.Loopback)
            .Select(item => (Item: item, Props: item.GetIPProperties())).ToArray();
        var source = RouteSource("1.1.1.1") ?? RouteSource("2606:4700:4700::1111");
        var selected = adapters.FirstOrDefault(item => item.Props.UnicastAddresses.Any(x => x.Address.Equals(source)));
        if (selected.Item is null)
            selected = adapters.FirstOrDefault(item => item.Props.GatewayAddresses.Any(x => IsGateway(x.Address)));
        if (selected.Item is null) return (null, null);
        var nic = selected.Item;
        var props = selected.Props;
        var ips = props.UnicastAddresses.Select(x => x.Address).ToArray();
        var address = ips.FirstOrDefault(ip => ip.Equals(source)) ??
            ips.FirstOrDefault(ip => ip.AddressFamily == AddressFamily.InterNetwork) ?? ips.FirstOrDefault();
        var gateways = props.GatewayAddresses.Select(x => x.Address).Where(IsGateway).ToArray();
        var gateway = gateways.FirstOrDefault(ip => ip.AddressFamily == address?.AddressFamily) ?? gateways.FirstOrDefault();
        var type = nic.NetworkInterfaceType switch
        {
            NetworkInterfaceType.Wireless80211 => "Wi-Fi",
            NetworkInterfaceType.Ethernet or NetworkInterfaceType.GigabitEthernet => "Ethernet",
            _ => nic.NetworkInterfaceType.ToString()
        };
        return (nic, new(nic.Id, nic.Name, type, address?.ToString() ?? "—", gateway?.ToString(),
            props.DnsAddresses.Select(x => x.ToString()).ToArray(), nic.Speed > 0 ? nic.Speed / 1_000_000d : null));
    }

    private static bool IsGateway(IPAddress ip) => !ip.Equals(IPAddress.Any) && !ip.Equals(IPAddress.IPv6Any);

    private static IPAddress? RouteSource(string ip)
    {
        var target = IPAddress.Parse(ip);
        try
        {
            using var socket = new Socket(target.AddressFamily, SocketType.Dgram, ProtocolType.Udp);
            socket.Connect(new IPEndPoint(target, 443));
            return (socket.LocalEndPoint as IPEndPoint)?.Address;
        }
        catch (SocketException) { return null; }
    }

    public static async Task<Checks> CheckAsync(Adapter? adapter, CancellationToken cancel)
    {
        if (adapter is null)
        {
            var unavailable = new Probe(null, "No active adapter");
            return new(unavailable, unavailable, unavailable);
        }
        var gateway = adapter.Gateway is { } ip ? PingAsync(ip, cancel)
            : Task.FromResult(new Probe(null, "No gateway"));
        var a = TcpAsync("1.1.1.1", "2606:4700:4700::1111", adapter, cancel);
        var b = TcpAsync("8.8.8.8", "2001:4860:4860::8888", adapter, cancel);
        await Task.WhenAll(gateway, a, b);
        return new(await gateway, await a, await b);
    }

    private static async Task<Probe> PingAsync(string host, CancellationToken cancel)
    {
        using var ping = new Ping();
        try
        {
            var reply = await ping.SendPingAsync(IPAddress.Parse(host), TimeSpan.FromMilliseconds(900),
                cancellationToken: cancel);
            return reply.Status == IPStatus.Success ? new(reply.RoundtripTime, "Reply") : new(null, "No ICMP reply");
        }
        catch (Exception error) when (error is PingException or SocketException)
        { return new(null, "ICMP unavailable"); }
    }

    private static async Task<Probe> TcpAsync(string v4, string v6, Adapter adapter, CancellationToken cancel)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancel);
        timeout.CancelAfter(1300);
        var time = Stopwatch.StartNew();
        try
        {
            var target = IPAddress.Parse(adapter.Address.Contains(':') ? v6 : v4);
            using var client = new TcpClient(target.AddressFamily);
            if (IPAddress.TryParse(adapter.Address, out var local) && local.AddressFamily == target.AddressFamily)
                client.Client.Bind(new IPEndPoint(local, 0));
            await client.ConnectAsync(target, 443, timeout.Token);
            return new(Math.Round(time.Elapsed.TotalMilliseconds, 1), "TCP 443 reachable");
        }
        catch (OperationCanceledException) when (!cancel.IsCancellationRequested)
        { return new(null, "Timed out"); }
        catch (SocketException)
        { return new(null, "TCP connection failed"); }
    }

    public static async Task<string> DnsAsync(CancellationToken cancel)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancel);
        timeout.CancelAfter(4000);
        try
        {
            var result = await Dns.GetHostAddressesAsync("www.google.com", timeout.Token);
            return result.Length > 0 ? "Resolved www.google.com" : "No addresses returned";
        }
        catch (OperationCanceledException) when (!cancel.IsCancellationRequested) { return "Lookup timed out"; }
        catch (SocketException) { return "Lookup failed"; }
    }

    private static readonly HttpClient ExternalIpClient = new() { Timeout = TimeSpan.FromSeconds(4) };

    public static async Task<string?> ExternalIpAsync(CancellationToken cancel)
    {
        try
        {
            string trace = await ExternalIpClient.GetStringAsync("https://1.1.1.1/cdn-cgi/trace", cancel);
            foreach (string line in trace.Split('\n'))
            {
                if (!line.StartsWith("ip=", StringComparison.OrdinalIgnoreCase)) continue;
                string candidate = line[3..].Trim();
                if (IPAddress.TryParse(candidate, out var parsed)) return parsed.ToString();
            }
        }
        catch (Exception error) when (error is HttpRequestException or TaskCanceledException or OperationCanceledException && !cancel.IsCancellationRequested) { }

        try
        {
            using var response = await ExternalIpClient.GetAsync("https://api.ipify.org", HttpCompletionOption.ResponseHeadersRead, cancel);
            if (!response.IsSuccessStatusCode || response.Content.Headers.ContentLength > 64) return null;
            string body = (await response.Content.ReadAsStringAsync(cancel)).Trim();
            return IPAddress.TryParse(body, out var parsed) ? parsed.ToString() : null;
        }
        catch (Exception error) when (error is HttpRequestException or TaskCanceledException or OperationCanceledException && !cancel.IsCancellationRequested)
        { return null; }
    }
}

internal sealed class TrafficHistory
{
    private readonly Queue<(long Time, double Down, double Up)> samples = new();
    private (double Down, double Up)? sessionPeaks;

    public Reading Record(Adapter? adapter, long time, double down, double up)
    {
        var peaks = sessionPeaks is { } previous
            ? (Down: Math.Max(previous.Down, down), Up: Math.Max(previous.Up, up))
            : (Down: down, Up: up);
        sessionPeaks = peaks;
        samples.Enqueue((time, down, up));
        while (samples.TryPeek(out var sample) && Stopwatch.GetElapsedTime(sample.Time, time).TotalSeconds >= 60)
            samples.Dequeue();

        return new(adapter, new(down, samples.Min(sample => sample.Down), peaks.Down),
            new(up, samples.Min(sample => sample.Up), peaks.Up));
    }

    public void ClearRecent() => samples.Clear();

    public Reading WithoutSample(Adapter? adapter) => sessionPeaks is { } peaks
        ? new(adapter, new(null, null, peaks.Down), new(null, null, peaks.Up))
        : new(adapter, null, null);
}
