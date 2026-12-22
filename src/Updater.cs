using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Net;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Windows.Forms;

namespace QuadPane
{
    // 자동 업데이트: GitHub 최신 릴리스의 QuadPane.zip을 받아 실행 파일을 바꿔 둠.
    // 실행 중인 exe는 지울 수 없지만 이름은 바꿀 수 있으므로
    // QuadPane.exe → QuadPane.old.exe 로 옮기고 새 파일을 QuadPane.exe 로 넣음. 다음 실행부터 새 버전.
    static class Updater
    {
        public const string Repo = "todayplus/QuadPane";
        public const string AssetName = "QuadPane.zip";
        public static string ApiUrl = "https://api.github.com/repos/" + Repo + "/releases/latest";   // 시험에서 바꿈
        public static string ReleasesPage = "https://github.com/" + Repo + "/releases/latest";
        public static string ExePathOverride;                                                       // 시험용
        public static string CurrentVersionOverride;                                                // 시험용

        public enum State { Latest, Applied, AlreadyApplied, NotWritable, NoAsset, Failed }

        public class Release
        {
            public string Tag, Name, Body, AssetUrl, Digest, Page;
            public Version Version;
        }

        public class Result
        {
            public State State;
            public Release Release;
            public string Message;
            public string Exe;
        }

        public static string ExePath { get { return ExePathOverride ?? Application.ExecutablePath; } }
        public static Version Current { get { return Norm(Parse(CurrentVersionOverride ?? Program.Version)); } }

        static int running;

        // 확인하고, 새 버전이면 받아서 바꿔 둠 (작업 스레드에서 부름)
        public static Result Run()
        {
            if (Interlocked.Exchange(ref running, 1) == 1) return new Result { State = State.Failed, Message = "이미 확인하는 중입니다." };
            try { return RunCore(); }
            catch (Exception ex) { Program.Log(ex); return new Result { State = State.Failed, Message = ex.Message }; }
            finally { Interlocked.Exchange(ref running, 0); }
        }

        static Result RunCore()
        {
            Release r = Latest();
            Result res = new Result { Release = r, Exe = ExePath };
            if (r.Version == null) { res.State = State.Failed; res.Message = "릴리스 버전(" + r.Tag + ")을 읽지 못했습니다."; return res; }
            if (r.Version <= Current) { res.State = State.Latest; return res; }
            if (r.AssetUrl == null) { res.State = State.NoAsset; res.Message = "릴리스에 " + AssetName + " 파일이 없습니다."; return res; }

            string exe = ExePath, dir = Path.GetDirectoryName(exe);
            // 다른 QuadPane 창이 이미 바꿔 두었으면 그대로
            Version onDisk = FileVersion(exe);
            if (onDisk != null && onDisk >= r.Version) { res.State = State.AlreadyApplied; return res; }
            if (!Writable(dir)) { res.State = State.NotWritable; return res; }

            byte[] zip = Download(r.AssetUrl);
            if (!string.IsNullOrEmpty(r.Digest) && r.Digest.StartsWith("sha256:", StringComparison.OrdinalIgnoreCase))
            {
                string want = r.Digest.Substring(7).ToLowerInvariant(), got = Sha256(zip);
                if (want != got) throw new IOException("내려받은 파일이 릴리스의 확인값과 다릅니다. (sha256 " + got.Substring(0, 12) + "…)");
            }

            string stage = Path.Combine(dir, "~qpupdate");
            try { if (Directory.Exists(stage)) Directory.Delete(stage, true); } catch { }
            Directory.CreateDirectory(stage);
            try
            {
                string newExe = null, newManual = null;
                using (MemoryStream ms = new MemoryStream(zip))
                using (ZipArchive za = new ZipArchive(ms, ZipArchiveMode.Read))
                {
                    foreach (ZipArchiveEntry e in za.Entries)
                    {
                        string full = e.FullName.Replace('\\', '/');
                        if (full.Contains("/source/") || full.StartsWith("source/")) continue;
                        string name = e.Name;
                        string to = null;
                        if (string.Equals(name, "QuadPane.exe", StringComparison.OrdinalIgnoreCase) && newExe == null) to = newExe = Path.Combine(stage, "QuadPane.exe");
                        else if (name == "사용설명서.html" && newManual == null) to = newManual = Path.Combine(stage, "사용설명서.html");
                        if (to == null) continue;
                        using (Stream s = e.Open())
                        using (FileStream fs = new FileStream(to, FileMode.Create, FileAccess.Write)) s.CopyTo(fs);
                    }
                }
                if (newExe == null) throw new IOException(AssetName + " 안에 QuadPane.exe가 없습니다.");
                // 진짜 QuadPane 프로그램이고 릴리스와 같은 버전인지 확인
                AssemblyName an = AssemblyName.GetAssemblyName(newExe);
                if (an.Name != "QuadPane") throw new IOException("내려받은 프로그램 이름이 다릅니다 (" + an.Name + ").");
                if (Norm(an.Version) != r.Version) throw new IOException("내려받은 프로그램 버전(" + Norm(an.Version) + ")이 릴리스(" + r.Version + ")와 다릅니다.");

                Swap(exe, newExe);
                if (newManual != null)
                    try { File.Copy(newManual, Path.Combine(dir, "사용설명서.html"), true); } catch (Exception ex) { Program.Log(ex); }
            }
            finally { try { Directory.Delete(stage, true); } catch { } }
            res.State = State.Applied;
            return res;
        }

