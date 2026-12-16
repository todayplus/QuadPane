using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Imaging;
using System.Globalization;
using System.IO;
using System.Text;
using System.Xml;

namespace QuadPane
{
    // 직접 그린 미리보기(HTML) 한 건
    class DocView
    {
        public string Dir;            // 임시 폴더 (그림 포함)
        public string HtmlPath;
        public double ContentWidth;   // 창 너비에 맞출 내용 너비(px, 0이면 그대로)
        public string Note;           // 머리줄에 붙일 짧은 안내
        public int Pages;             // 슬라이드·쪽 수 (알 때만)
    }

    // 미리보기용 임시 폴더: %TEMP%\QuadPane\pv\<프로세스>\<번호> — 최근 몇 건은 다시 쓰고 끝날 때 지움
    static class PreviewTemp
    {
        static readonly object gate = new object();
        static int seq;
        static readonly List<KeyValuePair<string, DocView>> cache = new List<KeyValuePair<string, DocView>>();
        const int Keep = 8;

        public static string Root
        {
            get { return Path.Combine(Path.GetTempPath(), "QuadPane", "pv"); }
        }

        static string Mine { get { return Path.Combine(Root, Process.GetCurrentProcess().Id.ToString(CultureInfo.InvariantCulture)); } }

        public static string NewDir()
        {
            int n;
            lock (gate) n = ++seq;
            string d = Path.Combine(Mine, n.ToString(CultureInfo.InvariantCulture));
            if (Directory.Exists(d)) try { Directory.Delete(d, true); } catch { }
            Directory.CreateDirectory(d);
            return d;
        }

        public static string Key(string path, DateTime modified, long size)
        {
            return path.ToLowerInvariant() + "|" + modified.Ticks + "|" + size;
        }

        public static DocView Get(string key)
        {
            lock (gate)
            {
                for (int i = 0; i < cache.Count; i++)
                    if (cache[i].Key == key)
                    {
                        KeyValuePair<string, DocView> kv = cache[i];
                        if (!File.Exists(kv.Value.HtmlPath)) { cache.RemoveAt(i); return null; }
                        cache.RemoveAt(i);
                        cache.Add(kv);
                        return kv.Value;
                    }
            }
            return null;
        }

        public static void Put(string key, DocView v)
        {
            List<string> drop = new List<string>();
            lock (gate)
            {
                cache.RemoveAll(delegate (KeyValuePair<string, DocView> kv) { if (kv.Key == key) { if (kv.Value.Dir != v.Dir) drop.Add(kv.Value.Dir); return true; } return false; });
                cache.Add(new KeyValuePair<string, DocView>(key, v));
                while (cache.Count > Keep) { drop.Add(cache[0].Value.Dir); cache.RemoveAt(0); }
            }
            foreach (string d in drop) try { Directory.Delete(d, true); } catch { }
        }

        // 시작할 때: 끝난 프로세스가 남긴 폴더를 지움
        public static void CleanOld()
        {
            try
            {
                if (!Directory.Exists(Root)) return;
                foreach (string d in Directory.GetDirectories(Root))
                {
                    int pid;
                    if (!int.TryParse(Path.GetFileName(d), out pid)) continue;
                    bool alive = false;
                    try { Process p = Process.GetProcessById(pid); alive = !p.HasExited && p.ProcessName.IndexOf("QuadPane", StringComparison.OrdinalIgnoreCase) >= 0; } catch { }
                    if (!alive && pid != Process.GetCurrentProcess().Id) try { Directory.Delete(d, true); } catch { }
                }
            }
            catch { }
        }

        public static void CleanMine()
        {
            try { if (Directory.Exists(Mine)) Directory.Delete(Mine, true); } catch { }
        }
    }

    // HTML 만들 때 쓰는 공통 도우미
    static class H
    {
        public static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

        public static string Esc(string s)
        {
            if (string.IsNullOrEmpty(s)) return "";
            StringBuilder sb = new StringBuilder(s.Length + 16);
            foreach (char c in s)
            {
                switch (c)
                {
                    case '&': sb.Append("&amp;"); break;
                    case '<': sb.Append("&lt;"); break;
                    case '>': sb.Append("&gt;"); break;
                    case '"': sb.Append("&quot;"); break;
                    default:
                        if (c < 32 && c != '\t' && c != '\n' && c != '\r') break;
                        sb.Append(c);
                        break;
                }
            }
            return sb.ToString();
        }

        public static string N(double v)
        {
            if (double.IsNaN(v) || double.IsInfinity(v)) v = 0;
            return Math.Round(v, 2).ToString("0.##", Inv);
        }

