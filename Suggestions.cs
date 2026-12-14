using System.Collections.Concurrent;
using Microsoft.Win32;

namespace PCSweep;

public enum ActionKind { DeleteContents, Recycle, Compress, EmptyRecycleBin, DiskCleanup }

public sealed class Suggestion
{
    public string Category = "";
    public string Title = "";
    public string Path = "";
    public long Size;
    public long EstSaving;
    public ActionKind Action;
    public string Note = "";
    /// For DeleteContents: only remove files untouched for at least this many days (0 = everything).
    public int MinAgeDays;
    /// For duplicates: the identical copy that stays. The duplicate is only recycled while that copy is still there and
    /// neither file has changed since the scan (the two write times below).
    public string KeepPath = "";
    public DateTime LastWrite, KeepLastWrite;
    /// For duplicates: set when many of them sit under one folder, so the list can fold them into one collapsed group.
    public string BulkFolder = "";
    /// Everything found in that folder, which can be more than the rows listed.
    public int BulkCount;
    public long BulkBytes;

    public string ActionText => Action switch
    {
        ActionKind.DeleteContents => MinAgeDays > 0 ? $"Delete files older than {MinAgeDays} days (permanent)" : "Delete contents (permanent)",
        ActionKind.Recycle => "Move to Recycle Bin",
        ActionKind.Compress => "Compress (LZX)",
        ActionKind.EmptyRecycleBin => "Empty Recycle Bin",
        ActionKind.DiskCleanup => "Open Disk Cleanup",
        _ => ""
    };
}

/// Knows which folders belong to Windows, installed apps, games or code projects, so suggestions leave them alone.
public sealed class Places
{
    static string Env(string v) => Environment.ExpandEnvironmentVariables(v).TrimEnd('\\');
    static bool Eq(string a, string b) => string.Equals(a.TrimEnd('\\'), b.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase);
    static bool Under(string path, string root) =>
        Eq(path, root) || path.StartsWith(root.TrimEnd('\\') + "\\", StringComparison.OrdinalIgnoreCase);

    public readonly string Profile = Env("%USERPROFILE%");
    public readonly string Downloads;
    readonly string[] _personal;
    readonly (string path, string reason)[] _system;
    readonly List<(string path, string name)> _apps = new();
    readonly ConcurrentDictionary<string, bool> _markers = new(StringComparer.OrdinalIgnoreCase);
    readonly ConcurrentDictionary<string, bool> _programs = new(StringComparer.OrdinalIgnoreCase);
    readonly ConcurrentDictionary<string, bool> _libraries = new(StringComparer.OrdinalIgnoreCase);

    /// Folder names that mean "a game library or app store lives here".
    static readonly string[] GameAndStoreParts =
    {
        @"\steamapps\", @"\SteamLibrary\", @"\XboxGames\", @"\WindowsApps\", @"\ModifiableWindowsApps\", @"\Epic Games\",
        @"\GOG Galaxy\", @"\GOG Games\", @"\Riot Games\", @"\EA Games\", @"\Origin Games\", @"\Ubisoft Game Launcher\",
        @"\Battle.net\", @"\Games\", @"\My Games\", @"\Package Cache\"
    };

    /// Files or folders that mark the top of a code project.
    static readonly string[] MarkerNames =
    {
        ".git", ".hg", ".svn", ".claude", "CLAUDE.md", "package.json", "pyproject.toml", "requirements.txt", "Cargo.toml", "go.mod",
        "CMakeLists.txt", "Makefile", "pom.xml", "build.gradle", "build.gradle.kts", "project.godot"
    };
    static readonly string[] MarkerPatterns = { "*.sln", "*.csproj", "*.vcxproj", "*.uproject" };

    public Places()
    {
        Downloads = Path.Combine(Profile, "Downloads");
        _personal = new[]
        {
            Downloads,
            Environment.GetFolderPath(Environment.SpecialFolder.Desktop),
            Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments),
            Environment.GetFolderPath(Environment.SpecialFolder.MyPictures),
            Environment.GetFolderPath(Environment.SpecialFolder.MyMusic),
            Environment.GetFolderPath(Environment.SpecialFolder.MyVideos),
        }.Where(p => p.Length > 3).Select(p => p.TrimEnd('\\')).ToArray();

        _system = new[]
        {
            (Env("%WINDIR%"), "Windows system folder"),
            (Env("%ProgramFiles%"), "Installed programs"),
            (Env("%ProgramFiles(x86)%"), "Installed programs"),
            (Env("%ProgramData%"), "Shared app data"),
            (Path.Combine(Profile, "AppData"), "App data and settings"),
        }.Where(s => s.Item1.Length > 3).ToArray();

