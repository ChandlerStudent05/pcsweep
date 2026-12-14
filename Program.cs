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
            if (args.Length >= 5) sugg = sugg.Where(s => s.Category == args[4]).ToList();   // e.g. "Duplicate files", to see just that part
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
            lines.Add($"Duplicate candidates (1 MB+): {r.DupCandidates.Count:N0}");
            foreach (var s in built)
                lines.Add($"  [{s.Category}{(s.BulkFolder.Length > 0 ? " | folded: " + s.BulkFolder : "")}] {s.ActionText}: {s.Path}  size={Fmt.Size(s.Size)} save={Fmt.Size(s.EstSaving)}  {s.Note}");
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
        if (args.Length >= 3 && args[0] == "--dup-test")
        {
            // Builds a throwaway tree in the given (empty) folder, finds its duplicates, and exercises the keep-one-copy checks.
            var d = Path.GetFullPath(args[1]); var o = new List<string>();
            string P(params string[] parts) => Path.Combine(new[] { d }.Concat(parts).ToArray());
            foreach (var sub in new[] { "docs", "Downloads" }) Directory.CreateDirectory(P(sub));
            var a = new byte[2 * 1024 * 1024]; new Random(1).NextBytes(a);
            var other = new byte[a.Length]; new Random(2).NextBytes(other);
            var tail = (byte[])a.Clone(); tail[^1] ^= 1;
            File.WriteAllBytes(P("docs", "report.bin"), a);                 // the original
            File.WriteAllBytes(P("Downloads", "report.bin"), a);            // identical copy
            File.WriteAllBytes(P("Downloads", "report (1).bin"), a);        // identical copy, named like one
            File.WriteAllBytes(P("docs", "same-size.bin"), other);          // same length, different contents
            File.WriteAllBytes(P("docs", "last-byte-differs.bin"), tail);   // same first 64 KB, differs at the very end
            File.WriteAllBytes(P("docs", "small.bin"), new byte[100_000]); File.WriteAllBytes(P("Downloads", "small.bin"), new byte[100_000]); // too small to check
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("cmd.exe", $"/c mklink /H \"{P("docs", "hardlink.bin")}\" \"{P("docs", "report.bin")}\"") { CreateNoWindow = true, UseShellExecute = false })!.WaitForExit();
            File.SetLastWriteTimeUtc(P("docs", "report.bin"), new DateTime(2024, 1, 1, 0, 0, 0, DateTimeKind.Utc));
            File.SetLastWriteTimeUtc(P("Downloads", "report.bin"), new DateTime(2023, 1, 1, 0, 0, 0, DateTimeKind.Utc));   // older, but in Downloads

            var r = new Scanner().Scan(d, CancellationToken.None);
            o.Add($"candidates (1 MB+): {r.DupCandidates.Count}");
            var groups = DuplicateFinder.Find(r.DupCandidates, o.Add, CancellationToken.None);
            o.Add($"groups: {groups.Count}");
            foreach (var g in groups)
            {
                var keep = DuplicateFinder.PickKeeper(g, P("Downloads"));
                foreach (var f in g.OrderBy(f => f.Path)) o.Add($"  {(f == keep ? "KEEP  " : "remove")} {f.Path[(d.Length + 1)..]}");
            }
            void T(string name, Action act) { try { act(); o.Add($"{name}: done"); } catch (Exception ex) { o.Add($"{name}: refused - {ex.Message}"); } }
            // The times the app itself would pass: the ones the scan recorded, not ones read back afterwards.
            DateTime W(string p) => r.DupCandidates.First(f => f.Path.Equals(p, StringComparison.OrdinalIgnoreCase)).LastWrite;
            string keepP = P("docs", "report.bin"), dup1 = P("Downloads", "report (1).bin"), dup2 = P("Downloads", "report.bin");
            DateTime kw = W(keepP), w1 = W(dup1), w2 = W(dup2);
            T("recycle the copy itself as its own keeper (must refuse)", () => Actions.RecycleDuplicate(dup1, w1, dup1, w1));
            T("recycle a duplicate, keeper intact", () => Actions.RecycleDuplicate(dup1, w1, keepP, kw));
            o.Add($"  duplicate gone: {!File.Exists(dup1)}, keeper still there: {File.Exists(keepP)}");
            File.SetLastWriteTimeUtc(keepP, DateTime.UtcNow);
            T("recycle after the keeper changed (must refuse)", () => Actions.RecycleDuplicate(dup2, w2, keepP, kw));
            File.Delete(keepP);
            T("recycle after the keeper vanished (must refuse)", () => Actions.RecycleDuplicate(dup2, w2, keepP, kw));
            o.Add($"  last copy still there: {File.Exists(dup2)}");
            // Tidy up: take our own test file back out of the Recycle Bin.
            foreach (var it in Actions.ListRecycleBin().Where(i => i.OriginalPath.StartsWith(d, StringComparison.OrdinalIgnoreCase))) Actions.DeleteRecycled(it);
            File.WriteAllLines(args[2], o);
            return 0;
        }
        if (args.Length >= 3 && args[0] == "--apply-test")
        {
            // Drives the real "Clean up selected…" button on two throwaway files, answering the confirmation box itself.
            var d = Path.GetFullPath(args[1]); var o = new List<string>();
            var plain = Path.Combine(d, "old-download.bin"); var keep = Path.Combine(d, "keep.bin"); var dup = Path.Combine(d, "dup.bin");
            var bytes = new byte[2 * 1024 * 1024]; new Random(4).NextBytes(bytes);
            foreach (var p in new[] { plain, keep, dup }) File.WriteAllBytes(p, bytes);
            var scan = new Scanner().Scan(d, CancellationToken.None);
            var kf = scan.DupCandidates.First(f => f.Name == "keep.bin"); var df = scan.DupCandidates.First(f => f.Name == "dup.bin");
            var list = new List<Suggestion>
            {
                new() { Category = "Old downloads", Title = "old-download.bin", Path = plain, Size = bytes.Length, EstSaving = bytes.Length, Action = ActionKind.Recycle },
                new() { Category = "Duplicate files", Title = "dup.bin", Path = dup, Size = bytes.Length, EstSaving = bytes.Length, Action = ActionKind.Recycle,
                        KeepPath = keep, LastWrite = df.LastWrite, KeepLastWrite = kf.LastWrite, Note = "Identical to keep.bin" },
                // Doesn't exist, so this one fails and must stay listed.
                new() { Category = "Old downloads", Title = "missing.bin", Path = Path.Combine(d, "missing.bin"), Size = 1000, EstSaving = 1000, Action = ActionKind.Recycle },
            };
            var f = new MainForm { StartPosition = FormStartPosition.Manual, Location = new Point(-3000, 0) };
            bool sawDialog = false, started = false; int idle = 0;
            var poll = new System.Windows.Forms.Timer { Interval = 100 };
            poll.Tick += (_, _) =>
            {
                // The confirmation box runs its own message loop, so this timer still ticks while it is open: press Yes.
                if (DebugDialogs.PressYes()) { sawDialog = true; return; }
                if (!started) { started = true; o.Add("button enabled before click: " + f.DebugApplyEnabled); f.DebugTickAllAndApply(); o.Add("button enabled after ticking: " + f.DebugApplyEnabled); return; }
                if (f.Busy || ++idle < 20) return;
                if (idle == 20)
                {
                    o.Add("confirmation box appeared: " + sawDialog);
                    o.AddRange(f.DebugSuggRows().Select(r => "row: " + r));
                    o.Add("status: " + f.StatusText.Split('\n')[0]);
                    o.Add($"files still there: old-download {File.Exists(plain)}, dup {File.Exists(dup)}, keep {File.Exists(keep)}");
                    using (var b1 = new Bitmap(f.Width, f.Height)) { f.DrawToBitmap(b1, new Rectangle(0, 0, f.Width, f.Height)); b1.Save(args[2] + ".sugg.png"); }
                    f.DebugShowBin();
                    return;
                }
                if (idle < 40) return;
                poll.Stop();
                var mine = f.DebugBinRows().Where(n => n is "old-download.bin" or "dup.bin").ToList();
                o.Add($"Recycle Bin tab shows: {string.Join(", ", mine)} (of {f.DebugBinRows().Count()} rows)");
                using (var b2 = new Bitmap(f.Width, f.Height)) { f.DrawToBitmap(b2, new Rectangle(0, 0, f.Width, f.Height)); b2.Save(args[2] + ".bin.png"); }
                o.Add("--- log ---"); o.Add(f.DebugLog);
                foreach (var it in Actions.ListRecycleBin().Where(i => i.OriginalPath.StartsWith(d, StringComparison.OrdinalIgnoreCase))) Actions.DeleteRecycled(it);
                File.WriteAllLines(args[2], o);
                f.Close();
            };
            f.Shown += (_, _) => { f.ShowResult(scan, list, 1); poll.Start(); };
            Application.Run(f);
            return 0;
        }
        if (args.Length >= 2 && args[0] == "--bin-dump")
        {
            // Read-only: what the Recycle Bin tab would list, plus what Windows itself reports.
            var o = new List<string>();
            var (size, count) = Actions.RecycleBinInfo();
            o.Add($"Windows says: {count} item(s), {size} bytes");
            var items = Actions.ListRecycleBin();
            o.Add($"PC Sweep lists: {items.Count} item(s)");
            foreach (var it in items) o.Add($"  {it.Deleted:yyyy-MM-dd HH:mm}  {it.Size,12}  {it.OriginalPath}");
            File.WriteAllLines(args[1], o);
            return 0;
        }
        if (args.Length >= 3 && args[0] == "--recycle-check")
        {
            // Recycles throwaway files the way the app does: from a background thread, not the main one.
            var d = Path.GetFullPath(args[1]); var o = new List<string>();
            var plain = Path.Combine(d, "plain.bin"); var keep = Path.Combine(d, "keep.bin"); var dup = Path.Combine(d, "dup.bin");
            var bytes = new byte[2 * 1024 * 1024]; new Random(3).NextBytes(bytes);
            foreach (var p in new[] { plain, keep, dup }) File.WriteAllBytes(p, bytes);
            o.Add("thread apartment (main): " + Thread.CurrentThread.GetApartmentState());
            string Run(Action a) => Task.Run(() => { try { o.Add("  thread apartment (worker): " + Thread.CurrentThread.GetApartmentState()); a(); return "done"; } catch (Exception ex) { return "EXC " + ex.GetType().Name + ": " + ex.Message; } }).Result;
            o.Add("recycle plain file on worker: " + Run(() => Actions.Recycle(plain)) + $"  (still there: {File.Exists(plain)})");
            var scan = new Scanner().Scan(d, CancellationToken.None);
            var kf = scan.DupCandidates.First(f => f.Name == "keep.bin"); var df = scan.DupCandidates.First(f => f.Name == "dup.bin");
            o.Add($"scan times: keep {kf.LastWrite:o} ({kf.LastWrite.Kind}), file {File.GetLastWriteTimeUtc(keep):o}");
            o.Add("recycle duplicate on worker: " + Run(() => Actions.RecycleDuplicate(dup, df.LastWrite, keep, kf.LastWrite)) + $"  (still there: {File.Exists(dup)}, keeper there: {File.Exists(keep)})");
            foreach (var it in Actions.ListRecycleBin().Where(i => i.OriginalPath.StartsWith(d, StringComparison.OrdinalIgnoreCase))) Actions.DeleteRecycled(it);
            File.WriteAllLines(args[2], o);
            return 0;
        }
        if (args.Length >= 2 && args[0] == "--startup-dump")
        {
            // Read-only: what the Startup tab would list.
            var o = new List<string> { "admin: " + StartupApps.IsAdmin };
            foreach (var s in StartupApps.List())
                o.Add($"{(s.Enabled ? "ON " : "off")} {(s.Locked ? "LOCKED " : "")}{s.Name}  [{s.SourceText}]  {s.Command}");
            File.WriteAllLines(args[1], o);
            if (args.Length >= 3)
            {
                using var f = new MainForm { StartPosition = FormStartPosition.Manual, Location = new Point(-3000, 0) };
                f.Show(); f.ShowResult(new Scanner().Scan(Path.GetDirectoryName(Path.GetFullPath(args[1]))!, CancellationToken.None), new List<Suggestion>(), 4);
                for (int i = 0; i < 40; i++) { Application.DoEvents(); Thread.Sleep(50); }
                using var bmp = new Bitmap(f.Width, f.Height);
                f.DrawToBitmap(bmp, new Rectangle(0, 0, f.Width, f.Height));
                bmp.Save(args[2]);
            }
            return 0;
        }
        if (args.Length >= 2 && args[0] == "--startup-test")
        {
            // Switches a throwaway startup entry (made and removed here) off and on again. No real entry is touched.
            const string name = "PCSweepStartupTest", run = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Run",
                         approved = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\Run";
            var o = new List<string>();
            string Raw() { using var k = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(approved); return k?.GetValue(name) is byte[] b ? BitConverter.ToString(b) : "(no switch)"; }
            StartupItem Find() => StartupApps.List().First(s => s.Command.Contains("pcsweep-startup-test"));
            try
            {
                using (var k = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(run, true)!) k.SetValue(name, "\"C:\\Windows\\System32\\cmd.exe\" /c rem pcsweep-startup-test");
                var it = Find(); o.Add($"listed: enabled={it.Enabled} name={it.Name} switch={Raw()}");
                StartupApps.SetEnabled(it, false); o.Add($"after disable: enabled={Find().Enabled} switch={Raw()}");
                StartupApps.SetEnabled(it, true); o.Add($"after enable: enabled={Find().Enabled} switch={Raw()}");
            }
            catch (Exception ex) { o.Add("EXC " + ex); }
            finally
            {
                using (var k = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(run, true)) k?.DeleteValue(name, false);
                using (var k = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(approved, true)) k?.DeleteValue(name, false);
            }
            o.Add("cleaned up: " + !StartupApps.List().Any(s => s.Command.Contains("pcsweep-startup-test")));
            // Without admin rights, an all-users item must be refused with a clear message (asks for the state it already has).
            if (!StartupApps.IsAdmin && StartupApps.List().FirstOrDefault(s => s.NeedsAdmin) is StartupItem all)
            {
                try { StartupApps.SetEnabled(all, all.Enabled); o.Add("all-users item: DID NOT REFUSE"); }
                catch (Exception ex) { o.Add("all-users item refused: " + ex.Message); }
            }
            File.WriteAllLines(args[1], o);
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

#if DEBUG
/// Test helper: finds a message box opened by this app's UI thread and presses its Yes button.
static class DebugDialogs
{
    delegate bool EnumProc(IntPtr hwnd, IntPtr lParam);
    [System.Runtime.InteropServices.DllImport("user32.dll")] static extern bool EnumThreadWindows(uint threadId, EnumProc proc, IntPtr lParam);
    [System.Runtime.InteropServices.DllImport("user32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode)] static extern int GetClassName(IntPtr hwnd, System.Text.StringBuilder name, int max);
    [System.Runtime.InteropServices.DllImport("user32.dll")] static extern bool PostMessage(IntPtr hwnd, uint msg, IntPtr wParam, IntPtr lParam);
    [System.Runtime.InteropServices.DllImport("kernel32.dll")] static extern uint GetCurrentThreadId();

    public static bool PressYes()
    {
        bool found = false;
        EnumThreadWindows(GetCurrentThreadId(), (h, _) =>
        {
            var sb = new System.Text.StringBuilder(64); GetClassName(h, sb, sb.Capacity);
            if (sb.ToString() == "#32770") { PostMessage(h, 0x0111 /* WM_COMMAND */, (IntPtr)6 /* IDYES */, IntPtr.Zero); found = true; }
            return true;
        }, IntPtr.Zero);
        return found;
    }
}
#endif
