using System.Diagnostics;
using System.Runtime.InteropServices;
using Microsoft.Win32;

namespace PCSweep;

public enum StartupSource { RegistryUser, RegistryAllUsers, FolderUser, FolderAllUsers, StoreApp }

/// One thing Windows starts when you sign in.
public sealed class StartupItem
{
    public string Name = "";
    /// What actually runs (a command line, a file in a Startup folder, or a Store app's startup task).
    public string Command = "";
    public StartupSource Source;
    public bool Enabled;
    /// Set when Windows policy fixes the state, so it can't be changed here.
    public bool Locked;

    // Where this item's on/off switch is stored (see StartupApps).
    internal RegistryHive SwitchHive;
    internal string SwitchKey = "", SwitchValue = "";

    /// All-users switches live in HKEY_LOCAL_MACHINE, which only an administrator can write.
    public bool NeedsAdmin => SwitchHive == RegistryHive.LocalMachine;

    public string SourceText => Source switch
    {
        StartupSource.RegistryUser => "Registry (just you)",
        StartupSource.RegistryAllUsers => "Registry (all users)",
        StartupSource.FolderUser => "Startup folder (just you)",
        StartupSource.FolderAllUsers => "Startup folder (all users)",
        _ => "Store app"
    };
}

/// Lists what starts at sign-in and switches items on or off the same way Task Manager does.
///
/// Nothing is ever deleted. Windows keeps the list of startup items in one place and a separate on/off switch
/// for each in another, so turning an item off here can always be undone (here or in Task Manager):
///   - Classic apps: listed in the "Run" registry keys or the Startup folders; the switch is a 12-byte value under
///     Explorer\StartupApproved whose first byte is even for on, odd for off (no value at all means on).
///   - Store apps: each startup task has a "State" number: 2 = on, 1 = turned off by you, 0 = off until turned on.
public static class StartupApps
{
    const string RunKey = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Run";
    const string RunKey32 = @"SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\Run";
    const string Approved = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved";
    const string AppModel = @"Software\Classes\Local Settings\Software\Microsoft\Windows\CurrentVersion\AppModel";

    public static bool IsAdmin
    {
        get
        {
            using var id = System.Security.Principal.WindowsIdentity.GetCurrent();
            return new System.Security.Principal.WindowsPrincipal(id).IsInRole(System.Security.Principal.WindowsBuiltInRole.Administrator);
        }
    }

    static RegistryKey Base(RegistryHive hive) => RegistryKey.OpenBaseKey(hive, RegistryView.Registry64);

    /// Everything that starts at sign-in: enabled items first, then by name.
    public static List<StartupItem> List()
    {
        var list = new List<StartupItem>();
        AddRun(list, RegistryHive.CurrentUser, RunKey, "Run", StartupSource.RegistryUser);
        AddRun(list, RegistryHive.LocalMachine, RunKey, "Run", StartupSource.RegistryAllUsers);
        AddRun(list, RegistryHive.LocalMachine, RunKey32, "Run32", StartupSource.RegistryAllUsers);
        AddFolder(list, Environment.GetFolderPath(Environment.SpecialFolder.Startup), RegistryHive.CurrentUser, StartupSource.FolderUser);
        AddFolder(list, Environment.GetFolderPath(Environment.SpecialFolder.CommonStartup), RegistryHive.LocalMachine, StartupSource.FolderAllUsers);
        try { AddStore(list); } catch { }
        return list.OrderByDescending(i => i.Enabled).ThenBy(i => i.Name, StringComparer.OrdinalIgnoreCase).ToList();
    }

