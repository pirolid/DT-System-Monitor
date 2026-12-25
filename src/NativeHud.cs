using System.Drawing.Drawing2D;
using System.Globalization;

namespace DTNetworkMonitor;

internal sealed class NativeHud : Panel
{
    private const int DetailContentWidth = MonitorWindow.HudWidth - 40;
    private const int BaseFooterTop = 136;
    private int DownloadExtras => download.ShowSpeedTest ? MonitorWindow.SpeedTestRowHeight : 0;
    private int UploadExtras => upload.ShowSpeedTest ? MonitorWindow.SpeedTestRowHeight : 0;
    private int CompactContentHeight => MonitorWindow.CompactHeight + DownloadExtras + UploadExtras;
    private int FooterTop => BaseFooterTop + DownloadExtras + UploadExtras;
    private static readonly Color Background = Color.FromArgb(15, 30, 41);
    private static readonly Color Cards = Color.FromArgb(20, 47, 64);
    private static readonly Color Edge = Color.FromArgb(56, 102, 123);
    private static readonly Color Ink = Color.FromArgb(237, 248, 255);
    private static readonly Color Dim = Color.FromArgb(165, 198, 216);
    private static readonly Color Cyan = Color.FromArgb(102, 252, 239);
    private static readonly Color Ice = Color.FromArgb(132, 172, 255);
    private static readonly Color DownloadTestColor = Color.FromArgb(62, 149, 147);
    private static readonly Color UploadTestColor = Color.FromArgb(77, 106, 156);
    private static readonly Color Amber = Color.FromArgb(255, 212, 151);
    private readonly Action<string, object?> send;
    private readonly Button pin;
    private readonly Button expand;
    private readonly Button ispTest;
    private readonly Button markBuffering;
    private readonly Button diagnosticTest;
    private readonly Button speedNewer;
    private readonly Button speedOlder;
    private readonly Button speedExport;
    private readonly Label speedPage;
    private readonly Label speedEntry;
    private GaugeColumn download = GaugeColumn.Create(null, null, null);
    private GaugeColumn upload = GaugeColumn.Create(null, null, null);
    private string? speedError;
    private readonly TabControl tabs = new();
    private readonly Label details;
    private readonly Label timelineLegend;
    private readonly Button runChecks;
    private readonly Label checks;
    private const int IncidentsPerPage = 3;
    private readonly Label history;
    private readonly Label pageNumber;
    private readonly Button newer;
    private readonly Button older;
    private int incidentPage;
    private readonly TextBox planDown = new();
    private readonly TextBox planUp = new();
    private readonly Label planSaveStatus;
    private readonly CheckBox startWithWindows = new();
    private bool syncingStartup;
    private bool syncingPlan, planDirty, planSavePending;
    private int planEditRevision, planPendingRevision;
    private readonly PeakLed downloadPulse;
    private readonly PeakLed uploadPulse;
    private string? notice;
    private string? adapterType;
    private Checks? probes;
    private Preferences prefs = new();
    private bool initialized;
    private bool expanded;
    private string? warning;
    private Incident? firstIncident;
    private IReadOnlyList<LatencyPoint> timeline = [];
    private IReadOnlyList<Incident> journal = [];
    private readonly Panel timelinePanel = new();

