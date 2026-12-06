using System.Diagnostics;
using DriveWipe.Core;
using DriveWipe.Core.Disks;
using DriveWipe.Core.Reports;
using DriveWipe.Core.Smart;
using DriveWipe.Core.Wipe;
using DriveWipe.Core.Wipe.Ata;

namespace DriveWipe.App;

sealed class MainForm : Form
{
    sealed class Entry
    {
        public required DiskInfo Disk { get; init; }
        public SmartData? Smart { get; set; }
        public string Serial => Smart is { Available: true, Serial.Length: > 0 } ? Smart.Serial
            : Disk.WindowsSerial.Length > 0 ? Disk.WindowsSerial : $"DISK{Disk.Number}";
    }

    // Top bar
    readonly ToolStrip _toolbar = new() { GripStyle = ToolStripGripStyle.Hidden, Padding = new Padding(6, 2, 6, 2) };
    readonly ToolStripButton _btnRefresh = new("⟳  Refresh");
    readonly ToolStripButton _btnSaveHealth = new("Save health report");
    readonly ToolStripButton _btnReports = new("Open reports folder");
    readonly ToolStripButton _btnRecover = new("Recover ATA password…");
    readonly ToolStripButton _btnInstallSmart = new("Install smartmontools") { Visible = false };
    readonly ToolStripLabel _lblSmartctl = new() { Alignment = ToolStripItemAlignment.Right, ForeColor = Color.DimGray };

    // Drive list + details
    readonly ListView _list = new()
    {
        Dock = DockStyle.Fill, View = View.Details, FullRowSelect = true, MultiSelect = false,
        HideSelection = false, GridLines = false,
    };
    readonly TextBox _health = new()
    {
        Dock = DockStyle.Fill, Multiline = true, ReadOnly = true, ScrollBars = ScrollBars.Both, WordWrap = false,
        Font = new Font("Consolas", 9.5f), BackColor = SystemColors.Window,
    };

    // Wipe panel
    readonly ComboBox _method = Combo("Auto: best method for this drive (recommended)", "NVMe Sanitize (internal NVMe only)", "ATA Secure Erase (SATA drives)", "Overwrite only");
    readonly ComboBox _pattern = Combo("Random data, 1 pass (recommended)", "Zeros, 1 pass", "Random + zeros, 2 passes");
    readonly ComboBox _verify = Combo("Sample read-back (fast)", "Full read-back (doubles the time)", "No verification");
    readonly CheckBox _trim = new() { Text = "TRIM the whole SSD after overwriting", Checked = true, AutoSize = true };
    readonly CheckBox _fallback = new() { Text = "If secure erase isn't possible, overwrite instead", Checked = true, AutoSize = true };
    readonly CheckBox _init = new() { Text = "Afterwards, format as exFAT so it's ready to reuse.  Label:", AutoSize = true };
    readonly TextBox _label = new() { Text = "Wiped", Width = 120 };
    readonly Label _plan = new() { AutoSize = false, Dock = DockStyle.Fill, ForeColor = Color.FromArgb(40, 40, 40) };
    readonly Button _btnWipe = new()
    {
        Text = "Wipe selected drive…", AutoSize = true, Padding = new Padding(10, 4, 10, 4),
        BackColor = Color.Firebrick, ForeColor = Color.White, FlatStyle = FlatStyle.Flat, Enabled = false,
        Font = new Font("Segoe UI", 10f, FontStyle.Bold),
    };
    readonly Button _btnCancel = new() { Text = "Cancel wipe", AutoSize = true, Enabled = false };
    readonly Label _phase = new() { AutoSize = true, Font = new Font("Segoe UI", 9.5f, FontStyle.Bold) };
    readonly ProgressBar _progress = new() { Anchor = AnchorStyles.Left | AnchorStyles.Right, Height = 22, Maximum = 1000 };
    readonly Label _stats = new() { AutoSize = true, ForeColor = Color.DimGray };
    readonly TextBox _log = new()
    {
        Dock = DockStyle.Fill, Multiline = true, ReadOnly = true, ScrollBars = ScrollBars.Vertical,
        Font = new Font("Consolas", 9f), BackColor = SystemColors.Window,
    };

