using System.Diagnostics;

namespace PCSweep;

public sealed class MainForm : Form
{
    readonly ComboBox _target = new() { DropDownStyle = ComboBoxStyle.DropDownList, Width = 260 };
    readonly Button _browse = new() { Text = "Folder…", AutoSize = true };
    readonly Button _scan = new() { Text = "Scan", AutoSize = true };
    readonly Button _cancel = new() { Text = "Cancel", AutoSize = true, Enabled = false };
    readonly Label _status = new() { AutoSize = true, Padding = new Padding(8, 6, 0, 0), ForeColor = Sunburst.TextSecondary };

    readonly TabControl _tabs = new() { Dock = DockStyle.Fill };
    readonly Sunburst _wheel = new() { Dock = DockStyle.Fill };
    readonly Label _crumb = new() { Dock = DockStyle.Top, Height = 28, Padding = new Padding(4, 6, 4, 0), Font = new Font("Segoe UI Semibold", 9.5f) };
    readonly Button _up = new() { Text = "◀ Up", Dock = DockStyle.Left, Width = 60 };
    readonly ListView _legend = MakeList(false, ("Name", 150), ("Size", 70), ("%", 50), ("Files", 70));
    readonly ImageList _swatches = new() { ImageSize = new Size(14, 14), ColorDepth = ColorDepth.Depth32Bit };

    readonly ListView _sugg = MakeList(true, ("Item", 340), ("Size", 70), ("Est. saving", 85), ("Action", 170), ("Notes", 300));
    readonly Button _findSugg = new() { Text = "Refresh suggestions", AutoSize = true };
    readonly Button _apply = new() { Text = "Clean up selected…", AutoSize = true, Enabled = false };
    readonly Label _suggTotal = new() { AutoSize = true, Padding = new Padding(8, 6, 0, 0) };

    readonly ListView _apps = MakeList(true, ("App", 300), ("Size", 75), ("Publisher", 180), ("Installed", 85), ("Location", 360));
    readonly Button _uninstall = new() { Text = "Uninstall selected…", AutoSize = true, Enabled = false };
    readonly Label _appsNote = new() { AutoSize = true, Padding = new Padding(8, 6, 0, 0), ForeColor = Sunburst.TextSecondary,
        Text = "Includes Microsoft Store and Xbox app games. Regular programs use their own uninstaller. Sizes are measured where possible." };
    
    readonly ListView _bin = MakeList(true, ("Item", 300), ("Size", 75), ("Deleted", 130), ("Was in", 440));
    readonly Button _emptyAll = new() { Text = "Empty bin…", AutoSize = true };
    readonly Button _emptySelected = new() { Text = "Empty selected items…", AutoSize = true, Enabled = false };
    readonly Label _binNote = new() { AutoSize = true, Padding = new Padding(8, 6, 0, 0), ForeColor = Sunburst.TextSecondary };

    readonly ListView _startup = MakeList(true, ("App", 240), ("Status", 80), ("Starts from", 170), ("Notes", 210), ("What runs", 460));
    readonly Button _disableStartup = new() { Text = "Disable selected", AutoSize = true, Enabled = false };
    readonly Button _enableStartup = new() { Text = "Enable selected", AutoSize = true, Enabled = false };
    readonly Label _startupNote = new() { AutoSize = true, Padding = new Padding(8, 6, 0, 0), ForeColor = Sunburst.TextSecondary };

    readonly TextBox _log = new() { Dock = DockStyle.Fill, Multiline = true, ReadOnly = true, ScrollBars = ScrollBars.Vertical, Font = new Font("Consolas", 9f), BackColor = Color.White };
    readonly ContextMenuStrip _ctx = new();
    readonly System.Windows.Forms.Timer _timer = new() { Interval = 250 };

    ScanResult? _scanResult;
    Scanner? _scanner;
    CancellationTokenSource? _cts;
    Node? _ctxNode;
    bool _busy;

    public MainForm()
    {
        Text = "PC Sweep";
        Width = 1250; Height = 800;
        MinimumSize = new Size(900, 600);
        Font = new Font("Segoe UI", 9f);
        BackColor = Sunburst.Surface;
        StartPosition = FormStartPosition.CenterScreen;

        // --- toolbar ---
        var bar = new FlowLayoutPanel { Dock = DockStyle.Top, Height = 40, Padding = new Padding(6), WrapContents = false };
        bar.Controls.AddRange(new Control[] { new Label { Text = "Scan:", AutoSize = true, Padding = new Padding(0, 6, 0, 0) }, _target, _browse, _scan, _cancel, _status });
        foreach (var d in DriveInfo.GetDrives().Where(d => d.DriveType == DriveType.Fixed && d.IsReady))
            _target.Items.Add($"{d.Name}  ({Fmt.Size(d.TotalSize - d.TotalFreeSpace)} used of {Fmt.Size(d.TotalSize)})");
        _target.Items.Add(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile));
        _target.SelectedIndex = 0;

        // --- Space tab ---
        var split = new SplitContainer { Dock = DockStyle.Fill, SplitterDistance = 700, FixedPanel = FixedPanel.None };
        split.Panel1.Controls.Add(_wheel);
        var crumbBar = new Panel { Dock = DockStyle.Top, Height = 30 };
        crumbBar.Controls.Add(_crumb); crumbBar.Controls.Add(_up);
        _crumb.Dock = DockStyle.Fill;
        _legend.SmallImageList = _swatches;
        _legend.Resize += (_, _) => FitLegend();
        split.Panel2.Controls.Add(_legend);
        split.Panel2.Controls.Add(crumbBar);
        var spaceTab = new TabPage("Space") { BackColor = Sunburst.Surface };
        spaceTab.Controls.Add(split);

