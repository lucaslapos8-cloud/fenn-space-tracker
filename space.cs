// Space Tracker's program, compiled on your PC by space.py. It does its work and ends; nothing of it stays running.
//   spacetracker.exe scan <drive, like C:> <file> <threads> <gently 0/1>      looks at every file of a drive and writes down the sizes
//   spacetracker.exe past <drive>                                         the free space of the last weeks, from Windows' own log
//   spacetracker.exe sum <data folder> <drive> <hours, or all>                what grew since then, as JSON
//   spacetracker.exe window <data folder> <dark 0/1> <drive> <hours>          the bubble map
//   spacetracker.exe nudge <side> <monitor> <margin> <notch 0/1> <b64 text> <b64 more>
using System; using System.Collections.Concurrent; using System.Collections.Generic; using System.Diagnostics; using System.Globalization; using System.IO; using System.IO.Compression; using System.Linq; using System.Runtime.InteropServices; using System.Text; using System.Threading;
using System.Windows; using System.Windows.Controls; using System.Windows.Input; using System.Windows.Interop; using System.Windows.Media; using System.Windows.Media.Animation; using System.Windows.Media.Imaging; using System.Windows.Shapes;
using Path = System.IO.Path;

[assembly: System.Reflection.AssemblyTitle("Space Tracker")]
[assembly: System.Reflection.AssemblyProduct("Space Tracker for Fenn")]
[assembly: System.Reflection.AssemblyVersion("0.1.0.0")]

namespace FennSpace {

static class Out {
    static readonly object one = new object(); static StreamWriter w;
    public static void Say(string s) { lock (one) { try { if (w == null) w = new StreamWriter(Console.OpenStandardOutput(), new UTF8Encoding(false)); w.WriteLine(s); w.Flush(); } catch { } } }
    public static string E64(string s) { return Convert.ToBase64String(Encoding.UTF8.GetBytes(s ?? "")); }
    public static string D64(string s) { try { return Encoding.UTF8.GetString(Convert.FromBase64String(s)); } catch { return ""; } }
}

sealed class FileE { public string Name; public long Size, Created, Changed; }
/// A folder: its big files, its folders, and the sum of everything small in it.
sealed class Node {
    public string Name; public long Rest, Total; public int Count; public long[] Young; public List<Node> Dirs; public List<FileE> Files;
}

// What a drive looked like at one moment. A zipped text file: only folders over 2 MB and files over 4 MB are named, the rest is summed up.
sealed class Snap {
    public long At, Size, Free; public int Denied, Count; public double Took; public Node Root;
    public static readonly double[] Ages = { 24, 48, 72, 168, 720 };      // hours; what is younger than that is summed up too
    public const long BigFile = 4 << 20, BigFolder = 2 << 20;
    public static long Now { get { return (long)(DateTime.UtcNow - new DateTime(1970, 1, 1)).TotalSeconds; } }
    public static long Unix(long filetime) { return filetime / 10000000 - 11644473600L; }

    public void Save(string file) {
        using (var f = File.Create(file + ".new")) using (var z = new GZipStream(f, CompressionMode.Compress)) using (var w = new StreamWriter(z, new UTF8Encoding(false))) {
            w.Write("space1\t" + At + "\t" + Size + "\t" + Free + "\t" + Denied + "\t" + Count + "\t" + Took.ToString("0.0", CultureInfo.InvariantCulture) + "\n"); Write(w, Root, 0);
        }
        File.Delete(file); File.Move(file + ".new", file);
    }
    static void Write(StreamWriter w, Node n, int deep) {
        w.Write("D\t" + deep + "\t" + n.Name + "\t" + n.Rest + "\t" + n.Count); if (n.Young != null) foreach (long y in n.Young) w.Write("\t" + y); w.Write("\n");
        if (n.Files != null) foreach (var f in n.Files) w.Write("F\t" + f.Name + "\t" + f.Size + "\t" + f.Created + "\t" + f.Changed + "\n");
        if (n.Dirs != null) foreach (var d in n.Dirs) Write(w, d, deep + 1);
    }
    public static Snap Load(string file) {
        using (var f = File.OpenRead(file)) using (var z = new GZipStream(f, CompressionMode.Decompress)) using (var r = new StreamReader(z, Encoding.UTF8)) {
            var h = r.ReadLine().Split('\t'); if (h[0] != "space1") throw new InvalidDataException();
            var s = new Snap { At = long.Parse(h[1]), Size = long.Parse(h[2]), Free = long.Parse(h[3]), Denied = int.Parse(h[4]), Count = int.Parse(h[5]) }; double.TryParse(h[6], NumberStyles.Float, CultureInfo.InvariantCulture, out s.Took);
            var way = new List<Node>(); string line; Node n = null;
            while ((line = r.ReadLine()) != null) {
                var p = line.Split('\t');
                if (p[0] == "D") {
                    n = new Node { Name = p[2], Rest = long.Parse(p[3]), Count = int.Parse(p[4]) }; int deep = int.Parse(p[1]);
                    if (p.Length > 5) { n.Young = new long[Ages.Length]; for (int i = 0; i < Ages.Length && 5 + i < p.Length; i++) n.Young[i] = long.Parse(p[5 + i]); }
                    way.RemoveRange(deep, way.Count - deep); if (deep > 0) { var up = way[deep - 1]; if (up.Dirs == null) up.Dirs = new List<Node>(); up.Dirs.Add(n); } else s.Root = n; way.Add(n);
                } else { if (n.Files == null) n.Files = new List<FileE>(); n.Files.Add(new FileE { Name = p[1], Size = long.Parse(p[2]), Created = long.Parse(p[3]), Changed = long.Parse(p[4]) }); }
            }
            Sum(s.Root); return s;
        }
    }
    static long Sum(Node n) { long t = n.Rest; if (n.Files != null) foreach (var f in n.Files) t += f.Size; if (n.Dirs != null) foreach (var d in n.Dirs) t += Sum(d); return n.Total = t; }
    /// Small folders disappear into the one above.
    public static void Fold(Node n) {
        if (n.Dirs != null) {
            foreach (var d in n.Dirs) Fold(d);
            foreach (var d in n.Dirs.Where(x => x.Total < BigFolder)) { n.Rest += d.Rest; n.Count += d.Count; if (d.Young != null) { if (n.Young == null) n.Young = new long[Ages.Length]; for (int i = 0; i < Ages.Length; i++) n.Young[i] += d.Young[i]; } }
            n.Dirs.RemoveAll(x => x.Total < BigFolder);
        }
        n.Total = n.Rest; if (n.Files != null) foreach (var f in n.Files) n.Total += f.Size; if (n.Dirs != null) foreach (var d in n.Dirs) n.Total += d.Total;
    }

