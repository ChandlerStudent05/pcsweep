using System.Diagnostics;
using System.Runtime.InteropServices;

namespace PCSweep;

public static class Safety
{
    static string N(string p) => Path.GetFullPath(p).TrimEnd('\\');
    static bool Under(string path, string root) =>
        !string.IsNullOrEmpty(root) &&
        (path.Equals(N(root), StringComparison.OrdinalIgnoreCase) || path.StartsWith(N(root) + "\\", StringComparison.OrdinalIgnoreCase));
    static bool Is(string path, string root) => !string.IsNullOrEmpty(root) && path.Equals(N(root), StringComparison.OrdinalIgnoreCase);

    static string Env(Environment.SpecialFolder f) => Environment.GetFolderPath(f);

    /// Returns a reason the path must not be deleted/recycled by hand, or null if allowed.
    public static string? DeleteBlockReason(string path)
    {
        string p;
        try { p = N(path); } catch { return "Invalid path"; }
        string win = Env(Environment.SpecialFolder.Windows);
        string drive = Path.GetPathRoot(p)!.TrimEnd('\\');

        if (p.Length <= 3 || p.Equals(drive, StringComparison.OrdinalIgnoreCase)) return "Drive root";
        if (Path.GetDirectoryName(p)?.TrimEnd('\\').Equals(drive, StringComparison.OrdinalIgnoreCase) == true && File.Exists(p))
            return "System file in drive root";
        if (Under(p, win)) return "Windows system folder";
        foreach (var f in new[] { Environment.SpecialFolder.ProgramFiles, Environment.SpecialFolder.ProgramFilesX86 })
            if (Under(p, Env(f))) return "Installed program - use the Apps tab to uninstall instead";
        if (Is(p, Env(Environment.SpecialFolder.CommonApplicationData))) return "ProgramData root";
        var prof = Env(Environment.SpecialFolder.UserProfile);
        foreach (var sub in new[] { "AppData", @"AppData\LocalLow", "OneDrive" })
            if (Is(p, Path.Combine(prof, sub))) return "Top-level app data folder";
        string users = Path.GetDirectoryName(N(Env(Environment.SpecialFolder.UserProfile))) ?? "";
        if (Is(p, users)) return "Users folder";
        if (Path.GetDirectoryName(p)?.Equals(users, StringComparison.OrdinalIgnoreCase) == true) return "A user profile folder";
        foreach (var f in new[] { Environment.SpecialFolder.ApplicationData, Environment.SpecialFolder.LocalApplicationData,
                                  Environment.SpecialFolder.Desktop, Environment.SpecialFolder.MyDocuments,
                                  Environment.SpecialFolder.MyPictures, Environment.SpecialFolder.MyMusic, Environment.SpecialFolder.MyVideos })
            if (Is(p, Env(f))) return "Top-level personal folder";
        if (Is(p, Path.Combine(Env(Environment.SpecialFolder.UserProfile), "Downloads"))) return "Top-level personal folder";
        var lower = p.ToLowerInvariant();
        if (lower.Contains("\\$recycle.bin") || lower.Contains("\\system volume information")) return "Protected system area";
        return null;
    }

