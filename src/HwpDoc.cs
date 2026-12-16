using System;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml;

namespace QuadPane
{
    // 한글 문서(HWP 5.0 · HWPX)를 HTML로 — 글자 모양·문단 모양·표·그림·문단 번호를 살려 쪽 모양으로 보여줌
    abstract class HwpBase
    {
        protected class CharFmt
        {
            public string Han = "", Lat = "";
            public double Pt = 10, Spacing, Ratio = 100;
            public bool B, I, U, S, Sup, Sub;
            public Color Color = Color.Black;
            public Color? Shade;
            string css;
            public string Css()
            {
                if (css != null) return css;
                StringBuilder c = new StringBuilder();
                c.Append("font-family:").Append(H.FontList(Lat, Han)).Append(";font-size:").Append(H.N((Sup || Sub) ? Pt * 0.7 : Pt)).Append("pt");
                if (B) c.Append(";font-weight:bold");
                if (I) c.Append(";font-style:italic");
                if (U || S) c.Append(";text-decoration:").Append(U ? "underline" : "").Append(U && S ? " " : "").Append(S ? "line-through" : "");
                if (Sup) c.Append(";vertical-align:super");
                if (Sub) c.Append(";vertical-align:sub");
                if (Color.ToArgb() != Color.Black.ToArgb()) c.Append(";color:").Append(H.Css(Color));
                if (Shade != null) c.Append(";background:").Append(H.Css(Shade.Value));
                if (Math.Abs(Spacing) >= 1) c.Append(";letter-spacing:").Append(H.N(Spacing / 100.0)).Append("em");
                return css = c.ToString();
            }
        }

        protected class ParaFmt
        {
            public int Align;               // 0 양쪽, 1 왼쪽, 2 오른쪽, 3 가운데, 4 배분, 5 나눔
            public double Left, Right, Indent, Top, Bottom;   // pt
            public int LineType; public double LineVal = 160;  // 0 비율(%), 1 고정(pt), 2 여백만, 3 최소
            public int HeadType, HeadId, Level;                 // 1 개요, 2 번호, 3 글머리표
            public bool PageBreakBefore;
            string css;
            public string Css()
            {
                if (css != null) return css;
                StringBuilder c = new StringBuilder();
                c.Append("text-align:").Append(Align == 1 ? "left" : Align == 2 ? "right" : Align == 3 ? "center" : "justify");
                double left = Left, ind = Indent;
                if (ind < 0) { left += -ind; }   // 내어쓰기: 둘째 줄부터 들어감
                if (Math.Abs(left) > 0.01) c.Append(";padding-left:").Append(H.N(left)).Append("pt");
                if (Math.Abs(Right) > 0.01) c.Append(";padding-right:").Append(H.N(Right)).Append("pt");
                if (Math.Abs(ind) > 0.01) c.Append(";text-indent:").Append(H.N(ind)).Append("pt");
                if (Top > 0.01) c.Append(";margin-top:").Append(H.N(Top)).Append("pt");
                if (Bottom > 0.01) c.Append(";margin-bottom:").Append(H.N(Bottom)).Append("pt");
                if (LineType == 1) c.Append(";line-height:").Append(H.N(Math.Max(1, LineVal))).Append("pt");
                else if (LineType == 0) c.Append(";line-height:").Append(H.N(Math.Max(0.6, LineVal / 100.0 * 1.0)));
                return css = c.ToString();
            }
        }

        protected class Edge { public int Type; public double Mm = 0.12; public Color Color = Color.Black; }
        protected class BorderFill { public Edge L = new Edge(), R = new Edge(), T = new Edge(), B = new Edge(); public Color? Fill; }

        protected class NumLevel { public string Format = "^1."; public int Type; public int Start = 1; public int CharShape = -1; }
        protected class Numbering { public NumLevel[] Levels = new NumLevel[10]; }

        protected readonly List<CharFmt> chars = new List<CharFmt>();
        protected readonly List<ParaFmt> paras = new List<ParaFmt>();
        protected readonly List<BorderFill> borders = new List<BorderFill>();
        protected readonly List<Numbering> nums = new List<Numbering>();
        protected readonly List<string> bullets = new List<string>();
        protected ImgStore imgs;
        protected double PageW = 595.3, PageH = 841.9, ML = 56.7, MR = 56.7, MT = 42.5, MB = 42.5;   // pt (A4, 한글 기본 여백 근사)
        protected int outlineNum = 1;
        readonly Dictionary<int, int[]> counters = new Dictionary<int, int[]>();
        protected string note;
        protected int pageCount = 1;

        protected CharFmt CF(int id) { return id >= 0 && id < chars.Count ? chars[id] : (chars.Count > 0 ? chars[0] : new CharFmt()); }
        protected ParaFmt PF(int id) { return id >= 0 && id < paras.Count ? paras[id] : new ParaFmt(); }
        protected BorderFill BF(int id1) { return id1 >= 1 && id1 <= borders.Count ? borders[id1 - 1] : null; }

        // ---------- 문단 쓰기 ----------
        protected class DocW
        {
            public readonly StringBuilder Sb = new StringBuilder();
            string pCss, head, emptyCss, spanCss;
            int align;
            bool pOpen, pHad;

            public void Begin(ParaFmt pf, string headHtml, string emptySpan)
            {
                pCss = pf.Css(); head = headHtml; emptyCss = emptySpan; align = pf.Align;
                pOpen = pHad = false; spanCss = null;
            }

            void Open()
            {
                if (pOpen) return;
                Sb.Append("<p style=\"").Append(pCss).Append("\">");
                if (head != null) { Sb.Append(head); head = null; }
                pOpen = true; pHad = true; spanCss = null;
            }

            void CloseSpan() { if (spanCss != null) { Sb.Append("</span>"); spanCss = null; } }

            public void Text(string t, string css)
            {
                if (t.Length == 0) return;
                Open();
                if (spanCss != css) { CloseSpan(); Sb.Append("<span style=\"").Append(css).Append("\">"); spanCss = css; }
                Sb.Append(H.Esc(t));
            }

            public void Br() { Open(); CloseSpan(); Sb.Append("<br>"); }

            public void Inline(string html) { Open(); CloseSpan(); Sb.Append(html); }

            public void Block(string html)
            {
                if (pOpen) { CloseSpan(); Sb.Append("</p>"); pOpen = false; }
                string m = align == 3 ? "margin-left:auto;margin-right:auto" : align == 2 ? "margin-left:auto" : "";
                Sb.Append(html.Replace("{ALIGN}", m));
                pHad = true;
            }

            public void End()
            {
                if (pOpen) { CloseSpan(); Sb.Append("</p>"); pOpen = false; }
                else if (!pHad)
                {
                    Sb.Append("<p style=\"").Append(pCss).Append("\">").Append(head ?? "").Append("<span style=\"").Append(emptyCss).Append("\">&#160;</span></p>");
                    head = null;
                }
            }

            public void PageBreak(double w, double h, string pad)
            {
                if (pOpen) { CloseSpan(); Sb.Append("</p>"); pOpen = false; }
                Sb.Append("</div><div class=\"pg\" style=\"width:").Append(H.N(w)).Append("pt;min-height:").Append(H.N(h)).Append("pt;padding:").Append(pad).Append("\">");
            }
        }

        // 문단 머리(번호·글머리표)
        protected string Head(ParaFmt pf, string fallbackCss)
        {
            if (pf.HeadType == 3)
            {
                string ch = pf.HeadId >= 1 && pf.HeadId <= bullets.Count ? bullets[pf.HeadId - 1] : "•";
                return "<span style=\"" + fallbackCss + ";text-indent:0\">" + H.Esc(ch) + "&#160;</span>";
            }
            if (pf.HeadType != 1 && pf.HeadType != 2) return null;
            int id = pf.HeadType == 1 ? outlineNum : pf.HeadId;
            if (id < 1 || id > nums.Count) return null;
            Numbering n = nums[id - 1];
            int lv = Math.Max(0, Math.Min(9, pf.Level));
            int[] c;
            if (!counters.TryGetValue(id, out c)) { c = new int[10]; counters[id] = c; }
            NumLevel me = n.Levels[lv] ?? new NumLevel();
            c[lv] = c[lv] == 0 ? me.Start : c[lv] + 1;
            for (int i = lv + 1; i < 10; i++) c[i] = 0;
            string f = me.Format ?? "";
            if (f.Length == 0) return null;
            string text = Regex.Replace(f, @"\^(\d)", delegate (Match m)
            {
                int k = m.Groups[1].Value[0] - '1';
                if (k < 0 || k > 9) return "";
                NumLevel l = n.Levels[k] ?? new NumLevel();
                int v = c[k] == 0 ? l.Start : c[k];
                return NumText(v, l.Type);
            });
            string css = me.CharShape >= 0 && me.CharShape < chars.Count ? chars[me.CharShape].Css() : fallbackCss;
            return "<span style=\"" + css + "\">" + H.Esc(text) + "&#160;</span>";
        }