    /// Hard disks can take minutes: those aren't looked at again just because the map opens.
    public static bool Fresh(string data, string drive) {
        var all = All(data, drive); if (all.Count == 0 || Now - all[all.Count - 1].Key > 86400) return false;
        try { using (var f = File.OpenRead(all[all.Count - 1].Value)) using (var z = new GZipStream(f, CompressionMode.Decompress)) using (var r = new StreamReader(z)) { double t; return double.TryParse(r.ReadLine().Split('\t')[6], NumberStyles.Float, CultureInfo.InvariantCulture, out t) && t > 40; } } catch { return false; }
    }
    /// The kept snapshots of a drive, oldest first: <data>/snaps/C-<time>.gz
    public static List<KeyValuePair<long, string>> All(string data, string drive) {
        var o = new List<KeyValuePair<long, string>>(); string dir = Path.Combine(data, "snaps"); if (!Directory.Exists(dir)) return o;
        foreach (var f in Directory.GetFiles(dir, drive.Substring(0, 1).ToUpperInvariant() + "-*.gz")) { long t; if (long.TryParse(Path.GetFileNameWithoutExtension(f).Substring(2), out t)) o.Add(new KeyValuePair<long, string>(t, f)); }
        return o.OrderBy(x => x.Key).ToList();
    }
}

// Looks at every file of a drive, many folders at once. It only reads the lists of names and sizes, never a file.
static class Walk {
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)] static extern IntPtr CreateFile(string n, uint access, uint share, IntPtr sec, uint how, uint flags, IntPtr t);
    [DllImport("kernel32.dll", SetLastError = true)] static extern bool GetFileInformationByHandleEx(IntPtr h, int what, IntPtr to, int size);
    [DllImport("kernel32.dll")] static extern bool CloseHandle(IntPtr h);
    [DllImport("kernel32.dll")] static extern bool SetPriorityClass(IntPtr p, uint c);
    [DllImport("kernel32.dll")] static extern IntPtr GetCurrentProcess();
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] public static extern bool GetDiskFreeSpaceEx(string p, out long mine, out long size, out long free);

    [DllImport("kernel32.dll", SetLastError = true)] static extern bool DeviceIoControl(IntPtr h, uint what, byte[] a, int an, byte[] b, int bn, out int n, IntPtr o);
    /// A hard disk with a turning plate: two readers in the background instead of eight. That is quieter, and hardly slower.
    public static bool Spins(string drive) { IntPtr h = CreateFile(@"\\.\" + drive.Substring(0, 2), 0, 7, IntPtr.Zero, 3, 0, IntPtr.Zero); if (h == new IntPtr(-1)) return false; try { var ask = new byte[12]; ask[0] = 7; var got = new byte[12]; int n; return DeviceIoControl(h, 0x2D1400, ask, 12, got, 12, out n, IntPtr.Zero) && got[8] != 0; } finally { CloseHandle(h); } }
    sealed class Job { public string Path; public Node N; public bool Once; }
    static int pending, denied, count; static long started;
    static readonly ConcurrentStack<Job> todo = new ConcurrentStack<Job>(), later = new ConcurrentStack<Job>();
    static readonly ConcurrentDictionary<long, byte> seen = new ConcurrentDictionary<long, byte>();       // files with several names (most of Windows' own) count once

    public static Snap Run(string drive, int threads, bool gently) {
        if (gently) SetPriorityClass(GetCurrentProcess(), 0x00100000);      // Windows' background mode: everything else goes first, on the disk too
        var w = Stopwatch.StartNew(); started = DateTime.UtcNow.ToFileTimeUtc(); drive = drive.TrimEnd('\\');
        var root = new Node { Name = drive }; todo.Push(new Job { Path = drive, N = root }); pending = 1;
        Round(threads); while (!later.IsEmpty) { Job j; if (later.TryPop(out j)) { todo.Push(j); pending++; } } if (pending > 0) Round(threads);
        Snap.Fold(root); long mine, size, free; GetDiskFreeSpaceEx(drive + "\\", out mine, out size, out free);
        return new Snap { At = Snap.Now, Size = size, Free = free, Denied = denied, Count = count, Took = w.Elapsed.TotalSeconds, Root = root };
    }
    static void Round(int threads) {
        var all = new List<Thread>(); for (int i = 0; i < threads; i++) { var t = new Thread(Work) { IsBackground = true }; t.Start(); all.Add(t); } foreach (var t in all) t.Join();
    }
    static void Work() {
        IntPtr buf = Marshal.AllocHGlobal(65536); Job j;
        while (Volatile.Read(ref pending) > 0) { if (!todo.TryPop(out j)) { Thread.Sleep(1); continue; } try { Folder(j, buf); } catch { } Interlocked.Decrement(ref pending); }
        Marshal.FreeHGlobal(buf);
    }
    static void Folder(Job j, IntPtr buf) {
        IntPtr h = CreateFile(@"\\?\" + j.Path + "\\", 1, 7, IntPtr.Zero, 3, 0x02200000, IntPtr.Zero); if (h == new IntPtr(-1)) { Interlocked.Increment(ref denied); return; }     // the folder itself, not where a link leads
        try {
            var n = j.N; bool first = true, win = j.Path.Length == 2;
            while (GetFileInformationByHandleEx(h, first ? 11 : 10, buf, 65536)) {
                first = false; long at = buf.ToInt64();
                while (true) {
                    var p = new IntPtr(at); int next = Marshal.ReadInt32(p); uint a = (uint)Marshal.ReadInt32(p, 56); string name = Marshal.PtrToStringUni(new IntPtr(at + 104), Marshal.ReadInt32(p, 60) / 2);
                    if (name != "." && name != "..") {
                        if ((a & 0x10) != 0) {
                            if ((a & 0x400) == 0 || ((uint)Marshal.ReadInt32(p, 64) & 0x20000000) == 0) {        // not into links to other places
                                var c = new Node { Name = name }; if (n.Dirs == null) n.Dirs = new List<Node>(); n.Dirs.Add(c);
                                var k = new Job { Path = j.Path + "\\" + name, N = c, Once = j.Once || win && name.Equals("Windows", StringComparison.OrdinalIgnoreCase) };
                                if (k.Once && k.Path.Length == 17 && name.Equals("WinSxS", StringComparison.OrdinalIgnoreCase)) later.Push(k); else { Interlocked.Increment(ref pending); todo.Push(k); }     // the store of Windows' parts comes last: it only counts what isn't used elsewhere
                            }
                        } else {
                            long size = Marshal.ReadInt64(p, 48), made = Marshal.ReadInt64(p, 8), changed = Marshal.ReadInt64(p, 24); Interlocked.Increment(ref count);
                            if (j.Once && size > 0 && !seen.TryAdd(Marshal.ReadInt64(p, 96), 0)) size = 0;
                            if (size >= Snap.BigFile) { if (n.Files == null) n.Files = new List<FileE>(); n.Files.Add(new FileE { Name = name, Size = size, Created = Snap.Unix(made), Changed = Snap.Unix(changed) }); }
                            else {
                                n.Rest += size; n.Count++; double old = (started - made) / 36e9;
                                if (size > 0 && old < Snap.Ages[Snap.Ages.Length - 1]) { if (n.Young == null) n.Young = new long[Snap.Ages.Length]; for (int i = 0; i < Snap.Ages.Length; i++) if (old < Snap.Ages[i]) n.Young[i] += size; }
                            }
                        }
                    }
                    if (next == 0) break; at += next;
                }
            }
            if (first && Marshal.GetLastWin32Error() != 18) Interlocked.Increment(ref denied);
        } finally { CloseHandle(h); }
    }
}

// Windows writes down once an hour how much space was free, and how big the page file was (the log of its file system, event 142).
// So the past is known from the first day on.
static class Past {
    sealed class Hour { public long At, Length, Min, Max, Page; }
    /// Lines of "time free pagefile", oldest first.
    public static List<string> Read(string drive) {
        var l = new List<Hour>(); var q = new System.Diagnostics.Eventing.Reader.EventLogQuery("Microsoft-Windows-Ntfs/Operational", System.Diagnostics.Eventing.Reader.PathType.LogName, "*[System[EventID=142]]");
        using (var r = new System.Diagnostics.Eventing.Reader.EventLogReader(q)) for (var e = r.ReadEvent(); e != null; e = r.ReadEvent()) using (e) try {
            var d = new Dictionary<string, string>(); var x = new System.Xml.XmlDocument(); x.LoadXml(e.ToXml()); foreach (System.Xml.XmlNode n in x.GetElementsByTagName("Data")) if (n.Attributes["Name"] != null) d[n.Attributes["Name"].Value] = n.InnerText;
            if (!d["VolumeName"].Equals(drive, StringComparison.OrdinalIgnoreCase) || e.TimeCreated == null) continue; long c = long.Parse(d["ClusterSize"]); string p, s; long page = 0, len = 3600; if (d.TryGetValue("PageFileSizeInBytes", out p)) long.TryParse(p, out page); if (d.TryGetValue("ElapsedSeconds", out s)) long.TryParse(s, out len);
            l.Add(new Hour { At = (long)(e.TimeCreated.Value.ToUniversalTime() - new DateTime(1970, 1, 1)).TotalSeconds, Length = len, Min = long.Parse(d["AvailableClustersMin"]) * c, Max = long.Parse(d["AvailableClustersMax"]) * c, Page = page });
        } catch { }
        l = l.OrderBy(h => h.At).ToList(); var o = new List<string>();
        for (int i = 0; i < l.Count; i++) {     // each only says "between this and that": at the change of two hours it was somewhere both of them allow
            long lo = l[i].Min, hi = l[i].Max; if (i + 1 < l.Count) { long a = Math.Max(lo, l[i + 1].Min), b = Math.Min(hi, l[i + 1].Max); if (a <= b) { lo = a; hi = b; } else if (l[i + 1].Min > hi) lo = hi; else hi = lo; } o.Add(l[i].At + " " + (lo + (hi - lo) / 2) + " " + l[i].Page);
        }
        return o;
    }
    /// What the plugin kept of it: the free space (or the page file) at that moment, -1 when nobody knows.
    public static long At(string data, string drive, string what, long when) {
        long best = -1, at = 0; try { foreach (var l in File.ReadLines(Path.Combine(data, what + "-" + drive.Substring(0, 1).ToUpperInvariant() + ".txt"))) { var p = l.Split(' '); long t, v; if (p.Length == 2 && long.TryParse(p[0], out t) && long.TryParse(p[1], out v) && t <= when + 60 && t >= at) { at = t; best = v; } } } catch { } return at > when - 3 * 86400 ? best : -1;
    }
}

// In the Recycle Bin a file is called $Rxxxxxx, and a small one beside it, $Ixxxxxx, knows what it was called, where it was and when it went.
static class InBin {
    public sealed class Was { public string Name, Path; public long Gone; public bool Known; }
    static readonly Dictionary<string, Was> have = new Dictionary<string, Was>(StringComparer.OrdinalIgnoreCase);
    static readonly System.Text.RegularExpressions.Regex form = new System.Text.RegularExpressions.Regex(@"^([a-z]:\\\$recycle\.bin\\s-1-[^\\]+\\)\$R([^\\]+)(\\.+)?$", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
    /// What it was, null when it isn't something in the bin.
    public static Was Of(string path) {
        if (path == null || path.IndexOf("$recycle.bin", StringComparison.OrdinalIgnoreCase) < 0) return null; Was w; lock (have) if (have.TryGetValue(path, out w)) return w;
        var m = form.Match(path); if (m.Success) {
            w = new Was(); string deeper = m.Groups[3].Value;
            try {
                var b = File.ReadAllBytes(m.Groups[1].Value + "$I" + m.Groups[2].Value); long v = BitConverter.ToInt64(b, 0); int at = v == 1 ? 24 : 28, n = v == 1 ? 520 : BitConverter.ToInt32(b, 24) * 2; if (v == 1 || v == 2) { string p = Encoding.Unicode.GetString(b, at, Math.Min(n, b.Length - at)); int end = p.IndexOf('\0'); if (end >= 0) p = p.Substring(0, end); if (p.Length > 3) { w.Path = p.TrimEnd('\\') + deeper; w.Name = Path.GetFileName(w.Path); w.Gone = Snap.Unix(BitConverter.ToInt64(b, 16)); w.Known = w.Name != ""; } }
            } catch { }
            if (!w.Known) { string e = Path.GetExtension(m.Groups[2].Value); w.Name = deeper != "" ? Path.GetFileName(path) : e.Length > 1 && e.Length < 7 ? "A deleted " + e + " file" : "Something deleted"; }
        }
        lock (have) have[path] = w; return w;
    }
}

// Clear names, what may be deleted, and what to do instead.
static class Know {
    public static readonly string Me = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile).ToLowerInvariant();
    static readonly Dictionary<string, string> top = new Dictionary<string, string> {
        { "pagefile.sys", "Page file (extra memory)" }, { "hiberfil.sys", "Hibernation file" }, { "swapfile.sys", "Swap file" }, { "$recycle.bin", "Recycle Bin" }, { "system volume information", "Restore points" }, { "windows.old", "Previous Windows" },
        { "$winreagent", "Windows update files" }, { "$windows.~bt", "Windows upgrade files" }, { "$windows.~ws", "Windows upgrade files" }, { "$getcurrent", "Windows upgrade files" }, { "recovery", "Windows recovery" }, { "windows", "Windows" },
        { "windows\\softwaredistribution", "Windows Update downloads" }, { "windows\\winsxs", "Windows components" }, { "windows\\installer", "Installers kept by Windows" }, { "windows\\temp", "Windows\u2019 temporary files" }, { "windows\\system32", "Windows system files" },
        { "windows\\system32\\driverstore", "Drivers" }, { "windows\\logs", "Windows logs" }, { "windows\\memory.dmp", "Crash report of Windows" }, { "windows\\minidump", "Crash reports of Windows" }, { "programdata\\package cache", "Installer cache" }, { "programdata\\microsoft\\windows defender", "Microsoft Defender" } };
    static readonly Dictionary<string, string> mine = new Dictionary<string, string> {
        { "downloads", "Downloads" }, { "documents", "Documents" }, { "desktop", "Desktop" }, { "pictures", "Pictures" }, { "videos", "Videos" }, { "music", "Music" }, { "onedrive", "OneDrive" }, { ".ollama", "Ollama models" }, { ".lmstudio", "LM Studio models" }, { ".gradle", "Gradle cache" }, { ".nuget", "NuGet packages" }, { ".cargo", "Rust packages" }, { ".rustup", "Rust" }, { ".cache", "Caches of tools" }, { ".claude", "Claude Code" }, { ".vscode", "VS Code extensions" },
        { "appdata\\local\\temp", "Temporary files" }, { "appdata\\local\\npm-cache", "npm cache" }, { "appdata\\local\\uv", "uv cache (Python)" }, { "appdata\\local\\pip", "pip cache (Python)" }, { "appdata\\local\\docker", "Docker" }, { "appdata\\local\\nvidia", "NVIDIA shader cache" }, { "appdata\\local\\d3dscache", "Shader cache" }, { "appdata\\local\\crashdumps", "Crash reports" },
        { "appdata\\local\\google\\chrome", "Chrome" }, { "appdata\\local\\microsoft\\edge", "Edge" }, { "appdata\\local\\mozilla", "Firefox cache" }, { "appdata\\roaming\\mozilla", "Firefox" }, { "appdata\\local\\microsoft\\windows", "Windows, for your account" }, { "appdata\\local\\microsoft\\onedrive", "OneDrive app" }, { "appdata\\local\\microsoft\\teams", "Teams" }, { "appdata\\roaming\\code", "VS Code" }, { "appdata\\local\\programs\\python", "Python" } };
    static readonly HashSet<string> boxes = new HashSet<string> { "users", "program files", "program files (x86)", "programdata", "windows", "programdata\\microsoft", "steamlibrary", "steamlibrary\\steamapps", "steamlibrary\\steamapps\\common", "program files (x86)\\steam", "program files (x86)\\steam\\steamapps", "program files (x86)\\steam\\steamapps\\common" };
    static readonly HashSet<string> myBoxes = new HashSet<string> { "", "appdata", "appdata\\local", "appdata\\locallow", "appdata\\roaming", "appdata\\local\\packages", "appdata\\local\\programs", "appdata\\local\\microsoft", "appdata\\roaming\\microsoft", "appdata\\local\\google" };

    /// Without the drive, small letters; and the part inside of a user's folder, null outside of one.
    static string Bare(string path) { path = path.ToLowerInvariant(); return path.Length > 3 ? path.Substring(3) : ""; }
    static string InUser(string b) { if (!b.StartsWith("users\\")) return null; int i = b.IndexOf('\\', 6); return i < 0 ? "" : b.Substring(i + 1); }
    public static bool Named(string path) { string b = Bare(path), u = InUser(b); return top.ContainsKey(b) || u != null && mine.ContainsKey(u); }
    /// Only a box around other things: its content is what counts.
    public static bool Box(string path) { string b = Bare(path), u = InUser(b); return b == "" || boxes.Contains(b) || b.StartsWith("$recycle.bin\\s-1-") && b.IndexOf('\\', 13) < 0 || u != null && myBoxes.Contains(u); }

    public static string Title(string path) {
        string b = Bare(path), u = InUser(b), t, name = Path.GetFileName(path); if (b == "") return "Drive " + path.Substring(0, 1).ToUpperInvariant(); var was = InBin.Of(path); if (was != null) return was.Name;
        if (top.TryGetValue(b, out t) || u != null && mine.TryGetValue(u, out t)) return t;
        if (u != null && u.StartsWith("appdata\\local\\packages\\") && u.Count(c => c == '\\') == 3) {
            t = name.Split('_')[0]; int dot = t.LastIndexOf('.'); if (dot > 0 && dot < t.Length - 1) t = t.Substring(dot + 1); if (t.StartsWith("Windows") && t.Length > 8) t = t.Substring(7);
            var s = new StringBuilder(); for (int i = 0; i < t.Length; i++) { if (i > 0 && char.IsUpper(t[i]) && !char.IsUpper(t[i - 1])) s.Append(' '); s.Append(t[i]); } return s.ToString();
        }
        if (u != null && u.StartsWith("appdata\\") && u.Count(c => c == '\\') <= 3 && name.Length > 1 && char.IsLower(name[0])) return char.ToUpperInvariant(name[0]) + name.Substring(1);
        return name;
    }

    static readonly string[] caches = { "\\cache", "cache\\", "\\temp\\", "\\tmp\\", "\\logs", "\\crash", "shadercache", "\\code cache", "\\gpucache", "npm-cache", "\\uv\\", "\\pip\\", "dxcache", "\\.cache" };
    static readonly string[] games = { "steamapps", "\\epic games", "\\riot games", "\\ubisoft", "\\gog", "\\xboxgames", "\\battle.net", "\\minecraft", "\\.minecraft" };
    static readonly string[] dev = { "node_modules", "\\.git", "\\.cargo", "\\.rustup", "\\.gradle", "\\.nuget", "\\docker", "\\.vscode", "\\python", "\\android\\sdk", ".vhdx", "\\venv", "\\.ollama", "\\.lmstudio", "huggingface" };
    /// 0 Windows, 1 apps, 2 caches and temporary, 3 games, 4 your own files, 5 tools and models, 6 the bin, 7 not to be seen
    public static int Kind(string path) {
        string b = "\\" + Bare(path) + "\\", u = InUser(Bare(path));
        if (b.StartsWith("\\$recycle.bin")) return 6; if (games.Any(b.Contains)) return 3;
        if (b.StartsWith("\\windows") || b.StartsWith("\\$") || b.EndsWith(".sys\\") && b.Count(c => c == '\\') == 2 || b.StartsWith("\\recovery") || b.StartsWith("\\system volume") || b.StartsWith("\\programdata\\microsoft") || b.StartsWith("\\programdata\\package")) return 0;
        if (caches.Any(b.Contains)) return 2; if (dev.Any(b.Contains)) return 5;
        if (u != null) return u.StartsWith("appdata") ? 1 : 4; return b.StartsWith("\\program") ? 1 : 4;
    }

    /// May it go? 2: yes. 1: with care, an app may miss it. 0: not from here.
    public static int May(string path, string data) {
        string p = path.ToLowerInvariant().TrimEnd('\\'), b = Bare(p), u = InUser(b); if (b == "" || p.IndexOf("..") >= 0 || p.IndexOf('/') >= 0) return 0;
        if (data != null) { string d = data.ToLowerInvariant().TrimEnd('\\'); if (p == d || p.StartsWith(d + "\\") || d.StartsWith(p + "\\")) return 0; }
        string first = b.Split('\\')[0]; if (first.StartsWith("$") || first.StartsWith("windows") || first.StartsWith("program files") || first == "programdata" || first == "recovery" || first == "boot" || first == "efi" || first == "perflogs" || first == "system volume information" || first == "documents and settings" || first == "msocache") return 0;
        if (!b.Contains("\\")) { string e = Path.GetExtension(b); if (e == ".sys" || first == "users" || first == "bootmgr" || first == "bootnxt" || first == "bootsect.bak") return 0; }
        if (first == "users") {
            if (!(p + "\\").StartsWith(Me + "\\")) return 0;      // somebody else's
            if (Box(p) || u.StartsWith("ntuser") || u == "appdata\\local\\temp" || u == "appdata\\local\\microsoft\\windows" || u.StartsWith("appdata\\roaming\\microsoft\\windows") || u.StartsWith("appdata\\local\\microsoft\\windows\\")) return 0;
            if (new[] { "downloads", "documents", "desktop", "pictures", "videos", "music", "onedrive", "contacts", "favorites", "links", "saved games", "searches" }.Contains(u)) return 0;
            if (u.StartsWith("appdata\\local\\temp\\") || u.EndsWith("\\npm-cache") || u == "appdata\\local\\npm-cache" || u.StartsWith("appdata\\local\\npm-cache\\") || u.StartsWith("appdata\\local\\uv") || u.StartsWith("appdata\\local\\pip") || u.StartsWith("appdata\\local\\crashdumps")) return 2;
            if (u.StartsWith("appdata") || u.StartsWith(".") && !u.StartsWith(".cache") || u.StartsWith("onedrive")) return 1;
        }
        return Box(p) ? 0 : games.Any(("\\" + b + "\\").Contains) ? 1 : 2;
    }

    /// Words about it, and a better way than deleting: { text, button, what it opens }.
    public static string[] Advice(string path, string special) {
        string b = Bare(path ?? "C:\\"), clean = Environment.OSVersion.Version.Build >= 22000 || Build >= 22000 ? "ms-settings:storagerecommendations" : "ms-settings:storagesense";
        if (special == "hidden") return new[] { "Only an administrator can see these: restore points, the file system\u2019s own lists and folders of other accounts. The number is what is missing between the files and the free space.", "Restore points", "SystemPropertiesProtection.exe" };
        if (special == "gone") return new[] { "Older files that were deleted or got smaller since then. Which ones isn\u2019t known: that was before Space Tracker was here.", "", "" }; if (special == "older") return new[] { "Files from before that got bigger. Which ones isn\u2019t known: that was before Space Tracker was here.", "", "" };
        if (special == "went") return new[] { "Space was used here by something that is gone by now, or by many small files. It was before Space Tracker was here, so there is no name for it.", "", "" }; if (special == "cut") return new[] { "Something was deleted here. It was before Space Tracker was here, so there is no name for it. From now on there is.", "", "" };
        if (special == "rest") return new[] { "Many small changes in many places.", "", "" }; if (special == "small") return new[] { "Lots of small files right in this folder. Each is under 4 MB.", "", "" };
        if (b == "pagefile.sys" || b == "swapfile.sys") return new[] { "Windows lends this space to programs when the memory gets full. It grows and shrinks on its own, a restart often makes it smaller.", "Memory settings", "SystemPropertiesPerformance.exe" };
        if (b == "hiberfil.sys") return new[] { "Keeps what was open while the PC is hibernating, and makes it start faster.", "Power settings", "ms-settings:powersleep" };
        if (b.StartsWith("$recycle.bin")) return new[] { "What you deleted waits here. The space comes back when you empty it.", "bin", "" };
        if (b.StartsWith("windows") || b.StartsWith("$") || b.StartsWith("recovery") || b.StartsWith("programdata\\microsoft") || b.StartsWith("programdata\\package")) return new[] { "This belongs to Windows. Its own cleanup knows which parts can go, like old updates.", "Windows\u2019 cleanup", clean };
        if (b.StartsWith("program")) return new[] { "This belongs to an app. Uninstall the app rather than deleting its files.", "Installed apps", "ms-settings:appsfeatures" };
        return new[] { "", "", "" };
    }
    static int Build { get { int n; return int.TryParse(Convert.ToString(Microsoft.Win32.Registry.GetValue(@"HKEY_LOCAL_MACHINE\SOFTWARE\Microsoft\Windows NT\CurrentVersion", "CurrentBuildNumber", "0")), out n) ? n : 0; } }

    /// Sizes like Windows shows them: 1 GB is 1024 MB.
    public static string Size(double n) { n = Math.Abs(n); double g = n / (1 << 30); if (g >= 99.95) return g.ToString("0", CultureInfo.InvariantCulture) + " GB"; if (g >= 0.995) return g.ToString("0.0", CultureInfo.InvariantCulture) + " GB"; return Math.Max(n > 0 ? 1 : 0, Math.Round(n / (1 << 20))).ToString("0", CultureInfo.InvariantCulture) + " MB"; }
    public static string Change(double n) { return (n < 0 ? "\u2212" : "+") + Size(n); }
}

// How something grew: a folder or a file, with what is in it.
sealed class Grown {
    public string Name, Path, Special = ""; public long Delta, Size, Created, Changed, Small; public int Count; public bool Dir, Gone; public List<Grown> Kids = new List<Grown>(); public Grown Up;
    public string Title { get { return Special == "hidden" ? "Hidden by Windows" : Special == "rest" ? "Everything else" : Special == "small" ? "Small files" : Special == "gone" ? "Deleted since then" : Special == "went" ? "Came and went" : Special == "cut" ? "Deleted" : Special == "dot" ? "" : Special == "many" ? Count + " changes" : Special == "older" ? "Older files that grew" : Know.Title(Path); } }
}
sealed class Report { public Grown Root; public string Mode; public long From, At, Free, Total, FreeThen = -1; public int Denied; public double Hours; }

static class Compare {
    /// The change since `hours` ago. exact: two snapshots. dates: there is none that old, so by the dates of the files. all: everything there is.
    public static Report Make(string data, string drive, double hours) {
        var all = Snap.All(data, drive); if (all.Count == 0) return null; Snap b = null; while (b == null && all.Count > 0) { try { b = Snap.Load(all[all.Count - 1].Value); } catch { all.RemoveAt(all.Count - 1); } } if (b == null) return null;
        var r = new Report { At = b.At, Free = b.Free, Total = b.Size, Denied = b.Denied, Hours = hours }; string root = b.Root.Name; Snap a = null;
        if (hours > 0) { double want = b.At - hours * 3600, latest = b.At - hours * 3600 * 0.8; foreach (var s in all.Take(all.Count - 1).Where(x => x.Key <= latest).OrderBy(x => Math.Abs(x.Key - want))) { try { a = Snap.Load(s.Value); break; } catch { } } if (a != null && Math.Abs(a.At - want) > hours * 3600) a = null; }
        if (hours <= 0) { r.Mode = "all"; r.Root = All(b.Root, root, 8L << 20); long hidden = b.Size - b.Free - b.Root.Total; if (hidden > 300L << 20) Add(r.Root, "hidden", hidden, hidden); }
        else if (a != null) { r.Mode = "exact"; r.From = a.At; r.FreeThen = a.Free; r.Root = Diff(a.Root, b.Root, root); long hidden = (b.Size - b.Free - b.Root.Total) - (a.Size - a.Free - a.Root.Total); if (Math.Abs(hidden) > 300L << 20) Add(r.Root, "hidden", hidden, Math.Max(0, b.Size - b.Free - b.Root.Total)); }
        else { r.Mode = "dates"; r.Hours = hours = Math.Min(hours, Snap.Ages[Snap.Ages.Length - 1]); r.From = b.At - (long)(hours * 3600); r.Root = Young(b.Root, root, hours, r.From);
            // The free space from then is known all the same. So the page file's change is real, and the rest of the difference is what went away.
            r.FreeThen = Past.At(data, drive, "free", r.From); long page = Past.At(data, drive, "page", r.From); var pf = b.Root.Files == null ? null : b.Root.Files.FirstOrDefault(f => f.Name.Equals("pagefile.sys", StringComparison.OrdinalIgnoreCase));
            r.Root.Kids.RemoveAll(k => { if (!k.Path.EndsWith("\\pagefile.sys", StringComparison.OrdinalIgnoreCase) || k.Path.Length > 16) return false; r.Root.Delta -= k.Delta; return true; });
            if (r.FreeThen >= 0) {
                if (pf != null && page > 0 && Math.Abs(pf.Size - page) > 1 << 20) { r.Root.Kids.Add(new Grown { Name = pf.Name, Path = root + "\\" + pf.Name, Size = pf.Size, Delta = pf.Size - page, Created = pf.Created, Changed = pf.Changed }); r.Root.Delta += pf.Size - page; }
                long left = r.FreeThen - b.Free - r.Root.Delta; if (Math.Abs(left) > 100L << 20) Add(r.Root, left < 0 ? "gone" : "older", left, 0);
            }
        }
        Link(r.Root); return r;
    }
    /// Everything that changed between two looks; and what the dates of the files say, for the time before the first.
    public static Grown Between(Snap a, Snap b) { return Diff(a.Root, b.Root, b.Root.Name); }
    public static Grown Dated(Snap b, long from) { var g = Young(b.Root, b.Root.Name, 0, from); return g; }
    static void Add(Grown g, string special, long delta, long size) { g.Delta += delta; g.Size += size; g.Kids.Add(new Grown { Name = special, Path = g.Path, Special = special, Delta = delta, Size = size }); }
    static void Link(Grown g) { foreach (var k in g.Kids) { k.Up = g; Link(k); } }
    static readonly StringComparer Same = StringComparer.OrdinalIgnoreCase;

    static Grown Diff(Node a, Node b, string path) {
        var g = new Grown { Name = (b ?? a).Name, Path = path, Dir = true, Gone = b == null, Size = b == null ? 0 : b.Total, Count = b == null ? 0 : b.Count, Delta = (b == null ? 0 : b.Total) - (a == null ? 0 : a.Total), Small = (b == null ? 0 : b.Rest) - (a == null ? 0 : a.Rest) };
        var old = new Dictionary<string, Node>(Same); if (a != null && a.Dirs != null) foreach (var d in a.Dirs) old[d.Name] = d;
        if (b != null && b.Dirs != null) foreach (var d in b.Dirs) { Node o; old.TryGetValue(d.Name, out o); old.Remove(d.Name); Keep(g, Diff(o, d, path + "\\" + d.Name)); } foreach (var o in old.Values) Keep(g, Diff(o, null, path + "\\" + o.Name));
        var files = new Dictionary<string, FileE>(Same); if (a != null && a.Files != null) foreach (var f in a.Files) files[f.Name] = f;
        if (b != null && b.Files != null) foreach (var f in b.Files) { FileE o; files.TryGetValue(f.Name, out o); files.Remove(f.Name); Keep(g, new Grown { Name = f.Name, Path = path + "\\" + f.Name, Size = f.Size, Delta = f.Size - (o == null ? 0 : o.Size), Created = f.Created, Changed = f.Changed }); }
        foreach (var o in files.Values) Keep(g, new Grown { Name = o.Name, Path = path + "\\" + o.Name, Delta = -o.Size, Gone = true, Created = o.Created, Changed = o.Changed }); return g;
    }
    static void Keep(Grown g, Grown k) { if (Math.Abs(k.Delta) >= 1 << 20 || k.Kids.Count > 0) g.Kids.Add(k); }
    /// Small files are only known by day, two days, three days, a week and a month: in between it is estimated.
    static long Part(long[] y, double hours) { if (y == null) return 0; double h0 = 0, v0 = 0; for (int i = 0; i < y.Length; i++) { if (hours <= Snap.Ages[i]) return (long)(v0 + (y[i] - v0) * (hours - h0) / (Snap.Ages[i] - h0)); h0 = Snap.Ages[i]; v0 = y[i]; } return y[y.Length - 1]; }
    static Grown Young(Node b, string path, double age, long from) {
        var g = new Grown { Name = b.Name, Path = path, Dir = true, Size = b.Total, Count = b.Count, Small = Part(b.Young, age) }; g.Delta = g.Small;
        if (b.Dirs != null) foreach (var d in b.Dirs) { var k = Young(d, path + "\\" + d.Name, age, from); g.Delta += k.Delta; if (k.Delta >= 1 << 20) g.Kids.Add(k); }
        if (b.Files != null) foreach (var f in b.Files) if (f.Created >= from) { g.Delta += f.Size; g.Kids.Add(new Grown { Name = f.Name, Path = path + "\\" + f.Name, Size = f.Size, Delta = f.Size, Created = f.Created, Changed = f.Changed }); }
        return g;
    }
    static Grown All(Node b, string path, long least) {
        var g = new Grown { Name = b.Name, Path = path, Dir = true, Size = b.Total, Count = b.Count, Delta = b.Total, Small = b.Rest };
        if (b.Dirs != null) foreach (var d in b.Dirs) if (d.Total >= least) g.Kids.Add(All(d, path + "\\" + d.Name, least)); if (b.Files != null) foreach (var f in b.Files) if (f.Size >= least) g.Kids.Add(new Grown { Name = f.Name, Path = path + "\\" + f.Name, Size = f.Size, Delta = f.Size, Created = f.Created, Changed = f.Changed }); return g;
    }

    /// Going into a folder that is only the way to another one leads straight there.
    public static Grown Deep(Grown g) { while (g.Kids.Count > 0) { var big = g.Kids.OrderByDescending(x => Math.Abs(x.Delta)).First(); if (!big.Dir || Know.Box(big.Path) || big.Special != "" || big.Kids.Count == 0 || Math.Abs(big.Delta) < 0.95 * Math.Abs(g.Delta) || g.Kids.Any(x => x != big && Math.Abs(x.Delta) > 0.05 * Math.Abs(g.Delta))) break; g = big; } return g; }
    /// The things worth a bubble in there; boxes around other things are opened.
    public static List<Grown> Pick(Grown g, int most) {
        var o = new List<Grown>(); Open(g, o); if (g.Small != 0 && !g.Gone && Math.Abs(g.Small) >= 1 << 20) o.Add(new Grown { Name = "small", Path = g.Path, Special = "small", Delta = g.Small, Size = Math.Max(0, g.Small), Up = g });
        o = o.OrderByDescending(x => Math.Abs(x.Delta)).ToList(); long left = g.Delta - o.Take(most).Sum(x => x.Delta); var r = o.Take(most).ToList(); if (Math.Abs(left) > 20 << 20) r.Add(new Grown { Name = "rest", Path = g.Path, Special = "rest", Delta = left, Size = Math.Max(0, left), Up = g }); return r;
    }
    static void Open(Grown g, List<Grown> to) {
        foreach (var k0 in g.Kids) {
            var k = k0; if (k.Special != "") { to.Add(k); continue; }
            if (k.Dir && Know.Box(k.Path)) { Open(k, to); continue; }
            if (Math.Abs(k.Delta) >= 1 << 20) to.Add(k);
        }
    }
}

// ---- drawing
sealed class Spring {
    public double X, V, To, W, Z, Scale = 1;
    public Spring(double x, double response, double damping) { X = To = x; Set(response, damping); }
    public void Set(double response, double damping) { W = 2 * Math.PI / response; Z = damping; }
    public void Jump(double x) { X = To = x; V = 0; }
    public bool Calm { get { return X == To && V == 0; } }
    public bool Step(double dt) {
        if (X == To && V == 0) return false;
        for (int n = Math.Max(1, (int)Math.Ceiling(dt / 0.002)), i = 0; i < n; i++) { double h = dt / n; V += (W * W * (To - X) - 2 * Z * W * V) * h; X += V * h; }
        if (Math.Abs(To - X) < 0.002 * Scale && Math.Abs(V) < 0.05 * Scale) { X = To; V = 0; }
        return true;
    }
}

static class UI {
    public static readonly FontFamily Font = new FontFamily("Segoe UI Variable Text, Segoe UI"), Big = new FontFamily("Segoe UI Variable Display, Segoe UI"), Glyphs = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets");
    public static readonly Color Dim = Color.FromArgb(0xA8, 255, 255, 255), Blue = Color.FromRgb(0x4C, 0xA6, 0xFF);
    public static readonly Color[] Tones = { Color.FromRgb(196, 88, 78), Color.FromRgb(200, 130, 50), Color.FromRgb(96, 150, 72), Color.FromRgb(50, 146, 150), Color.FromRgb(70, 118, 200), Color.FromRgb(124, 92, 196), Color.FromRgb(186, 80, 140), Color.FromRgb(110, 118, 132) };
    static readonly Dictionary<Color, SolidColorBrush> brushes = new Dictionary<Color, SolidColorBrush>();
    static readonly Dictionary<string, BitmapSource> images = new Dictionary<string, BitmapSource>();
    public static SolidColorBrush Brush(Color c) { SolidColorBrush b; if (!brushes.TryGetValue(c, out b)) { b = new SolidColorBrush(c); b.Freeze(); brushes[c] = b; } return b; }
    public static Color Hex(string s) { return (Color)ColorConverter.ConvertFromString(s); }
    public static TextBlock Text(string t, double size, FontWeight w, Color c) { var x = new TextBlock { Text = t, FontSize = size, FontWeight = w, Foreground = Brush(c), FontFamily = Font, IsHitTestVisible = false }; TextOptions.SetTextFormattingMode(x, TextFormattingMode.Ideal); return x; }      // measured before it is on the window: in the same mode as there
    public static void Put(Canvas on, UIElement e, double x, double y) { Canvas.SetLeft(e, x); Canvas.SetTop(e, y); if (!on.Children.Contains(e)) on.Children.Add(e); }
    public static UIElement Cap(string t, bool sign = false) { var x = Text(t, sign ? 10.5 : 11, FontWeights.SemiBold, Colors.White); if (sign) x.FontFamily = Glyphs; x.VerticalAlignment = VerticalAlignment.Center; return new Border { Height = 18, Background = Brush(Color.FromArgb(0x2A, 255, 255, 255)), CornerRadius = new CornerRadius(5), Padding = new Thickness(5.5, 1, 5.5, 2), Margin = new Thickness(9, 0, 5, 0), Child = x }; }
    public static UIElement Label(string t) { var x = Text(t, 12, FontWeights.Normal, Color.FromArgb(0xC8, 255, 255, 255)); x.VerticalAlignment = VerticalAlignment.Center; return x; }
    public static BitmapSource Image(string path) {
        if (string.IsNullOrEmpty(path)) return null;
        BitmapSource b;
        if (images.TryGetValue(path, out b)) return b;
        try {
            var i = new BitmapImage(); i.BeginInit(); i.CacheOption = BitmapCacheOption.OnLoad; i.DecodePixelWidth = 72; i.UriSource = new Uri(path); i.EndInit(); i.Freeze(); b = i;
        } catch { b = null; }
        if (images.Count > 300) images.Clear();
        return images[path] = b;
    }
    public static double Width(string t, double size, FontWeight w) {
        var f = new FormattedText(t, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight, new Typeface(Big, FontStyles.Normal, w, FontStretches.Normal), size, Brushes.White);
        return f.WidthIncludingTrailingWhitespace;
    }
}

// All colours of the map come from here: from Fenn's own settings, from one of the themes, or from a colour of your own.
static class Theme {
    public sealed class One { public string Id, Name, Light, Deep; public string[] Haze; }
    public static readonly One[] All = {
        new One { Id = "fenn", Name = "Like Fenn" },
        new One { Id = "nebula", Name = "Nebula", Light = "#A79BFF", Deep = "#5B4BD6", Haze = new[] { "#5A4BC8", "#4C46B0", "#A0489A", "#7A3A78", "#3A62C8" } },
        new One { Id = "ocean", Name = "Ocean", Light = "#8DF0E6", Deep = "#0C7E8C", Haze = new[] { "#107C88", "#1A6E9C", "#1F9478", "#1C5F9A", "#2C54A8" } },
        new One { Id = "forest", Name = "Forest", Light = "#A5F0BC", Deep = "#1F8A56", Haze = new[] { "#1F7A52", "#22806A", "#5C8A2A", "#1D6A68", "#2A6AA0" } },
        new One { Id = "sunset", Name = "Sunset", Light = "#FFC596", Deep = "#D8552C", Haze = new[] { "#B8502E", "#C8742A", "#A83A62", "#7E3A78", "#B84A3A" } },
        new One { Id = "rose", Name = "Rose", Light = "#FFB8D8", Deep = "#CC3F80", Haze = new[] { "#A83A72", "#8E3A8A", "#C24A5E", "#7A3A6A", "#5A4BC8" } },
        new One { Id = "graphite", Name = "Graphite", Light = "#DCE0EA", Deep = "#636B7E", Haze = new[] { "#4A5060", "#3E4454", "#565A6A", "#444958", "#3C4458" } },
        new One { Id = "own", Name = "Your own" } };
    public static string Id = "fenn", Own = "#7C5CFF", Base = "auto", Accent = "#7C5CFF", FennBack = ""; public static double Glow = 0.7; public static bool ByKind = true, FennDark = true;
    public static Color Light, Deep, Top, Text, Back, Card, Field; public static Color[] Haze = new Color[5], Dots = new Color[5]; public static bool Dark;

    /// id;own colour;auto/dark/light/black;glow %;by kind 0/1;Fenn's accent;Fenn's glass (or nothing)
    public static void Set(string s, bool fennDark) {
        var f = s.Split(';'); FennDark = fennDark; Func<int, string, string> at = (i, no) => f.Length > i && f[i] != "" ? f[i] : no; Id = All.Any(x => x.Id == at(0, "")) ? f[0] : "fenn"; if (Good(at(1, ""))) Own = f[1]; Base = new[] { "dark", "light", "black" }.Contains(at(2, "")) ? f[2] : "auto";
        double g; Glow = double.TryParse(at(3, "70"), NumberStyles.Float, CultureInfo.InvariantCulture, out g) ? Math.Max(0, Math.Min(1, g / 100)) : 0.7; ByKind = at(4, "1") != "0"; Fenn(fennDark, at(5, ""), at(6, "")); }
    public static void Fenn(bool dark, string accent, string glass) { FennDark = dark; if (Good(accent)) Accent = accent; FennBack = Good(glass) ? glass : ""; Make(); }
    public static string Line { get { return Id + ";" + Own + ";" + Base + ";" + (Glow * 100).ToString("0", CultureInfo.InvariantCulture) + ";" + (ByKind ? 1 : 0); } }
    static bool Good(string c) { return System.Text.RegularExpressions.Regex.IsMatch(c ?? "", "^#[0-9a-fA-F]{6}$"); }

    public static void Make() {
        Dark = Base == "auto" ? FennDark : Base != "light"; var one = All.First(x => x.Id == Id); Paint(one, out Light, out Deep, Haze); Top = Ground(Mix(Deep, Light, 0.30), 3.0); Text = Dark ? Read(Mix(Deep, Light, 0.62), 4.6) : Ground(Deep, 5.3);
        Back = UI.Hex(!Dark ? "#F3F3F5" : Base == "black" ? "#000000" : "#1C1C1F"); Card = Dark ? Mix(UI.Hex(Base == "black" ? "#0E0E11" : "#2A2A2E"), Deep, 0.05) : Colors.White; Field = Dark ? Mix(UI.Hex(Base == "black" ? "#050507" : "#121216"), Deep, 0.025) : Mix(UI.Hex("#FCFCFE"), Light, 0.05);
        if (Id == "fenn" && Base == "auto" && FennBack != "") { var b = UI.Hex(FennBack); double h, s, l; Hsl(b, out h, out s, out l); l = Dark ? Math.Max(0.05, Math.Min(0.14, l)) : Math.Max(0.93, l); s = Math.Min(s, 0.45); Back = From(h, s, l); Card = From(h, s, Dark ? l + 0.05 : 0.985); Field = From(h, s, Dark ? l * 0.62 : 0.975); }
        if (one.Id == "nebula") { string[] d = { "#7FE0F0", "#B79BFF", "#FF9FD0", "#FFB98A", "#8FA8FF" }; for (int i = 0; i < 5; i++) Dots[i] = UI.Hex(d[i]); } else { double h, s, l; Hsl(Deep, out h, out s, out l); double[] turn = { 0, -28, 34, 58, -50 }; for (int i = 0; i < 5; i++) Dots[i] = From(h + turn[i], Math.Min(0.9, s * 1.05), 0.76); }
    }
    /// The colours of one of them; also for the little previews.
    public static void Paint(One one, out Color light, out Color deep, Color[] haze) {
        if (one.Haze != null) { light = UI.Hex(one.Light); deep = Ground(UI.Hex(one.Deep), 3.6); if (haze != null) for (int i = 0; i < 5; i++) haze[i] = UI.Hex(one.Haze[i]); return; }
        double h, s, l; Hsl(UI.Hex(one.Id == "own" ? Own : Accent), out h, out s, out l); light = From(h, Math.Min(1, s), 0.80); deep = Ground(From(h, s * 0.86, Math.Max(0.40, Math.Min(0.56, l))), 3.6);
        double[] turn = { 0, -20, 32, 50, -38 }, lum = { 0.42, 0.38, 0.40, 0.34, 0.42 }; if (haze != null) for (int i = 0; i < 5; i++) haze[i] = From(h + turn[i], Math.Min(0.62, s * 0.72), lum[i]);
    }
    /// The bubbles: a colour for each kind of thing, or all of them in the theme's colours.
    public static Color[] Tone(int kind, string[] usual) {
        if (ByKind) return new[] { UI.Hex(usual[0]), UI.Hex(usual[1]) }; double h, s, l; Hsl(Deep, out h, out s, out l); double[] turn = { -12, 0, 18, 32, -28, 46, 0, 0 }, sat = { 0.55, 1, 1, 0.95, 0.95, 0.9, 0.22, 0.3 }, lum = { 0.50, 0.55, 0.60, 0.52, 0.58, 0.54, 0.55, 0.42 };
        var deep = Ground(From(h + turn[kind], s * sat[kind], lum[kind]), Dark ? 2.6 : 3.1); return new[] { Mix(deep, Colors.White, 0.46), deep };
    }

    // ---- counting with colours
    public static Color Mix(Color a, Color b, double k) { return Color.FromRgb((byte)(a.R + (b.R - a.R) * k), (byte)(a.G + (b.G - a.G) * k), (byte)(a.B + (b.B - a.B) * k)); }
    static double Lum(Color c) { Func<byte, double> f = v => { double x = v / 255.0; return x <= 0.04045 ? x / 12.92 : Math.Pow((x + 0.055) / 1.055, 2.4); }; return 0.2126 * f(c.R) + 0.7152 * f(c.G) + 0.0722 * f(c.B); }
    public static double Contrast(Color a, Color b) { double x = Lum(a), y = Lum(b); return (Math.Max(x, y) + 0.05) / (Math.Min(x, y) + 0.05); }
    /// Dark enough for white words on it.
    public static Color Ground(Color c, double least) { double h, s, l; Hsl(c, out h, out s, out l); while (Contrast(c, Colors.White) < least && l > 0.05) { l -= 0.01; c = From(h, s, l); } return c; }
    /// Light enough to be read on the dark window.
    static Color Read(Color c, double least) { var on = UI.Hex("#34343A"); double h, s, l; Hsl(c, out h, out s, out l); while (Contrast(c, on) < least && l < 0.97) { l += 0.01; c = From(h, s, l); } return c; }
    public static void Hsl(Color c, out double h, out double s, out double l) { double r = c.R / 255.0, g = c.G / 255.0, b = c.B / 255.0, hi = Math.Max(r, Math.Max(g, b)), lo = Math.Min(r, Math.Min(g, b)), d = hi - lo; l = (hi + lo) / 2; s = d < 1e-6 ? 0 : d / (1 - Math.Abs(2 * l - 1)); h = d < 1e-6 ? 0 : hi == r ? 60 * (((g - b) / d + 6) % 6) : hi == g ? 60 * ((b - r) / d + 2) : 60 * ((r - g) / d + 4); }
    public static Color From(double h, double s, double l) { h = ((h % 360) + 360) % 360; s = Math.Max(0, Math.Min(1, s)); l = Math.Max(0, Math.Min(1, l)); double c = (1 - Math.Abs(2 * l - 1)) * s, x = c * (1 - Math.Abs(h / 60 % 2 - 1)), m = l - c / 2, r = 0, g = 0, b = 0; if (h < 60) { r = c; g = x; } else if (h < 120) { r = x; g = c; } else if (h < 180) { g = c; b = x; } else if (h < 240) { g = x; b = c; } else if (h < 300) { r = x; b = c; } else { r = c; b = x; } return Color.FromRgb((byte)Math.Round(255 * (r + m)), (byte)Math.Round(255 * (g + m)), (byte)Math.Round(255 * (b + m))); }
}

// What the windows share: colours for light and dark, text, buttons.
abstract class Pane : Window {
    [DllImport("user32.dll")] static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] static extern bool SetForegroundWindow(IntPtr h);
    [DllImport("user32.dll")] static extern bool BringWindowToTop(IntPtr h);
    [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr h, IntPtr pid);
    [DllImport("user32.dll")] static extern bool AttachThreadInput(uint a, uint b, bool on);
    [DllImport("kernel32.dll")] static extern uint GetCurrentThreadId();
    /// Windows only lets the program with the latest input take the front, so the front window's input queue is borrowed for the moment.
    static void Fore(IntPtr h) {
        for (int i = 0; i < 3 && GetForegroundWindow() != h; i++) {
            uint me = GetCurrentThreadId(), other = GetWindowThreadProcessId(GetForegroundWindow(), IntPtr.Zero); bool tied = other != 0 && other != me && AttachThreadInput(me, other, true);
            BringWindowToTop(h); SetForegroundWindow(h); if (tied) AttachThreadInput(me, other, false); Thread.Sleep(10);
        }
    }
    [DllImport("dwmapi.dll")] static extern int DwmSetWindowAttribute(IntPtr h, int a, ref int v, int size);
    protected bool dark; protected Color back, card, ink, soft, line, blue;
    protected void Colour() {
        dark = Theme.Dark; back = Theme.Back; card = Theme.Card; blue = Theme.Text; ink = dark ? Colors.White : UI.Hex("#1B1B1F"); soft = dark ? Color.FromArgb(0xA6, 255, 255, 255) : Color.FromArgb(0x99, 20, 20, 28); line = dark ? Color.FromArgb(0x1C, 255, 255, 255) : Color.FromArgb(0x16, 0, 0, 0); Background = UI.Brush(back);
    }
    protected Pane(string title, double w, double h) {
        Colour();
        Title = title; Width = w; Height = h; WindowStyle = WindowStyle.None; ResizeMode = ResizeMode.NoResize; WindowStartupLocation = WindowStartupLocation.CenterScreen;
        ShowInTaskbar = true; UseLayoutRounding = true; FontFamily = UI.Font;
        TextOptions.SetTextFormattingMode(this, TextFormattingMode.Ideal);
        SourceInitialized += (s, e) => { int round = 2; DwmSetWindowAttribute(new WindowInteropHelper(this).Handle, 33, ref round, 4); };
        MouseLeftButtonDown += (s, e) => { if (e.ButtonState == MouseButtonState.Pressed) try { DragMove(); } catch { } };
        if (Program.Testing) { WindowStartupLocation = WindowStartupLocation.Manual; Left = -6000; Top = 0; ShowActivated = false; ShowInTaskbar = false; }
        shown = this;
    }
    /// In front of everything, with the keyboard. It is opened from Fenn, so Windows would rather only blink in the taskbar.
    public void Forward() {
        if (Program.Testing) return;
        if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
        Topmost = true; Activate(); Fore(new WindowInteropHelper(this).Handle); Activate();
        var t = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(500) }; t.Tick += (s, e) => { t.Stop(); Topmost = false; }; t.Start();
    }
    // For the tests only: presses what carries this text and fills the fields, without the real mouse and keyboard.
    static Pane shown;
    static IEnumerable<DependencyObject> Inside(DependencyObject o) { for (int i = 0; i < VisualTreeHelper.GetChildrenCount(o); i++) { var c = VisualTreeHelper.GetChild(o, i); yield return c; foreach (var x in Inside(c)) yield return x; } }
    public static void Press(string text) {
        var t = Inside(shown).OfType<TextBlock>().LastOrDefault(x => x.Text == text && x.IsVisible && x.Opacity > 0); DependencyObject b = t;
        while (b != null && !(b is FrameworkElement && ((FrameworkElement)b).Cursor == Cursors.Hand)) b = VisualTreeHelper.GetParent(b);
        var e = b as UIElement; if (e == null) { Out.Say("nothing to press|" + Out.E64(text)); return; }
        e.RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice, 0, MouseButton.Left) { RoutedEvent = UIElement.MouseLeftButtonUpEvent });
    }
    public static void Fill(int n, string text) { var c = Inside(shown).OfType<System.Windows.Controls.Control>().Where(x => x.IsHitTestVisible && (x is TextBox || x is PasswordBox)).ElementAt(n); if (c is TextBox) ((TextBox)c).Text = text; else ((PasswordBox)c).Password = text; }
    protected TextBlock Say(string t, double size, FontWeight w, Color c, double width, TextAlignment a) { var x = UI.Text(t, size, w, c); x.TextWrapping = TextWrapping.Wrap; x.Width = width; x.TextAlignment = a; if (size > 17) x.FontFamily = UI.Big; x.LineHeight = size * 1.36; return x; }
    protected Border Button(string t, bool main, Action a) {
        var x = UI.Text(t, 13.5, FontWeights.SemiBold, main ? Colors.White : ink); x.HorizontalAlignment = HorizontalAlignment.Center; x.VerticalAlignment = VerticalAlignment.Center;
        var b = new Border { MinWidth = 104, Height = 36, CornerRadius = new CornerRadius(18), Padding = new Thickness(18, 0, 18, 1), Background = main ? (Brush)new LinearGradientBrush(Theme.Top, Theme.Deep, 90) : UI.Brush( dark ? Color.FromArgb(0x1F, 255, 255, 255) : Color.FromArgb(0x12, 0, 0, 0)), Cursor = Cursors.Hand, Child = x };
        b.MouseEnter += (s, e) => b.Opacity = 0.86; b.MouseLeave += (s, e) => b.Opacity = 1;
        b.MouseLeftButtonDown += (s, e) => e.Handled = true; b.MouseLeftButtonUp += (s, e) => { e.Handled = true; a(); };
        return b;
    }
    protected TextBlock Link(string t, Action a) { var x = UI.Text(t, 13, FontWeights.Normal, blue); x.IsHitTestVisible = true; x.Background = Brushes.Transparent; x.Cursor = Cursors.Hand; x.MouseLeftButtonDown += (s, e) => e.Handled = true; x.MouseLeftButtonUp += (s, e) => { e.Handled = true; a(); }; return x; }
    protected static double Ease(double x) { x = Math.Max(0, Math.Min(1, x)); return x * x * (3 - 2 * x); }
    /// 0 to 1 between two moments, softly; for things that arrive, a little past 1 and back.
    protected static double Pop(double t, double from, double time) { double x = Math.Max(0, Math.Min(1, (t - from) / time)); return x >= 1 ? 1 : 1 - Math.Exp(-6.2 * x) * Math.Cos(5.2 * x); }
}