        foreach (var a in AppInventory.Load(null))
        {
            string loc;
            try { loc = Path.GetFullPath(a.InstallLocation).TrimEnd('\\'); } catch { continue; }
            // Ignore vague locations such as "C:\" or "C:\Games", and personal folders some installers report.
            if (loc.Count(c => c == '\\') < 2 || Eq(loc, Profile) || _personal.Any(p => Eq(loc, p))) continue;
            _apps.Add((loc, a.Name));
        }
    }

    /// Why this path belongs to Windows, an app or a game (so it should not be cleaned), or null.
    public string? AppReason(string path)
    {
        string p;
        try { p = Path.GetFullPath(path).TrimEnd('\\'); } catch { return "Invalid path"; }
        foreach (var (root, reason) in _system)
            if (Under(p, root)) return reason;
        var withSlash = p + "\\";
        foreach (var part in GameAndStoreParts)
            if (withSlash.Contains(part, StringComparison.OrdinalIgnoreCase)) return "Game or app store library";
        foreach (var (loc, name) in _apps)
            if (Under(p, loc)) return $"Part of installed app \"{name}\"";
        return null;
    }

    public bool InPersonalFolder(string path) => _personal.Any(p => Under(path, p));

    /// The folder a personal file "belongs to" for grouping: up to two levels below Documents, Downloads etc.
    /// (e.g. Documents\Claude\gamemaps), or "" for files sitting directly in one of those folders.
    public string PersonalSubfolder(string filePath)
    {
        var root = _personal.Where(p => Under(filePath, p)).OrderByDescending(p => p.Length).FirstOrDefault();
        if (root == null) return "";
        var folder = Path.GetDirectoryName(filePath) ?? "";
        var dirs = folder.Substring(Math.Min(root.Length, folder.Length)).Split('\\', StringSplitOptions.RemoveEmptyEntries);
        return dirs.Length == 0 ? "" : Path.Combine(new[] { root }.Concat(dirs.Take(2)).ToArray());
    }

    /// Deleting inside a synced cloud folder deletes the cloud copy too.
    public static bool IsCloudSynced(string path) =>
        path.Contains(@"\OneDrive", StringComparison.OrdinalIgnoreCase) || path.Contains(@"\Dropbox\", StringComparison.OrdinalIgnoreCase)
        || path.Contains(@"\Google Drive\", StringComparison.OrdinalIgnoreCase) || path.Contains(@"\iCloudDrive\", StringComparison.OrdinalIgnoreCase);

    /// True if the folder itself looks like the top of a code project.
    public bool HasProjectMarker(string dir) => _markers.GetOrAdd(dir, d =>
    {
        try
        {
            foreach (var m in MarkerNames)
            {
                var full = Path.Combine(d, m);
                if (File.Exists(full) || Directory.Exists(full)) return true;
            }
            foreach (var pat in MarkerPatterns)
                if (Directory.EnumerateFiles(d, pat).Any()) return true;
        }
        catch { }
        return false;
    });

    /// True if the path is inside a code project (checks its folder and the folders above, up to a personal folder).
    public bool InProject(string path)
    {
        string? d = File.Exists(path) ? Path.GetDirectoryName(path) : path.TrimEnd('\\');
        while (d != null && d.Length > 3 && !Eq(d, Profile) && !_personal.Any(p => Eq(d, p)))
        {
            if (HasProjectMarker(d)) return true;
            d = Path.GetDirectoryName(d);
        }
        return false;
    }

    /// True if anything under the folder is a program (.exe/.dll), i.e. it's an app, game or portable tool.
    public bool HasPrograms(string dir) => _programs.GetOrAdd(dir, d =>
    {
        var opts = new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true, AttributesToSkip = FileAttributes.ReparsePoint };
        try
        {
            return Directory.EnumerateFiles(d, "*", opts).Any(f =>
                f.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) || f.EndsWith(".dll", StringComparison.OrdinalIgnoreCase));
        }
        catch { return false; }
    });

    /// True if the file sits in (or below) a folder that directly holds program libraries (.dll): an app, game or
    /// portable tool that isn't in Program Files. Identical files inside those are there on purpose.
    public bool InProgramFolder(string filePath)
    {
        string? d = Path.GetDirectoryName(filePath);
        while (d != null && d.Length > 3 && !Eq(d, Profile) && !_personal.Any(p => Eq(d, p)))
        {
            if (_libraries.GetOrAdd(d, x => { try { return Directory.EnumerateFiles(x, "*.dll").Any(); } catch { return false; } })) return true;
            d = Path.GetDirectoryName(d);
        }
        return false;
    }

    /// One-line warning for manual actions, or null if nothing looks special about the path.
    public string? Warning(string path) =>
        AppReason(path) is string r ? $"This looks like it belongs to an app or game ({r}). Removing or compressing its files can stop it working or make it slower."
        : IsCloudSynced(path) ? "This is in a cloud-synced folder. Deleting it here deletes it from the cloud too."
        : InProject(path) ? "This is inside a code project. Its files may be needed to build or run it."
        : null;
}