    static void AddRun(List<StartupItem> list, RegistryHive hive, string runKey, string approvedSub, StartupSource source)
    {
        try
        {
            using var root = Base(hive);
            using var k = root.OpenSubKey(runKey);
            if (k == null) return;
            foreach (var name in k.GetValueNames())
            {
                var cmd = k.GetValue(name)?.ToString() ?? "";
                if (name.Length == 0 || cmd.Trim().Length == 0) continue;
                var key = Approved + "\\" + approvedSub;
                list.Add(new StartupItem
                {
                    Name = FriendlyName(name, cmd), Command = cmd, Source = source,
                    Enabled = ReadSwitch(hive, key, name), SwitchHive = hive, SwitchKey = key, SwitchValue = name
                });
            }
        }
        catch { }
    }

    static void AddFolder(List<StartupItem> list, string folder, RegistryHive hive, StartupSource source)
    {
        try
        {
            if (folder.Length == 0 || !Directory.Exists(folder)) return;
            foreach (var file in Directory.GetFiles(folder))
            {
                var fileName = Path.GetFileName(file);
                if (fileName.Equals("desktop.ini", StringComparison.OrdinalIgnoreCase)) continue;
                var key = Approved + @"\StartupFolder";
                list.Add(new StartupItem
                {
                    Name = Path.GetFileNameWithoutExtension(file), Command = ShortcutTarget(file) ?? file, Source = source,
                    Enabled = ReadSwitch(hive, key, fileName), SwitchHive = hive, SwitchKey = key, SwitchValue = fileName
                });
            }
        }
        catch { }
    }

    static void AddStore(List<StartupItem> list)
    {
        using var root = Base(RegistryHive.CurrentUser);
        using var data = root.OpenSubKey(AppModel + @"\SystemAppData");
        if (data == null) return;
        var names = StoreAppNames(root);
        foreach (var family in data.GetSubKeyNames())
        {
            // Settings left behind by an app that has since been uninstalled have no installed package: skip them.
            if (!names.TryGetValue(family, out var display)) continue;
            using var pkg = data.OpenSubKey(family);
            if (pkg == null) continue;
            foreach (var task in pkg.GetSubKeyNames())
            {
                using var t = pkg.OpenSubKey(task);
                if (t?.GetValue("State") is not int state) continue;   // not a startup task
                list.Add(new StartupItem
                {
                    Name = display, Command = $"{family} (startup task \"{task}\")", Source = StartupSource.StoreApp,
                    Enabled = state is 2 or 4, Locked = state is 3 or 4,
                    SwitchHive = RegistryHive.CurrentUser, SwitchKey = $@"{AppModel}\SystemAppData\{family}\{task}", SwitchValue = "State"
                });
            }
        }
    }

    /// True when the item is switched on. A missing switch means nobody has ever turned it off.
    static bool ReadSwitch(RegistryHive hive, string key, string value)
    {
        try
        {
            using var root = Base(hive);
            using var k = root.OpenSubKey(key);
            return k?.GetValue(value) is not byte[] b || b.Length == 0 || (b[0] & 1) == 0;
        }
        catch { return true; }
    }

    /// Switches one item on or off. Only the switch is written; the startup entry itself is left untouched.
    public static void SetEnabled(StartupItem item, bool enabled)
    {
        if (item.Locked) throw new InvalidOperationException("Set by your organisation's policy, so it can't be changed here.");
        try
        {
            using var root = Base(item.SwitchHive);
            if (item.Source == StartupSource.StoreApp)
            {
                using var k = root.OpenSubKey(item.SwitchKey, writable: true) ?? throw new InvalidOperationException("The app's startup setting is no longer there.");
                k.SetValue("State", enabled ? 2 : 1, RegistryValueKind.DWord);
                if (enabled) k.SetValue("UserEnabledStartupOnce", 1, RegistryValueKind.DWord);
                else k.SetValue("LastDisabledTime", (int)DateTimeOffset.UtcNow.ToUnixTimeSeconds(), RegistryValueKind.DWord);
            }
            else
            {
                // 02 = on, 03 = off, then (when off) the time it was turned off, exactly as Task Manager writes it.
                var b = new byte[12];
                b[0] = (byte)(enabled ? 2 : 3);
                if (!enabled) BitConverter.GetBytes(DateTime.UtcNow.ToFileTimeUtc()).CopyTo(b, 4);
                using var k = root.CreateSubKey(item.SwitchKey, writable: true);
                k.SetValue(item.SwitchValue, b, RegistryValueKind.Binary);
            }
            item.Enabled = enabled;
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or System.Security.SecurityException)
        {
            throw new InvalidOperationException(item.NeedsAdmin
                ? "This item starts for all users, so changing it needs PC Sweep to be run as administrator."
                : "Windows refused the change (access denied).");
        }
    }