        // 실행 중인 exe를 옆으로 옮기고 새 exe를 그 자리에
        static void Swap(string exe, string newExe)
        {
            string dir = Path.GetDirectoryName(exe), stem = Path.GetFileNameWithoutExtension(exe);
            string old = Path.Combine(dir, stem + ".old.exe");
            if (File.Exists(old))
            {
                try { File.Delete(old); }
                catch { old = Path.Combine(dir, stem + ".old" + DateTime.Now.ToString("HHmmss") + ".exe"); }   // 다른 창이 아직 쓰는 중
            }
            File.Move(exe, old);
            try { File.Copy(newExe, exe, false); }
            catch
            {
                try { if (File.Exists(exe)) File.Delete(exe); File.Move(old, exe); } catch { }
                throw;
            }
        }

        // 켤 때: 지난 업데이트에서 옆으로 옮긴 옛 exe를 지움
        public static void CleanOld()
        {
            try
            {
                string exe = ExePath, dir = Path.GetDirectoryName(exe), stem = Path.GetFileNameWithoutExtension(exe);
                foreach (string f in Directory.GetFiles(dir, stem + ".old*.exe"))
                    try { File.Delete(f); } catch { }
                string stage = Path.Combine(dir, "~qpupdate");
                if (Directory.Exists(stage)) try { Directory.Delete(stage, true); } catch { }
            }
            catch { }
        }

        static bool Writable(string dir)
        {
            try
            {
                string t = Path.Combine(dir, "~qpwrite" + Guid.NewGuid().ToString("N").Substring(0, 6) + ".tmp");
                File.WriteAllBytes(t, new byte[] { 1 });
                File.Delete(t);
                return true;
            }
            catch { return false; }
        }

        static Version FileVersion(string exe)
        {
            try { return Norm(AssemblyName.GetAssemblyName(exe).Version); } catch { return null; }
        }

        // ---------- GitHub ----------
        static HttpWebRequest Request(string url)
        {
            try { ServicePointManager.SecurityProtocol |= (SecurityProtocolType)3072; } catch { }   // TLS 1.2
            HttpWebRequest q = (HttpWebRequest)WebRequest.Create(url);
            q.UserAgent = "QuadPane/" + Program.Version;
            q.Timeout = 30000;
            q.ReadWriteTimeout = 60000;
            q.AllowAutoRedirect = true;
            try
            {
                IWebProxy p = WebRequest.GetSystemWebProxy();
                if (p != null) { p.Credentials = CredentialCache.DefaultCredentials; q.Proxy = p; }
            }
            catch { }
            return q;
        }

        static byte[] Get(string url, string accept)
        {
            HttpWebRequest q = Request(url);
            if (accept != null) q.Accept = accept;
            using (HttpWebResponse resp = (HttpWebResponse)q.GetResponse())
            using (Stream s = resp.GetResponseStream())
            using (MemoryStream ms = new MemoryStream())
            {
                s.CopyTo(ms);
                return ms.ToArray();
            }
        }

        static byte[] Download(string url)
        {
            byte[] b = Get(url, "application/octet-stream");
            if (b.Length < 1000) throw new IOException("내려받은 파일이 너무 작습니다 (" + b.Length + "바이트).");
            return b;
        }

        public static Release Latest()
        {
            string json = Encoding.UTF8.GetString(Get(ApiUrl, "application/vnd.github+json"));
            return ParseRelease(json);
        }

        public static Release ParseRelease(string json)
        {
            Dictionary<string, object> o = Json.Parse(json) as Dictionary<string, object>;
            if (o == null) throw new IOException("릴리스 정보를 읽지 못했습니다.");
            Release r = new Release();
            r.Tag = Json.Str(o, "tag_name");
            r.Name = Json.Str(o, "name");
            r.Body = Json.Str(o, "body");
            r.Page = Json.Str(o, "html_url") ?? ReleasesPage;
            r.Version = Norm(Parse(r.Tag));
            List<object> assets = o.ContainsKey("assets") ? o["assets"] as List<object> : null;
            if (assets != null)
                foreach (object a0 in assets)
                {
                    Dictionary<string, object> a = a0 as Dictionary<string, object>;
                    if (a == null || !string.Equals(Json.Str(a, "name"), AssetName, StringComparison.OrdinalIgnoreCase)) continue;
                    r.AssetUrl = Json.Str(a, "browser_download_url");
                    r.Digest = Json.Str(a, "digest");
                }
            return r;
        }