        // --- Suggestions tab ---
        var sBar = new FlowLayoutPanel { Dock = DockStyle.Bottom, Height = 40, Padding = new Padding(6) };
        sBar.Controls.AddRange(new Control[] { _apply, _findSugg, _suggTotal });
        var suggTab = new TabPage("Suggestions");
        suggTab.Controls.Add(_sugg); suggTab.Controls.Add(sBar);

        // --- Apps tab ---
        var aBar = new FlowLayoutPanel { Dock = DockStyle.Bottom, Height = 40, Padding = new Padding(6) };
        aBar.Controls.AddRange(new Control[] { _uninstall, _appsNote });
        var appsTab = new TabPage("Apps");
        appsTab.Controls.Add(_apps); appsTab.Controls.Add(aBar);

        // --- Recycle Bin tab ---
        var rBar = new FlowLayoutPanel { Dock = DockStyle.Bottom, Height = 40, Padding = new Padding(6) };
        rBar.Controls.AddRange(new Control[] { _emptyAll, _emptySelected, _binNote });
        var rBinTab = new TabPage("Recycle Bin");
        rBinTab.Controls.Add(_bin); rBinTab.Controls.Add(rBar);

        // --- Startup tab ---
        var stBar = new FlowLayoutPanel { Dock = DockStyle.Bottom, Height = 40, Padding = new Padding(6) };
        stBar.Controls.AddRange(new Control[] { _disableStartup, _enableStartup, _startupNote });
        var startupTab = new TabPage("Startup");
        startupTab.Controls.Add(_startup); startupTab.Controls.Add(stBar);

        var logTab = new TabPage("Log");
        logTab.Controls.Add(_log);

        // (the debug modes in Program.cs refer to the first four tabs by position, so new tabs go after them)
        _tabs.TabPages.AddRange(new[] { spaceTab, suggTab, appsTab, rBinTab, startupTab, logTab });
        Controls.Add(_tabs);
        Controls.Add(bar);
        // Lists on hidden tabs have no window yet, and WinForms throws when reading their checkboxes; create them now.
        HandleCreated += (_, _) => { _ = _sugg.Handle; _ = _apps.Handle; _ = _legend.Handle; _ = _bin.Handle; _ = _startup.Handle; };
        Load += (_, _) => { split.SplitterDistance = (int)(split.Width * 0.58); };

        // --- context menu ---
        _ctx.Items.Add("Open in Explorer", null, (_, _) => { if (_ctxNode != null) Actions.OpenInExplorer(_ctxNode.FullPath); });
        _ctx.Items.Add("Move to Recycle Bin…", null, async (_, _) => await RecycleNode(_ctxNode));
        _ctx.Items.Add("Compress (LZX)…", null, async (_, _) => await CompressNode(_ctxNode));