public static class SuggestionEngine
{
    static string Env(string v) => Environment.ExpandEnvironmentVariables(v);
    const long MB = 1024 * 1024, GB = 1024 * MB;
    const int TempMinAgeDays = 7;

    public static List<Suggestion> Build(ScanResult? scan, Action<string> progress, CancellationToken ct)
    {
        var list = new List<Suggestion>();
        string local = Env("%LOCALAPPDATA%"), profile = Env("%USERPROFILE%"), win = Env("%WINDIR%");
        progress("Checking installed apps");
        var places = new Places();

        void Cache(string cat, string title, string path, string note = "", int minAgeDays = 0)
        {
            if (ct.IsCancellationRequested || !Directory.Exists(path)) return;
            progress($"Measuring {path}");
            // Reuse the main scan when it covered this folder; only measure afresh otherwise.
            Node? known = null;
            try { known = scan?.Root.Find(System.IO.Path.GetFullPath(path)); } catch { }
            long bytes;
            if (minAgeDays > 0)
            {
                var cutoff = DateTime.UtcNow.AddDays(-minAgeDays);
                bytes = known != null ? OldBytes(known, cutoff) : OldBytesOnDisk(path, cutoff, ct);
            }
            else bytes = known != null ? known.Size : Scanner.QuickSize(path, ct).bytes;
            if (bytes < 1 * MB) return;
            list.Add(new Suggestion { Category = cat, Title = title, Path = path, Size = bytes, EstSaving = bytes, Action = ActionKind.DeleteContents, Note = note, MinAgeDays = minAgeDays });
        }

        // --- Temp / caches (safe to clear; apps recreate them) ---
        // Temp folders also hold work in progress (installers, open documents, running apps), so only old files go.
        Cache("Temporary files", "Your temp folder", Path.GetTempPath().TrimEnd('\\'), $"Only files untouched for {TempMinAgeDays}+ days; files in use are skipped", TempMinAgeDays);
        Cache("Temporary files", "Windows temp folder", Path.Combine(win, "Temp"), $"Only files untouched for {TempMinAgeDays}+ days; may need Run as administrator", TempMinAgeDays);
        Cache("Windows Update", "Downloaded update files", Path.Combine(win, "SoftwareDistribution", "Download"), "Needs admin; already-installed updates");
        Cache("Crash dumps", "App crash dumps", Path.Combine(local, "CrashDumps"));
        Cache("Crash dumps", "Windows error reports", Env(@"%PROGRAMDATA%\Microsoft\Windows\WER\ReportArchive"));
        Cache("Crash dumps", "Windows minidumps", Path.Combine(win, "Minidump"), "Needs admin");

        foreach (var (browser, ud) in new[] {
            ("Chrome", Path.Combine(local, @"Google\Chrome\User Data")),
            ("Edge", Path.Combine(local, @"Microsoft\Edge\User Data")),
            ("Brave", Path.Combine(local, @"BraveSoftware\Brave-Browser\User Data")) })
        {
            if (!Directory.Exists(ud)) continue;
            foreach (var prof in SafeDirs(ud))
                foreach (var sub in new[] { @"Cache\Cache_Data", "Code Cache", "GPUCache", @"Service Worker\CacheStorage" })
                    Cache("Browser cache", $"{browser} ({System.IO.Path.GetFileName(prof)}) {sub.Split('\\')[0]}", Path.Combine(prof, sub), "Close the browser first");
        }
        var ff = Path.Combine(local, @"Mozilla\Firefox\Profiles");
        foreach (var prof in SafeDirs(ff))
            Cache("Browser cache", $"Firefox ({System.IO.Path.GetFileName(prof)}) cache", Path.Combine(prof, "cache2"), "Close Firefox first");

        Cache("Developer caches", "npm cache", Path.Combine(local, "npm-cache"), "Re-downloaded when needed (needs internet)");
        Cache("Developer caches", "pip cache", Path.Combine(local, @"pip\cache"), "Re-downloaded when needed (needs internet)");
        Cache("Developer caches", "NuGet packages", Path.Combine(profile, @".nuget\packages"), "Re-downloaded on next build (needs internet)");
        Cache("Developer caches", "Gradle caches", Path.Combine(profile, @".gradle\caches"), "Re-downloaded on next build (needs internet)");
        Cache("Developer caches", "Yarn cache", Path.Combine(local, @"Yarn\Cache"), "Re-downloaded when needed (needs internet)");
        Cache("App caches", "Discord cache", Env(@"%APPDATA%\discord\Cache"), "Close Discord first");
        Cache("App caches", "Steam shader cache", Env(@"%ProgramFiles(x86)%\Steam\steamapps\shadercache"), "Rebuilt by games; first launches may stutter briefly");
        Cache("App caches", "DirectX shader cache", Path.Combine(local, "D3DSCache"), "Rebuilt by games; first launches may stutter briefly");
        Cache("App caches", "NVIDIA shader cache", Path.Combine(local, @"NVIDIA\DXCache"), "Rebuilt by games; first launches may stutter briefly");

        // --- Recycle bin ---
        var (rb, items) = Actions.RecycleBinInfo();
        if (rb > 0)
            list.Add(new Suggestion { Category = "Recycle Bin", Title = $"Recycle Bin ({items:N0} items)", Path = "Recycle Bin", Size = rb, EstSaving = rb, Action = ActionKind.EmptyRecycleBin, Note = "Permanently removes everything in it" });

        // --- Windows.old ---
        var wold = Path.Combine(Path.GetPathRoot(win)!, "Windows.old");
        if (Directory.Exists(wold))
        {
            var b = scan?.Root.Find(wold)?.Size ?? Scanner.QuickSize(wold, ct).bytes;
            list.Add(new Suggestion { Category = "Windows", Title = "Previous Windows installation (Windows.old)", Path = wold, Size = b, EstSaving = b, Action = ActionKind.DiskCleanup, Note = "Removed via Disk Cleanup > Clean up system files" });
        }

        if (scan != null)
        {
            progress("Checking large files");
            AddLargeFiles(scan, places, list, ct);
            progress("Looking for duplicate files");
            AddDuplicates(scan, places, list, progress, ct);
            progress("Looking for folders worth compressing");
            foreach (var n in CompressCandidates(scan.Root, places, ct))
                list.Add(new Suggestion
                {
                    Category = "Compress",
                    Title = n.FullPath.Replace(profile, "~"),
                    Path = n.FullPath, Size = n.Size,
                    EstSaving = (long)(n.Compressible * 0.4),
                    Action = ActionKind.Compress,
                    Note = $"{Fmt.Size(n.Compressible)} compressible, unchanged since {n.LastWrite.ToLocalTime():d MMM yyyy}; saving is an estimate (~40%)"
                });
        }
        return list;
    }

