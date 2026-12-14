using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text.RegularExpressions;
using Microsoft.Win32.SafeHandles;

namespace PCSweep;

/// Finds files with exactly the same contents.
///
/// Reading every file in full would take as long as copying the whole drive, so it narrows down in three steps and only
/// the last one reads whole files:
///   1. Same length.          Free: the scan already knows every length. Different lengths can't be identical.
///   2. Same first 64 KB.     One short read per file. Throws out most look-alikes (same length, different content).
///   3. Same SHA-256 of the whole file. A fingerprint of every byte; two different files sharing one doesn't happen in practice.
public static class DuplicateFinder
{
    const int HeadBytes = 64 * 1024;

    /// Groups of two or more identical files. Never changes anything on disk.
    public static List<List<FileRef>> Find(IEnumerable<FileRef> files, Action<string> progress, CancellationToken ct)
    {
        var sameLength = files.GroupBy(f => f.Length).Where(g => g.Count() > 1).Select(g => g.ToList()).ToList();
        progress($"Looking for duplicate files: {sameLength.Sum(g => g.Count):N0} share a size with another file");
        var sameStart = Regroup(sameLength, f => Fingerprint(f, HeadBytes, ct), null, ct);

        long total = sameStart.Sum(g => g.Sum(f => f.Length)), done = 0;
        var same = Regroup(sameStart, f => Fingerprint(f, long.MaxValue, ct), g =>
        {
            done += g.Sum(f => f.Length);
            progress($"Comparing possible duplicates: {Fmt.Size(done)} of {Fmt.Size(total)}");
        }, ct);

        // Hard links are two names for one file on disk: removing one frees nothing, so count each real file once.
        return same.Select(g => g.GroupBy(f => FileId(f.Path) ?? f.Path).Select(x => x.First()).ToList()).Where(g => g.Count > 1).ToList();
    }

    /// Splits each group into smaller groups of files with the same fingerprint, dropping any file left on its own.
    static List<List<FileRef>> Regroup(List<List<FileRef>> groups, Func<FileRef, string?> fingerprint, Action<List<FileRef>>? afterGroup, CancellationToken ct)
    {
        var result = new List<List<FileRef>>();
        foreach (var g in groups)
        {
            if (ct.IsCancellationRequested) break;
            var prints = new string?[g.Count];
            Parallel.For(0, g.Count, new ParallelOptions { MaxDegreeOfParallelism = 4 }, i => prints[i] = fingerprint(g[i]));
            result.AddRange(Enumerable.Range(0, g.Count).Where(i => prints[i] != null).GroupBy(i => prints[i]!)
                .Where(x => x.Count() > 1).Select(x => x.Select(i => g[i]).ToList()));
            afterGroup?.Invoke(g);
        }
        return result;
    }

    /// SHA-256 of the first `limit` bytes of the file, or null if it can't be read, has changed size since the scan,
    /// or the check was cancelled. A file with no fingerprint is simply never reported as a duplicate.
    static string? Fingerprint(FileRef f, long limit, CancellationToken ct)
    {
        try
        {
            using var fs = new FileStream(f.Path, FileMode.Open, FileAccess.Read, FileShare.Read, 1, FileOptions.SequentialScan);
            if (fs.Length != f.Length) return null;
            using var sha = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            var buf = new byte[limit <= HeadBytes ? HeadBytes : 1024 * 1024];
            long left = Math.Min(limit, f.Length);
            while (left > 0)
            {
                if (ct.IsCancellationRequested) return null;
                int n = fs.Read(buf, 0, (int)Math.Min(buf.Length, left));
                if (n <= 0) return null;   // shorter than expected: it changed while being read
                sha.AppendData(buf, 0, n);
                left -= n;
            }
            return Convert.ToHexString(sha.GetHashAndReset());
        }
        catch { return null; }
    }

    static readonly Regex CopyName = new(@"(\(\d+\)| - Copy( \(\d+\))?|_copy| copy)$|^Copy of ", RegexOptions.IgnoreCase | RegexOptions.Compiled);

    /// Which copy stays: one outside Downloads if there is one, then the oldest; on a tie, the one that isn't named
    /// like a copy ("report (1).pdf", "report - Copy.pdf"), then the shortest path.
    public static FileRef PickKeeper(List<FileRef> group, string downloads)
    {
        var dl = downloads.TrimEnd('\\') + "\\";
        return group.OrderBy(f => f.Path.StartsWith(dl, StringComparison.OrdinalIgnoreCase) ? 1 : 0)
                    .ThenBy(f => f.LastWrite)
                    .ThenBy(f => CopyName.IsMatch(Path.GetFileNameWithoutExtension(f.Name)) ? 1 : 0)
                    .ThenBy(f => f.Path.Length).ThenBy(f => f.Path, StringComparer.OrdinalIgnoreCase)
                    .First();
    }

    // ---------- Which file on disk a path really is ----------
    [StructLayout(LayoutKind.Sequential, Pack = 4)]   // (Windows packs this one to 4 bytes: 52 bytes in all)
    struct BY_HANDLE_FILE_INFORMATION
    {
        public uint Attributes; public long Created, Accessed, Written;
        public uint VolumeSerial, SizeHigh, SizeLow, Links, IndexHigh, IndexLow;
    }
    [DllImport("kernel32.dll", SetLastError = true)]
    static extern bool GetFileInformationByHandle(SafeFileHandle h, out BY_HANDLE_FILE_INFORMATION info);

    static string? FileId(string path)
    {
        try
        {
            using var h = File.OpenHandle(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            return GetFileInformationByHandle(h, out var i) ? $"{i.VolumeSerial:X8}:{i.IndexHigh:X8}{i.IndexLow:X8}" : null;
        }
        catch { return null; }
    }
}