// Deleting, only ever through Windows' own Recycle Bin, and only after you said yes.
static class Trash {
    [ComImport, Guid("947aab5f-0a5c-4c13-b4d6-4bf7836fc9f8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IFileOperation {
        void Advise(IntPtr a, out uint c); void Unadvise(uint c); void SetOperationFlags(uint f); void SetProgressMessage([MarshalAs(UnmanagedType.LPWStr)] string s); void SetProgressDialog(IntPtr d); void SetProperties(IntPtr p); void SetOwnerWindow(IntPtr h); void ApplyPropertiesToItem(IntPtr i); void ApplyPropertiesToItems(IntPtr i);
        void RenameItem(IntPtr i, IntPtr n, IntPtr s); void RenameItems(IntPtr i, IntPtr n); void MoveItem(IntPtr i, IntPtr d, IntPtr n, IntPtr s); void MoveItems(IntPtr i, IntPtr d); void CopyItem(IntPtr i, IntPtr d, IntPtr n, IntPtr s); void CopyItems(IntPtr i, IntPtr d);
        void DeleteItem(IntPtr i, IntPtr s); void DeleteItems(IntPtr i); void NewItem(IntPtr d, uint a, IntPtr n, IntPtr t, IntPtr s); [PreserveSig] int PerformOperations(); void GetAnyOperationsAborted([MarshalAs(UnmanagedType.Bool)] out bool any);
    }
    [DllImport("shell32.dll", CharSet = CharSet.Unicode, PreserveSig = false)] static extern void SHCreateItemFromParsingName(string p, IntPtr bind, ref Guid id, out IntPtr item);
    [StructLayout(LayoutKind.Sequential)] struct BIN { public int Bytes; public long Size, Count; }
    [DllImport("shell32.dll", CharSet = CharSet.Unicode)] static extern int SHQueryRecycleBin(string root, ref BIN b);
    [DllImport("shell32.dll", CharSet = CharSet.Unicode)] static extern int SHEmptyRecycleBin(IntPtr h, string root, uint flags);

    public static bool There(string path) { return File.Exists(path) || Directory.Exists(path); }
    /// Into the bin. What doesn't fit there, Windows itself asks about before it is gone for good. True when it is no longer there.
    public static bool Move(string path, IntPtr owner) {
        var op = (IFileOperation)Activator.CreateInstance(Type.GetTypeFromCLSID(new Guid("3ad05575-8857-4850-9277-11b85bdb8e09")));
        try {
            op.SetOperationFlags(0x40 | 0x10 | 0x4000 | 0x80000); if (owner != IntPtr.Zero) op.SetOwnerWindow(owner);      // undo, no second question, but do warn before destroying, recycle
            Guid id = new Guid("43826d1e-e718-42ee-bc55-a1e261c37bfe"); IntPtr item; SHCreateItemFromParsingName(path, IntPtr.Zero, ref id, out item);
            op.DeleteItem(item, IntPtr.Zero); int hr = op.PerformOperations(); bool any; op.GetAnyOperationsAborted(out any); Marshal.Release(item); return hr >= 0 && !any && !There(path);
        } finally { Marshal.ReleaseComObject(op); }
    }
    public static long Held(string drive, out long count) { var b = new BIN { Bytes = Marshal.SizeOf(typeof(BIN)) }; int hr = SHQueryRecycleBin(drive == null ? null : drive + "\\", ref b); count = hr == 0 ? b.Count : 0; return hr == 0 ? b.Size : 0; }
    public static bool Empty(string drive, IntPtr owner) { return SHEmptyRecycleBin(owner, drive + "\\", 7) == 0; }
}

// Pictures: the icon of an app or a file from Windows itself, looked up on a thread of its own.
static class Pics {
    [ComImport, Guid("bcc18b79-ba16-442f-80c4-8a59c30c463b"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IShellItemImageFactory { [PreserveSig] int GetImage(SIZE size, int flags, out IntPtr bitmap); }
    [StructLayout(LayoutKind.Sequential)] struct SIZE { public int W, H; }
    [StructLayout(LayoutKind.Sequential)] struct BITMAP { public int Type, Width, Height, WidthBytes; public ushort Planes, Bits; public IntPtr Data; }
    [DllImport("shell32.dll", CharSet = CharSet.Unicode, PreserveSig = true)] static extern int SHCreateItemFromParsingName(string name, IntPtr bind, ref Guid id, [MarshalAs(UnmanagedType.Interface)] out IShellItemImageFactory item);
    [DllImport("gdi32.dll")] static extern int GetObject(IntPtr h, int n, out BITMAP b);
    [DllImport("gdi32.dll")] static extern bool DeleteObject(IntPtr h);
    [StructLayout(LayoutKind.Sequential)] struct HEAD { public int Size, Width, Height; public short Planes, Bits; public int Packing, Bytes, X, Y, Used, Needed; }
    [DllImport("gdi32.dll")] static extern int GetDIBits(IntPtr dc, IntPtr h, uint from, uint lines, byte[] to, ref HEAD head, uint use);
    [DllImport("gdi32.dll")] static extern IntPtr CreateCompatibleDC(IntPtr dc);
    [DllImport("gdi32.dll")] static extern bool DeleteDC(IntPtr dc);

    static BitmapSource Read(IntPtr h) {
        BITMAP b; GetObject(h, Marshal.SizeOf(typeof(BITMAP)), out b);
        if (b.Bits != 32) { var s = Imaging.CreateBitmapSourceFromHBitmap(h, IntPtr.Zero, Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions()); s.Freeze(); return s; }
        int row = b.Width * 4; var px = new byte[row * b.Height];
        // Some pictures lie in memory bottom line first (icons), others top line first (thumbnails), and nothing says which.
        // Windows knows: asked with a negative height it always gives the top line first.
        var head = new HEAD { Size = 40, Width = b.Width, Height = -b.Height, Planes = 1, Bits = 32 }; IntPtr dc = CreateCompatibleDC(IntPtr.Zero);
        try { if (GetDIBits(dc, h, 0, (uint)b.Height, px, ref head, 0) == 0) return null; } finally { DeleteDC(dc); }
        bool clear = true; for (int i = 3; i < px.Length && clear; i += 4) clear = px[i] == 0;
        var r = BitmapSource.Create(b.Width, b.Height, 96, 96, clear ? PixelFormats.Bgr32 : PixelFormats.Pbgra32, null, px, row); r.Freeze(); return r;
    }
    static readonly Dictionary<string, BitmapSource> have = new Dictionary<string, BitmapSource>(); static readonly Queue<KeyValuePair<string, Action<BitmapSource>>> todo = new Queue<KeyValuePair<string, Action<BitmapSource>>>(); static readonly AutoResetEvent more = new AutoResetEvent(false); static bool running;
    /// `got` comes on the window's thread, once there is something to show.
    public static void Get(Grown g, Action<BitmapSource> got) {
        if (g.Special != "" || g.Gone) return; int k = Know.Kind(g.Path); if (k == 0 || g.Dir && k != 1 && k != 3) return;
        string key = (g.Dir ? "D" : "F") + g.Path; BitmapSource b; lock (have) if (have.TryGetValue(key, out b)) { if (b != null) got(b); return; }
        var ui = System.Windows.Threading.Dispatcher.CurrentDispatcher; lock (todo) { todo.Enqueue(new KeyValuePair<string, Action<BitmapSource>>(key, x => ui.BeginInvoke(new Action(() => got(x))))); if (!running) { running = true; var t = new Thread(Work) { IsBackground = true, Priority = ThreadPriority.BelowNormal }; t.SetApartmentState(ApartmentState.STA); t.Start(); } } more.Set();
    }
    static void Work() {
        while (true) {
            KeyValuePair<string, Action<BitmapSource>> j; lock (todo) { if (todo.Count > 0) j = todo.Dequeue(); else j = new KeyValuePair<string, Action<BitmapSource>>(null, null); } if (j.Key == null) { more.WaitOne(); continue; }
            BitmapSource b = null; bool known; lock (have) known = have.TryGetValue(j.Key, out b); if (!known) { try { b = j.Key[0] == 'F' ? Load(j.Key.Substring(1), false) : App(j.Key.Substring(1)); } catch { } lock (have) have[j.Key] = b; } if (b != null) j.Value(b);
        }
    }
    static BitmapSource Load(string path, bool icon) {
        Guid id = typeof(IShellItemImageFactory).GUID; IShellItemImageFactory f; IntPtr h; if (SHCreateItemFromParsingName(path, IntPtr.Zero, ref id, out f) != 0 || f == null) return null;
        try { if (f.GetImage(new SIZE { W = 96, H = 96 }, icon ? 0x4 : 0x4, out h) != 0) return null; try { return Read(h); } finally { DeleteObject(h); } } finally { Marshal.ReleaseComObject(f); }
    }
    static Dictionary<string, string> menu; static string Plain(string s) { return new string(s.ToLowerInvariant().Where(char.IsLetterOrDigit).ToArray()); }
    /// The app a folder belongs to: a Store app by its number, one from the Start menu by its name, or a program with the folder's name inside of it.
    static BitmapSource App(string dir) {
        string name = Path.GetFileName(dir), low = dir.ToLowerInvariant(); BitmapSource b;
        if (low.Contains("\\appdata\\local\\packages\\") && name.Contains("_")) foreach (var e in new[] { "!App", "!" + name.Split('_')[0].Split('.').Last(), "!spotify" }) { b = Load("shell:AppsFolder\\" + name + e, true); if (b != null) return b; }
        if (menu == null) { menu = new Dictionary<string, string>(); foreach (var r in new[] { Environment.SpecialFolder.StartMenu, Environment.SpecialFolder.CommonStartMenu }) try { foreach (var l in Directory.GetFiles(Environment.GetFolderPath(r), "*.lnk", SearchOption.AllDirectories)) { string k = Plain(Path.GetFileNameWithoutExtension(l)); if (k.Length > 2 && !k.StartsWith("uninstall") && !menu.ContainsKey(k)) menu[k] = l; } } catch { } }
        string want = Plain(Know.Title(dir)), link; if (want.Length > 2) { if (menu.TryGetValue(want, out link) && (b = Load(link, true)) != null) return b; var near = menu.Keys.Where(k => k.Length > 3 && k.Length * 2 >= want.Length && want.StartsWith(k)).OrderByDescending(k => k.Length).FirstOrDefault(); if (near != null && (b = Load(menu[near], true)) != null) return b; }
        if (!Directory.Exists(dir) || want.Length < 3) return null; var level = new List<string> { dir }; string best = null;
        for (int deep = 0, seen = 0; deep < 3 && best == null && seen < 300; deep++) { var next = new List<string>(); foreach (var d in level) { if (++seen > 300) break; try { foreach (var e in Directory.GetFiles(d, "*.exe")) { string k = Plain(Path.GetFileNameWithoutExtension(e)); if (k == want || k.Length > 3 && k.Length * 2 >= want.Length && want.StartsWith(k)) { best = e; break; } } if (best != null) break; next.AddRange(Directory.GetDirectories(d)); } catch { } } level = next; }
        return best == null ? null : Load(best, true);
    }
}

/// One bubble's place on the map. From: the bigger one it belongs to.
sealed class Spot { public Grown G; public double R; public Point P; public Spot From; public bool Small, Dot, Lone; }

// The map: the drive (or the folder you are in) in the middle, what grew around it, and the biggest parts of that around those.
static class Plan {
    static double Far(Point a, Point b) { return (a - b).Length; }
    static double ToLine(Point p, Point a, Point b) { var d = b - a; double t = d.LengthSquared < 1 ? 0 : Math.Max(0, Math.Min(1, ((p - a) * d) / d.LengthSquared)); return Far(p, a + d * t); }
    public static List<Spot> Make(Grown here, List<Grown> main, double w, double h, double hub, bool all) {
        var best = new List<Spot>(); if (main.Count == 0) return best; double sum = main.Sum(g => Math.Abs((double)g.Delta)), fill = main.Count < 4 ? 0.22 : 0.42;
// Several ways to lay it out, side by side: the biggest bubbles that fit with every arrow free win.
        double unit = Math.Sqrt(w * h / Math.PI / sum); for (int t = 0; t < 22; t++, fill *= 0.92) {
            var tries = new List<Spot>[Ways.Length]; double k = unit * Math.Sqrt(fill); bool strict = t < 18; System.Threading.Tasks.Parallel.For(0, Ways.Length, new System.Threading.Tasks.ParallelOptions { MaxDegreeOfParallelism = Math.Max(1, Environment.ProcessorCount / 2) }, n => tries[n] = Try(here, main, w, h, hub, k, t < 20, Ways[n], strict));
            var good = tries.Where(o => o != null).ToList(); if (good.Count > 0) return good.OrderByDescending(o => o.Count).ThenBy(o => Math.Abs(o.Average(q => q.P.X) - w / 2) + Math.Abs(o.Average(q => q.P.Y) - h / 2)).First();
        }
        return Try(here, main, w, h, hub, 0, false, Ways[0], false) ?? best;
    }
    static List<Spot> Try(Grown here, List<Grown> main, double w, double h, double hub, double k, bool parts, double[] style, bool strict) {
        var mid = new Point(w / 2, h / 2 + (here.Up != null ? 12 : 0)); var o = new List<Spot> { new Spot { G = here, R = hub, P = mid } }; var c = o[0]; double big = h * 0.205;
        foreach (var g in main.OrderByDescending(g => Math.Abs(g.Delta))) { var s = new Spot { G = g, R = Math.Max(16, Math.Min(g.Special == "rest" || g.Special == "gone" ? 64 : big, k * Math.Sqrt(Math.Abs((double)g.Delta)))), From = c }; if (!Put(o, s, w, h, here.Up != null, 34, 0, style, strict)) return null; o.Add(s); }
        if (parts) foreach (var p in o.Skip(1).Take(7).Where(p => p.R > 26 && p.G.Dir && p.G.Special == "" && p.G.Kids.Count > 0).ToList()) {
            int n = 0; foreach (var g in Compare.Pick(Compare.Deep(p.G), 6).Where(g => g.Special == "" && g.Delta > 0 == p.G.Delta > 0 && Math.Abs(g.Delta) > Math.Max(20 << 20, 0.07 * Math.Abs(p.G.Delta)))) {
                if (n++ >= 3) break; var s = new Spot { G = g, R = Math.Max(12, Math.Min(p.R * 0.56, k * 0.66 * Math.Sqrt(Math.Abs((double)g.Delta)))), From = p, Small = true }; if (Put(o, s, w, h, here.Up != null, 31, Math.Atan2(p.P.Y - mid.Y, p.P.X - mid.X), style, strict)) o.Add(s); }
        }
        return o;
    }
    /// { how much it goes to the sides, how far big ones keep away from the middle, where it starts }
    static readonly double[][] Ways = (from wide in new[] { 0.05, 0.16 } from away in new[] { 0.0, 70.0, 150.0 } from turn in new[] { -2.2, 0.1, 3.0 } select new[] { wide, away, turn }).ToArray();
    static bool Put(List<Spot> o, Spot s, double w, double h, bool crumbs, double gap, double way, double[] style, bool strict) {
        double best = 1e9; Point at = new Point(); var from = s.From.P; double start = s.Small ? way : style[2] + o.Count * 2.399963, least = s.From.R + s.R + gap;
        for (int a = 0; a < 60; a++) {
            double v = start + a * Math.PI / 30, cx = Math.Cos(v), cy = Math.Sin(v);
            for (double d = least; d < (s.Small ? least + 60 : w * 0.62); d += 9) {
                var p = new Point(from.X + cx * d, from.Y + cy * d); if (p.X - s.R < 12 || p.X + s.R > w - 12 || p.Y - s.R < 12 || p.Y + s.R > h - 12 || crumbs && p.Y - s.R < 50 && p.X - s.R < 400) continue; bool hit = false; double cost; int crossed = 0;
                if (s.Small) cost = (d - least) * 1.1 - 34 * Math.Cos(v - way); else { double nx = p.X - from.X, ny = p.Y - from.Y; cost = Math.Sqrt(nx * nx * style[0] + ny * ny) + style[1] * Math.Asin(Math.Min(1, s.R / d)); foreach (var q in o) if (q.From == s.From) { double z = Math.Cos(v - Math.Atan2(q.P.Y - from.Y, q.P.X - from.X)); if (z > 0) cost += 34 * z * z * z * Math.Min(1, q.R / 50); } }
                foreach (var q in o) {
                    if (Far(p, q.P) < q.R + s.R + (s.Small || q.Small ? 8 : 13)) { hit = true; break; } if (q != s.From && ToLine(q.P, from, p) < q.R + 6) crossed++; if (q.From != null && ToLine(p, q.From.P, q.P) < s.R + 6) crossed++;
                }
                if (hit || crossed > 0 && (s.Small || strict)) continue; cost += crossed * 300; if (cost < best) { best = cost; at = p; }
            }
        }
        if (best > 1e8) return false; s.P = at; return true;
    }
    public static double Overlap(IList<Spot> o) { double x = 0; for (int a = 0; a < o.Count; a++) for (int b = a + 1; b < o.Count; b++) x = Math.Max(x, o[a].R + o[b].R - Far(o[a].P, o[b].P)); return x; }
}

sealed class Bubble {
    static readonly string[][] tones = { new[] { "#A9B7DC", "#5D6C99" }, new[] { "#86AEFF", "#4468EE" }, new[] { "#FFC07C", "#F07A35" }, new[] { "#C9A6FF", "#7E4DF0" }, new[] { "#6FE0F5", "#2496DA" }, new[] { "#74E8B8", "#26AD87" }, new[] { "#C9CEDA", "#7F879A" }, new[] { "#9097B0", "#4F5670" } };
    public static Color[] Tone(Grown g) { if (g.Delta < 0) return new[] { UI.Hex("#7BEBA3"), UI.Hex("#2FB367") }; int k = g.Special == "" ? Know.Kind(g.Path) : 7; return Theme.Tone(k, tones[k]); }
    static readonly string[] kinds = { "\uE770", "\uECAA", "\uE81C", "\uE7FC", "\uE8B7", "\uE90F", "\uE74D", "\uE7B3" };
    static readonly Dictionary<string, string> signs = new Dictionary<string, string> { { "Downloads", "\uE896" }, { "Documents", "\uE8A5" }, { "Pictures", "\uEB9F" }, { "Videos", "\uE714" }, { "Music", "\uE8D6" }, { "Desktop", "\uE7F4" }, { "Page file (extra memory)", "\uE950" }, { "Swap file", "\uE950" }, { "Hibernation file", "\uE708" }, { "Windows Update downloads", "\uE895" }, { "OneDrive", "\uE753" }, { "Restore points", "\uE777" } };
    public static string Sign(Grown g) { string s; if (g.Special == "rest") return "\uE712"; if (g.Special == "small") return "\uE8A9"; if (g.Special == "hidden") return kinds[7]; if (g.Special == "went") return "\uE81C"; if (g.Special == "gone" || g.Special == "cut") return "\uE74D"; if (g.Special == "older") return "\uE74A"; if (g.Dir && g.Path.Length < 4) return "\uEDA2"; if (signs.TryGetValue(g.Title, out s)) return s; return !g.Dir && Know.Kind(g.Path) != 0 ? "\uE8A5" : kinds[Know.Kind(g.Path)]; }

    public readonly Canvas Root = new Canvas(); public Grown G; public double Full; public bool Gone, Chosen, Over; public readonly bool Hub, Small, Dot, Lone; public Bubble From; public double Wait;
    public readonly Spring X = new Spring(0, 0.56, 1) { Scale = 60 }, Y = new Spring(0, 0.56, 1) { Scale = 60 }, R = new Spring(0, 0.58, 0.76) { Scale = 40 }, Op = new Spring(0, 0.26, 1), Ink = new Spring(0, 0.32, 1), Glow = new Spring(0, 0.28, 1);
    readonly Ellipse glow = new Ellipse { IsHitTestVisible = false }, ball = new Ellipse { Cursor = Cursors.Hand }, rim = new Ellipse { IsHitTestVisible = false }, shine = new Ellipse { IsHitTestVisible = false }, disc = new Ellipse { IsHitTestVisible = false };
    readonly TextBlock name = UI.Text("", 13, FontWeights.SemiBold, Colors.White), sum = UI.Text("", 12, FontWeights.Normal, Color.FromArgb(0xE0, 255, 255, 255)), sign = UI.Text("", 16, FontWeights.Normal, Colors.White); readonly Image pic = new Image { IsHitTestVisible = false, Stretch = Stretch.Uniform, Visibility = Visibility.Collapsed }; double nameH, iconD, still; bool below;
    readonly Line line; readonly Polyline head;
    static Color A(double a, Color c) { return Color.FromArgb((byte)Math.Round(255 * a), c.R, c.G, c.B); } static Color Mix(Color a, Color b, double k) { return Color.FromRgb((byte)(a.R + (b.R - a.R) * k), (byte)(a.G + (b.G - a.G) * k), (byte)(a.B + (b.B - a.B) * k)); }

    public Bubble(Spot s, string words, bool dark, Bubble from, Canvas lines) {
        G = s.G; From = from; Dot = s.Dot; Hub = s.From == null && !Dot && !s.Lone; Lone = s.Lone; Small = s.Small; var t = Tone(G); bool many = G.Special == "many"; if (Hub || many) t = new[] { Theme.Light, Theme.Deep }; Color night = dark ? Theme.Mix(Theme.Field, UI.Hex("#15151C"), 0.5) : Colors.White;
        // Glass: darker and see-through in the middle, its colour gathers at the edge, and a bright line runs around it.
        glow.Fill = new RadialGradientBrush(new GradientStopCollection { new GradientStop(A(dark ? 0.62 : 0.5, t[1]), 0), new GradientStop(A(dark ? 0.62 : 0.5, t[1]), 0.62), new GradientStop(A(dark ? 0.20 : 0.16, t[1]), 0.80), new GradientStop(A(0, t[1]), 1) });
        ball.Fill = new RadialGradientBrush(new GradientStopCollection { new GradientStop(Mix(night, t[1], dark ? 0.62 : 0.80), 0), new GradientStop(Mix(night, t[1], dark ? 0.52 : 0.84), 0.55), new GradientStop(Mix(night, t[1], dark ? 0.80 : 0.96), 0.88), new GradientStop(Mix(t[1], t[0], 0.35), 1) }) { GradientOrigin = new Point(0.42, 0.30), Center = new Point(0.5, 0.5), RadiusX = 0.5, RadiusY = 0.5 };
        rim.StrokeThickness = Hub ? 2.2 : Small ? 1.3 : 1.7; rim.Stroke = new LinearGradientBrush(t[0], Mix(t[0], t[1], 0.55), 70);
        shine.Fill = new RadialGradientBrush(new GradientStopCollection { new GradientStop(Color.FromArgb(0x48, 255, 255, 255), 0), new GradientStop(Color.FromArgb(0x1C, 255, 255, 255), 0.5), new GradientStop(Color.FromArgb(0, 255, 255, 255), 1) });
        disc.Fill = UI.Brush(Color.FromArgb(dark ? (byte)0x66 : (byte)0x3A, 8, 8, 16)); sign.FontFamily = UI.Glyphs; sign.Text = Sign(G); sign.Foreground = UI.Brush(Mix(t[0], Colors.White, 0.55)); RenderOptions.SetBitmapScalingMode(pic, BitmapScalingMode.HighQuality);
        name.TextAlignment = sum.TextAlignment = TextAlignment.Center; name.TextTrimming = TextTrimming.CharacterEllipsis; name.LineStackingStrategy = LineStackingStrategy.BlockLineHeight; name.Text = G.Title.Replace(" (extra memory)", "").Replace(" (Python)", "").Replace("Update downloads", "Update"); sum.Text = words;
        foreach (UIElement e in new UIElement[] { glow, ball, shine, rim, disc, sign, pic, name, sum }) Root.Children.Add(e); Fit(s.R); if (many) { sign.Text = G.Name; sign.FontFamily = UI.Big; sign.FontWeight = FontWeights.Bold; sign.FontSize = 15.5; sign.Foreground = Brushes.White; disc.Visibility = Visibility.Collapsed; } if (Lone) { sum.Visibility = Visibility.Visible; sum.FontSize = 10.5; sum.Width = 60; sum.Foreground = UI.Brush(dark ? Color.FromArgb(0xD8, 255, 255, 255) : UI.Hex("#1B1B1F")); still = 0; below = true; }
        if (Dot) { ball.Fill = UI.Brush(dark ? Colors.White : Theme.Deep); foreach (UIElement e in new UIElement[] { shine, rim, disc, sign, name, sum }) e.Visibility = Visibility.Collapsed; Root.IsHitTestVisible = false; }
        ball.MouseEnter += (o, e) => { Over = true; Map.Self.Hover(this); }; ball.MouseLeave += (o, e) => { Over = false; Map.Self.Hover(null); }; ball.MouseLeftButtonDown += (o, e) => { e.Handled = true; Map.Self.Press(this, e.ClickCount); };
        if (!Hub && !Dot) Pics.Get(G, b => { pic.Source = b; pic.Visibility = Visibility.Visible; sign.Visibility = Visibility.Collapsed; if (b.PixelWidth != b.PixelHeight || !G.Dir) disc.Visibility = Visibility.Visible; Map.Self.Wake(); Step(0); });
        if (from != null) {
            var c = Small ? A(dark ? 0.75 : 0.8, t[0]) : A(dark ? 0.85 : 0.75, Mix(Mix(Theme.Deep, Theme.Light, 0.6), t[0], 0.45)); if (!dark) c = A(0.75, Mix(Theme.Deep, t[1], 0.5));
            line = new Line { Stroke = UI.Brush(c), StrokeThickness = Small ? 1.7 : 1.6, IsHitTestVisible = false }; if (Small) { line.StrokeDashArray = new DoubleCollection { 0.1, 2.6 }; line.StrokeDashCap = PenLineCap.Round; }
            head = new Polyline { Stroke = UI.Brush(c), StrokeThickness = 1.7, StrokeLineJoin = PenLineJoin.Round, StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round, IsHitTestVisible = false }; lines.Children.Add(line); lines.Children.Add(head);
        }
    }
    /// How much fits inside is decided once, so nothing jumps while it grows.
    void Fit(double r) {
        Full = r; bool words = r >= 50, tight = r >= 38 && !words; name.FontSize = Hub ? 15 : r > 72 ? 14.5 : words ? 12.5 : 10.5; sum.FontSize = Hub ? 13 : r > 72 ? 17 : words ? 13.5 : 10.5; sum.FontWeight = words && !Hub ? FontWeights.SemiBold : FontWeights.Normal; name.LineHeight = name.FontSize * 1.22; name.Width = r * 1.66; sum.Width = r * 2; bool longer = UI.Width(name.Text, name.FontSize, FontWeights.SemiBold) > r * 1.6; if (tight && longer && r < 41) tight = false; bool two = r >= 41; name.TextWrapping = two ? TextWrapping.Wrap : TextWrapping.NoWrap; int rows = two ? 2 : 1; name.MaxHeight = name.LineHeight * (rows + 0.6);
        bool shown = words || tight || Hub; name.Visibility = shown ? Visibility.Visible : Visibility.Collapsed; sum.Visibility = r >= 27 ? Visibility.Visible : Visibility.Collapsed; // Nothing breaks in the middle of a word, and a line that only just fits counts as two: the screen may round it differently.
        double longest = name.Text.Split(' ', '-').Max(q => UI.Width(q, name.FontSize, FontWeights.SemiBold)); if (rows > 1 && longest > name.Width - 4) { rows = 1; name.TextWrapping = TextWrapping.NoWrap; name.MaxHeight = name.LineHeight * 1.6; }
        if (rows > 1) { name.Measure(new Size(400, 200)); double one = name.DesiredSize.Height; name.Width -= 7; name.Measure(new Size(400, 200)); if (name.DesiredSize.Height <= one + 1) name.Width += 7; }
        name.Measure(new Size(400, 200)); nameH = shown ? Math.Min(name.DesiredSize.Height, name.LineHeight * rows + 1) : 0;
        iconD = Hub ? 34 : words ? Math.Min(46, r * (longer && r < 64 ? 0.46 : 0.60)) : tight ? r * (longer ? 0.42 : 0.56) : r >= 27 ? r * 0.78 : r * 1.12; sign.FontSize = iconD * 0.52; sign.Width = iconD * 2; sign.TextAlignment = TextAlignment.Center; still = nameH + (sum.Visibility == Visibility.Visible ? sum.FontSize * 1.32 : 0);
    }
    /// For the tests: a name that takes another height on the screen than was planned for.
    public string Wrong() { return name.Visibility == Visibility.Visible && Math.Abs(Math.Min(name.ActualHeight, name.LineHeight * 2 + 1) - nameH) > 3 ? G.Title + " " + name.ActualHeight.ToString("0.0") + "/" + nameH.ToString("0.0") : ""; }
    public bool Nameless { get { return name.Visibility != Visibility.Visible; } }
    public bool Calm { get { return Wait <= 0 && X.Calm && Y.Calm && R.Calm && Op.Calm && Ink.Calm && Glow.Calm; } }
    public void Step(double dt) {
        if (Wait > 0) { Wait -= dt; if (Wait > 0) { Root.Opacity = 0; if (line != null) line.Opacity = head.Opacity = 0; return; } }
        if (!Gone) R.To = Full + (Over && !Hub ? Math.Min(4, 1.5 + Full * 0.03) : 0); Glow.To = Gone ? 0 : Chosen ? 1 : Over ? 0.7 : Hub ? 0.55 : Small ? 0.16 : 0.34; foreach (var q in new[] { X, Y, R, Op, Ink, Glow }) q.Step(dt); double r = Math.Max(0.1, R.X), x = X.X, y = Y.X, i = Math.Max(0, Math.Min(1, Ink.X));
        Root.Opacity = Math.Max(0, Math.Min(1, Op.X)); At(glow, x, y, r * 1.56, r * 1.56); glow.Opacity = Math.Min(1, Glow.X * Theme.Glow / 0.7); At(ball, x, y, r, r); At(rim, x, y, r, r); At(shine, x - r * 0.10, y - r * 0.52, r * 0.66, r * 0.36);
        double gap = still > 0 ? 3 : 0, h = iconD + gap + still, top = y - h / 2 - (still > 0 && Full >= 50 ? Full * 0.04 : 0), d = iconD * Math.Min(1, r / Full); At(disc, x, top + iconD / 2, d / 2, d / 2); disc.Opacity = i; Canvas.SetLeft(sign, x - iconD); Canvas.SetTop(sign, top + iconD / 2 - sign.FontSize * (G.Special == "many" ? 0.68 : 0.5)); sign.Opacity = i;
        double p = iconD * (disc.Visibility == Visibility.Visible && G.Dir ? 0.74 : 0.62); pic.Width = pic.Height = p; Canvas.SetLeft(pic, x - p / 2); Canvas.SetTop(pic, top + iconD / 2 - p / 2); pic.Opacity = i;
        name.Opacity = i; sum.Opacity = i * 0.92; Canvas.SetLeft(name, x - name.Width / 2); Canvas.SetTop(name, top + iconD + gap); Canvas.SetLeft(sum, x - sum.Width / 2); Canvas.SetTop(sum, below ? y + r + 4 : top + iconD + gap + nameH - 1);
        if (line != null) {
            var v = new Vector(x - From.X.X, y - From.Y.X); double l = v.Length, a = From.R.X + 4, b = l - r - 5, seen = Math.Min(Root.Opacity, From.Gone ? 0 : Math.Min(1, R.X / Math.Max(1, Full) * 1.4 - 0.4)); if (l < 1 || b - a < 5) seen = 0; line.Opacity = head.Opacity = Math.Max(0, seen); if (seen > 0) {
                v /= l; var s = new Point(From.X.X, From.Y.X) + v * a; var e = new Point(From.X.X, From.Y.X) + v * b; line.X1 = s.X; line.Y1 = s.Y; line.X2 = e.X; line.Y2 = e.Y; var n = new Vector(-v.Y, v.X); double z = Small ? 4.2 : 5.5; head.Points = new PointCollection { e - v * z + n * z * 0.8, e, e - v * z - n * z * 0.8 }; }
        }
    }
    public void Remove(Canvas field, Canvas lines) { field.Children.Remove(Root); if (line != null) { lines.Children.Remove(line); lines.Children.Remove(head); } }
    static void At(Ellipse e, double x, double y, double rx, double ry) { rx = Math.Max(0, rx); ry = Math.Max(0, ry); e.Width = rx * 2; e.Height = ry * 2; Canvas.SetLeft(e, x - rx); Canvas.SetTop(e, y - ry); }
}

// When it filled up: the free space as a line, and on it what came or went, at its moment.
// Between two snapshots everything is known, with its name. Before the first one, the dates of the files tell, and the line itself shows the rest.
sealed class Lane {
    sealed class Bit { public string Path; public long Delta, At; public Grown G; }
    public sealed class Event { public Grown G; public long At, From, To; public Point On; public bool Quiet; }
    public List<Event> Events = new List<Event>(); public List<Spot> Spots = new List<Spot>(); public PointCollection Line = new PointCollection(); public double Low, High; public long T0, T1;
    public const double L = 34, Top = 276, Bottom = 424;

    static void Bits(Grown g, List<Bit> to, long at, long since) {
        if (g.Small != 0 && Math.Abs(g.Small) >= 1 << 20 && g.Special == "") to.Add(new Bit { Path = g.Path, Delta = g.Small, At = at, G = new Grown { Name = g.Name, Path = g.Path, Dir = true, Delta = g.Small, Size = Math.Max(0, g.Small) } });
        foreach (var k in g.Kids) if (k.Special != "") continue; else if (k.Dir) Bits(k, to, at, since); else to.Add(new Bit { Path = k.Path, Delta = k.Delta, At = k.Delta > 0 && k.Created > since && k.Created <= at ? k.Created : at, G = k });
    }
    /// The thing on the map a path belongs to: boxes around other things don't count.
    static string Owner(string path) { int i = 2; while (true) { int j = path.IndexOf('\\', i + 1); string p = j < 0 ? path : path.Substring(0, j); if (j < 0 || !Know.Box(p)) return p; i = j; } }

    public static Lane Make(string data, string drive, double hours, double w, long now, long free) {
        var l = new Lane { T1 = now, T0 = now - (long)(hours * 3600) }; var bits = new List<Bit>(); var all = Snap.All(data, drive); int first = all.FindLastIndex(s => s.Key <= l.T0 + 1800); Snap a = null;
        for (int i = Math.Max(0, first); i < all.Count; i++) {
            Snap b; try { b = Snap.Load(all[i].Value); } catch { continue; }
            if (a == null) { if (first < 0) Bits(Compare.Dated(b, l.T0), bits, b.At, l.T0); } else Bits(Compare.Between(a, b), bits, b.At, a.At); a = b;
        }
        // The same place at about the same time is one event.
        double slot = hours * 3600 / 30; foreach (var g in bits.Where(b => b.At >= l.T0).GroupBy(b => Owner(b.Path) + (b.Delta < 0 ? "-" : "+"), StringComparer.OrdinalIgnoreCase)) {
            var now_ = new List<Bit>(); foreach (var b in g.OrderBy(b => b.At).Concat(new Bit[] { null })) { if (now_.Count > 0 && (b == null || b.At - now_[now_.Count - 1].At > slot)) { l.Add(now_, g.Key.Substring(0, g.Key.Length - 1)); now_ = new List<Bit>(); } if (b != null) now_.Add(b); }
        }
        var line = Points(data, drive, "free", l.T0, now); line.Add(new KeyValuePair<long, long>(now, free)); var page = Points(data, drive, "page", l.T0, now);
        for (int i = 1; i < page.Count; i++) { long d = page[i].Value - page[i - 1].Value; if (Math.Abs(d) > 700L << 20 && first < 0) l.Events.Add(new Event { G = new Grown { Name = "pagefile.sys", Path = drive + "\\pagefile.sys", Delta = d, Size = page[i].Value }, At = page[i].Key, From = page[i - 1].Key, To = page[i].Key }); }
        // The page file breathes: what it takes and soon gives back is counted, but not shown.
        var breath = l.Events.Where(e => e.G.Path.EndsWith("\\pagefile.sys") && e.G.Path.Length < 17).OrderBy(e => e.At).ToList(); for (int i = 0; i + 1 < breath.Count; i++) if (!breath[i].Quiet && Math.Abs((double)breath[i].G.Delta + breath[i + 1].G.Delta) < 0.25 * Math.Abs((double)breath[i].G.Delta)) breath[i].Quiet = breath[i + 1].Quiet = true;
        if (line.Count > 1) {
            l.Low = line.Min(p => (double)p.Value); l.High = line.Max(p => (double)p.Value); double pad = Math.Max((l.High - l.Low) * 0.10, 1L << 29); l.Low = Math.Max(0, l.Low - pad); l.High += pad;
            // What the line shows and no name explains: a rise is something deleted, a fall something that is gone again by now, or small.
            double least = Math.Max(1.5 * (1L << 30), (l.High - l.Low) * 0.07); int n = 30; Func<double, long> at = t => { long v = line[0].Value; foreach (var p in line) if (p.Key <= t) v = p.Value; else break; return v; }; double open = 0, start = 0;
            for (int i = 0; i <= n; i++) {
                double t0 = l.T0 + i * slot, t1 = t0 + slot, rest = 0; if (i < n) rest = at(t0) - at(t1) - l.Events.Where(e => e.G.Special == "" && e.At > t0 && e.At <= t1).Sum(e => (double)e.G.Delta);
                if (i < n && Math.Abs(rest) > least * 0.4 && (open == 0 || Math.Sign(open) == Math.Sign(rest))) { if (open == 0) start = t0; open += rest; continue; }
                if (Math.Abs(open) > least) l.Events.Add(new Event { G = new Grown { Name = "x" + i, Path = drive, Special = open < 0 ? "cut" : "went", Delta = (long)open }, At = (long)((start + t0) / 2), From = (long)start, To = (long)t0 }); open = 0; if (i < n && Math.Abs(rest) > least * 0.4) { open = rest; start = t0; }
            }
        }
        l.Events = l.Events.Where(e => !e.Quiet).OrderByDescending(e => Math.Abs(e.G.Delta)).Take(60).ToList(); if (l.Events.Count > 0) { double big = Math.Abs((double)l.Events[0].G.Delta); l.Events.RemoveAll(e => Math.Abs((double)e.G.Delta) < big * 0.012); } foreach (var e in l.Events) e.G.Created = 0; l.Place(line, w); l.Line.Freeze(); return l;
    }
    void Add(List<Bit> b, string owner) {
        long d = b.Sum(x => x.Delta); if (Math.Abs(d) < 50 << 20) return; var top = b.OrderByDescending(x => Math.Abs(x.Delta)).First(); double mid = b.Sum(x => (double)x.At * x.Delta) / d; var g = new Grown { Name = Path.GetFileName(owner), Path = owner, Dir = true, Delta = d, Size = Math.Max(0, d), Count = b.Count };
        if (!top.G.Dir && Math.Abs(top.Delta) > 0.9 * Math.Abs(d)) g = new Grown { Name = top.G.Name, Path = top.Path, Delta = top.Delta, Size = top.G.Size, Changed = top.G.Changed, Gone = top.G.Gone };
        else foreach (var x in b.OrderByDescending(x => Math.Abs(x.Delta)).Take(40)) g.Kids.Add(x.G); Events.Add(new Event { G = g, At = (long)mid, From = b.Min(x => x.At), To = b.Max(x => x.At) });
    }
    static List<KeyValuePair<long, long>> Points(string data, string drive, string what, long from, long to) {
        var o = new List<KeyValuePair<long, long>>(); long before = -1; try { foreach (var l in File.ReadLines(Path.Combine(data, what + "-" + drive.Substring(0, 1).ToUpperInvariant() + ".txt"))) { var p = l.Split(' '); long t, v; if (p.Length != 2 || !long.TryParse(p[0], out t) || !long.TryParse(p[1], out v) || t > to) continue; if (t < from) before = v; else o.Add(new KeyValuePair<long, long>(t, v)); } } catch { }
        if (before >= 0) o.Insert(0, new KeyValuePair<long, long>(from, before)); return o;
    }
    double X(long t, double w) { return L + (w - 2 * L) * (t - T0) / Math.Max(1.0, T1 - T0); }
    double Y(double v) { return Top + (Bottom - Top) * (1 - (v - Low) / Math.Max(1, High - Low)); }
    /// Some events so close together that they share one bubble; alone, it is the event itself.
    public sealed class Heap { public List<Event> Of = new List<Event>(); public double X, R; public Spot S; public long Net { get { return Of.Sum(e => e.G.Delta); } } }
    public List<Heap> Heaps = new List<Heap>(); public const double Row = 214;
    void Place(List<KeyValuePair<long, long>> line, double w) {
        foreach (var p in line) { double x = X(p.Key, w); if (Line.Count > 0) Line.Add(new Point(x, Line[Line.Count - 1].Y)); Line.Add(new Point(x, Y(p.Value))); } if (Line.Count == 0) { Line.Add(new Point(L, Bottom)); Line.Add(new Point(w - L, Bottom)); }
        // All in one row, each straight above its moment: so no line can cross another. What has no room for itself joins its neighbour.
        double big = Events.Count == 0 ? 1 : Events.Max(e => Math.Abs((double)e.G.Delta)); Func<Heap, double> size = h => h.Of.Count > 1 ? 19 : 13 + 8 * Math.Sqrt(Math.Abs((double)h.Of[0].G.Delta) / big);
        foreach (var e in Events.OrderBy(e => e.At)) { var h = new Heap { X = X(e.At, w) }; h.Of.Add(e); h.R = size(h); Heaps.Add(h); }
        while (true) {
            int at = -1; double least = 0; for (int i = 0; i + 1 < Heaps.Count; i++) { double gap = Heaps[i + 1].X - Heaps[i].X - Heaps[i].R - Heaps[i + 1].R - 7; if (gap < least) { least = gap; at = i; } } if (at < 0) break;
            var a = Heaps[at]; var b = Heaps[at + 1]; a.X = (a.X * a.Of.Count + b.X * b.Of.Count) / (a.Of.Count + b.Of.Count); a.Of.AddRange(b.Of); a.R = size(a); Heaps.RemoveAt(at + 1);
        }
        foreach (var h in Heaps) {
            h.X = Math.Max(12 + h.R, Math.Min(w - 12 - h.R, h.X)); double y = Bottom; foreach (var p in Line) if (p.X <= h.X + 0.5) y = p.Y; foreach (var e in h.Of) e.On = new Point(h.X, y);
            var g = h.Of.Count == 1 ? h.Of[0].G : new Grown { Name = h.Of.Count.ToString(), Path = "many" + h.Of[0].At, Special = "many", Delta = h.Net, Size = Math.Max(0, h.Net), Count = h.Of.Count };
            var dot = new Spot { G = new Grown { Name = "dot", Path = "dot" + h.Of[0].At + h.Of[0].G.Path, Special = "dot" }, R = 3.5, P = new Point(h.X, y), Dot = true }; h.S = new Spot { G = g, R = h.R, P = new Point(h.X, Row), From = dot, Small = true }; Spots.Add(dot); Spots.Add(h.S);
        }
    }
    /// Where the bubbles of an opened heap go: in rows above it, inside the panel. First the plate they lie on.
    public static Rect Tray(Heap h, double w, List<Spot> to) {
        const double cell = 58, tall = 55; int n = Math.Min(24, h.Of.Count), per = n <= 6 ? n : n <= 12 ? (n + 1) / 2 : 12, rows = (n + per - 1) / per; double wide = per * cell + 18, high = rows * tall + 14, x = Math.Max(10, Math.Min(w - 10 - wide, h.X - wide / 2)), y = Math.Max(54, Row - h.R - 10 - high); double big = h.Of.Max(e => Math.Abs((double)e.G.Delta));
        var l = h.Of.OrderByDescending(e => Math.Abs((double)e.G.Delta)).Take(n).OrderBy(e => e.At).ToList(); for (int i = 0; i < n; i++) { int row = i / per, inRow = Math.Min(per, n - row * per); to.Add(new Spot { G = l[i].G, R = 12 + 5 * Math.Sqrt(Math.Abs((double)l[i].G.Delta) / big), P = new Point(x + wide / 2 + (i % per - (inRow - 1) / 2.0) * cell, y + 7 + row * tall + 23), Small = true, Lone = true }); } return new Rect(x, y, wide, high);
    }
}

// The window: what grew as bubbles, a list and details beside them, and the free space over time below.
// out: deleted|b64 path|size   emptied|drive   period|hours   scanned|drive   closed          in: front   (tests: press|b64, pick|b64 title, shot|b64 file)
sealed class Map : Pane {
    const double W = 1200, H = 776, SideW = 330, Left0 = 26, FieldW = W - SideW, PanelW = FieldW - Left0 - 20, FieldY = 104, FieldH = 486, ChartY = 636, ChartH = 86;
    public static Map Self; readonly string data; string drive; double hours; bool since; string[] drives;
    readonly Canvas root = new Canvas(), field = new Canvas(), side = new Canvas(), listView = new Canvas(), infoView = new Canvas(), chart = new Canvas(), lines = new Canvas(), frame_ = new Canvas(), sheet = new Canvas(), crumbs = new Canvas();
    TextBlock free, change, status, wait, again; readonly StackPanel driveChips = new StackPanel { Orientation = Orientation.Horizontal }, timeChips = new StackPanel { Orientation = Orientation.Horizontal };
    readonly List<Bubble> bubbles = new List<Bubble>(); readonly Stopwatch clock = Stopwatch.StartNew(); double last; bool moving; Report report; Grown here; Bubble chosen, center; bool scanning; readonly Border tag = new Border { CornerRadius = new CornerRadius(11), Padding = new Thickness(11, 5, 11, 6), IsHitTestVisible = false, Opacity = 0 }; readonly Spring tagOn = new Spring(0, 0.18, 1); Bubble tagged; Color warm, good;
    readonly Spring info = new Spring(0, 0.34, 1), sheetOn = new Spring(0, 0.26, 1), toastOn = new Spring(0, 0.30, 1), busy = new Spring(0, 0.3, 1); Border card_, toast; readonly Ellipse[] dots = new Ellipse[3]; double toastTill = -1; Action onToast;

    public Map(string data, string drive, double hours, string list) : base("Space Tracker", W, H) {
        Self = this; this.data = data; this.drive = drive; this.hours = hours;
        drives = list.Split(',');      // only the drives you let it watch: asking the others anything could wake them
        Content = root; field.Width = PanelW; field.Height = FieldH; field.Background = Brushes.Transparent; field.Clip = new RectangleGeometry(new Rect(0, 0, PanelW, FieldH), 26, 26); field.MouseLeftButtonDown += (s, e) => { if (tray != null) Shut(); Choose(null); }; field.MouseMove += (s, e) => Near(e.GetPosition(field)); field.MouseLeave += (s, e) => { if (tray != null && awaySince < 0) { awaySince = clock.Elapsed.TotalSeconds; Wake(); } }; Panel.SetZIndex(plate, 3); lines.IsHitTestVisible = false; Panel.SetZIndex(lines, -1); Panel.SetZIndex(tag, 5);
        chart.Width = FieldW; chart.Height = ChartH + 40; chart.Background = Brushes.Transparent; side.Width = SideW; side.Height = H; side.ClipToBounds = true; foreach (var v in new[] { sideGlow, listView, infoView, lookView, sideBar }) { v.Width = SideW; v.Height = v == sideBar ? 50 : H; side.Children.Add(v); }
        toast = new Border { CornerRadius = new CornerRadius(20), Background = UI.Brush(dark ? UI.Hex("#3A3A40") : UI.Hex("#26262B")), Padding = new Thickness(18, 10, 18, 11), Opacity = 0, Visibility = Visibility.Collapsed }; 
        sheet.Width = W; sheet.Height = H; sheet.Background = UI.Brush(Color.FromArgb(dark ? (byte)0x99 : (byte)0x66, 0, 0, 0)); sheet.Opacity = 0; sheet.Visibility = Visibility.Collapsed; sheet.MouseLeftButtonDown += (s, e) => { e.Handled = true; };
        foreach (var v in new[] { under, frame_, field, crumbs, ways, over, chart, side }) root.Children.Add(v); Panel.SetZIndex(laneView, -2); UI.Put(root, ways, Left0 + PanelW - 214, FieldY + 13); foreach (UIElement v in new UIElement[] { toast, sheet, veil }) root.Children.Add(v); UI.Put(root, frame_, Left0, FieldY); UI.Put(root, field, Left0, FieldY); UI.Put(root, crumbs, Left0 + 14, FieldY + 13); UI.Put(root, chart, 0, ChartY); UI.Put(root, side, FieldW, 0); UI.Put(root, veil, 0, 0); UI.Put(under, driveChips, 0, 18); UI.Put(under, timeChips, 0, 56);
        PreviewKeyDown += (s, e) => { if (e.Key == Key.Escape) { if (sheetOn.To > 0) Unask(); else if (looking) Looking(false); else if (chosen != null) Choose(null); else if (timed) Timed(false); else if (here != null && here != report.Root) Up(); else Close(); e.Handled = true; } else if ((e.Key == Key.Back || e.Key == Key.BrowserBack) && sheetOn.To == 0) { if (timed) Timed(false); else Up(); e.Handled = true; } else if (e.Key == Key.Delete && chosen != null && sheetOn.To == 0) { Ask(chosen.G); e.Handled = true; } else if (e.Key == Key.F5) { Scan(); e.Handled = true; } };
        Dress(); LookPanel(); Closed += (s, e) => { StopScan(); Out.Say("closed"); Application.Current.Shutdown(); };
        Fresh(); ScanSoon();
    }
    readonly Canvas laneView = new Canvas { IsHitTestVisible = false }, ways = new Canvas(); readonly Spring laneOn = new Spring(0, 0.40, 1); bool timed; Lane lane; readonly Canvas under = new Canvas(), over = new Canvas { IsHitTestVisible = false }, sideGlow = new Canvas { IsHitTestVisible = false }, sideBar = new Canvas(), lookView = new Canvas(); readonly Image veil = new Image { IsHitTestVisible = false, Stretch = Stretch.Fill, Width = W, Height = H, Opacity = 0, Visibility = Visibility.Collapsed }; readonly Spring veilOn = new Spring(0, 0.42, 1), lookOn = new Spring(0, 0.34, 1); bool looking; List<Spot> laid;

    /// Everything in the colours of the theme, now and whenever it changes.
    void Dress() {
        Colour(); warm = dark ? UI.Hex("#FF9F6B") : UI.Hex("#D2541B"); good = dark ? UI.Hex("#5FDD8E") : UI.Hex("#1C8A48"); root.Background = UI.Brush(back); under.Children.Clear(); over.Children.Clear(); UI.Put(under, driveChips, 0, 18); UI.Put(under, timeChips, 0, 56);
        var logo = new Grid { Width = 46, Height = 46 }; logo.Children.Add(new Ellipse { Fill = new RadialGradientBrush(Theme.Mix(Theme.Deep, Theme.Light, 0.55), Theme.Deep) { GradientOrigin = new Point(0.4, 0.28) }, Stroke = UI.Brush(Theme.Light), StrokeThickness = 1.5 }); var lg = UI.Text("\uEDA2", 19, FontWeights.Normal, Colors.White); lg.FontFamily = UI.Glyphs; lg.HorizontalAlignment = HorizontalAlignment.Center; lg.VerticalAlignment = VerticalAlignment.Center; logo.Children.Add(lg); UI.Put(under, logo, Left0, 26);
        free = UI.Text("", 29, FontWeights.Bold, ink); free.FontFamily = UI.Big; UI.Put(under, free, Left0 + 60, 20); change = UI.Text("", 14.5, FontWeights.SemiBold, soft); UI.Put(under, change, Left0 + 61, 57);
        wait = Say("", 14.5, FontWeights.SemiBold, soft, 460, TextAlignment.Center); UI.Put(over, wait, Left0 + (PanelW - 460) / 2, FieldY + FieldH / 2 + 92); for (int i = 0; i < 3; i++) { dots[i] = new Ellipse { Width = 11, Height = 11, Fill = UI.Brush(Theme.Mix(Theme.Deep, Theme.Light, 0.4)), Opacity = 0, IsHitTestVisible = false }; UI.Put(over, dots[i], 0, 0); }
        status = UI.Text("", 12, FontWeights.Normal, soft); UI.Put(under, status, Left0 + 4, ChartY - 30); again = Link("Look again", Scan); again.FontSize = 12; again.Measure(new Size(200, 40)); UI.Put(under, again, FieldW - 24 - again.DesiredSize.Width, ChartY - 30);
        Backdrop(); tag.Background = UI.Brush(dark ? Theme.Mix(UI.Hex("#2C2C34"), Theme.Deep, 0.22) : Theme.Mix(UI.Hex("#24242C"), Theme.Deep, 0.25)); toast.Background = UI.Brush(dark ? UI.Hex("#3A3A40") : UI.Hex("#26262B")); side.Background = UI.Brush(card); SideGlow(); Bar(); Chips(); Chart();
        field.Children.Clear(); lines.Children.Clear(); field.Children.Add(laneView); field.Children.Add(lines); field.Children.Add(plate); field.Children.Add(tag); Ways(); DrawLane(); var picked = chosen == null ? null : chosen.G; if (report != null && laid != null) { Fill(laid); Words(); Crumbs(); if (timed) LaneList(); else List(); foreach (var b in bubbles) if (picked != null && b.G == picked && !b.Gone) { Choose(b); break; } } Waiting(); Marks();
    }
    void Bar() {
        sideBar.Children.Clear();
        double x = SideW - 118; foreach (var k in new[] { "\uE790", "\uE921", "\uE8BB" }) { var g = UI.Text(k, 10.5, FontWeights.Normal, ink); g.FontFamily = UI.Glyphs; if (k == "\uE790") { g.FontSize = 14; g.Foreground = UI.Brush(looking ? blue : ink); } g.HorizontalAlignment = HorizontalAlignment.Center; g.VerticalAlignment = VerticalAlignment.Center; bool close = k == "\uE8BB"; var b = new Border { Width = 34, Height = 30, CornerRadius = new CornerRadius(9), Background = Brushes.Transparent, Child = g, Cursor = Cursors.Hand }; b.MouseEnter += (s, e) => b.Background = UI.Brush(close ? UI.Hex("#E5403A") : line); b.MouseLeave += (s, e) => b.Background = Brushes.Transparent; b.MouseLeftButtonDown += (s, e) => e.Handled = true; b.MouseLeftButtonUp += (s, e) => { if (k == "\uE790") Looking(!looking); else if (close) Close(); else WindowState = WindowState.Minimized; }; UI.Put(sideBar, b, x, 12); x += 36; }
    }
    /// Another theme: the old picture stays for a moment and melts into the new one.
    void Redress(bool softly) {
        if (softly && ActualWidth > 0) { double z = 1.25; try { z = PresentationSource.FromVisual(this).CompositionTarget.TransformToDevice.M11; } catch { } veil.Visibility = Visibility.Collapsed; var b = new RenderTargetBitmap((int)(W * z), (int)(H * z), 96 * z, 96 * z, PixelFormats.Pbgra32); b.Render(root); veil.Source = b; veil.Visibility = Visibility.Visible; veilOn.Jump(1); veilOn.To = 0; veil.Opacity = 1; }
        Theme.Make(); Dress(); PaintLook(); foreach (var b in bubbles) b.Step(0); Wake();
    }
    public void FromFenn(string[] f) { bool d = f[1] == "1"; if (d == Theme.FennDark && f[2] == Theme.Accent && f[3] == Theme.FennBack) return; Theme.Fenn(d, f[2], f[3]); Redress(true); }

    // ---- the drives and the time ---------------------------------------------------
    static readonly double[] spans = { 24, 48, 72, 168, 720, 0 }; static readonly string[] spanNames = { "24 hours", "2 days", "3 days", "7 days", "30 days", "All files" };
    Border Chip(string t, bool on, Action a) {
        var x = UI.Text(t, 12.5, FontWeights.SemiBold, on ? Colors.White : ink); var b = new Border { Height = 28, CornerRadius = new CornerRadius(14), Padding = new Thickness(13, 5, 13, 0), Margin = new Thickness(3, 0, 3, 0), Cursor = Cursors.Hand, Child = x, Background = on ? (Brush)new LinearGradientBrush(Theme.Top, Theme.Deep, 90) : UI.Brush(dark ? Color.FromArgb(0x1A, 255, 255, 255) : Color.FromArgb(0x0F, 0, 0, 0)) };
        b.MouseEnter += (s, e) => b.Opacity = 0.85; b.MouseLeave += (s, e) => b.Opacity = 1; b.MouseLeftButtonDown += (s, e) => e.Handled = true; b.MouseLeftButtonUp += (s, e) => { e.Handled = true; a(); }; return b;
    }
    void Chips() {
        driveChips.Children.Clear(); if (drives.Length > 1) foreach (var d in drives) { string k = d; driveChips.Children.Add(Chip(d, d == drive, () => { if (drive == k) return; StopScan(); drive = k; since = false; if (hours != 0 && !spans.Contains(hours)) hours = 48; Chips(); Chart(); Fresh(); ScanSoon(); })); }
        driveChips.Measure(new Size(700, 40)); Canvas.SetLeft(driveChips, FieldW - 17 - driveChips.DesiredSize.Width);
        timeChips.Children.Clear(); for (int i = 0; i < spans.Length; i++) { double h = spans[i]; timeChips.Children.Add(Chip(spanNames[i], !since && hours == h, () => { since = false; hours = h; if (h == 0 && timed) { timed = false; laneOn.To = 0; Ways(); Wake(); } Out.Say("period|" + h.ToString("0", CultureInfo.InvariantCulture)); Chips(); Chart(); Fresh(); })); }
        if (since) timeChips.Children.Insert(0, Chip("Since " + When(Snap.Now - (long)(hours * 3600)), true, () => { }));
        timeChips.Measure(new Size(900, 40)); Canvas.SetLeft(timeChips, FieldW - 17 - timeChips.DesiredSize.Width);
    }
    static string When(long t) { var d = new DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc).AddSeconds(t).ToLocalTime(); int days = (DateTime.Now.Date - d.Date).Days; var en = CultureInfo.GetCultureInfo("en-GB"); return (days == 0 ? "today" : days == 1 ? "yesterday" : days < 7 ? d.ToString("dddd", en) : d.ToString("d MMM", en)) + " " + d.ToString("HH:mm", en); }

    // ---- reading and scanning --------------------------------------------------------
    int asked;
    void Fresh() {
        int me = ++asked; string d = drive; double h = hours; List<string> trail = here == null ? null : Trail(here);
        ThreadPool.QueueUserWorkItem(x => { Report r = null; try { r = Compare.Make(data, d, h); } catch (Exception e) { Out.Say("error|" + e.GetType().Name + " " + e.Message.Replace('\n', ' ')); } Dispatcher.BeginInvoke(new Action(() => { if (me == asked) Got(r, trail); })); });
    }
    static List<string> Trail(Grown g) { var o = new List<string>(); for (; g.Up != null; g = g.Up) o.Insert(0, g.Name); return o; }
    void Got(Report r, List<string> trail) {
        bool same = report != null && r != null && report.At == r.At && report.From == r.From && report.Mode == r.Mode && report.Root.Path == r.Root.Path; report = r;
        if (r == null) { free.Text = ""; long mine, size, f; if (Walk.GetDiskFreeSpaceEx(drive + "\\", out mine, out size, out f)) free.Text = Know.Size(f) + " free"; change.Text = ""; here = null; laying++; laid = null; Clear(); List(); Waiting(); return; }
        Words();
        var g = r.Root; if (trail != null && !same) foreach (var n in trail) { var k = g.Kids.FirstOrDefault(q => q.Name.Equals(n, StringComparison.OrdinalIgnoreCase)); if (k == null || !k.Dir) break; g = k; } else if (same && here != null && trail != null) foreach (var n in trail) { var k = g.Kids.FirstOrDefault(q => q.Name.Equals(n, StringComparison.OrdinalIgnoreCase)); if (k == null) break; g = k; }
        Show(g); Waiting(); Marks();
    }
    void Words() {
        var r = report; if (r == null) return;
        free.Text = Know.Size(r.Free) + " free"; long lost = r.FreeThen >= 0 ? r.FreeThen - r.Free : r.Root.Delta; string ago = since ? "since " + When(r.From) : "in the last " + (r.Hours <= 24 ? "24 hours" : Math.Round(r.Hours / 24) + " days");
        change.Text = r.Mode == "all" ? Know.Size(r.Total - r.Free) + " used of " + Know.Size(r.Total) : r.Mode == "dates" && r.FreeThen < 0 ? Know.Size(lost) + " of new files " + ago : Math.Abs(lost) < 50 << 20 ? "Nearly the same as " + (since ? When(r.From) : r.Hours <= 24 ? "24 hours ago" : Math.Round(r.Hours / 24) + " days ago") : Know.Size(lost) + (lost > 0 ? " less than " : " more than ") + (since ? When(r.From) : r.Hours <= 24 ? "24 hours ago" : Math.Round(r.Hours / 24) + " days ago");
        change.Foreground = UI.Brush(r.Mode == "all" ? soft : lost > 0 ? warm : good);
        status.Text = r.Mode == "all" ? "Everything on the drive right now. Click a bubble, double-click to look inside." : r.Mode == "exact" ? "Compared with " + When(r.From) + "." : r.FreeThen >= 0 ? Know.Size(r.FreeThen) + " were free then. New files go by their dates, as that was before Space Tracker was here." : "By the dates of the files, until Space Tracker has watched that long. What older files grew by isn\u2019t in it yet.";
    }
    void Marks() { var r = report; if (r != null && r.Mode != "all" && !dragging && line_.Count > 1) { if (r.From >= t0) Mark(r.From); } else if (mark != null) mark.Visibility = Visibility.Collapsed; }
    void Waiting() { bool nothing = bubbles.All(b => b.Gone || b.Hub || b.Dot) && !(timed && lane != null); wait.Text = !nothing ? "" : scanning ? "Looking at every file once. This takes a few seconds." : report == null ? "This drive couldn\u2019t be read." : report.Mode == "exact" ? "Nothing grew here." : "Nothing new here."; busy.To = scanning ? 1 : 0; again.Visibility = scanning ? Visibility.Collapsed : Visibility.Visible; if (report != null) again.ToolTip = "Last look: " + When(report.At); Wake(); }
    /// A look at a drive you have turned away from ends at once. It also ends when this window goes, however it goes: see "tied" in Main.
    volatile Process scanner; volatile bool stopped;
    void StopScan() { if (!scanning) return; stopped = true; try { var p = scanner; if (p != null) p.Kill(); } catch { } }
    /// Another choice on the plugin's page while the map is open.
    public void Watch(string list) { drives = list.Split(','); if (!drives.Contains(drive)) { StopScan(); drive = drives[0]; since = false; Chips(); Chart(); Fresh(); ScanSoon(); } else Chips(); }
    void ScanSoon() { if (Environment.GetEnvironmentVariable("FENN_SPACE_NOSCAN") == null && !Snap.Fresh(data, drive)) Scan(); }
    public void Scan() {
        if (scanning) return; scanning = true; stopped = false; scanner = null; string d = drive; string file = Path.Combine(data, "snaps", d.Substring(0, 1).ToUpperInvariant() + "-" + Snap.Now + ".gz"); Directory.CreateDirectory(Path.GetDirectoryName(file)); Waiting();
        ThreadPool.QueueUserWorkItem(x => {
            bool ok = false; try { using (var p = Process.Start(new ProcessStartInfo(Process.GetCurrentProcess().MainModule.FileName, "scan " + d + " \"" + file + "\" " + (Walk.Spins(d) ? "2 1" : "8 0") + " tied") { UseShellExecute = false, CreateNoWindow = true, RedirectStandardInput = true })) { scanner = p; if (stopped) p.Kill(); p.WaitForExit(); ok = p.ExitCode == 0; } } catch { } scanner = null; if (!ok) try { File.Delete(file + ".new"); } catch { }
            Dispatcher.BeginInvoke(new Action(() => { scanning = false; if (ok) Out.Say("scanned|" + d); if (d == drive && !stopped) { Chart(); Fresh(); } else ScanSoon(); Waiting(); }));
        });
    }

    // ---- the look of it: a panel with colours glowing in its corners --------------------------
    static Ellipse Haze(Color x, double a, double w, double h) { Func<double, Color> A = k => Color.FromArgb((byte)(255 * Math.Min(1, a) * k), x.R, x.G, x.B); return new Ellipse { Width = w, Height = h, IsHitTestVisible = false, Fill = new RadialGradientBrush(new GradientStopCollection { new GradientStop(A(1), 0), new GradientStop(A(0.62), 0.35), new GradientStop(A(0.2), 0.7), new GradientStop(A(0), 1) }) }; }
    void Backdrop() {
        frame_.Children.Clear(); frame_.Width = PanelW; frame_.Height = FieldH; frame_.IsHitTestVisible = false; var c = new Canvas { Width = PanelW, Height = FieldH, Background = UI.Brush(Theme.Field), Clip = new RectangleGeometry(new Rect(0, 0, PanelW, FieldH), 26, 26) }; double k = (dark ? 1 : 0.42) * Theme.Glow / 0.7; var hz = Theme.Haze;
        UI.Put(c, Haze(hz[0], 0.62 * k, 620, 460), -230, -210); UI.Put(c, Haze(hz[1], 0.50 * k, 420, 320), PanelW - 230, -170); UI.Put(c, Haze(hz[2], 0.50 * k, 560, 520), PanelW - 330, 70); UI.Put(c, Haze(hz[3], 0.46 * k, 520, 420), -200, FieldH - 210); UI.Put(c, Haze(hz[4], 0.22 * k, 620, 300), 180, FieldH - 130);
        double[] at = { 34, 60, 13, 58, 92, 7, 26, 118, 6, PanelW - 46, 64, 12, PanelW - 70, 92, 7, PanelW - 38, FieldH - 60, 17, PanelW - 74, FieldH - 40, 9, 44, FieldH - 52, 12, 78, FieldH - 34, 6, PanelW / 2 - 250, FieldH - 26, 7, PanelW / 2 + 210, 22, 6 };
        for (int i = 0; i + 2 < at.Length; i += 3) { var t = Theme.Dots[i / 3 % 5]; double d = at[i + 2] * 2; UI.Put(c, new Ellipse { Width = d, Height = d, StrokeThickness = 1, Stroke = UI.Brush(Color.FromArgb(dark ? (byte)0x8C : (byte)0x9C, t.R, t.G, t.B)), Fill = new RadialGradientBrush(Color.FromArgb(0x10, t.R, t.G, t.B), Color.FromArgb(dark ? (byte)0x4A : (byte)0x58, t.R, t.G, t.B)) }, at[i] - d / 2, at[i + 1] - d / 2); }
        frame_.Children.Add(c); frame_.Children.Add(new Border { Width = PanelW, Height = FieldH, CornerRadius = new CornerRadius(26), BorderThickness = new Thickness(1), BorderBrush = new LinearGradientBrush(Color.FromArgb(dark ? (byte)0x5C : (byte)0x40, dark ? Theme.Light.R : Theme.Deep.R, dark ? Theme.Light.G : Theme.Deep.G, dark ? Theme.Light.B : Theme.Deep.B), dark ? Color.FromArgb(0x24, 255, 255, 255) : Color.FromArgb(0x1C, 0, 0, 0), 60) });
    }
    void SideGlow() { sideGlow.Children.Clear(); double k = (dark ? 1 : 0.34) * Theme.Glow / 0.7; UI.Put(sideGlow, Haze(Theme.Haze[0], 0.44 * k, 460, 420), SideW - 250, -190); UI.Put(sideGlow, Haze(Theme.Haze[3], 0.24 * k, 460, 400), -260, H - 260); UI.Put(sideGlow, new Rectangle { Width = 1, Height = H, Fill = UI.Brush(line) }, 0, 0); }

    // ---- the bubbles -------------------------------------------------------------------
    int laying;
    /// Where everything goes is worked out on the side; what moves goes on moving meanwhile.
    void Show(Grown g) {
        here = g; Choose(null); Crumbs(); int me = ++laying; if (timed) { ShowLane(me); return; } ThreadPool.QueueUserWorkItem(x => { var watch_ = Stopwatch.StartNew(); var spots = Plan.Make(g, Compare.Pick(g, 12).Where(q => Math.Abs(q.Delta) >= 1 << 20).ToList(), PanelW, FieldH, HubR, false); if (Program.Testing) Out.Say("laid out|" + watch_.ElapsedMilliseconds + " ms, " + spots.Count);
            Dispatcher.BeginInvoke(new Action(() => { if (me != laying || here != g || report == null) return; laid = spots; Fill(spots); List(); Waiting(); })); });
    }
    // ---- the timeline
    /// Map or timeline: two small buttons in the corner.
    void Ways() {
        ways.Children.Clear(); double x = 0; var b0 = new Border { Width = 200, Height = 32, CornerRadius = new CornerRadius(16), Background = UI.Brush(dark ? Color.FromArgb(0x8C, 0x20, 0x20, 0x28) : Color.FromArgb(0xB4, 255, 255, 255)) }; UI.Put(ways, b0, x, 0);
        foreach (bool t in new[] { false, true }) { bool k = t, on = timed == t; var w = UI.Text(t ? "Timeline" : "Map", 12.5, FontWeights.SemiBold, on ? Colors.White : ink); w.HorizontalAlignment = HorizontalAlignment.Center; w.VerticalAlignment = VerticalAlignment.Center; w.Margin = new Thickness(0, 0, 0, 1); var b = new Border { Width = t ? 108 : 86, Height = 26, CornerRadius = new CornerRadius(13), Child = w, Cursor = Cursors.Hand, Background = on ? (Brush)new LinearGradientBrush(Theme.Top, Theme.Deep, 90) : Brushes.Transparent }; b.MouseLeftButtonDown += (s, e) => e.Handled = true; b.MouseLeftButtonUp += (s, e) => { e.Handled = true; Timed(k); }; UI.Put(ways, b, x + 3, 3); x += t ? 108 : 86; }
    }
    // A heap opens into its events: small bubbles on a plate above it, as long as the pointer stays near.
    readonly Border plate = new Border { CornerRadius = new CornerRadius(22), BorderThickness = new Thickness(1), Opacity = 0, Visibility = Visibility.Collapsed }; readonly Spring plateOn = new Spring(0, 0.26, 1); Lane.Heap tray; readonly Canvas amounts = new Canvas(); Rect trayAt; double awaySince = -1; readonly List<Bubble> loose = new List<Bubble>();
    void Spread(Bubble b) {
        var h = lane == null ? null : lane.Heaps.FirstOrDefault(q => q.S.G == b.G); if (h == null || h.Of.Count < 2) return; awaySince = -1; if (tray == h) return; Shut(); tray = h; var spots = new List<Spot>(); trayAt = Lane.Tray(h, PanelW, spots);
        plate.Width = trayAt.Width; plate.Height = trayAt.Height; Canvas.SetLeft(plate, trayAt.X); Canvas.SetTop(plate, trayAt.Y); plate.Background = UI.Brush(Color.FromArgb(0xF2, Theme.Mix(Theme.Field, Theme.Deep, dark ? 0.12 : 0.05).R, Theme.Mix(Theme.Field, Theme.Deep, dark ? 0.12 : 0.05).G, Theme.Mix(Theme.Field, Theme.Deep, dark ? 0.12 : 0.05).B)); plate.BorderBrush = UI.Brush(Color.FromArgb(0x5C, Theme.Light.R, Theme.Light.G, Theme.Light.B)); plate.Visibility = Visibility.Visible; plateOn.To = 1; int n = 0;
        foreach (var s in spots) { var x = new Bubble(s, Know.Change(s.G.Delta), dark, null, lines); x.X.Jump(b.X.X + (s.P.X - b.X.X) * 0.25); x.Y.Jump(b.Y.X + (s.P.Y - b.Y.X) * 0.25); x.X.Set(0.34, 1); x.Y.Set(0.34, 1); x.R.Set(0.36, 0.80); x.X.To = s.P.X; x.Y.To = s.P.Y; x.R.To = s.R; x.Op.To = 1; x.Ink.To = 1; x.Wait = 0.012 * n++; x.Root.Opacity = 0; bubbles.Add(x); loose.Add(x); field.Children.Add(x.Root); Panel.SetZIndex(x.Root, 4); if (chosen != null && chosen.G == s.G) { chosen = x; x.Chosen = true; } } Wake();
    }
    void Shut() { tray = null; awaySince = -1; plateOn.To = 0; foreach (var b in loose) if (!b.Gone) { b.Gone = true; b.Wait = 0; b.R.Set(0.20, 1); b.R.To = 0; b.Op.Set(0.14, 1); b.Op.To = 0; b.Ink.Set(0.10, 1); b.Ink.To = 0; b.Root.IsHitTestVisible = false; } loose.Clear(); Wake(); }
    /// Is the pointer still on the plate, on the heap or on the way between?
    void Near(Point p) { if (tray == null) return; var all = trayAt; all.Inflate(10, 8); bool on = all.Contains(p) || (p - tray.S.P).Length < tray.R + 10 || p.Y > trayAt.Bottom - 2 && p.Y < Lane.Row && Math.Abs(p.X - tray.X) < 34; if (on) awaySince = -1; else if (awaySince < 0) { awaySince = clock.Elapsed.TotalSeconds; Wake(); } }
    void Timed(bool on) {
        if (timed == on) return; if (tray != null) Shut(); timed = on; Choose(null); Ways(); laneOn.To = on ? 1 : 0; if (on && hours == 0) { hours = 720; Chips(); Chart(); Fresh(); Wake(); return; } if (report != null) Show(on ? report.Root : here ?? report.Root); Wake();
    }
    void ShowLane(int me) {
        string d = drive; double h = hours; var r = report; ThreadPool.QueueUserWorkItem(x => { Lane l = null; try { l = Lane.Make(data, d, h, PanelW, r.At, r.Free); } catch (Exception e) { Out.Say("error|timeline " + e.GetType().Name + " " + e.Message); }
            Dispatcher.BeginInvoke(new Action(() => { if (me != laying || !timed || l == null) return; lane = l; laid = l.Spots; DrawLane(); Fill(laid); LaneList(); Waiting(); })); });
    }
    void DrawLane() {
        laneView.Children.Clear(); if (lane == null) return; var l = lane; double w = PanelW, a = Lane.L, bot = Lane.Bottom; var tone = dark ? Theme.Mix(Theme.Deep, Theme.Light, 0.72) : Theme.Deep; double days = (l.T1 - l.T0) / 86400.0; var en = CultureInfo.GetCultureInfo("en-GB"); double step = days <= 1.1 ? 4 / 24.0 : days <= 2.1 ? 8 / 24.0 : days <= 3.2 ? 12 / 24.0 : days <= 8 ? 1 : days <= 16 ? 2 : 5;
        var t0 = new DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc).AddSeconds(l.T0).ToLocalTime(); for (var t = t0.Date; t < t0.AddDays(days); t = t.AddDays(step)) { double x = a + (w - 2 * a) * (t - t0).TotalDays / days; if (x < a + 4 || x > w - a - 16) continue; UI.Put(laneView, new Rectangle { Width = 1, Height = bot - 70, Fill = UI.Brush(dark ? Color.FromArgb(0x12, 255, 255, 255) : Color.FromArgb(0x12, 0, 0, 0)) }, x, 74); var n = UI.Text(t.Hour != 0 ? t.ToString("HH:mm", en) : days <= 8 ? t.ToString("ddd d", en) : t.ToString("d MMM", en), 11, FontWeights.Normal, soft); n.Width = 60; n.TextAlignment = TextAlignment.Center; UI.Put(laneView, n, x - 30, bot + 14); }
        var area = new PointCollection(l.Line) { new Point(w - a, bot + 8), new Point(a, bot + 8) }; laneView.Children.Add(new Polygon { Points = area, Fill = new LinearGradientBrush(Color.FromArgb(0x5C, Theme.Deep.R, Theme.Deep.G, Theme.Deep.B), Color.FromArgb(0x06, Theme.Deep.R, Theme.Deep.G, Theme.Deep.B), 90) }); laneView.Children.Add(new Polyline { Points = l.Line, Stroke = UI.Brush(tone), StrokeThickness = 2.2, StrokeLineJoin = PenLineJoin.Round });
        amounts.Children.Clear(); laneView.Children.Add(amounts); for (int i = 0; i < l.Heaps.Count; i++) { var h = l.Heaps[i]; double left = i == 0 ? 99 : h.X - l.Heaps[i - 1].X, right = i + 1 == l.Heaps.Count ? 99 : l.Heaps[i + 1].X - h.X; if (Math.Min(left, right) < 60) continue; var v = UI.Text(Know.Change(h.Net), 11, FontWeights.SemiBold, h.Net < 0 ? good : ink); v.Width = 70; v.TextAlignment = TextAlignment.Center; UI.Put(amounts, v, Math.Max(4, Math.Min(w - 74, h.X - 35)), Lane.Row - h.R - 20); }
        // How much was free at the start, and is now: small plates at the edges, off the line.
        if (l.Line.Count > 1 && l.High > 0) foreach (bool end in new[] { false, true }) { var p = l.Line[end ? l.Line.Count - 1 : 0]; double v = end && report != null ? report.Free : l.Low + (l.High - l.Low) * (bot - p.Y) / (bot - Lane.Top); var b = new Border { CornerRadius = new CornerRadius(9), Padding = new Thickness(8, 2, 8, 3), Background = UI.Brush(Color.FromArgb(0xD8, Theme.Field.R, Theme.Field.G, Theme.Field.B)), Child = UI.Text(Know.Size(v) + (end ? " free now" : " free"), 11.5, FontWeights.SemiBold, ink) }; b.Measure(new Size(200, 40)); double bw = b.DesiredSize.Width, x0 = end ? w - 12 - bw : 12, reach = end ? x0 - 4 : x0 + bw + 4; var near = l.Line.Where(q => end ? q.X >= reach : q.X <= reach).ToList(); double under = near.Count == 0 ? p.Y : near.Max(q => q.Y); UI.Put(laneView, b, x0, Math.Min(bot - 14, under + 8)); }
    }
    static string Span(long a, long b) { if (b - a < 1200) return When(b); var x = When(a); var y = When(b); return x.Substring(0, x.LastIndexOf(' ')) == y.Substring(0, y.LastIndexOf(' ')) ? x + " to " + y.Substring(y.LastIndexOf(' ') + 1) : x + " to " + y; }
    /// The same beside it, newest first.
    readonly TranslateTransform laneList = new TranslateTransform(); readonly Spring laneRoll = new Spring(0, 0.26, 1) { Scale = 40 }; double laneFull;
    void LaneList() {
        listView.Children.Clear(); rows.Clear(); if (lane == null) return; double y = 62; laneRoll.Jump(0); var h = UI.Text("When it filled up", 17, FontWeights.Bold, ink); h.FontFamily = UI.Big; UI.Put(listView, h, 24, y); string day = ""; var inner = new Canvas { RenderTransform = laneList }; var window = new Canvas { Width = SideW, Height = H - 108, ClipToBounds = true, Background = Brushes.Transparent }; window.Children.Add(inner); UI.Put(listView, window, 0, 96); window.MouseWheel += (s, e) => { laneRoll.To = Math.Max(0, Math.Min(laneFull - window.Height, laneRoll.To - e.Delta * 0.6)); Wake(); }; y = 2;
        foreach (var e in lane.Events.OrderByDescending(e => e.At)) {
            string when = When(e.At), d = when.Substring(0, when.LastIndexOf(' ')), t = when.Substring(when.LastIndexOf(' ') + 1); if (d != day) { day = d; if (y > 10) y += 6; UI.Put(inner, UI.Text(char.ToUpperInvariant(d[0]) + d.Substring(1), 12, FontWeights.SemiBold, soft), 24, y); y += 21; }
            var g = e.G; var c = new Canvas(); var b = new Border { Width = SideW - 28, Height = 32, CornerRadius = new CornerRadius(10), Background = Brushes.Transparent, Child = c, Cursor = Cursors.Hand }; rows.Add(new KeyValuePair<Border, Grown>(b, g)); var tone = Bubble.Tone(g); UI.Put(c, UI.Text(t, 12, FontWeights.Normal, soft), 10, 8); UI.Put(c, new Ellipse { Width = 10, Height = 10, Fill = g.Delta < 0 ? (Brush)Brushes.Transparent : new LinearGradientBrush(tone[0], tone[1], 90), Stroke = g.Delta < 0 ? UI.Brush(good) : null, StrokeThickness = 1.6 }, 52, 11);
            var v = UI.Text(Know.Change(g.Delta), 13, FontWeights.SemiBold, g.Delta < 0 ? good : ink); v.Measure(new Size(200, 40)); UI.Put(c, v, SideW - 28 - 12 - v.DesiredSize.Width, 7); var n = UI.Text(g.Title, 13, FontWeights.Normal, ink); n.Width = Math.Max(20, SideW - 28 - 72 - v.DesiredSize.Width - 20); n.TextTrimming = TextTrimming.CharacterEllipsis; UI.Put(c, n, 70, 7);
            b.MouseEnter += (s, q) => { var z = bubbles.FirstOrDefault(x => x.G == g && !x.Gone); if (z != null) z.Over = true; Hover(z); }; b.MouseLeave += (s, q) => { foreach (var x in bubbles) if (x.G == g) x.Over = false; Hover(null); }; b.MouseLeftButtonDown += (s, q) => { q.Handled = true; var z = bubbles.FirstOrDefault(x => x.G == g && !x.Gone); if (z == null) { var heap = lane.Heaps.FirstOrDefault(x => x.Of.Any(v2 => v2.G == g)); var hb = heap == null ? null : bubbles.FirstOrDefault(x => x.G == heap.S.G && !x.Gone); if (hb != null) { Spread(hb); z = bubbles.FirstOrDefault(x => x.G == g && !x.Gone); } } if (z != null) { z.Over = false; Press(z, 1); } }; UI.Put(inner, b, 14, y); y += 33;
        }
        laneFull = Math.Max(H - 108, y + 14);
        if (lane.Events.Count == 0) UI.Put(listView, Say("Nothing big happened in this time.", 13, FontWeights.Normal, soft, SideW - 48, TextAlignment.Left), 24, 100);
    }
    /// From the timeline into the map, right at that thing.
    void OnMap(Grown g) { var to = report.Root; foreach (var part in g.Path.Substring(2).Split(new[] { '\\' }, StringSplitOptions.RemoveEmptyEntries)) { var k = to.Kids.FirstOrDefault(q => q.Dir && q.Name.Equals(part, StringComparison.OrdinalIgnoreCase)); if (k == null) break; to = k; } while (to.Up != null && (Know.Box(to.Path) || to.Kids.Count == 0)) to = to.Up; here = to; Timed(false); }