        public static string Css(Color c)
        {
            if (c.A < 255) return "rgba(" + c.R + "," + c.G + "," + c.B + "," + N(c.A / 255.0) + ")";
            return "#" + c.R.ToString("x2") + c.G.ToString("x2") + c.B.ToString("x2");
        }

        public static string FontList(params string[] names)
        {
            List<string> l = new List<string>();
            bool serif = false;
            foreach (string n0 in names)
            {
                if (string.IsNullOrEmpty(n0)) continue;
                string n = n0.Trim();
                if (n.Length == 0 || n.StartsWith("+")) continue;
                string q = "'" + n.Replace("'", "") + "'";
                if (!l.Contains(q)) l.Add(q);
                if (n.IndexOf("명조", StringComparison.Ordinal) >= 0 || n.IndexOf("바탕", StringComparison.Ordinal) >= 0 || n.IndexOf("Batang", StringComparison.OrdinalIgnoreCase) >= 0
                    || n.IndexOf("Myeongjo", StringComparison.OrdinalIgnoreCase) >= 0 || n.IndexOf("Times", StringComparison.OrdinalIgnoreCase) >= 0 || n.IndexOf("serif", StringComparison.OrdinalIgnoreCase) >= 0 && n.IndexOf("sans", StringComparison.OrdinalIgnoreCase) < 0)
                    serif = true;
            }
            if (serif) l.Add("'바탕','Batang','Noto Serif CJK KR',serif");
            else l.Add("'맑은 고딕','Malgun Gothic','Noto Sans CJK KR',sans-serif");
            return string.Join(",", l.ToArray());
        }

        // XML 도우미 (이름공간 없이 이름만으로 찾기)
        public static XmlDocument LoadXml(Stream s)
        {
            XmlDocument d = new XmlDocument();
            d.XmlResolver = null;
            XmlReaderSettings xs = new XmlReaderSettings();
            xs.DtdProcessing = DtdProcessing.Ignore;
            xs.XmlResolver = null;
            using (XmlReader r = XmlReader.Create(s, xs)) d.Load(r);
            return d;
        }

        public static XmlElement Ch(XmlNode n, string local)
        {
            if (n == null) return null;
            for (XmlNode c = n.FirstChild; c != null; c = c.NextSibling)
                if (c.NodeType == XmlNodeType.Element && c.LocalName == local) return (XmlElement)c;
            return null;
        }

        public static XmlElement Ch(XmlNode n, params string[] path)
        {
            XmlNode cur = n;
            foreach (string p in path) { cur = Ch(cur, p); if (cur == null) return null; }
            return (XmlElement)cur;
        }

        public static List<XmlElement> All(XmlNode n, string local)
        {
            List<XmlElement> l = new List<XmlElement>();
            if (n == null) return l;
            for (XmlNode c = n.FirstChild; c != null; c = c.NextSibling)
                if (c.NodeType == XmlNodeType.Element && (local == null || c.LocalName == local)) l.Add((XmlElement)c);
            return l;
        }

        public static XmlElement Desc(XmlNode n, string local)
        {
            if (n == null) return null;
            foreach (XmlNode c in ((XmlElement)n).GetElementsByTagName("*"))
                if (c.LocalName == local) return (XmlElement)c;
            return null;
        }

        public static string A(XmlElement e, string name)
        {
            return e == null ? "" : e.GetAttribute(name);
        }

        public static double D(XmlElement e, string name, double def)
        {
            if (e == null) return def;
            string s = e.GetAttribute(name);
            double v;
            return s.Length > 0 && double.TryParse(s, NumberStyles.Float, Inv, out v) ? v : def;
        }

        public static double? Dn(XmlElement e, string name)
        {
            if (e == null) return null;
            string s = e.GetAttribute(name);
            double v;
            if (s.Length > 0 && double.TryParse(s, NumberStyles.Float, Inv, out v)) return v;
            return null;
        }

        public static bool? Bn(XmlElement e, string name)
        {
            if (e == null || !e.HasAttribute(name)) return null;
            string s = e.GetAttribute(name);
            return s == "1" || s == "true" || s == "on";
        }
    }

    // 그림을 임시 폴더에 내보냄 — IE가 못 그리는 형식(EMF·WMF·TIFF 등)은 PNG로 바꿈
    class ImgStore
    {
        readonly string dir;
        int n;
        readonly Dictionary<string, string> done = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        public ImgStore(string dir) { this.dir = dir; }