    public NativeHud(Action<string, object?> send)
    {
        this.send = send;
        downloadPulse = new PeakLed(() => Invalidate());
        uploadPulse = new PeakLed(() => Invalidate());
        Disposed += (_, _) =>
        {
            downloadPulse.Dispose();
            uploadPulse.Dispose();
        };
        Size = new(MonitorWindow.HudWidth, MonitorWindow.CompactHeight);
        Dock = DockStyle.Fill;
        BackColor = Background;
        ForeColor = Ink;
        DoubleBuffered = true;
        Font = new Font("Segoe UI", 9f);
        var title = new Label { Text = $"Network Monitor {Program.DisplayVersion}", BackColor = Color.FromArgb(20, 43, 58), ForeColor = Cyan, TextAlign = ContentAlignment.MiddleLeft,
            Location = new(10, 4), Size = new(TextRenderer.MeasureText($"Network Monitor {Program.DisplayVersion}", Font).Width + 4, 27), Cursor = Cursors.SizeAll };
        title.MouseDown += (_, e) => { if (e.Button == MouseButtons.Left) send("drag", null); };
        Controls.Add(title);
        AddButton(this, "Restart", title.Right + 4, 4, 55, () => send("restart", null));
        pin = AddButton(this, "\uE718", MonitorWindow.HudWidth - 110, 4, 25, () => send("pin", null));
        expand = AddButton(this, "\uE713", MonitorWindow.HudWidth - 81, 4, 25, () =>
        {
            expanded = !expanded;
            UpdateSettingsDescription();
            tabs.Visible = expanded;
            send("expand", new { open = expanded });
        });
        var close = AddButton(this, "×", MonitorWindow.HudWidth - 51, 4, 38, () => send("close", null));
        foreach (var button in new[] { pin, expand, close })
            button.Anchor = AnchorStyles.Top | AnchorStyles.Right;
        var iconFont = new Font("Segoe MDL2 Assets", 10f);
        Disposed += (_, _) => iconFont.Dispose();
        pin.Font = expand.Font = iconFont;
        pin.AccessibleName = "Always on top";
        expand.AccessibleName = "Settings";
        expand.AccessibleDescription = "Show settings and details";
        close.AccessibleName = "Close";
        markBuffering = AddButton(this, "Mark buffering", MonitorWindow.HudWidth - 195, FooterTop + 3, 90, () => send("mark", null));
        ispTest = AddButton(this, "Test ISP Speed", MonitorWindow.HudWidth - 102, FooterTop + 3, 95, () => send("speed", null));

        tabs.SetBounds(8, MonitorWindow.CompactHeight, MonitorWindow.HudWidth - 16, 125);
        tabs.Visible = false;
        Controls.Add(tabs);
        var overview = AddTab("Overview");
        details = AddLabel(overview, 7, 7, DetailContentWidth, 132);
        timelineLegend = AddLabel(overview, 7, 140, DetailContentWidth, 20);
        timelineLegend.Text = "Last 60s · Router / Internet · Amber marker";
        timelinePanel.SetBounds(7, 160, DetailContentWidth, 75);
        timelinePanel.Paint += (_, e) => DrawTimeline(e.Graphics, timelinePanel.ClientRectangle);
        overview.Controls.Add(timelinePanel);
        var diagnostics = AddTab("Diagnostics");
        checks = AddLabel(diagnostics, 7, 7, DetailContentWidth, 165);
        runChecks = AddButton(diagnostics, "Run checks", 7, 177, 94, () => send("diagnostics", null));
        diagnosticTest = AddButton(diagnostics, "Test ISP Speed", 107, 177, 120, () => send("speed", null));
        speedNewer = AddButton(diagnostics, "Newer", 7, 207, 58, () => send("speed-history", new { offset = -1 }));
        speedOlder = AddButton(diagnostics, "Older", 70, 207, 58, () => send("speed-history", new { offset = 1 }));
        speedPage = AddLabel(diagnostics, 135, 207, 90, 25);
        speedPage.TextAlign = ContentAlignment.MiddleLeft;
        speedExport = AddButton(diagnostics, "Export CSV", DetailContentWidth - 80, 207, 87, () => send("export-speed", null));
        speedEntry = AddLabel(diagnostics, 7, 238, DetailContentWidth, 52);
        var log = AddTab("Incident log");
        history = AddLabel(log, 7, 39, DetailContentWidth, 196);
        newer = AddButton(log, "Newer", 7, 7, 65, () => ChangeIncidentPage(-1));
        older = AddButton(log, "Older", 77, 7, 65, () => ChangeIncidentPage(1));
        pageNumber = AddLabel(log, 148, 9, 90, 26);
        AddButton(log, "Export CSV", DetailContentWidth - 80, 7, 87, () => send("export", null));
        ShowIncidentPage(0);
        tabs.SelectedIndexChanged += (_, _) => send("fit", null);
        var settings = AddTab("Settings");
        AddLabel(settings, 7, 8, 160, 44).Text = "ISP plan download (Mbps)";
        AddLabel(settings, 7, 57, 160, 44).Text = "ISP plan upload (Mbps)";
        SetupInput(settings, planDown, 14);
        SetupInput(settings, planUp, 63);
        planDown.TextChanged += (_, _) => { if (!syncingPlan) { planDirty = true; planEditRevision++; } };
        planUp.TextChanged += (_, _) => { if (!syncingPlan) { planDirty = true; planEditRevision++; } };
        planSaveStatus = AddLabel(settings, 148, 112, DetailContentWidth - 155, 32);
        planSaveStatus.Font = new Font("Segoe UI", 8f);
        AddButton(settings, "Save plan speeds", 7, 112, 135, () =>
        {
            if (!TryParsePlan(planDown.Text, out var down) || !TryParsePlan(planUp.Text, out var up))
            {
                planSaveStatus.Text = "Enter valid speeds or leave fields blank.";
                return;
            }
            planSavePending = true;
            planPendingRevision = planEditRevision;
            send("preferences", new { down, up });
        });
        startWithWindows.Text = "Start with Windows";
        startWithWindows.ForeColor = Ink;
        startWithWindows.SetBounds(7, 149, DetailContentWidth, 26);
        startWithWindows.CheckedChanged += (_, _) =>
        {
            if (!syncingStartup) send("startup", new { enabled = startWithWindows.Checked });
        };
        settings.Controls.Add(startWithWindows);
    }