        // --- events ---
        _browse.Click += (_, _) =>
        {
            using var dlg = new FolderBrowserDialog { Description = "Choose a folder to scan" };
            if (dlg.ShowDialog(this) == DialogResult.OK) { _target.Items.Add(dlg.SelectedPath); _target.SelectedIndex = _target.Items.Count - 1; }
        };
        _scan.Click += async (_, _) => await RunScan();
        _cancel.Click += (_, _) => _cts?.Cancel();
        _wheel.DrillRequested += n => Show(n);
        _wheel.UpRequested += () => { if (_wheel.Current?.Parent != null) Show(_wheel.Current.Parent); };
        _wheel.ContextRequested += (n, p) => { _ctxNode = n; _ctx.Show(_wheel, p); };
        _up.Click += (_, _) => { if (_wheel.Current?.Parent != null) Show(_wheel.Current.Parent); };
        _legend.DoubleClick += (_, _) => { if (_legend.SelectedItems.Count > 0 && _legend.SelectedItems[0].Tag is Node n && n.IsDir && n.Children != null) Show(n); };
        _legend.MouseClick += (_, e) =>
        {
            if (e.Button != MouseButtons.Right) return;
            var it = _legend.GetItemAt(e.X, e.Y);
            if (it?.Tag is Node n && n.IsReal) { _ctxNode = n; _ctx.Show(_legend, e.Location); }
        };
        _sugg.ItemChecked += (_, _) => UpdateSuggTotal();
        // Right-click a suggestion to tick or untick everything under the same heading (handy for a big folded group).
        var suggMenu = new ContextMenuStrip();
        suggMenu.Items.Add("Tick all in this group", null, (_, _) => TickGroup(true));
        suggMenu.Items.Add("Untick all in this group", null, (_, _) => TickGroup(false));
        suggMenu.Opening += (_, e) => e.Cancel = _busy || _sugg.FocusedItem?.Group == null;
        _sugg.ContextMenuStrip = suggMenu;
        _findSugg.Click += async (_, _) => await RunSuggestions();
        _apply.Click += async (_, _) => await ApplySuggestions();
        _apps.ItemChecked += (_, _) => _uninstall.Enabled = !_busy && Ticked(_apps).Any();
        _uninstall.Click += async (_, _) => await UninstallApps();
        _timer.Tick += (_, _) =>
        {
            if (_scanner != null)
                _status.Text = $"Scanning… {_scanner.FilesSeen:N0} files, {Fmt.Size(_scanner.BytesSeen)}  —  {Trim(_scanner.CurrentPath, 70)}";
        };
        _apps.ColumnClick += (_, e) => SortApps(e.Column);
        Shown += (_, _) => _ = LoadApps();
        _emptyAll.Click += async (_, _) => await EmptyBin();
        _emptySelected.Click += async (_, _) => await EmptySelectedBinItems();
        _bin.ItemChecked += (_, _) => UpdateBinButtons();
        // (the bin changes whenever anything is recycled, so re-read it each time its tab is opened)
        _tabs.SelectedIndexChanged += async (_, _) =>
        {
            if (_tabs.SelectedTab == rBinTab) await LoadBin();
            else if (_tabs.SelectedTab == startupTab) await LoadStartup();   // (Task Manager or an installer may have changed it)
        };
        _startup.ItemChecked += (_, _) => UpdateStartupButtons();
        _disableStartup.Click += async (_, _) => await SetStartup(false);
        _enableStartup.Click += async (_, _) => await SetStartup(true);
    }

    static ListView MakeList(bool checks, params (string, int)[] cols)
    {
        var lv = new ListView { Dock = DockStyle.Fill, View = View.Details, FullRowSelect = true, CheckBoxes = checks, HideSelection = false, BorderStyle = BorderStyle.None };
        float k; using (var g = Graphics.FromHwnd(IntPtr.Zero)) k = g.DpiX / 96f;
        foreach (var (t, w) in cols) lv.Columns.Add(t, (int)(w * k), t is "Size" or "%" or "Files" or "Est. saving" ? HorizontalAlignment.Right : HorizontalAlignment.Left);
        return lv;
    }
    // ListView.CheckedItems throws before the list's tab has been shown, so read Checked directly.
    static IEnumerable<ListViewItem> Ticked(ListView lv) => lv.Items.Cast<ListViewItem>().Where(i => i.Checked);
    static string Trim(string s, int n) => s.Length <= n ? s : "…" + s[^(n - 1)..];
    void Log(string s) { if (InvokeRequired) { BeginInvoke(() => Log(s)); return; } _log.AppendText($"[{DateTime.Now:HH:mm:ss}] {s}\r\n"); }

    string SelectedTarget()
    {
        var s = _target.SelectedItem?.ToString() ?? "C:\\";
        int i = s.IndexOf("  (", StringComparison.Ordinal);
        return i > 0 ? s[..i] : s;
    }

    void SetBusy(bool busy)
    {
        _busy = busy;
        _scan.Enabled = _browse.Enabled = _target.Enabled = _findSugg.Enabled = !busy;
        _apply.Enabled = !busy && Ticked(_sugg).Any();
        _uninstall.Enabled = !busy && Ticked(_apps).Any();
        UpdateBinButtons();
        UpdateStartupButtons();
        foreach (ToolStripItem it in _ctx.Items) it.Enabled = !busy || it.Text == "Open in Explorer";
    }

    // ================= Scanning =================
    async Task RunScan()
    {
        var target = SelectedTarget();
        _cts = new CancellationTokenSource();
        _scanner = new Scanner();
        SetBusy(true); _cancel.Enabled = true; _timer.Start();
        var sw = Stopwatch.StartNew();
        Log($"Scanning {target}");
        try
        {
            var sc = _scanner; var ct = _cts.Token;
            var r = await Task.Run(() => sc.Scan(target, ct));
            _scanResult = r;
            Show(r.Root);
            var msg = _cts.IsCancellationRequested ? "Scan cancelled (partial results)" : "Scan complete";
            _status.Text = $"{msg}: {r.Root.FileCount:N0} files, {Fmt.Size(r.Root.Size)} in {sw.Elapsed.TotalSeconds:0}s";
            Log(_status.Text);
        }
        catch (Exception ex) { Log("Scan failed: " + ex); _status.Text = "Scan failed: " + ex.Message; }
        finally { _timer.Stop(); _scanner = null; _cancel.Enabled = false; SetBusy(false); }
        _ = LoadApps();
        await RunSuggestions();
    }

#if DEBUG
    public bool Busy => _busy;
    public string StatusText => _status.Text + "\n---log---\n" + _log.Text;
    public void DebugTickAllAndApply() { foreach (ListViewItem it in _sugg.Items) it.Checked = true; _tabs.SelectedIndex = 1; _apply.PerformClick(); }
    public bool DebugApplyEnabled => _apply.Enabled;
    public IEnumerable<string> DebugSuggRows() => _sugg.Items.Cast<ListViewItem>().Select(i => $"{i.Text} | action: {i.SubItems[3].Text} | ticked: {i.Checked} | group: {i.Group?.Header}")
        .Append($"({_sugg.Items.Count} row(s) left, groups: {string.Join("; ", _sugg.Groups.Cast<ListViewGroup>().Select(g => g.Header))})");
    public void DebugShowBin() => _tabs.SelectedIndex = 3;
    public IEnumerable<string> DebugBinRows() => _bin.Items.Cast<ListViewItem>().Select(i => i.Text);
    public string DebugLog => _log.Text;
    public void DebugClickScan(string folder, int tab) { _target.Items.Add(folder); _target.SelectedIndex = _target.Items.Count - 1; _tabs.SelectedIndex = tab; _scan.PerformClick(); }