    /// Old downloads, and large old personal files. Only looks in the user's own folders, never in apps, games or projects.
    static void AddLargeFiles(ScanResult scan, Places places, List<Suggestion> list, CancellationToken ct)
    {
        int bigCount = 0;
        foreach (var f in scan.LargeFiles.OrderByDescending(f => f.Size))
        {
            if (ct.IsCancellationRequested) return;
            if (Safety.DeleteBlockReason(f.Path) != null || InBuildFolder(f.Path)) continue;
            if (places.AppReason(f.Path) != null || Places.IsCloudSynced(f.Path)) continue;
            var ext = System.IO.Path.GetExtension(f.Path);
            var age = DateTime.UtcNow - f.LastWrite;
            bool inDownloads = f.Path.StartsWith(places.Downloads + "\\", StringComparison.OrdinalIgnoreCase);
            string changed = $"Last changed {f.LastWrite.ToLocalTime():d MMM yyyy}";

            if (inDownloads)
            {
                if (age.TotalDays <= 60) continue;
                bool direct = string.Equals(System.IO.Path.GetDirectoryName(f.Path), places.Downloads, StringComparison.OrdinalIgnoreCase);
                bool known = UserDataExt.Contains(ext) || InstallerExt.Contains(ext) || GameImageExt.Contains(ext);
                if (!direct && !known) continue;
                if (places.InProject(f.Path)) continue;
                string note = InstallerExt.Contains(ext) ? $"Installer - not needed once the app is installed. {changed}"
                            : GameImageExt.Contains(ext) ? $"Game/disc image - keep it if you still play it. {changed}"
                            : changed;
                list.Add(new Suggestion { Category = "Old downloads", Title = System.IO.Path.GetFileName(f.Path), Path = f.Path, Size = f.Size, EstSaving = f.Size, Action = ActionKind.Recycle, Note = note });
            }
            else if (places.InPersonalFolder(f.Path))
            {
                // Outside Downloads, only obvious personal media/archives; game images and installers kept elsewhere were put there on purpose.
                if (!UserDataExt.Contains(ext) || age.TotalDays < 90) continue;
                if (places.InProject(f.Path)) continue;
                list.Add(new Suggestion { Category = "Large old files", Title = System.IO.Path.GetFileName(f.Path), Path = f.Path, Size = f.Size, EstSaving = f.Size, Action = ActionKind.Recycle, Note = $"{changed} - check you no longer need it" });
                if (++bigCount >= 40) return;
            }
        }
    }

