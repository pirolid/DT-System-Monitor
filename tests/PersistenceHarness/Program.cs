using Microsoft.Win32;
using DTNetworkMonitor;

namespace DTNetworkMonitor
{
    public sealed record WindowPosition(int X, int Y);
    public sealed record Preferences(double? PlanDown = 300, double? PlanUp = 50, bool Pinned = true, WindowPosition? Position = null, SpeedResult? LastSpeedTest = null);
    public sealed record Incident(DateTimeOffset Time, string Type, string Message, string? Context);
    public sealed record SpeedResult(double Download, double Upload, double? Idle, double? Loaded, DateTimeOffset Time);
}
internal static class Program
{
    static void Check(bool condition, string name) { if (!condition) throw new Exception("FAILED: " + name); Console.WriteLine("PASS: " + name); }
    static void Main()
    {
        var root=Path.Combine(Path.GetTempPath(), "DTSystemMonitor-Persistence-"+Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        var a=new SettingsStore(root); var b=new SettingsStore(root); var stale=new Preferences();
        Check(a.TryUpdate(stale, x=>x with {PlanDown=300,PlanUp=50},out var first),"save ISP plan");
        Check(b.TryUpdate(stale, x=>x with {Pinned=false},out var merged) && merged.PlanDown==300 && merged.PlanUp==50 && !merged.Pinned,"merge stale instance without losing ISP plan");
        Check(a.TryUpdate(first, x=>x with {Position=new(12,34)},out var positioned) && !positioned.Pinned && positioned.PlanDown==300,"preserve other settings on window move");
        Check(new SettingsStore(root).TryRead(out var reopened) && reopened?.PlanDown==300 && reopened.PlanUp==50 && reopened.Position==new WindowPosition(12,34),"settings survive reopening");
        var settingsPath=Path.Combine(root,"settings.json"); var prior=File.ReadAllText(settingsPath);
        using(var locked=new FileStream(settingsPath,FileMode.Open,FileAccess.Read,FileShare.Read))
            Check(!a.TryUpdate(positioned,x=>x with {PlanDown=999},out _) && File.ReadAllText(settingsPath)==prior,"locked settings fail without claiming success or overwriting");
        File.WriteAllText(settingsPath,"{invalid");
        Check(!a.TryUpdate(positioned,x=>x with {PlanDown=999},out _) && File.ReadAllText(settingsPath)=="{invalid","corrupt settings preserved");
        var now=DateTimeOffset.Now;
        var historyA=new SpeedTestHistory(root,null);var historyB=new SpeedTestHistory(root,null);
        historyA.Record(new(now,"Completed",new(100,20,5,15,now)));
        historyB.Record(new(now.AddSeconds(1),"Failed"));
        var restored=new SpeedTestHistory(root,null);
        Check(restored.Entries.Count==2 && restored.LastSuccessful?.Download==100 && !restored.Page(0).SaveFailed,"speed history merges and survives reopening");
        Check(restored.TogglePinned(now) && new SpeedTestHistory(root,null).Entries.First(e=>e.Time==now).Pinned,"speed result pin persists across reopening");
        Check(new SpeedTestHistory(root,null).TogglePinned(now) && !new SpeedTestHistory(root,null).Entries.First(e=>e.Time==now).Pinned,"speed result unpin persists across reopening");
        var historyPath=Path.Combine(root,"speed-tests.json");File.WriteAllText(historyPath,"{invalid");
        var corruptHistory=new SpeedTestHistory(root,null);corruptHistory.Record(new(now.AddSeconds(2),"Failed"));
        Check(corruptHistory.Page(0).SaveFailed && File.ReadAllText(historyPath)=="{invalid","corrupt speed history preserved and reported");
        var logA=new IncidentStore(root);var logB=new IncidentStore(root);
        Check(logA.TryWrite([new(now,"Marker","one",null)],out _) && logB.TryWrite([new(now.AddSeconds(1),"Marker","two",null)],out var logs) && logs.Count==2,"incident logs merge across instances");
        var logPath=Path.Combine(root,"incidents.json");File.WriteAllText(logPath,"{invalid");
        Check(!logA.TryWrite([new(now.AddSeconds(2),"Marker","three",null)],out _) && File.ReadAllText(logPath)=="{invalid","corrupt incident log preserved");
        string key=@"Software\DTSystemMonitorPersistenceTest\"+Guid.NewGuid().ToString("N");
        try { var startup=new StartupRegistration(@"C:\Example\Monitor.exe",key,"test");startup.SetEnabled(true);Check(startup.IsEnabled(),"startup setting enabled and read");startup.SetEnabled(false);Check(!startup.IsEnabled(),"startup setting disabled and read"); }
        finally { Registry.CurrentUser.DeleteSubKeyTree(key,false); }
        Check(OnlineUpdateChecker.IsNewer("0.2.6-beta","0.2.5-beta"),"update checker detects newer beta patch");
        Check(OnlineUpdateChecker.IsNewer("0.3.0-beta","0.2.9-beta"),"update checker detects newer beta minor");
        Check(OnlineUpdateChecker.IsNewer("0.2.5","0.2.5-beta"),"update checker prefers release over same beta");
        Check(!OnlineUpdateChecker.IsNewer("0.2.5-beta","0.2.5-beta"),"update checker ignores identical version");
        Check(!OnlineUpdateChecker.IsNewer("0.2.4-beta","0.2.5-beta"),"update checker ignores downgrade");
        Check(!OnlineUpdateChecker.IsNewer("invalid","0.2.5-beta"),"update checker rejects invalid version");
        Check(OnlineUpdateChecker.IsAllowedDownloadUri(new("https://dennis-tech.com/software/visual-system-monitor/download.php")),"allow dennis-tech download URL");
        Check(OnlineUpdateChecker.IsAllowedDownloadUri(new("https://github.com/pirolid/DT-System-Monitor/releases/download/v0.2.5-beta/app.zip")),"allow GitHub release URL");
        Check(!OnlineUpdateChecker.IsAllowedDownloadUri(new("http://dennis-tech.com/software/visual-system-monitor/download.php")),"reject insecure HTTP download URL");
        Check(!OnlineUpdateChecker.IsAllowedDownloadUri(new("https://evil.example/visual-system-monitor.zip")),"reject untrusted download host");
        Console.WriteLine("Temporary test data: "+root);
    }
}
