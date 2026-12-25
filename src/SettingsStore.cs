using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace DTNetworkMonitor;

// Merge individual changes while holding a named lock so separate app instances
// cannot replace newer settings with an older in-memory snapshot.
internal sealed class SettingsStore
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    private readonly string directory, file, lockName;

    public SettingsStore(string directory)
    {
        this.directory = directory;
        file = Path.Combine(directory, "settings.json");
        lockName = "DTSystemMonitor.Settings." + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(Path.GetFullPath(file).ToUpperInvariant())));
    }

    public bool TryRead(out Preferences? result)
    {
        result = null;
        try
        {
            using var input = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
            result = JsonSerializer.Deserialize<Preferences>(input, Json);
            return result is not null;
        }
        catch (FileNotFoundException) { return true; }
        catch (DirectoryNotFoundException) { return true; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException or System.Security.SecurityException) { return false; }
    }

    public bool TryUpdate(Preferences initial, Func<Preferences, Preferences> change, out Preferences result)
    {
        result = initial;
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
                if (!TryRead(out var existing)) return false;
                var next = change(existing ?? initial);
                Directory.CreateDirectory(directory);
                temporary = Path.Combine(directory, "settings." + Guid.NewGuid().ToString("N") + ".tmp");
                File.WriteAllText(temporary, JsonSerializer.Serialize(next, Json));
                File.Move(temporary, file, overwrite: true);
                temporary = null;
                result = next;
                return true;
            }
            finally { mutex.ReleaseMutex(); }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.Security.SecurityException) { return false; }
        finally
        {
            if (temporary is not null) try { File.Delete(temporary); } catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.Security.SecurityException) { }
        }
    }
}