    /// Most rows listed in the ordinary duplicates group, and in each folded folder.
    const int MaxDuplicateSuggestions = 500;
    /// This many duplicates under one folder get folded into a collapsed group of their own.
    const int BulkFolderMinimum = 10;
    /// Program parts: apps keep identical copies of these on purpose (e.g. a Minecraft mod loader's .jar).
    static readonly HashSet<string> ProgramExt = new(StringComparer.OrdinalIgnoreCase)
    {
        ".dll",".sys",".ocx",".jar",".class",".pak",".asar",".pyd",".node",".so",".dylib",".apk"
    };

    /// Extra copies of identical files in your personal folders (Downloads, Desktop, Documents, Pictures, Music, Videos).
    /// Leaves out code projects, tool folders and program files, where identical files are there on purpose.
    /// Cloud-synced folders are included (recycling a copy there also removes that copy from the cloud).
    /// Installers only count inside Downloads.
    static void AddDuplicates(ScanResult scan, Places places, List<Suggestion> list, Action<string> progress, CancellationToken ct)
    {
        string profile = Env("%USERPROFILE%");
        // Cheapest test first: a file whose size nothing else shares can't have a duplicate, so it is never looked at again.
        var allowed = scan.DupCandidates.GroupBy(f => f.Length).Where(g => g.Count() > 1).SelectMany(g => g)
            .Where(f =>
            {
                var p = f.Path;
                var ext = System.IO.Path.GetExtension(p);
                return !ct.IsCancellationRequested
                    && places.InPersonalFolder(p) && !ProgramExt.Contains(ext)
                    && (!InstallerExt.Contains(ext) || p.StartsWith(places.Downloads + "\\", StringComparison.OrdinalIgnoreCase))
                    && !p.Contains(@"\.", StringComparison.Ordinal)            // .nuget, .cache, .git ...: tool folders
                    && !InBuildFolder(p)
                    && Safety.DeleteBlockReason(p) == null && places.AppReason(p) == null
                    && !places.InProject(p) && !places.InProgramFolder(p);
            }).ToList();

        var found = new List<Suggestion>();
        foreach (var group in DuplicateFinder.Find(allowed, progress, ct))
        {
            var keep = DuplicateFinder.PickKeeper(group, places.Downloads);
            foreach (var f in group)
            {
                if (f == keep) continue;
                found.Add(new Suggestion
                {
                    Category = "Duplicate files", Title = f.Path.Replace(profile, "~"), Path = f.Path, Size = f.Length, EstSaving = f.Length,
                    Action = ActionKind.Recycle, KeepPath = keep.Path, LastWrite = f.LastWrite, KeepLastWrite = keep.LastWrite,
                    Note = $"Identical to {keep.Path.Replace(profile, "~")}, which is kept"
                });
            }
        }
        // Fold first, then limit: each folded folder and the ordinary list get their own limit (largest first), so a
        // folder with thousands of copies can't push everything else off the list.
        foreach (var bulk in found.GroupBy(s => places.PersonalSubfolder(s.Path), StringComparer.OrdinalIgnoreCase).Where(g => g.Key.Length > 0 && g.Count() >= BulkFolderMinimum))
        {
            int count = bulk.Count(); long bytes = bulk.Sum(s => s.EstSaving);
            foreach (var s in bulk) { s.BulkFolder = bulk.Key; s.BulkCount = count; s.BulkBytes = bytes; }
        }
        foreach (var part in found.GroupBy(s => s.BulkFolder, StringComparer.OrdinalIgnoreCase))
            list.AddRange(part.OrderByDescending(s => s.EstSaving).Take(MaxDuplicateSuggestions));
    }

    /// Bytes in the scanned subtree whose files were all last written before the cutoff (a cautious estimate).
    static long OldBytes(Node n, DateTime cutoff)
    {
        if (n.LastWrite != default && n.LastWrite < cutoff) return n.Size;
        if (n.Kind == NodeKind.Directory && n.Children != null) return n.Children.Sum(c => OldBytes(c, cutoff));
        return 0;
    }

