using System.Diagnostics;
using System.Globalization;
using System.Net.Http;
using System.Runtime.InteropServices;
using System.Text.Json;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.WinForms;

namespace DTNetworkMonitor;

public sealed record WindowPosition(int X, int Y);
public sealed record Preferences(double? PlanDown = 300, double? PlanUp = 50, bool Pinned = true,
    WindowPosition? Position = null, SpeedResult? LastSpeedTest = null);
public sealed record Incident(DateTimeOffset Time, string Type, string Message, string? Context);
public sealed record LatencyPoint(DateTimeOffset Time, double? Router, double? Internet);

internal sealed class MonitorWindow : Form
{
    internal const int HudWidth = 405;
    internal const int CompactHeight = 253;
    internal const int SpeedTestRowHeight = 20;
    private const int SamplesPerSecond = 4;
    private const int InitialExpandedHeight = 420;
    private const int GwlExStyle = -20, WsExTopmost = 0x00000008;
    private const uint GwHwndPrev = 3, GaRootOwner = 3;
    private const uint SwpNoSize = 0x0001, SwpNoMove = 0x0002, SwpNoActivate = 0x0010;
    private static readonly nint HwndTopmost = -1, HwndNotTopmost = -2;

    private const string Home = "https://dtmonitor.local/index.html";
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    private readonly string dataPath;
    private readonly SettingsStore settingsStore;
    private readonly IncidentStore incidentStore;
    private readonly bool smoke;
    private readonly bool smokeNative;
    private readonly WebView2 view = new() { Dock = DockStyle.Fill, DefaultBackgroundColor = Color.FromArgb(15, 30, 41) };
    private readonly Label loading = new() { Dock = DockStyle.Fill, Text = "Starting System Monitor…", TextAlign = ContentAlignment.MiddleCenter, ForeColor = Color.FromArgb(173, 197, 211), BackColor = Color.FromArgb(15, 30, 41), Font = new Font("Segoe UI", 10F) };
    private readonly System.Windows.Forms.Timer positionTimer = new() { Interval = 750 };
    private readonly CancellationTokenSource lifetime = new();
    private readonly NetworkMonitor monitor = new();
    private readonly SystemMetrics system;
    private readonly List<Incident> incidents = new();
    private readonly List<LatencyPoint> timeline = new();
    private Preferences settings = new();
    private Reading reading = new(null, null, null);
    private Checks? probes;
    private string? lastAdapter;
    private bool hasSample;
    private int misses;
    private int successes;
    private DateTimeOffset? interruption;
    private string? warning;
    private string? settingsError;
    private string? incidentError;
    private string? planNotice;
    private long? planRequestId;
    private bool checking;
    private bool testing;
    private SpeedTestProgress speedPreview;
    private bool ready;
    private string? dns;
    private bool diagnosticsRunning;
    private string? externalIp;
    private bool fetchingExternalIp;
    private SpeedResult? speed;
    private readonly SpeedTestHistory speedTests;
    private int speedHistoryIndex;
    private NativeHud? fallback;
    private string? speedError;
    private string? browserFailure;
    private bool sampling;
    private long gpuSamplesBeforeReset;
    private bool expanded;
    private int expandedHeight = InitialExpandedHeight;
    private int compactHeight = CompactHeight;
    private readonly StartupRegistration? startup;
    private bool startWithWindows;
    private readonly System.Windows.Forms.Timer updateTimer = new() { Interval = 6 * 60 * 60 * 1000 };
    private OnlineUpdateInfo? availableUpdate;
    private bool checkingUpdate;
    private bool downloadingUpdate;
    private int? downloadProgress;
    private string? updateStatus;
    private string? downloadedUpdatePath;

    public bool RestartRequested { get; private set; }

