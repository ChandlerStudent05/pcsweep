using System.Collections.Concurrent;
using System.IO.Enumeration;
using System.Runtime.InteropServices;

namespace PCSweep;

public enum NodeKind { Directory, File, SmallFiles, FreeSpace, Unscanned }

public sealed class Node
{
    public string Name = "";
    public string FullPath = "";
    public long Size;              // bytes on disk
    public long Compressible;      // bytes that could benefit from NTFS compression
    public long FileCount;
    public NodeKind Kind;
    public Node? Parent;
    public List<Node>? Children;
    public DateTime LastWrite;     // newest file write time in this subtree (UTC)

    public bool IsDir => Kind == NodeKind.Directory;
    public bool IsReal => Kind is NodeKind.Directory or NodeKind.File;

    public Node? Find(string path)
    {
        path = path.TrimEnd('\\');
        var self = FullPath.TrimEnd('\\');
        if (path.Equals(self, StringComparison.OrdinalIgnoreCase)) return this;
        if (!path.StartsWith(self + "\\", StringComparison.OrdinalIgnoreCase) || Children == null) return null;
        var rest = path.Substring(self.Length + 1);
        var first = rest.Split('\\')[0];
        foreach (var c in Children)
            if (c.IsReal && c.Name.Equals(first, StringComparison.OrdinalIgnoreCase))
                return c.Find(path);
        return null;
    }
}

public sealed class LargeFile
{
    public string Path = "";
    public long Size;
    public DateTime LastWrite;
}

/// A file remembered for the duplicate check. Holds its folder's node rather than a full path string,
/// because a whole drive can have hundreds of thousands of these.
public sealed class FileRef
{
    public Node Dir = null!;
    public string Name = "";
    public long Length;            // real length in bytes (not size on disk): identical files have identical lengths
    public DateTime LastWrite;
    public string Path => System.IO.Path.Combine(Dir.FullPath, Name);
}

public sealed class ScanResult
{
    public Node Root = new();
    public List<LargeFile> LargeFiles = new();
    /// Every file big enough to be worth checking for duplicates.
    public List<FileRef> DupCandidates = new();
    public long DriveTotal, DriveFree;
    public bool IsDriveRoot;
    public long Errors;
}

public sealed class Scanner
{
    /// Files at least this big become their own slice; smaller ones are aggregated.
    public long KeepFileThreshold = 20L * 1024 * 1024;
    /// Files at least this big are remembered for "large file" suggestions.
    public long LargeFileThreshold = 200L * 1024 * 1024;

    /// Files at least this big are remembered for the duplicate check.
    public long DupFileThreshold = 1L * 1024 * 1024;

    public long FilesSeen, DirsSeen, BytesSeen, Errors;
    public volatile string CurrentPath = "";
    readonly ConcurrentBag<LargeFile> _large = new();
    readonly ConcurrentBag<FileRef> _dups = new();

    const FileAttributes RecallOnDataAccess = (FileAttributes)0x00400000;
    const FileAttributes RecallOnOpen = (FileAttributes)0x00040000;

    static readonly HashSet<string> Incompressible = new(StringComparer.OrdinalIgnoreCase)
    {
        ".jpg",".jpeg",".png",".gif",".webp",".heic",".heif",".avif",".mp4",".mkv",".avi",".mov",".wmv",".webm",".m4v",
        ".mp3",".aac",".flac",".ogg",".opus",".m4a",".wma",".zip",".7z",".rar",".gz",".xz",".bz2",".zst",".cab",".msi",
        ".iso",".jar",".apk",".docx",".xlsx",".pptx",".pdf",".vhd",".vhdx",".vmdk",".avhdx",".pst",".ost",".dmg",".br",".lz4",
        // already-compressed game images/archives and AI model weights
        ".rvz",".wbfs",".chd",".cso",".nsp",".xci",".cia",".pak",".ucas",".utoc",".safetensors",".gguf",".ckpt",".pt",".pth",".onnx"
    };

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern uint GetCompressedFileSizeW(string lpFileName, out uint lpFileSizeHigh);

