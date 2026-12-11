namespace PCSweep;

static class Program
{
    [STAThread]
    static int Main(string[] args)
    {
        ApplicationConfiguration.Initialize();
        Application.SetUnhandledExceptionMode(UnhandledExceptionMode.CatchException);
        Application.ThreadException += (_, e) =>
        {
#if DEBUG
            File.AppendAllText(Path.Combine(Path.GetTempPath(), "pcsweep-debug.log"), e.Exception + "\n");
#endif
            MessageBox.Show("Something went wrong:\n\n" + e.Exception.Message, "PC Sweep", MessageBoxButtons.OK, MessageBoxIcon.Error);
        };
        // Hidden diagnostic modes:
        //   --render <folder> <out.png> [drillPath]   scan and save the wheel as an image
        //   --report <folder> <out.txt>               scan and write totals + suggestions
        if (args.Length >= 3 && args[0] == "--render")
        {
            var r = new Scanner().Scan(args[1], CancellationToken.None);
            using var form = new Form { Width = 900, Height = 900 };
            var w = new Sunburst { Dock = DockStyle.Fill };
            form.Controls.Add(w);
            form.CreateControl();
            w.Current = args.Length >= 4 ? r.Root.Find(args[3]) ?? r.Root : r.Root;
            using var bmp = new Bitmap(w.Width, w.Height);
            w.DrawToBitmap(bmp, new Rectangle(0, 0, w.Width, w.Height));
            bmp.Save(args[2]);
            return 0;
        }
#if DEBUG
        if (args.Length >= 4 && args[0] == "--render-form")
        {
            var r = new Scanner().Scan(args[1], CancellationToken.None);
            var sugg = SuggestionEngine.Build(r, _ => { }, CancellationToken.None);
            for (int tab = 0; tab < 3; tab++)
            {
                using var f = new MainForm { StartPosition = FormStartPosition.Manual, Location = new Point(-3000, 0) };
                f.Show(); f.ShowResult(r, sugg, tab); Application.DoEvents();
                using var bmp = new Bitmap(f.Width, f.Height);
                f.DrawToBitmap(bmp, new Rectangle(0, 0, f.Width, f.Height));
                bmp.Save(args[2] + $".tab{tab}.png");
                f.Close();
            }
            return 0;
        }
        if (args.Length >= 3 && args[0] == "--report")
        {
            var sw = System.Diagnostics.Stopwatch.StartNew();
            var r = new Scanner().Scan(args[1], CancellationToken.None);
            var lines = new List<string>
            {
                $"Root {r.Root.FullPath}: {r.Root.Size} bytes ({Fmt.Size(r.Root.Size)}), {r.Root.FileCount} files, {sw.Elapsed.TotalSeconds:0.0}s, " +
                $"peak working set {Fmt.Size(System.Diagnostics.Process.GetCurrentProcess().PeakWorkingSet64)}"
            };
            foreach (var c in r.Root.Children ?? new()) lines.Add($"  {c.Kind,-10} {Fmt.Size(c.Size),10}  {c.Name}");
            lines.Add("Suggestions:");
            var sw2 = System.Diagnostics.Stopwatch.StartNew(); var plog = new List<string>();
            var built = SuggestionEngine.Build(r, m => { plog.Add($"  {sw2.Elapsed.TotalSeconds,6:0.0}s {m}"); File.WriteAllLines(args[2] + ".progress", plog); }, CancellationToken.None);
            lines.AddRange(plog);
            foreach (var s in built)
                lines.Add($"  [{s.Category}] {s.ActionText}: {s.Path}  size={Fmt.Size(s.Size)} save={Fmt.Size(s.EstSaving)}  {s.Note}");
            var sw3 = System.Diagnostics.Stopwatch.StartNew();
            var allApps = AppInventory.LoadAll(r, lines.Add);
            lines.Add($"Apps: {allApps.Count} ({allApps.Count(a => a.IsStoreApp)} Store/Xbox) in {sw3.Elapsed.TotalSeconds:0.0}s. Top 15:");
            foreach (var a in allApps.Take(15)) lines.Add($"  {Fmt.Size(a.Size),10} ({a.SizeSource}) {a.Name}");
            lines.Add("Store/Xbox apps:");
            foreach (var a in allApps.Where(a => a.IsStoreApp)) lines.Add($"  {Fmt.Size(a.Size),10} {a.Name}  [{a.Publisher}]  {a.InstallLocation}  {a.InstallDate:yyyy-MM-dd}");
            File.WriteAllLines(args[2], lines);
            return 0;
        }
        if (args.Length >= 3 && args[0] == "--selftest")
        {
            // Exercises the destructive actions on a throwaway tree only.
            var d = args[1]; var o = new List<string>();
            void T(string name, Func<object?> f) { try { o.Add($"{name}: {f()}"); } catch (Exception ex) { o.Add($"{name}: EXC {ex.GetType().Name} {ex.Message}"); } }
            T("before text", () => Scanner.QuickSize(Path.Combine(d, "text")).bytes);
            T("compress text", () => { Actions.Compress(Path.Combine(d, "text"), null, CancellationToken.None); return "ok"; });
            T("after text", () => Scanner.QuickSize(Path.Combine(d, "text")).bytes);
            T("deleteContents other (has junction to big)", () => Actions.DeleteContents(Path.Combine(d, "other")));
            T("big/movie.mp4 survives junction delete", () => File.Exists(Path.Combine(d, "big", "movie.mp4")));
            T("recycle movie", () => { Actions.Recycle(Path.Combine(d, "big", "movie.mp4")); return File.Exists(Path.Combine(d, "big", "movie.mp4")) ? "STILL THERE" : "gone"; });
            foreach (var p in new[] { @"C:\", @"C:\Windows\System32\drivers", @"C:\Program Files\Common Files", Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
                                      Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads"), Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "AppData"), Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "AppData", "LocalLow"), @"C:\pagefile.sys", @"C:\Users", Path.Combine(d, "text") })
                o.Add($"block delete {p}: {Safety.DeleteBlockReason(p) ?? "allowed"}");
            T("recycle C:\\Windows (must refuse)", () => { Actions.Recycle(@"C:\Windows"); return "DID NOT REFUSE"; });
            File.WriteAllLines(args[2], o);
            return 0;
        }
        if (args.Length >= 3 && args[0] == "--click-scan")
        {
            var f = new MainForm { StartPosition = FormStartPosition.Manual, Location = new Point(-3000, 0) };
            var poll = new System.Windows.Forms.Timer { Interval = 50 };
            bool sawBusy = false; int idle = 0;
            var sw = System.Diagnostics.Stopwatch.StartNew();
            poll.Tick += (_, _) =>
            {
                if (f.Busy) { sawBusy = true; idle = 0; return; }
                if (!sawBusy || ++idle < 60) { if (sw.Elapsed.TotalSeconds < 600) return; }
                poll.Stop();
                using var bmp = new Bitmap(f.Width, f.Height);
                f.DrawToBitmap(bmp, new Rectangle(0, 0, f.Width, f.Height));
                bmp.Save(args[2]);
                File.WriteAllText(args[2] + ".txt", f.StatusText);
                f.Close();
            };
            f.Shown += (_, _) => { f.DebugClickScan(args[1], 1); poll.Start(); };
            Application.Run(f);
            return 0;
        }
        if (args.Length >= 3 && args[0] == "--bin-test")
        {
            // Recycles two throwaway items made here, then lists and deletes exactly those. Saves a screenshot of the tab.
            var d = args[1]; var o = new List<string>();
            var file = Path.Combine(d, "bin-test-file.txt"); File.WriteAllText(file, new string('x', 5000));
            var folder = Path.Combine(d, "bin-test-folder"); Directory.CreateDirectory(Path.Combine(folder, "inner"));
            var nested = Path.Combine(folder, "inner", "readonly.txt"); File.WriteAllText(nested, "nested"); File.SetAttributes(nested, FileAttributes.ReadOnly);
            Actions.Recycle(file); Actions.Recycle(folder);
            var items = Actions.ListRecycleBin();
            o.Add($"listed {items.Count} item(s)");
            foreach (var p in new[] { file, folder })
            {
                var it = items.FirstOrDefault(i => i.OriginalPath.Equals(p, StringComparison.OrdinalIgnoreCase));
                if (it == null) { o.Add($"{p}: NOT LISTED"); continue; }
                o.Add($"{p}: listed, size {it.Size}, deleted {it.Deleted:yyyy-MM-dd HH:mm:ss}, {Path.GetFileName(it.IndexFile)} / {Path.GetFileName(it.DataPath)}");
                try { long n = Actions.DeleteRecycled(it); o.Add($"  deleted ({n} bytes); item gone: {!File.Exists(it.DataPath) && !Directory.Exists(it.DataPath)}, record gone: {!File.Exists(it.IndexFile)}"); }
                catch (Exception ex) { o.Add("  EXC " + ex.Message); }
            }
            o.Add("still listed afterwards: " + Actions.ListRecycleBin().Count(i => i.OriginalPath.StartsWith(d, StringComparison.OrdinalIgnoreCase)));
            try { Actions.DeleteRecycled(new Actions.RecycledItem { IndexFile = Path.Combine(d, "$Ifake"), DataPath = Path.Combine(d, "$Rfake") }); o.Add("fake item: DID NOT REFUSE"); }
            catch (Exception ex) { o.Add("fake item refused: " + ex.Message); }
            File.WriteAllLines(args[2], o);
            using var f = new MainForm { StartPosition = FormStartPosition.Manual, Location = new Point(-3000, 0) };
            f.Show(); f.ShowResult(new Scanner().Scan(d, CancellationToken.None), new List<Suggestion>(), 3);
            for (int i = 0; i < 40; i++) { Application.DoEvents(); Thread.Sleep(50); }
            using var bmp = new Bitmap(f.Width, f.Height);
            f.DrawToBitmap(bmp, new Rectangle(0, 0, f.Width, f.Height));
            bmp.Save(args[2] + ".png");
            return 0;
        }
        if (args.Length >= 2 && args[0] == "--clear-check")
        {
            // Read-only: which folders DeleteContents would accept. Cache folders must pass, dangerous ones must not.
            string E(string v) => Environment.ExpandEnvironmentVariables(v);
            var mustPass = new[] { Path.GetTempPath(), E(@"%WINDIR%\Temp"), E(@"%WINDIR%\SoftwareDistribution\Download"), E(@"%LOCALAPPDATA%\CrashDumps"),
                E(@"%PROGRAMDATA%\Microsoft\Windows\WER\ReportArchive"), E(@"%WINDIR%\Minidump"), E(@"%LOCALAPPDATA%\Google\Chrome\User Data\Default\Cache\Cache_Data"),
                E(@"%LOCALAPPDATA%\npm-cache"), E(@"%LOCALAPPDATA%\pip\cache"), E(@"%USERPROFILE%\.nuget\packages"), E(@"%USERPROFILE%\.gradle\caches"),
                E(@"%APPDATA%\discord\Cache"), E(@"%ProgramFiles(x86)%\Steam\steamapps\shadercache"), E(@"%LOCALAPPDATA%\D3DSCache"), E(@"%LOCALAPPDATA%\NVIDIA\DXCache") };
            var mustBlock = new[] { @"C:\", E("%WINDIR%"), E(@"%WINDIR%\System32"), E(@"%WINDIR%\System32\drivers"), E(@"%WINDIR%\WinSxS"), E("%ProgramFiles%"),
                E("%ProgramFiles(x86)%"), E("%PROGRAMDATA%"), @"C:\Users", E("%USERPROFILE%"), E(@"%USERPROFILE%\AppData"), E("%LOCALAPPDATA%"), E("%APPDATA%"),
                E(@"%USERPROFILE%\Documents"), E(@"%USERPROFILE%\Documents\Claude"), E(@"%USERPROFILE%\Downloads"), E(@"%USERPROFILE%\Desktop"), E(@"%USERPROFILE%\OneDrive"), @"C:\$Recycle.Bin" };
            var o = new List<string>();
            foreach (var p in mustPass) { var r = Safety.ClearContentsBlockReason(p); o.Add($"{(r == null ? "ok  " : "FAIL")} allow {p}{(r != null ? "  <- " + r : "")}"); }
            foreach (var p in mustBlock) { var r = Safety.ClearContentsBlockReason(p); o.Add($"{(r != null ? "ok  " : "FAIL")} block {p}  ({r ?? "ALLOWED"})"); }
            File.WriteAllLines(args[1], o);
            return 0;
        }
        if (args.Length >= 4 && args[0] == "--delete-old")
        {
            // Exercises the age-limited delete on a throwaway folder only.
            var log = new List<string>();
            long freed = Actions.DeleteContents(args[1], log.Add, DateTime.UtcNow.AddDays(-int.Parse(args[2])));
            log.Insert(0, $"freed {freed}");
            foreach (var p in new[] { args[1] }.Concat(Directory.EnumerateFileSystemEntries(args[1], "*", SearchOption.AllDirectories))) log.Add("left: " + p);
            File.WriteAllLines(args[3], log);
            return 0;
        }
        if (args.Length >= 2 && args[0] == "--uninstall-dump")
        {
            var o = new List<string>();
            foreach (var a in AppInventory.Load(null))
            {
                var (exe, ar) = Actions.ParseCommand(a.UninstallString);
                bool ok = File.Exists(exe) || exe.Equals("MsiExec.exe", StringComparison.OrdinalIgnoreCase) || exe.Equals("msiexec", StringComparison.OrdinalIgnoreCase);
                o.Add($"{(ok ? "OK " : "MISSING")} {a.Name}");
                o.Add($"     raw: {a.UninstallString}");
                o.Add($"     exe: {exe}   args: {ar}");
            }
            File.WriteAllLines(args[1], o);
            return 0;
        }
#endif
        Application.Run(new MainForm());
        return 0;
    }
}