        public string Add(string key, byte[] data, string ext)
        {
            if (data == null || data.Length == 0) return null;
            string got;
            if (key != null && done.TryGetValue(key, out got)) return got;
            ext = (ext ?? "").ToLowerInvariant().TrimStart('.');
            string res = null;
            try
            {
                if (ext == "png" || ext == "jpg" || ext == "jpeg" || ext == "gif" || ext == "bmp" || ext == "jfif")
                {
                    string name = "i" + (++n) + "." + (ext == "jfif" ? "jpg" : ext);
                    File.WriteAllBytes(Path.Combine(dir, name), data);
                    res = name;
                }
                else res = Convert(data, ext);
            }
            catch { res = null; }
            if (key != null) done[key] = res;
            return res;
        }

        string Convert(byte[] data, string ext)
        {
            using (MemoryStream ms = new MemoryStream(data))
            using (Image img = Image.FromStream(ms))
            {
                int w = img.Width, h = img.Height;
                Metafile mf = img as Metafile;
                if (mf != null)
                {
                    // 벡터 그림은 넉넉한 크기로 그림
                    double k = Math.Min(4.0, 1600.0 / Math.Max(1, Math.Max(w, h)));
                    if (k < 1) k = 1;
                    w = Math.Max(1, (int)(w * k)); h = Math.Max(1, (int)(h * k));
                    using (Bitmap b = new Bitmap(w, h, PixelFormat.Format32bppArgb))
                    {
                        using (Graphics g = Graphics.FromImage(b))
                        {
                            g.Clear(Color.Transparent);
                            g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
                            g.DrawImage(img, 0, 0, w, h);
                        }
                        return SavePng(b);
                    }
                }
                using (Bitmap b = new Bitmap(img)) return SavePng(b);
            }
        }

        string SavePng(Bitmap b)
        {
            string name = "i" + (++n) + ".png";
            b.Save(Path.Combine(dir, name), ImageFormat.Png);
            return name;
        }
    }
}

namespace QuadPane
{
    // 확장자별로 직접 그리기
    static class DocRender
    {
        public static bool Can(string ext)
        {
            switch ((ext ?? "").ToLowerInvariant())
            {
                case ".pptx": case ".pptm": case ".ppsx": case ".ppsm": case ".potx": case ".potm":
                case ".hwp": case ".hwt": case ".hwpx": case ".hwtx":
                case ".ppt": case ".pps": case ".pot": case ".eml":
                    return true;
            }
            return false;
        }

        public static DocView Make(string path)
        {
            string ext = System.IO.Path.GetExtension(path).ToLowerInvariant();
            switch (ext)
            {
                case ".pptx": case ".pptm": case ".ppsx": case ".ppsm": case ".potx": case ".potm":
                    return SlideDoc.Render(path);
                case ".hwp": case ".hwt":
                    return HwpDoc.Render(path);
                case ".hwpx": case ".hwtx":
                    return HwpxDoc.Render(path);
                case ".ppt": case ".pps": case ".pot":
                    return PptText.Render(path);
                case ".eml":
                    return MailView.Render(path);
            }
            throw new NotSupportedException(ext);
        }
    }
}

namespace QuadPane
{
    // 파워포인트 97-2003(.ppt): 슬라이드별 글자만 (모양은 Office 미리보기 처리기가 있어야 보임)
    static class PptText
    {
        class St { public List<List<string>> Slwt = new List<List<string>>(), Slides = new List<List<string>>(); }

