using Microsoft.Win32;

namespace DTNetworkMonitor;

internal sealed class StartupRegistration
{
    internal const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    internal const string ValueName = "DT Visual System Monitor";
    private readonly string keyPath;
    private readonly string valueName;
    private readonly string executable;

    internal StartupRegistration(string executable, string keyPath = RunKey, string valueName = ValueName)
    {
        this.executable = executable;
        this.keyPath = keyPath;
        this.valueName = valueName;
    }

    internal bool IsEnabled()
    {
        using var key = Registry.CurrentUser.OpenSubKey(keyPath);
        return string.Equals(key?.GetValue(valueName) as string, Command, StringComparison.OrdinalIgnoreCase);
    }

    internal void SetEnabled(bool enabled)
    {
        using var key = Registry.CurrentUser.CreateSubKey(keyPath, writable: true)
            ?? throw new IOException("Could not open Windows startup settings.");
        if (enabled) key.SetValue(valueName, Command, RegistryValueKind.String);
        else if (IsEnabled()) key.DeleteValue(valueName, throwOnMissingValue: false);
    }

    private string Command => "\"" + executable + "\"";
}
