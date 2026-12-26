using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace DTNetworkMonitor;

internal sealed record SpeedTestEntry(DateTimeOffset Time, string Status, SpeedResult? Result = null, bool Pinned = false);
internal sealed record SpeedHistoryPage(int Index, int Count, SpeedTestEntry? Entry, bool SaveFailed);

internal sealed class SpeedTestHistory
{
    private const int MaxEntries = 200;
    private const int MaxReadBytes = 128 * 1024;
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    private readonly string file;
    private readonly string lockName;
    private Snapshot current = new(null, []);
    private bool saveFailed;

    private sealed record Snapshot(SpeedResult? LastSuccessful, SpeedTestEntry[] Entries);

    public SpeedTestHistory(string directory, SpeedResult? previousResult)
    {
        file = Path.Combine(directory, "speed-tests.json");
        lockName = "DTNetworkMonitor.SpeedTests." + Convert.ToHexString(
            SHA256.HashData(Encoding.UTF8.GetBytes(Path.GetFullPath(file).ToUpperInvariant())));
        if (!TryRead(out current)) saveFailed = true;
        if (Valid(previousResult) && (current.LastSuccessful is null || previousResult!.Time > current.LastSuccessful.Time))
            Record(new(previousResult!.Time, "Completed", previousResult));
    }

    public SpeedResult? LastSuccessful => current.LastSuccessful;
    public IReadOnlyList<SpeedTestEntry> Entries => current.Entries;
    public bool SaveFailed => saveFailed;

    public SpeedHistoryPage Page(int index)
    {
        index = Math.Clamp(index, 0, Math.Max(0, current.Entries.Length - 1));
        return new(index, current.Entries.Length, current.Entries.ElementAtOrDefault(index), saveFailed);
    }

    public void Record(SpeedTestEntry entry)
    {
        current = Merge(current, new(entry.Result, [entry]));
        saveFailed = true;
        try
        {
            using var mutex = new Mutex(false, lockName);
            try
            {
                if (!mutex.WaitOne(TimeSpan.FromMilliseconds(500))) return;
            }
            catch (AbandonedMutexException) { }
            try
            {
                if (!TryRead(out var existing)) return;
                current = Merge(current, existing);
                Directory.CreateDirectory(Path.GetDirectoryName(file)!);
                string temporary = file + "." + Guid.NewGuid().ToString("N") + ".tmp";
                try
                {
                    File.WriteAllText(temporary, JsonSerializer.Serialize(current, Json));
                    File.Move(temporary, file, overwrite: true);
                }
                finally
                {
                    try { File.Delete(temporary); } catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.Security.SecurityException) { }
                }
                saveFailed = false;
            }
            finally { mutex.ReleaseMutex(); }
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or System.Security.SecurityException) { }
    }

    public bool TogglePinned(DateTimeOffset time)
    {
        var match = current.Entries.FirstOrDefault(entry => entry.Time == time && entry.Result is not null);
        if (match is null) return false;
        bool targetPinned = !match.Pinned;
        saveFailed = true;
        try
        {
            using var mutex = new Mutex(false, lockName);
            try
            {
                if (!mutex.WaitOne(TimeSpan.FromMilliseconds(500))) return false;
            }
            catch (AbandonedMutexException) { }
            try
            {
                if (!TryRead(out var existing)) return false;
                var merged = Merge(current, existing);
                bool found = false;
                var updated = merged.Entries.Select(entry =>
                {
                    if (entry.Time == time && entry.Result is not null)
                    {
                        found = true;
                        return entry with { Pinned = targetPinned };
                    }
                    return entry;
                }).ToArray();
                if (!found) { saveFailed = false; return false; }
                current = new(merged.LastSuccessful, updated);
                Directory.CreateDirectory(Path.GetDirectoryName(file)!);
                string temporary = file + "." + Guid.NewGuid().ToString("N") + ".tmp";
                try
                {
                    File.WriteAllText(temporary, JsonSerializer.Serialize(current, Json));
                    File.Move(temporary, file, overwrite: true);
                }
                finally
                {
                    try { File.Delete(temporary); } catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.Security.SecurityException) { }
                }
                saveFailed = false;
                return true;
            }
            finally { mutex.ReleaseMutex(); }
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or System.Security.SecurityException) { return false; }
    }

    private bool TryRead(out Snapshot snapshot)
    {
        snapshot = new(null, []);
        try
        {
            using var input = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
            if (input.Length <= MaxReadBytes && JsonSerializer.Deserialize<Snapshot>(input, Json) is { } saved)
            {
                var entries = (saved.Entries ?? []).Where(entry => entry is not null && entry.Time != default &&
                    (entry.Status == "Completed" ? Valid(entry.Result) :
                        entry.Result is null && entry.Status is "Failed" or "Timed out" or "Cancelled"))
                    .OrderByDescending(entry => entry.Time).Take(MaxEntries).ToArray();
                snapshot = new(Newer(Valid(saved.LastSuccessful) ? saved.LastSuccessful : null,
                    entries.FirstOrDefault(entry => entry.Result is not null)?.Result), entries);
                return true;
            }
        }
        catch (FileNotFoundException) { return true; }
        catch (DirectoryNotFoundException) { return true; }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException or System.Security.SecurityException) { }
        return false;
    }

    private static bool Valid(SpeedResult? result) =>
        result is { Download: > 0, Upload: > 0 } && double.IsFinite(result.Download) &&
        double.IsFinite(result.Upload) && result.Time != default;

    private static Snapshot Merge(Snapshot first, Snapshot second) => new(
        Newer(first.LastSuccessful, second.LastSuccessful),
        first.Entries.Concat(second.Entries)
            .GroupBy(entry => (entry.Time, entry.Status))
            .Select(group => group.First() with { Pinned = group.Any(item => item.Pinned) })
            .OrderByDescending(entry => entry.Time).Take(MaxEntries).ToArray());

    private static SpeedResult? Newer(SpeedResult? first, SpeedResult? second) =>
        second is not null && (first is null || second.Time > first.Time) ? second : first;
}
