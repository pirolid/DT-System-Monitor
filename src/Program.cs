using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.Reflection;

namespace DTNetworkMonitor;

internal static class Program
{
    internal static string CurrentVersion { get; } = ReadCurrentVersion();
    internal static string DisplayVersion { get; } = ReadDisplayVersion();

    private static string ReadCurrentVersion()
    {
        var assembly = typeof(Program).Assembly;
        var version = assembly.GetName().Version!;
        var information = assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion;
        if (!string.IsNullOrWhiteSpace(information))
        {
            var raw = information.Split('+', 2)[0].Trim();
            if (raw.Length > 0) return raw;
        }
        return version.ToString(3);
    }

    private static string ReadDisplayVersion()
    {
        var assembly = typeof(Program).Assembly;
        var version = assembly.GetName().Version!;
        var information = assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion;
        var release = information?.Split('+', 2)[0].Split('-', 2);
        return $"v{version.ToString(3)}" +
            (release is { Length: 2 } ? " " + CultureInfo.InvariantCulture.TextInfo.ToTitleCase(release[1]) : "");
    }

    [STAThread]
    private static void Main(string[] args)
    {
        ApplicationConfiguration.Initialize();
        bool smokeNative = args.Contains("--smoke-native");
        using var window = new MonitorWindow(args.Contains("--smoke") || smokeNative, smokeNative);
        Application.Run(window);
        if (!window.RestartRequested || Environment.ProcessPath is not { } executable) return;

        var launch = new ProcessStartInfo(executable);
        if (Path.GetFileNameWithoutExtension(executable).Equals("dotnet", StringComparison.OrdinalIgnoreCase))
            launch.ArgumentList.Add(Environment.GetCommandLineArgs()[0]);
        foreach (string argument in args)
            launch.ArgumentList.Add(argument);
        try
        {
            using var restarted = Process.Start(launch);
        }
        catch (Win32Exception)
        {
            MessageBox.Show("System Monitor could not restart. Open it again from your shortcut.", "DT Visual System Monitor",
                MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
    }
}