    public static long OnDiskSize(string path, long logical)
    {
        uint lo = GetCompressedFileSizeW(path, out uint hi);
        if (lo == 0xFFFFFFFF && Marshal.GetLastWin32Error() != 0) return logical;
        return ((long)hi << 32) | lo;
    }

    struct Entry
    {
        public string Name;
        public bool IsDir;
        public long Size;
        public long Length;        // 0 for files that must not be read (cloud-only placeholders, links)
        public bool Compressible;
        public DateTime LastWrite;
    }

    public ScanResult Scan(string rootPath, CancellationToken ct)
    {
        rootPath = Path.GetFullPath(rootPath);
        var result = new ScanResult();
        var root = new Node { Name = rootPath, FullPath = rootPath, Kind = NodeKind.Directory };
        ScanDir(root, 0, ct);
        result.Root = root;
        result.LargeFiles = _large.OrderByDescending(f => f.Size).ToList();
        result.DupCandidates = _dups.ToList();
        result.Errors = Errors;

        var drive = new DriveInfo(Path.GetPathRoot(rootPath)!);
        result.IsDriveRoot = rootPath.TrimEnd('\\').Length == 2;
        try { result.DriveTotal = drive.TotalSize; result.DriveFree = drive.TotalFreeSpace; } catch { }
        if (result.IsDriveRoot && result.DriveTotal > 0)
        {
            long used = result.DriveTotal - result.DriveFree;
            long unscanned = Math.Max(0, used - root.Size);
            root.Children ??= new();
            if (unscanned > 0)
                root.Children.Add(new Node { Name = "System / unreadable", FullPath = rootPath, Kind = NodeKind.Unscanned, Size = unscanned, Parent = root });
            root.Children.Add(new Node { Name = "Free space", FullPath = rootPath, Kind = NodeKind.FreeSpace, Size = result.DriveFree, Parent = root });
        }
        return result;
    }