        protected static string NumText(int v, int type)
        {
            switch (type)
            {
                case 1: return v >= 1 && v <= 20 ? ((char)(0x2460 + v - 1)).ToString() : v.ToString();
                case 2: return Roman(v);
                case 3: return Roman(v).ToLowerInvariant();
                case 4: return Alpha(v);
                case 5: return Alpha(v).ToLowerInvariant();
                case 6: return v >= 1 && v <= 26 ? ((char)(0x24B6 + v - 1)).ToString() : Alpha(v);
                case 7: return v >= 1 && v <= 26 ? ((char)(0x24D0 + v - 1)).ToString() : Alpha(v).ToLowerInvariant();
                case 8: return Cycle("가나다라마바사아자차카타파하", v);
                case 9: return v >= 1 && v <= 14 ? ((char)(0x326E + v - 1)).ToString() : Cycle("가나다라마바사아자차카타파하", v);
                case 10: return Cycle("ㄱㄴㄷㄹㅁㅂㅅㅇㅈㅊㅋㅌㅍㅎ", v);
                case 11: return v >= 1 && v <= 14 ? ((char)(0x3260 + v - 1)).ToString() : Cycle("ㄱㄴㄷㄹㅁㅂㅅㅇㅈㅊㅋㅌㅍㅎ", v);
                case 12: return Cycle("일이삼사오육칠팔구십", v);
                case 13: return Cycle("一二三四五六七八九十", v);
                case 14: return v >= 1 && v <= 10 ? ((char)(0x3280 + v - 1)).ToString() : v.ToString();
                case 15: return Cycle("갑을병정무기경신임계", v);
                case 16: return Cycle("甲乙丙丁戊己庚辛壬癸", v);
            }
            return v.ToString(CultureInfo.InvariantCulture);
        }

        static string Cycle(string set, int v) { return v >= 1 ? set[(v - 1) % set.Length].ToString() : v.ToString(); }

        static string Alpha(int n)
        {
            string s = "";
            while (n > 0) { n--; s = (char)('A' + n % 26) + s; n /= 26; }
            return s;
        }

        static string Roman(int n)
        {
            if (n <= 0) return n.ToString();
            int[] v = { 1000, 900, 500, 400, 100, 90, 50, 40, 10, 9, 5, 4, 1 };
            string[] r = { "M", "CM", "D", "CD", "C", "XC", "L", "XL", "X", "IX", "V", "IV", "I" };
            StringBuilder s = new StringBuilder();
            for (int i = 0; i < v.Length; i++) while (n >= v[i]) { s.Append(r[i]); n -= v[i]; }
            return s.ToString();
        }

        protected static string BulletText(int ch)
        {
            if (ch >= 0xF000 && ch <= 0xF0FF)
            {
                switch (ch & 0xFF)
                {
                    case 0x6C: return "●"; case 0x6E: return "■"; case 0x71: return "❑"; case 0x76: return "❖"; case 0x75: return "◆";
                    case 0xD8: return "➢"; case 0xFC: return "✓"; case 0xA7: return "▪"; case 0xA1: return "○"; case 0x9F: return "•";
                }
                return "•";
            }
            return ch > 0 ? ((char)ch).ToString() : "•";
        }

        protected static string EdgeCss(string side, Edge e)
        {
            if (e == null || e.Type == 0) return "border-" + side + ":none;";
            string style;
            switch (e.Type)
            {
                case 2: case 4: case 5: case 6: style = "dashed"; break;
                case 3: case 7: style = "dotted"; break;
                case 8: case 9: case 10: case 11: style = "double"; break;
                case 14: style = "inset"; break;
                case 15: style = "outset"; break;
                case 16: style = "groove"; break;
                case 17: style = "ridge"; break;
                default: style = "solid"; break;
            }
            double mm = style == "double" ? Math.Max(e.Mm, 0.6) : e.Mm;
            return "border-" + side + ":" + H.N(Math.Max(0.1, mm)) + "mm " + style + " " + H.Css(e.Color) + ";";
        }

        protected static readonly double[] WidthMm = { 0.1, 0.12, 0.15, 0.2, 0.25, 0.3, 0.4, 0.5, 0.6, 0.7, 1.0, 1.5, 2.0, 3.0, 4.0, 5.0 };

        // 표: 칸 목록 → HTML
        protected class Cell
        {
            public int Row, Col, RowSpan = 1, ColSpan = 1, VAlign;
            public double W, Hh, PL = 1.4, PR = 1.4, PT = 0.5, PB = 0.5;   // pt
            public BorderFill Bf;
            public string Html = "";
        }

        protected string TableHtml(List<Cell> cells, int rows, int cols)
        {
            if (cells.Count == 0) return "";
            if (rows <= 0) foreach (Cell c in cells) rows = Math.Max(rows, c.Row + c.RowSpan);
            if (cols <= 0) foreach (Cell c in cells) cols = Math.Max(cols, c.Col + c.ColSpan);
            double[] cw = new double[Math.Max(1, cols)];
            foreach (Cell c in cells) if (c.ColSpan == 1 && c.Col < cols && cw[c.Col] <= 0) cw[c.Col] = c.W;
            foreach (Cell c in cells)
            {
                if (c.ColSpan <= 1 || c.Col + c.ColSpan > cols) continue;
                double known = 0; int unknown = 0;
                for (int i = c.Col; i < c.Col + c.ColSpan; i++) { if (cw[i] > 0) known += cw[i]; else unknown++; }
                if (unknown > 0) for (int i = c.Col; i < c.Col + c.ColSpan; i++) if (cw[i] <= 0) cw[i] = Math.Max(1, (c.W - known) / unknown);
            }
            double total = 0;
            for (int i = 0; i < cols; i++) { if (cw[i] <= 0) cw[i] = 30; total += cw[i]; }
            StringBuilder sb = new StringBuilder();
            sb.Append("<table class=\"ht\" style=\"width:").Append(H.N(total)).Append("pt;{ALIGN}\"><colgroup>");
            for (int i = 0; i < cols; i++) sb.Append("<col style=\"width:").Append(H.N(cw[i])).Append("pt\">");
            sb.Append("</colgroup>");
            cells.Sort(delegate (Cell a, Cell b) { int r = a.Row.CompareTo(b.Row); return r != 0 ? r : a.Col.CompareTo(b.Col); });
            int ri = -1;
            foreach (Cell c in cells)
            {
                while (ri < c.Row) { if (ri >= 0) sb.Append("</tr>"); ri++; sb.Append("<tr>"); }
                sb.Append("<td");
                if (c.ColSpan > 1) sb.Append(" colspan=\"").Append(c.ColSpan).Append('"');
                if (c.RowSpan > 1) sb.Append(" rowspan=\"").Append(c.RowSpan).Append('"');
                sb.Append(" style=\"height:").Append(H.N(Math.Max(1, c.Hh - c.PT - c.PB))).Append("pt;padding:").Append(H.N(c.PT)).Append("pt ").Append(H.N(c.PR)).Append("pt ")
                  .Append(H.N(c.PB)).Append("pt ").Append(H.N(c.PL)).Append("pt;vertical-align:").Append(c.VAlign == 1 ? "middle" : c.VAlign == 2 ? "bottom" : "top").Append(';');
                if (c.Bf != null)
                {
                    sb.Append(EdgeCss("left", c.Bf.L)).Append(EdgeCss("right", c.Bf.R)).Append(EdgeCss("top", c.Bf.T)).Append(EdgeCss("bottom", c.Bf.B));
                    if (c.Bf.Fill != null) sb.Append("background:").Append(H.Css(c.Bf.Fill.Value)).Append(';');
                }
                sb.Append("\">").Append(c.Html).Append("</td>");
            }
            if (ri >= 0) sb.Append("</tr>");
            sb.Append("</table>");
            return sb.ToString();
        }