    private void UpdateSettingsDescription() =>
        expand.AccessibleDescription = expanded ? "Hide settings and details" : "Show settings and details";

    private static bool TryParsePlan(string text, out double? value)
    {
        value = null;
        if (string.IsNullOrWhiteSpace(text)) return true;
        if (!double.TryParse(text, NumberStyles.Float, CultureInfo.CurrentCulture, out var number) ||
            !double.IsFinite(number) || number is < .1 or > 1_000_000) return false;
        value = number;
        return true;
    }

    private void SetupInput(Control owner, TextBox input, int y)
    {
        input.SetBounds(175, y, 90, 27);
        input.BackColor = Cards;
        input.ForeColor = Ink;
        owner.Controls.Add(input);
    }

    private static Button AddButton(Control owner, string text, int x, int y, int width, Action action)
    {
        var button = new Button { Text = text, FlatStyle = FlatStyle.Flat, ForeColor = Ink, BackColor = Cards,
            Font = new Font("Segoe UI", 8f), TextAlign = ContentAlignment.MiddleCenter, UseCompatibleTextRendering = true, TabStop = true };
        button.FlatAppearance.BorderColor = Edge;
        button.SetBounds(x, y, width, 25);
        button.Click += (_, _) => action();
        owner.Controls.Add(button);
        return button;
    }

    private static Label AddLabel(Control owner, int x, int y, int width, int height)
    {
        var label = new Label { ForeColor = Ink };
        label.SetBounds(x, y, width, height);
        owner.Controls.Add(label);
        return label;
    }

    private TabPage AddTab(string title)
    {
        var page = new TabPage(title) { BackColor = Background, ForeColor = Ink };
        tabs.TabPages.Add(page);
        return page;
    }