    void ScanDir(Node dir, int depth, CancellationToken ct)
    {
        if (ct.IsCancellationRequested) return;
        CurrentPath = dir.FullPath;
        Interlocked.Increment(ref DirsSeen);

        var entries = new List<Entry>();
        try
        {
            var opts = new EnumerationOptions { IgnoreInaccessible = true, AttributesToSkip = 0, RecurseSubdirectories = false, ReturnSpecialDirectories = false };
            var en = new FileSystemEnumerable<Entry>(dir.FullPath, (ref FileSystemEntry e) =>
            {
                var attr = e.Attributes;
                bool isDir = e.IsDirectory;
                if (isDir)
                {
                    // Never follow junctions/symlinks: they double-count or loop.
                    if ((attr & FileAttributes.ReparsePoint) != 0)
                        return new Entry { Name = "", IsDir = true, Size = -1 };
                    return new Entry { Name = e.FileName.ToString(), IsDir = true };
                }
                long size = e.Length, length = e.Length;
                if ((attr & FileAttributes.ReparsePoint) != 0) length = 0; // a link to a file elsewhere, not a copy
                if ((attr & (FileAttributes.Offline | RecallOnDataAccess | RecallOnOpen)) != 0)
                    size = length = 0; // cloud-only placeholder: takes no local space (and reading it would download it)
                else if (size >= 256 * 1024 || (attr & (FileAttributes.Compressed | FileAttributes.SparseFile | FileAttributes.ReparsePoint)) != 0)
                    // WOF (compact /exe) compression sets no attribute, so ask for the real on-disk size of anything non-trivial.
                    size = OnDiskSize(e.ToFullPath(), size);
                var name = e.FileName.ToString();
                bool comp = (attr & (FileAttributes.Compressed | FileAttributes.ReparsePoint | FileAttributes.SparseFile)) == 0
                            && size == e.Length && !Incompressible.Contains(Path.GetExtension(name));
                return new Entry { Name = name, IsDir = false, Size = size, Length = length, Compressible = comp, LastWrite = e.LastWriteTimeUtc.UtcDateTime };
            }, opts);
            foreach (var x in en) { if (x.Name.Length > 0) entries.Add(x); }
        }
        catch { Interlocked.Increment(ref Errors); }

        var children = new List<Node>();
        long smallSize = 0, smallCount = 0, smallComp = 0;
        DateTime smallNewest = default;
        var subdirs = new List<Node>();
        foreach (var e in entries)
        {
            if (e.IsDir)
            {
                var n = new Node { Name = e.Name, FullPath = Path.Combine(dir.FullPath, e.Name), Kind = NodeKind.Directory, Parent = dir };
                subdirs.Add(n);
                children.Add(n);
                continue;
            }
            Interlocked.Increment(ref FilesSeen);
            Interlocked.Add(ref BytesSeen, e.Size);
            dir.FileCount++;
            if (e.LastWrite > dir.LastWrite) dir.LastWrite = e.LastWrite;
            if (e.Compressible) dir.Compressible += e.Size;
            if (e.Size >= LargeFileThreshold)
                _large.Add(new LargeFile { Path = Path.Combine(dir.FullPath, e.Name), Size = e.Size, LastWrite = e.LastWrite });
            if (e.Length >= DupFileThreshold)
                _dups.Add(new FileRef { Dir = dir, Name = e.Name, Length = e.Length, LastWrite = e.LastWrite });
            if (e.Size >= KeepFileThreshold)
                children.Add(new Node { Name = e.Name, FullPath = Path.Combine(dir.FullPath, e.Name), Kind = NodeKind.File, Size = e.Size, FileCount = 1, Parent = dir, LastWrite = e.LastWrite });
            else { smallSize += e.Size; smallCount++; if (e.Compressible) smallComp += e.Size; if (e.LastWrite > smallNewest) smallNewest = e.LastWrite; }
        }
        if (smallCount > 0)
            children.Add(new Node { Name = $"{smallCount:N0} smaller files", FullPath = dir.FullPath, Kind = NodeKind.SmallFiles, Size = smallSize, FileCount = smallCount, Parent = dir, LastWrite = smallNewest });

        // Parallelise near the top of the tree, sequential below.
        if (depth < 16 && subdirs.Count > 1)
            Parallel.ForEach(subdirs, new ParallelOptions { CancellationToken = CancellationToken.None, MaxDegreeOfParallelism = Environment.ProcessorCount }, s => ScanDir(s, depth + 1, ct));
        else
            foreach (var s in subdirs) ScanDir(s, depth + 1, ct);

        long total = 0;
        foreach (var c in children)
        {
            total += c.Size;
            if (c.Kind == NodeKind.Directory) { dir.FileCount += c.FileCount; dir.Compressible += c.Compressible; if (c.LastWrite > dir.LastWrite) dir.LastWrite = c.LastWrite; }
        }
        children.RemoveAll(c => c.Kind == NodeKind.Directory && c.Size == 0 && c.FileCount == 0);
        children.Sort((a, b) => b.Size.CompareTo(a.Size));
        dir.Size = total;
        dir.Children = children.Count > 0 ? children : null;
    }

    /// Quick size of a folder (no tree kept). Returns (bytes, files).
    public static (long bytes, long files) QuickSize(string path, CancellationToken ct = default)
    {
        if (!Directory.Exists(path)) return (0, 0);
        var s = new Scanner { KeepFileThreshold = long.MaxValue, LargeFileThreshold = long.MaxValue, DupFileThreshold = long.MaxValue };
        var r = s.Scan(path, ct);
        return (r.Root.Size, r.Root.FileCount);
    }
}

public static class Fmt
{
    public static string Size(long b)
    {
        string[] u = { "B", "KB", "MB", "GB", "TB" };
        double v = b; int i = 0;
        while (v >= 1024 && i < u.Length - 1) { v /= 1024; i++; }
        return i == 0 ? $"{b} B" : $"{v:0.#} {u[i]}";
    }
}