        protected string PagePad() { return H.N(MT) + "pt " + H.N(MR) + "pt " + H.N(MB) + "pt " + H.N(ML) + "pt"; }

        protected string Wrap(string body)
        {
            double cw = Math.Max(100, PageW - ML - MR), ch = Math.Max(100, PageH - MT - MB);
            StringBuilder sb = new StringBuilder();
            sb.Append("<!DOCTYPE html><html><head><meta http-equiv=\"X-UA-Compatible\" content=\"IE=edge\"><meta charset=\"utf-8\"><style>");
            sb.Append("html,body{margin:0;padding:0;background:#e9ecef}#doc{padding:10px 0}");
            sb.Append(".pg{background:#fff;margin:0 auto 14px auto;box-shadow:0 1px 4px rgba(0,0,0,.3);overflow:hidden;font-family:").Append(H.FontList("함초롬바탕")).Append(";font-size:10pt}");
            sb.Append("p{margin:0;white-space:pre-wrap;word-wrap:break-word}");
            sb.Append("table.ht{border-collapse:collapse;table-layout:fixed;margin-top:1pt;margin-bottom:1pt}table.ht td{overflow:hidden;word-wrap:break-word}");
            sb.Append(".eq{font-family:'Cambria Math','Times New Roman',serif;font-style:italic;color:#333}");
            sb.Append(".tbx{display:inline-block;vertical-align:top;border:1px solid #999;overflow:hidden;text-indent:0}");
            sb.Append("img{vertical-align:bottom}");
            sb.Append("</style></head><body><div id=\"doc\"><div class=\"pg\" style=\"width:").Append(H.N(cw)).Append("pt;min-height:").Append(H.N(ch)).Append("pt;padding:").Append(PagePad()).Append("\">");
            sb.Append(body);
            sb.Append("</div></div></body></html>");
            return sb.ToString();
        }

        protected DocView Finish(string dir, string body)
        {
            DocView v = new DocView();
            v.Dir = dir;
            v.HtmlPath = Path.Combine(dir, "index.html");
            File.WriteAllText(v.HtmlPath, Wrap(body), new UTF8Encoding(true));
            v.ContentWidth = PageW * 96 / 72 + 24;
            v.Note = note;
            v.Pages = pageCount;
            return v;
        }
    }

    // ---------- HWP 5.0 ----------
    class HwpDoc : HwpBase
    {
        const int TagIdMappings = 17, TagBinData = 18, TagFaceName = 19, TagBorderFill = 20, TagCharShape = 21, TagNumbering = 23, TagBullet = 24, TagParaShape = 25;
        const int TagParaHeader = 66, TagParaText = 67, TagParaCharShape = 68, TagCtrlHeader = 71, TagListHeader = 72, TagPageDef = 73,
            TagShapeComponent = 76, TagTable = 77, TagPicture = 85, TagEqEdit = 88;

        struct Rec { public int Tag, Level, Off, Len; }

        byte[] data;   // 현재 구역 바이트
        List<Rec> recs;
        uint version;
        readonly Dictionary<int, string> binImg = new Dictionary<int, string>();
        Cfb cfb;
        bool compressed;
        readonly List<KeyValuePair<int, string>> binDefs = new List<KeyValuePair<int, string>>();   // 순서대로 (저장 번호, 확장자)
        bool pageSet;

        public static DocView Render(string path)
        {
            HwpDoc d = new HwpDoc();
            string dir = PreviewTemp.NewDir();
            d.imgs = new ImgStore(dir);
            return d.Finish(dir, d.Build(path));
        }

        string Build(string path)
        {
            byte[] all = DocText.ReadAll(path, 300L * 1024 * 1024);
            cfb = new Cfb(all);
            byte[] hdr = cfb.Read("FileHeader");
            if (hdr == null || hdr.Length < 40 || Encoding.ASCII.GetString(hdr, 0, 17) != "HWP Document File")
                throw new InvalidDataException("HWP 5.0 형식이 아닙니다");
            version = BitConverter.ToUInt32(hdr, 32);
            uint props = BitConverter.ToUInt32(hdr, 36);
            compressed = (props & 1) != 0;
            bool password = (props & 2) != 0, dist = (props & 4) != 0;
            if (password || dist)
            {
                byte[] pt = cfb.Read("PrvText");
                string t = pt != null ? Encoding.Unicode.GetString(pt, 0, pt.Length & ~1) : "";
                note = password ? "암호가 걸린 문서라 문서에 저장된 앞부분 글자만 보여줍니다." : "배포용 문서라 문서에 저장된 앞부분 글자만 보여줍니다.";
                return PlainParas(t);
            }
            byte[] di = cfb.Read("DocInfo");
            if (di != null && compressed) di = Inflate(di);
            if (di != null) DocInfo(di);
            List<Cfb.Entry> secs = cfb.Children("BodyText");
            secs.Sort(delegate (Cfb.Entry a, Cfb.Entry b) { return SecNo(a.Name).CompareTo(SecNo(b.Name)); });
            StringBuilder body = new StringBuilder();
            int totalChars = 0;
            foreach (Cfb.Entry e in secs)
            {
                if (!e.Name.StartsWith("Section")) continue;
                byte[] raw = cfb.Read(e);
                if (raw == null) continue;
                data = compressed ? Inflate(raw) : raw;
                recs = Records(data);
                if (body.Length > 0) { DocW pw = new DocW(); pw.PageBreak(PageW - ML - MR, PageH - MT - MB, PagePad()); body.Append(pw.Sb); pageCount++; }
                if (!pageSet) FindPage();
                int i = 0;
                DocW w = new DocW();
                ParaList(ref i, 0, int.MaxValue, w, true);
                body.Append(w.Sb);
                totalChars += data.Length;
                if (body.Length > 6 * 1024 * 1024) { note = "문서가 길어 앞부분만 보여줍니다."; break; }
            }
            return body.ToString();
        }

        static int SecNo(string name)
        {
            int n;
            return int.TryParse(name.Substring(Math.Min(7, name.Length)), out n) ? n : 9999;
        }

        static byte[] Inflate(byte[] raw)
        {
            try
            {
                using (MemoryStream src = new MemoryStream(raw))
                using (DeflateStream ds = new DeflateStream(src, CompressionMode.Decompress))
                using (MemoryStream dst = new MemoryStream())
                {
                    byte[] buf = new byte[65536];
                    int n;
                    while ((n = ds.Read(buf, 0, buf.Length)) > 0) { dst.Write(buf, 0, n); if (dst.Length > 256L * 1024 * 1024) break; }
                    return dst.ToArray();
                }
            }
            catch (InvalidDataException) { return raw; }
        }

        static List<Rec> Records(byte[] d)
        {
            List<Rec> l = new List<Rec>();
            int pos = 0;
            while (pos + 4 <= d.Length)
            {
                uint h = BitConverter.ToUInt32(d, pos); pos += 4;
                Rec r = new Rec();
                r.Tag = (int)(h & 0x3FF);
                r.Level = (int)((h >> 10) & 0x3FF);
                int size = (int)((h >> 20) & 0xFFF);
                if (size == 0xFFF) { if (pos + 4 > d.Length) break; size = (int)BitConverter.ToUInt32(d, pos); pos += 4; }
                if (size < 0 || pos + size > d.Length) break;
                r.Off = pos; r.Len = size;
                l.Add(r);
                pos += size;
            }
            return l;
        }

