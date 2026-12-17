using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using System.Windows.Forms;
using Microsoft.Win32;
using ComTypes = System.Runtime.InteropServices.ComTypes;

namespace QuadPane
{
    // ---------- 사건번호·폴더 이름으로 사건 폴더 찾기 ----------
    static class CaseFinder
    {
        // 주소줄 입력이 경로가 아니라 찾을 말인지
        public static bool LooksLikeQuery(string text)
        {
            if (string.IsNullOrEmpty(text)) return false;
            string t = text.Trim().Trim('"');
            if (t.Length < 2) return false;
            if (t.IndexOfAny(new char[] { '\\', '/', ':' }) >= 0) return false;
            if (t.StartsWith("%") || t.StartsWith(".")) return false;
            return true;
        }

        public static List<string> Find(IList<string> roots, string query, int depth, int limit, int maxDirs)
        {
            List<KeyValuePair<int, string>> hits = new List<KeyValuePair<int, string>>();
            string q = query.Trim();
            string qn = Squash(q);
            int visited = 0;
            foreach (string root0 in roots)
            {
                string root = Net.FixSlashes(root0);
                if (string.IsNullOrEmpty(root) || !Directory.Exists(root)) continue;
                Queue<KeyValuePair<string, int>> qu = new Queue<KeyValuePair<string, int>>();
                qu.Enqueue(new KeyValuePair<string, int>(root, 0));
                while (qu.Count > 0 && visited < maxDirs)
                {
                    KeyValuePair<string, int> cur = qu.Dequeue();
                    IEnumerable<DirectoryInfo> subs;
                    try { subs = new DirectoryInfo(cur.Key).EnumerateDirectories(); }
                    catch { continue; }
                    try
                    {
                        foreach (DirectoryInfo d in subs)
                        {
                            visited++;
                            FileAttributes a;
                            try { a = d.Attributes; } catch { continue; }
                            if ((a & FileAttributes.ReparsePoint) != 0) continue;
                            if ((a & FileAttributes.Hidden) != 0 && (a & FileAttributes.System) != 0) continue;
                            if (d.Name.IndexOf(q, StringComparison.OrdinalIgnoreCase) >= 0 || (qn.Length >= 3 && Squash(d.Name).IndexOf(qn, StringComparison.OrdinalIgnoreCase) >= 0))
                                hits.Add(new KeyValuePair<int, string>(cur.Value, d.FullName));
                            if (cur.Value + 1 < depth) qu.Enqueue(new KeyValuePair<string, int>(d.FullName, cur.Value + 1));
                            if (visited >= maxDirs) break;
                        }
                    }
                    catch { }
                }
            }
            hits.Sort(delegate (KeyValuePair<int, string> a, KeyValuePair<int, string> b)
            {
                int c = a.Key.CompareTo(b.Key);
                return c != 0 ? c : string.Compare(a.Value, b.Value, StringComparison.CurrentCultureIgnoreCase);
            });
            List<string> res = new List<string>();
            foreach (KeyValuePair<int, string> h in hits) { res.Add(h.Value); if (res.Count >= limit) break; }
            return res;
        }

        // "SP26-144", "SP26 144", "sp26144"를 같게 보기
        static string Squash(string s)
        {
            StringBuilder sb = new StringBuilder(s.Length);
            foreach (char c in s) if (char.IsLetterOrDigit(c)) sb.Append(c);
            return sb.ToString();
        }
    }

    // ---------- 연결 앱 ----------
    static class ExtApps
    {
        public const string KeyPdf = "pdfdual", KeyHwp = "hwpconv", KeyEml = "emltl";

        public static void EnsureDefaults()
        {
            if (AppSettings.AppsLoaded) return;
            AppSettings.Apps.Clear();
            ExternalApp a = new ExternalApp();
            a.Key = KeyPdf; a.Name = "PDF 듀얼뷰어로 열기"; a.Exts = ".pdf .jpg .jpeg .png .gif .bmp .webp .tif .tiff .eml"; a.Args = "{files}";
            a.Web = "https://todayplus.github.io/PDF-Dual-Viewer/";
            AppSettings.Apps.Add(a);
            a = new ExternalApp();
            a.Key = KeyHwp; a.Name = "HWP&DOC 변환기로 보내기"; a.Exts = ".hwp .hwpx .doc .docx"; a.Args = "{files}";
            AppSettings.Apps.Add(a);
            a = new ExternalApp();
            a.Key = KeyEml; a.Name = "메일 경과 정리기 열기"; a.Exts = ".eml"; a.Args = ""; a.Target = "https://todayplus.github.io/eml-timeline/";
            AppSettings.Apps.Add(a);
            AppSettings.AppsLoaded = true;
        }

        public static string Label(ExternalApp a) { return a.Name ?? ""; }
        public static string MenuText(ExternalApp a) { return (a.Name ?? "").Replace("&", "&&"); }