    const double HubR = 64;
    void Clear() { foreach (var b in bubbles) Leave(b); center = null; Wake(); }
    static bool Within(string p, string up) { return p.Equals(up, StringComparison.OrdinalIgnoreCase) || p.StartsWith(up + "\\", StringComparison.OrdinalIgnoreCase); }
    void Fill(List<Spot> spots) {
        bool all = report.Mode == "all"; if (spots.Count == 0) spots.Add(new Spot { G = here, R = HubR, P = new Point(PanelW / 2, FieldH / 2) }); 
        var old = bubbles.Where(b => !b.Gone).ToList(); var made = new Dictionary<Spot, Bubble>(); int n = 0; var was = center;
        foreach (var s in spots) {
            Bubble from = s.From == null ? null : made[s.From]; bool mid_ = s.From == null && !s.Dot; string words = s.Dot ? "" : mid_ ? here.Up == null ? Know.Size(report.Free) + " free" : all ? Know.Size(here.Size) : Know.Change(here.Delta) : all ? Know.Size(s.G.Size) : Know.Change(s.G.Delta);
            // What was there already moves on from where it is: the bubble you open becomes the centre, and the centre you leave a bubble again.
            if (s.Lone) continue; Bubble b = s.Dot ? old.FirstOrDefault(q => q.Dot && q.G.Path == s.G.Path) : mid_ ? old.Where(q => q.G.Special == "" && (Within(here.Path, q.G.Path) || q.Hub && here.Up == null && q.G.Up == null)).OrderByDescending(q => q.G.Path.Length).FirstOrDefault() : old.FirstOrDefault(q => q.G.Path == s.G.Path && q.G.Special == s.G.Special && !q.Hub && !q.Dot && (s.G.Special == "" || q.G.Name == s.G.Name));
            if (b == null && s.From != null && !timed && was != null && old.Contains(was) && s.G.Special == "" && was.G.Up != null && Within(was.G.Path, s.G.Path)) b = was;
            var x = new Bubble(s, words, dark, from, lines); made[s] = x;
            if (b != null) { old.Remove(b); x.X.Jump(b.X.X); x.Y.Jump(b.Y.X); x.R.Jump(b.R.X); x.Op.Jump(1); x.Glow.Jump(b.Glow.X); if (b.Hub == x.Hub && b.G.Path == x.G.Path) x.Ink.Jump(b.Ink.X); b.Remove(field, lines); bubbles.Remove(b); }
            else { var o = from == null ? new Point(s.P.X, s.P.Y) : new Point(from.X.X, from.Y.X); x.X.Jump(o.X + (s.P.X - o.X) * 0.3); x.Y.Jump(o.Y + (s.P.Y - o.Y) * 0.3); x.Wait = mid_ ? 0 : 0.05 + 0.020 * n++ + (s.Small ? 0.10 : 0); x.Root.Opacity = 0; }
            x.X.To = s.P.X; x.Y.To = s.P.Y; x.R.To = s.R; x.Op.To = 1; x.Ink.To = 1; if (mid_) center = x; bubbles.Add(x); field.Children.Add(x.Root); Panel.SetZIndex(x.Root, x.Hub ? 1 : 0);
        }
        if (timed) center = null; if (tray != null) Shut(); foreach (var b in old) Leave(b); Wake();
    }
    void Leave(Bubble b) { b.Gone = true; b.Wait = 0; b.R.Set(0.30, 1); b.R.To = 0; b.Op.To = 0; b.Ink.Set(0.12, 1); b.Ink.To = 0; b.Root.IsHitTestVisible = false; foreach (var q in bubbles) if (q.From == b && !q.Gone) Leave(q); }
    public void Hover(Bubble b) { if (b != null && timed && b.G.Special == "many") Spread(b); if (b != null) Panel.SetZIndex(b.Root, 2); foreach (var q in bubbles) if (q != b) Panel.SetZIndex(q.Root, q.Lone ? 4 : q.Hub ? 1 : 0); if (b != null && b.Lone) Panel.SetZIndex(b.Root, 4); Tag(b); foreach (var q in rows) q.Key.Background = b != null && q.Value == b.G ? UI.Brush(line) : Brushes.Transparent; Wake(); }
    /// The name of a bubble that is too small to carry it.
    void Tag(Bubble b) {
        if (b == null || !b.Nameless) { tagOn.To = 0; return; } tagged = b; var p = new StackPanel { Orientation = Orientation.Horizontal }; p.Children.Add(UI.Text(b.G.Title, 12.5, FontWeights.SemiBold, Colors.White)); var v = UI.Text(report.Mode == "all" ? Know.Size(b.G.Size) : Know.Change(b.G.Delta), 12.5, FontWeights.Normal, Color.FromArgb(0xB8, 255, 255, 255)); v.Margin = new Thickness(8, 0, 0, 0); p.Children.Add(v); tag.Child = p; tag.Measure(new Size(500, 60)); tagOn.To = 1; Wake();
    }
    public void Press(Bubble b, int clicks) { if (b.Gone) return; if (b.Hub) { if (here != null && here.Up != null) Up(); else Choose(null); return; } if (timed) { if (b.G.Special == "many") { Spread(b); return; } if (clicks >= 2 && b.G.Special == "") OnMap(b.G); else Choose(chosen == b ? null : b); return; } if (clicks >= 2 || chosen == b && b.G.Dir) { if (Inside(b.G)) Into(b); } else Choose(chosen == b ? null : b); }
    static bool Inside(Grown g) { return g.Dir && g.Special == "" && g.Kids.Count > 0 && !g.Gone; }
    void Into(Bubble b) { b.Over = false; Show(Compare.Deep(b.G)); }
    void Up() { if (here == null || here.Up == null) return; var g = here.Up; while (g.Up != null && Know.Box(g.Path)) g = g.Up; while (g.Up != null && Compare.Deep(g) == here) g = g.Up; if (g.Up != null && Know.Box(g.Path)) g = report.Root; Show(g); }
    void Choose(Bubble b) { if (chosen != null) chosen.Chosen = false; chosen = b; if (b != null) { b.Chosen = true; Info(b.G); if (looking) Looking(false); } info.To = b == null ? 0 : 1; Wake(); }