        static int U16(byte[] d, int off, int end) { return off + 2 <= end ? BitConverter.ToUInt16(d, off) : 0; }
        static int I32(byte[] d, int off, int end) { return off + 4 <= end ? BitConverter.ToInt32(d, off) : 0; }
        static uint U32(byte[] d, int off, int end) { return off + 4 <= end ? BitConverter.ToUInt32(d, off) : 0; }
        static Color Rgb(uint v) { return Color.FromArgb((int)(v & 0xFF), (int)((v >> 8) & 0xFF), (int)((v >> 16) & 0xFF)); }

        static string Bstr(byte[] d, int off, int end, out int next)
        {
            int n = U16(d, off, end);
            int s = off + 2;
            if (s + n * 2 > end) { next = end; return ""; }
            next = s + n * 2;
            return Encoding.Unicode.GetString(d, s, n * 2);
        }

        // ---------- 문서 정보 ----------
        void DocInfo(byte[] d)
        {
            List<Rec> rs = Records(d);
            int[] faceCounts = new int[7];
            List<string> faces = new List<string>();
            foreach (Rec r in rs)
            {
                int end = r.Off + r.Len;
                switch (r.Tag)
                {
                    case TagIdMappings:
                        for (int k = 0; k < 7; k++) faceCounts[k] = I32(d, r.Off + 4 + k * 4, end);
                        break;
                    case TagFaceName:
                        { int nx; faces.Add(Bstr(d, r.Off + 1, end, out nx)); break; }
                    case TagBinData:
                        {
                            int attr = U16(d, r.Off, end);
                            int type = attr & 0xF;
                            if (type == 1 || type == 2)
                            {
                                int sid = U16(d, r.Off + 2, end);
                                int nx;
                                string ext = Bstr(d, r.Off + 4, end, out nx);
                                binDefs.Add(new KeyValuePair<int, string>(sid | ((attr >> 4 & 3) << 16), ext));
                            }
                            else binDefs.Add(new KeyValuePair<int, string>(-1, ""));
                            break;
                        }
                    case TagBorderFill:
                        {
                            BorderFill b = new BorderFill();
                            Edge[] es = { b.L, b.R, b.T, b.B };
                            for (int k = 0; k < 4; k++)
                            {
                                int o = r.Off + 2 + k * 6;
                                if (o + 6 > end) break;
                                es[k].Type = d[o];
                                es[k].Mm = WidthMm[Math.Min(15, d[o + 1] & 0xF)];
                                es[k].Color = Rgb(U32(d, o + 2, end));
                            }
                            uint ft = U32(d, r.Off + 32, end);
                            if ((ft & 1) != 0)
                            {
                                uint bg = U32(d, r.Off + 36, end);
                                if ((bg & 0xFF000000) == 0 && bg != 0xFFFFFF) b.Fill = Rgb(bg);
                            }
                            borders.Add(b);
                            break;
                        }
                    case TagCharShape:
                        {
                            CharFmt c = new CharFmt();
                            int han = U16(d, r.Off, end), lat = U16(d, r.Off + 2, end);
                            c.Han = Face(faces, faceCounts, 0, han);
                            c.Lat = Face(faces, faceCounts, 1, lat);
                            c.Ratio = r.Off + 14 < end ? d[r.Off + 14] : 100;
                            c.Spacing = r.Off + 21 < end ? (sbyte)d[r.Off + 21] : 0;
                            int rel = r.Off + 28 < end ? d[r.Off + 28] : 100;
                            int baseSize = I32(d, r.Off + 42, end);
                            c.Pt = Math.Max(1, baseSize / 100.0 * (rel > 0 ? rel : 100) / 100.0);
                            uint attr = U32(d, r.Off + 46, end);
                            c.I = (attr & 1) != 0; c.B = (attr & 2) != 0;
                            c.U = ((attr >> 2) & 3) != 0;
                            c.Sup = (attr & (1u << 15)) != 0; c.Sub = (attr & (1u << 16)) != 0;
                            c.S = ((attr >> 18) & 7) != 0;
                            c.Color = Rgb(U32(d, r.Off + 52, end));
                            uint shade = U32(d, r.Off + 60, end);
                            if (r.Off + 64 <= end && shade != 0xFFFFFFFF && (shade & 0xFF000000) == 0 && shade != 0xFFFFFF) c.Shade = Rgb(shade);
                            chars.Add(c);
                            break;
                        }
                    case TagParaShape:
                        {
                            ParaFmt p = new ParaFmt();
                            uint a1 = U32(d, r.Off, end);
                            p.Align = (int)((a1 >> 2) & 7);
                            p.Left = I32(d, r.Off + 4, end) / 200.0;
                            p.Right = I32(d, r.Off + 8, end) / 200.0;
                            p.Indent = I32(d, r.Off + 12, end) / 200.0;
                            p.Top = I32(d, r.Off + 16, end) / 200.0;
                            p.Bottom = I32(d, r.Off + 20, end) / 200.0;
                            p.HeadType = (int)((a1 >> 23) & 3);
                            p.Level = (int)((a1 >> 25) & 7);
                            p.HeadId = U16(d, r.Off + 30, end);
                            p.PageBreakBefore = (a1 & (1u << 19)) != 0;
                            if (version >= 0x05000205 && r.Len >= 54)
                            {
                                p.LineType = (int)(U32(d, r.Off + 46, end) & 0x1F);
                                int v = I32(d, r.Off + 50, end);
                                p.LineVal = p.LineType == 0 ? v : v / 100.0;
                            }
                            else
                            {
                                p.LineType = (int)(a1 & 3);
                                int v = I32(d, r.Off + 24, end);
                                p.LineVal = p.LineType == 0 ? v : v / 100.0;
                            }
                            if (p.LineType == 0 && (p.LineVal < 50 || p.LineVal > 500)) p.LineVal = 160;
                            paras.Add(p);
                            break;
                        }
                    case TagNumbering:
                        {
                            Numbering n = new Numbering();
                            int o = r.Off;
                            for (int k = 0; k < 7 && o + 12 <= end; k++)
                            {
                                NumLevel l = new NumLevel();
                                uint fl = U32(d, o, end);
                                l.Type = (int)((fl >> 5) & 0xF);
                                l.CharShape = I32(d, o + 8, end);
                                int nx;
                                l.Format = Bstr(d, o + 12, end, out nx);
                                o = nx;
                                n.Levels[k] = l;
                            }
                            int start = U16(d, o, end);
                            o += 2;
                            for (int k = 0; k < 7; k++)
                            {
                                if (n.Levels[k] == null) continue;
                                int ls = o + k * 4 + 4 <= end ? I32(d, o + k * 4, end) : start;
                                n.Levels[k].Start = Math.Max(0, ls > 0 ? ls : Math.Max(1, start));
                            }
                            nums.Add(n);
                            break;
                        }
                    case TagBullet:
                        bullets.Add(BulletText(U16(d, r.Off + 12, end)));
                        break;
                }
            }
        }

        static string Face(List<string> faces, int[] counts, int lang, int id)
        {
            int baseIdx = 0;
            for (int k = 0; k < lang; k++) baseIdx += counts[k];
            int i = baseIdx + id;
            if (counts[lang] > 0 && id >= counts[lang]) return "";
            return i >= 0 && i < faces.Count ? faces[i] : "";
        }

        void FindPage()
        {
            foreach (Rec r in recs)
            {
                if (r.Tag != TagPageDef || r.Len < 40) continue;
                int end = r.Off + r.Len;
                double w = I32(data, r.Off, end) / 100.0, h = I32(data, r.Off + 4, end) / 100.0;
                double ml = I32(data, r.Off + 8, end) / 100.0, mr = I32(data, r.Off + 12, end) / 100.0;
                double mt = I32(data, r.Off + 16, end) / 100.0, mb = I32(data, r.Off + 20, end) / 100.0;
                double hd = I32(data, r.Off + 24, end) / 100.0, ft = I32(data, r.Off + 28, end) / 100.0, gut = I32(data, r.Off + 32, end) / 100.0;
                uint attr = U32(data, r.Off + 36, end);
                if ((attr & 1) != 0 && w < h) { double t = w; w = h; h = t; }
                if (w > 50 && h > 50)
                {
                    PageW = w; PageH = h; ML = ml + gut; MR = mr; MT = mt + hd; MB = mb + ft;
                    if (ML + MR > PageW * 0.8) { ML = MR = PageW * 0.08; }
                    pageSet = true;
                }
                return;
            }
        }