    static long OldBytesOnDisk(string dir, DateTime cutoff, CancellationToken ct)
    {
        long sum = 0;
        var opts = new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true, AttributesToSkip = FileAttributes.ReparsePoint };
        try
        {
            foreach (var fi in new DirectoryInfo(dir).EnumerateFiles("*", opts))
            {
                if (ct.IsCancellationRequested) break;
                if (fi.LastWriteTimeUtc < cutoff && fi.CreationTimeUtc < cutoff) sum += fi.Length;
            }
        }
        catch { }
        return sum;
    }

    static IEnumerable<string> SafeDirs(string path)
    {
        try { return Directory.Exists(path) ? Directory.GetDirectories(path) : Array.Empty<string>(); }
        catch { return Array.Empty<string>(); }
    }

    /// Personal files that are reasonable to suggest removing once they are old: videos, archives, dumps, logs.
    static readonly HashSet<string> UserDataExt = new(StringComparer.OrdinalIgnoreCase)
    {
        ".mp4",".mkv",".mov",".avi",".wmv",".m4v",".webm",".zip",".7z",".rar",".tar",".gz",".dmp",".bak",".log",".wav"
    };
    /// Only suggested from Downloads.
    static readonly HashSet<string> InstallerExt = new(StringComparer.OrdinalIgnoreCase) { ".exe", ".msi", ".msix", ".appx" };
    static readonly HashSet<string> GameImageExt = new(StringComparer.OrdinalIgnoreCase)
    {
        ".iso",".img",".bin",".cue",".chd",".cso",".rvz",".wbfs",".gcm",".wad",".cci",".3ds",".cia",".nsp",".xci",".nds",".gba",".z64",".n64",".sfc",".smc",".nes"
    };
    static readonly string[] BuildFolderMarkers = { @"\node_modules\", @"\.git\", @"\site-packages\", @"\dist\", @"\build\", @"\bin\", @"\obj\", @"\.venv\", @"\venv\", @"_Data\" };
    static bool InBuildFolder(string path) => BuildFolderMarkers.Any(m => path.Contains(m, StringComparison.OrdinalIgnoreCase));

    static readonly HashSet<string> BroadNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "Program Files","Program Files (x86)","ProgramData","Users","AppData","Local","Roaming","LocalLow","steamapps","common",
        "Documents","Downloads","Desktop","Pictures","Videos","Music","OneDrive","SteamLibrary","Games","Programs"
    };

    /// Folders of old personal data that compress well. Never apps, games, system folders or code projects:
    /// compressing those can slow them down, and updates or builds undo it anyway.
    static IEnumerable<Node> CompressCandidates(Node root, Places places, CancellationToken ct)
    {
        var users = System.IO.Path.GetDirectoryName(Env("%USERPROFILE%"))!;
        var cutoff = DateTime.UtcNow.AddDays(-90);
        var results = new List<Node>();
        bool Broad(Node n, int depth) => depth == 0 || BroadNames.Contains(n.Name) || n.Name.StartsWith('.')
                                         || string.Equals(System.IO.Path.GetDirectoryName(n.FullPath), users, StringComparison.OrdinalIgnoreCase);
        void Walk(Node n, int depth, Node? top)
        {
            if (ct.IsCancellationRequested || !n.IsDir || n.Children == null || n.Compressible < 1 * GB) return;
            if (depth > 0 && (Safety.CompressBlockReason(n.FullPath) != null || places.AppReason(n.FullPath) != null || Places.IsCloudSynced(n.FullPath))) return;
            bool broad = Broad(n, depth);
            if (!broad && places.HasProjectMarker(n.FullPath)) return; // code project: builds rewrite files
            top = broad ? null : top ?? n;                             // highest non-broad folder above, e.g. an app's own folder
            bool cache = n.FullPath.Contains("cache", StringComparison.OrdinalIgnoreCase) || n.FullPath.Contains(@"\Temp", StringComparison.OrdinalIgnoreCase);
            // A good candidate is big, mostly compressible and hasn't been written to for months (WOF compression
            // is undone on files that get rewritten, so active folders gain nothing).
            if (!broad && !cache && n.LastWrite < cutoff && n.Compressible >= n.Size * 0.5)
            {
                // A folder with programs anywhere in it (or in the folder it belongs to) is an app, game or portable tool.
                if (!places.HasPrograms(top!.FullPath) && !places.InProject(n.FullPath)) results.Add(n);
                return;
            }
            foreach (var c in n.Children) Walk(c, depth + 1, top);
        }
        Walk(root, root.FullPath.TrimEnd('\\').Length == 2 ? 0 : 1, null);
        return results.OrderByDescending(n => n.Compressible).Take(25);
    }
}

public sealed class InstalledApp
{
    public string Name = "", Publisher = "", Version = "", InstallLocation = "", UninstallString = "";
    /// Set for Microsoft Store / Xbox app packages, which are removed with Remove-AppxPackage instead of an uninstaller.
    public string PackageFullName = "";
    public bool IsStoreApp => PackageFullName.Length > 0;
    public long Size;
    public string SizeSource = "";
    public DateTime? InstallDate;
}