        static HashSet<string> ExtSet(ExternalApp a)
        {
            HashSet<string> h = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (string e in (a.Exts ?? "").Split(new char[] { ' ', ',', ';' }, StringSplitOptions.RemoveEmptyEntries))
                h.Add(e.StartsWith(".") ? e : "." + e);
            return h;
        }

        // 선택한 파일 중 하나라도 맞는 연결 앱
        public static List<ExternalApp> For(string[] paths)
        {
            List<ExternalApp> res = new List<ExternalApp>();
            foreach (ExternalApp a in AppSettings.Apps)
            {
                HashSet<string> h = ExtSet(a);
                if (h.Count == 0) continue;
                foreach (string p in paths) if (h.Contains(Path.GetExtension(p))) { res.Add(a); break; }
            }
            return res;
        }

        public static string[] Matching(ExternalApp a, string[] paths)
        {
            HashSet<string> h = ExtSet(a);
            List<string> l = new List<string>();
            foreach (string p in paths) if (h.Count == 0 || h.Contains(Path.GetExtension(p))) l.Add(p);
            return l.ToArray();
        }

        public static string Quote(string s) { return "\"" + s + "\""; }

        public static string BuildArgs(string template, string[] files, string file, string folder)
        {
            string t = template ?? "";
            List<string> q = new List<string>();
            if (files != null) foreach (string f in files) q.Add(Quote(f));
            t = t.Replace("{files}", string.Join(" ", q.ToArray()));
            t = t.Replace("{file}", file == null ? "" : Quote(file));
            t = t.Replace("{folder}", folder == null ? "" : Quote(folder));
            return t.Trim();
        }

        // 이 PC에서 프로그램 위치 자동 찾기
        public static string Detect(ExternalApp a)
        {
            if (!Native.IsWindows) return null;
            try
            {
                if (a.Key == KeyPdf)
                {
                    string p = FromUninstall(new string[] { "PDF 듀얼뷰어", "PDF-Dual-Viewer", "PDF Dual Viewer", "PDF듀얼뷰어" });
                    if (p == null) p = FromShortcuts(new string[] { "듀얼뷰어", "Dual-Viewer", "Dual Viewer" }, null);
                    return p;
                }
                if (a.Key == KeyHwp)
                    return FromShortcuts(new string[] { "변환기" }, new string[] { "HWP", "DOC", "한글" });
            }
            catch (Exception ex) { Program.Log(ex); }
            return null;
        }

        static string FromUninstall(string[] names)
        {
            string[] bases = { @"Software\Microsoft\Windows\CurrentVersion\Uninstall", @"Software\WOW6432Node\Microsoft\Windows\CurrentVersion\Uninstall" };
            foreach (RegistryKey hive in new RegistryKey[] { Registry.CurrentUser, Registry.LocalMachine })
                foreach (string b in bases)
                {
                    using (RegistryKey k = hive.OpenSubKey(b))
                    {
                        if (k == null) continue;
                        foreach (string sub in k.GetSubKeyNames())
                        {
                            using (RegistryKey e = k.OpenSubKey(sub))
                            {
                                if (e == null) continue;
                                string dn = e.GetValue("DisplayName") as string;
                                if (string.IsNullOrEmpty(dn)) continue;
                                bool hit = false;
                                foreach (string n in names) if (dn.IndexOf(n, StringComparison.OrdinalIgnoreCase) >= 0) { hit = true; break; }
                                if (!hit) continue;
                                string icon = e.GetValue("DisplayIcon") as string;
                                if (!string.IsNullOrEmpty(icon))
                                {
                                    string x = icon.Trim().Trim('"');
                                    int comma = x.LastIndexOf(',');
                                    if (comma > 2 && !x.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) x = x.Substring(0, comma).Trim().Trim('"');
                                    if (x.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) && File.Exists(x) && x.IndexOf("uninst", StringComparison.OrdinalIgnoreCase) < 0) return x;
                                }
                                string loc = e.GetValue("InstallLocation") as string;
                                if (!string.IsNullOrEmpty(loc) && Directory.Exists(loc.Trim('"')))
                                    foreach (string f in Directory.GetFiles(loc.Trim('"'), "*.exe"))
                                        if (Path.GetFileName(f).IndexOf("uninst", StringComparison.OrdinalIgnoreCase) < 0) return f;
                            }
                        }
                    }
                }
            return null;
        }