    public void UpdateState(Reading reading, Checks? probes, Preferences settings, string? warning,
        bool sampled, string? dns, SpeedResult? speed, string? speedError, bool testing, GaugeColumn download, GaugeColumn upload,
        List<Incident> incidents, IReadOnlyList<LatencyPoint> timeline, SpeedHistoryPage speedHistory,
        bool startupEnabled, bool startupAvailable, string? planNotice)
    {
        syncingStartup = true;
        startWithWindows.Checked = startupEnabled;
        startWithWindows.Enabled = startupAvailable;
        syncingStartup = false;
        planSaveStatus.Text = planNotice ?? "";
        if (planSavePending && planNotice is not null)
        {
            if (planNotice == "Plan speeds saved." && planPendingRevision == planEditRevision) planDirty = false;
            planSavePending = false;
        }
        downloadPulse.Update(download.Live);
        uploadPulse.Update(upload.Live);
        adapterType = reading.Adapter?.Type;
        notice = incidents.FirstOrDefault(item => item.Type == "Marker") is { } marker &&
            DateTimeOffset.Now - marker.Time < TimeSpan.FromSeconds(4) ? "Buffering marker saved" :
            speedError ?? (testing ? "Measuring ISP speed…" : speed is not null ?
                $"Last test {Number(speed.Download)} / {Number(speed.Upload)} Mbps" : null);
        this.download = download;
        this.upload = upload;
        markBuffering.Top = ispTest.Top = FooterTop + 3;
        tabs.Top = CompactContentHeight;
        this.speedError = speedError;
        ispTest.Text = testing ? "Testing…" : "Test ISP Speed";
        ispTest.Enabled = diagnosticTest.Enabled = !testing;
        this.probes = probes;
        this.timeline = timeline;
        journal = incidents;
        timelinePanel.Invalidate();
        this.warning = warning ?? (sampled && reading.Adapter is null ? "No active network adapter" : null);
        pin.ForeColor = settings.Pinned ? Cyan : Dim;
        pin.FlatAppearance.BorderColor = settings.Pinned ? Cyan : Edge;
        pin.AccessibleDescription = settings.Pinned ? "Pinned above other windows" : "Always on top is off";
        if (!planDirty)
        {
            syncingPlan = true;
            if (!initialized || settings.PlanDown != prefs.PlanDown) planDown.Text = settings.PlanDown?.ToString() ?? "";
            if (!initialized || settings.PlanUp != prefs.PlanUp) planUp.Text = settings.PlanUp?.ToString() ?? "";
            syncingPlan = false;
        }
        initialized = true;
        prefs = settings;
        var a = reading.Adapter;
        details.Text = $"Adapter: {a?.Name ?? "—"}\nLocal IP: {a?.Address ?? "—"}\nGateway: {a?.Gateway ?? "—"}\n" +
            $"DNS: {string.Join(", ", a?.Dns ?? [])}\nLink: {Number(a?.LinkMbps)} Mbps\n" +
            "Labels mark session peaks. Shading shows the ISP plan.";
        checks.Text = $"Router: {ProbeText(probes?.Gateway)}\nCloudflare: {ProbeText(probes?.A)}\n" +
            $"Google: {ProbeText(probes?.B)}\nDNS: {dns ?? "Run checks"}\n\n" +
            (testing ? "Measuring connection to Cloudflare…" : speedError ?? (speed is null
                ? "The speed test transfers about 25 MB."
                : $"Download {Number(speed.Download)} Mbps · Upload {Number(speed.Upload)} Mbps\n" +
                    $"Idle {Ms(speed.Idle)} · under test {Ms(speed.Loaded)}"));
        speedNewer.Enabled = speedHistory.Index > 0;
        speedOlder.Enabled = speedHistory.Index + 1 < speedHistory.Count;
        speedExport.Enabled = speedHistory.Count > 0;
        speedPage.Text = speedHistory.Count == 0 ? "" : $"{speedHistory.Index + 1} / {speedHistory.Count}";
        var attempt = speedHistory.Entry;
        string entryText = attempt is null ? "No ISP tests recorded." : $"{attempt.Time.ToLocalTime():g}  ·  {attempt.Status}";
        if (attempt?.Result is { } measured)
            entryText += $"\n↓ {Number(measured.Download)} / ↑ {Number(measured.Upload)} Mbps · {Ms(measured.Idle)} idle · {Ms(measured.Loaded)} loaded";
        if (speedHistory.SaveFailed) entryText += "\nSpeed test history could not be read or saved.";
        speedEntry.Text = entryText;
        var latest = incidents.FirstOrDefault();
        if (firstIncident != latest)
        {
            firstIncident = latest;
            ShowIncidentPage(incidentPage);
        }
        Invalidate();
    }

    private void ShowIncidentPage(int page)
    {
        int pages = Math.Max(1, (journal.Count + IncidentsPerPage - 1) / IncidentsPerPage);
        incidentPage = Math.Clamp(page, 0, pages - 1);
        newer.Enabled = incidentPage > 0;
        older.Enabled = incidentPage + 1 < pages;
        pageNumber.Text = $"{incidentPage + 1} / {pages}";
        history.Text = journal.Count == 0 ? "No incidents recorded." :
            string.Join("\r\n\r\n", journal.Skip(incidentPage * IncidentsPerPage).Take(IncidentsPerPage)
                .Select(item => $"{item.Time.ToLocalTime():g}  {item.Message}\r\n{item.Context}"));
    }

    private void ChangeIncidentPage(int offset)
    {
        ShowIncidentPage(incidentPage + offset);
        send("fit", null);
    }