    /// The program's own description (e.g. "Google Chrome") when it has one, otherwise the name of the registry entry.
    static string FriendlyName(string entryName, string command)
    {
        try
        {
            var (exe, _) = Actions.ParseCommand(command);
            // Launchers describe themselves, not the thing they start: Windows' own (cmd, rundll32...) and the
            // "Update.exe" that apps such as Discord start through.
            if (File.Exists(exe) && !exe.StartsWith(Environment.GetFolderPath(Environment.SpecialFolder.Windows), StringComparison.OrdinalIgnoreCase)
                && !Path.GetFileName(exe).Equals("Update.exe", StringComparison.OrdinalIgnoreCase))
            {
                var d = FileVersionInfo.GetVersionInfo(exe).FileDescription?.Trim();
                if (!string.IsNullOrEmpty(d)) return d;
            }
        }
        catch { }
        return entryName;
    }

    /// Where a shortcut (.lnk) points, or null if the file isn't a shortcut or can't be read.
    static string? ShortcutTarget(string file)
    {
        if (!file.EndsWith(".lnk", StringComparison.OrdinalIgnoreCase)) return null;
        try
        {
            var type = Type.GetTypeFromProgID("WScript.Shell");
            if (type == null) return null;
            dynamic shell = Activator.CreateInstance(type)!;
            dynamic link = shell.CreateShortcut(file);
            string target = link.TargetPath, args = link.Arguments;
            return string.IsNullOrWhiteSpace(target) ? null : (target + " " + args).Trim();
        }
        catch { return null; }
    }

    // ---------- Store app names ----------
    [DllImport("shlwapi.dll", CharSet = CharSet.Unicode)]
    static extern int SHLoadIndirectString(string source, System.Text.StringBuilder output, int size, IntPtr reserved);

    /// Maps a Store app's family name (e.g. "MSTeams_8wekyb3d8bbwe") to the name people know it by.
    static Dictionary<string, string> StoreAppNames(RegistryKey root)
    {
        var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        using var repo = root.OpenSubKey(AppModel + @"\Repository\Packages");
        if (repo == null) return map;
        foreach (var full in repo.GetSubKeyNames())
        {
            // Full name: Name_Version_Architecture_ResourceId_PublisherId. Family name: Name_PublisherId.
            var parts = full.Split('_');
            if (parts.Length < 5) continue;
            string name = parts[0], family = name + "_" + parts[^1];
            using var p = repo.OpenSubKey(full);
            var display = p?.GetValue("DisplayName") as string ?? "";
            if (display.StartsWith("ms-resource:", StringComparison.OrdinalIgnoreCase))
            {
                // The name is a reference into the app's language resources; ask Windows to look it up.
                var res = display["ms-resource:".Length..];
                var uri = res.StartsWith("//") ? "ms-resource:" + res : $"ms-resource://{name}/{(res.Contains('/') ? "" : "Resources/")}{res.TrimStart('/')}";
                var sb = new System.Text.StringBuilder(512);
                display = SHLoadIndirectString($"@{{{full}?{uri}}}", sb, sb.Capacity, IntPtr.Zero) == 0 ? sb.ToString() : "";
            }
            if (string.IsNullOrWhiteSpace(display)) display = name[(name.LastIndexOf('.') + 1)..];
            map.TryAdd(family, display.Trim());
        }
        return map;
    }
}