        static string FromShortcuts(string[] must, string[] any)
        {
            string app = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
            List<string> dirs = new List<string>();
            dirs.Add(Path.Combine(app, @"Microsoft\Windows\SendTo"));
            dirs.Add(Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory));
            dirs.Add(Environment.GetFolderPath(Environment.SpecialFolder.CommonDesktopDirectory));
            dirs.Add(Environment.GetFolderPath(Environment.SpecialFolder.Programs));
            dirs.Add(Environment.GetFolderPath(Environment.SpecialFolder.CommonPrograms));
            foreach (string d in dirs)
            {
                if (string.IsNullOrEmpty(d) || !Directory.Exists(d)) continue;
                string[] files;
                try { files = Directory.GetFiles(d, "*.lnk", d.EndsWith("SendTo") ? SearchOption.TopDirectoryOnly : SearchOption.AllDirectories); }
                catch { continue; }
                foreach (string f in files)
                {
                    string n = Path.GetFileNameWithoutExtension(f);
                    bool ok = true;
                    foreach (string m in must) if (n.IndexOf(m, StringComparison.OrdinalIgnoreCase) < 0) { ok = false; break; }
                    if (!ok) continue;
                    if (any != null)
                    {
                        bool one = false;
                        foreach (string m in any) if (n.IndexOf(m, StringComparison.OrdinalIgnoreCase) >= 0) { one = true; break; }
                        if (!one) continue;
                    }
                    return f;
                }
            }
            return null;
        }

        static readonly HashSet<string> webTipShown = new HashSet<string>();

        public static void Run(IWin32Window owner, ExternalApp a, string[] files, string folder, Action openSettings)
        {
            string[] fs = Matching(a, files ?? new string[0]);
            string target = (a.Target ?? "").Trim();
            if (target.Length == 0)
            {
                string found = Detect(a);
                if (found != null) { a.Target = found; target = found; AppSettings.Save(); }
            }
            bool web = target.StartsWith("http://", StringComparison.OrdinalIgnoreCase) || target.StartsWith("https://", StringComparison.OrdinalIgnoreCase);
            if (target.Length == 0 && !string.IsNullOrEmpty(a.Web))
            {
                target = a.Web; web = true;
            }
            if (target.Length == 0)
            {
                if (Ui.Ask(owner, Label(a) + "\n\n이 PC에서 프로그램을 찾지 못했습니다. 지금 위치를 지정할까요?\n(도구 → 연결 앱 설정)") && openSettings != null) openSettings();
                return;
            }
            try
            {
                if (web)
                {
                    Process.Start(target);
                    if (fs.Length > 0 && webTipShown.Add(a.Key + a.Name))
                        Ui.Info(owner, "웹앱이 브라우저에서 열립니다.\n열린 페이지에 파일을 끌어다 놓으세요. 이 탐색기 목록에서 바로 끌어 놓을 수 있습니다." +
                            (string.IsNullOrEmpty(a.Web) || target != a.Web ? "" : "\n\n(설치판 프로그램을 찾지 못해 웹 버전을 열었습니다. 도구 → 연결 앱 설정에서 프로그램 위치를 지정할 수 있습니다.)"));
                    return;
                }
                string exe = target, baseArgs = "", work = null;
                if (target.EndsWith(".lnk", StringComparison.OrdinalIgnoreCase))
                {
                    string lt, la, lw;
                    if (Shell.ReadShortcut(target, out lt, out la, out lw) && !string.IsNullOrEmpty(lt)) { exe = lt; baseArgs = la ?? ""; work = lw; }
                }
                if (!File.Exists(exe))
                {
                    if (Ui.Ask(owner, Label(a) + "\n\n지정한 프로그램이 없습니다:\n" + exe + "\n\n위치를 다시 지정할까요?") && openSettings != null) openSettings();
                    return;
                }
                string tpl = string.IsNullOrEmpty(a.Args) ? "{files}" : a.Args;
                bool perFile = a.PerFile || tpl.Contains("{file}");
                if (perFile && fs.Length > 0)
                {
                    foreach (string f in fs) Start(exe, (baseArgs + " " + BuildArgs(tpl, null, f, folder)).Trim(), work ?? Path.GetDirectoryName(f));
                }
                else Start(exe, (baseArgs + " " + BuildArgs(tpl, fs, fs.Length > 0 ? fs[0] : null, folder)).Trim(), work ?? folder);
            }
            catch (Exception ex) { Ui.Error(owner, Label(a) + " 실행에 실패했습니다.\n" + ex.Message); }
        }

        static void Start(string exe, string args, string work)
        {
            ProcessStartInfo psi = new ProcessStartInfo(exe, args);
            psi.UseShellExecute = true;
            if (!string.IsNullOrEmpty(work) && Directory.Exists(work)) psi.WorkingDirectory = work;
            Process.Start(psi);
        }
    }

    // ---------- 아웃룩 첨부·메일처럼 파일이 아닌 항목을 끌어 놓았을 때 저장 ----------
    static class VirtualDrop
    {
        public class Desc { public string Name; public uint Flags, Attributes; public long Size = -1; public DateTime? Write; }

        public static bool Has(IDataObject d)
        {
            try { return d != null && (d.GetDataPresent("FileGroupDescriptorW") || d.GetDataPresent("FileGroupDescriptor")); }
            catch { return false; }
        }

        public static List<Desc> Parse(byte[] b, bool wide)
        {
            List<Desc> l = new List<Desc>();
            if (b == null || b.Length < 4) return l;
            int n = BitConverter.ToInt32(b, 0);
            int size = wide ? 592 : 332;
            for (int i = 0; i < n; i++)
            {
                int o = 4 + i * size;
                if (o + size > b.Length) break;
                Desc d = new Desc();
                d.Flags = BitConverter.ToUInt32(b, o);
                d.Attributes = BitConverter.ToUInt32(b, o + 36);
                if ((d.Flags & 0x20) != 0)   // FD_WRITESTIME
                {
                    long ft = BitConverter.ToInt64(b, o + 56);
                    try { if (ft > 0) d.Write = DateTime.FromFileTime(ft); } catch { }
                }
                if ((d.Flags & 0x40) != 0)   // FD_FILESIZE
                    d.Size = ((long)BitConverter.ToUInt32(b, o + 64) << 32) | BitConverter.ToUInt32(b, o + 68);
                string name = wide ? Encoding.Unicode.GetString(b, o + 72, 520) : Encoding.Default.GetString(b, o + 72, 260);
                int z = name.IndexOf('\0');
                d.Name = z >= 0 ? name.Substring(0, z) : name;
                l.Add(d);
            }
            return l;
        }

        public static string SafeName(string n)
        {
            StringBuilder sb = new StringBuilder();
            foreach (char c in n) sb.Append(Array.IndexOf(FileOps.BadNameChars, c) >= 0 ? '_' : c);
            string s = sb.ToString().Trim().TrimEnd('.');
            return s.Length == 0 ? "첨부" : s;
        }

        // 저장한 파일 경로 목록
        public static List<string> Save(IDataObject data, string dir)
        {
            List<string> saved = new List<string>();
            bool wide = true;
            MemoryStream ms = null;
            try { ms = data.GetData("FileGroupDescriptorW") as MemoryStream; } catch { }
            if (ms == null) { wide = false; try { ms = data.GetData("FileGroupDescriptor") as MemoryStream; } catch { } }
            if (ms == null) return saved;
            List<Desc> descs = Parse(ms.ToArray(), wide);
            ComTypes.IDataObject com = data as ComTypes.IDataObject;
            if (com == null) throw new InvalidOperationException("이 항목은 저장할 수 없는 형식입니다.");
            short cf = (short)DataFormats.GetFormat("FileContents").Id;
            for (int i = 0; i < descs.Count; i++)
            {
                Desc d = descs[i];
                string rel = d.Name.Replace('/', '\\');
                string[] parts = rel.Split(new char[] { '\\' }, StringSplitOptions.RemoveEmptyEntries);
                if (parts.Length == 0) continue;
                string targetDir = dir;
                for (int k = 0; k < parts.Length - 1; k++) targetDir = Path.Combine(targetDir, SafeName(parts[k]));
                bool isDir = (d.Flags & 0x4) != 0 && (d.Attributes & 0x10) != 0;
                if (isDir)
                {
                    Directory.CreateDirectory(Path.Combine(targetDir, SafeName(parts[parts.Length - 1])));
                    continue;
                }
                Directory.CreateDirectory(targetDir);
                string leaf = SafeName(parts[parts.Length - 1]);
                string target = Path.Combine(targetDir, FileOps.UniqueName(targetDir, Path.GetFileNameWithoutExtension(leaf), Path.GetExtension(leaf)));
                ComTypes.FORMATETC fe = new ComTypes.FORMATETC();
                fe.cfFormat = cf; fe.dwAspect = ComTypes.DVASPECT.DVASPECT_CONTENT; fe.lindex = i; fe.ptd = IntPtr.Zero;
                fe.tymed = ComTypes.TYMED.TYMED_ISTREAM | ComTypes.TYMED.TYMED_HGLOBAL | ComTypes.TYMED.TYMED_ISTORAGE;
                ComTypes.STGMEDIUM sm;
                com.GetData(ref fe, out sm);
                try
                {
                    if (sm.tymed == ComTypes.TYMED.TYMED_HGLOBAL) SaveHGlobal(sm.unionmember, d.Size, target);
                    else if (sm.tymed == ComTypes.TYMED.TYMED_ISTREAM) SaveStream(sm.unionmember, target);
                    else if (sm.tymed == ComTypes.TYMED.TYMED_ISTORAGE) SaveStorage(sm.unionmember, target);
                    else continue;
                }
                finally { try { Native.ReleaseStgMedium(ref sm); } catch { } }
                if (d.Write.HasValue) try { File.SetLastWriteTime(target, d.Write.Value); } catch { }
                saved.Add(target);
            }
            return saved;
        }

        static void SaveHGlobal(IntPtr h, long size, string target)
        {
            IntPtr p = Native.GlobalLock(h);
            try
            {
                long n = (long)Native.GlobalSize(h).ToUInt64();
                if (size >= 0 && size < n) n = size;
                byte[] b = new byte[n];
                if (n > 0) Marshal.Copy(p, b, 0, (int)n);
                File.WriteAllBytes(target, b);
            }
            finally { Native.GlobalUnlock(h); }
        }

        static void SaveStream(IntPtr punk, string target)
        {
            ComTypes.IStream s = (ComTypes.IStream)Marshal.GetObjectForIUnknown(punk);
            IntPtr pRead = Marshal.AllocHGlobal(4);
            try
            {
                try { s.Seek(0, 0, IntPtr.Zero); } catch { }
                using (FileStream fs = new FileStream(target, FileMode.CreateNew, FileAccess.Write))
                {
                    byte[] buf = new byte[65536];
                    while (true)
                    {
                        Marshal.WriteInt32(pRead, 0);
                        s.Read(buf, buf.Length, pRead);
                        int n = Marshal.ReadInt32(pRead);
                        if (n <= 0) break;
                        fs.Write(buf, 0, n);
                    }
                }
            }
            finally { Marshal.FreeHGlobal(pRead); Marshal.ReleaseComObject(s); }
        }

        static void SaveStorage(IntPtr punk, string target)
        {
            IStorage src = (IStorage)Marshal.GetObjectForIUnknown(punk);
            IStorage dst = null;
            try
            {
                int hr = Native.StgCreateDocfile(target, 0x1000 | 0x2 | 0x10, 0, out dst);   // STGM_CREATE | READWRITE | SHARE_EXCLUSIVE
                if (hr != 0) Marshal.ThrowExceptionForHR(hr);
                hr = src.CopyTo(0, IntPtr.Zero, IntPtr.Zero, dst);
                if (hr != 0) Marshal.ThrowExceptionForHR(hr);
                dst.Commit(0);
            }
            finally
            {
                if (dst != null) Marshal.ReleaseComObject(dst);
                Marshal.ReleaseComObject(src);
            }
        }
    }

    // ---------- 일괄 이름 바꾸기 규칙 ----------
    class RenameOptions
    {
        public string Find = "", Replace = ""; public bool Regex, IgnoreCase = true;
        public string Prefix = "", Suffix = "";
        public bool Number; public bool NumberFront = true; public int Start = 1, Digits = 2; public string NumberSep = "_";
        public bool Date; public bool DateFront = true; public bool DateToday; public string DateFormat = "yyMMdd"; public string DateSep = "_";
        public int Case;   // 0 그대로, 1 소문자, 2 대문자
        public bool ChangeExt; public string NewExt = "";
    }

    static class RenameRules
    {
        public static string Apply(RenameOptions o, string name, bool isDir, DateTime modified, int index, DateTime today)
        {
            string ext = isDir ? "" : Path.GetExtension(name);
            string b = isDir ? name : Path.GetFileNameWithoutExtension(name);
            if (!string.IsNullOrEmpty(o.Find))
            {
                if (o.Regex) b = System.Text.RegularExpressions.Regex.Replace(b, o.Find, o.Replace ?? "", o.IgnoreCase ? RegexOptions.IgnoreCase : RegexOptions.None);
                else b = ReplaceText(b, o.Find, o.Replace ?? "", o.IgnoreCase);
            }
            if (o.Case == 1) b = b.ToLowerInvariant(); else if (o.Case == 2) b = b.ToUpperInvariant();
            b = (o.Prefix ?? "") + b + (o.Suffix ?? "");
            if (o.Date)
            {
                string d = (o.DateToday ? today : modified).ToString(string.IsNullOrEmpty(o.DateFormat) ? "yyMMdd" : o.DateFormat);
                b = o.DateFront ? d + (o.DateSep ?? "") + b : b + (o.DateSep ?? "") + d;
            }
            if (o.Number)
            {
                string n = (o.Start + index).ToString(new string('0', Math.Max(1, Math.Min(9, o.Digits))));
                b = o.NumberFront ? n + (o.NumberSep ?? "") + b : b + (o.NumberSep ?? "") + n;
            }
            if (!isDir && o.ChangeExt)
            {
                string e = (o.NewExt ?? "").Trim();
                ext = e.Length == 0 ? "" : (e.StartsWith(".") ? e : "." + e);
            }
            return b + ext;
        }

        static string ReplaceText(string s, string find, string rep, bool ignoreCase)
        {
            if (!ignoreCase) return s.Replace(find, rep);
            StringBuilder sb = new StringBuilder();
            int i = 0;
            while (true)
            {
                int j = s.IndexOf(find, i, StringComparison.OrdinalIgnoreCase);
                if (j < 0) { sb.Append(s, i, s.Length - i); break; }
                sb.Append(s, i, j - i).Append(rep);
                i = j + find.Length;
            }
            return sb.ToString();
        }

        // 각 항목의 문제 (null이면 문제 없음)
        public static string[] Check(string dir, IList<string> oldNames, IList<string> newNames)
        {
            string[] res = new string[newNames.Count];
            HashSet<string> olds = new HashSet<string>(oldNames, StringComparer.OrdinalIgnoreCase);
            Dictionary<string, int> seen = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            for (int i = 0; i < newNames.Count; i++)
            {
                string n = newNames[i];
                if (string.IsNullOrEmpty(n) || n.Trim().Length == 0) { res[i] = "이름이 비어 있음"; continue; }
                if (n.IndexOfAny(FileOps.BadNameChars) >= 0) { res[i] = "쓸 수 없는 문자"; continue; }
                if (n.EndsWith(".") || n.EndsWith(" ")) { res[i] = "끝에 점·빈칸"; continue; }
                int prev;
                if (seen.TryGetValue(n, out prev)) { res[i] = "같은 이름이 겹침"; if (res[prev] == null) res[prev] = "같은 이름이 겹침"; continue; }
                seen[n] = i;
                if (!string.Equals(n, oldNames[i], StringComparison.OrdinalIgnoreCase) && !olds.Contains(n) && dir != null
                    && (File.Exists(Path.Combine(dir, n)) || Directory.Exists(Path.Combine(dir, n)))) res[i] = "이미 있는 이름";
            }
            return res;
        }

        // 두 단계(임시 이름 → 새 이름)로 바꿔 서로 맞바꾸는 경우도 처리. 되돌리기용 (새 경로, 원래 경로) 목록을 돌려줌
        public static List<KeyValuePair<string, string>> Execute(string dir, IList<string> oldNames, IList<string> newNames, out string error)
        {
            error = null;
            List<KeyValuePair<string, string>> done = new List<KeyValuePair<string, string>>();
            List<int> idx = new List<int>();
            for (int i = 0; i < oldNames.Count; i++) if (oldNames[i] != newNames[i]) idx.Add(i);
            string tag = "~qp" + DateTime.Now.Ticks.ToString("x") + "_";
            Dictionary<int, string> temps = new Dictionary<int, string>();
            try
            {
                foreach (int i in idx)
                {
                    string src = Path.Combine(dir, oldNames[i]);
                    string tmp = Path.Combine(dir, tag + i);
                    MovePath(src, tmp);
                    temps[i] = tmp;
                }
                foreach (int i in idx)
                {
                    string dst = Path.Combine(dir, newNames[i]);
                    MovePath(temps[i], dst);
                    temps.Remove(i);
                    done.Add(new KeyValuePair<string, string>(dst, Path.Combine(dir, oldNames[i])));
                }
            }
            catch (Exception ex)
            {
                error = ex.Message;
                foreach (KeyValuePair<int, string> t in temps)
                    try { MovePath(t.Value, Path.Combine(dir, oldNames[t.Key])); } catch { }
            }
            // 이름이 바뀐 폴더의 색도 함께 (맞바꾸기·되돌리기 포함)
            List<KeyValuePair<string, string>> moves = new List<KeyValuePair<string, string>>();
            foreach (KeyValuePair<string, string> d in done) moves.Add(new KeyValuePair<string, string>(d.Value, d.Key));
            if (FolderColors.RenamedMany(moves)) FolderColors.RaiseChanged();
            return done;
        }

        public static void MovePath(string a, string b)
        {
            if (Directory.Exists(a)) Directory.Move(a, b); else File.Move(a, b);
        }
    }

    // ---------- 두 폴더 비교 ----------
    enum DiffKind { OnlyLeft, OnlyRight, LeftNewer, RightNewer, SizeDiff, Same }

    class DiffItem
    {
        public string Rel; public bool IsDir; public DiffKind Kind;
        public long LSize = -1, RSize = -1; public DateTime LTime, RTime;
    }

    static class FolderComparer
    {
        class Info { public bool Dir; public long Size; public DateTime Time; }

        static void Collect(string root, string rel, bool recursive, Dictionary<string, Info> map, ref int count)
        {
            DirectoryInfo di = new DirectoryInfo(Path.Combine(root, rel));
            foreach (FileSystemInfo f in di.EnumerateFileSystemInfos())
            {
                FileAttributes a;
                try { a = f.Attributes; } catch { continue; }
                if ((a & FileAttributes.Hidden) != 0 && (a & FileAttributes.System) != 0) continue;
                string r = rel.Length == 0 ? f.Name : rel + "\\" + f.Name;
                bool dir = (a & FileAttributes.Directory) != 0;
                if (dir)
                {
                    if (recursive)
                    {
                        if ((a & FileAttributes.ReparsePoint) != 0) continue;
                        Info di2 = new Info(); di2.Dir = true; map[r] = di2;
                        try { Collect(root, r, true, map, ref count); } catch { }
                    }
                    else { Info d0 = new Info(); d0.Dir = true; map[r] = d0; }
                }
                else
                {
                    Info i = new Info(); i.Size = ((FileInfo)f).Length; i.Time = f.LastWriteTime; map[r] = i;
                }
                if (++count > 500000) return;
            }
        }

        public static List<DiffItem> Compare(string left, string right, bool recursive)
        {
            Dictionary<string, Info> L = new Dictionary<string, Info>(StringComparer.OrdinalIgnoreCase);
            Dictionary<string, Info> R = new Dictionary<string, Info>(StringComparer.OrdinalIgnoreCase);
            int c = 0;
            Collect(left, "", recursive, L, ref c);
            c = 0;
            Collect(right, "", recursive, R, ref c);
            List<DiffItem> res = new List<DiffItem>();
            foreach (KeyValuePair<string, Info> kv in L)
            {
                Info r;
                DiffItem d = new DiffItem(); d.Rel = kv.Key; d.IsDir = kv.Value.Dir;
                if (!kv.Value.Dir) { d.LSize = kv.Value.Size; d.LTime = kv.Value.Time; }
                if (!R.TryGetValue(kv.Key, out r))
                {
                    // 하위 폴더까지 비교할 때, 통째로 없는 폴더의 안쪽 항목은 폴더 하나로 묶음
                    if (recursive && ParentMissing(kv.Key, R)) continue;
                    d.Kind = DiffKind.OnlyLeft;
                }
                else if (kv.Value.Dir || r.Dir) { if (kv.Value.Dir && r.Dir) continue; d.Kind = DiffKind.SizeDiff; }
                else
                {
                    d.RSize = r.Size; d.RTime = r.Time;
                    double sec = (kv.Value.Time - r.Time).TotalSeconds;
                    if (Math.Abs(sec) <= 2) d.Kind = kv.Value.Size == r.Size ? DiffKind.Same : DiffKind.SizeDiff;
                    else d.Kind = sec > 0 ? DiffKind.LeftNewer : DiffKind.RightNewer;
                }
                res.Add(d);
            }
            foreach (KeyValuePair<string, Info> kv in R)
            {
                if (L.ContainsKey(kv.Key)) continue;
                if (recursive && ParentMissing(kv.Key, L)) continue;
                DiffItem d = new DiffItem(); d.Rel = kv.Key; d.IsDir = kv.Value.Dir; d.Kind = DiffKind.OnlyRight;
                if (!kv.Value.Dir) { d.RSize = kv.Value.Size; d.RTime = kv.Value.Time; }
                res.Add(d);
            }
            res.Sort(delegate (DiffItem a, DiffItem b) { return string.Compare(a.Rel, b.Rel, StringComparison.CurrentCultureIgnoreCase); });
            return res;
        }

        static bool ParentMissing(string rel, Dictionary<string, Info> other)
        {
            int k = rel.LastIndexOf('\\');
            if (k < 0) return false;
            string parent = rel.Substring(0, k);
            return !other.ContainsKey(parent);
        }

        public static string KindText(DiffKind k)
        {
            switch (k)
            {
                case DiffKind.OnlyLeft: return "왼쪽에만";
                case DiffKind.OnlyRight: return "오른쪽에만";
                case DiffKind.LeftNewer: return "왼쪽이 새것";
                case DiffKind.RightNewer: return "오른쪽이 새것";
                case DiffKind.SizeDiff: return "크기 다름";
                default: return "같음";
            }
        }
    }

    // ---------- 본문 글자 꺼내기 (검색용) ----------
    static class TextExtract
    {
        public static readonly HashSet<string> TextExts = new HashSet<string>(StringComparer.OrdinalIgnoreCase) {
            ".txt", ".log", ".md", ".csv", ".tsv", ".ini", ".cfg", ".json", ".xml", ".yml", ".yaml", ".cs", ".py", ".js", ".ts", ".java",
            ".c", ".cpp", ".h", ".sql", ".css", ".bat", ".cmd", ".ps1", ".sh", ".srt", ".smi", ".tex", ".url" };
        public static readonly HashSet<string> OwnDocExts = new HashSet<string>(StringComparer.OrdinalIgnoreCase) {
            ".hwp", ".hwt", ".hwpx", ".hwtx", ".docx", ".docm", ".dotx", ".pptx", ".pptm", ".ppsx", ".xlsx", ".xlsm" };
        public static readonly HashSet<string> FilterExts = new HashSet<string>(StringComparer.OrdinalIgnoreCase) {
            ".pdf", ".doc", ".dot", ".xls", ".xlt", ".ppt", ".pps", ".pot", ".rtf", ".msg", ".eml", ".odt", ".ods", ".odp",
            ".htm", ".html", ".mht", ".mhtml", ".xps", ".vsd", ".vsdx" };

        public static bool CanRead(string ext)
        {
            return TextExts.Contains(ext) || OwnDocExts.Contains(ext) || FilterExts.Contains(ext);
        }

        public static string Get(string path, int maxChars)
        {
            string ext = Path.GetExtension(path);
            if (ext.Equals(".hwp", StringComparison.OrdinalIgnoreCase) || ext.Equals(".hwt", StringComparison.OrdinalIgnoreCase))
                return DocText.Hwp(path, false).Text;
            if (OwnDocExts.Contains(ext)) return DocText.Zipped(path, false).Text;
            if (TextExts.Contains(ext))
            {
                byte[] b = DocText.ReadAll(path, 20L * 1024 * 1024);
                return DocText.Decode(b, b.Length >= 20L * 1024 * 1024);
            }
            if (FilterExts.Contains(ext)) return IFilterText(path, maxChars);
            return null;
        }

        // 윈도우에 등록된 본문 필터(IFilter)로 글자 꺼내기 — PDF(Adobe 등 필터 설치 시), 예전 Office, 메일 등
        public static string IFilterText(string path, int maxChars)
        {
            if (!Native.IsWindows) return null;
            IntPtr punk;
            if (Native.LoadIFilter(path, IntPtr.Zero, out punk) != 0 || punk == IntPtr.Zero) return null;
            IFilter f = null;
            IntPtr buf = IntPtr.Zero;
            try
            {
                f = (IFilter)Marshal.GetObjectForIUnknown(punk);
                Marshal.Release(punk);
                uint flags;
                // CANON_PARAGRAPHS | HARD_LINE_BREAKS | CANON_HYPHENS | CANON_SPACES | APPLY_INDEX_ATTRIBUTES
                if (f.Init(1 | 2 | 4 | 8 | 16, 0, IntPtr.Zero, out flags) < 0) return null;
                StringBuilder sb = new StringBuilder();
                const int Cap = 8192;
                buf = Marshal.AllocHGlobal(Cap * 2 + 2);
                int guard = 0;
                while (sb.Length < maxChars && guard++ < 1000000)
                {
                    Native.STAT_CHUNK st;
                    int hr = f.GetChunk(out st);
                    if (hr == unchecked((int)0x80041700)) break;            // FILTER_E_END_OF_CHUNKS
                    if (hr < 0) { if (hr == unchecked((int)0x80041707) || hr == unchecked((int)0x80041708)) continue; break; }
                    if ((st.flags & 1) == 0) continue;                      // CHUNK_TEXT
                    while (sb.Length < maxChars)
                    {
                        uint n = Cap;
                        int r = f.GetText(ref n, buf);
                        if (r == unchecked((int)0x80041701) || r == unchecked((int)0x80041705)) break;   // NO_MORE_TEXT / NO_TEXT
                        if (r < 0) break;
                        if (n > 0) sb.Append(Marshal.PtrToStringUni(buf, (int)Math.Min(n, (uint)Cap)));
                        if (r == 0x00041709) break;                         // FILTER_S_LAST_TEXT
                    }
                    sb.Append('\n');
                }
                return sb.ToString();
            }
            catch { return null; }
            finally
            {
                if (buf != IntPtr.Zero) Marshal.FreeHGlobal(buf);
                if (f != null) try { Marshal.ReleaseComObject(f); } catch { }
            }
        }

        // 공백으로 나눈 낱말이 모두 들어 있는지, 첫 낱말 주변 문장 조각
        public static bool Match(string text, string[] words, bool matchCase, out string snippet)
        {
            snippet = null;
            if (text == null) return false;
            StringComparison cmp = matchCase ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase;
            int first = -1;
            foreach (string w in words)
            {
                int i = text.IndexOf(w, cmp);
                if (i < 0) return false;
                if (first < 0) first = i;
            }
            if (first >= 0)
            {
                int a = Math.Max(0, first - 40), b = Math.Min(text.Length, first + words[0].Length + 60);
                string s = text.Substring(a, b - a);
                s = Regex.Replace(s, @"\s+", " ").Trim();
                snippet = (a > 0 ? "…" : "") + s + (b < text.Length ? "…" : "");
            }
            return true;
        }

        // "*.hwp;*.pdf", "SP26", "" → 이름 검사
        public static Func<string, bool> NameMatcher(string pattern)
        {
            string p = (pattern ?? "").Trim();
            if (p.Length == 0 || p == "*" || p == "*.*") return delegate (string n) { return true; };
            string[] parts = p.Split(new char[] { ';', ',', '|' }, StringSplitOptions.RemoveEmptyEntries);
            List<Regex> res = new List<Regex>();
            List<string> plain = new List<string>();
            foreach (string x0 in parts)
            {
                string x = x0.Trim();
                if (x.Length == 0) continue;
                if (x.IndexOfAny(new char[] { '*', '?' }) >= 0)
                    res.Add(new Regex("^" + Regex.Escape(x).Replace("\\*", ".*").Replace("\\?", ".") + "$", RegexOptions.IgnoreCase));
                else plain.Add(x);
            }
            return delegate (string n)
            {
                foreach (Regex r in res) if (r.IsMatch(n)) return true;
                foreach (string s in plain) if (n.IndexOf(s, StringComparison.OrdinalIgnoreCase) >= 0) return true;
                return false;
            };
        }
    }
}