        // 구역 안의 문단 목록 (레벨 level, 최대 count개)
        void ParaList(ref int i, int level, int count, DocW w, bool top)
        {
            int n = 0;
            while (i < recs.Count && n < count)
            {
                Rec r = recs[i];
                if (r.Level < level) break;
                if (r.Level > level || r.Tag != TagParaHeader) { if (r.Level == level && r.Tag != TagParaHeader) break; i++; continue; }
                int end = i + 1;
                while (end < recs.Count && recs[end].Level > level) end++;
                Paragraph(i, end, w, top);
                i = end;
                n++;
            }
        }

        void Paragraph(int start, int end, DocW w, bool top)
        {
            Rec h = recs[start];
            int hend = h.Off + h.Len;
            int psId = U16(data, h.Off + 8, hend);
            int brk = h.Off + 11 < hend ? data[h.Off + 11] : 0;
            ParaFmt pf = PF(psId);
            int level = h.Level + 1;
            Rec? text = null, cs = null;
            List<int> ctrls = new List<int>();
            for (int k = start + 1; k < end; k++)
            {
                Rec r = recs[k];
                if (r.Level != level) continue;
                if (r.Tag == TagParaText) text = r;
                else if (r.Tag == TagParaCharShape) cs = r;
                else if (r.Tag == TagCtrlHeader) ctrls.Add(k);
            }
            if (top && ((brk & 4) != 0 || pf.PageBreakBefore) && w.Sb.Length > 0) { w.PageBreak(PageW - ML - MR, PageH - MT - MB, PagePad()); pageCount++; }
            // 글자 모양 바뀌는 위치
            List<KeyValuePair<int, int>> shapes = new List<KeyValuePair<int, int>>();
            if (cs != null)
            {
                Rec c = cs.Value;
                for (int o = c.Off; o + 8 <= c.Off + c.Len; o += 8)
                    shapes.Add(new KeyValuePair<int, int>((int)BitConverter.ToUInt32(data, o), (int)BitConverter.ToUInt32(data, o + 4)));
            }
            if (shapes.Count == 0) shapes.Add(new KeyValuePair<int, int>(0, 0));
            string firstCss = CF(shapes[0].Value).Css();
            w.Begin(pf, Head(pf, firstCss), firstCss);
            int ci = 0;   // 다음 컨트롤
            if (text != null)
            {
                Rec t = text.Value;
                int tend = t.Off + t.Len, o = t.Off, pos = 0, si = 0;
                string css = firstCss;
                StringBuilder run = new StringBuilder();
                while (o + 1 < tend)
                {
                    while (si < shapes.Count && shapes[si].Key <= pos) { css = FlushTo(w, run, css, CF(shapes[si].Value).Css()); si++; }
                    int ch = data[o] | (data[o + 1] << 8);
                    if (ch >= 32) { run.Append((char)ch); o += 2; pos++; continue; }
                    switch (ch)
                    {
                        case 9: run.Append('\t'); o += 16; pos += 8; break;
                        case 10: Flush(w, run, css); w.Br(); o += 2; pos++; break;
                        case 13: o += 2; pos++; break;
                        case 24: run.Append('-'); o += 2; pos++; break;
                        case 30: run.Append(' '); o += 2; pos++; break;
                        case 31: run.Append(' '); o += 2; pos++; break;
                        case 0: case 25: case 26: case 27: case 28: case 29: o += 2; pos++; break;
                        case 1: case 2: case 3: case 11: case 12: case 14: case 15: case 16: case 17: case 18: case 21: case 22: case 23:
                            Flush(w, run, css);
                            if (ci < ctrls.Count) { Control(ctrls[ci], NextSibling(ctrls[ci], end), w, pf); ci++; }
                            o += 16; pos += 8;
                            break;
                        default: o += 16; pos += 8; break;   // 줄 안 컨트롤 (필드 끝 등)
                    }
                }
                Flush(w, run, css);
            }
            w.End();
        }

        static string FlushTo(DocW w, StringBuilder run, string css, string next)
        {
            if (run.Length > 0) { w.Text(run.ToString(), css); run.Length = 0; }
            return next;
        }

        static void Flush(DocW w, StringBuilder run, string css)
        {
            if (run.Length > 0) { w.Text(run.ToString(), css); run.Length = 0; }
        }

        int NextSibling(int k, int limit)
        {
            int lv = recs[k].Level, j = k + 1;
            while (j < limit && recs[j].Level > lv) j++;
            return j;
        }

        string ChId(Rec r)
        {
            if (r.Len < 4) return "";
            uint v = BitConverter.ToUInt32(data, r.Off);
            return new string(new char[] { (char)((v >> 24) & 0xFF), (char)((v >> 16) & 0xFF), (char)((v >> 8) & 0xFF), (char)(v & 0xFF) });
        }

        void Control(int k, int end, DocW w, ParaFmt pf)
        {
            Rec r = recs[k];
            string id = ChId(r);
            try
            {
                if (id == "tbl ") Table(k, end, w);
                else if (id == "gso ") Gso(k, end, w);
                else if (id == "eqed") Equation(k, end, w);
            }
            catch (Exception ex) { Program.Log(ex); }
        }

        void Table(int k, int end, DocW w)
        {
            int lv = recs[k].Level + 1;
            int rows = 0, cols = 0;
            List<Cell> cells = new List<Cell>();
            DocW caption = null;
            bool seenTable = false;
            int i = k + 1;
            while (i < end)
            {
                Rec r = recs[i];
                if (r.Level != lv) { i++; continue; }
                int re = r.Off + r.Len;
                if (r.Tag == TagTable)
                {
                    rows = U16(data, r.Off + 4, re); cols = U16(data, r.Off + 6, re);
                    seenTable = true; i++;
                }
                else if (r.Tag == TagListHeader)
                {
                    int pc = U16(data, r.Off, re);
                    if (!seenTable)
                    {
                        caption = new DocW();
                        i++;
                        ParaList(ref i, lv, pc, caption, false);
                        continue;
                    }
                    Cell c = new Cell();
                    uint fl = U32(data, r.Off + 4, re);
                    c.VAlign = (int)((fl >> 5) & 3);
                    c.Col = U16(data, r.Off + 8, re); c.Row = U16(data, r.Off + 10, re);
                    c.ColSpan = Math.Max(1, U16(data, r.Off + 12, re)); c.RowSpan = Math.Max(1, U16(data, r.Off + 14, re));
                    c.W = I32(data, r.Off + 16, re) / 100.0; c.Hh = I32(data, r.Off + 20, re) / 100.0;
                    c.PL = U16(data, r.Off + 24, re) / 100.0; c.PR = U16(data, r.Off + 26, re) / 100.0;
                    c.PT = U16(data, r.Off + 28, re) / 100.0; c.PB = U16(data, r.Off + 30, re) / 100.0;
                    c.Bf = BF(U16(data, r.Off + 32, re));
                    i++;
                    DocW cw = new DocW();
                    ParaList(ref i, lv, pc, cw, false);
                    c.Html = cw.Sb.ToString();
                    cells.Add(c);
                    continue;
                }
                else i++;
            }
            w.Block("<div style=\"{ALIGN};display:table\">" + TableHtml(cells, rows, cols) + "</div>");
            if (caption != null && caption.Sb.Length > 0) w.Block(caption.Sb.ToString());
        }