    readonly List<Entry> _entries = new();
    CancellationTokenSource? _wipeCts;
    bool _busy;
    int _refreshGeneration;
    readonly bool _demo;
    readonly bool _offscreen;
    TaskCompletionSource _loaded = new(TaskCreationOptions.RunContinuationsAsynchronously);

    /// <param name="demo">Show sample drives instead of real ones; wiping is disabled.</param>
    /// <param name="offscreen">Render without showing or activating a window (used to capture README screenshots).</param>
    public MainForm(bool demo = false, bool offscreen = false)
    {
        _demo = demo;
        _offscreen = offscreen;
        Text = "DriveWipe: drive health and secure erase" + (demo ? "   [DEMO: sample drives]" : "");
        if (offscreen)
        {
            StartPosition = FormStartPosition.Manual;
            Location = new Point(30000, 30000);
            ShowInTaskbar = false;
        }
        AutoScaleMode = AutoScaleMode.Dpi;
        Font = new Font("Segoe UI", 9f);
        ClientSize = new Size(1280, 820);
        MinimumSize = new Size(1000, 640);
        if (!offscreen) StartPosition = FormStartPosition.CenterScreen;

        BuildToolbar();
        BuildList();

        var detailsSplit = new SplitContainer { Dock = DockStyle.Fill, Orientation = Orientation.Vertical, SplitterWidth = 6 };
        detailsSplit.Panel1.Controls.Add(Titled("Health", _health));
        detailsSplit.Panel2.Controls.Add(BuildWipePanel());

        var mainSplit = new SplitContainer { Dock = DockStyle.Fill, Orientation = Orientation.Horizontal, SplitterWidth = 6 };
        mainSplit.Panel1.Controls.Add(Titled("Drives", _list));
        mainSplit.Panel2.Controls.Add(detailsSplit);

        Controls.Add(mainSplit);
        Controls.Add(_toolbar);

        Load += (_, _) =>
        {
            mainSplit.SplitterDistance = (int)(ClientSize.Height * 0.27);
            detailsSplit.SplitterDistance = (int)(ClientSize.Width * 0.46);
            UpdateSmartctlStatus();
            _ = RefreshAsync();
        };
        FormClosing += OnClosing;
    }

    // ---------- layout ----------