    public MonitorWindow(bool smoke, bool smokeNative)
    {
        this.smoke = smoke;
        system = new SystemMetrics(smokeNative);
        this.smokeNative = smokeNative;
        if (!smoke && Environment.ProcessPath is { } executable)
        {
            startup = new StartupRegistration(executable);
            try { startWithWindows = startup.IsEnabled(); }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or System.Security.SecurityException)
            { startup = null; }
        }
        dataPath = smoke ? Path.Combine(Path.GetTempPath(), "DTMonitorSmokeData") :
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "DT Visual System Monitor");
        settingsStore = new SettingsStore(dataPath);
        incidentStore = new IncidentStore(dataPath);
        LoadData();
        speedTests = new SpeedTestHistory(dataPath, settings.LastSpeedTest);
        speed = speedTests.LastSuccessful;
        Text = $"DT Visual System Monitor {Program.DisplayVersion}";
        if (Environment.ProcessPath is { } executablePath)
        {
            try { Icon = Icon.ExtractAssociatedIcon(executablePath); }
            catch (Exception error) when (error is IOException or ArgumentException or System.ComponentModel.Win32Exception) { }
        }
        FormBorderStyle = FormBorderStyle.None;
        ClientSize = new Size(HudWidth, CompactHeight);
        StartPosition = FormStartPosition.Manual;
        TopMost = settings.Pinned;
        BackColor = Color.FromArgb(15, 30, 41);
        if (settings.Position is { } saved)
        {
            var point = new Point(saved.X, saved.Y);
            Location = FitPosition(point, Size, Screen.FromPoint(point).WorkingArea);
        }
        else
        {
            var area = Screen.PrimaryScreen?.WorkingArea ?? SystemInformation.WorkingArea;
            Location = FitPosition(new Point(area.Right - Width - 18, area.Top + 18), Size, area);
        }
        Controls.Add(view);
        view.Visible = false;
        Controls.Add(loading);
        loading.BringToFront();
        positionTimer.Tick += (_, _) => { positionTimer.Stop(); SavePosition(); };
        updateTimer.Tick += async (_, _) => await CheckForUpdateAsync(manual: false);
        LocationChanged += (_, _) => { if (!IsDisposed && WindowState == FormWindowState.Normal) { positionTimer.Stop(); positionTimer.Start(); } };
        Shown += async (_, _) =>
        {
            if (smoke && Environment.GetEnvironmentVariable("DT_SYSTEM_TEST_POSITION") == "1")
                Location = FitPosition(new Point(120, 120), Size, Screen.FromPoint(new Point(120, 120)).WorkingArea);
            ApplyPin(settings.Pinned);
            await StartAsync();
            if (!smoke && !smokeNative)
            {
                updateTimer.Start();
                _ = CheckForUpdateAfterDelayAsync();
            }
        };
        FormClosed += (_, _) => { positionTimer.Dispose(); updateTimer.Dispose(); lifetime.Cancel(); system.Dispose(); };
    }

    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        base.OnFormClosing(e);
        if (e.Cancel)
        {
            RestartRequested = false;
            return;
        }
        if (testing) RecordSpeedTest(new(DateTimeOffset.Now, "Cancelled"));
        positionTimer.Stop();
        SavePosition();
    }

    private void SavePosition()
    {
        var point = WindowState == FormWindowState.Normal ? Location : RestoreBounds.Location;
        UpdateSettings(current => current with { Position = new WindowPosition(point.X, point.Y) });
    }

    private bool IsPinned => IsHandleCreated && HasTopmostStyle(Handle);

    private static bool HasTopmostStyle(nint hwnd) =>
        (GetWindowLong(hwnd, GwlExStyle) & WsExTopmost) != 0;

    private bool ApplyPin(bool pinned)
    {
        TopMost = pinned;
        if (!IsHandleCreated) return false;
        SetWindowPos(Handle, pinned ? HwndTopmost : HwndNotTopmost, 0, 0, 0, 0,
            SwpNoSize | SwpNoMove | SwpNoActivate);
        return IsPinned == pinned;
    }

    protected override void OnDeactivate(EventArgs e)
    {
        base.OnDeactivate(e);
        if (settings.Pinned && IsHandleCreated && !Disposing && !IsDisposed)
            BeginInvoke(EnsurePinned);
    }

    private void EnsurePinned()
    {
        if (!settings.Pinned || !IsHandleCreated || Disposing || IsDisposed ||
            WindowState == FormWindowState.Minimized) return;
        if (!IsPinned)
        {
            ApplyPin(true);
            return;
        }

        // A foreground window can move above us within the topmost band.
        RestorePinnedOrder(GetForegroundWindow());
    }

    private void RestorePinnedOrder(nint foreground)
    {
        if (foreground == 0 || foreground == Handle || !HasTopmostStyle(foreground) ||
            GetAncestor(foreground, GaRootOwner) == Handle) return;
        for (nint above = GetWindow(foreground, GwHwndPrev); above != 0; above = GetWindow(above, GwHwndPrev))
            if (above == Handle) return;

        SetWindowPos(Handle, HwndTopmost, 0, 0, 0, 0, SwpNoSize | SwpNoMove | SwpNoActivate);
    }

    private async Task StartAsync()
    {
        if (smokeNative)
        {
            UseFallback("Native layout smoke test");
            return;
        }
        try
        {
            Directory.CreateDirectory(dataPath);
            var environment = await CoreWebView2Environment.CreateAsync(userDataFolder: Path.Combine(dataPath, "WebView2")).WaitAsync(TimeSpan.FromSeconds(8), lifetime.Token);
            await view.EnsureCoreWebView2Async(environment).WaitAsync(TimeSpan.FromSeconds(8), lifetime.Token);
            var web = view.CoreWebView2;
            web.Settings.AreDefaultContextMenusEnabled = false;
            web.Settings.AreDevToolsEnabled = false;
            web.Settings.IsZoomControlEnabled = false;
            web.SetVirtualHostNameToFolderMapping("dtmonitor.local",
                Path.Combine(AppContext.BaseDirectory, "ui"), CoreWebView2HostResourceAccessKind.Deny);
            web.NavigationStarting += (_, e) => e.Cancel = e.Uri != Home;
            web.NewWindowRequested += (_, e) => e.Handled = true;
            web.WebMessageReceived += OnMessage;
            web.ProcessFailed += (_, e) =>
            {
                if (e.ProcessFailedKind is CoreWebView2ProcessFailedKind.BrowserProcessExited or
                    CoreWebView2ProcessFailedKind.RenderProcessExited)
                    BeginInvoke(() => UseFallback(e.ProcessFailedKind + ": " + e.Reason));
            };
            view.Source = new Uri(Home);
            StartSampling();
        }
        catch (Exception error)
        {
            UseFallback(error.Message);
        }
    }

    private void StartSampling()
    {
        if (sampling) return;
        sampling = true;
        _ = SampleLoop();
    }

    private void UseFallback(string cause)
    {
        if (IsDisposed || fallback is not null) return;
        browserFailure = cause;
        view.Hide();
        loading.Hide();
        fallback = new NativeHud((action, values) =>
        {
            var payload = JsonSerializer.SerializeToElement(values ?? new { }, Json);
            _ = HandleAction(action, payload);
        });
        Controls.Add(fallback);
        fallback.BringToFront();
        ResizeHud(false);
        ready = true;
        SendState();
        StartSampling();
    }

    private async Task SampleLoop()
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(1d / SamplesPerSecond));
        int count = 0;
        try
        {
            do
            {
                var sample = await Task.Run(monitor.Read, lifetime.Token);
                if (IsDisposed) return;
                if (!hasSample || sample.Adapter?.Id != lastAdapter)
                {
                    if (hasSample)
                        Log("Adapter", sample.Adapter is null ? "Active adapter disconnected" : "Active adapter changed",
                            sample.Adapter?.Type);
                    lastAdapter = sample.Adapter?.Id;
                    probes = null;
                    externalIp = null;
                    timeline.Clear();
                    misses = 0;
                    successes = 0;
                    interruption = null;
                    warning = null;
                    if (sample.Adapter is not null) _ = RefreshExternalIpAsync();
                }
                hasSample = true;
                reading = sample;
                if (count % (2 * SamplesPerSecond) == 0) RefreshPlanFromDisk();
                SendState();
                if (smoke && Environment.GetEnvironmentVariable("DT_SYSTEM_TEST_RECOVERY") == "1" && count == 16)
                { gpuSamplesBeforeReset = system.GpuSamplesForTest; system.StopForTest(); }
                if (count++ % (2 * SamplesPerSecond) == 0) _ = ProbeConnection();
                if (smoke && count == (Environment.GetEnvironmentVariable("DT_SYSTEM_TEST_RECOVERY") == "1" ? 30 : 15) * SamplesPerSecond + 1)
                {
                    try
                    {
                        string report = fallback is null && view.CoreWebView2 is { } web ? await web.ExecuteScriptAsync("window.hudSmoke?.()") : "null";
                        using var parsed = JsonDocument.Parse(report);
                        if (fallback is null && view.CoreWebView2 is { } capture)
                        {
                            await using var image = File.Create(Path.Combine(Path.GetTempPath(), "DT-System-Monitor-Compact.png"));
                            await capture.CapturePreviewAsync(CoreWebView2CapturePreviewImageFormat.Png, image);
                        }
                        await HandleAction("mark", JsonSerializer.SerializeToElement(new { }));
                        if (Environment.GetEnvironmentVariable("DT_SYSTEM_TEST_SPEED") == "1")
                            await RunSpeedTest();
                        string? panels = null;
                        string? drivePaging = null;
                        object? settingsTest = null;
                        if (fallback is null && view.CoreWebView2 is { } check)
                        {
                            string? testMode = Environment.GetEnvironmentVariable("DT_SYSTEM_TEST_SETTINGS");
                            if (testMode is "save" or "read" or "blocked" or "external")
                            {
                                await check.ExecuteScriptAsync("(()=>{if(document.getElementById('details').hidden)document.getElementById('expand').click();document.querySelector('[data-tab=settings]').click();})()");
                                FileStream? locked = null;
                                try
                                {
                                    if (testMode == "blocked") locked = new FileStream(Path.Combine(dataPath, "settings.json"), FileMode.Open, FileAccess.Read, FileShare.Read);
                                    if (testMode == "external")
                                    {
                                        await check.ExecuteScriptAsync("(()=>{const e=document.getElementById('plan-down');e.value='777.7';e.dispatchEvent(new Event('input',{bubbles:true}))})()");
                                        var other = new SettingsStore(dataPath);
                                        if (!other.TryUpdate(new Preferences(), x => x with { PlanDown=650, PlanUp=40 }, out _)) throw new IOException("Could not set external test preferences.");
                                        RefreshPlanFromDisk();
                                        SendState();
                                        await Task.Delay(1200);
                                    }
                                    else if (testMode != "read")
                                    {
                                        string values = testMode == "save" ? "['920.5','73.2']" : "['111.1','22.2']";
                                        await check.ExecuteScriptAsync("(()=>{const v=" + values + ";['plan-down','plan-up'].forEach((id,i)=>{const e=document.getElementById(id);e.value=v[i];e.dispatchEvent(new Event('input',{bubbles:true}))});document.getElementById('plan-form').requestSubmit();})()");
                                        await Task.Delay(1200);
                                    }
                                    string form = await check.ExecuteScriptAsync("(()=>({down:document.getElementById('plan-down').value,up:document.getElementById('plan-up').value,notice:document.getElementById('plan-save-status').textContent,noticeVisible:!document.getElementById('plan-save-status').hidden}))()");
                                    using var formData = JsonDocument.Parse(form);
                                    settingsStore.TryRead(out var savedPreferences);
                                    settingsTest = new { mode = testMode, form = formData.RootElement.Clone(), current = settings, saved = savedPreferences };
                                }
                                finally { locked?.Dispose(); }
                            }
                            drivePaging = await check.ExecuteScriptAsync("(()=>{const next=document.getElementById('drive-next');if(next.hidden)return 'single page';const before=document.getElementById('drive-page').textContent;next.click();const after=document.getElementById('drive-page').textContent;return before+' -> '+after})()");
                            panels = await check.ExecuteScriptAsync("(()=>{if(document.getElementById('details').hidden)document.getElementById('expand').click();const ids=['settings','speedtest'];return JSON.stringify(ids.map(id=>{document.querySelector(`[data-tab=\"${id}\"]`).click();return !document.getElementById(id).hidden}));})()");
                        }
                        if (fallback is not null)
                        {
                            using var bitmap = new Bitmap(fallback.Width, fallback.Height);
                            fallback.DrawToBitmap(bitmap, fallback.ClientRectangle);
                            if (bitmap.GetPixel(14, 83).ToArgb() != Color.FromArgb(9, 15, 21).ToArgb())
                                throw new InvalidOperationException("Native gauge background did not render.");
                            bitmap.Save(Path.Combine(Path.GetTempPath(), "DT-Network-Monitor-Hud-Test.png"));
                            fallback.CheckLayout(() => ResizeHud(true));
                            using var expandedBitmap = new Bitmap(fallback.Width, fallback.Height);
                            fallback.DrawToBitmap(expandedBitmap, fallback.ClientRectangle);
                            expandedBitmap.Save(Path.Combine(Path.GetTempPath(), "DT-Network-Monitor-Wide-Test.png"));
                            ResizeHud(false);
                        }
                        CompleteSmoke(new { status = ready ? "ready" : "ui not ready", version = Program.DisplayVersion, samples = count,
                            adapterDetected = reading.Adapter is not null, rateMeasured = reading.Download?.Current is not null,
                            pinned = settings.Pinned, windowsTopmost = IsPinned, probeComplete = probes is not null, markerRecorded = incidents.Any(x => x.Type == "Marker"), gpuSamplesBeforeReset, savedPosition = settings.Position, currentPosition = new WindowPosition(Location.X, Location.Y), speedHistoryCount = speedTests.Entries.Count, speedTestStatus = speedTests.Entries.FirstOrDefault()?.Status, settingsTest, drivePaging, panels, browserFailure, nativeFallback = fallback is not null, ui = parsed.RootElement.Clone() });
                    }
                    catch (Exception error) { CompleteSmoke(new { status = "error", detail = error.ToString() }); }
                    return;
                }
            } while (await timer.WaitForNextTickAsync(lifetime.Token));
        }
        catch (OperationCanceledException) when (lifetime.IsCancellationRequested) { }
    }

    private async Task ProbeConnection()
    {
        if (checking || IsDisposed) return;
        checking = true;
        var adapter = reading.Adapter;
        try
        {
            var next = await NetworkMonitor.CheckAsync(adapter, lifetime.Token);
            if (IsDisposed || adapter?.Id != reading.Adapter?.Id) return;
            probes = next;
            var now = DateTimeOffset.Now;
            timeline.RemoveAll(item => item.Time < now.AddSeconds(-60));
            timeline.Add(new(now, next.Gateway.Ms, next.A.Ms ?? next.B.Ms));
            if (adapter is null)
            {
                SendState();
                return;
            }
            if (next.A.Ms is null && next.B.Ms is null)
            {
                successes = 0;
                if (++misses == 3)
                {
                    interruption = DateTimeOffset.Now;
                    warning = next.Gateway.Ms is not null ? "Router reachable · internet checks failing" :
                        "Internet checks failing · router response unavailable";
                    Log("Warning", warning, ProbeContext());
                }
            }
            else
            {
                misses = 0;
                if (warning is not null && ++successes >= 2)
                {
                    var duration = DateTimeOffset.Now - interruption;
                    Log("Recovery", "Internet check recovered",
                        duration is { } elapsed ? $"{elapsed.TotalSeconds:F0} seconds after warning" : null);
                    warning = null;
                    interruption = null;
                    successes = 0;
                }
            }
            SendState();
        }
        catch (OperationCanceledException) when (lifetime.IsCancellationRequested) { }
        finally { checking = false; }
    }

    private async void OnMessage(object? sender, CoreWebView2WebMessageReceivedEventArgs e)
    {
        if (e.Source != Home || IsDisposed) return;
        using var message = JsonDocument.Parse(e.WebMessageAsJson);
        var payload = message.RootElement;
        if (payload.ValueKind != JsonValueKind.Object || !payload.TryGetProperty("action", out var action) ||
            action.ValueKind != JsonValueKind.String) return;
        await HandleAction(action.GetString(), payload);
    }

    private async Task HandleAction(string? action, JsonElement payload)
    {
        switch (action)
        {
            case "ready":
                ready = true;
                loading.Hide();
                view.Show();
                view.BringToFront();
                ResizeHud(expanded);
                SendState();
                break;
            case "pin":
                bool previousPin = IsPinned;
                bool pinRequested = !IsPinned;
                if (ApplyPin(pinRequested))
                {
                    if (!UpdateSettings(current => current with { Pinned = pinRequested })) ApplyPin(previousPin);
                }
                SendState();
                break;
            case "fit":
                if (!expanded) break;
                if (fallback is not null)
                    ResizeHud(true);
                else if (payload.TryGetProperty("height", out var height) && height.ValueKind == JsonValueKind.Number && height.TryGetInt32(out int pixels) &&
                    pixels is > 0 and <= 10_000 && Math.Max(pixels, CompactHeight) != expandedHeight)
                {
                    expandedHeight = Math.Max(pixels, CompactHeight);
                    ResizeHud(true);
                }
                break;
            case "expand":
                ResizeHud(payload.TryGetProperty("open", out var open) && open.ValueKind == JsonValueKind.True);
                break;
            case "drag":
                if ((Control.MouseButtons & MouseButtons.Left) != 0)
                {
                    ReleaseCapture();
                    SendMessage(Handle, 0x00A1, (nint)2, 0);
                }
                break;
            case "restart":
                RestartRequested = true;
                Close();
                break;
            case "close":
                Close();
                break;
            case "mark":
                Log("Marker", "Playback buffering marked", ProbeContext());
                SendState();
                break;
            case "preferences":
            {
                planRequestId = payload.TryGetProperty("requestId", out var requestId) && requestId.ValueKind == JsonValueKind.Number && requestId.TryGetInt64(out var id) ? id : null;
                if (!TryReadPlan(payload, "down", out var down) || !TryReadPlan(payload, "up", out var up))
                {
                    planNotice = "Enter speeds from 0.1 to 1,000,000 Mbps, or leave a field blank.";
                    SendState();
                    break;
                }
                planNotice = UpdateSettings(current => current with { PlanDown = down, PlanUp = up })
                    ? "Plan speeds saved."
                    : "Plan speeds could not be saved. Check access to the settings folder.";
                SendState();
                break;
            }
            case "clear-plan-notice":
                if (planNotice is not null) { planNotice = null; planRequestId = null; SendState(); }
                break;
            case "startup":
            {
                if (startup is null || !payload.TryGetProperty("enabled", out var enabled) ||
                    enabled.ValueKind is not (JsonValueKind.True or JsonValueKind.False)) break;
                try
                {
                    startup.SetEnabled(enabled.GetBoolean());
                    startWithWindows = startup.IsEnabled();
                }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException or System.Security.SecurityException)
                {
                    MessageBox.Show("Windows startup could not be updated. Please try again.", "Network Monitor", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                }
                SendState();
                break;
            }
            case "diagnostics":
                if (diagnosticsRunning) break;
                diagnosticsRunning = true;
                SendState();
                _ = RefreshExternalIpAsync();
                try
                {
                    var probeTask = ProbeConnection();
                    dns = await NetworkMonitor.DnsAsync(lifetime.Token);
                    await probeTask;
                    SendState();
                }
                catch (OperationCanceledException) when (lifetime.IsCancellationRequested) { }
                finally { diagnosticsRunning = false; SendState(); }
                break;
            case "speed":
                await RunSpeedTest();
                break;
            case "pin-speed":
                if (payload.TryGetProperty("time", out var timeProp) && timeProp.ValueKind == JsonValueKind.String &&
                    DateTimeOffset.TryParse(timeProp.GetString(), CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var speedTime))
                {
                    speedTests.TogglePinned(speedTime);
                    SendState();
                }
                break;
            case "speed-history":
                if (payload.TryGetProperty("offset", out var offset) && offset.ValueKind == JsonValueKind.Number &&
                    offset.TryGetInt32(out int delta) && delta is -1 or 1)
                {
                    speedHistoryIndex = speedTests.Page(speedHistoryIndex + delta).Index;
                    SendState();
                }
                break;
            case "export-speed":
                ExportSpeedTests();
                break;
            case "export":
                Export();
                break;
            case "check-update":
                await CheckForUpdateAsync(manual: true);
                break;
            case "download-update":
                await DownloadUpdateAsync();
                break;
            case "open-update-page":
                OpenExternalUrl(availableUpdate?.ReleaseUrl ?? OnlineUpdateChecker.DownloadPageUrl);
                break;
        }
    }

    private async Task CheckForUpdateAfterDelayAsync()
    {
        try
        {
            await Task.Delay(TimeSpan.FromSeconds(5), lifetime.Token);
            if (!IsDisposed) await CheckForUpdateAsync(manual: false);
        }
        catch (OperationCanceledException) when (lifetime.IsCancellationRequested) { }
    }

    private async Task CheckForUpdateAsync(bool manual)
    {
        if (checkingUpdate || downloadingUpdate || IsDisposed) return;
        checkingUpdate = true;
        if (manual) updateStatus = "Checking…";
        SendState();
        try
        {
            var latest = await OnlineUpdateChecker.CheckAsync(Program.CurrentVersion, lifetime.Token);
            if (IsDisposed) return;
            availableUpdate = latest;
            if (latest is not null)
            {
                downloadedUpdatePath = null;
                downloadProgress = null;
                updateStatus = $"Update v{latest.Version} available.";
            }
            else if (manual)
            {
                updateStatus = $"Up to date ({Program.DisplayVersion}).";
            }
        }
        catch (OperationCanceledException) when (lifetime.IsCancellationRequested) { }
        catch (Exception error) when (error is HttpRequestException or TaskCanceledException or JsonException or InvalidOperationException)
        {
            if (manual) updateStatus = "Update check unavailable.";
        }
        finally
        {
            checkingUpdate = false;
            SendState();
        }
    }

    private async Task DownloadUpdateAsync()
    {
        if (downloadingUpdate || availableUpdate is null || IsDisposed) return;
        downloadingUpdate = true;
        downloadProgress = 0;
        updateStatus = $"Downloading v{availableUpdate.Version}… 0%";
        SendState();

        var target = availableUpdate;
        var downloads = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads");
        var progress = new Progress<int>(percent =>
        {
            if (IsDisposed || !downloadingUpdate) return;
            downloadProgress = percent;
            updateStatus = $"Downloading v{target.Version}… {percent}%";
            SendState();
        });

        try
        {
            string savedPath = await OnlineUpdateChecker.DownloadAsync(target, downloads, progress, lifetime.Token);
            if (IsDisposed) return;
            downloadedUpdatePath = savedPath;
            downloadProgress = 100;
            updateStatus = $"Downloaded {Path.GetFileName(savedPath)}.";
            try
            {
                Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{savedPath}\"") { UseShellExecute = true });
            }
            catch (Exception error) when (error is System.ComponentModel.Win32Exception or InvalidOperationException) { }
        }
        catch (OperationCanceledException) when (lifetime.IsCancellationRequested) { }
        catch (Exception error) when (error is HttpRequestException or IOException or InvalidDataException or InvalidOperationException or TaskCanceledException)
        {
            downloadProgress = null;
            updateStatus = $"Download failed: {error.Message}";
        }
        finally
        {
            downloadingUpdate = false;
            SendState();
        }
    }

    private static void OpenExternalUrl(string url)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) || !OnlineUpdateChecker.IsAllowedDownloadUri(uri)) return;
        try { Process.Start(new ProcessStartInfo(uri.AbsoluteUri) { UseShellExecute = true }); }
        catch (Exception error) when (error is System.ComponentModel.Win32Exception or InvalidOperationException) { }
    }

    private async Task RunSpeedTest()
    {
        if (testing) return;
        testing = true;
        speedPreview = default;
        speedError = null;
        SendState();
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);
        timeout.CancelAfter(TimeSpan.FromSeconds(45));
        bool finished = false;
        var progress = new Progress<SpeedTestProgress>(sample =>
        {
            if (finished || IsDisposed || timeout.IsCancellationRequested) return;
            speedPreview = sample;
            SendState();
        });
        try
        {
            var result = await Task.Run(() => SpeedCheck.RunAsync(progress, timeout.Token), timeout.Token);
            if (result.Download <= 0 || result.Upload <= 0)
                throw new IOException("The test returned no measurable traffic.");
            RecordSpeedTest(new(result.Time, "Completed", result));
        }
        catch (OperationCanceledException) when (lifetime.IsCancellationRequested) { }
        catch (Exception error) when (error is HttpRequestException or IOException or OperationCanceledException)
        {
            string status = error is OperationCanceledException ? "Timed out" : "Failed";
            speedError = status == "Timed out" ? "Speed test timed out. Try again." : "Speed test failed. Try again.";
            RecordSpeedTest(new(DateTimeOffset.Now, status));
        }
        finally
        {
            finished = true;
            testing = false;
            SendState();
        }
    }

    private void RecordSpeedTest(SpeedTestEntry entry)
    {
        speedTests.Record(entry);
        speed = speedTests.LastSuccessful;
        speedHistoryIndex = 0;
    }

    private void ResizeHud(bool expanded)
    {
        var area = Screen.FromControl(this).WorkingArea;
        this.expanded = expanded;
        int width = HudWidth;
        int height = expanded ? (fallback?.FitExpandedHeight() ?? Math.Max(expandedHeight, compactHeight)) : compactHeight;
        if (fallback is null && ready)
        {
            double dpi = DeviceDpi / 96d;
            double fit = Math.Min(dpi, Math.Min(area.Width / (double)width, area.Height / (double)height));
            view.ZoomFactor = fit / dpi;
            width = (int)Math.Ceiling(width * fit);
            height = (int)Math.Ceiling(height * fit);
        }
        if (ClientSize != new Size(width, height)) ClientSize = new Size(width, height);
        Location = FitPosition(Location, Size, area);
    }

    private static Point FitPosition(Point location, Size size, Rectangle area) => new(
        Math.Clamp(location.X, area.Left, Math.Max(area.Left, area.Right - size.Width)),
        Math.Clamp(location.Y, area.Top, Math.Max(area.Top, area.Bottom - size.Height)));

    private static bool TryReadPlan(JsonElement payload, string key, out double? value)
    {
        value = null;
        if (!payload.TryGetProperty(key, out var node)) return false;
        if (node.ValueKind == JsonValueKind.Null) return true;
        if (node.ValueKind != JsonValueKind.Number || !node.TryGetDouble(out var number) ||
            !double.IsFinite(number) || number is < .1 or > 1_000_000) return false;
        value = number;
        return true;
    }

    private string ProbeContext()
    {
        static string Show(Probe? value) =>
            value?.Ms is { } ms ? ms.ToString("F1", CultureInfo.InvariantCulture) + " ms" : value?.Status ?? "Pending";
        return $"Router {Show(probes?.Gateway)} | Cloudflare {Show(probes?.A)} | Google {Show(probes?.B)}";
    }

    private async Task RefreshExternalIpAsync()
    {
        if (smoke || smokeNative || fetchingExternalIp || IsDisposed) return;
        fetchingExternalIp = true;
        try
        {
            string? ip = await NetworkMonitor.ExternalIpAsync(lifetime.Token);
            if (IsDisposed) return;
            externalIp = ip;
            SendState();
        }
        catch (OperationCanceledException) when (lifetime.IsCancellationRequested) { }
        finally { fetchingExternalIp = false; }
    }

    private void SendState()
    {
        if (!ready || IsDisposed) return;
        EnsurePinned();
        var down = GaugeColumn.Create(settings.PlanDown, testing ? speedPreview.Download : speed?.Download, reading.Download);
        var up = GaugeColumn.Create(settings.PlanUp, testing ? speedPreview.Upload : speed?.Upload, reading.Upload);
        int height = CompactHeight + SpeedTestRowHeight * ((down.ShowSpeedTest ? 1 : 0) + (up.ShowSpeedTest ? 1 : 0));
        bool changedHeight = height != compactHeight;
        compactHeight = height;
        var speedHistory = speedTests.Page(speedHistoryIndex);
        var visibleSettings = settings with { Pinned = IsPinned };
        if (fallback is not null)
        {
            fallback.UpdateState(reading, probes, visibleSettings, warning ?? settingsError ?? incidentError, hasSample, dns, speed, speedError, testing,
                down, up, incidents, timeline, speedHistory, startWithWindows, startup is not null, planNotice);
            if (expanded || changedHeight) ResizeHud(expanded);
            return;
        }
        if (view.CoreWebView2 is not { } web) return;
        if (changedHeight) ResizeHud(expanded);
        var speedEntries = speedTests.Entries.Where(entry => entry.Result is not null).ToArray();
        var update = new
        {
            availableVersion = availableUpdate?.Version,
            checking = checkingUpdate,
            downloading = downloadingUpdate,
            progress = downloadProgress,
            status = updateStatus,
            downloaded = downloadedUpdatePath is not null
        };
        web.PostWebMessageAsJson(JsonSerializer.Serialize(new
        {
            version = Program.DisplayVersion, system = system.Read(), reading, probes, settings = visibleSettings, warning = warning ?? settingsError ?? incidentError, planNotice, planRequestId, hasSample, dns, diagnosticsRunning, externalIp, speed, speedError, testing, down, up, incidents, timeline, speedHistory, speedEntries, speedSaveFailed = speedTests.SaveFailed, startWithWindows, startupAvailable = startup is not null, update
        }, Json));
    }

    private void Log(string type, string message, string? context)
    {
        incidents.Insert(0, new(DateTimeOffset.Now, type, message, context));
        incidents.RemoveAll(item => item.Time < DateTimeOffset.Now.AddDays(-7));
        if (incidents.Count > 200) incidents.RemoveRange(200, incidents.Count - 200);
        if (incidentStore.TryWrite(incidents, out var merged))
        {
            incidents.Clear();
            incidents.AddRange(merged);
            incidentError = null;
        }
        else incidentError = "Incident log could not be read or saved.";
    }

    private void LoadData()
    {
        if (settingsStore.TryRead(out var saved))
        {
            settings = saved is null
                ? new Preferences()
                : saved.PlanDown is null && saved.PlanUp is null
                    ? saved with { PlanDown = 300, PlanUp = 50 }
                    : saved;
        }
        else settingsError = "Settings could not be read. Check the settings file and folder access.";
        if (incidentStore.TryRead(out var journal)) incidents.AddRange(journal);
        else incidentError = "Incident log could not be read or saved.";
    }

    private bool UpdateSettings(Func<Preferences, Preferences> change)
    {
        if (!settingsStore.TryUpdate(settings, change, out var saved))
        {
            settingsError = "Settings could not be saved. Check the settings file and folder access.";
            return false;
        }
        settings = saved;
        settingsError = null;
        return true;
    }

    private void RefreshPlanFromDisk()
    {
        if (!settingsStore.TryRead(out var saved))
        {
            settingsError ??= "Settings could not be read. Check the settings file and folder access.";
            return;
        }
        if (settingsError == "Settings could not be read. Check the settings file and folder access.") settingsError = null;
        if (saved is not null)
            settings = settings with { PlanDown = saved.PlanDown, PlanUp = saved.PlanUp };
    }

    private void Export() => ExportCsv("DT-Network-Incidents.csv", "Time,Type,Message,Context",
        incidents.Select(item => string.Join(",", Csv(item.Time.ToString("O")), Csv(item.Type),
            Csv(item.Message), Csv(item.Context ?? ""))));

    private void ExportSpeedTests()
    {
        static string Metric(double? value) => value?.ToString("R", CultureInfo.InvariantCulture) ?? "";
        ExportCsv("DT-Network-Speed-Tests.csv", "Time,Status,Download Mbps,Upload Mbps,Idle ms,Loaded ms",
            speedTests.Entries.Select(entry => string.Join(",", Csv(entry.Time.ToString("O")), Csv(entry.Status),
                Metric(entry.Result?.Download), Metric(entry.Result?.Upload), Metric(entry.Result?.Idle),
                Metric(entry.Result?.Loaded))));
    }

    private static string Csv(string text) => "\"" + text.Replace("\"", "\"\"") + "\"";

    private void ExportCsv(string fileName, string header, IEnumerable<string> rows)
    {
        using var dialog = new SaveFileDialog { Filter = "CSV (*.csv)|*.csv", FileName = fileName };
        if (dialog.ShowDialog(this) != DialogResult.OK) return;
        try { File.WriteAllLines(dialog.FileName, new[] { header }.Concat(rows)); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        { MessageBox.Show(this, "The log could not be exported.\n" + error.Message, Text); }
    }

    private void CompleteSmoke(object result)
    {
        File.WriteAllText(Path.Combine(Path.GetTempPath(), "DT-Network-Monitor-Smoke.json"), JsonSerializer.Serialize(result, Json));
        Close();
    }

    [DllImport("user32.dll")]
    private static extern nint GetForegroundWindow();

    [DllImport("user32.dll")]
    private static extern nint GetAncestor(nint hwnd, uint flags);

    [DllImport("user32.dll")]
    private static extern nint GetWindow(nint hwnd, uint command);

    [DllImport("user32.dll")]
    private static extern bool ReleaseCapture();

    [DllImport("user32.dll")]
    private static extern bool SetWindowPos(nint hwnd, nint insertAfter, int x, int y, int width, int height, uint flags);

    [DllImport("user32.dll", EntryPoint = "GetWindowLongW")]
    private static extern int GetWindowLong(nint hwnd, int index);

    [DllImport("user32.dll")]
    private static extern nint SendMessage(nint hwnd, uint message, nint wParam, nint lParam);
}