    /// Returns a reason a folder's contents must not be emptied (DeleteContents), or null if allowed.
    /// Looser than DeleteBlockReason on purpose: cache folders such as C:\Windows\Temp or Steam's shader cache live inside
    /// Windows or Program Files, so only the places whose contents ARE the system, programs or personal files are refused.
    public static string? ClearContentsBlockReason(string path)
    {
        string p;
        try { p = N(path); } catch { return "Invalid path"; }
        string drive = Path.GetPathRoot(p)!.TrimEnd('\\');
        if (p.Length <= 3 || p.Equals(drive, StringComparison.OrdinalIgnoreCase)) return "Drive root";

        string win = Env(Environment.SpecialFolder.Windows);
        if (Is(p, win)) return "Windows folder";
        foreach (var core in new[] { "System32", "SysWOW64", "WinSxS", "Boot", "Fonts", "assembly", "Microsoft.NET", "servicing" })
            if (Under(p, Path.Combine(win, core))) return "Windows system files";

        foreach (var f in new[] { Environment.SpecialFolder.ProgramFiles, Environment.SpecialFolder.ProgramFilesX86 })
            if (Is(p, Env(f))) return "Program Files folder";
        if (Is(p, Env(Environment.SpecialFolder.CommonApplicationData))) return "ProgramData root";

        var prof = Env(Environment.SpecialFolder.UserProfile);
        string users = Path.GetDirectoryName(N(prof)) ?? "";
        if (Is(p, users)) return "Users folder";
        if (Path.GetDirectoryName(p)?.Equals(users, StringComparison.OrdinalIgnoreCase) == true) return "A user profile folder";
        foreach (var sub in new[] { "AppData", @"AppData\LocalLow" })
            if (Is(p, Path.Combine(prof, sub))) return "Top-level app data folder";
        foreach (var f in new[] { Environment.SpecialFolder.ApplicationData, Environment.SpecialFolder.LocalApplicationData })
            if (Is(p, Env(f))) return "Top-level app data folder";

        // Anything inside personal or cloud-synced folders is someone's files, never a cache.
        // (both where Windows says the folder is, which may be inside OneDrive, and its usual place in the profile)
        foreach (var f in new[] { Environment.SpecialFolder.Desktop, Environment.SpecialFolder.MyDocuments, Environment.SpecialFolder.MyPictures,
                                  Environment.SpecialFolder.MyMusic, Environment.SpecialFolder.MyVideos })
            if (Under(p, Env(f))) return "Personal files";
        foreach (var name in new[] { "Desktop", "Documents", "Downloads", "Pictures", "Music", "Videos" })
            if (Under(p, Path.Combine(prof, name))) return "Personal files";
        if (p.StartsWith(N(prof) + "\\OneDrive", StringComparison.OrdinalIgnoreCase)) return "Cloud-synced folder";   // (also "OneDrive - Company")

        var lower = p.ToLowerInvariant();
        if (lower.Contains("\\$recycle.bin") || lower.Contains("\\system volume information")) return "Protected system area";
        return null;
    }

    /// Folders that may never be compressed (OS boot files / VM disks etc).
    public static string? CompressBlockReason(string path)
    {
        string p = N(path);
        string drive = Path.GetPathRoot(p)!.TrimEnd('\\');
        if (p.Equals(drive, StringComparison.OrdinalIgnoreCase)) return "Drive root - choose a sub-folder";
        if (Under(p, Env(Environment.SpecialFolder.Windows))) return "Windows folder (use 'compact /compactos' instead)";
        var lower = p.ToLowerInvariant();
        if (lower.Contains("\\$recycle.bin") || lower.Contains("\\system volume information")) return "Protected system area";
        return null;
    }
}

public static class Actions
{
    // ---------- Recycle Bin via SHFileOperation ----------
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    struct SHFILEOPSTRUCT
    {
        public IntPtr hwnd;
        public uint wFunc;
        public string pFrom;
        public string? pTo;
        public ushort fFlags;
        public bool fAnyOperationsAborted;
        public IntPtr hNameMappings;
        public string? lpszProgressTitle;
    }
    [DllImport("shell32.dll", CharSet = CharSet.Unicode)] static extern int SHFileOperation(ref SHFILEOPSTRUCT op);
    const uint FO_DELETE = 3;
    const ushort FOF_SILENT = 0x4, FOF_NOCONFIRMATION = 0x10, FOF_ALLOWUNDO = 0x40, FOF_NOERRORUI = 0x400, FOF_WANTNUKEWARNING = 0x4000;

    public static void Recycle(string path)
    {
        if (Safety.DeleteBlockReason(path) is string why) throw new InvalidOperationException($"Blocked: {why}");
        if (!File.Exists(path) && !Directory.Exists(path)) throw new FileNotFoundException("The file is no longer there (moved, renamed or already deleted).", path);
        // Only local fixed drives have a Recycle Bin; elsewhere Windows would delete permanently.
        var drive = new DriveInfo(Path.GetPathRoot(Path.GetFullPath(path))!);
        if (drive.DriveType != DriveType.Fixed) throw new InvalidOperationException("This drive has no Recycle Bin, so PC Sweep won't delete from it.");
        var op = new SHFILEOPSTRUCT
        {
            wFunc = FO_DELETE,
            pFrom = Path.GetFullPath(path) + "\0\0",
            fFlags = FOF_ALLOWUNDO | FOF_NOCONFIRMATION | FOF_SILENT | FOF_WANTNUKEWARNING // asks before anything too big for the bin is destroyed
        };
        int rc = SHFileOperation(ref op);
        if (op.fAnyOperationsAborted) throw new OperationCanceledException("Cancelled - nothing was deleted");
        if (rc != 0) throw new IOException($"Recycle failed (code 0x{rc:X})");
        if (File.Exists(path) || Directory.Exists(path)) throw new IOException("Item still exists (in use or access denied)");
    }