        void Gso(int k, int end, DocW w)
        {
            Rec c = recs[k];
            int ce = c.Off + c.Len;
            uint flags = U32(data, c.Off + 4, ce);
            double wpt = I32(data, c.Off + 16, ce) / 100.0, hpt = I32(data, c.Off + 20, ce) / 100.0;
            List<string> pics = new List<string>();
            StringBuilder boxes = new StringBuilder();
            for (int i = k + 1; i < end; i++)
            {
                Rec r = recs[i];
                if (r.Tag == TagPicture && r.Len >= 73)
                {
                    int bin = U16(data, r.Off + 71, r.Off + r.Len);
                    string f = Bin(bin);
                    if (f != null) pics.Add(f);
                }
                else if (r.Tag == TagListHeader)
                {
                    int pc = U16(data, r.Off, r.Off + r.Len);
                    int j = i + 1;
                    DocW tw = new DocW();
                    ParaList(ref j, r.Level, pc, tw, false);
                    if (tw.Sb.Length > 0) boxes.Append(tw.Sb);
                    i = j - 1;
                }
            }
            bool inline = (flags & 1) != 0;
            StringBuilder o = new StringBuilder();
            if (pics.Count > 0)
            {
                for (int p = 0; p < pics.Count; p++)
                {
                    string size = p == 0 && wpt > 1 && hpt > 1 ? "width:" + H.N(wpt) + "pt;height:" + H.N(hpt) + "pt" : "max-width:" + H.N(Math.Max(20, wpt)) + "pt";
                    o.Append("<img src=\"").Append(H.Esc(pics[p])).Append("\" alt=\"\" style=\"").Append(size).Append("\">");
                }
            }
            if (boxes.Length > 0)
                o.Append("<div class=\"tbx\" style=\"width:").Append(H.N(Math.Max(20, wpt))).Append("pt;min-height:").Append(H.N(Math.Max(10, hpt))).Append("pt;padding:2pt 4pt\">").Append(boxes).Append("</div>");
            if (o.Length == 0) return;
            if (inline) w.Inline(o.ToString());
            else w.Block("<div style=\"{ALIGN};display:table;margin-top:2pt;margin-bottom:2pt\">" + o + "</div>");
        }

        void Equation(int k, int end, DocW w)
        {
            for (int i = k + 1; i < end; i++)
            {
                Rec r = recs[i];
                if (r.Tag != TagEqEdit) continue;
                int nx;
                string s = Bstr(data, r.Off + 4, r.Off + r.Len, out nx);
                if (s.Length > 0) w.Inline("<span class=\"eq\">" + H.Esc(s) + "</span>");
                return;
            }
        }

        string Bin(int id1)
        {
            string f;
            if (binImg.TryGetValue(id1, out f)) return f;
            f = null;
            if (id1 >= 1 && id1 <= binDefs.Count && binDefs[id1 - 1].Key >= 0)
            {
                int key = binDefs[id1 - 1].Key, sid = key & 0xFFFF, comp = key >> 16;
                string ext = binDefs[id1 - 1].Value;
                string name = "BIN" + sid.ToString("X4") + "." + ext;
                byte[] b = null;
                foreach (Cfb.Entry e in cfb.Children("BinData"))
                    if (string.Equals(e.Name, name, StringComparison.OrdinalIgnoreCase)) { b = cfb.Read(e); break; }
                if (b != null)
                {
                    bool z = comp == 1 || (comp == 0 && compressed);
                    if (z) { byte[] u = Inflate(b); if (u != null && u.Length > 0 && u != b) b = u; }
                    f = imgs.Add("bin" + id1, b, ext);
                }
            }
            binImg[id1] = f;
            return f;
        }

        static string PlainParas(string t)
        {
            StringBuilder sb = new StringBuilder();
            foreach (string line in (t ?? "").Replace("\r\n", "\n").Split('\n'))
                sb.Append("<p>").Append(line.Length > 0 ? H.Esc(line) : "&#160;").Append("</p>");
            return sb.ToString();
        }
    }

    // ---------- HWPX (OWPML) ----------
    class HwpxDoc : HwpBase
    {
        ZipArchive zip;
        readonly Dictionary<string, string> binHref = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        readonly Dictionary<string, int> charIdx = new Dictionary<string, int>(), paraIdx = new Dictionary<string, int>(), bfIdx = new Dictionary<string, int>();
        readonly Dictionary<string, int> numIdx = new Dictionary<string, int>(), bulIdx = new Dictionary<string, int>();
        bool pageSet;