        // "v1.3.6" → 1.3.6
        public static Version Parse(string tag)
        {
            if (string.IsNullOrEmpty(tag)) return null;
            string t = tag.Trim().TrimStart('v', 'V');
            int cut = 0;
            while (cut < t.Length && (char.IsDigit(t[cut]) || t[cut] == '.')) cut++;
            t = t.Substring(0, cut).Trim('.');
            Version v;
            if (t.IndexOf('.') < 0) t += ".0";
            return Version.TryParse(t, out v) ? v : null;
        }

        // 1.3.6.0 → 1.3.6 (앞 세 자리만 비교)
        public static Version Norm(Version v)
        {
            if (v == null) return null;
            return new Version(v.Major, v.Minor, Math.Max(0, v.Build));
        }

        static string Sha256(byte[] b)
        {
            using (SHA256 h = SHA256.Create())
            {
                StringBuilder sb = new StringBuilder();
                foreach (byte x in h.ComputeHash(b)) sb.Append(x.ToString("x2"));
                return sb.ToString();
            }
        }

        // 릴리스 설명에서 앞부분만 (안내 창에 보여 줄 것)
        public static string Notes(Release r, int max)
        {
            string b = (r == null ? "" : r.Body ?? "").Replace("\r", "").Trim();
            if (b.Length > max) b = b.Substring(0, max).TrimEnd() + "…";
            return b;
        }
    }

    // 아주 작은 JSON 읽개 (GitHub 릴리스 정보용)
    static class Json
    {
        public static object Parse(string s)
        {
            int i = 0;
            object v = Value(s, ref i);
            return v;
        }

        public static string Str(Dictionary<string, object> o, string key)
        {
            object v;
            return o != null && o.TryGetValue(key, out v) ? v as string : null;
        }

        static void Ws(string s, ref int i) { while (i < s.Length && char.IsWhiteSpace(s[i])) i++; }

        static object Value(string s, ref int i)
        {
            Ws(s, ref i);
            if (i >= s.Length) throw new FormatException("JSON 끝");
            char c = s[i];
            if (c == '{')
            {
                Dictionary<string, object> o = new Dictionary<string, object>();
                i++; Ws(s, ref i);
                if (i < s.Length && s[i] == '}') { i++; return o; }
                while (true)
                {
                    Ws(s, ref i);
                    string k = Text(s, ref i);
                    Ws(s, ref i);
                    if (i >= s.Length || s[i] != ':') throw new FormatException("JSON ':'");
                    i++;
                    o[k] = Value(s, ref i);
                    Ws(s, ref i);
                    if (i < s.Length && s[i] == ',') { i++; continue; }
                    if (i < s.Length && s[i] == '}') { i++; return o; }
                    throw new FormatException("JSON '}'");
                }
            }
            if (c == '[')
            {
                List<object> l = new List<object>();
                i++; Ws(s, ref i);
                if (i < s.Length && s[i] == ']') { i++; return l; }
                while (true)
                {
                    l.Add(Value(s, ref i));
                    Ws(s, ref i);
                    if (i < s.Length && s[i] == ',') { i++; continue; }
                    if (i < s.Length && s[i] == ']') { i++; return l; }
                    throw new FormatException("JSON ']'");
                }
            }
            if (c == '"') return Text(s, ref i);
            if (s.Length - i >= 4 && string.CompareOrdinal(s, i, "true", 0, 4) == 0) { i += 4; return true; }
            if (s.Length - i >= 5 && string.CompareOrdinal(s, i, "false", 0, 5) == 0) { i += 5; return false; }
            if (s.Length - i >= 4 && string.CompareOrdinal(s, i, "null", 0, 4) == 0) { i += 4; return null; }
            int st = i;
            while (i < s.Length && "+-0123456789.eE".IndexOf(s[i]) >= 0) i++;
            if (i == st) throw new FormatException("JSON 값");
            double d;
            double.TryParse(s.Substring(st, i - st), NumberStyles.Float, CultureInfo.InvariantCulture, out d);
            return d;
        }

        static string Text(string s, ref int i)
        {
            if (i >= s.Length || s[i] != '"') throw new FormatException("JSON 문자열");
            i++;
            StringBuilder sb = new StringBuilder();
            while (i < s.Length)
            {
                char c = s[i++];
                if (c == '"') return sb.ToString();
                if (c != '\\') { sb.Append(c); continue; }
                if (i >= s.Length) break;
                char e = s[i++];
                switch (e)
                {
                    case 'n': sb.Append('\n'); break;
                    case 'r': sb.Append('\r'); break;
                    case 't': sb.Append('\t'); break;
                    case 'b': sb.Append('\b'); break;
                    case 'f': sb.Append('\f'); break;
                    case 'u':
                        if (i + 4 <= s.Length) { sb.Append((char)int.Parse(s.Substring(i, 4), NumberStyles.HexNumber, CultureInfo.InvariantCulture)); i += 4; }
                        break;
                    default: sb.Append(e); break;
                }
            }
            throw new FormatException("JSON 문자열 끝");
        }
    }
}
