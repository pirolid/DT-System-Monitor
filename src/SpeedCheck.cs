using System.Diagnostics;
using System.Net;
using System.Net.Http;

namespace DTNetworkMonitor;

public sealed record SpeedResult(double Download, double Upload, double? Idle, double? Loaded, DateTimeOffset Time);

internal sealed record GaugeColumn(double? Plan, double? Tested, double? Live, double? Minimum, double? Peak, double Scale)
{
    public bool ShowSpeedTest => Tested is >= 0;

    public static GaugeColumn Create(double? plan, double? tested, Rate? rate)
    {
        double traffic = Math.Max(rate?.Current ?? 0, rate?.Peak ?? 0);
        double reference;
        if (plan is > 0 && (tested ?? 0) <= plan)
            reference = plan.Value;
        else
            reference = RoundUp(Math.Max(tested ?? 0, plan ?? traffic));
        return new(plan, tested, rate?.Current, rate?.Minimum, rate?.Peak, Math.Max(reference, traffic));
    }

    private static double RoundUp(double value)
    {
        value = Math.Max(1, value);
        double step = Math.Pow(10, Math.Floor(Math.Log10(value))) / 2;
        return Math.Ceiling(value / step) * step;
    }
}

internal readonly record struct SpeedTestProgress(double Download, double Upload);

internal static class SpeedCheck
{
    private const string Host = "https://speed.cloudflare.com";
    private static readonly HttpClient Client = new() { Timeout = TimeSpan.FromSeconds(20) };

    public static async Task<SpeedResult> RunAsync(IProgress<SpeedTestProgress> progress, CancellationToken cancel)
    {
        using var warm = await Client.GetAsync(Host + "/__down?bytes=1", cancel);
        warm.EnsureSuccessStatusCode();
        var idle = await Latency(cancel);
        var down = await Transfer(Download, mbps => progress.Report(new(mbps, 0)), cancel);
        var up = await Transfer(Upload, mbps => progress.Report(new(down.Mbps, mbps)), cancel);
        var samples = new[] { down.Latency, up.Latency }.OfType<double>().ToArray();
        return new(down.Mbps, up.Mbps, idle, samples.Length == 0 ? null : samples.Average(), DateTimeOffset.Now);
    }

    private static async Task<(double Mbps, double? Latency)> Transfer(
        Func<Action<long>, CancellationToken, Task<long>> transfer, Action<double> report, CancellationToken cancel)
    {
        var timer = Stopwatch.StartNew();
        var lastReport = TimeSpan.Zero;

        void ReportBytes(long bytes)
        {
            var elapsed = timer.Elapsed;
            if (elapsed - lastReport < TimeSpan.FromMilliseconds(125)) return;
            lastReport = elapsed;
            report(ToMbps(bytes, elapsed));
        }

        var pending = transfer(ReportBytes, cancel);
        var probe = Latency(cancel);
        long bytes;
        try { bytes = await pending; }
        catch { await probe; throw; }
        double measured = ToMbps(bytes, timer.Elapsed);
        report(measured);
        return (measured, await probe);
    }

    private static double ToMbps(long bytes, TimeSpan elapsed) =>
        Math.Round(bytes * 8d / Math.Max(.001, elapsed.TotalSeconds) / 1_000_000, 1);

    private static async Task<long> Download(Action<long> report, CancellationToken cancel)
    {
        using var response = await Client.GetAsync(Host + "/__down?bytes=20000000",
            HttpCompletionOption.ResponseHeadersRead, cancel);
        response.EnsureSuccessStatusCode();
        await using var stream = await response.Content.ReadAsStreamAsync(cancel);
        var buffer = new byte[65536];
        long total = 0;
        int count;
        while ((count = await stream.ReadAsync(buffer, cancel)) != 0)
        {
            total += count;
            report(total);
        }
        return total;
    }

    private static async Task<long> Upload(Action<long> report, CancellationToken cancel)
    {
        const int bytes = 5_000_000;
        using var payload = new UploadContent(bytes, report);
        using var response = await Client.PostAsync(Host + "/__up", payload, cancel);
        response.EnsureSuccessStatusCode();
        return bytes;
    }

    private sealed class UploadContent(int bytes, Action<long> report) : HttpContent
    {
        protected override bool TryComputeLength(out long length)
        {
            length = bytes;
            return true;
        }

        protected override Task SerializeToStreamAsync(Stream stream, TransportContext? context) =>
            SerializeToStreamAsync(stream, context, CancellationToken.None);

        protected override async Task SerializeToStreamAsync(Stream stream, TransportContext? context, CancellationToken cancellationToken)
        {
            var buffer = new byte[65536];
            for (int sent = 0; sent < bytes;)
            {
                int count = Math.Min(buffer.Length, bytes - sent);
                await stream.WriteAsync(buffer.AsMemory(0, count), cancellationToken);
                sent += count;
                report(sent);
            }
        }
    }

    private static async Task<double?> Latency(CancellationToken cancel)
    {
        var timer = Stopwatch.StartNew();
        try
        {
            using var response = await Client.GetAsync(Host + "/__down?bytes=0", cancel);
            return response.IsSuccessStatusCode ? Math.Round(timer.Elapsed.TotalMilliseconds, 1) : null;
        }
        catch (HttpRequestException) { return null; }
        catch (OperationCanceledException) when (!cancel.IsCancellationRequested) { return null; }
    }
}