        public static DocView Render(string path)
        {
            HwpxDoc d = new HwpxDoc();
            string dir = PreviewTemp.NewDir();
            d.imgs = new ImgStore(dir);
            using (FileStream fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
            using (ZipArchive z = new ZipArchive(fs, ZipArchiveMode.Read))
            {
                d.zip = z;
                return d.Finish(dir, d.Build());
            }
        }

        XmlDocument Xml(string name)
        {
            ZipArchiveEntry e = zip.GetEntry(name);
            if (e == null) return null;
            using (Stream s = e.Open()) return H.LoadXml(s);
        }

        string Build()
        {
            XmlDocument head = Xml("Contents/header.xml");
            if (head != null) Header(head);
            XmlDocument hpf = Xml("Contents/content.hpf");
            if (hpf != null)
                foreach (XmlElement it in hpf.GetElementsByTagName("*"))
                    if (it.LocalName == "item" && it.HasAttribute("id")) binHref[it.GetAttribute("id")] = it.GetAttribute("href");
            List<KeyValuePair<int, string>> secs = new List<KeyValuePair<int, string>>();
            foreach (ZipArchiveEntry e in zip.Entries)
            {
                Match m = Regex.Match(e.FullName, @"^Contents/section(\d+)\.xml$", RegexOptions.IgnoreCase);
                if (m.Success) secs.Add(new KeyValuePair<int, string>(int.Parse(m.Groups[1].Value), e.FullName));
            }
            secs.Sort(delegate (KeyValuePair<int, string> a, KeyValuePair<int, string> b) { return a.Key.CompareTo(b.Key); });
            StringBuilder body = new StringBuilder();
            foreach (KeyValuePair<int, string> s in secs)
            {
                XmlDocument sd = Xml(s.Value);
                if (sd == null) continue;
                if (!pageSet) Page(sd);
                if (body.Length > 0) { DocW pw = new DocW(); pw.PageBreak(PageW - ML - MR, PageH - MT - MB, PagePad()); body.Append(pw.Sb); pageCount++; }
                DocW w = new DocW();
                ParaList(sd.DocumentElement, w, true);
                body.Append(w.Sb);
                if (body.Length > 6 * 1024 * 1024) { note = "문서가 길어 앞부분만 보여줍니다."; break; }
            }
            return body.ToString();
        }

        static double Hu(XmlElement e, string a, double def) { return H.D(e, a, def * 100) / 100.0; }

        static Color? Col(string s)
        {
            if (string.IsNullOrEmpty(s) || s == "none" || s[0] != '#' || s.Length < 7) return null;
            int v;
            if (!int.TryParse(s.Substring(s.Length - 6), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out v)) return null;
            if (s.Length == 9 && s.Substring(1, 2).ToUpperInvariant() == "FF") return null;   // #AARRGGBB 투명
            return Color.FromArgb((v >> 16) & 255, (v >> 8) & 255, v & 255);
        }

        void Header(XmlDocument d)
        {
            Dictionary<string, Dictionary<string, string>> fonts = new Dictionary<string, Dictionary<string, string>>();
            foreach (XmlElement e in d.GetElementsByTagName("*"))
            {
                switch (e.LocalName)
                {
                    case "fontface":
                        {
                            Dictionary<string, string> m = new Dictionary<string, string>();
                            foreach (XmlElement f in H.All(e, "font")) m[f.GetAttribute("id")] = f.GetAttribute("face");
                            fonts[e.GetAttribute("lang").ToUpperInvariant()] = m;
                            break;
                        }
                    case "borderFill":
                        {
                            BorderFill b = new BorderFill();
                            b.L = EdgeOf(H.Ch(e, "leftBorder")); b.R = EdgeOf(H.Ch(e, "rightBorder"));
                            b.T = EdgeOf(H.Ch(e, "topBorder")); b.B = EdgeOf(H.Ch(e, "bottomBorder"));
                            XmlElement wb = H.Desc(e, "winBrush");
                            if (wb != null) b.Fill = Col(wb.GetAttribute("faceColor"));
                            bfIdx[e.GetAttribute("id")] = borders.Count;
                            borders.Add(b);
                            break;
                        }
                    case "charPr":
                        {
                            CharFmt c = new CharFmt();
                            XmlElement fr = H.Ch(e, "fontRef");
                            c.Han = FontName(fonts, "HANGUL", H.A(fr, "hangul"));
                            c.Lat = FontName(fonts, "LATIN", H.A(fr, "latin"));
                            double rel = H.D(H.Ch(e, "relSz"), "hangul", 100);
                            c.Pt = Math.Max(1, H.D(e, "height", 1000) / 100.0 * rel / 100.0);
                            c.Spacing = H.D(H.Ch(e, "spacing"), "hangul", 0);
                            c.Color = Col(e.GetAttribute("textColor")) ?? Color.Black;
                            c.Shade = Col(e.GetAttribute("shadeColor"));
                            if (c.Shade != null && c.Shade.Value.ToArgb() == Color.White.ToArgb()) c.Shade = null;
                            c.B = H.Ch(e, "bold") != null; c.I = H.Ch(e, "italic") != null;
                            string ut = H.A(H.Ch(e, "underline"), "type");
                            c.U = ut.Length > 0 && ut != "NONE";
                            string so = H.A(H.Ch(e, "strikeout"), "shape");
                            c.S = so.Length > 0 && so != "NONE" && so != "3D";
                            c.Sup = H.Ch(e, "supscript") != null; c.Sub = H.Ch(e, "subscript") != null;
                            charIdx[e.GetAttribute("id")] = chars.Count;
                            chars.Add(c);
                            break;
                        }
                    case "paraPr":
                        {
                            ParaFmt p = new ParaFmt();
                            string al = H.A(H.Ch(e, "align"), "horizontal");
                            p.Align = al == "LEFT" ? 1 : al == "RIGHT" ? 2 : al == "CENTER" ? 3 : al == "DISTRIBUTE" ? 4 : al == "DISTRIBUTE_SPACE" ? 5 : 0;
                            XmlElement hd = H.Ch(e, "heading");
                            string ht = H.A(hd, "type");
                            p.HeadType = ht == "OUTLINE" ? 1 : ht == "NUMBER" ? 2 : ht == "BULLET" ? 3 : 0;
                            p.HeadId = (int)H.D(hd, "idRef", 0);
                            p.Level = (int)H.D(hd, "level", 0);
                            p.PageBreakBefore = H.A(H.Ch(e, "breakSetting"), "pageBreakBefore") == "1";
                            // 여백·줄 간격: hp:case(실제 값) 우선, 없으면 hp:default(두 배 값)
                            XmlElement margin = null, ls = null; double k = 1;
                            XmlElement sw = H.Ch(e, "switch");
                            if (sw != null)
                            {
                                XmlElement cs = H.Ch(sw, "case");
                                if (cs != null) { margin = H.Ch(cs, "margin"); ls = H.Ch(cs, "lineSpacing"); }
                                if (margin == null) { XmlElement df = H.Ch(sw, "default"); margin = H.Ch(df, "margin"); ls = ls ?? H.Ch(df, "lineSpacing"); k = 0.5; }
                            }
                            else { margin = H.Ch(e, "margin"); ls = H.Ch(e, "lineSpacing"); k = 0.5; }
                            if (margin != null)
                            {
                                p.Indent = H.D(H.Ch(margin, "intent"), "value", 0) * k / 100.0;
                                p.Left = H.D(H.Ch(margin, "left"), "value", 0) * k / 100.0;
                                p.Right = H.D(H.Ch(margin, "right"), "value", 0) * k / 100.0;
                                p.Top = H.D(H.Ch(margin, "prev"), "value", 0) * k / 100.0;
                                p.Bottom = H.D(H.Ch(margin, "next"), "value", 0) * k / 100.0;
                            }
                            if (ls != null)
                            {
                                string t = ls.GetAttribute("type");
                                double v = H.D(ls, "value", 160);
                                if (t == "FIXED" || t == "AT_LEAST") { p.LineType = 1; p.LineVal = v / 100.0; }
                                else if (t == "BETWEEN_LINES") { p.LineType = 2; }
                                else { p.LineType = 0; p.LineVal = v; }
                            }
                            paraIdx[e.GetAttribute("id")] = paras.Count;
                            paras.Add(p);
                            break;
                        }
                    case "numbering":
                        {
                            Numbering n = new Numbering();
                            int start = (int)H.D(e, "start", 1);
                            foreach (XmlElement ph in H.All(e, "paraHead"))
                            {
                                int lv = (int)H.D(ph, "level", 1) - 1;
                                if (lv < 0 || lv > 9) continue;
                                NumLevel l = new NumLevel();
                                l.Format = ph.InnerText;
                                l.Start = (int)H.D(ph, "start", 1);
                                l.Type = NumType(ph.GetAttribute("numFormat"));
                                string cr = ph.GetAttribute("charPrIDRef");
                                int ci;
                                l.CharShape = cr.Length > 0 && cr != "4294967295" && charIdx.TryGetValue(cr, out ci) ? ci : -1;
                                n.Levels[lv] = l;
                            }
                            numIdx[e.GetAttribute("id")] = nums.Count;
                            nums.Add(n);
                            break;
                        }
                    case "bullet":
                        {
                            string ch = e.GetAttribute("char");
                            bulIdx[e.GetAttribute("id")] = bullets.Count;
                            bullets.Add(ch.Length > 0 ? BulletText(ch[0]) : "•");
                            break;
                        }
                }
            }
        }

        static string FontName(Dictionary<string, Dictionary<string, string>> fonts, string lang, string id)
        {
            Dictionary<string, string> m; string f;
            return fonts.TryGetValue(lang, out m) && m.TryGetValue(id, out f) ? f : "";
        }

        static int NumType(string f)
        {
            switch (f)
            {
                case "CIRCLED_DIGIT": return 1;
                case "ROMAN_CAPITAL": return 2;
                case "ROMAN_SMALL": return 3;
                case "LATIN_CAPITAL": return 4;
                case "LATIN_SMALL": return 5;
                case "CIRCLED_LATIN_CAPITAL": return 6;
                case "CIRCLED_LATIN_SMALL": return 7;
                case "HANGUL_SYLLABLE": return 8;
                case "CIRCLED_HANGUL_SYLLABLE": return 9;
                case "HANGUL_JAMO": return 10;
                case "CIRCLED_HANGUL_JAMO": return 11;
                case "HANGUL_PHONETIC": return 12;
                case "IDEOGRAPH": return 13;
                case "CIRCLED_IDEOGRAPH": return 14;
                case "DECAGON_CIRCLE": return 15;
                case "DECAGON_CIRCLE_HANJA": return 16;
            }
            return 0;
        }

        static Edge EdgeOf(XmlElement e)
        {
            Edge x = new Edge();
            if (e == null) return x;
            string t = e.GetAttribute("type");
            switch (t)
            {
                case "NONE": case "": x.Type = 0; break;
                case "SOLID": x.Type = 1; break;
                case "DASH": case "DASH_DOT": case "DASH_DOT_DOT": case "LONG_DASH": x.Type = 2; break;
                case "DOT": case "CIRCLE": x.Type = 3; break;
                case "DOUBLE_SLIM": case "SLIM_THICK": case "THICK_SLIM": case "SLIM_THICK_SLIM": x.Type = 8; break;
                default: x.Type = 1; break;
            }
            Match m = Regex.Match(e.GetAttribute("width"), @"([\d.]+)");
            double mm;
            if (m.Success && double.TryParse(m.Groups[1].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out mm)) x.Mm = mm;
            x.Color = Col(e.GetAttribute("color")) ?? Color.Black;
            return x;
        }

        void Page(XmlDocument sd)
        {
            XmlElement pp = null, sec = null;
            foreach (XmlElement e in sd.GetElementsByTagName("*"))
            {
                if (e.LocalName == "secPr" && sec == null) sec = e;
                if (e.LocalName == "pagePr") { pp = e; break; }
            }
            if (sec != null)
            {
                string o = sec.GetAttribute("outlineShapeIDRef");
                int ni;
                if (o.Length > 0 && numIdx.TryGetValue(o, out ni)) outlineNum = ni + 1;
            }
            if (pp == null) return;
            double w = Hu(pp, "width", 595), h = Hu(pp, "height", 842);
            if (pp.GetAttribute("landscape") == "NARROWLY" && w < h) { double t = w; w = h; h = t; }
            XmlElement m = H.Ch(pp, "margin");
            if (w > 50 && h > 50)
            {
                PageW = w; PageH = h;
                ML = Hu(m, "left", 56.7) + Hu(m, "gutter", 0); MR = Hu(m, "right", 56.7);
                MT = Hu(m, "top", 42.5) + Hu(m, "header", 0); MB = Hu(m, "bottom", 42.5) + Hu(m, "footer", 0);
                if (ML + MR > PageW * 0.8) ML = MR = PageW * 0.08;
                pageSet = true;
            }
        }

        void ParaList(XmlElement parent, DocW w, bool top)
        {
            foreach (XmlElement p in H.All(parent, "p")) Paragraph(p, w, top);
        }

        void Paragraph(XmlElement p, DocW w, bool top)
        {
            int pi;
            ParaFmt pf = paraIdx.TryGetValue(p.GetAttribute("paraPrIDRef"), out pi) ? paras[pi] : new ParaFmt();
            if (top && (p.GetAttribute("pageBreak") == "1" || pf.PageBreakBefore) && w.Sb.Length > 0) { w.PageBreak(PageW - ML - MR, PageH - MT - MB, PagePad()); pageCount++; }
            XmlElement firstRun = H.Ch(p, "run");
            int fc;
            string firstCss = (firstRun != null && charIdx.TryGetValue(firstRun.GetAttribute("charPrIDRef"), out fc) ? chars[fc] : CF(0)).Css();
            ParaFmt use = pf;
            if (pf.HeadType == 2 || pf.HeadType == 3)
            {
                // 번호·글머리표 아이디는 머리글의 numbering/bullet 아이디 → 목록 순서로
                use = new ParaFmt();
                use.HeadType = pf.HeadType; use.Level = pf.Level;
                int ix;
                Dictionary<string, int> map = pf.HeadType == 2 ? numIdx : bulIdx;
                use.HeadId = map.TryGetValue(pf.HeadId.ToString(CultureInfo.InvariantCulture), out ix) ? ix + 1 : 0;
            }
            w.Begin(pf, Head(use, firstCss), firstCss);
            foreach (XmlElement r in H.All(p, "run"))
            {
                int ci;
                string css = (charIdx.TryGetValue(r.GetAttribute("charPrIDRef"), out ci) ? chars[ci] : CF(0)).Css();
                foreach (XmlElement c in H.All(r, null))
                {
                    try { RunChild(c, css, w); } catch (Exception ex) { Program.Log(ex); }
                }
            }
            w.End();
        }

        void RunChild(XmlElement c, string css, DocW w)
        {
            switch (c.LocalName)
            {
                case "t":
                    {
                        StringBuilder sb = new StringBuilder();
                        foreach (XmlNode n in c.ChildNodes)
                        {
                            if (n.NodeType == XmlNodeType.Text || n.NodeType == XmlNodeType.Whitespace || n.NodeType == XmlNodeType.SignificantWhitespace || n.NodeType == XmlNodeType.CDATA) sb.Append(n.Value);
                            else if (n.NodeType == XmlNodeType.Element)
                            {
                                switch (n.LocalName)
                                {
                                    case "tab": sb.Append('\t'); break;
                                    case "lineBreak": if (sb.Length > 0) { w.Text(sb.ToString(), css); sb.Length = 0; } w.Br(); break;
                                    case "nbSpace": case "fwSpace": sb.Append(' '); break;
                                    case "hyphen": sb.Append('-'); break;
                                    default: sb.Append(n.InnerText); break;
                                }
                            }
                        }
                        if (sb.Length > 0) w.Text(sb.ToString(), css);
                        break;
                    }
                case "tbl": Table(c, w); break;
                case "pic": Picture(c, w); break;
                case "equation":
                    {
                        XmlElement sc = H.Ch(c, "script");
                        if (sc != null && sc.InnerText.Length > 0) w.Inline("<span class=\"eq\">" + H.Esc(sc.InnerText) + "</span>");
                        break;
                    }
                case "rect": case "ellipse": case "polygon": case "container": case "drawText":
                    {
                        XmlElement dt = c.LocalName == "drawText" ? c : H.Desc(c, "drawText");
                        XmlElement sl = H.Ch(dt, "subList");
                        foreach (XmlElement pic in c.GetElementsByTagName("*")) if (pic.LocalName == "pic") { Picture(pic, w); }
                        if (sl != null)
                        {
                            DocW tw = new DocW();
                            ParaList(sl, tw, false);
                            XmlElement sz = H.Ch(c, "sz");
                            double wpt = Hu(sz, "width", 100);
                            w.Inline("<div class=\"tbx\" style=\"width:" + H.N(Math.Max(20, wpt)) + "pt;padding:2pt 4pt\">" + tw.Sb + "</div>");
                        }
                        break;
                    }
                case "ctrl": case "secPr": case "colPr": break;
            }
        }

        void Table(XmlElement t, DocW w)
        {
            List<Cell> cells = new List<Cell>();
            int rows = (int)H.D(t, "rowCnt", 0), cols = (int)H.D(t, "colCnt", 0);
            foreach (XmlElement tr in H.All(t, "tr"))
                foreach (XmlElement tc in H.All(tr, "tc"))
                {
                    Cell c = new Cell();
                    XmlElement addr = H.Ch(tc, "cellAddr"), span = H.Ch(tc, "cellSpan"), sz = H.Ch(tc, "cellSz"), mg = H.Ch(tc, "cellMargin");
                    c.Col = (int)H.D(addr, "colAddr", 0); c.Row = (int)H.D(addr, "rowAddr", 0);
                    c.ColSpan = Math.Max(1, (int)H.D(span, "colSpan", 1)); c.RowSpan = Math.Max(1, (int)H.D(span, "rowSpan", 1));
                    c.W = Hu(sz, "width", 50); c.Hh = Hu(sz, "height", 10);
                    if (mg != null) { c.PL = Hu(mg, "left", 1.4); c.PR = Hu(mg, "right", 1.4); c.PT = Hu(mg, "top", 0.5); c.PB = Hu(mg, "bottom", 0.5); }
                    int bi;
                    if (bfIdx.TryGetValue(tc.GetAttribute("borderFillIDRef"), out bi)) c.Bf = borders[bi];
                    XmlElement sl = H.Ch(tc, "subList");
                    string va = H.A(sl, "vertAlign");
                    c.VAlign = va == "CENTER" ? 1 : va == "BOTTOM" ? 2 : 0;
                    DocW cw = new DocW();
                    if (sl != null) ParaList(sl, cw, false);
                    c.Html = cw.Sb.ToString();
                    cells.Add(c);
                }
            w.Block("<div style=\"{ALIGN};display:table\">" + TableHtml(cells, rows, cols) + "</div>");
        }

        void Picture(XmlElement pic, DocW w)
        {
            XmlElement img = H.Desc(pic, "img");
            string id = H.A(img, "binaryItemIDRef");
            string href;
            if (id.Length == 0 || !binHref.TryGetValue(id, out href)) return;
            ZipArchiveEntry e = zip.GetEntry(href) ?? zip.GetEntry("Contents/" + href);
            if (e == null || e.Length > 80L * 1024 * 1024) return;
            byte[] b;
            using (Stream s = e.Open()) using (MemoryStream ms = new MemoryStream()) { s.CopyTo(ms); b = ms.ToArray(); }
            string f = imgs.Add(href, b, Path.GetExtension(href));
            if (f == null) return;
            XmlElement sz = H.Ch(pic, "curSz") ?? H.Ch(pic, "sz");
            double wpt = Hu(sz, "width", 0), hpt = Hu(sz, "height", 0);
            string size = wpt > 1 && hpt > 1 ? "width:" + H.N(wpt) + "pt;height:" + H.N(hpt) + "pt" : "max-width:100%";
            string html = "<img src=\"" + H.Esc(f) + "\" alt=\"\" style=\"" + size + "\">";
            if (H.A(H.Ch(pic, "pos"), "treatAsChar") == "1") w.Inline(html);
            else w.Block("<div style=\"{ALIGN};display:table;margin-top:2pt;margin-bottom:2pt\">" + html + "</div>");
        }
    }
}