    static ComboBox Combo(params string[] items)
    {
        var c = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = 340 };
        c.Items.AddRange(items);
        c.SelectedIndex = 0;
        return c;
    }

    static Control Titled(string title, Control content)
    {
        var p = new Panel { Dock = DockStyle.Fill, Padding = new Padding(8, 4, 8, 8) };
        var l = new Label { Text = title, Dock = DockStyle.Top, Height = 24, Font = new Font("Segoe UI", 10f, FontStyle.Bold) };
        p.Controls.Add(content);
        p.Controls.Add(l);
        return p;
    }

    void BuildToolbar()
    {
        _toolbar.Items.AddRange(new ToolStripItem[]
        {
            _btnRefresh, new ToolStripSeparator(), _btnSaveHealth, _btnReports, new ToolStripSeparator(), _btnRecover,
            _btnInstallSmart, _lblSmartctl,
        });
        _btnRefresh.Click += async (_, _) => await RefreshAsync();
        _btnSaveHealth.Click += (_, _) => SaveHealth();
        _btnReports.Click += (_, _) => Process.Start(new ProcessStartInfo(ReportWriter.ReportsFolder) { UseShellExecute = true });
        _btnRecover.Click += (_, _) => RecoverAta();
        _btnInstallSmart.Click += (_, _) => InstallSmartmontools();
    }

    void BuildList()
    {
        foreach (var (name, width) in new[]
                 {
                     ("Disk", 40), ("Model", 200), ("Serial", 140), ("Size", 65), ("Connection", 290), ("Type", 135),
                     ("Health", 65), ("Life", 45), ("Temp", 50), ("Volumes / status", 240),
                 })
            _list.Columns.Add(name, width);
        _list.SelectedIndexChanged += (_, _) => OnSelectionChanged();
    }

    Control BuildWipePanel()
    {
        // Rows: 0 method, 1 pattern, 2 verify, 3 trim, 4 fallback, 5 init, 6 plan, 7 buttons, 8 progress, 9 log
        var grid = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 10, Padding = new Padding(0, 4, 0, 0) };
        grid.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        grid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        for (int i = 0; i < 10; i++) grid.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        grid.RowStyles[6] = new RowStyle(SizeType.Absolute, 112);
        grid.RowStyles[9] = new RowStyle(SizeType.Percent, 100);

        void Labelled(int row, string label, Control c)
        {
            grid.Controls.Add(new Label { Text = label, AutoSize = true, Anchor = AnchorStyles.Left, Margin = new Padding(3, 7, 8, 3) }, 0, row);
            grid.Controls.Add(c, 1, row);
        }
        void Spanned(int row, Control c)
        {
            grid.Controls.Add(c, 0, row);
            grid.SetColumnSpan(c, 2);
        }

        Labelled(0, "Method", _method);
        Labelled(1, "Overwrite pattern", _pattern);
        Labelled(2, "Verify", _verify);
        grid.Controls.Add(_trim, 1, 3);
        grid.Controls.Add(_fallback, 1, 4);
        var initRow = new FlowLayoutPanel { AutoSize = true, WrapContents = false, Margin = Padding.Empty };
        initRow.Controls.Add(_init);
        initRow.Controls.Add(_label);
        grid.Controls.Add(initRow, 1, 5);

        var planBox = new GroupBox { Text = "What will happen", Dock = DockStyle.Fill, Padding = new Padding(8) };
        planBox.Controls.Add(_plan);
        Spanned(6, planBox);

        var actions = new FlowLayoutPanel { AutoSize = true, Dock = DockStyle.Fill, WrapContents = false, Margin = new Padding(0, 6, 0, 6) };
        actions.Controls.Add(_btnWipe);
        actions.Controls.Add(_btnCancel);
        Spanned(7, actions);

        var progressRow = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 3, AutoSize = true };
        progressRow.Controls.Add(_phase, 0, 0);
        progressRow.Controls.Add(_progress, 0, 1);
        progressRow.Controls.Add(_stats, 0, 2);
        Spanned(8, progressRow);
        Spanned(9, _log);

        foreach (Control c in new Control[] { _method, _pattern, _verify, _trim, _fallback, _init, _label })
        {
            switch (c)
            {
                case ComboBox cb: cb.SelectedIndexChanged += (_, _) => UpdatePlan(); break;
                case CheckBox ch: ch.CheckedChanged += (_, _) => UpdatePlan(); break;
                case TextBox tb: tb.TextChanged += (_, _) => UpdatePlan(); break;
            }
        }
        _btnWipe.Click += async (_, _) => await WipeSelectedAsync();
        _btnCancel.Click += (_, _) =>
        {
            if (MessageBox.Show(this, "Stop the wipe? The drive will be left only partly erased.", "Cancel wipe",
                    MessageBoxButtons.YesNo, MessageBoxIcon.Warning) == DialogResult.Yes)
                _wipeCts?.Cancel();
        };

        return Titled("Wipe", grid);
    }

    // ---------- data ----------

    Entry? Selected => _list.SelectedItems.Count == 1 ? _list.SelectedItems[0].Tag as Entry : null;

    protected override bool ShowWithoutActivation => _offscreen;

    void UpdateSmartctlStatus()
    {
        if (_demo)
        {
            _lblSmartctl.Text = "DEMO MODE: sample drives, nothing can be wiped";
            _lblSmartctl.ForeColor = Color.DarkOrange;
            return;
        }
        var exe = SmartReader.FindSmartctl();
        _lblSmartctl.Text = exe != null ? $"smartctl: {exe}" : "smartctl not found: SMART health unavailable";
        _lblSmartctl.ForeColor = exe != null ? Color.DimGray : Color.Firebrick;
        _btnInstallSmart.Visible = exe == null;
    }

    async Task RefreshAsync()
    {
        if (_busy) return;
        int gen = ++_refreshGeneration;
        int? keep = Selected?.Disk.Number;
        _btnRefresh.Enabled = false;
        _list.BeginUpdate();
        _list.Items.Clear();
        _entries.Clear();
        _list.EndUpdate();
        _health.Text = "Looking for drives...";

        List<DiskInfo> disks;
        try { disks = _demo ? DemoData.Disks() : await Task.Run(DiskEnumerator.GetDisks); }
        catch (Exception ex)
        {
            _health.Text = $"Could not list drives: {ex.Message}";
            _btnRefresh.Enabled = true;
            return;
        }
        if (gen != _refreshGeneration) return;

        _list.BeginUpdate();
        foreach (var d in disks)
        {
            var e = new Entry { Disk = d };
            _entries.Add(e);
            var item = new ListViewItem(new string[10]) { Tag = e };
            _list.Items.Add(item);
            Fill(item);
            if (d.Number == keep) item.Selected = true;
        }
        _list.EndUpdate();
        if (_list.SelectedItems.Count == 0)
        {
            var firstUsable = _list.Items.Cast<ListViewItem>().FirstOrDefault(i => !((Entry)i.Tag!).Disk.IsProtected) ?? _list.Items.Cast<ListViewItem>().FirstOrDefault();
            if (firstUsable != null) firstUsable.Selected = true;
        }
        OnSelectionChanged();

        await Task.WhenAll(_entries.ToList().Select(async e =>
        {
            var s = _demo ? DemoData.SmartFor(e.Disk) : await SmartReader.ReadAsync(e.Disk);
            if (gen != _refreshGeneration) return;
            e.Smart = s;
            var item = _list.Items.Cast<ListViewItem>().FirstOrDefault(i => i.Tag == e);
            if (item != null) Fill(item);
            if (Selected == e) OnSelectionChanged();
        }));
        if (gen == _refreshGeneration)
        {
            _btnRefresh.Enabled = !_busy;
            _loaded.TrySetResult();
        }
    }

    bool BlockedInDemo()
    {
        if (!_demo) return false;
        MessageBox.Show(this, "Demo mode shows sample drives only. Start DriveWipe without --demo to work with real drives.",
            "DriveWipe demo", MessageBoxButtons.OK, MessageBoxIcon.Information);
        return true;
    }

    // ---------- hooks for README screenshots (demo + offscreen only) ----------

    internal Task Loaded => _loaded.Task;

    internal void SelectDisk(int number)
    {
        foreach (ListViewItem i in _list.Items) i.Selected = ((Entry)i.Tag!).Disk.Number == number;
        OnSelectionChanged();
    }

    internal ConfirmDialog CreateConfirmForSelected()
    {
        var e = Selected ?? throw new InvalidOperationException("nothing selected");
        return new ConfirmDialog(e.Disk, e.Smart, WipePlanner.Plan(e.Disk, e.Smart, CurrentOptions()), e.Serial, offscreen: true);
    }

    /// <summary>Puts the UI into a mid-wipe state with sample progress and log lines.</summary>
    internal void ShowSampleProgress()
    {
        if (!_demo) return;
        SetBusy(true);
        _log.Clear();
        var t0 = new DateTime(2026, 12, 5, 21, 14, 2);
        string[] lines =
        {
            "Target: Disk 1: Samsung SSD 990 PRO 2TB in Realtek RTL9210B NVME (2.0 TB, USB), serial S7DEMO0W000002.",
            "Plan: Overwrite every sector (1 pass of random data), sample verify, then TRIM the whole drive. NIST 800-88 Clear.",
            "NVMe drive in a USB enclosure: the bridge doesn't pass NVMe Sanitize/Format through Windows, so this is an overwrite.",
            "Locked and dismounted volume E:\\.",
            "Disk taken offline (Windows can't use it during the wipe).",
            "Opened \\\\.\\PhysicalDrive1: 2,000,398,934,016 bytes, 512-byte sectors.",
            "Fingerprinted 64 regions (57 held data) for the before/after check.",
            "Pass 1/1: writing random data...",
        };
        for (int i = 0; i < lines.Length; i++) AppendLog($"{t0.AddSeconds(i == lines.Length - 1 ? 1 : 0):HH:mm:ss}  {lines[i]}");
        long total = 2_000_398_934_016, done = (long)(total * 0.437);
        double rate = 912_000_000;
        ShowProgress(new WipeProgress
        {
            Phase = "Pass 1/1: writing random data", Fraction = (double)done / total, BytesDone = done, BytesTotal = total,
            BytesPerSecond = rate, Elapsed = TimeSpan.FromSeconds(done / rate), Eta = TimeSpan.FromSeconds((total - done) / rate),
        });
    }

    static void Fill(ListViewItem item)
    {
        var e = (Entry)item.Tag!;
        var d = e.Disk;
        var s = e.Smart;
        string conn = d.BusLabel + (d.IsBridged && s is { Available: true } ? $" ({s.BridgeDescription})" : "");
        string health = s == null ? "reading…" : !s.Available ? "n/a" : s.Verdict switch
        {
            HealthVerdict.Good => "Good",
            HealthVerdict.Caution => "Caution",
            HealthVerdict.Bad => "BAD",
            _ => "Unknown",
        };
        string status = d.IsProtected ? "PROTECTED: " + d.ProtectionReasons[0]
            : d.MountPoints.Count > 0 ? string.Join(" ", d.MountPoints)
            : d.IsOffline ? "(offline)" : "(no volumes)";

        var v = new[]
        {
            d.Number.ToString(), s is { Available: true, Model.Length: > 0 } ? s.Model : d.Model, e.Serial, Format.Bytes(d.SizeBytes), conn,
            ReportWriter.DriveType(d, s), health, s?.LifeRemainingPercent is int l ? $"{l}%" : "-",
            s?.TemperatureC is int t ? $"{t} °C" : "-", status,
        };
        for (int i = 0; i < v.Length; i++) item.SubItems[i].Text = v[i];

        item.UseItemStyleForSubItems = false;
        foreach (ListViewItem.ListViewSubItem si in item.SubItems) si.ForeColor = d.IsProtected ? Color.Gray : SystemColors.WindowText;
        var hs = item.SubItems[6];
        hs.ForeColor = s?.Verdict switch
        {
            HealthVerdict.Good => Color.ForestGreen,
            HealthVerdict.Caution => Color.DarkOrange,
            HealthVerdict.Bad => Color.Firebrick,
            _ => Color.Gray,
        };
        hs.Font = new Font(item.ListView?.Font ?? SystemFonts.DefaultFont, FontStyle.Bold);
    }

    void OnSelectionChanged()
    {
        var e = Selected;
        _health.Text = e == null ? "Select a drive." : ReportWriter.HealthText(e.Disk, e.Smart).Replace("\n", "\r\n").Replace("\r\r\n", "\r\n");
        _btnSaveHealth.Enabled = e != null;
        _btnRecover.Enabled = e != null && !_busy && !e.Disk.IsProtected && WipePlanner.IsAtaDrive(e.Disk, e.Smart);
        UpdatePlan();
    }

    WipeOptions CurrentOptions() => new()
    {
        Method = (WipeMethod)_method.SelectedIndex,
        Pattern = _pattern.SelectedIndex switch { 1 => OverwritePattern.Zeros, 2 => OverwritePattern.RandomThenZeros, _ => OverwritePattern.Random },
        Verify = _verify.SelectedIndex switch { 1 => VerifyMode.Full, 2 => VerifyMode.None, _ => VerifyMode.Sample },
        TrimAfterOverwrite = _trim.Checked,
        FallbackToOverwrite = _fallback.Checked,
        InitializeAfter = _init.Checked,
        VolumeLabel = _label.Text,
    };

    void UpdatePlan()
    {
        var e = Selected;
        if (e == null) { _plan.Text = "Select a drive above."; _btnWipe.Enabled = false; return; }
        var plan = WipePlanner.Plan(e.Disk, e.Smart, CurrentOptions());
        if (plan.Blocked != null)
        {
            _plan.ForeColor = Color.Firebrick;
            _plan.Text = plan.Blocked;
            _btnWipe.Enabled = false;
            return;
        }
        _plan.ForeColor = Color.FromArgb(40, 40, 40);
        _plan.Text = plan.Summary + (plan.Notes.Count > 0 ? "\n\n• " + string.Join("\n• ", plan.Notes) : "")
                     + (e.Smart == null ? "\n\n(Still reading SMART data; the plan may change.)" : "");
        _btnWipe.Enabled = !_busy && e.Smart != null;
    }

    // ---------- actions ----------

    void SaveHealth()
    {
        var e = Selected;
        if (e == null || BlockedInDemo()) return;
        var path = ReportWriter.SaveHealthReport(e.Disk, e.Smart);
        AppendLog($"Saved health report: {path}");
        Process.Start(new ProcessStartInfo(path) { UseShellExecute = true });
    }

    void InstallSmartmontools()
    {
        if (MessageBox.Show(this,
                "This opens a console window and installs smartmontools (free, open source) with:\n\n" +
                "    winget install --id smartmontools.smartmontools -e\n\nContinue?",
                "Install smartmontools", MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes) return;
        try
        {
            var p = Process.Start(new ProcessStartInfo("cmd.exe", "/c winget install --id smartmontools.smartmontools -e & pause") { UseShellExecute = true });
            p?.WaitForExit();
        }
        catch (Exception ex) { MessageBox.Show(this, ex.Message, "Install failed", MessageBoxButtons.OK, MessageBoxIcon.Error); }
        UpdateSmartctlStatus();
        _ = RefreshAsync();
    }

    void RecoverAta()
    {
        var e = Selected;
        if (e == null || e.Disk.IsProtected || BlockedInDemo()) return;
        if (MessageBox.Show(this,
                $"Remove the temporary ATA password (\"{AtaSecurity.TempPassword}\") from disk {e.Disk.Number} ({e.Disk.Model}, {e.Serial})?\n\n" +
                "Only needed if an ATA Secure Erase was interrupted. This doesn't erase anything.",
                "Recover ATA password", MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes) return;
        try
        {
            using var t = AtaTransport.ForDisk(e.Disk.Number, e.Disk.IsBridged);
            var (ok, detail) = AtaSecurity.Recover(t);
            AppendLog(detail);
            MessageBox.Show(this, detail, "Recover ATA password", MessageBoxButtons.OK, ok ? MessageBoxIcon.Information : MessageBoxIcon.Error);
        }
        catch (Exception ex) { MessageBox.Show(this, ex.Message, "Recover ATA password", MessageBoxButtons.OK, MessageBoxIcon.Error); }
    }

    async Task WipeSelectedAsync()
    {
        var e = Selected;
        if (e == null || _busy || BlockedInDemo()) return;
        var opt = CurrentOptions();
        var plan = WipePlanner.Plan(e.Disk, e.Smart, opt);
        if (plan.Blocked != null) { MessageBox.Show(this, plan.Blocked, "Can't wipe this drive", MessageBoxButtons.OK, MessageBoxIcon.Warning); return; }

        using (var dlg = new ConfirmDialog(e.Disk, e.Smart, plan, e.Serial))
            if (dlg.ShowDialog(this) != DialogResult.OK) return;

        SetBusy(true);
        _log.Clear();
        _wipeCts = new CancellationTokenSource();
        var progress = new Progress<WipeProgress>(ShowProgress);
        var before = e.Smart;
        WipeResult result;
        try
        {
            result = await Task.Run(() => WipeEngine.Run(e.Disk, before, opt, progress, s => BeginInvoke(() => AppendLog(s)), _wipeCts.Token));
        }
        finally
        {
            _wipeCts.Dispose();
            _wipeCts = null;
        }

        _phase.Text = "Reading SMART after wipe...";
        _progress.Style = ProgressBarStyle.Marquee;
        SmartData? after = null;
        try { after = await SmartReader.ReadAsync(e.Disk); } catch { }
        string report = ReportWriter.SaveWipeReport(e.Disk, before, after, opt, result);
        AppendLog($"Report saved: {report}");

        _progress.Style = ProgressBarStyle.Continuous;
        if (result.Success) _progress.Value = _progress.Maximum;
        _stats.Text = result.Success
            ? $"{result.MethodUsed} finished in {Format.Duration(result.Duration)}"
            : $"stopped after {Format.Duration(result.Duration)}";
        _phase.Text = result.Success ? "✔  Wipe complete" : result.Cancelled ? "Cancelled: drive partly wiped" : "✖  Wipe NOT completed";
        _phase.ForeColor = result.Success ? Color.ForestGreen : Color.Firebrick;
        SetBusy(false);

        var msg = result.Success
            ? $"Wipe complete.\n\nMethod: {result.MethodUsed} (NIST 800-88 {result.SanitizationLevel})\n" +
              (result.VerifySummary != null ? $"Verify: {result.VerifySummary}\n" : "") +
              (result.ChangeCheckSummary != null ? $"Before/after: {result.ChangeCheckSummary}\n" : "") +
              $"Time: {Format.Duration(result.Duration)}\n\nOpen the report?"
            : $"The wipe did NOT complete.\n\n{result.Error ?? result.VerifySummary ?? result.ChangeCheckSummary}\n\nOpen the report?";
        if (MessageBox.Show(this, msg, "DriveWipe", MessageBoxButtons.YesNo, result.Success ? MessageBoxIcon.Information : MessageBoxIcon.Error) == DialogResult.Yes)
            Process.Start(new ProcessStartInfo(report) { UseShellExecute = true });

        await RefreshAsync();
    }

    void ShowProgress(WipeProgress p)
    {
        _phase.ForeColor = SystemColors.ControlText;
        _phase.Text = p.Phase;
        if (p.Fraction is double f)
        {
            _progress.Style = ProgressBarStyle.Continuous;
            _progress.Value = (int)Math.Clamp(f * 1000, 0, 1000);
            _stats.Text = $"{f * 100:0.0}%   {Format.Bytes(p.BytesDone)} of {Format.Bytes(p.BytesTotal)}   {Format.Rate(p.BytesPerSecond)}   " +
                          $"elapsed {Format.Duration(p.Elapsed)}   remaining {(p.Eta is TimeSpan eta ? Format.Duration(eta) : "-")}";
        }
        else
        {
            _progress.Style = ProgressBarStyle.Marquee;
            _stats.Text = p.Elapsed > TimeSpan.Zero ? $"elapsed {Format.Duration(p.Elapsed)}" : "";
        }
    }

    void SetBusy(bool busy)
    {
        _busy = busy;
        _progress.Maximum = 1000;
        if (busy) { _progress.Value = 0; _phase.ForeColor = SystemColors.ControlText; _stats.Text = ""; }
        _btnCancel.Enabled = busy;
        _btnRefresh.Enabled = !busy;
        _list.Enabled = !busy;
        foreach (Control c in new Control[] { _method, _pattern, _verify, _trim, _fallback, _init, _label }) c.Enabled = !busy;
        UpdatePlan();
        OnSelectionChanged();
    }

    void AppendLog(string line) => _log.AppendText(line + Environment.NewLine);

    void OnClosing(object? sender, FormClosingEventArgs e)
    {
        if (!_busy) return;
        e.Cancel = true;
        MessageBox.Show(this,
            "A wipe is running. Cancel it first (overwrites can be cancelled; a drive's own secure erase can't be interrupted safely).",
            "DriveWipe", MessageBoxButtons.OK, MessageBoxIcon.Warning);
    }
}