    internal int FitExpandedHeight()
    {
        var page = tabs.SelectedTab ?? tabs.TabPages[0];
        if (page == details.Parent)
        {
            FitLabel(details);
            FitLabel(timelineLegend);
            timelineLegend.Top = details.Bottom + 3;
            timelinePanel.Top = timelineLegend.Bottom;
        }
        else if (page == checks.Parent)
        {
            FitLabel(checks);
            runChecks.Top = diagnosticTest.Top = checks.Bottom + 5;
            speedNewer.Top = speedOlder.Top = speedExport.Top = speedPage.Top = runChecks.Bottom + 7;
            speedEntry.Top = speedNewer.Bottom + 4;
            FitLabel(speedEntry);
        }
        else if (page == history.Parent)
        {
            FitLabel(history);
        }

        int contentBottom = page.Controls.Cast<Control>().Max(control => control.Bottom);
        int tabChrome = tabs.Height - tabs.DisplayRectangle.Height;
        tabs.Height = contentBottom + tabChrome + 7;
        return Math.Max(CompactContentHeight, tabs.Bottom + 8);
    }

    private static void FitLabel(Label label) =>
        label.Height = label.GetPreferredSize(new Size(label.Width, 0)).Height;

    internal void CheckLayout(Action resize)
    {
        tabs.Visible = true;
        int selection = tabs.SelectedIndex;
        for (int index = 0; index < tabs.TabCount; index++)
        {
            tabs.SelectedIndex = index;
            resize();
            PerformLayout();
            foreach (Control control in Controls)
                if (!ClientRectangle.Contains(control.Bounds))
                    throw new InvalidOperationException($"HUD control exceeds the available space: {control.Text}");
            var page = tabs.TabPages[index];
            foreach (Control child in page.Controls)
            {
                if (!page.ClientRectangle.Contains(child.Bounds))
                    throw new InvalidOperationException($"{page.Text} exceeds its available space.");
                if (child is Label label && label.GetPreferredSize(new Size(label.Width, 0)).Height > label.Height)
                    throw new InvalidOperationException($"{page.Text} clips a text block ({label.GetPreferredSize(new Size(label.Width, 0)).Height} needed, {label.Height} available).");
            }
        }
        tabs.SelectedIndex = selection;
        resize();
    }

    private void DrawTimeline(Graphics g, Rectangle bounds)
    {
        var ceiling = Math.Max(40, Math.Ceiling(timeline.Select(p => Math.Max(p.Router ?? 0, p.Internet ?? 0)).DefaultIfEmpty().Max()/20)*20);
        const float left = 48, top = 12;
        float right = bounds.Width - 3, bottom = bounds.Height - 15;
        var from = DateTimeOffset.Now.AddMinutes(-1);
        float X(DateTimeOffset time) => left + (right-left)*(float)Math.Clamp((time-from).TotalSeconds/60,0,1);
        float Y(double value) => bottom - (bottom-top)*(float)(value/ceiling);
        using var grid = new Pen(Edge);
        foreach (var value in new[] { 0d, ceiling/2, ceiling })
        {
            g.DrawLine(grid, left, Y(value), right, Y(value));
            TextRenderer.DrawText(g, Ms(value), Font, new Rectangle(0, (int)Y(value)-10, 47, 20), Dim, TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding);
        }
        foreach (bool router in new[] { true, false })
        {
            using var line = new Pen(router ? Cyan : Ice, 1.3f);
            PointF? last = null;
            foreach (var p in timeline)
            {
                double? value = router ? p.Router : p.Internet;
                if (value is null) { last = null; continue; }
                var next = new PointF(X(p.Time),Y(value.Value));
                if (last is { } point) g.DrawLine(line, point, next);
                last = next;
            }
        }
        using var marker = new Pen(Amber) { DashStyle = DashStyle.Dot };
        foreach (var incident in journal.Where(i => i.Type == "Marker" && i.Time >= from))
            g.DrawLine(marker, X(incident.Time), top, X(incident.Time), bottom);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e);
        var g = e.Graphics;
        using var divider = new Pen(Edge);
        using var toolbar = new SolidBrush(Color.FromArgb(20, 43, 58));
        g.FillRectangle(toolbar, 0, 0, Width, 33);
        g.DrawLine(divider, 0, 33, Width, 33);
        if (Height > CompactContentHeight)
            g.DrawLine(divider, 0, CompactContentHeight - 2, Width, CompactContentHeight - 2);
        g.DrawLine(divider, 8, 86 + DownloadExtras, MonitorWindow.HudWidth - 8, 86 + DownloadExtras);
        DrawLane(g, "Download", download, downloadPulse.Value, 40, Cyan, DownloadTestColor);
        DrawLane(g, "Upload", upload, uploadPulse.Value, 87 + DownloadExtras, Ice, UploadTestColor);

