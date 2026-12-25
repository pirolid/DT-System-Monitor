using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace DTNetworkMonitor;

internal sealed class IncidentStore
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    private readonly string directory, file, lockName;
    public IncidentStore(string directory)
    {
        this.directory = directory;
        file = Path.Combine(directory, "incidents.json");
        lockName = "DTSystemMonitor.Incidents." + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(Path.GetFullPath(file).ToUpperInvariant())));
    }

    public bool TryRead(out List<Incident> incidents)
    {
        incidents = [];
        try
        {
            using var input = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
            if (input.Length > 1024 * 1024) return false;
            var saved = JsonSerializer.Deserialize<List<Incident>>(input, Json);
            if (saved is null) return false;
            incidents = Clean(saved);
            return true;
        }
        catch (FileNotFoundException) { return true; }
        catch (DirectoryNotFoundException) { return true; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException or System.Security.SecurityException) { return false; }
    }

    public bool TryWrite(IReadOnlyList<Incident> pending, out List<Incident> merged)
    {
        merged = Clean(pending);
        string? temporary = null;
        try
        {
            using var mutex = new Mutex(false, lockName);
            bool acquired;
            try { acquired = mutex.WaitOne(TimeSpan.FromSeconds(2)); }
            catch (AbandonedMutexException) { acquired = true; }
            if (!acquired) return false;
            try
            {
                if (!TryRead(out var saved)) return false;
                merged = Clean(saved.Concat(pending));
                Directory.CreateDirectory(directory);
                temporary = Path.Combine(directory, "incidents." + Guid.NewGuid().ToString("N") + ".tmp");
                File.WriteAllText(temporary, JsonSerializer.Serialize(merged, Json));
                File.Move(temporary, file, overwrite: true);
                temporary = null;
                return true;
            }
            finally { mutex.ReleaseMutex(); }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.Security.SecurityException) { return false; }
        finally { if (temporary is not null) try { File.Delete(temporary); } catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.Security.SecurityException) { } }
    }

    private static List<Incident> Clean(IEnumerable<Incident> items) => items
        .Where(item => item is not null && item.Time > DateTimeOffset.Now.AddDays(-7))
        .Distinct().OrderByDescending(item => item.Time).Take(200).ToList();
}