    void Crumbs() {
        crumbs.Children.Clear(); if (timed) { UI.Put(crumbs, UI.Text("What filled up drive " + drive.Substring(0, 1) + ", and when", 13.5, FontWeights.SemiBold, ink), 4, 6); return; } if (here == null || here.Up == null) return; var way = new List<Grown>(); for (var g = here; g != null; g = g.Up) if (g.Up == null || !Know.Box(g.Path)) way.Insert(0, g); if (way.Count > 4) way.RemoveRange(1, way.Count - 4);
        var backTo = UI.Text("\uE72B", 12, FontWeights.Normal, ink); backTo.FontFamily = UI.Glyphs; backTo.HorizontalAlignment = HorizontalAlignment.Center; backTo.VerticalAlignment = VerticalAlignment.Center; var bb = new Border { Width = 28, Height = 28, CornerRadius = new CornerRadius(14), Background = UI.Brush(dark ? Color.FromArgb(0x1F, 255, 255, 255) : Color.FromArgb(0x12, 0, 0, 0)), Child = backTo, Cursor = Cursors.Hand }; bb.MouseLeftButtonDown += (s, e) => e.Handled = true; bb.MouseLeftButtonUp += (s, e) => { e.Handled = true; Up(); }; UI.Put(crumbs, bb, 0, 0);
        double x = 40; for (int i = 0; i < way.Count; i++) { var g = way[i]; bool end = i == way.Count - 1; var t = Link(g.Title, () => { if (g != here) Show(g); }); t.Foreground = UI.Brush(end ? ink : soft); t.FontWeight = end ? FontWeights.SemiBold : FontWeights.Normal; t.MaxWidth = 210; t.TextTrimming = TextTrimming.CharacterEllipsis; t.Measure(new Size(210, 40)); UI.Put(crumbs, t, x, 5); x += t.DesiredSize.Width + 8; if (!end) { var c = UI.Text("\uE76C", 9, FontWeights.Normal, soft); c.FontFamily = UI.Glyphs; UI.Put(crumbs, c, x, 10); x += 17; } }
    }