        using var footer = new SolidBrush(Color.FromArgb(11, 24, 33));
        g.FillRectangle(footer, 8, FooterTop, MonitorWindow.HudWidth - 16, 31);
        g.DrawRectangle(divider, 8, FooterTop, MonitorWindow.HudWidth - 16, 31);
        var internet = probes?.A.Ms ?? probes?.B.Ms;
        DrawPing(g, "Router", probes?.Gateway.Ms, 12, FooterTop + 15);
        DrawPing(g, "Internet", internet, 111, FooterTop + 15);

        var status = warning ?? (internet is not null ? "Connection responding" : "Checking internet reachability.");
        DrawText(g, status, 10, FooterTop + 31, 165, warning is null ? Dim : Amber);
        if (notice is not null) DrawText(g, notice, 175, FooterTop + 31, 220, speedError is null ? Dim : Amber);
        
    }

    private void DrawLane(Graphics g, string direction, GaugeColumn column, double? held, int top, Color accent, Color testColor)
    {
        const int left = 8, segments = 32, gap = 2, ledHeight = 12;
        const int length = MonitorWindow.HudWidth - 2 * left;
        const int ledWidth = (length + gap) / segments - gap;
        const double pitch = (length - ledWidth) / (double)(segments - 1);
        using var track = new SolidBrush(Color.FromArgb(9, 15, 21));

        using var dark = new SolidBrush(Color.FromArgb(48, 71, 85));
        using var lit = new SolidBrush(accent);
        DrawText(g, direction, 10, top - 3, 75, accent);
        DrawText(g, $"{Number(column.Live)} Mbps", 87, top - 3, 190, Ink);
        TextRenderer.DrawText(g, $"{column.Scale:0.##} Mbps", Font,
            new Rectangle(MonitorWindow.HudWidth - 123, top - 3, 115, 22), Dim,
            TextFormatFlags.Right | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding);

        int y = top + 36;
        g.FillRectangle(track, left, y - 18, length, 26);
        double Position(double value) => Math.Clamp(value / column.Scale * segments, 0, segments);
        int CellAt(double level) => Math.Max(0, (int)Math.Ceiling(level) - 1);
        int CellLeft(int index) => left + (int)Math.Round(index * pitch);
        int MarkerAt(double level)
        {
            int cell = CellAt(level);
            return CellLeft(cell) + Math.Clamp((int)Math.Floor((level - cell) * ledWidth), 0, ledWidth - 1);
        }

        int ledTop = y - ledHeight / 2;
        double live = Position(column.Live ?? 0), heldLevel = Position(held ?? 0);
        for (int index = 0; index < segments; index++)
        {
            int x = CellLeft(index);
            double fraction = heldLevel > 0 && index == CellAt(heldLevel) ? 1 : Math.Clamp(live - index, 0, 1);
            g.FillRectangle(dark, x, ledTop, ledWidth, ledHeight);
            if (fraction > 0)
                g.FillRectangle(lit, x, ledTop, (int)Math.Ceiling(ledWidth * fraction), ledHeight);
        }
        if (column.Peak is { } peak && double.IsFinite(peak) && peak > 0)
        {
            int markerX = MarkerAt(Position(peak));
            var markerColor = Color.FromArgb(110, 231, 190);
            using var marker = new SolidBrush(markerColor);
            using var pointer = new Pen(markerColor);
            using var labelFont = new Font(Font.FontFamily, 6f, FontStyle.Bold);
            string label = $"{Math.Round(peak, MidpointRounding.AwayFromZero).ToString("0", CultureInfo.CurrentCulture)} Mbps";
            var size = TextRenderer.MeasureText(g, label, labelFont, Size.Empty, TextFormatFlags.NoPadding | TextFormatFlags.SingleLine);
            int labelWidth = Math.Min(length, size.Width + 4);
            int labelX = Math.Clamp(markerX - labelWidth / 2, left, left + length - labelWidth);
            int labelCenter = labelX + labelWidth / 2;
            int labelTop = ledTop - 13;
            g.DrawLines(pointer, new Point[]
            {
                new(labelCenter, labelTop + 10), new(labelCenter, ledTop - 2),
                new(markerX, ledTop - 2), new(markerX, y)
            });
            g.FillRectangle(marker, labelX, labelTop, labelWidth, 10);
            TextRenderer.DrawText(g, label, labelFont, new Rectangle(labelX, labelTop, labelWidth, 10),
                Color.FromArgb(15, 30, 41), TextFormatFlags.NoPadding | TextFormatFlags.SingleLine |
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
        }
        if (column.ShowSpeedTest && column.Tested is { } tested)
        {
            double level = Position(tested);
            int markerX = MarkerAt(level), rowY = y + 10;
            int endCell = CellAt(level);
            using var test = new SolidBrush(testColor);
            using var unlit = new SolidBrush(Color.FromArgb(10, 21, 29));
            using var testFont = new Font(Font.FontFamily, 7f);
            for (int index = 0; index < segments; index++)
            {
                int x = CellLeft(index);
                g.FillRectangle(unlit, x, rowY, ledWidth, 4);
                if (index < level)
                    g.FillRectangle(index == endCell ? lit : test, x, rowY, (int)Math.Ceiling(ledWidth * Math.Min(1, level - index)), 4);
            }
            if (level > 0)
                g.FillRectangle(lit, markerX, rowY, 1, 4);
            string label = $"Speed Test {Number(tested)} Mbps";
            const TextFormatFlags flags = TextFormatFlags.NoPadding | TextFormatFlags.SingleLine;
            int width = Math.Min(length, TextRenderer.MeasureText(g, label, testFont, Size.Empty, flags).Width + 4);
            int labelX = Math.Clamp(markerX - width / 2, left, left + length - width);
            TextRenderer.DrawText(g, label, testFont, new Rectangle(labelX, rowY + 5, width, 11), Dim,
                flags | TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
        }
    }

    private void DrawPing(Graphics g, string label, double? latency, int x, int y)
    {
        const int segmentCount = 4, segmentSize = 4, gap = 1, meterOffset = 43;
        const int meterWidth = segmentCount * segmentSize + (segmentCount - 1) * gap;
        double? rounded = latency is { } ms ? Math.Round(ms, MidpointRounding.AwayFromZero) : null;
        DrawText(g, label, x, y - 11, 49, Dim);
        DrawText(g, Ms(rounded), x + meterOffset + meterWidth + 3, y - 11, 38, Ink);
        int active = rounded is { } value ? Math.Clamp((int)Math.Ceiling(value / 5), 1, segmentCount) : 0;
        using var off = new SolidBrush(Color.FromArgb(32, 53, 65));
        using var offBorder = new Pen(Color.FromArgb(62, 89, 104));
        using var on = new SolidBrush(Color.FromArgb(108, 243, 204));
        for (int index = 0; index < segmentCount; index++)
        {
            int left = x + meterOffset + index * (segmentSize + gap);
            int top = y - segmentSize / 2;
            g.FillRectangle(index < active ? on : off, left, top, segmentSize, segmentSize);
            if (index >= active)
                g.DrawRectangle(offBorder, left, top, segmentSize - 1, segmentSize - 1);
        }
    }

    private sealed class PeakLed(Action refresh) : IDisposable
    {
        private readonly System.Windows.Forms.Timer timer = new() { Interval = 1000 };
        private double? live;
        public double? Value { get; private set; }

        public void Update(double? next)
        {
            if (next == live) return;
            if (next is null || live is null || next >= Math.Max(live.Value, Value ?? 0))
            {
                timer.Stop();
                Value = null;
            }
            else if (Value is null || live > Value)
            {
                Value = live;
                timer.Stop();
                timer.Tick -= Expire;
                timer.Tick += Expire;
                timer.Start();
            }
            live = next;
        }

        private void Expire(object? sender, EventArgs e)
        {
            timer.Stop();
            Value = null;
            refresh();
        }

        public void Dispose() => timer.Dispose();
    }


    private void DrawText(Graphics graphics, string text, int x, int y, int width, Color color) =>
        TextRenderer.DrawText(graphics, text, Font, new Rectangle(x,y,width,22), color,
            TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding);

    private static string Number(double? n) => n?.ToString("0.0", CultureInfo.CurrentCulture) ?? "—";
    private static string Ms(double? n) => n is null ? "—" : $"{n:F0} ms";
    private static string ProbeText(Probe? probe) => probe is null ? "Pending" : probe.Ms is null ? probe.Status : Ms(probe.Ms);
}