#endif
    /// Used by the --render-form diagnostic mode.
    public void ShowResult(ScanResult r, List<Suggestion> s, int tab)
    {
        _scanResult = r; Show(r.Root); FillSuggestions(s); _appList = AppInventory.LoadAll(r); FillApps(); _tabs.SelectedIndex = tab;
        if (s.Count > 0) _sugg.Items[0].Checked = true;
    }

    void FitLegend()
    {
        if (_legend.Columns.Count < 4) return;
        int fixedW = _legend.Columns[1].Width + _legend.Columns[2].Width + _legend.Columns[3].Width + SystemInformation.VerticalScrollBarWidth + 4;
        _legend.Columns[0].Width = Math.Max(120, _legend.ClientSize.Width - fixedW);
    }

    void Show(Node n)
    {
        _wheel.Current = n;
        var parts = new List<string>();
        for (var x = n; x != null; x = x.Parent) parts.Insert(0, x.Parent == null ? x.FullPath.TrimEnd('\\') : x.Name);
        _crumb.Text = string.Join("  ›  ", parts);
        _up.Enabled = n.Parent != null;

        _legend.BeginUpdate();
        _legend.Items.Clear(); _swatches.Images.Clear();
        long total = Sunburst.Total(n);
        foreach (var (ch, col) in Sunburst.ChildColors(n).Take(500))
        {
            var bmp = new Bitmap(14, 14);
            using (var g = Graphics.FromImage(bmp)) { g.Clear(Color.Transparent); using var b = new SolidBrush(col); g.FillRectangle(b, 1, 1, 12, 12); }
            _swatches.Images.Add(bmp);
            string icon = ch.Kind switch { NodeKind.Directory => "📁 ", NodeKind.File => "", _ => "" };
            var it = new ListViewItem(icon + ch.Name, _swatches.Images.Count - 1) { Tag = ch };
            it.SubItems.Add(Fmt.Size(ch.Size));
            it.SubItems.Add(total > 0 ? $"{100.0 * ch.Size / total:0.0}%" : "");
            it.SubItems.Add(ch.IsReal || ch.Kind == NodeKind.SmallFiles ? ch.FileCount.ToString("N0") : "");
            if (ch.Kind is NodeKind.FreeSpace or NodeKind.Unscanned or NodeKind.SmallFiles) it.ForeColor = Sunburst.TextSecondary;
            _legend.Items.Add(it);
        }
        _legend.EndUpdate();
        FitLegend();
    }

    // ================= Suggestions =================
    async Task RunSuggestions()
    {
        SetBusy(true);
        _cts = new CancellationTokenSource(); _cancel.Enabled = true;
        _status.Text = "Looking for things to clean up…";
        try
        {
            var scan = _scanResult; var ct = _cts.Token;
            var list = await Task.Run(() => SuggestionEngine.Build(scan, s => BeginInvoke(() => _status.Text = "Checking " + Trim(s, 100)), ct));
            FillSuggestions(list);
            long tot = list.Sum(s => s.EstSaving);
            _status.Text = $"{list.Count} suggestions — up to {Fmt.Size(tot)} could be freed. See the Suggestions tab.";
        }
        catch (Exception ex) { _status.Text = "Suggestions failed: " + ex.Message; }
        finally { _cancel.Enabled = false; SetBusy(false); }
    }

    void FillSuggestions(List<Suggestion> list)
    {
        _sugg.BeginUpdate();
        _sugg.Items.Clear(); _sugg.Groups.Clear();
        // One group per category, except that a folder holding lots of duplicates gets a group of its own, folded shut.
        foreach (var grp in list.GroupBy(s => (s.Category, s.BulkFolder))
                     .OrderBy(g => g.Key.Category is "Compress" ? 5 : g.Key.Category is "Large old files" ? 4 : g.Key.BulkFolder.Length > 0 ? 3 : g.Key.Category is "Duplicate files" ? 2 : g.Key.Category is "Old downloads" ? 1 : 0)
                     .ThenByDescending(g => g.Sum(s => s.EstSaving)))
        {
            bool bulk = grp.Key.BulkFolder.Length > 0;
            var info = new GroupInfo(grp.Key.Category, grp.Key.BulkFolder)
            {
                Listed = grp.Count(),
                Total = bulk ? grp.First().BulkCount : grp.Count(),
                Bytes = bulk ? grp.First().BulkBytes : grp.Sum(s => s.EstSaving)
            };
            var g = new ListViewGroup(GroupHeader(info)) { Tag = info };
            g.CollapsedState = bulk ? ListViewGroupCollapsedState.Collapsed : ListViewGroupCollapsedState.Expanded;
            _sugg.Groups.Add(g);
            foreach (var s in grp.OrderByDescending(s => s.EstSaving))
            {
                var it = new ListViewItem(s.Title, g) { Tag = s, ToolTipText = s.Path };
                it.SubItems.Add(Fmt.Size(s.Size));
                it.SubItems.Add((s.Action == ActionKind.Compress ? "~" : "") + Fmt.Size(s.EstSaving));
                it.SubItems.Add(s.ActionText);
                it.SubItems.Add(s.Note);
                _sugg.Items.Add(it);
            }
        }
        _sugg.ShowItemToolTips = true;
        _sugg.EndUpdate();
        UpdateSuggTotal();
    }

    /// What a suggestion group's heading counts. Total and Bytes cover everything found, which for a folded folder can
    /// be more than the rows listed; all three go down as rows are cleaned up.
    sealed class GroupInfo(string category, string bulkFolder)
    {
        public string Category = category, BulkFolder = bulkFolder;
        public int Listed, Total;
        public long Bytes;
    }

    static string GroupHeader(GroupInfo i)
    {
        if (i.BulkFolder.Length == 0) return $"{i.Category}  —  {Fmt.Size(i.Bytes)}";
        var folder = i.BulkFolder.Replace(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "~");
        return $"Duplicate files in {folder}  —  {i.Total:N0} extra copies, {Fmt.Size(i.Bytes)}  " +
               (i.Listed < i.Total ? $"(double-click to open; largest {i.Listed:N0} listed)" : "(double-click to open)");
    }

    /// Takes a cleaned-up suggestion off the list and updates its group's heading (an empty group disappears).
    void RemoveSuggestionRow(ListViewItem it)
    {
        var g = it.Group; var s = (Suggestion)it.Tag!;
        _sugg.Items.Remove(it);
        if (g?.Tag is not GroupInfo info) return;
        info.Listed--; info.Total--; info.Bytes -= s.EstSaving;
        if (info.Listed <= 0) _sugg.Groups.Remove(g); else g.Header = GroupHeader(info);
    }

    void TickGroup(bool ticked)
    {
        if (_sugg.FocusedItem?.Group is not ListViewGroup g) return;
        _sugg.BeginUpdate();
        foreach (ListViewItem it in g.Items) it.Checked = ticked;
        _sugg.EndUpdate();
    }

    void UpdateSuggTotal()
    {
        var sel = Ticked(_sugg).Select(i => (Suggestion)i.Tag!).ToList();
        _suggTotal.Text = sel.Count == 0 ? "Tick the items you want to clean up." : $"{sel.Count} selected — about {Fmt.Size(sel.Sum(s => s.EstSaving))}";
        _apply.Enabled = !_busy && sel.Count > 0;
    }

    async Task ApplySuggestions()
    {
        var items = Ticked(_sugg).ToList();
        var sel = items.Select(i => (Suggestion)i.Tag!).ToList();
        if (sel.Count == 0) return;
        var summary = string.Join("\n", sel.Take(25).Select(s => $"• {s.ActionText}: {s.Title} ({Fmt.Size(s.Size)})"));
        if (sel.Count > 25) summary += $"\n…and {sel.Count - 25} more";
        bool recycles = sel.Any(s => s.Action == ActionKind.Recycle);
        var msg = $"PC Sweep will do the following:\n\n{summary}\n\nEstimated space freed: {Fmt.Size(sel.Sum(s => s.EstSaving))}" +
                  (recycles ? "\n\nNote: files moved to the Recycle Bin still use space until you empty it." : "") +
                  "\n\nContinue?";
        if (MessageBox.Show(this, msg, "Confirm clean-up", MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2) != DialogResult.Yes) return;

        SetBusy(true);
        _cts = new CancellationTokenSource(); _cancel.Enabled = true; var ct = _cts.Token;
        long freedTotal = 0, recycledTotal = 0;   // (recycled files still use space until the Recycle Bin is emptied)
        // A file kept as "the remaining copy" of a duplicate can also be ticked under Old downloads or Large old files.
        // Removing it there as well would leave no copy at all, so it is skipped.
        var keepers = new HashSet<string>(sel.Where(s => s.KeepPath.Length > 0).Select(s => s.KeepPath), StringComparer.OrdinalIgnoreCase);
        try
        {
            foreach (var (s, it) in sel.Zip(items))
            {
                if (ct.IsCancellationRequested) { Log("Clean-up cancelled"); break; }
                if (s.KeepPath.Length == 0 && keepers.Contains(s.Path))
                {
                    Log($"Kept {s.Path}: it is the remaining copy of a duplicate removed in this clean-up");
                    it.SubItems[3].Text = "Kept (last copy of a duplicate)";
                    continue;
                }
                _status.Text = $"{s.ActionText}: {Trim(s.Path, 80)}";
                try
                {
                    long freed = await Task.Run(() => Execute(s, ct));
                    freedTotal += freed;
                    if (s.Action == ActionKind.Recycle) recycledTotal += s.Size;
                    Log(s.Action == ActionKind.Recycle ? $"OK  Moved to Recycle Bin: {s.Path}  ({Fmt.Size(s.Size)}; freed once the bin is emptied)"
                                                        : $"OK  {s.ActionText}: {s.Path}  ({Fmt.Size(freed)} freed)");
                    if (s.Action == ActionKind.DeleteContents && freed == 0)
                        it.SubItems[3].Text = "Nothing removed (needs admin or in use)";
                    else if (s.Action != ActionKind.DiskCleanup) RemoveSuggestionRow(it);   // done: the status line and Log say what happened
                }
                catch (OperationCanceledException) { Log($"Cancelled: {s.Path}"); it.SubItems[3].Text = "Cancelled"; }
                catch (Exception ex) { Log($"ERR {s.ActionText}: {s.Path}: {ex.Message}"); it.SubItems[3].Text = "Failed — see Log"; }
            }
            var parts = new List<string>();
            if (freedTotal > 0 || recycledTotal == 0) parts.Add($"About {Fmt.Size(freedTotal)} freed.");
            if (recycledTotal > 0) parts.Add($"{Fmt.Size(recycledTotal)} moved to the Recycle Bin - empty it on the Recycle Bin tab to free that space.");
            _status.Text = "Done. " + string.Join(" ", parts);
        }
        finally { _cancel.Enabled = false; SetBusy(false); UpdateSuggTotal(); }
    }

    long Execute(Suggestion s, CancellationToken ct)
    {
        switch (s.Action)
        {
            case ActionKind.DeleteContents:
                return Actions.DeleteContents(s.Path, Log, s.MinAgeDays > 0 ? DateTime.UtcNow.AddDays(-s.MinAgeDays) : null);
            case ActionKind.Recycle:
                if (s.KeepPath.Length > 0) Actions.RecycleDuplicate(s.Path, s.LastWrite, s.KeepPath, s.KeepLastWrite);
                else Actions.Recycle(s.Path);
                return 0; // still in the bin
            case ActionKind.EmptyRecycleBin:
                var before = Actions.RecycleBinInfo().size; Actions.EmptyRecycleBin(); return before - Actions.RecycleBinInfo().size;
            case ActionKind.DiskCleanup:
                Process.Start(new ProcessStartInfo("cleanmgr.exe") { UseShellExecute = true }); return 0;
            case ActionKind.Compress:
                return CompressAndMeasure(s.Path, ct);
        }
        return 0;
    }

    long CompressAndMeasure(string path, CancellationToken ct)
    {
        long before = File.Exists(path) ? Scanner.OnDiskSize(path, new FileInfo(path).Length) : Scanner.QuickSize(path).bytes;
        Actions.Compress(path, Log, ct);
        long after = File.Exists(path) ? Scanner.OnDiskSize(path, new FileInfo(path).Length) : Scanner.QuickSize(path).bytes;
        Log($"    compressed {path}: {Fmt.Size(before)} → {Fmt.Size(after)}");
        return Math.Max(0, before - after);
    }

    // ================= Context-menu actions on the wheel =================
    async Task RecycleNode(Node? n)
    {
        if (n == null || !n.IsReal) return;
        if (Safety.DeleteBlockReason(n.FullPath) is string why)
        { MessageBox.Show(this, $"PC Sweep won't delete this:\n{n.FullPath}\n\nReason: {why}", "Protected", MessageBoxButtons.OK, MessageBoxIcon.Information); return; }
        var warn = await Task.Run(() => new Places().Warning(n.FullPath));
        if (MessageBox.Show(this, $"Move to the Recycle Bin?\n\n{n.FullPath}\n{Fmt.Size(n.Size)}, {n.FileCount:N0} file(s)\n\n" +
                (warn != null ? $"⚠ {warn}\n\n" : "") + "Space is freed once you empty the Recycle Bin.",
                "Confirm", MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2) != DialogResult.Yes) return;
        SetBusy(true);
        try
        {
            await Task.Run(() => Actions.Recycle(n.FullPath));
            Log($"Recycled {n.FullPath} ({Fmt.Size(n.Size)})");
            RemoveFromTree(n);
        }
        catch (Exception ex) { Log($"ERR recycle {n.FullPath}: {ex.Message}"); MessageBox.Show(this, ex.Message, "Couldn't recycle", MessageBoxButtons.OK, MessageBoxIcon.Error); }
        finally { SetBusy(false); }
    }

    async Task CompressNode(Node? n)
    {
        if (n == null || !n.IsReal) return;
        if (Safety.CompressBlockReason(n.FullPath) is string why)
        { MessageBox.Show(this, $"PC Sweep won't compress this:\n{n.FullPath}\n\nReason: {why}", "Protected", MessageBoxButtons.OK, MessageBoxIcon.Information); return; }
        var warn = await Task.Run(() => new Places().Warning(n.FullPath));
        if (MessageBox.Show(this, $"Compress with Windows' built-in LZX compression?\n\n{n.FullPath}\n{Fmt.Size(n.Size)} ({Fmt.Size(n.Compressible)} compressible)\n\n" +
                (warn != null ? $"⚠ {warn}\n\n" : "") +
                "Files stay usable as normal, but opening them takes a little more CPU. Best for old personal files that rarely change. " +
                "Files that get rewritten (updates, saves, builds) lose their compression. Large folders can take a while.",
                "Confirm", MessageBoxButtons.YesNo, MessageBoxIcon.Question, MessageBoxDefaultButton.Button2) != DialogResult.Yes) return;
        SetBusy(true);
        _cts = new CancellationTokenSource(); _cancel.Enabled = true; var ct = _cts.Token;
        _status.Text = $"Compressing {Trim(n.FullPath, 80)}… (Cancel stops it; files already done stay compressed)";
        try
        {
            long freed = await Task.Run(() => CompressAndMeasure(n.FullPath, ct));
            _status.Text = $"Compressed {n.Name}: saved {Fmt.Size(freed)}";
            AdjustSize(n, -freed);
        }
        catch (OperationCanceledException) { _status.Text = "Compression cancelled. Re-scan to see the current sizes."; }
        catch (Exception ex) { Log($"ERR compress {n.FullPath}: {ex.Message}"); _status.Text = "Compression failed — see Log"; }
        finally { _cancel.Enabled = false; SetBusy(false); }
    }

    void RemoveFromTree(Node n)
    {
        AdjustSize(n, -n.Size);
        n.Parent?.Children?.Remove(n);
        if (_wheel.Current == n || IsAncestor(n, _wheel.Current)) Show(n.Parent!); else Show(_wheel.Current!);
    }
    static bool IsAncestor(Node a, Node? b) { for (var x = b; x != null; x = x.Parent) if (x == a) return true; return false; }
    void AdjustSize(Node n, long delta)
    {
        for (var x = n; x != null; x = x.Parent) x.Size += delta;
        if (_wheel.Current != null) Show(_wheel.Current);
    }

    // ================= Apps =================
    List<InstalledApp> _appList = new();
    int _appSortCol = 1;

    int _appLoads;
    async Task LoadApps()
    {
        // Listing Store/Xbox apps takes a few seconds, so do it off the UI thread.
        int mine = ++_appLoads;
        var scan = _scanResult;
        try
        {
            var list = await Task.Run(() => AppInventory.LoadAll(scan, m => BeginInvoke(() => Log(m))));
            if (mine != _appLoads) return; // a newer load started meanwhile
            _appList = list;
        }
        catch (Exception ex) { Log("App list failed: " + ex.Message); }
        FillApps();
    }

    void SortApps(int col)
    {
        _appSortCol = col; FillApps();
    }

    void FillApps()
    {
        IEnumerable<InstalledApp> q = _appSortCol switch
        {
            0 => _appList.OrderBy(a => a.Name),
            2 => _appList.OrderBy(a => a.Publisher),
            3 => _appList.OrderByDescending(a => a.InstallDate),
            4 => _appList.OrderBy(a => a.InstallLocation),
            _ => _appList.OrderByDescending(a => a.Size)
        };
        _apps.BeginUpdate(); _apps.Items.Clear();
        foreach (var a in q)
        {
            var it = new ListViewItem(a.Name) { Tag = a };
            it.SubItems.Add(a.Size > 0 ? Fmt.Size(a.Size) : "?");
            it.SubItems.Add(a.Publisher);
            it.SubItems.Add(a.InstallDate?.ToString("yyyy-MM-dd") ?? "");
            it.SubItems.Add(a.InstallLocation);
            _apps.Items.Add(it);
        }
        _apps.EndUpdate();
    }

    async Task UninstallApps()
    {
        var sel = Ticked(_apps).Select(i => (InstalledApp)i.Tag!).ToList();
        if (sel.Count == 0) return;
        var msg = "These apps will be uninstalled one at a time:\n\n" +
                  string.Join("\n", sel.Select(a => $"• {a.Name} ({(a.Size > 0 ? Fmt.Size(a.Size) : "size unknown")}){(a.IsStoreApp ? " - Store/Xbox app, removed directly" : "")}")) +
                  (sel.Any(a => !a.IsStoreApp) ? "\n\nFor regular programs, follow each uninstaller's prompts." : "") +
                  (sel.Any(a => a.IsStoreApp) ? "\n\nStore/Xbox apps are removed without further prompts. Their saves usually stay in the cloud, but local data is removed." : "") +
                  "\n\nContinue?";
        if (MessageBox.Show(this, msg, "Confirm uninstall", MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2) != DialogResult.Yes) return;
        SetBusy(true);
        try
        {
            foreach (var a in sel)
            {
                try
                {
                    if (a.IsStoreApp)
                    {
                        _status.Text = $"Removing {a.Name}… (large games can take a minute)";
                        await Actions.RemoveStoreApp(a.PackageFullName);
                        Log($"Removed {a.Name} ({a.PackageFullName})");
                        continue;
                    }
                    _status.Text = $"Waiting for {a.Name} uninstaller…";
                    using var p = Actions.LaunchUninstaller(a.UninstallString);
                    if (p != null) await p.WaitForExitAsync();
                    Log($"Uninstaller for {a.Name} finished");
                }
                catch (Exception ex) { Log($"ERR uninstall {a.Name}: {ex.Message}"); }
            }
        }
        finally { SetBusy(false); _status.Text = "Uninstall finished. Re-scan to update the wheel."; _ = LoadApps(); }
    }

    // ================= Recycle Bin =================
    List<Actions.RecycledItem> _binItems = new();

    async Task LoadBin()
    {
        _binNote.Text = "Reading the Recycle Bin…";
        try { _binItems = await Task.Run(Actions.ListRecycleBin); }
        catch (Exception ex) { Log("Couldn't read the Recycle Bin: " + ex.Message); _binItems = new(); }
        FillBin();
    }

    void FillBin()
    {
        _bin.BeginUpdate(); _bin.Items.Clear();
        foreach (var r in _binItems)
        {
            var it = new ListViewItem(r.Name) { Tag = r, ToolTipText = r.OriginalPath };
            it.SubItems.Add(Fmt.Size(r.Size));
            it.SubItems.Add(r.Deleted.ToString("yyyy-MM-dd HH:mm"));
            it.SubItems.Add(r.From);
            _bin.Items.Add(it);
        }
        _bin.ShowItemToolTips = true;
        _bin.EndUpdate();
        _binNote.Text = _binItems.Count == 0 ? "The Recycle Bin is empty."
            : $"{_binItems.Count:N0} item(s), {Fmt.Size(_binItems.Sum(r => r.Size))}. Tick items to delete just those.";
        UpdateBinButtons();
    }

    void UpdateBinButtons()
    {
        _emptyAll.Enabled = !_busy;
        _emptySelected.Enabled = !_busy && Ticked(_bin).Any();
    }

    async Task EmptyBin()
    {
        var (size, items) = Actions.RecycleBinInfo();
        if (items == 0) { _status.Text = "The Recycle Bin is already empty."; await LoadBin(); return; }
        if (MessageBox.Show(this, $"Permanently delete everything in the Recycle Bin?\n\n{items:N0} item(s), {Fmt.Size(size)}\n\nThis can't be undone.",
                "Empty Recycle Bin", MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2) != DialogResult.Yes) return;
        SetBusy(true);
        try
        {
            await Task.Run(Actions.EmptyRecycleBin);
            var after = Actions.RecycleBinInfo();
            long freed = size - after.size;
            if (after.items > 0)
            {
                Log($"Emptied the Recycle Bin partly: {after.items:N0} item(s) ({Fmt.Size(after.size)}) are still there, probably in use ({Fmt.Size(freed)} freed)");
                _status.Text = $"{after.items:N0} item(s) couldn't be removed - see Log. {Fmt.Size(freed)} freed.";
            }
            else
            {
                Log($"Emptied the Recycle Bin ({Fmt.Size(freed)} freed)");
                _status.Text = $"Recycle Bin emptied: {Fmt.Size(freed)} freed.";
            }
        }
        catch (Exception ex) { Log("ERR empty Recycle Bin: " + ex.Message); _status.Text = "Couldn't empty the Recycle Bin - see Log."; }
        finally { SetBusy(false); await LoadBin(); }
    }

    async Task EmptySelectedBinItems()
    {
        var sel = Ticked(_bin).Select(i => (Actions.RecycledItem)i.Tag!).ToList();
        if (sel.Count == 0) return;
        var summary = string.Join("\n", sel.Take(20).Select(r => $"• {r.Name} ({Fmt.Size(r.Size)})"));
        if (sel.Count > 20) summary += $"\n…and {sel.Count - 20} more";
        if (MessageBox.Show(this, $"Permanently delete these from the Recycle Bin?\n\n{summary}\n\nTotal: {Fmt.Size(sel.Sum(r => r.Size))}. This can't be undone.",
                "Delete selected items", MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2) != DialogResult.Yes) return;
        SetBusy(true);
        long freed = 0; int failed = 0;
        try
        {
            foreach (var r in sel)
            {
                _status.Text = $"Deleting {Trim(r.Name, 80)}…";
                try { freed += await Task.Run(() => Actions.DeleteRecycled(r)); Log($"Deleted from Recycle Bin: {r.OriginalPath} ({Fmt.Size(r.Size)})"); }
                catch (Exception ex) { failed++; Log($"ERR delete {r.OriginalPath} from Recycle Bin: {ex.Message}"); }
            }
            _status.Text = $"Deleted {sel.Count - failed} item(s), {Fmt.Size(freed)} freed" + (failed > 0 ? $"; {failed} couldn't be deleted - see Log." : ".");
        }
        finally { SetBusy(false); await LoadBin(); }
    }

    // ================= Startup apps =================
    async Task LoadStartup()
    {
        _startupNote.Text = "Reading startup apps…";
        List<StartupItem> list;
        try { list = await Task.Run(StartupApps.List); }
        catch (Exception ex) { Log("Couldn't read startup apps: " + ex.Message); list = new(); }
        bool admin = StartupApps.IsAdmin;

        _startup.BeginUpdate(); _startup.Items.Clear();
        foreach (var s in list)
        {
            var it = new ListViewItem(s.Name) { Tag = s, ToolTipText = s.Command };
            it.SubItems.Add(s.Enabled ? "Enabled" : "Disabled");
            it.SubItems.Add(s.SourceText);
            it.SubItems.Add(s.Locked ? "Set by policy - can't be changed" : s.NeedsAdmin && !admin ? "Needs Run as administrator to change" : "");
            it.SubItems.Add(s.Command);
            if (!s.Enabled) it.ForeColor = Color.Gray;
            _startup.Items.Add(it);
        }
        _startup.ShowItemToolTips = true;
        _startup.EndUpdate();
        _startupNote.Text = $"{list.Count(s => s.Enabled)} of {list.Count} start at sign-in. Disabling only switches an item off, like Task Manager; nothing is removed.";
        UpdateStartupButtons();
    }

    void UpdateStartupButtons()
    {
        var sel = Ticked(_startup).Select(i => (StartupItem)i.Tag!).ToList();
        _disableStartup.Enabled = !_busy && sel.Any(s => s.Enabled);
        _enableStartup.Enabled = !_busy && sel.Any(s => !s.Enabled);
    }

    async Task SetStartup(bool enable)
    {
        // Only the ticked items that aren't already in the wanted state.
        var sel = Ticked(_startup).Select(i => (StartupItem)i.Tag!).Where(s => s.Enabled != enable).ToList();
        if (sel.Count == 0) return;
        string did = enable ? "Enabled" : "Disabled";
        int failed = 0;
        SetBusy(true);
        try
        {
            foreach (var s in sel)
            {
                try { StartupApps.SetEnabled(s, enable); Log($"{did} startup item: {s.Name} [{s.SourceText}] {s.Command}"); }
                catch (Exception ex) { failed++; Log($"ERR startup item {s.Name}: {ex.Message}"); }
            }
            _status.Text = $"{did} {sel.Count - failed} startup item(s)" + (failed > 0 ? $"; {failed} couldn't be changed - see Log." : ". Takes effect next time you sign in.");
        }
        finally { SetBusy(false); await LoadStartup(); }
    }
}