    // ---- the side: a list, or what you chose --------------------------------------------
    readonly List<KeyValuePair<Border, Grown>> rows = new List<KeyValuePair<Border, Grown>>();
    void List() {
        listView.Children.Clear(); rows.Clear(); if (report == null) return; bool all = report.Mode == "all"; var l = bubbles.Where(b => !b.Gone && !b.Hub && !b.Small).Select(b => b.G).ToList(); double y = 62;
        var grew = l.Where(g => g.Delta > 0).OrderByDescending(g => g.Special == "rest" ? -1 : g.Delta).ToList(); var less = l.Where(g => g.Delta < 0).OrderBy(g => g.Special == "rest" ? 1 : g.Delta).ToList(); int most = less.Count > 0 ? 9 : 13; double top = l.Count == 0 ? 1 : l.Max(g => Math.Abs((double)g.Delta));
        foreach (var part in new[] { grew, less }) {
            if (part.Count == 0) continue; var t = UI.Text(part == less ? "Got smaller" : all ? "Biggest" : report.Mode == "dates" && report.FreeThen < 0 ? "New" : "Grew", 17, FontWeights.Bold, ink); t.FontFamily = UI.Big; UI.Put(listView, t, 24, y); y += 32;
            foreach (var g in part.Take(part == less ? 3 : most)) {
                var k = g; var c = new Canvas(); var b = new Border { Width = SideW - 28, Height = 42, CornerRadius = new CornerRadius(12), Background = Brushes.Transparent, Child = c, Cursor = Cursors.Hand }; rows.Add(new KeyValuePair<Border, Grown>(b, g)); var tone = Bubble.Tone(g);
                UI.Put(c, new Ellipse { Width = 10, Height = 10, Fill = g.Delta < 0 ? (Brush)Brushes.Transparent : new LinearGradientBrush(tone[0], tone[1], 90), Stroke = g.Delta < 0 ? UI.Brush(good) : null, StrokeThickness = 1.6 }, 10, 11);
                var v = UI.Text(all ? Know.Size(g.Size) : Know.Change(g.Delta), 13, FontWeights.SemiBold, g.Delta < 0 ? good : ink); v.Measure(new Size(200, 40)); UI.Put(c, v, SideW - 28 - 12 - v.DesiredSize.Width, 7); var n = UI.Text(g.Title, 13, FontWeights.Normal, ink); n.Width = Math.Max(20, SideW - 28 - 30 - v.DesiredSize.Width - 22); n.TextTrimming = TextTrimming.CharacterEllipsis; UI.Put(c, n, 30, 7);
                double full = SideW - 28 - 42; UI.Put(c, new Border { Width = full, Height = 3, CornerRadius = new CornerRadius(1.5), Background = UI.Brush(line) }, 30, 31); UI.Put(c, new Border { Width = Math.Max(3, full * Math.Abs(g.Delta) / top), Height = 3, CornerRadius = new CornerRadius(1.5), Background = g.Delta < 0 ? (Brush)UI.Brush(good) : new LinearGradientBrush(tone[0], tone[1], 0) }, 30, 31);
                b.MouseEnter += (s, e) => { var q = bubbles.FirstOrDefault(z => z.G == k && !z.Gone); if (q != null) q.Over = true; Hover(q); }; b.MouseLeave += (s, e) => { foreach (var q in bubbles) if (q.G == k) q.Over = false; Hover(null); };
                b.MouseLeftButtonDown += (s, e) => { e.Handled = true; var q = bubbles.FirstOrDefault(z => z.G == k && !z.Gone); if (q != null) { q.Over = false; Press(q, e.ClickCount); } }; UI.Put(listView, b, 14, y); y += 43;
            }
            y += 14;
        }
    }
    void Info(Grown g) {
        infoView.Children.Clear(); bool all = report.Mode == "all" && !timed; int may = g.Special != "" || g.Gone || timed && g.Dir ? 0 : Know.May(g.Path, data); var adv = Know.Advice(g.Path, g.Special); double y = 56; var tone = Bubble.Tone(g); var en = CultureInfo.InvariantCulture; double w = SideW - 48, y0 = y;
        var bk = Link("\u2039  List", () => Choose(null)); UI.Put(infoView, bk, 24, 20);
        double mid = SideW / 2; UI.Put(infoView, Haze(tone[1], (dark ? 0.75 : 0.45) * Theme.Glow / 0.7, 190, 190), mid - 95, y - 58); UI.Put(infoView, new Ellipse { Width = 74, Height = 74, Fill = new RadialGradientBrush(Color.FromArgb(0xD0, tone[1].R, tone[1].G, tone[1].B), tone[1]), Stroke = UI.Brush(tone[0]), StrokeThickness = 1.6 }, mid - 37, y); UI.Put(infoView, new Ellipse { Width = 48, Height = 48, Fill = UI.Brush(Color.FromArgb(0x55, 8, 8, 16)) }, mid - 24, y + 13);
        var sign = UI.Text(Bubble.Sign(g), 22, FontWeights.Normal, Colors.White); sign.FontFamily = UI.Glyphs; sign.Width = 48; sign.TextAlignment = TextAlignment.Center; UI.Put(infoView, sign, mid - 24, y + 25); Pics.Get(g, b => { sign.Visibility = Visibility.Collapsed; var im = new Image { Source = b, Width = 34, Height = 34, IsHitTestVisible = false }; RenderOptions.SetBitmapScalingMode(im, BitmapScalingMode.HighQuality); UI.Put(infoView, im, mid - 17, y0 + 20); });
        var t = Say(g.Title, 19, FontWeights.Bold, ink, w, TextAlignment.Center); t.MaxHeight = 54; t.TextTrimming = TextTrimming.CharacterEllipsis; t.LineHeight = 25; t.Measure(new Size(w, 60)); UI.Put(infoView, t, 24, y += 86); y += Math.Min(54, t.DesiredSize.Height) + 2;
        var was = InBin.Of(g.Path); if (g.Special == "" && !(was != null && !was.Known)) { var p = Say(was != null ? "Was in " + Short(Path.GetDirectoryName(was.Path)) : Short(g.Path), 12, FontWeights.Normal, soft, w, TextAlignment.Center); p.ToolTip = was != null ? was.Path : g.Path; p.IsHitTestVisible = true; p.Background = Brushes.Transparent; p.MaxHeight = 50; p.Measure(new Size(w, 60)); UI.Put(infoView, p, 24, y); y += Math.Min(50, p.DesiredSize.Height) + 4; }
        var d = Say(all ? Know.Size(g.Size) : Know.Change(g.Delta), 32, FontWeights.Bold, g.Delta < 0 && !all ? good : ink, w, TextAlignment.Center); UI.Put(infoView, d, 24, y); y += 52;
        Action<string, string> fact = (a, b) => { UI.Put(infoView, UI.Text(a, 12.5, FontWeights.Normal, soft), 24, y); var v = UI.Text(b, 12.5, FontWeights.SemiBold, ink); v.Measure(new Size(300, 40)); UI.Put(infoView, v, SideW - 24 - v.DesiredSize.Width, y); y += 23; };
        if (!all && g.Special != "rest" && !(g.Special == "small") && !(timed && (g.Dir || g.Special != ""))) fact(g.Gone ? "Now" : "Size now", g.Gone ? "gone" : Know.Size(g.Size)); var ev = timed && lane != null ? lane.Events.FirstOrDefault(q => q.G == g) : null; if (ev != null) { string span = Span(ev.From, ev.To); fact("When", span); } if (was != null && was.Gone > 0) fact("Deleted", When(was.Gone)); if (g.Created > 0) fact("Created", When(g.Created)); if (g.Changed > 0 && !g.Gone) fact("Last changed", When(g.Changed)); y += 6;
        if (Inside(g)) { foreach (var k in (timed ? g.Kids.OrderByDescending(q => Math.Abs(q.Delta)).ToList() : Compare.Pick(g, 4)).Where(q => q.Special != "rest").Take(timed ? 6 : 4)) { var v = UI.Text(all ? Know.Size(k.Size) : Know.Change(k.Delta), 12.5, FontWeights.Normal, soft); v.Measure(new Size(200, 40)); UI.Put(infoView, v, SideW - 24 - v.DesiredSize.Width, y); var n = UI.Text(k.Title, 12.5, FontWeights.SemiBold, ink); n.Width = w - v.DesiredSize.Width - 52; n.TextTrimming = TextTrimming.CharacterEllipsis; var kt = Bubble.Tone(k); var row = new Border { Width = w, Height = 30, CornerRadius = new CornerRadius(15), Background = UI.Brush(dark ? Color.FromArgb(0x12, 255, 255, 255) : Color.FromArgb(0x0B, 40, 30, 90)) }; infoView.Children.Insert(infoView.Children.IndexOf(v), row); Canvas.SetLeft(row, 24); Canvas.SetTop(row, y); Canvas.SetLeft(v, SideW - 24 - 13 - v.DesiredSize.Width); Canvas.SetTop(v, y + 6); UI.Put(infoView, new Ellipse { Width = 14, Height = 14, Fill = UI.Brush(Color.FromArgb(0x90, kt[1].R, kt[1].G, kt[1].B)), Stroke = UI.Brush(kt[0]), StrokeThickness = 1.2 }, 32, y + 8); UI.Put(infoView, n, 54, y + 6); y += 36; } y += 6; }
        y += 2; string words = adv[0] != "" ? adv[0] : g.Gone ? "It is no longer there." : Care(g, may); if (words != "") { var b = new Border { Width = w, CornerRadius = new CornerRadius(14), Background = UI.Brush(dark ? Color.FromArgb(0x12, 255, 255, 255) : Color.FromArgb(0x0A, 0, 0, 0)), Padding = new Thickness(13, 10, 13, 11), Child = Say(words, 12.5, FontWeights.Normal, soft, w - 26, TextAlignment.Left) }; b.Measure(new Size(w, 400)); UI.Put(infoView, b, 24, y); y += b.DesiredSize.Height + 14; }
        double by = H - 26; Action<Border> put = b => { b.Width = w; b.MinWidth = 0; by -= 36; UI.Put(infoView, b, 24, by); by -= 9; };
        if (may > 0) { var b = Button("Delete\u2026", false, () => Ask(g)); ((TextBlock)b.Child).Foreground = UI.Brush(dark ? UI.Hex("#FF7A73") : UI.Hex("#D3342E")); put(b); }
        else if (adv[1] == "bin") { long n; long held = Trash.Held(drive, out n); if (n > 0) { var b = Button("Empty the Recycle Bin\u2026", false, AskEmpty); ((TextBlock)b.Child).Foreground = UI.Brush(dark ? UI.Hex("#FF7A73") : UI.Hex("#D3342E")); put(b); } }
        else if (adv[1] != "") put(Button(adv[1], false, () => Start(adv[2], "")));
        if (g.Special == "" && !g.Gone && Know.Kind(g.Path) == 6) put(Button("Open the Recycle Bin", false, () => Start("explorer.exe", "shell:RecycleBinFolder"))); else if (g.Special == "" && !g.Gone) put(Button("Show in its folder", false, () => { if (!Trash.There(g.Path)) { Toast("It isn\u2019t there any more.", null, null); return; } Start("explorer.exe", "/select,\"" + g.Path + "\""); }));
        if (timed && g.Special == "") put(Button("Show on the map", true, () => OnMap(g))); else if (Inside(g)) put(Button("Look inside", true, () => { if (chosen != null) Into(chosen); }));
    }
    static string Short(string p) { string me = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile); if (p.StartsWith(me + "\\", StringComparison.OrdinalIgnoreCase)) p = "~" + p.Substring(me.Length); return (p.Length > 96 ? p.Substring(0, 40) + " \u2026 " + p.Substring(p.Length - 48) : p).Replace("\\", "\\\u200B"); }
    string Care(Grown g, int may) {
        string p = g.Path.ToLowerInvariant(); if (p.Contains("\\onedrive\\")) return "This is in OneDrive: deleting it here deletes it there and on your other devices too.";
        if (may == 0) return g.Dir && Know.Named(g.Path) ? "Look inside and choose what can go." : "This can\u2019t be deleted from here."; if (may == 1) return "An app keeps this for itself. Without it the app may lose settings, logins or files, or stop working."; return Know.Kind(g.Path) == 2 ? "Temporary or cached: programs make it again when they need it. Close the program it belongs to first." : "";
    }
    static void Start(string what, string with) { if (Program.Testing) { Out.Say("would|start|" + what + "|" + with); return; } try { Process.Start(new ProcessStartInfo(what, with) { UseShellExecute = true }); } catch { Self.Toast("Windows couldn\u2019t open that.", null, null); } }