        public static DocView Render(string path)
        {
            Cfb c = new Cfb(DocText.ReadAll(path, 300L * 1024 * 1024));
            byte[] d = c.Read("PowerPoint Document");
            if (d == null) throw new InvalidDataException("파워포인트 97-2003 문서가 아닙니다");
            St st = new St();
            Walk(d, 0, d.Length, st, null, false, 0);
            int n = Math.Max(st.Slwt.Count, st.Slides.Count);
            StringBuilder sb = new StringBuilder();
            sb.Append("<!DOCTYPE html><html><head><meta http-equiv=\"X-UA-Compatible\" content=\"IE=edge\"><meta charset=\"utf-8\"><style>");
            sb.Append("html,body{margin:0;padding:0;background:#e9ecef;font-family:'맑은 고딕','Malgun Gothic',sans-serif}#doc{padding:10px}");
            sb.Append(".sl{background:#fff;margin:0 auto 14px auto;max-width:900px;box-shadow:0 1px 4px rgba(0,0,0,.3);padding:18px 24px}");
            sb.Append(".no{font-size:12px;color:#6b7884;margin-bottom:6px}.ti{font-size:20px;font-weight:bold;margin:0 0 8px 0;color:#1f3b4d}p{margin:3px 0;white-space:pre-wrap;font-size:14px}");
            sb.Append("</style></head><body><div id=\"doc\">");
            for (int i = 0; i < n && i < 500; i++)
            {
                List<string> texts = new List<string>();
                if (i < st.Slwt.Count) foreach (string t in st.Slwt[i]) if (!texts.Contains(t)) texts.Add(t);
                if (i < st.Slides.Count) foreach (string t in st.Slides[i]) if (!texts.Contains(t)) texts.Add(t);
                sb.Append("<div class=\"sl\"><div class=\"no\">슬라이드 ").Append(i + 1).Append("</div>");
                for (int k = 0; k < texts.Count; k++)
                {
                    string t = texts[k].Replace('\v', '\n').Replace("\r", "\n").Trim('\n');
                    if (t.Length == 0) continue;
                    if (k == 0) sb.Append("<div class=\"ti\">").Append(H.Esc(t).Replace("\n", "<br>")).Append("</div>");
                    else foreach (string line in t.Split('\n')) sb.Append("<p>").Append(line.Length > 0 ? H.Esc(line) : "&#160;").Append("</p>");
                }
                if (texts.Count == 0) sb.Append("<p style=\"color:#8a96a3\">(글자 없음)</p>");
                sb.Append("</div>");
            }
            if (n == 0) sb.Append("<div class=\"sl\"><p>슬라이드 글자를 찾지 못했습니다.</p></div>");
            sb.Append("</div></body></html>");
            DocView v = new DocView();
            v.Dir = PreviewTemp.NewDir();
            v.HtmlPath = Path.Combine(v.Dir, "index.html");
            File.WriteAllText(v.HtmlPath, sb.ToString(), new UTF8Encoding(true));
            v.Pages = n;
            v.Note = "PowerPoint 97-2003 형식이라 슬라이드별 글자만 보여줍니다. Microsoft Office가 있으면 슬라이드 모양 그대로 보입니다.";
            return v;
        }

        static void Walk(byte[] d, int start, int end, St st, List<string> target, bool slwt, int depth)
        {
            int pos = start;
            while (pos + 8 <= end && depth < 40)
            {
                int vi = BitConverter.ToUInt16(d, pos), type = BitConverter.ToUInt16(d, pos + 2);
                int len = (int)Math.Min(BitConverter.ToUInt32(d, pos + 4), (uint)(end - pos - 8));
                int inst = vi >> 4, body = pos + 8;
                if ((vi & 0xF) == 0xF)
                {
                    if (type == 0x03EE) { List<string> l = new List<string>(); st.Slides.Add(l); Walk(d, body, body + len, st, l, false, depth + 1); }
                    else if (type == 0x03F8 || type == 0x03F0 || type == 0x0FC9 || type == 0x0FF5) { }   // 마스터·노트·핸드아웃
                    else if (type == 0x0FF0) { if (inst == 0) Walk(d, body, body + len, st, null, true, depth + 1); }
                    else Walk(d, body, body + len, st, target, slwt, depth + 1);
                }
                else
                {
                    if (slwt && type == 0x03F3) { target = new List<string>(); st.Slwt.Add(target); }
                    else if ((type == 0x0FA0 || type == 0x0FA8) && target != null && len > 0)
                    {
                        string t = type == 0x0FA0 ? Encoding.Unicode.GetString(d, body, len & ~1) : Encoding.GetEncoding(28591).GetString(d, body, len);
                        if (t.Trim().Length > 0 && t != "*") target.Add(t);
                    }
                }
                pos = body + len;
            }
        }
    }

    // 메일(.eml) 미리보기: 제목·주소·첨부 + 본문(스크립트·외부 그림 뺌)
    static class MailView
    {
        public static DocView Render(string path)
        {
            MailMessage m = MailMessage.Load(path);
            DocView v = new DocView();
            v.Dir = PreviewTemp.NewDir();
            v.HtmlPath = Path.Combine(v.Dir, "index.html");
            File.WriteAllText(v.HtmlPath, MailHtml.Build(m, false), new UTF8Encoding(true));
            int n = m.Files.Count;
            v.Note = n > 0 ? "첨부 " + n + "개 — 오른쪽 메뉴 '메일 → PDF·첨부 저장'으로 메일 옆에 저장할 수 있습니다." : null;
            return v;
        }
    }
}