public static class AppInventory
{
    /// Everything the Apps tab shows: classic programs plus Microsoft Store / Xbox app packages.
    public static List<InstalledApp> LoadAll(ScanResult? scan, Action<string>? log = null)
    {
        var apps = Load(scan);
        try
        {
            var names = new HashSet<string>(apps.Select(a => a.Name), StringComparer.OrdinalIgnoreCase);
            apps.AddRange(LoadStore(scan).Where(a => !names.Contains(a.Name)));
        }
        catch (Exception ex) { log?.Invoke("Couldn't list Store/Xbox apps: " + ex.Message); }
        return apps.OrderByDescending(a => a.Size).ToList();
    }

    // Store plumbing that other apps depend on; removing it breaks the Store or Xbox games.
    static readonly HashSet<string> KeepPackages = new(StringComparer.OrdinalIgnoreCase)
    {
        "Microsoft.WindowsStore", "Microsoft.DesktopAppInstaller", "Microsoft.GamingApp", "Microsoft.GamingServices",
        "Microsoft.XboxIdentityProvider", "Microsoft.StorePurchaseApp", "Microsoft.Xbox.TCUI", "Microsoft.SecHealthUI"
    };

    const string StoreQuery = """
        $ErrorActionPreference = 'SilentlyContinue'
        $start = @{}
        Get-StartApps | ForEach-Object { if ($_.AppID -match '^([^!]+)!' -and -not $start.ContainsKey($matches[1])) { $start[$matches[1]] = $_.Name } }
        $out = Get-AppxPackage -PackageTypeFilter Main | Where-Object { $_.SignatureKind -eq 'Store' -and -not $_.NonRemovable -and -not $_.IsFramework -and $start.ContainsKey($_.PackageFamilyName) } |
          ForEach-Object { [pscustomobject]@{ Display = $start[$_.PackageFamilyName]; Name = $_.Name; Full = $_.PackageFullName; Version = "$($_.Version)"; Location = $_.InstallLocation } }
        ConvertTo-Json -Compress -InputObject @($out)
        """;

    sealed record StorePkg(string Display, string Name, string Full, string Version, string? Location);

    /// Microsoft Store and Xbox app packages that have a Start menu entry (i.e. real apps, not codecs or plumbing).
    public static List<InstalledApp> LoadStore(ScanResult? scan)
    {
        var psi = new System.Diagnostics.ProcessStartInfo("powershell.exe")
        {
            UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true,
            StandardOutputEncoding = System.Text.Encoding.UTF8
        };
        foreach (var a in new[] { "-NoProfile", "-NonInteractive", "-ExecutionPolicy", "Bypass", "-Command",
                                  "[Console]::OutputEncoding = [Text.Encoding]::UTF8; " + StoreQuery })
            psi.ArgumentList.Add(a);
        using var p = System.Diagnostics.Process.Start(psi)!;
        p.ErrorDataReceived += (_, _) => { };
        p.BeginErrorReadLine();
        var json = p.StandardOutput.ReadToEnd();
        p.WaitForExit(60_000);
        var pkgs = System.Text.Json.JsonSerializer.Deserialize<List<StorePkg>>(json.Trim() is { Length: > 0 } j ? j : "[]") ?? new();

        var xbox = XboxGameFolders();
        var result = new List<InstalledApp>();
        foreach (var k in pkgs)
        {
            if (KeepPackages.Contains(k.Name)) continue;
            // Xbox app games live in e.g. C:\XboxGames\<Game>; prefer that real folder over the WindowsApps view of it.
            string loc = xbox.TryGetValue(k.Name, out var gameDir) ? gameDir : k.Location ?? "";
            string manifest = gameDir != null ? Path.Combine(gameDir, "Content", "appxmanifest.xml") : Path.Combine(loc, "AppxManifest.xml");
            var app = new InstalledApp
            {
                Name = k.Display.Trim(),
                Publisher = ManifestPublisher(manifest) ?? (gameDir != null ? "Xbox app" : "Microsoft Store"),
                Version = k.Version,
                InstallLocation = loc,
                PackageFullName = k.Full,
            };
            if (loc.Length > 3 && Directory.Exists(loc))
            {
                try { app.InstallDate = Directory.GetCreationTime(loc); } catch { }
                Node? node = null;
                try { node = scan?.Root.Find(Path.GetFullPath(loc)); } catch { }
                app.Size = node?.Size ?? Scanner.QuickSize(loc).bytes;
                app.SizeSource = "measured";
            }
            result.Add(app);
        }
        return result;
    }