    // ---- deleting, with your yes -----------------------------------------------------------
    void Sheet(string title, string words, string yes, Action act) {
        sheet.Children.Clear(); var c = new Canvas(); double w = 430; var t = Say(title, 19, FontWeights.Bold, ink, w - 56, TextAlignment.Left); t.LineHeight = 26; t.Measure(new Size(w - 56, 200)); var x = Say(words, 13.5, FontWeights.Normal, soft, w - 56, TextAlignment.Left); x.Measure(new Size(w - 56, 400)); double h = 26 + t.DesiredSize.Height + 8 + x.DesiredSize.Height + 24 + 36 + 26;
        UI.Put(c, t, 28, 26); UI.Put(c, x, 28, 34 + t.DesiredSize.Height); card_ = new Border { Width = w, Height = h, CornerRadius = new CornerRadius(24), Background = UI.Brush(dark ? UI.Hex("#2E2E33") : Colors.White), Child = c, RenderTransformOrigin = new Point(0.5, 0.5), RenderTransform = new ScaleTransform(1, 1) }; UI.Put(sheet, card_, (W - w) / 2, (H - h) / 2);
        var ok = Button(yes, true, () => { Unask(); act(); }); ok.Background = UI.Brush(UI.Hex("#E0453E")); ok.Measure(new Size(400, 60)); UI.Put(c, ok, w - 28 - ok.DesiredSize.Width, h - 62); var no = Button("Cancel", false, Unask); no.Measure(new Size(400, 60)); UI.Put(c, no, w - 28 - ok.DesiredSize.Width - 10 - no.DesiredSize.Width, h - 62);
        sheet.Visibility = Visibility.Visible; sheet.IsHitTestVisible = true; sheetOn.To = 1; Wake();
    }
    void Unask() { sheetOn.To = 0; sheet.IsHitTestVisible = false; Wake(); }
    void Ask(Grown g) {
        int may = g.Special != "" || g.Gone ? 0 : Know.May(g.Path, data); if (may == 0) return; if (!Trash.There(g.Path)) { Toast("It isn\u2019t there any more.", null, null); Scan(); return; }
        string care = Care(g, may), name = g.Title.Length > 60 ? g.Title.Substring(0, 57) + "\u2026" : g.Title;
        Sheet("Move \u201C" + name + "\u201D to the Recycle Bin?", (g.Dir ? "The whole folder with everything in it, " + Know.Size(g.Size) + " in all, not only what is new. " : Know.Size(g.Size) + ". ") + (care == "" ? "" : care + " ") + "The space comes back when you empty the bin.", "Move to the Recycle Bin", () => Delete(g));
    }
    void Delete(Grown g) {
        string path = g.Path; if (Know.May(path, data) == 0) return; IntPtr owner = new WindowInteropHelper(this).Handle; Toast("Moving it\u2026", null, null);
        var t = new Thread(() => { bool ok = false; string why = ""; try { ok = Trash.Move(path, owner); } catch (Exception e) { why = e.GetType().Name; } Dispatcher.BeginInvoke(new Action(() => {
            if (ok) { Out.Say("deleted|" + Out.E64(path) + "|" + g.Size); foreach (var q in bubbles) if (q.G == g) { Leave(q); q.R.Set(0.24, 1); } Choose(null); Without(g); List(); Toast("In the Recycle Bin. " + Know.Size(g.Size) + " come back when you empty it.", "Empty it\u2026", AskEmpty); Waiting(); }
            else { Toast(Trash.There(path) ? "Not deleted, or not all of it. A program may still be using it." : "It isn\u2019t there any more.", null, null); Scan(); }
        })); }) { IsBackground = true }; t.SetApartmentState(ApartmentState.STA); t.Start();
    }
    static void Without(Grown g) { for (var u = g.Up; u != null; u = u.Up) { u.Delta -= g.Delta; u.Size -= g.Size; } if (g.Up != null) g.Up.Kids.Remove(g); }
    void AskEmpty() {
        long n, held = Trash.Held(drive, out n); if (n == 0) { Toast("The Recycle Bin is empty already.", null, null); return; }
        Sheet("Empty the Recycle Bin of " + drive + "?", "Everything in it goes, not only what you deleted here: " + (n == 1 ? "1 item" : n + " items") + ", " + Know.Size(held) + ". This can\u2019t be undone.", "Empty it for good", () => {
            if (Program.Testing) { Out.Say("would|empty|" + drive); return; } var o = new WindowInteropHelper(this).Handle; string d = drive; Toast("Emptying the bin\u2026", null, null);
            var t = new Thread(() => { bool ok = Trash.Empty(d, o); Dispatcher.BeginInvoke(new Action(() => { if (ok) Out.Say("emptied|" + d); Toast(ok ? Know.Size(held) + " free again." : "Windows couldn\u2019t empty all of it.", null, null); Scan(); })); }) { IsBackground = true }; t.SetApartmentState(ApartmentState.STA); t.Start(); });
    }
    void Toast(string words, string button, Action act) {
        var p = new StackPanel { Orientation = Orientation.Horizontal }; p.Children.Add(UI.Text(words, 13, FontWeights.SemiBold, Colors.White)); if (button != null) { var l = Link(button, () => { toastTill = 0; act(); Wake(); }); l.Foreground = UI.Brush(Theme.Light); l.FontWeight = FontWeights.SemiBold; l.Margin = new Thickness(16, 0, 0, 0); p.Children.Add(l); }
        toast.Child = p; toast.Visibility = Visibility.Visible; toast.Measure(new Size(900, 80)); Canvas.SetLeft(toast, (FieldW - toast.DesiredSize.Width) / 2); toastOn.To = 1; toastTill = clock.Elapsed.TotalSeconds + (button != null ? 9 : 4); Wake();
    }

    // ---- the free space over time ------------------------------------------------------------
    List<KeyValuePair<long, long>> line_ = new List<KeyValuePair<long, long>>(); Canvas mark; long t0, t1; bool dragging;
    void Chart() {
        line_ = new List<KeyValuePair<long, long>>(); string f = Path.Combine(data, "free-" + drive.Substring(0, 1).ToUpperInvariant() + ".txt");
        try { if (File.Exists(f)) foreach (var l in File.ReadAllLines(f)) { var p = l.Split(' '); long a, b; if (p.Length == 2 && long.TryParse(p[0], out a) && long.TryParse(p[1], out b)) line_.Add(new KeyValuePair<long, long>(a, b)); } } catch { }
        long mine, size, now; if (Walk.GetDiskFreeSpaceEx(drive + "\\", out mine, out size, out now)) line_.Add(new KeyValuePair<long, long>(Snap.Now, now)); line_ = line_.OrderBy(x => x.Key).ToList(); chart.Children.Clear(); mark = null;
        chart.MouseLeftButtonDown -= Down; chart.MouseMove -= Drag; chart.MouseLeftButtonUp -= Lift; double w = FieldW - Left0 - 24;
        if (line_.Count < 2 || line_[line_.Count - 1].Key - line_[0].Key < 1800) { UI.Put(chart, new Border { Width = w, Height = 60, CornerRadius = new CornerRadius(16), Background = UI.Brush(dark ? Color.FromArgb(0x0C, 255, 255, 255) : Color.FromArgb(0x08, 0, 0, 0)), Child = new TextBlock { Text = "Your free space over time will be drawn here, from now on.", FontSize = 13, Foreground = UI.Brush(soft), FontFamily = UI.Font, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center } }, Left0, 16); return; }
        t1 = line_[line_.Count - 1].Key; t0 = Math.Max(line_[0].Key, t1 - 30 * 86400L); var show = line_.Where(x => x.Key >= t0).ToList(); var edge = line_.LastOrDefault(x => x.Key < t0); if (edge.Key > 0) show.Insert(0, new KeyValuePair<long, long>(t0, edge.Value)); double lo = show.Min(x => (double)x.Value), hi = show.Max(x => (double)x.Value), pad = Math.Max((hi - lo) * 0.18, 1L << 30); lo = Math.Max(0, lo - pad); hi += pad;
        Func<long, double> X = t => Left0 + w * (t - t0) / Math.Max(1.0, t1 - t0), Y = v => 8 + (ChartH - 8) * (1 - (v - lo) / (hi - lo)); var pts = new PointCollection(); foreach (var p in show) { if (pts.Count > 0) pts.Add(new Point(X(p.Key), pts[pts.Count - 1].Y)); pts.Add(new Point(X(p.Key), Y(p.Value))); }
        var area = new PointCollection(pts) { new Point(X(t1), ChartH), new Point(Left0, ChartH) }; chart.Children.Add(new Polygon { Points = area, Fill = new LinearGradientBrush(Color.FromArgb(0x66, Theme.Deep.R, Theme.Deep.G, Theme.Deep.B), Color.FromArgb(0x04, Theme.Deep.R, Theme.Deep.G, Theme.Deep.B), 90), IsHitTestVisible = false }); chart.Children.Add(new Polyline { Points = pts, Stroke = UI.Brush(dark ? Theme.Mix(Theme.Deep, Theme.Light, 0.72) : Theme.Deep), StrokeThickness = 2, StrokeLineJoin = PenLineJoin.Round, IsHitTestVisible = false });
        chart.Children.Add(new Ellipse { Width = 8, Height = 8, Fill = UI.Brush(Theme.Light), IsHitTestVisible = false }); var dot = (Ellipse)chart.Children[chart.Children.Count - 1]; Canvas.SetLeft(dot, X(t1) - 4); Canvas.SetTop(dot, Y(show[show.Count - 1].Value) - 4);
        UI.Put(chart, UI.Text(When(t0), 11, FontWeights.Normal, soft), Left0, ChartH + 6); var nw = UI.Text("Drag along the line to choose a moment", 11, FontWeights.Normal, soft); nw.Measure(new Size(400, 30)); UI.Put(chart, nw, Left0 + w - nw.DesiredSize.Width, ChartH + 6);
        mark = new Canvas { IsHitTestVisible = false, Visibility = Visibility.Collapsed }; UI.Put(mark, new Rectangle { Width = 2, Height = ChartH, Fill = UI.Brush(ink), Opacity = 0.6, RadiusX = 1, RadiusY = 1 }, -1, 0); UI.Put(mark, new Ellipse { Width = 12, Height = 12, Fill = UI.Brush(Colors.White), Stroke = UI.Brush(Theme.Mix(Theme.Deep, Theme.Light, 0.25)), StrokeThickness = 3 }, -6, -6); UI.Put(mark, new Border { CornerRadius = new CornerRadius(9), Background = UI.Brush(dark ? UI.Hex("#3A3A40") : UI.Hex("#26262B")), Padding = new Thickness(9, 3, 9, 4), Child = UI.Text("", 11.5, FontWeights.SemiBold, Colors.White) }, 0, 0); chart.Children.Add(mark);
        chart.MouseLeftButtonDown += Down; chart.MouseMove += Drag; chart.MouseLeftButtonUp += Lift; if (hours > 0) { long at = t1 - (long)(hours * 3600); if (at >= t0) Mark(at); }
    }
    void Mark(long t) {
        if (mark == null) return; t = Math.Max(t0, Math.Min(t1, t)); double w = FieldW - Left0 - 24, x = Left0 + w * (t - t0) / Math.Max(1.0, t1 - t0); long v = line_.LastOrDefault(q => q.Key <= t).Value; mark.Visibility = Visibility.Visible; Canvas.SetLeft(mark, x);
        var line = (Polyline)chart.Children[1]; double y = line.Points.Where(q => q.X <= x + 0.01).Select(q => q.Y).DefaultIfEmpty(20).Last(); Canvas.SetTop((UIElement)mark.Children[1], y - 6); var tag = (Border)mark.Children[2]; ((TextBlock)tag.Child).Text = Know.Size(v) + " free, " + When(t); tag.Measure(new Size(400, 40)); Canvas.SetLeft(tag, x > FieldW - 220 ? -tag.DesiredSize.Width - 10 : 10); Canvas.SetTop(tag, y > 44 ? y - 32 : y + 12);
    }
    long TimeAt(double x) { double w = FieldW - Left0 - 24; return t0 + (long)(Math.Max(0, Math.Min(1, (x - Left0) / w)) * (t1 - t0)); }
    void Down(object s, MouseButtonEventArgs e) { e.Handled = true; dragging = true; chart.CaptureMouse(); Mark(TimeAt(e.GetPosition(chart).X)); }
    void Drag(object s, MouseEventArgs e) { if (dragging) Mark(TimeAt(e.GetPosition(chart).X)); }
    void Lift(object s, MouseButtonEventArgs e) { if (!dragging) return; dragging = false; chart.ReleaseMouseCapture(); Since(TimeAt(e.GetPosition(chart).X)); }
    void Since(long t) { hours = Math.Max(1, (Snap.Now - t) / 3600.0); since = true; Chips(); Mark(t); Fresh(); }