    /// Recycles one copy of a duplicated file, but only if the copy being kept is still there and neither file has
    /// changed since they were compared. Otherwise nothing is touched.
    public static void RecycleDuplicate(string path, DateTime lastWriteUtc, string keepPath, DateTime keepLastWriteUtc)
    {
        if (string.Equals(Path.GetFullPath(path), Path.GetFullPath(keepPath), StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("Left alone: this is the copy being kept.");
        FileInfo dup = new(path), keep = new(keepPath);
        if (!dup.Exists) throw new FileNotFoundException("The file is no longer there (moved, renamed or already deleted).", path);
        if (!keep.Exists) throw new InvalidOperationException("Left alone: the copy that was going to be kept is no longer there.");
        if (keep.Length != dup.Length || dup.LastWriteTimeUtc != lastWriteUtc || keep.LastWriteTimeUtc != keepLastWriteUtc)
            throw new InvalidOperationException("Left alone: one of the two files has changed since the scan. Refresh suggestions to compare them again.");
        Recycle(path);
    }

    /// Permanently deletes everything inside a cache/temp folder, skipping files that are in use.
    /// With olderThanUtc set, files created or changed after that time are kept (they may be work in progress).
    /// Returns bytes freed.
    public static long DeleteContents(string dir, Action<string>? log = null, DateTime? olderThanUtc = null)
    {
        if (Safety.ClearContentsBlockReason(dir) is string why) throw new InvalidOperationException($"Blocked: {why}");
        if (!Directory.Exists(dir)) return 0;
        int skipped = 0, kept = 0;
        long freed = DeleteInside(new DirectoryInfo(dir), olderThanUtc, ref skipped, ref kept);
        if (skipped > 0) log?.Invoke($"  {skipped:N0} item(s) in {dir} were in use or locked and were skipped");
        if (kept > 0) log?.Invoke($"  {kept:N0} recently used item(s) in {dir} were kept");
        return freed;
    }

    static bool IsRecent(FileSystemInfo i, DateTime? cutoff) =>
        cutoff is DateTime c && (i.LastWriteTimeUtc >= c || i.CreationTimeUtc >= c);

    static long DeleteInside(DirectoryInfo dir, DateTime? cutoff, ref int skipped, ref int kept)
    {
        long freed = 0;
        var opts = new EnumerationOptions { IgnoreInaccessible = true, RecurseSubdirectories = false, AttributesToSkip = 0 };
        foreach (var f in dir.EnumerateFiles("*", opts))
        {
            try
            {
                if (IsRecent(f, cutoff)) { kept++; continue; }
                var len = f.Length; f.Attributes = FileAttributes.Normal; f.Delete(); freed += len;
            }
            catch { skipped++; }
        }
        foreach (var di in dir.EnumerateDirectories("*", opts))
        {
            try
            {
                if ((di.Attributes & FileAttributes.ReparsePoint) != 0) // remove the link, never its target
                {
                    if (IsRecent(di, cutoff)) kept++; else di.Delete();
                    continue;
                }
                freed += DeleteInside(di, cutoff, ref skipped, ref kept);
                // Only remove the folder once it is empty (anything kept or locked stays, along with its folder).
                if (!IsRecent(di, cutoff) && !di.EnumerateFileSystemInfos("*", opts).Any()) di.Delete(false);
            }
            catch { skipped++; }
        }
        return freed;
    }

    // ---------- Recycle Bin size / empty ----------
    // Default (8-byte) alignment, as 64-bit Windows lays this out: 24 bytes. (Pack = 4 gives the 32-bit layout of
    // 20 bytes, which 64-bit Windows rejects with E_INVALIDARG, so the bin always looked empty.)
    [StructLayout(LayoutKind.Sequential)]
    struct SHQUERYRBINFO { public int cbSize; public long i64Size; public long i64NumItems; }
    [DllImport("shell32.dll", CharSet = CharSet.Unicode)] static extern int SHQueryRecycleBin(string? root, ref SHQUERYRBINFO info);
    [DllImport("shell32.dll", CharSet = CharSet.Unicode)] static extern int SHEmptyRecycleBin(IntPtr hwnd, string? root, uint flags);

    public static (long size, long items) RecycleBinInfo()
    {
        var i = new SHQUERYRBINFO { cbSize = Marshal.SizeOf<SHQUERYRBINFO>() };
        return SHQueryRecycleBin(null, ref i) == 0 ? (i.i64Size, i.i64NumItems) : (0, 0);
    }
    public static void EmptyRecycleBin()
    {
        int rc = SHEmptyRecycleBin(IntPtr.Zero, null, 0x1 | 0x2 | 0x4);
        if (rc != 0 && rc != unchecked((int)0x8000FFFF)) throw new IOException($"Empty Recycle Bin failed (0x{rc:X})"); // E_UNEXPECTED = already empty
    }

    // ---------- Individual Recycle Bin items ----------
    // Each deleted item is a pair in X:\$Recycle.Bin\<your user SID>\: $Ixxxxxx (where it came from, its size, when it was
    // deleted) and $Rxxxxxx (the file or folder itself). Reading the $I files needs no admin and no Shell COM.
    public sealed class RecycledItem
    {
        public string OriginalPath = "", IndexFile = "", DataPath = "";
        public long Size;
        public DateTime Deleted;
        public string Name => Path.GetFileName(OriginalPath);
        public string From => Path.GetDirectoryName(OriginalPath) ?? "";
    }

    static string? UserSid => System.Security.Principal.WindowsIdentity.GetCurrent().User?.Value;

    /// Everything in the current user's Recycle Bin on every fixed drive, newest first.
    public static List<RecycledItem> ListRecycleBin()
    {
        var list = new List<RecycledItem>();
        if (UserSid is not string sid) return list;
        foreach (var drive in DriveInfo.GetDrives().Where(d => d.DriveType == DriveType.Fixed && d.IsReady))
        {
            List<string> index;
            try { index = Directory.EnumerateFiles(Path.Combine(drive.RootDirectory.FullName, "$Recycle.Bin", sid), "$I*").ToList(); }
            catch { continue; }
            foreach (var f in index)
                if (ReadRecycleIndex(f) is RecycledItem it) list.Add(it);
        }
        return list.OrderByDescending(i => i.Deleted).ToList();
    }

    static RecycledItem? ReadRecycleIndex(string indexFile)
    {
        try
        {
            var b = File.ReadAllBytes(indexFile);
            if (b.Length < 24) return null;
            long version = BitConverter.ToInt64(b, 0), size = BitConverter.ToInt64(b, 8);
            var deleted = DateTime.FromFileTime(BitConverter.ToInt64(b, 16));
            string original;
            if (version >= 2)   // Windows 10/11: a length, then the path
            {
                int chars = BitConverter.ToInt32(b, 24);
                original = System.Text.Encoding.Unicode.GetString(b, 28, Math.Min(chars * 2, b.Length - 28)).TrimEnd('\0');
            }
            else                // Vista to 8.1: a fixed 260-character path
                original = System.Text.Encoding.Unicode.GetString(b, 24, Math.Min(520, b.Length - 24)).Split('\0')[0];
            var data = Path.Combine(Path.GetDirectoryName(indexFile)!, "$R" + Path.GetFileName(indexFile)[2..]);
            if (!File.Exists(data) && !Directory.Exists(data)) return null;   // leftover record with nothing behind it
            return new RecycledItem { OriginalPath = original, IndexFile = indexFile, DataPath = data, Size = size, Deleted = deleted };
        }
        catch { return null; }
    }

    /// Permanently deletes one Recycle Bin item. Returns bytes freed.
    public static long DeleteRecycled(RecycledItem item)
    {
        // Only ever touches a $I/$R pair inside this user's own Recycle Bin folder.
        string dir = Path.GetDirectoryName(item.IndexFile) ?? "";
        bool ok = UserSid is string sid
                  && dir.EndsWith(@"\$Recycle.Bin\" + sid, StringComparison.OrdinalIgnoreCase)
                  && Path.GetFileName(item.IndexFile).StartsWith("$I", StringComparison.Ordinal)
                  && Path.GetFileName(item.DataPath).StartsWith("$R", StringComparison.Ordinal)
                  && string.Equals(Path.GetDirectoryName(item.DataPath), dir, StringComparison.OrdinalIgnoreCase);
        if (!ok) throw new InvalidOperationException("Not a Recycle Bin item: " + item.DataPath);

        if (Directory.Exists(item.DataPath))
        {
            var di = new DirectoryInfo(item.DataPath);
            if ((di.Attributes & FileAttributes.ReparsePoint) != 0) di.Delete();   // a link: remove it, never its target
            else
            {
                int skipped = 0, kept = 0;
                DeleteInside(di, null, ref skipped, ref kept);
                di.Delete(false);   // throws if something inside was locked, so the item stays listed
            }
        }
        else if (File.Exists(item.DataPath))
        {
            File.SetAttributes(item.DataPath, FileAttributes.Normal);
            File.Delete(item.DataPath);
        }
        File.Delete(item.IndexFile);   // only once the item itself is gone
        return item.Size;
    }

    // ---------- NTFS / WOF compression ----------
    /// Compresses a folder with Windows' built-in compact.exe (LZX). Files stay fully usable.
    public static void Compress(string path, Action<string>? log, CancellationToken ct)
    {
        if (Safety.CompressBlockReason(path) is string why) throw new InvalidOperationException($"Blocked: {why}");
        bool isFile = File.Exists(path);
        var psi = new ProcessStartInfo("compact.exe")
        {
            UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true
        };
        psi.ArgumentList.Add("/c");
        if (isFile) psi.ArgumentList.Add(path);
        else { psi.ArgumentList.Add("/s:" + path); }
        psi.ArgumentList.Add("/a"); psi.ArgumentList.Add("/i"); psi.ArgumentList.Add("/q");
        psi.ArgumentList.Add("/exe:lzx");
        using var p = Process.Start(psi)!;
        p.OutputDataReceived += (_, e) => { };
        p.ErrorDataReceived += (_, e) => { };
        p.BeginOutputReadLine(); p.BeginErrorReadLine();
        while (!p.WaitForExit(500))
            if (ct.IsCancellationRequested) { try { p.Kill(); } catch { } throw new OperationCanceledException(); }
        if (p.ExitCode != 0) log?.Invoke($"  compact.exe exited with code {p.ExitCode} for {path} (some files may be in use)");
    }

    // ---------- Uninstall ----------
    public static (string exe, string args) ParseCommand(string uninstallString)
    {
        var s = uninstallString.Trim();
        string exe, args;
        if (s.StartsWith('"'))
        {
            int end = s.IndexOf('"', 1);
            if (end < 0) end = s.Length;
            exe = s.Substring(1, end - 1); args = end + 1 < s.Length ? s.Substring(end + 1).Trim() : "";
        }
        else
        {
            int i = s.IndexOf(".exe", StringComparison.OrdinalIgnoreCase);
            if (i > 0) { exe = s.Substring(0, i + 4); args = s.Substring(i + 4).Trim(); }
            else { int sp = s.IndexOf(' '); exe = sp > 0 ? s[..sp] : s; args = sp > 0 ? s[(sp + 1)..] : ""; }
        }
        // MsiExec "/I{guid}" opens the modify screen; ask for uninstall instead.
        if (exe.EndsWith("msiexec.exe", StringComparison.OrdinalIgnoreCase) || exe.Equals("msiexec", StringComparison.OrdinalIgnoreCase))
            args = System.Text.RegularExpressions.Regex.Replace(args, @"(?i)/I\s*\{", "/X{");
        return (Environment.ExpandEnvironmentVariables(exe), args);
    }

    public static Process? LaunchUninstaller(string uninstallString)
    {
        var (exe, args) = ParseCommand(uninstallString);
        return Process.Start(new ProcessStartInfo(exe, args) { UseShellExecute = true });
    }

    /// Removes a Microsoft Store / Xbox app package for the current user (same as Settings > Apps > Uninstall).
    public static async Task RemoveStoreApp(string packageFullName)
    {
        if (!System.Text.RegularExpressions.Regex.IsMatch(packageFullName, @"^[\w.\-~]+$"))
            throw new ArgumentException("Unexpected package name: " + packageFullName);
        var psi = new ProcessStartInfo("powershell.exe")
        {
            UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true
        };
        foreach (var a in new[] { "-NoProfile", "-NonInteractive", "-Command", $"Remove-AppxPackage -Package '{packageFullName}' -ErrorAction Stop" })
            psi.ArgumentList.Add(a);
        using var p = Process.Start(psi)!;
        var err = p.StandardError.ReadToEndAsync();
        await p.StandardOutput.ReadToEndAsync();
        await p.WaitForExitAsync();
        var msg = (await err).Trim();
        if (p.ExitCode != 0 || msg.Length > 0)
            throw new IOException(msg.Length > 0 ? msg.Split('\n')[0].Trim() : $"Remove-AppxPackage exited with code {p.ExitCode}");
    }

    public static void OpenInExplorer(string path)
    {
        if (File.Exists(path)) Process.Start("explorer.exe", $"/select,\"{path}\"");
        else if (Directory.Exists(path)) Process.Start("explorer.exe", $"\"{path}\"");
    }
}