    /// Maps package name -> game folder for every Xbox app library (X:\XboxGames by default, or as listed in X:\.GamingRoot).
    static Dictionary<string, string> XboxGameFolders()
    {
        var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var drive in DriveInfo.GetDrives().Where(d => d.DriveType == DriveType.Fixed && d.IsReady))
        {
            var libs = new List<string> { Path.Combine(drive.RootDirectory.FullName, "XboxGames") };
            try
            {
                // .GamingRoot: "RGBX", a 4-byte count, then null-terminated UTF-16 folder paths relative to the drive.
                var b = File.ReadAllBytes(Path.Combine(drive.RootDirectory.FullName, ".GamingRoot"));
                if (b.Length > 8)
                    foreach (var rel in System.Text.Encoding.Unicode.GetString(b, 8, (b.Length - 8) & ~1).Split('\0', StringSplitOptions.RemoveEmptyEntries))
                        libs.Add(Path.Combine(drive.RootDirectory.FullName, rel.TrimStart('\\')));
            }
            catch { }
            foreach (var lib in libs.Distinct(StringComparer.OrdinalIgnoreCase).Where(Directory.Exists))
                foreach (var game in Directory.GetDirectories(lib))
                    if (ManifestIdentity(Path.Combine(game, "Content", "appxmanifest.xml")) is string id)
                        map.TryAdd(id, game);
        }
        return map;
    }

    static System.Xml.Linq.XElement? ManifestRoot(string path)
    {
        try { return File.Exists(path) ? System.Xml.Linq.XDocument.Load(path).Root : null; } catch { return null; }
    }
    static string? ManifestIdentity(string path) =>
        ManifestRoot(path)?.Elements().FirstOrDefault(e => e.Name.LocalName == "Identity")?.Attribute("Name")?.Value;
    static string? ManifestPublisher(string path)
    {
        var v = ManifestRoot(path)?.Descendants().FirstOrDefault(e => e.Name.LocalName == "PublisherDisplayName")?.Value?.Trim();
        return string.IsNullOrEmpty(v) || v.StartsWith("ms-resource:", StringComparison.OrdinalIgnoreCase) ? null : v;
    }

    /// Classic (Win32) programs from the registry's Uninstall keys.
    public static List<InstalledApp> Load(ScanResult? scan)
    {
        var apps = new Dictionary<string, InstalledApp>(StringComparer.OrdinalIgnoreCase);
        var roots = new (RegistryKey hive, string path)[]
        {
            (Registry.LocalMachine, @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall"),
            (Registry.LocalMachine, @"SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\Uninstall"),
            (Registry.CurrentUser, @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall"),
        };
        foreach (var (hive, path) in roots)
        {
            using var k = hive.OpenSubKey(path);
            if (k == null) continue;
            foreach (var sub in k.GetSubKeyNames())
            {
                try
                {
                    using var a = k.OpenSubKey(sub);
                    if (a == null) continue;
                    var name = a.GetValue("DisplayName") as string;
                    var un = a.GetValue("UninstallString") as string;
                    if (string.IsNullOrWhiteSpace(name) || string.IsNullOrWhiteSpace(un)) continue;
                    if (a.GetValue("SystemComponent") is int sc && sc == 1) continue;
                    if (a.GetValue("ParentKeyName") != null) continue; // updates/patches
                    var app = new InstalledApp
                    {
                        Name = name.Trim(),
                        Publisher = (a.GetValue("Publisher") as string ?? "").Trim(),
                        Version = a.GetValue("DisplayVersion") as string ?? "",
                        InstallLocation = (a.GetValue("InstallLocation") as string ?? "").Trim().Trim('"'),
                        UninstallString = un,
                    };
                    if (a.GetValue("EstimatedSize") is int kb && kb > 0) { app.Size = kb * 1024L; app.SizeSource = "reported"; }
                    if (a.GetValue("InstallDate") is string d && DateTime.TryParseExact(d, "yyyyMMdd", null, System.Globalization.DateTimeStyles.None, out var dt))
                        app.InstallDate = dt;
                    if (scan != null && app.InstallLocation.Length > 3)
                    {
                        try
                        {
                            var node = scan.Root.Find(Path.GetFullPath(app.InstallLocation));
                            if (node != null && node.Size > 0) { app.Size = node.Size; app.SizeSource = "measured"; }
                        }
                        catch { }
                    }
                    var key = app.Name + "|" + app.Version;
                    if (!apps.TryGetValue(key, out var existing) || existing.Size < app.Size) apps[key] = app;
                }
                catch { }
            }
        }
        return apps.Values.OrderByDescending(a => a.Size).ToList();
    }
}