    // ---- the look: themes, your own colour, the background, the glow --------------------------------
    readonly List<Action> repaint = new List<Action>(); void PaintLook() { foreach (var a in repaint) a(); }
    public void Looking(bool on) { looking = on; lookOn.To = on ? 1 : 0; Bar(); Wake(); }
    void Changed(bool softly, bool done) { Redress(softly); if (done) Out.Say("look|" + Theme.Line); }
    TextBlock Words(string t, double size, FontWeight w, bool quiet, double x, double y) { var b = UI.Text(t, size, w, ink); if (size > 17) b.FontFamily = UI.Big; repaint.Add(() => b.Foreground = UI.Brush(quiet ? soft : ink)); UI.Put(lookView, b, x, y); return b; }
    /// Small buttons next to each other, one of them chosen.
    void Row(double y, string[] names, Func<int> which, Action<int> pick) {
        double x = 24; for (int i = 0; i < names.Length; i++) {
            int k = i; var t = UI.Text(names[i], 12.5, FontWeights.SemiBold, ink); var b = new Border { Height = 28, CornerRadius = new CornerRadius(14), Padding = new Thickness(12, 5, 12, 0), Cursor = Cursors.Hand, Child = t }; b.Measure(new Size(300, 40)); UI.Put(lookView, b, x, y); x += b.DesiredSize.Width + 6;
            repaint.Add(() => { bool on = which() == k; b.Background = on ? (Brush)new LinearGradientBrush(Theme.Top, Theme.Deep, 90) : UI.Brush(dark ? Color.FromArgb(0x1A, 255, 255, 255) : Color.FromArgb(0x0F, 0, 0, 0)); t.Foreground = UI.Brush(on ? Colors.White : ink); });
            b.MouseEnter += (s, e) => b.Opacity = 0.85; b.MouseLeave += (s, e) => b.Opacity = 1; b.MouseLeftButtonDown += (s, e) => e.Handled = true; b.MouseLeftButtonUp += (s, e) => { e.Handled = true; pick(k); };
        }
    }
    /// A slider: 0 to 1. `track` paints what lies under the knob.
    void Slide(double y, Func<Brush> track, Func<Color> knob, Func<double> value, Action<double, bool> set) {
        double w = SideW - 48; var c = new Canvas { Width = w, Height = 28, Background = Brushes.Transparent, Cursor = Cursors.Hand }; var bar = new Border { Width = w, Height = 10, CornerRadius = new CornerRadius(5) }; var k = new Ellipse { Width = 22, Height = 22, StrokeThickness = 3, Stroke = Brushes.White, IsHitTestVisible = false, Effect = new System.Windows.Media.Effects.DropShadowEffect { BlurRadius = 6, ShadowDepth = 1, Opacity = 0.35, Direction = 270 } }; UI.Put(c, bar, 0, 9); UI.Put(c, k, 0, 3); UI.Put(lookView, c, 24, y); bool held = false;
        repaint.Add(() => { bar.Background = track(); k.Fill = UI.Brush(knob()); Canvas.SetLeft(k, (w - 22) * Math.Max(0, Math.Min(1, value()))); });
        Action<double, bool> at = (x, done) => set(Math.Max(0, Math.Min(1, (x - 11) / (w - 22))), done);
        c.MouseLeftButtonDown += (s, e) => { e.Handled = true; held = true; c.CaptureMouse(); at(e.GetPosition(c).X, false); }; c.MouseMove += (s, e) => { if (held) at(e.GetPosition(c).X, false); }; c.MouseLeftButtonUp += (s, e) => { e.Handled = true; if (!held) return; held = false; c.ReleaseMouseCapture(); at(e.GetPosition(c).X, true); };
    }
    void LookPanel() {
        double y = 58; Words("Look", 22, FontWeights.Bold, false, 24, y); var done = Link("\u2039  Done", () => Looking(false)); repaint.Add(() => done.Foreground = UI.Brush(blue)); UI.Put(lookView, done, 24, 20); y += 42;
        double cell = (SideW - 48) / 4.0; for (int i = 0; i < Theme.All.Length; i++) {
            var one = Theme.All[i]; var c = new Canvas { Width = cell, Height = 88, Background = Brushes.Transparent, Cursor = Cursors.Hand }; var halo = new Ellipse { Width = 58, Height = 58, StrokeThickness = 2.2 }; var ball = new Ellipse { Width = 46, Height = 46, StrokeThickness = 1.6 }; var small = new Ellipse { Width = 15, Height = 15, StrokeThickness = 1.2 }; var n = UI.Text(one.Name, 11.5, FontWeights.SemiBold, ink); n.Width = cell + 8; n.TextAlignment = TextAlignment.Center;
            UI.Put(c, halo, cell / 2 - 29, 2); UI.Put(c, ball, cell / 2 - 23, 8); UI.Put(c, small, cell / 2 + 10, 6); UI.Put(c, n, -4, 65); UI.Put(lookView, c, 24 + i % 4 * cell, y + i / 4 * 94);
            repaint.Add(() => { Color l, d; var hz = new Color[5]; Theme.Paint(one, out l, out d, hz); bool on = Theme.Id == one.Id; ball.Fill = new RadialGradientBrush(new GradientStopCollection { new GradientStop(Theme.Mix(d, l, 0.55), 0), new GradientStop(d, 0.75), new GradientStop(Theme.Mix(d, l, 0.3), 1) }) { GradientOrigin = new Point(0.4, 0.26) }; ball.Stroke = UI.Brush(l); small.Fill = UI.Brush(Theme.Mix(hz[2], l, 0.35)); small.Stroke = UI.Brush(l); halo.Stroke = UI.Brush(on ? blue : Colors.Transparent); n.Foreground = UI.Brush(on ? ink : soft); });
            c.MouseEnter += (s, e) => c.Opacity = 0.85; c.MouseLeave += (s, e) => c.Opacity = 1; c.MouseLeftButtonDown += (s, e) => e.Handled = true; c.MouseLeftButtonUp += (s, e) => { e.Handled = true; if (Theme.Id == one.Id) return; Theme.Id = one.Id; Changed(true, true); };
        }
        y += 200; Words("Your own colour", 13.5, FontWeights.SemiBold, false, 24, y); y += 24;
        Func<double[]> own = () => { double h, s, l; Theme.Hsl(UI.Hex(Theme.Own), out h, out s, out l); return new[] { h, s, l }; }; Action<double, double, bool> dye = (h, s, end) => { var c = Theme.From(h, s, 0.60); Theme.Own = string.Format("#{0:X2}{1:X2}{2:X2}", c.R, c.G, c.B); Theme.Id = "own"; Changed(false, end); }; double hue = own()[0], sat = own()[1];
        Slide(y, () => { var g = new GradientStopCollection(); for (int i = 0; i <= 12; i++) g.Add(new GradientStop(Theme.From(Math.Min(359.9, i * 30), 0.85, 0.60), i / 12.0)); return new LinearGradientBrush(g, 0); }, () => Theme.From(hue, 0.85, 0.60), () => hue / 359, (v, end) => { hue = v * 359; if (sat < 0.05) sat = 0.8; dye(hue, sat, end); }); y += 32;
        Slide(y, () => new LinearGradientBrush(Theme.From(hue, 0.04, 0.60), Theme.From(hue, 1, 0.60), 0), () => Theme.From(hue, sat, 0.60), () => sat, (v, end) => { sat = Math.Max(0.02, v); dye(hue, sat, end); }); y += 46;
        Words("Background", 13.5, FontWeights.SemiBold, false, 24, y); y += 25; string[] bases = { "auto", "dark", "light", "black" }; Row(y, new[] { "Like Fenn", "Dark", "Light", "Black" }, () => Array.IndexOf(bases, Theme.Base), i => { if (Theme.Base == bases[i]) return; Theme.Base = bases[i]; Changed(true, true); }); y += 46;
        Words("Colour of the bubbles", 13.5, FontWeights.SemiBold, false, 24, y); y += 25; Row(y, new[] { "By kind of file", "Like the theme" }, () => Theme.ByKind ? 0 : 1, i => { if (Theme.ByKind == (i == 0)) return; Theme.ByKind = i == 0; Changed(true, true); }); y += 46;
        Words("Glow", 13.5, FontWeights.SemiBold, false, 24, y); y += 24; Slide(y, () => new LinearGradientBrush(Theme.Mix(card, Theme.Deep, 0.18), Theme.Mix(Theme.Deep, Theme.Light, 0.5), 0), () => Theme.Mix(Theme.Deep, Theme.Light, 0.35), () => Theme.Glow, (v, end) => { Theme.Glow = v; Changed(false, end); }); y += 44;
        var note = Say("Like Fenn follows the accent colour and the dark or light look you choose in Fenn\u2019s settings, also when you change them.", 12, FontWeights.Normal, soft, SideW - 48, TextAlignment.Left); repaint.Add(() => note.Foreground = UI.Brush(soft)); UI.Put(lookView, note, 24, y); PaintLook();
    }

    // ---- moving: only while something moves ------------------------------------------------------
    public void Wake() { if (moving) return; moving = true; last = clock.Elapsed.TotalSeconds; CompositionTarget.Rendering += Frame; }
    readonly List<double> beats = new List<double>();
    void Frame(object s, EventArgs e) { if (Program.Testing) beats.Add(clock.Elapsed.TotalMilliseconds); double t = clock.Elapsed.TotalSeconds, dt = Math.Min(0.034, t - last); last = t; if (!Tick(dt, t)) { if (Program.Testing) beats.Add(-1); moving = false; CompositionTarget.Rendering -= Frame; } }
    bool Tick(double dt, double t) {
        foreach (var b in bubbles) b.Step(dt); foreach (var b in bubbles.Where(b => b.Gone && b.Op.X < 0.02).ToList()) { bubbles.Remove(b); b.Remove(field, lines); }
        tagOn.Step(dt); tag.Opacity = Math.Max(0, Math.Min(1, tagOn.X)); if (tagged != null) { double tw = tag.DesiredSize.Width, ty = tagged.Y.X - tagged.R.X - 38; Canvas.SetLeft(tag, Math.Max(8, Math.Min(PanelW - tw - 8, tagged.X.X - tw / 2))); Canvas.SetTop(tag, ty < 6 ? tagged.Y.X + tagged.R.X + 10 : ty); }
        if (toastTill >= 0 && t > toastTill) { toastOn.To = 0; toastTill = -1; } foreach (var q in new[] { info, sheetOn, toastOn, busy, lookOn, veilOn, laneOn, plateOn }) q.Step(dt); if (awaySince >= 0 && t - awaySince > 0.22) Shut(); plate.Opacity = Math.Max(0, Math.Min(1, plateOn.X)); amounts.Opacity = 1 - plate.Opacity; if (plateOn.X < 0.01 && plateOn.To == 0) plate.Visibility = Visibility.Collapsed; laneList.Y = -laneRoll.X; laneRoll.Step(dt); laneView.Opacity = Math.Max(0, Math.Min(1, laneOn.X)); veil.Opacity = Math.Max(0, Math.Min(1, veilOn.X)); if (veilOn.X < 0.01 && veil.Visibility == Visibility.Visible) { veil.Visibility = Visibility.Collapsed; veil.Source = null; }
        double lk = lookOn.X, rest_ = Math.Max(0, 1 - lk * 1.8); lookView.Opacity = Math.Max(0, lk * 1.8 - 0.8); Canvas.SetLeft(lookView, 26 * (1 - lk)); lookView.IsHitTestVisible = looking; lookView.Visibility = lookView.Opacity > 0.005 ? Visibility.Visible : Visibility.Collapsed; listView.Opacity = Math.Max(0, 1 - info.X * 1.8) * rest_; infoView.Opacity = Math.Max(0, info.X * 1.8 - 0.8) * rest_; Canvas.SetLeft(listView, -26 * info.X); Canvas.SetLeft(infoView, 26 * (1 - info.X)); listView.IsHitTestVisible = info.To == 0 && !looking; infoView.IsHitTestVisible = info.To == 1 && !looking; listView.Visibility = listView.Opacity > 0.005 ? Visibility.Visible : Visibility.Collapsed; infoView.Visibility = infoView.Opacity > 0.005 ? Visibility.Visible : Visibility.Collapsed;
        sheet.Opacity = Math.Max(0, Math.Min(1, sheetOn.X)); if (sheetOn.X < 0.01 && sheetOn.To == 0) sheet.Visibility = Visibility.Collapsed; if (card_ != null) { var z = (ScaleTransform)card_.RenderTransform; z.ScaleX = z.ScaleY = 0.96 + 0.04 * sheetOn.X; }
        toast.Opacity = Math.Max(0, Math.Min(1, toastOn.X)); Canvas.SetTop(toast, FieldY + FieldH - 60 + 12 * (1 - toastOn.X)); if (toastOn.X < 0.01 && toastOn.To == 0) toast.Visibility = Visibility.Collapsed;
        bool first = wait.Text != ""; for (int i = 0; i < 3; i++) { double k = 0.5 + 0.5 * Math.Sin(t * 5 - i * 0.9); dots[i].Opacity = busy.X * (0.3 + 0.7 * k); double z = first ? 11 : 6; dots[i].Width = dots[i].Height = z; Canvas.SetLeft(dots[i], first ? Left0 + PanelW / 2 - 28 + i * 22 : FieldW - 54 + i * 10); Canvas.SetTop(dots[i], first ? FieldY + FieldH / 2 + 122 - 4 * k : ChartY - 24); }
        return bubbles.Any(b => !b.Calm) || !info.Calm || !sheetOn.Calm || !toastOn.Calm || !busy.Calm || !lookOn.Calm || !laneOn.Calm || !plateOn.Calm || !laneRoll.Calm || awaySince >= 0 || !veilOn.Calm || !tagOn.Calm || busy.To > 0 || toastTill >= 0;
    }

    // ---- for the tests --------------------------------------------------------------------------
    public void Test(string[] f) {
        if (f[0] == "press") Press(Out.D64(f[1]));
        else if (f[0] == "pick") { var b = bubbles.FirstOrDefault(q => !q.Gone && q.G.Title == Out.D64(f[1])); if (b == null) Out.Say("no bubble|" + f[1]); else Press(b, int.Parse(f[2])); }
        else if (f[0] == "looking") Looking(f[1] == "1"); else if (f[0] == "hue") { var w0 = Stopwatch.StartNew(); Theme.Own = f[1]; Theme.Id = "own"; Changed(false, false); Out.Say("state|" + w0.ElapsedMilliseconds + " ms"); }
        else if (f[0] == "lane") Out.Say("state|" + (lane == null ? "" : string.Join("|", lane.Heaps.Select(h => h.Of.Count + "@" + h.X.ToString("0") + ":" + string.Join(";", h.Of.Select(e => e.G.Title + "=" + Know.Change(e.G.Delta)))))));
        else if (f[0] == "spread") { var h = lane.Heaps.Where(q => q.Of.Count > 1).OrderByDescending(q => q.Of.Count).Skip(int.Parse(f[1])).FirstOrDefault(); if (h != null) Spread(bubbles.First(q => q.G == h.S.G && !q.Gone)); } else if (f[0] == "away") Near(new Point(-50, -50));
        else if (f[0] == "shown") Out.Say("state|" + string.Join(" / ", infoView.Children.OfType<FrameworkElement>().SelectMany(x => x is Border ? new[] { ((Border)x).Child as TextBlock } : new[] { x as TextBlock }).Where(x => x != null).Select(x => x.Text)));
        else if (f[0] == "fits") Out.Say("state|" + string.Join("|", bubbles.Where(b => !b.Gone).Select(b => b.Wrong()).Where(x => x != "")));
        else if (f[0] == "beats") { Out.Say("state|" + string.Join(",", beats.Select(b => b.ToString("0.0", CultureInfo.InvariantCulture)))); beats.Clear(); }
        else if (f[0] == "since") Since(Snap.Now - long.Parse(f[1]));
        else if (f[0] == "state") Out.Say("state|" + string.Join("|", bubbles.Where(b => !b.Gone && !b.Hub && !b.Dot).Select(b => b.G.Title + "=" + Know.Change(b.G.Delta))) + "|here=" + (here == null ? "" : here.Title) + "|chosen=" + (chosen == null ? "" : chosen.G.Title) + "|" + free.Text + "|" + change.Text + "|moving=" + moving + "|sheet=" + sheetOn.To + "|overlap=" + Plan.Overlap(bubbles.Where(b => !b.Gone && !b.Dot).Select(b => new Spot { P = new Point(b.X.To, b.Y.To), R = b.Full }).ToList()).ToString("0.0", CultureInfo.InvariantCulture));
        else if (f[0] == "shot") {
            double z = 1.25; root.UpdateLayout(); var b = new RenderTargetBitmap((int)(W * z), (int)(H * z), 96 * z, 96 * z, PixelFormats.Pbgra32); b.Render(root); var e = new PngBitmapEncoder(); e.Frames.Add(BitmapFrame.Create(b)); using (var s = File.Create(Out.D64(f[1]))) e.Save(s); Out.Say("shot|" + f[1]);
        }
    }
}

// A word from the island: a small black pill grows out of it, says how much space went, and goes back. A click opens the map.
sealed class Nudge : Window {
    [DllImport("user32.dll")] static extern int GetWindowLong(IntPtr h, int i);
    [DllImport("user32.dll")] static extern int SetWindowLong(IntPtr h, int i, int v);
    [DllImport("user32.dll")] static extern bool SetWindowPos(IntPtr h, IntPtr a, int x, int y, int w, int hh, uint f);
    const double Full = 372, Tall = 66; readonly Canvas root = new Canvas(), words = new Canvas(); readonly Border pill = new Border { Background = Brushes.Black, Cursor = Cursors.Hand }; readonly System.Windows.Shapes.Path notch = new System.Windows.Shapes.Path { Fill = Brushes.Black, Cursor = Cursors.Hand };
    readonly Spring w = new Spring(140, 0.46, 0.68) { Scale = 60 }, h = new Spring(34, 0.42, 0.72) { Scale = 60 }, ink = new Spring(0, 0.30, 1), op = new Spring(1, 0.12, 1); readonly Stopwatch clock = Stopwatch.StartNew(); double last, till = 7.5; bool leaving; readonly bool hangs; readonly string side; IntPtr me; double raised;
    /// nudge|side|monitor|margin|notch|b64 words|b64 more
    public Nudge(string[] f) {
        side = f[1]; double margin; double.TryParse(f[3], NumberStyles.Float, CultureInfo.InvariantCulture, out margin); hangs = f[4] == "1"; if (hangs) margin = 0;
        WindowStyle = WindowStyle.None; AllowsTransparency = true; Background = Brushes.Transparent; Topmost = true; ShowInTaskbar = false; ShowActivated = false; ResizeMode = ResizeMode.NoResize; Width = Full + 80; Height = Tall + 60; Title = "Space Tracker says";
        var all = System.Windows.Forms.Screen.AllScreens; var s = f[2] == "cursor" ? System.Windows.Forms.Screen.FromPoint(System.Windows.Forms.Cursor.Position) : f[2] == "secondary" ? all.FirstOrDefault(x => !x.Primary) ?? System.Windows.Forms.Screen.PrimaryScreen : System.Windows.Forms.Screen.PrimaryScreen;
        double k = System.Windows.Forms.Screen.PrimaryScreen.Bounds.Width / SystemParameters.PrimaryScreenWidth; var a = s.WorkingArea; Top = a.Top / k + margin; Left = side == "left" ? a.Left / k + margin - 40 : side == "right" ? a.Right / k - margin - Full - 40 : (a.Left + a.Width / 2.0) / k - Full / 2 - 40; if (Program.Testing) Left = -6000;
        Content = root; pill.Effect = new System.Windows.Media.Effects.DropShadowEffect { BlurRadius = 24, ShadowDepth = 5, Direction = 270, Opacity = 0.4 }; root.Children.Add(hangs ? (UIElement)notch : pill); root.Children.Add(words); words.IsHitTestVisible = false;
        var ball = new Ellipse { Width = 38, Height = 38, Fill = new RadialGradientBrush(Theme.Mix(Theme.Deep, Theme.Light, 0.55), Theme.Deep) { GradientOrigin = new Point(0.36, 0.24), RadiusX = 0.7, RadiusY = 0.7 } }; UI.Put(words, ball, 15, 14); var g = UI.Text("\uEDA2", 17, FontWeights.Normal, Colors.White); g.FontFamily = UI.Glyphs; UI.Put(words, g, 25.5, 24.5);
        var t = UI.Text(Out.D64(f[5]), 14.5, FontWeights.SemiBold, Colors.White); t.Width = Full - 80; t.TextTrimming = TextTrimming.CharacterEllipsis; UI.Put(words, t, 65, 13); var m = UI.Text(Out.D64(f[6]), 13, FontWeights.Normal, UI.Dim); m.Width = Full - 80; m.TextTrimming = TextTrimming.CharacterEllipsis; UI.Put(words, m, 65, 34);
        SourceInitialized += (o, e) => { me = new WindowInteropHelper(this).Handle; SetWindowLong(me, -20, GetWindowLong(me, -20) | 0x08000000 | 0x80); };
        MouseLeftButtonUp += (o, e) => { Out.Say("clicked"); Leave(); }; w.To = Full; h.To = Tall; CompositionTarget.Rendering += (o, e) => { double t1 = clock.Elapsed.TotalSeconds, dt = Math.Min(0.034, t1 - last); last = t1; Tick(dt, t1); };
    }
    void Leave() { if (leaving) return; leaving = true; w.Set(0.34, 1); h.Set(0.34, 1); ink.Set(0.12, 1); w.To = 140; h.To = 34; ink.To = 0; }
    void Tick(double dt, double t) {
        if (t > 0.13 && !leaving) ink.To = 1; if (t > till && !IsMouseOver) Leave(); foreach (var q in new[] { w, h, ink, op }) q.Step(dt); if (leaving && Math.Abs(w.X - 140) < 1.5) op.To = 0; if (leaving && op.X < 0.03) { Out.Say("closed"); Application.Current.Shutdown(); return; }
        if (t - raised > 0.1) { raised = t; SetWindowPos(me, new IntPtr(-1), 0, 0, 0, 0, 0x0013); }       // Fenn puts itself in front once a second
        double x = 40 + (side == "left" ? 0 : side == "right" ? Full - w.X : (Full - w.X) / 2), r = Math.Min(h.X / 2, 24); root.Opacity = Math.Max(0, Math.Min(1, op.X));
        if (hangs) { double e = 11, b = h.X, l = x, q = x + w.X, c = Math.Min((b - e) / 2 + 4, 24); var g = new StreamGeometry(); using (var p = g.Open()) { p.BeginFigure(new Point(l - e, 0), true, true); p.ArcTo(new Point(l, e), new Size(e, e), 0, false, SweepDirection.Clockwise, true, true); p.LineTo(new Point(l, b - c), true, true); p.ArcTo(new Point(l + c, b), new Size(c, c), 0, false, SweepDirection.Counterclockwise, true, true); p.LineTo(new Point(q - c, b), true, true); p.ArcTo(new Point(q, b - c), new Size(c, c), 0, false, SweepDirection.Counterclockwise, true, true); p.LineTo(new Point(q, e), true, true); p.ArcTo(new Point(q + e, 0), new Size(e, e), 0, false, SweepDirection.Clockwise, true, true); } notch.Data = g; }
        else { pill.Width = Math.Max(1, w.X); pill.Height = Math.Max(1, h.X); pill.CornerRadius = new CornerRadius(r); Canvas.SetLeft(pill, x); }
        words.Opacity = Math.Max(0, Math.Min(1, ink.X)); Canvas.SetLeft(words, side == "right" ? 40 : side == "left" ? 40 : 40); 
    }
    public void Shot(string file) { root.Background = Brushes.SteelBlue; root.Width = Width; root.Height = Height; root.UpdateLayout(); var b = new RenderTargetBitmap((int)(Width * 2), (int)(Height * 2), 192, 192, PixelFormats.Pbgra32); b.Render(root); var e = new PngBitmapEncoder(); e.Frames.Add(BitmapFrame.Create(b)); using (var s = File.Create(file)) e.Save(s); root.Background = null; Out.Say("shot|"); }
}

static class Program {
    [DllImport("user32.dll")] static extern bool SetProcessDPIAware();
    [DllImport("shell32.dll", CharSet = CharSet.Unicode, PreserveSig = false)] static extern void SetCurrentProcessExplicitAppUserModelID(string id);
    public static bool Testing { get { return testing; } } static readonly bool testing = Environment.GetEnvironmentVariable("FENN_SPACE_TEST") != null;
    static void Listen(Application app, Action<string> got) { new Thread(() => { var r = new StreamReader(Console.OpenStandardInput(), new UTF8Encoding(false)); string l; while ((l = r.ReadLine()) != null) { string x = l.Trim(); if (x != "") app.Dispatcher.BeginInvoke(new Action(() => got(x))); } }) { IsBackground = true }.Start(); }
    static object Line(Grown g) { return new Dictionary<string, object> { { "title", g.Title }, { "path", g.Path }, { "delta", g.Delta }, { "size", g.Size }, { "special", g.Special }, { "kind", g.Special == "" ? Know.Kind(g.Path) : 7 }, { "may", g.Special == "" ? Know.May(g.Path, null) : 0 }, { "created", g.Created } }; }
    [STAThread] static int Main(string[] a) {
        if (a.Length > 0 && a[0] == "scan") {
            if (a.Length > 5 && a[5] == "tied") new Thread(() => { try { while (Console.In.ReadLine() != null) { } } catch { } Environment.Exit(4); }) { IsBackground = true }.Start();       // ends with the program that asked for it
            var s = Walk.Run(a[1], int.Parse(a[3]), a[4] == "1"); if (s.Count == 0) return 2; s.Save(a[2]);
            Out.Say("done\t" + s.At + "\t" + s.Free + "\t" + s.Size + "\t" + s.Count + "\t" + s.Denied + "\t" + s.Took.ToString("0.0", CultureInfo.InvariantCulture)); return 0;
        }
        if (a.Length > 1 && a[0] == "past") { try { foreach (var l in Past.Read(a[1])) Out.Say(l); return 0; } catch { return 3; } }
        if (a.Length > 0 && a[0] == "sum") {
            var r = Compare.Make(a[1], a[2], a[3] == "all" ? 0 : double.Parse(a[3], CultureInfo.InvariantCulture)); if (r == null) { Out.Say("{}"); return 0; }
            var p = Compare.Pick(r.Root, 40); var js = new System.Web.Script.Serialization.JavaScriptSerializer { MaxJsonLength = 16 << 20 };
            Out.Say(js.Serialize(new Dictionary<string, object> { { "drive", a[2] }, { "mode", r.Mode }, { "from", r.From }, { "at", r.At }, { "free", r.Free }, { "total", r.Total }, { "then", r.FreeThen }, { "hours", r.Hours }, { "delta", r.Root.Delta }, { "denied", r.Denied },
                { "grew", p.Where(x => x.Delta > 0 && x.Special != "rest").Take(12).Select(Line).ToArray() }, { "shrank", p.Where(x => x.Delta < 0 && x.Special != "rest").Take(6).Select(Line).ToArray() } })); return 0;
        }
        if (Testing && a[0] == "contrast") {
            double chip = 99, top = 99, text = 99, tone = 99, ink = 99; foreach (var b in new[] { "dark", "light", "black" }) foreach (double s in new[] { 0.02, 0.5, 1 }) for (int h = 0; h < 360; h += 3) { var c = Theme.From(h, s, 0.6); Theme.Set("own;#" + c.R.ToString("X2") + c.G.ToString("X2") + c.B.ToString("X2") + ";" + b + ";70;0;;", true); chip = Math.Min(chip, Theme.Contrast(Theme.Deep, Colors.White)); top = Math.Min(top, Theme.Contrast(Theme.Top, Colors.White)); text = Math.Min(text, Math.Min(Theme.Contrast(Theme.Text, Theme.Back), Theme.Contrast(Theme.Text, Theme.Card))); for (int k = 0; k < 8; k++) tone = Math.Min(tone, Theme.Contrast(Theme.Tone(k, null)[1], Colors.White)); }
            Out.Say("least contrast: buttons " + chip.ToString("0.0") + " and " + top.ToString("0.0") + ", links " + text.ToString("0.0") + ", bubbles " + tone.ToString("0.0")); return 0;
        }
        if (Testing && a.Length > 1 && a[0] == "may") { foreach (var l in File.ReadAllLines(a[1])) Out.Say(Know.May(l, a.Length > 2 ? a[2] : null) + " " + Know.Kind(l) + " " + Know.Title(l) + "\t" + l); return 0; }
        if (a.Length > 4 && a[0] == "window") {
            try { SetCurrentProcessExplicitAppUserModelID("Lujlap.SpaceTracker"); } catch { }       // one place in the taskbar, also after an update
            SetProcessDPIAware(); var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown }; app.DispatcherUnhandledException += (x, e) => { Out.Say("error|" + e.Exception.ToString().Replace('\n', ' ').Replace('\r', ' ')); e.Handled = true; };
            Theme.Set(a.Length > 5 ? a[5] : "", a[2] == "1"); var m = new Map(a[1], a[3], double.Parse(a[4], CultureInfo.InvariantCulture), a.Length > 6 ? a[6] : a[3]); m.Show(); m.Forward(); Listen(app, l => { if (l == "front") m.Forward(); else if (l.StartsWith("fenn|") && l.Split('|').Length > 3) m.FromFenn(l.Split('|')); else if (l.StartsWith("drives|") && l.Length > 8) m.Watch(l.Substring(7)); else if (Testing) m.Test(l.Split('|')); }); app.Run(); return 0;
        }
        if (a.Length > 6 && a[0] == "nudge") {
            SetProcessDPIAware(); Theme.Set(a.Length > 7 ? a[7] : "", true); var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown }; var n = new Nudge(a); n.Show(); Listen(app, l => { var f = l.Split('|'); if (Testing && f[0] == "shot") n.Shot(Out.D64(f[1])); }); app.Run(); return 0;
        }
        return 1;
    }
}
}

