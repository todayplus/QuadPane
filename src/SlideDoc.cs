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
    // 파워포인트(.pptx) 슬라이드를 HTML로 그림 — 파워포인트 미리보기 처리기가 없을 때 선명하게 보이도록
    class SlideDoc
    {
        const string RNS = "http://schemas.openxmlformats.org/officeDocument/2006/relationships";
        const double Emu = 9525.0;   // 1px(96dpi) = 9525 EMU
        const int MaxSlides = 300;

        readonly ZipArchive zip;
        readonly ImgStore imgs;
        readonly Dictionary<string, XmlDocument> xmlCache = new Dictionary<string, XmlDocument>(StringComparer.OrdinalIgnoreCase);
        int gradSeq;
        XmlElement defaultTextStyle;
        XmlDocument tableStyles;

        SlideDoc(ZipArchive z, string dir) { zip = z; imgs = new ImgStore(dir); }

        public static DocView Render(string path)
        {
            DocView v = new DocView();
            v.Dir = PreviewTemp.NewDir();
            using (FileStream fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
            using (ZipArchive z = new ZipArchive(fs, ZipArchiveMode.Read))
            {
                SlideDoc d = new SlideDoc(z, v.Dir);
                string html = d.Build(v);
                v.HtmlPath = Path.Combine(v.Dir, "index.html");
                File.WriteAllText(v.HtmlPath, html, new UTF8Encoding(true));
            }
            return v;
        }

        // ---------- 패키지 ----------
        XmlDocument Xml(string part)
        {
            if (part == null) return null;
            XmlDocument d;
            if (xmlCache.TryGetValue(part, out d)) return d;
            d = null;
            ZipArchiveEntry e = zip.GetEntry(part);
            if (e != null && e.Length < 64L * 1024 * 1024)
                try { using (Stream s = e.Open()) d = H.LoadXml(s); } catch { d = null; }
            xmlCache[part] = d;
            return d;
        }

        byte[] Bytes(string part)
        {
            ZipArchiveEntry e = part == null ? null : zip.GetEntry(part);
            if (e == null || e.Length > 80L * 1024 * 1024) return null;
            using (Stream s = e.Open())
            using (MemoryStream ms = new MemoryStream()) { s.CopyTo(ms); return ms.ToArray(); }
        }

        class Rel { public string Type, Target; public bool External; }
        readonly Dictionary<string, Dictionary<string, Rel>> relCache = new Dictionary<string, Dictionary<string, Rel>>(StringComparer.OrdinalIgnoreCase);

        Dictionary<string, Rel> Rels(string part)
        {
            Dictionary<string, Rel> r;
            if (relCache.TryGetValue(part, out r)) return r;
            r = new Dictionary<string, Rel>();
            int slash = part.LastIndexOf('/');
            string dir = slash >= 0 ? part.Substring(0, slash) : "";
            string rp = (dir.Length > 0 ? dir + "/" : "") + "_rels/" + part.Substring(slash + 1) + ".rels";
            XmlDocument d = Xml(rp);
            if (d != null)
                foreach (XmlElement e in H.All(d.DocumentElement, "Relationship"))
                {
                    Rel x = new Rel();
                    x.Type = e.GetAttribute("Type");
                    x.External = e.GetAttribute("TargetMode") == "External";
                    x.Target = x.External ? e.GetAttribute("Target") : Resolve(dir, e.GetAttribute("Target"));
                    r[e.GetAttribute("Id")] = x;
                }
            relCache[part] = r;
            return r;
        }

        static string Resolve(string dir, string target)
        {
            if (target.StartsWith("/")) return target.Substring(1);
            List<string> parts = new List<string>(dir.Length > 0 ? dir.Split('/') : new string[0]);
            foreach (string p in target.Split('/'))
            {
                if (p == "..") { if (parts.Count > 0) parts.RemoveAt(parts.Count - 1); }
                else if (p != "." && p.Length > 0) parts.Add(p);
            }
            return string.Join("/", parts.ToArray());
        }

        string RelTarget(string part, string id)
        {
            Rel r;
            return id != null && Rels(part).TryGetValue(id, out r) && !r.External ? r.Target : null;
        }

        string RelOfType(string part, string typeEnd)
        {
            foreach (Rel r in Rels(part).Values) if (r.Type.EndsWith(typeEnd, StringComparison.Ordinal) && !r.External) return r.Target;
            return null;
        }

        // ---------- 테마 ----------
        class Theme
        {
            public Dictionary<string, Color> Colors = new Dictionary<string, Color>();
            public string MajorLatin = "", MinorLatin = "", MajorEa = "", MinorEa = "";
            public List<XmlElement> Fills = new List<XmlElement>(), Lines = new List<XmlElement>(), BgFills = new List<XmlElement>();
        }

        // 슬라이드 하나를 그릴 때의 문맥 (테마·색 대응표·파일 위치)
        class Ctx
        {
            public Theme Theme;
            public Dictionary<string, string> ClrMap = new Dictionary<string, string>();
            public string Part;   // 관계(그림 등)를 찾을 파트
            public Ctx With(string part) { Ctx c = (Ctx)MemberwiseClone(); c.Part = part; return c; }
        }

        Theme LoadTheme(string masterPart)
        {
            Theme t = new Theme();
            XmlDocument d = Xml(RelOfType(masterPart, "/theme"));
            if (d == null) return t;
            XmlElement te = H.Ch(d.DocumentElement, "themeElements");
            XmlElement cs = H.Ch(te, "clrScheme");
            foreach (XmlElement c in H.All(cs, null))
            {
                Color? col = BaseColor(H.All(c, null).Count > 0 ? H.All(c, null)[0] : null, null);
                if (col != null) t.Colors[c.LocalName] = col.Value;
            }
            XmlElement fs = H.Ch(te, "fontScheme");
            XmlElement maj = H.Ch(fs, "majorFont"), min = H.Ch(fs, "minorFont");
            t.MajorLatin = H.A(H.Ch(maj, "latin"), "typeface");
            t.MinorLatin = H.A(H.Ch(min, "latin"), "typeface");
            t.MajorEa = EaFont(maj);
            t.MinorEa = EaFont(min);
            XmlElement fm = H.Ch(te, "fmtScheme");
            t.Fills = H.All(H.Ch(fm, "fillStyleLst"), null);
            t.Lines = H.All(H.Ch(fm, "lnStyleLst"), null);
            t.BgFills = H.All(H.Ch(fm, "bgFillStyleLst"), null);
            return t;
        }

        static string EaFont(XmlElement f)
        {
            string ea = H.A(H.Ch(f, "ea"), "typeface");
            if (ea.Length > 0) return ea;
            foreach (XmlElement x in H.All(f, "font")) if (x.GetAttribute("script") == "Hang") return x.GetAttribute("typeface");
            return "";
        }

        // ---------- 색 ----------
        Color? BaseColor(XmlElement c, Ctx ctx) { return ColorOf(c, ctx, null); }

        Color? ColorOf(XmlElement c, Ctx ctx, Color? ph)
        {
            if (c == null) return null;
            Color? baseC = null;
            switch (c.LocalName)
            {
                case "srgbClr": baseC = Hex(c.GetAttribute("val")); break;
                case "sysClr": baseC = Hex(c.HasAttribute("lastClr") ? c.GetAttribute("lastClr") : (c.GetAttribute("val") == "window" ? "FFFFFF" : "000000")); break;
                case "scrgbClr":
                    baseC = Color.FromArgb(Lin(H.D(c, "r", 0)), Lin(H.D(c, "g", 0)), Lin(H.D(c, "b", 0)));
                    break;
                case "prstClr":
                    try { baseC = Color.FromName(c.GetAttribute("val")); } catch { baseC = Color.Black; }
                    if (!baseC.Value.IsKnownColor) baseC = Color.Black;
                    break;
                case "hslClr":
                    baseC = FromHsl(H.D(c, "hue", 0) / 60000.0 / 360.0, H.D(c, "sat", 0) / 100000.0, H.D(c, "lum", 0) / 100000.0);
                    break;
                case "schemeClr":
                    {
                        string v = c.GetAttribute("val");
                        if (v == "phClr") { baseC = ph ?? Color.Black; break; }
                        string m;
                        if (ctx != null && ctx.ClrMap.TryGetValue(v, out m)) v = m;
                        else if (v == "bg1") v = "lt1"; else if (v == "tx1") v = "dk1"; else if (v == "bg2") v = "lt2"; else if (v == "tx2") v = "dk2";
                        Color tc;
                        baseC = ctx != null && ctx.Theme.Colors.TryGetValue(v, out tc) ? tc : (v.StartsWith("lt") ? Color.White : Color.Black);
                        break;
                    }
                default: return null;
            }
            return Mods(baseC.Value, c);
        }

        static int Lin(double v)
        {
            double x = v / 100000.0;
            x = x <= 0.0031308 ? x * 12.92 : 1.055 * Math.Pow(x, 1 / 2.4) - 0.055;
            return Math.Max(0, Math.Min(255, (int)Math.Round(x * 255)));
        }

        static Color? Hex(string s)
        {
            if (s == null || s.Length != 6) return null;
            int v;
            if (!int.TryParse(s, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out v)) return null;
            return Color.FromArgb(255, (v >> 16) & 255, (v >> 8) & 255, v & 255);
        }

        static Color Mods(Color c, XmlElement e)
        {
            double r = c.R / 255.0, g = c.G / 255.0, b = c.B / 255.0, a = c.A / 255.0;
            foreach (XmlElement m in H.All(e, null))
            {
                double v = H.D(m, "val", 100000) / 100000.0;
                switch (m.LocalName)
                {
                    case "lumMod": case "lumOff": case "satMod": case "satOff": case "hueMod": case "hueOff":
                        {
                            double hh, ss, ll;
                            ToHsl(r, g, b, out hh, out ss, out ll);
                            if (m.LocalName == "lumMod") ll *= v;
                            else if (m.LocalName == "lumOff") ll += v;
                            else if (m.LocalName == "satMod") ss *= v;
                            else if (m.LocalName == "satOff") ss += v;
                            else if (m.LocalName == "hueMod") hh = (hh * v) % 1.0;
                            else hh = (hh + H.D(m, "val", 0) / 60000.0 / 360.0) % 1.0;
                            Color n = FromHsl(hh, Clamp(ss), Clamp(ll));
                            r = n.R / 255.0; g = n.G / 255.0; b = n.B / 255.0;
                            break;
                        }
                    case "tint": r = r * v + (1 - v); g = g * v + (1 - v); b = b * v + (1 - v); break;
                    case "shade": r *= v; g *= v; b *= v; break;
                    case "alpha": a = v; break;
                    case "alphaMod": a *= v; break;
                    case "alphaOff": a += v; break;
                    case "inv": r = 1 - r; g = 1 - g; b = 1 - b; break;
                    case "gray": { double y = 0.299 * r + 0.587 * g + 0.114 * b; r = g = b = y; break; }
                }
            }
            return Color.FromArgb((int)Math.Round(Clamp(a) * 255), (int)Math.Round(Clamp(r) * 255), (int)Math.Round(Clamp(g) * 255), (int)Math.Round(Clamp(b) * 255));
        }

        static double Clamp(double v) { return v < 0 ? 0 : v > 1 ? 1 : v; }

        static void ToHsl(double r, double g, double b, out double h, out double s, out double l)
        {
            double max = Math.Max(r, Math.Max(g, b)), min = Math.Min(r, Math.Min(g, b));
            l = (max + min) / 2;
            if (max == min) { h = s = 0; return; }
            double d = max - min;
            s = l > 0.5 ? d / (2 - max - min) : d / (max + min);
            if (max == r) h = (g - b) / d + (g < b ? 6 : 0);
            else if (max == g) h = (b - r) / d + 2;
            else h = (r - g) / d + 4;
            h /= 6;
        }

        static Color FromHsl(double h, double s, double l)
        {
            double r, g, b;
            if (s == 0) r = g = b = l;
            else
            {
                double q = l < 0.5 ? l * (1 + s) : l + s - l * s, p = 2 * l - q;
                r = Hue(p, q, h + 1.0 / 3); g = Hue(p, q, h); b = Hue(p, q, h - 1.0 / 3);
            }
            return Color.FromArgb((int)Math.Round(Clamp(r) * 255), (int)Math.Round(Clamp(g) * 255), (int)Math.Round(Clamp(b) * 255));
        }

        static double Hue(double p, double q, double t)
        {
            if (t < 0) t += 1; if (t > 1) t -= 1;
            if (t < 1.0 / 6) return p + (q - p) * 6 * t;
            if (t < 0.5) return q;
            if (t < 2.0 / 3) return p + (q - p) * (2.0 / 3 - t) * 6;
            return p;
        }

        // 색을 담은 요소(solidFill 등)의 첫 색
        Color? ColorIn(XmlElement holder, Ctx ctx, Color? ph)
        {
            if (holder == null) return null;
            foreach (XmlElement c in H.All(holder, null))
            {
                Color? x = ColorOf(c, ctx, ph);
                if (x != null) return x;
            }
            return null;
        }

        // ---------- 채우기·선 ----------
        class Fill
        {
            public int Kind;   // 0 없음, 1 단색, 2 그라데이션, 3 그림
            public Color Color;
            public List<KeyValuePair<double, Color>> Stops;
            public double Angle; public bool Radial;
            public string Image;
        }

        class Line
        {
            public bool On; public Color Color = Color.Black; public double Width = 1; public string Dash = "";
            public string Head = "", Tail = "";
        }

        Fill FillOf(XmlElement holder, Ctx ctx, Color? ph, Fill group)
        {
            if (holder == null) return null;
            foreach (XmlElement f in H.All(holder, null))
            {
                switch (f.LocalName)
                {
                    case "noFill": { Fill x = new Fill(); x.Kind = 0; return x; }
                    case "solidFill":
                        {
                            Color? c = ColorIn(f, ctx, ph);
                            Fill x = new Fill(); x.Kind = c == null ? 0 : 1; if (c != null) x.Color = c.Value; return x;
                        }
                    case "gradFill":
                        {
                            Fill x = new Fill(); x.Kind = 2; x.Stops = new List<KeyValuePair<double, Color>>();
                            foreach (XmlElement gs in H.All(H.Ch(f, "gsLst"), "gs"))
                            {
                                Color? c = ColorIn(gs, ctx, ph);
                                if (c != null) x.Stops.Add(new KeyValuePair<double, Color>(H.D(gs, "pos", 0) / 100000.0, c.Value));
                            }
                            x.Stops.Sort(delegate (KeyValuePair<double, Color> a, KeyValuePair<double, Color> b) { return a.Key.CompareTo(b.Key); });
                            XmlElement lin = H.Ch(f, "lin");
                            x.Angle = lin != null ? H.D(lin, "ang", 0) / 60000.0 : 90;
                            x.Radial = lin == null && H.Ch(f, "path") != null;
                            if (x.Stops.Count == 0) x.Kind = 0;
                            else if (x.Stops.Count == 1) { x.Kind = 1; x.Color = x.Stops[0].Value; }
                            return x;
                        }
                    case "blipFill":
                        {
                            Fill x = new Fill(); x.Kind = 3;
                            x.Image = Image(H.Ch(f, "blip"), ctx);
                            if (x.Image == null) x.Kind = 0;
                            return x;
                        }
                    case "pattFill":
                        {
                            Color? c = ColorIn(H.Ch(f, "fgClr"), ctx, ph);
                            Fill x = new Fill(); x.Kind = c == null ? 0 : 1; if (c != null) x.Color = c.Value; return x;
                        }
                    case "grpFill": return group;
                }
            }
            return null;
        }

        Fill StyleFill(XmlElement style, Ctx ctx)
        {
            XmlElement fr = H.Ch(style, "fillRef");
            if (fr == null) return null;
            int idx = (int)H.D(fr, "idx", 0);
            Color? ph = ColorIn(fr, ctx, null);
            if (idx <= 0) { Fill none = new Fill(); return none; }
            XmlElement e = null;
            if (idx >= 1001 && idx - 1001 < ctx.Theme.BgFills.Count) e = ctx.Theme.BgFills[idx - 1001];
            else if (idx < 1000 && idx - 1 < ctx.Theme.Fills.Count) e = ctx.Theme.Fills[idx - 1];
            if (e == null) { if (ph == null) return null; Fill s = new Fill(); s.Kind = 1; s.Color = ph.Value; return s; }
            XmlElement wrap = e.OwnerDocument.CreateElement("w");
            wrap.AppendChild(e.CloneNode(true));
            return FillOf(wrap, ctx, ph, null);
        }

        Line LineOf(XmlElement spPr, XmlElement style, Ctx ctx)
        {
            Line l = new Line();
            XmlElement ln = H.Ch(spPr, "ln");
            XmlElement lr = H.Ch(style, "lnRef");
            Color? refColor = lr != null ? ColorIn(lr, ctx, null) : null;
            int refIdx = lr != null ? (int)H.D(lr, "idx", 0) : 0;
            XmlElement themeLn = refIdx > 0 && refIdx - 1 < ctx.Theme.Lines.Count ? ctx.Theme.Lines[refIdx - 1] : null;
            if (refIdx > 0)
            {
                l.On = true;
                l.Color = refColor ?? Color.Black;
                l.Width = Math.Max(0.75, H.D(themeLn, "w", 9525) / Emu);
                if (themeLn != null)
                {
                    Fill tf = FillOf(themeLn, ctx, refColor, null);
                    if (tf != null) { if (tf.Kind == 0) l.On = false; else if (tf.Kind == 1) l.Color = tf.Color; }
                }
            }
            if (ln != null)
            {
                if (ln.HasAttribute("w")) l.Width = Math.Max(0.5, H.D(ln, "w", 9525) / Emu);
                Fill f = FillOf(ln, ctx, refColor, null);
                if (f != null)
                {
                    if (f.Kind == 0) l.On = false;
                    else { l.On = true; l.Color = f.Kind == 1 ? f.Color : (f.Stops != null && f.Stops.Count > 0 ? f.Stops[0].Value : Color.Black); }
                }
                XmlElement dash = H.Ch(ln, "prstDash");
                if (dash != null) l.Dash = dash.GetAttribute("val");
                l.Head = H.A(H.Ch(ln, "headEnd"), "type");
                l.Tail = H.A(H.Ch(ln, "tailEnd"), "type");
            }
            if (l.Head == "none") l.Head = "";
            if (l.Tail == "none") l.Tail = "";
            return l;
        }

        string Image(XmlElement blip, Ctx ctx)
        {
            if (blip == null) return null;
            string id = blip.GetAttribute("embed", RNS);
            string target = RelTarget(ctx.Part, id);
            if (target == null) return null;
            return imgs.Add(target, Bytes(target), Path.GetExtension(target));
        }

        // ---------- 글자 모양 ----------
        class RStyle
        {
            public double? Sz; public bool? B, I, Strike; public string U, Latin, Ea; public Color? Clr; public double? Baseline;
            public RStyle Copy() { return (RStyle)MemberwiseClone(); }
            public void Merge(RStyle o)
            {
                if (o == null) return;
                if (o.Sz != null) Sz = o.Sz; if (o.B != null) B = o.B; if (o.I != null) I = o.I; if (o.Strike != null) Strike = o.Strike;
                if (o.U != null) U = o.U; if (!string.IsNullOrEmpty(o.Latin)) Latin = o.Latin; if (!string.IsNullOrEmpty(o.Ea)) Ea = o.Ea;
                if (o.Clr != null) Clr = o.Clr; if (o.Baseline != null) Baseline = o.Baseline;
            }
        }

        class PStyle
        {
            public string Algn; public double? MarL, Indent, LnPct, LnPts, BefPct, BefPts, AftPct, AftPts, BuSz;
            public string Bu; public string BuAuto; public int BuStart = 1; public string BuFont; public Color? BuClr;
            public RStyle Def = new RStyle();
            public PStyle Copy() { PStyle p = (PStyle)MemberwiseClone(); p.Def = Def.Copy(); return p; }
            public void Merge(PStyle o)
            {
                if (o == null) return;
                if (o.Algn != null) Algn = o.Algn; if (o.MarL != null) MarL = o.MarL; if (o.Indent != null) Indent = o.Indent;
                if (o.LnPct != null || o.LnPts != null) { LnPct = o.LnPct; LnPts = o.LnPts; }
                if (o.BefPct != null || o.BefPts != null) { BefPct = o.BefPct; BefPts = o.BefPts; }
                if (o.AftPct != null || o.AftPts != null) { AftPct = o.AftPct; AftPts = o.AftPts; }
                if (o.Bu != null) { Bu = o.Bu; BuAuto = o.BuAuto; BuStart = o.BuStart; }
                if (o.BuFont != null) BuFont = o.BuFont; if (o.BuClr != null) BuClr = o.BuClr; if (o.BuSz != null) BuSz = o.BuSz;
                Def.Merge(o.Def);
            }
        }

        RStyle ReadRun(XmlElement r, Ctx ctx)
        {
            RStyle s = new RStyle();
            if (r == null) return s;
            s.Sz = H.Dn(r, "sz");
            s.B = H.Bn(r, "b"); s.I = H.Bn(r, "i");
            if (r.HasAttribute("u")) s.U = r.GetAttribute("u");
            if (r.HasAttribute("strike")) s.Strike = r.GetAttribute("strike") != "noStrike";
            s.Baseline = H.Dn(r, "baseline");
            XmlElement sf = H.Ch(r, "solidFill");
            if (sf != null) s.Clr = ColorIn(sf, ctx, null);
            s.Latin = H.A(H.Ch(r, "latin"), "typeface");
            s.Ea = H.A(H.Ch(r, "ea"), "typeface");
            return s;
        }

        PStyle ReadPara(XmlElement p, Ctx ctx)
        {
            PStyle s = new PStyle();
            if (p == null) return s;
            if (p.HasAttribute("algn")) s.Algn = p.GetAttribute("algn");
            s.MarL = H.Dn(p, "marL"); s.Indent = H.Dn(p, "indent");
            XmlElement ls = H.Ch(p, "lnSpc");
            if (ls != null) { s.LnPct = H.Dn(H.Ch(ls, "spcPct"), "val"); s.LnPts = H.Dn(H.Ch(ls, "spcPts"), "val"); }
            XmlElement sb = H.Ch(p, "spcBef");
            if (sb != null) { s.BefPct = H.Dn(H.Ch(sb, "spcPct"), "val"); s.BefPts = H.Dn(H.Ch(sb, "spcPts"), "val"); }
            XmlElement sa = H.Ch(p, "spcAft");
            if (sa != null) { s.AftPct = H.Dn(H.Ch(sa, "spcPct"), "val"); s.AftPts = H.Dn(H.Ch(sa, "spcPts"), "val"); }
            if (H.Ch(p, "buNone") != null) s.Bu = "";
            XmlElement bc = H.Ch(p, "buChar");
            if (bc != null) s.Bu = bc.GetAttribute("char");
            XmlElement ba = H.Ch(p, "buAutoNum");
            if (ba != null) { s.Bu = "#"; s.BuAuto = ba.GetAttribute("type"); s.BuStart = (int)H.D(ba, "startAt", 1); }
            XmlElement bf = H.Ch(p, "buFont");
            if (bf != null) s.BuFont = bf.GetAttribute("typeface");
            XmlElement bclr = H.Ch(p, "buClr");
            if (bclr != null) s.BuClr = ColorIn(bclr, ctx, null);
            XmlElement bsz = H.Ch(p, "buSzPct");
            if (bsz != null) s.BuSz = H.D(bsz, "val", 100000) / 100000.0;
            s.Def = ReadRun(H.Ch(p, "defRPr"), ctx);
            return s;
        }

        PStyle[] ReadList(XmlElement lst, Ctx ctx)
        {
            PStyle[] l = new PStyle[9];
            for (int i = 0; i < 9; i++)
            {
                XmlElement e = H.Ch(lst, "lvl" + (i + 1) + "pPr");
                l[i] = e != null ? ReadPara(e, ctx) : null;
            }
            return l;
        }

        static void MergeList(PStyle[] into, PStyle[] o)
        {
            if (o == null) return;
            for (int i = 0; i < 9; i++) if (o[i] != null) { if (into[i] == null) into[i] = new PStyle(); into[i].Merge(o[i]); }
        }

        class BStyle
        {
            public double L = 91440, T = 45720, R = 91440, B = 45720;
            public string Anchor = "t"; public bool Wrap = true; public double FontScale = 1, LnReduce = 0; public string Vert = "";
            public void Merge(XmlElement bp)
            {
                if (bp == null) return;
                if (bp.HasAttribute("lIns")) L = H.D(bp, "lIns", L);
                if (bp.HasAttribute("tIns")) T = H.D(bp, "tIns", T);
                if (bp.HasAttribute("rIns")) R = H.D(bp, "rIns", R);
                if (bp.HasAttribute("bIns")) B = H.D(bp, "bIns", B);
                if (bp.HasAttribute("anchor")) Anchor = bp.GetAttribute("anchor");
                if (bp.HasAttribute("wrap")) Wrap = bp.GetAttribute("wrap") != "none";
                if (bp.HasAttribute("vert")) Vert = bp.GetAttribute("vert");
            }
        }

        // ---------- 자리 표시자 상속 ----------
        class Ph { public string Type; public int? Idx; public XmlElement El; }

        static Ph PhOf(XmlElement sp)
        {
            XmlElement nv = null;
            foreach (XmlElement c in H.All(sp, null)) if (c.LocalName.StartsWith("nv")) { nv = c; break; }
            XmlElement ph = H.Ch(H.Ch(nv, "nvPr"), "ph");
            if (ph == null) return null;
            Ph p = new Ph();
            p.Type = ph.HasAttribute("type") ? ph.GetAttribute("type") : "obj";
            if (ph.HasAttribute("idx")) { int i; if (int.TryParse(ph.GetAttribute("idx"), out i)) p.Idx = i; }
            p.El = sp;
            return p;
        }

        static List<Ph> Placeholders(XmlDocument d)
        {
            List<Ph> l = new List<Ph>();
            if (d == null) return l;
            XmlElement tree = H.Ch(d.DocumentElement, "cSld", "spTree");
            foreach (XmlElement e in H.All(tree, "sp")) { Ph p = PhOf(e); if (p != null) l.Add(p); }
            return l;
        }

        static string Family(string t)
        {
            switch (t)
            {
                case "title": case "ctrTitle": return "title";
                case "body": case "subTitle": case "obj": return "body";
                default: return t;
            }
        }

        static Ph Match(List<Ph> list, Ph want, bool byIdx)
        {
            if (want == null) return null;
            if (byIdx && want.Idx != null)
                foreach (Ph p in list) if (p.Idx == want.Idx && (Family(p.Type) == Family(want.Type) || want.Type == "obj" || p.Type == "obj")) return p;
            foreach (Ph p in list) if (p.Type == want.Type) return p;
            foreach (Ph p in list) if (Family(p.Type) == Family(want.Type)) return p;
            if (byIdx && want.Idx != null) foreach (Ph p in list) if (p.Idx == want.Idx) return p;
            return null;
        }

        class Level
        {
            public List<Ph> Layout, Master;
            public XmlElement TxStyles;
        }

        // ---------- 전체 ----------
        string Build(DocView v)
        {
            XmlDocument pres = Xml("ppt/presentation.xml");
            if (pres == null) throw new InvalidDataException("파워포인트 문서가 아닙니다");
            XmlElement sz = H.Ch(pres.DocumentElement, "sldSz");
            double W = H.D(sz, "cx", 9144000) / Emu, Ht = H.D(sz, "cy", 6858000) / Emu;
            defaultTextStyle = H.Ch(pres.DocumentElement, "defaultTextStyle");
            tableStyles = Xml(RelOfType("ppt/presentation.xml", "/tableStyles"));
            List<string> slides = new List<string>();
            foreach (XmlElement s in H.All(H.Ch(pres.DocumentElement, "sldIdLst"), "sldId"))
            {
                string t = RelTarget("ppt/presentation.xml", s.GetAttribute("id", RNS));
                if (t != null) slides.Add(t);
            }
            StringBuilder sb = new StringBuilder();
            sb.Append("<!DOCTYPE html><html><head><meta http-equiv=\"X-UA-Compatible\" content=\"IE=edge\"><meta charset=\"utf-8\"><style>");
            sb.Append("html,body{margin:0;padding:0;background:#e9ecef}#doc{padding:10px 0}");
            sb.Append(".sw{margin:0 auto 22px auto;width:").Append(H.N(W)).Append("px}");
            sb.Append(".sl{position:relative;overflow:hidden;background:#fff;width:").Append(H.N(W)).Append("px;height:").Append(H.N(Ht)).Append("px;box-shadow:0 1px 4px rgba(0,0,0,.3)}");
            sb.Append(".cap{font:").Append(H.N(Math.Max(12, W / 60))).Append("px 'Malgun Gothic',sans-serif;color:#6b7884;margin-top:4px}");
            sb.Append(".s{position:absolute}.tb{position:absolute;left:0;top:0;width:100%;height:100%;display:table;table-layout:fixed;border-collapse:collapse}.tc{display:table-cell}");
            sb.Append("p{margin:0;white-space:pre-wrap;word-wrap:break-word}svg{position:absolute;left:0;top:0;overflow:visible}");
            sb.Append("table.t{position:absolute;border-collapse:collapse;table-layout:fixed}table.t td{padding:0;overflow:hidden}");
            sb.Append("</style></head><body><div id=\"doc\">");
            int n = 0;
            foreach (string part in slides)
            {
                if (n >= MaxSlides) break;
                n++;
                string hidden = "";
                try
                {
                    StringBuilder one = new StringBuilder();
                    hidden = Slide(part, one);
                    sb.Append("<div class=\"sw\"><div class=\"sl\">").Append(one).Append("</div>");
                }
                catch (Exception ex)
                {
                    Program.Log(ex);
                    sb.Append("<div class=\"sw\"><div class=\"sl\"><p style=\"padding:20px;color:#a33\">이 슬라이드는 그리지 못했습니다.</p></div>");
                }
                sb.Append("<div class=\"cap\">슬라이드 ").Append(n).Append(" / ").Append(slides.Count).Append(hidden).Append("</div></div>");
            }
            if (slides.Count > MaxSlides) sb.Append("<p style=\"text-align:center;color:#6b7884;font:14px 'Malgun Gothic'\">… 앞 ").Append(MaxSlides).Append("장만 표시</p>");
            sb.Append("</div></body></html>");
            v.ContentWidth = W + 24;
            v.Pages = slides.Count;
            return sb.ToString();
        }

        string Slide(string part, StringBuilder sb)
        {
            XmlDocument sd = Xml(part);
            if (sd == null) return "";
            string layoutPart = RelOfType(part, "/slideLayout");
            string masterPart = layoutPart != null ? RelOfType(layoutPart, "/slideMaster") : null;
            XmlDocument ld = Xml(layoutPart), md = Xml(masterPart);
            Ctx ctx = new Ctx();
            ctx.Theme = masterPart != null ? LoadTheme(masterPart) : new Theme();
            XmlElement cm = md != null ? H.Ch(md.DocumentElement, "clrMap") : null;
            if (cm != null) foreach (XmlAttribute a in cm.Attributes) ctx.ClrMap[a.LocalName] = a.Value;
            foreach (XmlDocument d in new XmlDocument[] { ld, sd })
            {
                XmlElement ov = d != null ? H.Ch(d.DocumentElement, "clrMapOvr", "overrideClrMapping") : null;
                if (ov != null) foreach (XmlAttribute a in ov.Attributes) ctx.ClrMap[a.LocalName] = a.Value;
            }
            Level lv = new Level();
            lv.Layout = Placeholders(ld);
            lv.Master = Placeholders(md);
            lv.TxStyles = md != null ? H.Ch(md.DocumentElement, "txStyles") : null;

            // 배경: 슬라이드 → 레이아웃 → 마스터
            string bg = null;
            foreach (KeyValuePair<XmlDocument, string> kv in new KeyValuePair<XmlDocument, string>[] {
                new KeyValuePair<XmlDocument, string>(sd, part), new KeyValuePair<XmlDocument, string>(ld, layoutPart), new KeyValuePair<XmlDocument, string>(md, masterPart) })
            {
                if (kv.Key == null) continue;
                XmlElement b = H.Ch(kv.Key.DocumentElement, "cSld", "bg");
                if (b == null) continue;
                Ctx bc = ctx.With(kv.Value);
                Fill f = null;
                XmlElement bp = H.Ch(b, "bgPr");
                if (bp != null) f = FillOf(bp, bc, null, null);
                XmlElement br = H.Ch(b, "bgRef");
                if (f == null && br != null)
                {
                    XmlElement wrap = br.OwnerDocument.CreateElement("x");
                    XmlElement fr = br.OwnerDocument.CreateElement("fillRef");
                    fr.SetAttribute("idx", br.GetAttribute("idx"));
                    foreach (XmlNode c in br.ChildNodes) fr.AppendChild(c.CloneNode(true));
                    wrap.AppendChild(fr);
                    f = StyleFill(wrap, bc);
                }
                if (f != null) { bg = BackgroundHtml(f); break; }
            }
            if (bg != null) sb.Append(bg);

            bool showMaster = !(H.A(sd.DocumentElement, "showMasterSp") == "0");
            if (showMaster && ld != null && H.A(ld.DocumentElement, "showMasterSp") != "0" && md != null)
                Tree(H.Ch(md.DocumentElement, "cSld", "spTree"), sb, ctx.With(masterPart), Xf.Id, null, lv, true);
            if (showMaster && ld != null)
                Tree(H.Ch(ld.DocumentElement, "cSld", "spTree"), sb, ctx.With(layoutPart), Xf.Id, null, lv, true);
            Tree(H.Ch(sd.DocumentElement, "cSld", "spTree"), sb, ctx.With(part), Xf.Id, null, lv, false);
            return H.A(sd.DocumentElement, "show") == "0" ? " · 숨긴 슬라이드" : "";
        }

        string BackgroundHtml(Fill f)
        {
            if (f.Kind == 1) return "<div class=\"s\" style=\"left:0;top:0;width:100%;height:100%;background:" + H.Css(f.Color) + "\"></div>";
            if (f.Kind == 2)
            {
                StringBuilder st = new StringBuilder();
                foreach (KeyValuePair<double, Color> s in f.Stops) st.Append(',').Append(H.Css(s.Value)).Append(' ').Append(H.N(s.Key * 100)).Append('%');
                string g = f.Radial ? "radial-gradient(circle" + st + ")" : "linear-gradient(" + H.N(f.Angle + 90) + "deg" + st + ")";
                return "<div class=\"s\" style=\"left:0;top:0;width:100%;height:100%;background:" + H.Css(f.Stops[0].Value) + ";background:" + g + "\"></div>";
            }
            if (f.Kind == 3) return "<img class=\"s\" style=\"left:0;top:0;width:100%;height:100%\" src=\"" + H.Esc(f.Image) + "\" alt=\"\">";
            return null;
        }

        // 그룹 좌표 변환: 슬라이드 좌표 = O + K × 자식 좌표 (EMU)
        struct Xf
        {
            public double Ox, Oy, Kx, Ky;
            public static readonly Xf Id = new Xf { Kx = 1, Ky = 1 };
        }

        void Tree(XmlElement tree, StringBuilder sb, Ctx ctx, Xf xf, Fill groupFill, Level lv, bool skipPh)
        {
            if (tree == null) return;
            foreach (XmlElement e in H.All(tree, null))
            {
                try { Element(e, sb, ctx, xf, groupFill, lv, skipPh); }
                catch (Exception ex) { Program.Log(ex); }
            }
        }

        void Element(XmlElement e, StringBuilder sb, Ctx ctx, Xf xf, Fill groupFill, Level lv, bool skipPh)
        {
            switch (e.LocalName)
            {
                case "sp": case "cxnSp": Shape(e, sb, ctx, xf, groupFill, lv, skipPh); break;
                case "pic": Picture(e, sb, ctx, xf, null); break;
                case "grpSp": Group(e, sb, ctx, xf, groupFill, lv, skipPh); break;
                case "graphicFrame": Frame(e, sb, ctx, xf, lv); break;
                case "AlternateContent":
                    {
                        XmlElement pick = H.Ch(e, "Fallback") ?? H.Ch(e, "Choice");
                        if (pick != null) foreach (XmlElement c in H.All(pick, null)) Element(c, sb, ctx, xf, groupFill, lv, skipPh);
                        break;
                    }
            }
        }

        static bool Hidden(XmlElement e)
        {
            foreach (XmlElement c in H.All(e, null))
                if (c.LocalName.StartsWith("nv")) return H.A(H.Ch(c, "cNvPr"), "hidden") == "1";
            return false;
        }

        void Group(XmlElement g, StringBuilder sb, Ctx ctx, Xf xf, Fill groupFill, Level lv, bool skipPh)
        {
            if (Hidden(g)) return;
            XmlElement gp = H.Ch(g, "grpSpPr");
            XmlElement x = H.Ch(gp, "xfrm");
            Xf n = xf;
            if (x != null)
            {
                XmlElement off = H.Ch(x, "off"), ext = H.Ch(x, "ext"), chOff = H.Ch(x, "chOff"), chExt = H.Ch(x, "chExt");
                double ox = H.D(off, "x", 0), oy = H.D(off, "y", 0), cx = H.D(ext, "cx", 1), cy = H.D(ext, "cy", 1);
                double cox = H.D(chOff, "x", ox), coy = H.D(chOff, "y", oy), ccx = H.D(chExt, "cx", cx), ccy = H.D(chExt, "cy", cy);
                double kx = ccx != 0 ? cx / ccx : 1, ky = ccy != 0 ? cy / ccy : 1;
                n.Kx = xf.Kx * kx; n.Ky = xf.Ky * ky;
                n.Ox = xf.Ox + xf.Kx * (ox - cox * kx);
                n.Oy = xf.Oy + xf.Ky * (oy - coy * ky);
            }
            Fill gf = FillOf(gp, ctx, null, groupFill) ?? groupFill;
            foreach (XmlElement c in H.All(g, null))
            {
                if (c.LocalName == "nvGrpSpPr" || c.LocalName == "grpSpPr") continue;
                try { Element(c, sb, ctx, n, gf, lv, skipPh); } catch (Exception ex) { Program.Log(ex); }
            }
        }

        class Box { public double X, Y, W, H, Rot; public bool FlipH, FlipV; }

        static Box BoxOf(XmlElement xfrm, Xf xf)
        {
            if (xfrm == null) return null;
            XmlElement off = H.Ch(xfrm, "off"), ext = H.Ch(xfrm, "ext");
            if (off == null || ext == null) return null;
            Box b = new Box();
            b.X = (xf.Ox + xf.Kx * H.D(off, "x", 0)) / Emu;
            b.Y = (xf.Oy + xf.Ky * H.D(off, "y", 0)) / Emu;
            b.W = Math.Abs(xf.Kx * H.D(ext, "cx", 0)) / Emu;
            b.H = Math.Abs(xf.Ky * H.D(ext, "cy", 0)) / Emu;
            b.Rot = H.D(xfrm, "rot", 0) / 60000.0;
            b.FlipH = xfrm.GetAttribute("flipH") == "1";
            b.FlipV = xfrm.GetAttribute("flipV") == "1";
            return b;
        }

        static string BoxCss(Box b)
        {
            string s = "left:" + H.N(b.X) + "px;top:" + H.N(b.Y) + "px;width:" + H.N(b.W) + "px;height:" + H.N(b.H) + "px";
            if (Math.Abs(b.Rot) > 0.01) s += ";transform:rotate(" + H.N(b.Rot) + "deg);-ms-transform:rotate(" + H.N(b.Rot) + "deg)";
            return s;
        }

        void Shape(XmlElement sp, StringBuilder sb, Ctx ctx, Xf xf, Fill groupFill, Level lv, bool skipPh)
        {
            if (Hidden(sp)) return;
            Ph ph = PhOf(sp);
            if (ph != null && skipPh) return;   // 레이아웃·마스터의 자리 표시자는 그리지 않음
            Ph lph = ph != null ? Match(lv.Layout, ph, true) : null;
            Ph mph = ph != null ? Match(lv.Master, lph ?? ph, false) : null;
            XmlElement spPr = H.Ch(sp, "spPr");
            XmlElement xfrm = H.Ch(spPr, "xfrm");
            if (xfrm == null && lph != null) xfrm = H.Ch(H.Ch(lph.El, "spPr"), "xfrm");
            if (xfrm == null && mph != null) xfrm = H.Ch(H.Ch(mph.El, "spPr"), "xfrm");
            Box b = BoxOf(xfrm, xf);
            if (b == null) return;
            XmlElement style = H.Ch(sp, "style");
            Fill fill = FillOf(spPr, ctx, null, groupFill);
            if (fill == null && style != null) fill = StyleFill(style, ctx);
            if (fill == null && ph == null) fill = null;
            Line line = LineOf(spPr, style, ctx);
            if (H.Ch(spPr, "ln") == null && H.Ch(style, "lnRef") == null) line.On = false;

            sb.Append("<div class=\"s\" style=\"").Append(BoxCss(b)).Append("\">");
            XmlElement geom = H.Ch(spPr, "prstGeom") ?? H.Ch(spPr, "custGeom");
            if (geom == null && (fill != null || line.On)) geom = null;
            Geometry(geom, b, fill, line, sb);
            XmlElement tx = H.Ch(sp, "txBody");
            if (tx != null)
            {
                Color? fontClr = style != null ? ColorIn(H.Ch(style, "fontRef"), ctx, null) : null;
                Text(tx, sp, ph, lph, mph, lv, ctx, b, fontClr, sb, H.Ch(sp, "txXfrm"), xf);
            }
            sb.Append("</div>");
        }

        // ---------- 도형 모양 ----------
        static double Adj(XmlElement geom, string name, double def)
        {
            foreach (XmlElement gd in H.All(H.Ch(geom, "avLst"), "gd"))
            {
                if (gd.GetAttribute("name") != name) continue;
                Match m = Regex.Match(gd.GetAttribute("fmla"), @"val\s+(-?\d+)");
                if (m.Success) return double.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture);
            }
            return def;
        }

        void Geometry(XmlElement geom, Box b, Fill fill, Line line, StringBuilder sb)
        {
            bool hasFill = fill != null && fill.Kind != 0;
            if (!hasFill && !line.On) return;
            double w = b.W, h = b.H, m = Math.Min(w, h);
            string prst = geom != null && geom.LocalName == "prstGeom" ? geom.GetAttribute("prst") : (geom == null ? "rect" : "");
            string d = null;
            bool lineLike = false;
            double[] ends = null;   // 선의 시작·끝 (화살표용)
            switch (prst)
            {
                case "rect": case "flowChartProcess": case "frame": case "snip1Rect": case "snip2SameRect": case "plaque": case "foldedCorner": case "textBox":
                case "flowChartManualInput": case "flowChartPunchedCard": case "flowChartInternalStorage":
                    d = "M0,0H" + H.N(w) + "V" + H.N(h) + "H0Z"; break;
                case "roundRect": case "flowChartAlternateProcess": case "round2SameRect": case "round1Rect":
                    {
                        double r = Math.Min(m / 2, m * Adj(geom, "adj", prst == "roundRect" ? 16667 : 16667) / 100000.0);
                        if (prst == "round2SameRect") d = RoundRect(w, h, r, r, 0, 0);
                        else if (prst == "round1Rect") d = RoundRect(w, h, 0, r, 0, 0);
                        else d = RoundRect(w, h, r, r, r, r);
                        break;
                    }
                case "flowChartTerminator": d = RoundRect(w, h, h / 2, h / 2, h / 2, h / 2); break;
                case "ellipse": case "flowChartConnector": case "cloud": case "cloudCallout": case "donut": case "wedgeEllipseCallout": case "flowChartOr": case "flowChartSummingJunction":
                    d = "M0," + H.N(h / 2) + "A" + H.N(w / 2) + "," + H.N(h / 2) + " 0 1,1 " + H.N(w) + "," + H.N(h / 2) + "A" + H.N(w / 2) + "," + H.N(h / 2) + " 0 1,1 0," + H.N(h / 2) + "Z";
                    break;
                case "triangle": case "flowChartExtract":
                    { double a = w * Adj(geom, "adj", 50000) / 100000.0; d = "M" + H.N(a) + ",0L" + H.N(w) + "," + H.N(h) + "L0," + H.N(h) + "Z"; break; }
                case "flowChartMerge": d = "M0,0H" + H.N(w) + "L" + H.N(w / 2) + "," + H.N(h) + "Z"; break;
                case "rtTriangle": d = "M0,0L" + H.N(w) + "," + H.N(h) + "H0Z"; break;
                case "diamond": case "flowChartDecision": d = "M" + H.N(w / 2) + ",0L" + H.N(w) + "," + H.N(h / 2) + "L" + H.N(w / 2) + "," + H.N(h) + "L0," + H.N(h / 2) + "Z"; break;
                case "parallelogram": case "flowChartInputOutput":
                    { double a = prst == "parallelogram" ? m * Adj(geom, "adj", 25000) / 100000.0 : w / 5; d = "M" + H.N(a) + ",0H" + H.N(w) + "L" + H.N(w - a) + "," + H.N(h) + "H0Z"; break; }
                case "trapezoid": case "flowChartManualOperation":
                    { double a = prst == "trapezoid" ? m * Adj(geom, "adj", 25000) / 100000.0 : w / 5; d = "M0,0H" + H.N(w) + "L" + H.N(w - a) + "," + H.N(h) + "H" + H.N(a) + "Z"; if (prst == "trapezoid") d = "M" + H.N(a) + ",0H" + H.N(w - a) + "L" + H.N(w) + "," + H.N(h) + "H0Z"; break; }
                case "hexagon": case "flowChartPreparation":
                    { double a = m * Adj(geom, "adj", 25000) / 100000.0; d = "M" + H.N(a) + ",0H" + H.N(w - a) + "L" + H.N(w) + "," + H.N(h / 2) + "L" + H.N(w - a) + "," + H.N(h) + "H" + H.N(a) + "L0," + H.N(h / 2) + "Z"; break; }
                case "octagon":
                    { double a = m * Adj(geom, "adj", 29289) / 100000.0; d = "M" + H.N(a) + ",0H" + H.N(w - a) + "L" + H.N(w) + "," + H.N(a) + "V" + H.N(h - a) + "L" + H.N(w - a) + "," + H.N(h) + "H" + H.N(a) + "L0," + H.N(h - a) + "V" + H.N(a) + "Z"; break; }
                case "homePlate": case "pentagon":
                    { double a = m * Adj(geom, "adj", 50000) / 100000.0; d = "M0,0H" + H.N(w - a) + "L" + H.N(w) + "," + H.N(h / 2) + "L" + H.N(w - a) + "," + H.N(h) + "H0Z"; break; }
                case "chevron":
                    { double a = m * Adj(geom, "adj", 50000) / 100000.0; d = "M0,0H" + H.N(w - a) + "L" + H.N(w) + "," + H.N(h / 2) + "L" + H.N(w - a) + "," + H.N(h) + "H0L" + H.N(a) + "," + H.N(h / 2) + "Z"; break; }
                case "rightArrow": case "leftArrow": case "upArrow": case "downArrow": case "leftRightArrow": case "notchedRightArrow":
                    d = Arrow(prst, w, h, Adj(geom, "adj1", 50000) / 100000.0, Adj(geom, "adj2", 50000) / 100000.0); break;
                case "plus": case "mathPlus":
                    { double a = m * Adj(geom, "adj", 25000) / 100000.0; d = "M" + H.N(a) + ",0H" + H.N(w - a) + "V" + H.N(a) + "H" + H.N(w) + "V" + H.N(h - a) + "H" + H.N(w - a) + "V" + H.N(h) + "H" + H.N(a) + "V" + H.N(h - a) + "H0V" + H.N(a) + "H" + H.N(a) + "Z"; break; }
                case "star5": case "star4": case "star6": case "star8": case "star10": case "star12":
                    d = Star(int.Parse(prst.Substring(4)), w, h); break;
                case "wedgeRectCallout": case "wedgeRoundRectCallout":
                    {
                        double tx = w / 2 + w * Adj(geom, "adj1", -20833) / 100000.0, ty = h / 2 + h * Adj(geom, "adj2", 62500) / 100000.0;
                        double r = prst == "wedgeRoundRectCallout" ? m * 0.16667 : 0;
                        double bx1 = w * 0.30, bx2 = w * 0.45, by = ty > h ? h : (ty < 0 ? 0 : h / 2);
                        string tail = (ty > h || ty < 0) ? "M" + H.N(bx1) + "," + H.N(by) + "L" + H.N(tx) + "," + H.N(ty) + "L" + H.N(bx2) + "," + H.N(by) + "Z"
                            : "M" + H.N(tx < 0 ? 0 : w) + "," + H.N(h * 0.35) + "L" + H.N(tx) + "," + H.N(ty) + "L" + H.N(tx < 0 ? 0 : w) + "," + H.N(h * 0.55) + "Z";
                        d = RoundRect(w, h, r, r, r, r) + tail;
                        break;
                    }
                case "line": case "straightConnector1": case "lineInv":
                    lineLike = true; ends = new double[] { 0, 0, w, h }; d = "M0,0L" + H.N(w) + "," + H.N(h); break;
                case "bentConnector2": lineLike = true; ends = new double[] { w, 0, w, h }; d = "M0,0H" + H.N(w) + "V" + H.N(h); break;
                case "bentConnector3": case "bentConnector4": case "bentConnector5":
                    { lineLike = true; double a = w * Adj(geom, "adj1", 50000) / 100000.0; ends = new double[] { a, h, w, h }; d = "M0,0H" + H.N(a) + "V" + H.N(h) + "H" + H.N(w); break; }
                case "curvedConnector2": case "curvedConnector3": case "curvedConnector4": case "curvedConnector5":
                    lineLike = true; ends = new double[] { w / 2, h, w, h }; d = "M0,0C" + H.N(w / 2) + ",0 " + H.N(w / 2) + "," + H.N(h) + " " + H.N(w) + "," + H.N(h); break;
                case "arc":
                    {
                        lineLike = true;
                        double a1 = Adj(geom, "adj1", 16200000) / 60000.0 * Math.PI / 180, a2 = Adj(geom, "adj2", 0) / 60000.0 * Math.PI / 180;
                        double sx = w / 2 + w / 2 * Math.Cos(a1), sy = h / 2 + h / 2 * Math.Sin(a1), ex = w / 2 + w / 2 * Math.Cos(a2), ey = h / 2 + h / 2 * Math.Sin(a2);
                        double sw = a2 - a1; while (sw < 0) sw += 2 * Math.PI;
                        d = "M" + H.N(sx) + "," + H.N(sy) + "A" + H.N(w / 2) + "," + H.N(h / 2) + " 0 " + (sw > Math.PI ? 1 : 0) + ",1 " + H.N(ex) + "," + H.N(ey);
                        hasFill = false;
                        break;
                    }
                case "":
                    d = CustomPath(geom, w, h); break;
                default:
                    d = "M0,0H" + H.N(w) + "V" + H.N(h) + "H0Z"; break;
            }
            if (d == null) return;
            if (lineLike) hasFill = false;
            StringBuilder s = new StringBuilder();
            s.Append("<svg width=\"").Append(H.N(Math.Max(w, 1))).Append("\" height=\"").Append(H.N(Math.Max(h, 1))).Append("\"");
            if (b.FlipH || b.FlipV)
                s.Append(" style=\"transform:scale(").Append(b.FlipH ? "-1" : "1").Append(',').Append(b.FlipV ? "-1" : "1").Append(");-ms-transform:scale(").Append(b.FlipH ? "-1" : "1").Append(',').Append(b.FlipV ? "-1" : "1").Append(")\"");
            s.Append('>');
            string fillAttr = "none";
            if (hasFill)
            {
                if (fill.Kind == 1) fillAttr = SvgColor(fill.Color, "fill");
                else if (fill.Kind == 2)
                {
                    string id = "g" + (++gradSeq);
                    s.Append("<defs>");
                    if (fill.Radial) s.Append("<radialGradient id=\"").Append(id).Append("\">");
                    else
                    {
                        double rad = fill.Angle * Math.PI / 180, cx = Math.Cos(rad) / 2, cy = Math.Sin(rad) / 2;
                        s.Append("<linearGradient id=\"").Append(id).Append("\" x1=\"").Append(H.N(0.5 - cx)).Append("\" y1=\"").Append(H.N(0.5 - cy))
                         .Append("\" x2=\"").Append(H.N(0.5 + cx)).Append("\" y2=\"").Append(H.N(0.5 + cy)).Append("\">");
                    }
                    foreach (KeyValuePair<double, Color> st in fill.Stops)
                        s.Append("<stop offset=\"").Append(H.N(st.Key)).Append("\" stop-color=\"").Append(H.Css(Color.FromArgb(255, st.Value))).Append("\" stop-opacity=\"").Append(H.N(st.Value.A / 255.0)).Append("\"/>");
                    s.Append(fill.Radial ? "</radialGradient>" : "</linearGradient>").Append("</defs>");
                    fillAttr = "url(#" + id + ")";
                }
                else if (fill.Kind == 3)
                {
                    string id = "c" + (++gradSeq);
                    s.Append("<defs><clipPath id=\"").Append(id).Append("\"><path d=\"").Append(d).Append("\"/></clipPath></defs>");
                    s.Append("<image width=\"").Append(H.N(w)).Append("\" height=\"").Append(H.N(h)).Append("\" preserveAspectRatio=\"none\" clip-path=\"url(#").Append(id).Append(")\" xlink:href=\"").Append(H.Esc(fill.Image))
                     .Append("\" href=\"").Append(H.Esc(fill.Image)).Append("\" xmlns:xlink=\"http://www.w3.org/1999/xlink\"/>");
                    fillAttr = "none";
                }
            }
            if (fillAttr.StartsWith("fill=")) s.Append("<path d=\"").Append(d).Append("\" ").Append(fillAttr);
            else s.Append("<path d=\"").Append(d).Append("\" fill=\"").Append(fillAttr).Append('"');
            if (line.On)
            {
                s.Append(' ').Append(SvgColor(line.Color, "stroke")).Append(" stroke-width=\"").Append(H.N(line.Width)).Append("\" stroke-linejoin=\"round\"");
                string da = Dash(line.Dash, line.Width);
                if (da.Length > 0) s.Append(" stroke-dasharray=\"").Append(da).Append('"');
            }
            s.Append("/>");
            if (line.On && ends != null)
            {
                if (line.Tail.Length > 0) s.Append(ArrowHead(ends[0], ends[1], ends[2], ends[3], line));
                if (line.Head.Length > 0) s.Append(ArrowHead(ends[0] == 0 && ends[1] == 0 ? w : (prst.StartsWith("bent") || prst.StartsWith("curved") ? w * 0.5 : w), prst.StartsWith("bent") || prst.StartsWith("curved") ? 0 : h, 0, 0, line));
            }
            s.Append("</svg>");
            sb.Append(s);
        }

        static string SvgColor(Color c, string attr)
        {
            string r = attr + "=\"" + H.Css(Color.FromArgb(255, c)) + "\"";
            if (c.A < 255) r += " " + attr + "-opacity=\"" + H.N(c.A / 255.0) + "\"";
            return r;
        }

        static string Dash(string d, double w)
        {
            double k = Math.Max(1, w);
            switch (d)
            {
                case "dash": return H.N(4 * k) + "," + H.N(3 * k);
                case "sysDash": return H.N(3 * k) + "," + H.N(1 * k);
                case "dot": case "sysDot": return H.N(1 * k) + "," + H.N(1 * k);
                case "lgDash": return H.N(8 * k) + "," + H.N(3 * k);
                case "dashDot": case "sysDashDot": return H.N(4 * k) + "," + H.N(3 * k) + "," + H.N(k) + "," + H.N(3 * k);
                case "lgDashDot": case "lgDashDotDot": case "sysDashDotDot": return H.N(8 * k) + "," + H.N(3 * k) + "," + H.N(k) + "," + H.N(3 * k);
            }
            return "";
        }

        static string ArrowHead(double fx, double fy, double tx, double ty, Line line)
        {
            double ang = Math.Atan2(ty - fy, tx - fx), len = Math.Max(6, line.Width * 3.5), wid = Math.Max(4, line.Width * 2.5);
            double bx = tx - len * Math.Cos(ang), by = ty - len * Math.Sin(ang);
            double px = -Math.Sin(ang) * wid / 2, py = Math.Cos(ang) * wid / 2;
            return "<path d=\"M" + H.N(tx) + "," + H.N(ty) + "L" + H.N(bx + px) + "," + H.N(by + py) + "L" + H.N(bx - px) + "," + H.N(by - py) + "Z\" " + SvgColor(line.Color, "fill") + "/>";
        }

        static string RoundRect(double w, double h, double tl, double tr, double br, double bl)
        {
            return "M" + H.N(tl) + ",0H" + H.N(w - tr) + (tr > 0 ? "A" + H.N(tr) + "," + H.N(tr) + " 0 0,1 " + H.N(w) + "," + H.N(tr) : "")
                + "V" + H.N(h - br) + (br > 0 ? "A" + H.N(br) + "," + H.N(br) + " 0 0,1 " + H.N(w - br) + "," + H.N(h) : "")
                + "H" + H.N(bl) + (bl > 0 ? "A" + H.N(bl) + "," + H.N(bl) + " 0 0,1 0," + H.N(h - bl) : "")
                + "V" + H.N(tl) + (tl > 0 ? "A" + H.N(tl) + "," + H.N(tl) + " 0 0,1 " + H.N(tl) + ",0" : "") + "Z";
        }

        static string Arrow(string prst, double w, double h, double a1, double a2)
        {
            if (prst == "upArrow" || prst == "downArrow")
            {
                double shaft = w * a1, head = Math.Min(w, h) * a2, x1 = (w - shaft) / 2, x2 = (w + shaft) / 2;
                if (prst == "downArrow") return "M" + H.N(x1) + ",0H" + H.N(x2) + "V" + H.N(h - head) + "H" + H.N(w) + "L" + H.N(w / 2) + "," + H.N(h) + "L0," + H.N(h - head) + "H" + H.N(x1) + "Z";
                return "M" + H.N(w / 2) + ",0L" + H.N(w) + "," + H.N(head) + "H" + H.N(x2) + "V" + H.N(h) + "H" + H.N(x1) + "V" + H.N(head) + "H0Z";
            }
            double sh = h * a1, hd = Math.Min(w, h) * a2, y1 = (h - sh) / 2, y2 = (h + sh) / 2;
            if (prst == "leftArrow") return "M0," + H.N(h / 2) + "L" + H.N(hd) + ",0V" + H.N(y1) + "H" + H.N(w) + "V" + H.N(y2) + "H" + H.N(hd) + "V" + H.N(h) + "Z";
            if (prst == "leftRightArrow") return "M0," + H.N(h / 2) + "L" + H.N(hd) + ",0V" + H.N(y1) + "H" + H.N(w - hd) + "V0L" + H.N(w) + "," + H.N(h / 2) + "L" + H.N(w - hd) + "," + H.N(h) + "V" + H.N(y2) + "H" + H.N(hd) + "V" + H.N(h) + "Z";
            return "M0," + H.N(y1) + "H" + H.N(w - hd) + "V0L" + H.N(w) + "," + H.N(h / 2) + "L" + H.N(w - hd) + "," + H.N(h) + "V" + H.N(y2) + "H0Z";
        }

        static string Star(int n, double w, double h)
        {
            StringBuilder s = new StringBuilder();
            double inner = n == 4 ? 0.38 : n == 5 ? 0.38 : 0.5;
            for (int i = 0; i < n * 2; i++)
            {
                double ang = -Math.PI / 2 + i * Math.PI / n, r = i % 2 == 0 ? 1 : inner;
                s.Append(i == 0 ? "M" : "L").Append(H.N(w / 2 + w / 2 * r * Math.Cos(ang))).Append(',').Append(H.N(h / 2 + h / 2 * r * Math.Sin(ang)));
            }
            return s.Append('Z').ToString();
        }

        static string CustomPath(XmlElement geom, double w, double h)
        {
            StringBuilder s = new StringBuilder();
            foreach (XmlElement p in H.All(H.Ch(geom, "pathLst"), "path"))
            {
                double pw = H.D(p, "w", 0), ph = H.D(p, "h", 0);
                double kx = pw > 0 ? w / pw : 1 / Emu, ky = ph > 0 ? h / ph : 1 / Emu;
                double cx = 0, cy = 0;
                foreach (XmlElement c in H.All(p, null))
                {
                    List<XmlElement> pts = H.All(c, "pt");
                    switch (c.LocalName)
                    {
                        case "moveTo": if (pts.Count > 0) { cx = H.D(pts[0], "x", 0); cy = H.D(pts[0], "y", 0); s.Append('M').Append(H.N(cx * kx)).Append(',').Append(H.N(cy * ky)); } break;
                        case "lnTo": if (pts.Count > 0) { cx = H.D(pts[0], "x", 0); cy = H.D(pts[0], "y", 0); s.Append('L').Append(H.N(cx * kx)).Append(',').Append(H.N(cy * ky)); } break;
                        case "cubicBezTo":
                            if (pts.Count >= 3)
                            {
                                s.Append('C');
                                for (int i = 0; i < 3; i++) s.Append(H.N(H.D(pts[i], "x", 0) * kx)).Append(',').Append(H.N(H.D(pts[i], "y", 0) * ky)).Append(i < 2 ? " " : "");
                                cx = H.D(pts[2], "x", 0); cy = H.D(pts[2], "y", 0);
                            }
                            break;
                        case "quadBezTo":
                            if (pts.Count >= 2)
                            {
                                s.Append('Q').Append(H.N(H.D(pts[0], "x", 0) * kx)).Append(',').Append(H.N(H.D(pts[0], "y", 0) * ky)).Append(' ')
                                 .Append(H.N(H.D(pts[1], "x", 0) * kx)).Append(',').Append(H.N(H.D(pts[1], "y", 0) * ky));
                                cx = H.D(pts[1], "x", 0); cy = H.D(pts[1], "y", 0);
                            }
                            break;
                        case "arcTo":
                            {
                                double wr = H.D(c, "wR", 0), hr = H.D(c, "hR", 0);
                                double st = H.D(c, "stAng", 0) / 60000.0 * Math.PI / 180, sw = H.D(c, "swAng", 0) / 60000.0 * Math.PI / 180;
                                double ocx = cx - wr * Math.Cos(st), ocy = cy - hr * Math.Sin(st);
                                double ex = ocx + wr * Math.Cos(st + sw), ey = ocy + hr * Math.Sin(st + sw);
                                s.Append('A').Append(H.N(wr * kx)).Append(',').Append(H.N(hr * ky)).Append(" 0 ").Append(Math.Abs(sw) > Math.PI ? 1 : 0).Append(',').Append(sw > 0 ? 1 : 0)
                                 .Append(' ').Append(H.N(ex * kx)).Append(',').Append(H.N(ey * ky));
                                cx = ex; cy = ey;
                                break;
                            }
                        case "close": s.Append('Z'); break;
                    }
                }
            }
            return s.Length > 0 ? s.ToString() : null;
        }

        // ---------- 글자 ----------
        void Text(XmlElement tx, XmlElement sp, Ph ph, Ph lph, Ph mph, Level lv, Ctx ctx, Box b, Color? fontClr, StringBuilder sb, XmlElement txXfrm, Xf xf)
        {
            // 단계별 문단 모양: (기본 글자 모양) → 마스터 글자 모양 → 마스터·레이아웃 자리 표시자 → 도형 자체
            PStyle[] lst = new PStyle[9];
            for (int i = 0; i < 9; i++) lst[i] = new PStyle();
            if (ph == null)
            {
                MergeList(lst, ReadList(defaultTextStyle, ctx));
                MergeList(lst, ReadList(H.Ch(lv.TxStyles, "otherStyle"), ctx));
            }
            else
            {
                string fam = Family(ph.Type);
                MergeList(lst, ReadList(defaultTextStyle, ctx));
                MergeList(lst, ReadList(H.Ch(lv.TxStyles, fam == "title" ? "titleStyle" : fam == "body" ? "bodyStyle" : "otherStyle"), ctx));
                if (mph != null) MergeList(lst, ReadList(H.Ch(H.Ch(mph.El, "txBody"), "lstStyle"), ctx));
                if (lph != null) MergeList(lst, ReadList(H.Ch(H.Ch(lph.El, "txBody"), "lstStyle"), ctx));
            }
            // 도형 스타일의 글자색(fontRef)은 마스터 기본값보다 앞서고, 도형·문단·글자에 직접 준 색보다는 뒤
            if (fontClr != null) for (int i = 0; i < 9; i++) lst[i].Def.Clr = fontClr;
            MergeList(lst, ReadList(H.Ch(tx, "lstStyle"), ctx));
            BStyle bs = new BStyle();
            if (mph != null) bs.Merge(H.Ch(H.Ch(mph.El, "txBody"), "bodyPr"));
            if (lph != null) bs.Merge(H.Ch(H.Ch(lph.El, "txBody"), "bodyPr"));
            XmlElement bp = H.Ch(tx, "bodyPr");
            bs.Merge(bp);
            XmlElement na = H.Ch(bp, "normAutofit");
            if (na != null) { bs.FontScale = H.D(na, "fontScale", 100000) / 100000.0; bs.LnReduce = H.D(na, "lnSpcReduction", 0) / 100000.0; }
            string paras = Paragraphs(tx, lst, bs, ctx, fontClr, sb.Length);
            if (paras == null) return;
            string box = "";
            if (txXfrm != null)
            {
                Box tb = BoxOf(txXfrm, xf);
                if (tb != null) box = "left:" + H.N(tb.X - b.X) + "px;top:" + H.N(tb.Y - b.Y) + "px;width:" + H.N(tb.W) + "px;height:" + H.N(tb.H) + "px;";
            }
            string va = bs.Anchor == "ctr" ? "middle" : bs.Anchor == "b" ? "bottom" : "top";
            sb.Append("<div class=\"tb\" style=\"").Append(box).Append("\"><div class=\"tc\" style=\"vertical-align:").Append(va).Append(";padding:")
              .Append(H.N(bs.T / Emu)).Append("px ").Append(H.N(bs.R / Emu)).Append("px ").Append(H.N(bs.B / Emu)).Append("px ").Append(H.N(bs.L / Emu)).Append("px")
              .Append(bs.Wrap ? "" : ";white-space:pre").Append("\">").Append(paras).Append("</div></div>");
        }

        // 문단들 → HTML (글자가 하나도 없으면 null)
        string Paragraphs(XmlElement tx, PStyle[] lst, BStyle bs, Ctx ctx, Color? fontClr, int seed)
        {
            StringBuilder o = new StringBuilder();
            bool any = false;
            int[] autoNum = new int[9];
            foreach (XmlElement p in H.All(tx, "p"))
            {
                XmlElement pPr = H.Ch(p, "pPr");
                int lvl = Math.Max(0, Math.Min(8, (int)H.D(pPr, "lvl", 0)));
                PStyle ps = lst[lvl].Copy();
                ps.Merge(ReadPara(pPr, ctx));
                StringBuilder runs = new StringBuilder();
                double firstSz = 0;
                bool hasText = false;
                foreach (XmlElement r in H.All(p, null))
                {
                    if (r.LocalName == "r" || r.LocalName == "fld")
                    {
                        string t = H.Ch(r, "t") != null ? H.Ch(r, "t").InnerText : "";
                        RStyle rs = ps.Def.Copy();
                        rs.Merge(ReadRun(H.Ch(r, "rPr"), ctx));
                        if (firstSz == 0) firstSz = rs.Sz ?? 1800;
                        if (t.Length > 0) hasText = true;
                        runs.Append("<span style=\"").Append(RunCss(rs, bs, ctx, fontClr)).Append("\">").Append(H.Esc(t)).Append("</span>");
                    }
                    else if (r.LocalName == "br")
                    {
                        RStyle rs = ps.Def.Copy();
                        rs.Merge(ReadRun(H.Ch(r, "rPr"), ctx));
                        runs.Append("<br>");
                    }
                }
                RStyle end = ps.Def.Copy();
                end.Merge(ReadRun(H.Ch(p, "endParaRPr"), ctx));
                if (firstSz == 0) firstSz = end.Sz ?? ps.Def.Sz ?? 1800;
                double szPt = firstSz / 100.0 * bs.FontScale;
                if (!hasText) runs.Append("<span style=\"").Append(RunCss(end, bs, ctx, fontClr)).Append("\">&#160;</span>");
                if (hasText) any = true;
                // 글머리표
                string bullet = "";
                if (hasText && !string.IsNullOrEmpty(ps.Bu))
                {
                    string ch;
                    if (ps.Bu == "#") { autoNum[lvl]++; ch = AutoNum(ps.BuAuto, ps.BuStart + autoNum[lvl] - 1); }
                    else ch = BulletChar(ps.Bu, ps.BuFont);
                    RStyle brs = ps.Def.Copy();
                    XmlElement firstR = H.Ch(H.Ch(p, "r"), "rPr");
                    brs.Merge(ReadRun(firstR, ctx));
                    if (ps.BuClr != null) brs.Clr = ps.BuClr;
                    brs.B = false; brs.I = false; brs.U = null; brs.Strike = false;
                    if (ps.BuSz != null && brs.Sz != null) brs.Sz = brs.Sz * ps.BuSz;
                    double ind = -(ps.Indent ?? 0) / Emu;
                    bullet = "<span style=\"" + RunCss(brs, bs, ctx, fontClr) + ";display:inline-block;min-width:" + H.N(Math.Max(0, ind)) + "px;text-indent:0\">" + H.Esc(ch) + "</span>";
                }
                else if (!hasText || string.IsNullOrEmpty(ps.Bu)) { if (!hasText) for (int i = lvl; i < 9; i++) autoNum[i] = 0; }
                StringBuilder css = new StringBuilder();
                css.Append("font-size:").Append(H.N(szPt)).Append("pt");
                string al = ps.Algn == "ctr" ? "center" : ps.Algn == "r" ? "right" : (ps.Algn == "just" || ps.Algn == "dist" || ps.Algn == "thaiDist") ? "justify" : "left";
                css.Append(";text-align:").Append(al);
                if ((ps.MarL ?? 0) != 0) css.Append(";margin-left:").Append(H.N((ps.MarL ?? 0) / Emu)).Append("px");
                if ((ps.Indent ?? 0) != 0) css.Append(";text-indent:").Append(H.N((ps.Indent ?? 0) / Emu)).Append("px");
                double lh = 1.2;
                if (ps.LnPct != null) lh = 1.2 * ps.LnPct.Value / 100000.0;
                lh *= (1 - bs.LnReduce);
                if (ps.LnPts != null) css.Append(";line-height:").Append(H.N(ps.LnPts.Value / 100.0)).Append("pt");
                else css.Append(";line-height:").Append(H.N(Math.Max(0.5, lh)));
                if (ps.BefPts != null) css.Append(";margin-top:").Append(H.N(ps.BefPts.Value / 100.0)).Append("pt");
                else if (ps.BefPct != null) css.Append(";margin-top:").Append(H.N(ps.BefPct.Value / 100000.0 * 1.2)).Append("em");
                if (ps.AftPts != null) css.Append(";margin-bottom:").Append(H.N(ps.AftPts.Value / 100.0)).Append("pt");
                else if (ps.AftPct != null) css.Append(";margin-bottom:").Append(H.N(ps.AftPct.Value / 100000.0 * 1.2)).Append("em");
                o.Append("<p style=\"").Append(css).Append("\">").Append(bullet).Append(runs).Append("</p>");
            }
            return any ? o.ToString() : null;
        }

        string RunCss(RStyle rs, BStyle bs, Ctx ctx, Color? fontClr)
        {
            StringBuilder c = new StringBuilder();
            double sz = (rs.Sz ?? 1800) / 100.0 * bs.FontScale;
            if (rs.Baseline != null && rs.Baseline.Value != 0)
            {
                c.Append("font-size:").Append(H.N(sz * 0.7)).Append("pt;vertical-align:").Append(rs.Baseline.Value > 0 ? "super" : "sub");
            }
            else c.Append("font-size:").Append(H.N(sz)).Append("pt");
            string latin = FontName(rs.Latin, ctx, true), ea = FontName(rs.Ea, ctx, false);
            if (latin.Length == 0) latin = ctx.Theme.MinorLatin;
            if (ea.Length == 0) ea = ctx.Theme.MinorEa;
            c.Append(";font-family:").Append(H.FontList(latin, ea).Replace("\"", "'"));
            if (rs.B == true) c.Append(";font-weight:bold");
            if (rs.I == true) c.Append(";font-style:italic");
            bool u = rs.U != null && rs.U != "none", s = rs.Strike == true;
            if (u || s) c.Append(";text-decoration:").Append(u ? "underline" : "").Append(u && s ? " " : "").Append(s ? "line-through" : "");
            Color? col = rs.Clr ?? fontClr;
            c.Append(";color:").Append(H.Css(col ?? (ctx.Theme.Colors.ContainsKey("dk1") ? MapColor("tx1", ctx) : Color.Black)));
            return c.ToString();
        }

        Color MapColor(string name, Ctx ctx)
        {
            string m;
            if (ctx.ClrMap.TryGetValue(name, out m)) name = m;
            Color c;
            return ctx.Theme.Colors.TryGetValue(name, out c) ? c : Color.Black;
        }

        static string FontName(string f, Ctx ctx, bool latin)
        {
            if (string.IsNullOrEmpty(f)) return "";
            switch (f)
            {
                case "+mj-lt": return ctx.Theme.MajorLatin;
                case "+mn-lt": return ctx.Theme.MinorLatin;
                case "+mj-ea": return ctx.Theme.MajorEa;
                case "+mn-ea": return ctx.Theme.MinorEa;
            }
            return f.StartsWith("+") ? "" : f;
        }

        static string BulletChar(string ch, string font)
        {
            if (string.IsNullOrEmpty(ch)) return "•";
            bool sym = font != null && (font.IndexOf("Wingdings", StringComparison.OrdinalIgnoreCase) >= 0 || font.IndexOf("Symbol", StringComparison.OrdinalIgnoreCase) >= 0 || font.IndexOf("Webdings", StringComparison.OrdinalIgnoreCase) >= 0);
            if (!sym) return ch;
            switch (ch)
            {
                case "l": return "●"; case "n": return "■"; case "q": return "❑"; case "v": return "❖"; case "u": return "◆";
                case "Ø": return "➢"; case "ü": return "✓"; case "§": return "▪"; case "Ü": return "➢"; case "ð": return "⇨";
                case "è": return "➔"; case "Ö": return "✓"; case "o": return "□"; case "p": return "□"; case "w": return "⬥"; case "·": return "•";
            }
            return "•";
        }

        static string AutoNum(string type, int n)
        {
            type = type ?? "arabicPeriod";
            string body;
            if (type.StartsWith("alphaLc")) body = Alpha(n).ToLowerInvariant();
            else if (type.StartsWith("alphaUc")) body = Alpha(n);
            else if (type.StartsWith("romanLc")) body = Roman(n).ToLowerInvariant();
            else if (type.StartsWith("romanUc")) body = Roman(n);
            else if (type.StartsWith("circleNum")) body = n >= 1 && n <= 20 ? ((char)(0x2460 + n - 1)).ToString() : n.ToString();
            else if (type.StartsWith("ea1Jpn") || type.StartsWith("hangul") || type.StartsWith("ea1Chs")) body = n.ToString();
            else body = n.ToString();
            if (type.EndsWith("ParenBoth")) return "(" + body + ")";
            if (type.EndsWith("ParenR")) return body + ")";
            if (type.EndsWith("Period")) return body + ".";
            if (type.EndsWith("Plain") || type.StartsWith("circleNum")) return body;
            return body + ".";
        }

        static string Alpha(int n)
        {
            string s = "";
            while (n > 0) { n--; s = (char)('A' + n % 26) + s; n /= 26; }
            return s;
        }

        static string Roman(int n)
        {
            int[] v = { 1000, 900, 500, 400, 100, 90, 50, 40, 10, 9, 5, 4, 1 };
            string[] r = { "M", "CM", "D", "CD", "C", "XC", "L", "XL", "X", "IX", "V", "IV", "I" };
            StringBuilder s = new StringBuilder();
            for (int i = 0; i < v.Length; i++) while (n >= v[i]) { s.Append(r[i]); n -= v[i]; }
            return s.ToString();
        }

        // ---------- 그림 ----------
        void Picture(XmlElement pic, StringBuilder sb, Ctx ctx, Xf xf, Box force)
        {
            if (Hidden(pic)) return;
            XmlElement spPr = H.Ch(pic, "spPr");
            Box b = force ?? BoxOf(H.Ch(spPr, "xfrm"), xf);
            if (b == null) return;
            XmlElement bf = H.Ch(pic, "blipFill");
            string src = Image(H.Ch(bf, "blip"), ctx);
            sb.Append("<div class=\"s\" style=\"").Append(BoxCss(b)).Append(";overflow:hidden\">");
            if (src != null)
            {
                XmlElement sr = H.Ch(bf, "srcRect");
                double l = H.D(sr, "l", 0) / 100000.0, t = H.D(sr, "t", 0) / 100000.0, r = H.D(sr, "r", 0) / 100000.0, bt = H.D(sr, "b", 0) / 100000.0;
                double fw = Math.Max(0.01, 1 - l - r), fh = Math.Max(0.01, 1 - t - bt);
                double iw = b.W / fw, ih = b.H / fh;
                string flip = (b.FlipH || b.FlipV) ? ";transform:scale(" + (b.FlipH ? "-1" : "1") + "," + (b.FlipV ? "-1" : "1") + ");-ms-transform:scale(" + (b.FlipH ? "-1" : "1") + "," + (b.FlipV ? "-1" : "1") + ")" : "";
                sb.Append("<img src=\"").Append(H.Esc(src)).Append("\" alt=\"\" style=\"position:absolute;left:").Append(H.N(-l * iw)).Append("px;top:").Append(H.N(-t * ih))
                  .Append("px;width:").Append(H.N(iw)).Append("px;height:").Append(H.N(ih)).Append("px").Append(flip).Append("\">");
            }
            else sb.Append("<div style=\"position:absolute;left:0;top:0;right:0;bottom:0;background:#eef0f2;border:1px dashed #b9c1c9\"></div>");
            Line line = LineOf(spPr, H.Ch(pic, "style"), ctx);
            if (H.Ch(spPr, "ln") == null) line.On = false;
            if (line.On) Geometry(null, new Box { W = b.W, H = b.H }, null, line, sb);
            sb.Append("</div>");
        }

        // ---------- 표·차트·SmartArt·OLE ----------
        void Frame(XmlElement gf, StringBuilder sb, Ctx ctx, Xf xf, Level lv)
        {
            if (Hidden(gf)) return;
            Box b = BoxOf(H.Ch(gf, "xfrm"), xf);
            XmlElement gd = H.Ch(gf, "graphic", "graphicData");
            if (b == null || gd == null) return;
            string uri = gd.GetAttribute("uri");
            XmlElement tbl = H.Ch(gd, "tbl");
            if (tbl != null) { Table(tbl, b, sb, ctx); return; }
            if (uri.EndsWith("/diagram"))
            {
                if (Diagram(gd, b, sb, ctx, lv)) return;
            }
            XmlElement pic = H.Desc(gd, "pic");
            if (pic != null) { Picture(pic, sb, ctx, xf, b); return; }
            if (uri.EndsWith("/chart"))
            {
                XmlElement chEl = H.Desc(gd, "chart");
                string cpart = chEl != null ? RelTarget(ctx.Part, chEl.GetAttribute("id", RNS)) : null;
                XmlDocument cdoc = Xml(cpart);
                if (cdoc != null)
                {
                    try { if (Chart(cdoc, b, sb, ctx.With(cpart))) return; }
                    catch (Exception ex) { Program.Log(ex); }
                }
            }
            string label = uri.EndsWith("/chart") ? "차트" : uri.EndsWith("/diagram") ? "SmartArt" : "개체";
            string title = "";
            if (uri.EndsWith("/chart"))
            {
                XmlElement ch = H.Desc(gd, "chart");
                string target = ch != null ? RelTarget(ctx.Part, ch.GetAttribute("id", RNS)) : null;
                XmlDocument cd = Xml(target);
                XmlElement te = cd != null ? H.Desc(cd.DocumentElement, "title") : null;
                if (te != null) foreach (XmlNode t in te.GetElementsByTagName("*")) if (t.LocalName == "t") title += t.InnerText;
            }
            sb.Append("<div class=\"s\" style=\"").Append(BoxCss(b)).Append(";background:#f6f8fa;border:1px solid #c9d1d9;box-sizing:border-box\"><div class=\"tb\"><div class=\"tc\" style=\"vertical-align:middle;text-align:center;font:")
              .Append(H.N(Math.Max(14, Math.Min(28, b.H / 8)))).Append("px 'Malgun Gothic',sans-serif;color:#6b7884\">[").Append(label).Append("]")
              .Append(title.Length > 0 ? "<br>" + H.Esc(title) : "").Append("</div></div></div>");
        }

        bool Diagram(XmlElement gd, Box b, StringBuilder sb, Ctx ctx, Level lv)
        {
            XmlElement ids = H.Ch(gd, "relIds");
            string dataPart = ids != null ? RelTarget(ctx.Part, ids.GetAttribute("dm", RNS)) : null;
            XmlDocument data = Xml(dataPart);
            string drawing = null;
            if (data != null)
            {
                XmlElement ext = H.Desc(data.DocumentElement, "dataModelExt");
                if (ext != null) drawing = RelTarget(ctx.Part, ext.GetAttribute("relId"));
            }
            if (drawing == null) return false;
            XmlDocument dd = Xml(drawing);
            XmlElement tree = dd != null ? H.Ch(dd.DocumentElement, "spTree") : null;
            if (tree == null) return false;
            Xf xf = new Xf { Ox = b.X * Emu, Oy = b.Y * Emu, Kx = 1, Ky = 1 };
            Tree(tree, sb, ctx.With(drawing), xf, null, lv, false);
            return true;
        }

        // ---------- 차트 (저장된 값으로 막대·꺾은선·원형) ----------
        class Series { public string Name = ""; public List<double> Vals = new List<double>(); public Color Color; public List<Color> PointColors = new List<Color>(); }

        static List<string> Cache(XmlElement holder)
        {
            List<string> l = new List<string>();
            if (holder == null) return l;
            XmlElement cache = H.Desc(holder, "strCache") ?? H.Desc(holder, "numCache") ?? H.Desc(holder, "lvl");
            if (cache == null) return l;
            int cnt = (int)H.D(H.Ch(cache, "ptCount"), "val", 0);
            foreach (XmlElement pt in H.All(cache, "pt"))
            {
                int idx = (int)H.D(pt, "idx", l.Count);
                while (l.Count < idx) l.Add("");
                XmlElement v = H.Ch(pt, "v");
                if (l.Count == idx) l.Add(v != null ? v.InnerText : "");
            }
            while (l.Count < cnt) l.Add("");
            return l;
        }

        bool Chart(XmlDocument cd, Box b, StringBuilder sb, Ctx ctx)
        {
            XmlElement chart = H.Ch(cd.DocumentElement, "chart");
            XmlElement plot = H.Ch(chart, "plotArea");
            if (plot == null) return false;
            XmlElement type = null;
            foreach (XmlElement c in H.All(plot, null))
                if (c.LocalName.EndsWith("Chart")) { type = c; break; }
            if (type == null) return false;
            string kind = type.LocalName;
            bool pie = kind == "pieChart" || kind == "doughnutChart" || kind == "pie3DChart";
            bool bar = kind == "barChart" || kind == "bar3DChart";
            bool line = kind == "lineChart" || kind == "line3DChart" || kind == "areaChart" || kind == "scatterChart" || kind == "radarChart";
            if (!pie && !bar && !line) return false;
            bool horiz = H.A(H.Ch(type, "barDir"), "val") == "bar";
            string grouping = H.A(H.Ch(type, "grouping"), "val");
            bool stacked = grouping == "stacked" || grouping == "percentStacked";
            List<Series> ser = new List<Series>();
            List<string> cats = null;
            string[] acc = { "accent1", "accent2", "accent3", "accent4", "accent5", "accent6" };
            foreach (XmlElement se in H.All(type, "ser"))
            {
                Series x = new Series();
                List<string> nm = Cache(H.Ch(se, "tx"));
                x.Name = nm.Count > 0 ? nm[0] : H.Ch(H.Ch(se, "tx"), "v") != null ? H.Ch(H.Ch(se, "tx"), "v").InnerText : "계열 " + (ser.Count + 1);
                foreach (string v in Cache(H.Ch(se, "val") ?? H.Ch(se, "yVal")))
                {
                    double d;
                    x.Vals.Add(double.TryParse(v, NumberStyles.Float, CultureInfo.InvariantCulture, out d) ? d : 0);
                }
                if (cats == null) cats = Cache(H.Ch(se, "cat") ?? H.Ch(se, "xVal"));
                Fill f = FillOf(H.Ch(se, "spPr"), ctx, null, null);
                Line sl = LineOf(H.Ch(se, "spPr"), null, ctx);
                x.Color = f != null && f.Kind == 1 ? f.Color : (line && H.Ch(H.Ch(se, "spPr"), "ln") != null && sl.On ? sl.Color : MapColor(acc[ser.Count % 6], ctx));
                int n = Math.Max(x.Vals.Count, 1);
                for (int i = 0; i < n; i++) x.PointColors.Add(MapColor(acc[i % 6], ctx));
                foreach (XmlElement dp in H.All(se, "dPt"))
                {
                    int i = (int)H.D(H.Ch(dp, "idx"), "val", -1);
                    Fill pf = FillOf(H.Ch(dp, "spPr"), ctx, null, null);
                    if (i >= 0 && i < x.PointColors.Count && pf != null && pf.Kind == 1) x.PointColors[i] = pf.Color;
                }
                ser.Add(x);
            }
            if (ser.Count == 0) return false;
            if (cats == null || cats.Count == 0) { cats = new List<string>(); for (int i = 0; i < ser[0].Vals.Count; i++) cats.Add((i + 1).ToString()); }
            string title = "";
            XmlElement te = H.Ch(chart, "title");
            if (te != null) foreach (XmlNode t in te.GetElementsByTagName("*")) if (t.LocalName == "t") title += t.InnerText;
            if (title.Length == 0 && te != null && ser.Count == 1) title = ser[0].Name;
            double W = b.W, Hh = b.H, fs = Math.Max(9, Math.Min(16, Math.Min(W, Hh) / 28));
            StringBuilder o = new StringBuilder();
            o.Append("<svg width=\"").Append(H.N(W)).Append("\" height=\"").Append(H.N(Hh)).Append("\" style=\"font-family:'Malgun Gothic',sans-serif\">");
            double top = 6;
            if (title.Length > 0) { o.Append(SvgText(W / 2, top + fs * 1.3, title, fs * 1.3, "middle", "#333", true)); top += fs * 2.2; }
            bool legend = H.Ch(chart, "legend") != null;
            List<KeyValuePair<string, Color>> leg = new List<KeyValuePair<string, Color>>();
            if (pie) for (int i = 0; i < cats.Count; i++) leg.Add(new KeyValuePair<string, Color>(cats[i], i < ser[0].PointColors.Count ? ser[0].PointColors[i] : Color.Gray));
            else foreach (Series x in ser) leg.Add(new KeyValuePair<string, Color>(x.Name, x.Color));
            double bottom = Hh - 6 - (legend ? fs * 2 : 0);
            if (legend)
            {
                double lw = 0; foreach (KeyValuePair<string, Color> l in leg) lw += fs * 1.6 + l.Key.Length * fs * 0.75 + fs;
                double lx = Math.Max(4, (W - lw) / 2), ly = Hh - 6 - fs * 0.6;
                foreach (KeyValuePair<string, Color> l in leg)
                {
                    o.Append("<rect x=\"").Append(H.N(lx)).Append("\" y=\"").Append(H.N(ly - fs * 0.8)).Append("\" width=\"").Append(H.N(fs * 0.8)).Append("\" height=\"").Append(H.N(fs * 0.8)).Append("\" ").Append(SvgColor(l.Value, "fill")).Append("/>");
                    o.Append(SvgText(lx + fs * 1.1, ly, l.Key, fs, "start", "#444", false));
                    lx += fs * 1.6 + l.Key.Length * fs * 0.75 + fs;
                }
            }
            if (pie)
            {
                double total = 0; foreach (double v in ser[0].Vals) total += Math.Max(0, v);
                double cx = W / 2, cy = (top + bottom) / 2, r = Math.Max(10, Math.Min(W, bottom - top) / 2 - 6), ang = -Math.PI / 2;
                bool donut = kind == "doughnutChart";
                for (int i = 0; i < ser[0].Vals.Count && total > 0; i++)
                {
                    double sw = Math.Max(0, ser[0].Vals[i]) / total * 2 * Math.PI;
                    if (sw <= 0) continue;
                    double x1 = cx + r * Math.Cos(ang), y1 = cy + r * Math.Sin(ang), x2 = cx + r * Math.Cos(ang + sw), y2 = cy + r * Math.Sin(ang + sw);
                    string d = sw >= 2 * Math.PI - 1e-6
                        ? "M" + H.N(cx - r) + "," + H.N(cy) + "A" + H.N(r) + "," + H.N(r) + " 0 1,1 " + H.N(cx + r) + "," + H.N(cy) + "A" + H.N(r) + "," + H.N(r) + " 0 1,1 " + H.N(cx - r) + "," + H.N(cy) + "Z"
                        : "M" + H.N(cx) + "," + H.N(cy) + "L" + H.N(x1) + "," + H.N(y1) + "A" + H.N(r) + "," + H.N(r) + " 0 " + (sw > Math.PI ? 1 : 0) + ",1 " + H.N(x2) + "," + H.N(y2) + "Z";
                    o.Append("<path d=\"").Append(d).Append("\" ").Append(SvgColor(ser[0].PointColors[Math.Min(i, ser[0].PointColors.Count - 1)], "fill")).Append(" stroke=\"#fff\" stroke-width=\"1.5\"/>");
                    ang += sw;
                }
                if (donut) o.Append("<circle cx=\"").Append(H.N(cx)).Append("\" cy=\"").Append(H.N(cy)).Append("\" r=\"").Append(H.N(r * 0.5)).Append("\" fill=\"#fff\"/>");
                o.Append("</svg>");
                sb.Append("<div class=\"s\" style=\"").Append(BoxCss(b)).Append("\">").Append(o).Append("</div>");
                return true;
            }
            // 값 범위
            int nc = cats.Count;
            double min = 0, max = 0;
            for (int i = 0; i < nc; i++)
            {
                double pos = 0, neg = 0;
                foreach (Series x in ser)
                {
                    double v = i < x.Vals.Count ? x.Vals[i] : 0;
                    if (stacked) { if (v >= 0) pos += v; else neg += v; }
                    else { max = Math.Max(max, v); min = Math.Min(min, v); }
                }
                if (stacked) { max = Math.Max(max, pos); min = Math.Min(min, neg); }
            }
            if (grouping == "percentStacked") { max = 100; min = 0; }
            if (max <= min) max = min + 1;
            double step = Nice((max - min) / 5);
            max = Math.Ceiling(max / step) * step; min = Math.Floor(min / step) * step;
            double left = fs * 3.2, right = W - 8, pTop = top + 4, pBot = bottom - fs * 1.8;
            if (horiz) { left = Math.Min(W * 0.35, fs * 0.7 * MaxLen(cats) + 10); pBot = bottom - fs * 1.6; }
            Func<double, double> vy = delegate (double v) { return horiz ? left + (v - min) / (max - min) * (right - left) : pBot - (v - min) / (max - min) * (pBot - pTop); };
            for (double v = min; v <= max + step / 2; v += step)
            {
                double p = vy(v);
                if (horiz) { o.Append("<line x1=\"").Append(H.N(p)).Append("\" y1=\"").Append(H.N(pTop)).Append("\" x2=\"").Append(H.N(p)).Append("\" y2=\"").Append(H.N(pBot)).Append("\" stroke=\"#d9d9d9\"/>"); o.Append(SvgText(p, pBot + fs * 1.2, Fmt(v), fs * 0.9, "middle", "#595959", false)); }
                else { o.Append("<line x1=\"").Append(H.N(left)).Append("\" y1=\"").Append(H.N(p)).Append("\" x2=\"").Append(H.N(right)).Append("\" y2=\"").Append(H.N(p)).Append("\" stroke=\"#d9d9d9\"/>"); o.Append(SvgText(left - 4, p + fs * 0.35, Fmt(v), fs * 0.9, "end", "#595959", false)); }
            }
            double band = ((horiz ? pBot - pTop : right - left)) / Math.Max(1, nc);
            for (int i = 0; i < nc; i++)
            {
                double c0 = (horiz ? pTop : left) + band * i;
                string cl = cats[i];
                if (horiz) o.Append(SvgText(left - 4, c0 + band / 2 + fs * 0.35, cl, fs * 0.9, "end", "#595959", false));
                else o.Append(SvgText(c0 + band / 2, pBot + fs * 1.3, cl, fs * 0.9, "middle", "#595959", false));
                if (bar)
                {
                    double gap = band * 0.25, inner = band - gap * 2, bw = stacked ? inner : inner / ser.Count;
                    double pos = 0, neg = 0, sum = 0;
                    foreach (Series x in ser) sum += Math.Abs(i < x.Vals.Count ? x.Vals[i] : 0);
                    for (int k = 0; k < ser.Count; k++)
                    {
                        double v = i < ser[k].Vals.Count ? ser[k].Vals[i] : 0;
                        if (grouping == "percentStacked" && sum > 0) v = v / sum * 100;
                        double a, z;
                        if (stacked) { if (v >= 0) { a = pos; pos += v; z = pos; } else { a = neg; neg += v; z = neg; } }
                        else { a = 0; z = v; }
                        double p1 = vy(Math.Min(a, z)), p2 = vy(Math.Max(a, z));
                        double o1 = c0 + gap + (stacked ? 0 : bw * k);
                        if (horiz) o.Append("<rect x=\"").Append(H.N(p1)).Append("\" y=\"").Append(H.N(o1)).Append("\" width=\"").Append(H.N(Math.Max(0, p2 - p1))).Append("\" height=\"").Append(H.N(bw)).Append("\" ").Append(SvgColor(ser[k].Color, "fill")).Append("/>");
                        else o.Append("<rect x=\"").Append(H.N(o1)).Append("\" y=\"").Append(H.N(p2)).Append("\" width=\"").Append(H.N(bw)).Append("\" height=\"").Append(H.N(Math.Max(0, p1 - p2))).Append("\" ").Append(SvgColor(ser[k].Color, "fill")).Append("/>");
                    }
                }
            }
            if (line)
            {
                foreach (Series x in ser)
                {
                    StringBuilder d = new StringBuilder();
                    for (int i = 0; i < nc && i < x.Vals.Count; i++)
                        d.Append(i == 0 ? "M" : "L").Append(H.N(left + band * i + band / 2)).Append(',').Append(H.N(vy(x.Vals[i])));
                    o.Append("<path d=\"").Append(d).Append("\" fill=\"none\" ").Append(SvgColor(x.Color, "stroke")).Append(" stroke-width=\"").Append(H.N(Math.Max(1.5, fs / 5))).Append("\"/>");
                }
            }
            o.Append("<line x1=\"").Append(H.N(left)).Append("\" y1=\"").Append(H.N(pBot)).Append("\" x2=\"").Append(H.N(right)).Append("\" y2=\"").Append(H.N(pBot)).Append("\" stroke=\"#a6a6a6\"/>");
            o.Append("</svg>");
            sb.Append("<div class=\"s\" style=\"").Append(BoxCss(b)).Append("\">").Append(o).Append("</div>");
            return true;
        }

        static int MaxLen(List<string> l) { int m = 0; foreach (string s in l) m = Math.Max(m, s.Length); return m; }

        static double Nice(double raw)
        {
            if (raw <= 0) return 1;
            double e = Math.Pow(10, Math.Floor(Math.Log10(raw))), f = raw / e;
            return (f <= 1 ? 1 : f <= 2 ? 2 : f <= 5 ? 5 : 10) * e;
        }

        static string Fmt(double v) { return Math.Abs(v - Math.Round(v)) < 1e-9 ? Math.Round(v).ToString("#,0", CultureInfo.InvariantCulture) : v.ToString("#,0.##", CultureInfo.InvariantCulture); }

        static string SvgText(double x, double y, string t, double size, string anchor, string color, bool bold)
        {
            return "<text x=\"" + H.N(x) + "\" y=\"" + H.N(y) + "\" font-size=\"" + H.N(size) + "\" text-anchor=\"" + anchor + "\" fill=\"" + color + "\"" + (bold ? " font-weight=\"bold\"" : "") + ">" + H.Esc(t) + "</text>";
        }

        class CellStyle { public Fill Fill; public Line L, R, T, B; public bool? Bold; public Color? Color; }

        void Table(XmlElement tbl, Box b, StringBuilder sb, Ctx ctx)
        {
            XmlElement tp = H.Ch(tbl, "tblPr");
            bool firstRow = H.A(tp, "firstRow") == "1", lastRow = H.A(tp, "lastRow") == "1", firstCol = H.A(tp, "firstCol") == "1", lastCol = H.A(tp, "lastCol") == "1";
            bool bandRow = H.A(tp, "bandRow") == "1", bandCol = H.A(tp, "bandCol") == "1";
            XmlElement ts = null;
            XmlElement sid = H.Ch(tp, "tableStyleId");
            string styleId = sid != null ? sid.InnerText.Trim() : (tableStyles != null ? H.A(tableStyles.DocumentElement, "def") : "");
            if (styleId.Length > 0 && tableStyles != null)
                foreach (XmlElement s in H.All(tableStyles.DocumentElement, "tblStyle"))
                    if (s.GetAttribute("styleId") == styleId) { ts = s; break; }
            // 파일에 정의가 없는 기본 제공 스타일은 '보통 스타일 2'로 그림 (강조색은 아이디로)
            builtinAccent = null;
            if (ts == null && styleId.Length > 0)
            {
                string acc;
                if (!Medium2.TryGetValue(styleId.ToUpperInvariant(), out acc)) acc = "accent1";
                builtinAccent = acc;
            }
            List<double> cols = new List<double>();
            foreach (XmlElement gc in H.All(H.Ch(tbl, "tblGrid"), "gridCol")) cols.Add(H.D(gc, "w", 0) / Emu);
            List<XmlElement> rows = H.All(tbl, "tr");
            double tw = 0; foreach (double c in cols) tw += c;
            sb.Append("<table class=\"t\" style=\"left:").Append(H.N(b.X)).Append("px;top:").Append(H.N(b.Y)).Append("px;width:").Append(H.N(tw)).Append("px\"><colgroup>");
            foreach (double c in cols) sb.Append("<col style=\"width:").Append(H.N(c)).Append("px\">");
            sb.Append("</colgroup>");
            PStyle[] baseList = new PStyle[9];
            for (int i = 0; i < 9; i++) baseList[i] = new PStyle();
            MergeList(baseList, ReadList(defaultTextStyle, ctx));
            for (int ri = 0; ri < rows.Count; ri++)
            {
                XmlElement tr = rows[ri];
                sb.Append("<tr style=\"height:").Append(H.N(H.D(tr, "h", 0) / Emu)).Append("px\">");
                List<XmlElement> cells = H.All(tr, "tc");
                for (int ci = 0; ci < cells.Count; ci++)
                {
                    XmlElement tc = cells[ci];
                    if (tc.GetAttribute("hMerge") == "1" || tc.GetAttribute("vMerge") == "1") continue;
                    int cs = Math.Max(1, (int)H.D(tc, "gridSpan", 1)), rs = Math.Max(1, (int)H.D(tc, "rowSpan", 1));
                    // 표 스타일: 전체 → 줄무늬 → 첫/끝 열 → 끝 행 → 머리 행
                    CellStyle st = new CellStyle();
                    int bodyRow = ri - (firstRow ? 1 : 0);
                    ApplyPart(ts, "wholeTbl", st, ctx, ri == 0, ri + rs >= rows.Count, ci == 0, ci + cs >= cells.Count);
                    if (bandRow && !(firstRow && ri == 0) && !(lastRow && ri == rows.Count - 1)) ApplyPart(ts, bodyRow % 2 == 0 ? "band1H" : "band2H", st, ctx, false, false, false, false);
                    if (bandCol) ApplyPart(ts, (ci - (firstCol ? 1 : 0)) % 2 == 0 ? "band1V" : "band2V", st, ctx, false, false, false, false);
                    if (firstCol && ci == 0) ApplyPart(ts, "firstCol", st, ctx, false, false, true, false);
                    if (lastCol && ci + cs >= cells.Count) ApplyPart(ts, "lastCol", st, ctx, false, false, false, true);
                    if (lastRow && ri == rows.Count - 1) ApplyPart(ts, "lastRow", st, ctx, false, true, false, false);
                    if (firstRow && ri == 0) ApplyPart(ts, "firstRow", st, ctx, true, false, false, false);
                    XmlElement tcPr = H.Ch(tc, "tcPr");
                    Fill f = FillOf(tcPr, ctx, null, null);
                    if (f != null) st.Fill = f;
                    foreach (string side in new string[] { "lnL", "lnR", "lnT", "lnB" })
                    {
                        XmlElement ln = H.Ch(tcPr, side);
                        if (ln == null) continue;
                        XmlElement wrap = ln.OwnerDocument.CreateElement("x");
                        XmlElement lnc = (XmlElement)ln.CloneNode(true);
                        XmlElement renamed = ln.OwnerDocument.CreateElement("ln");
                        foreach (XmlAttribute a in lnc.Attributes) renamed.SetAttribute(a.Name, a.Value);
                        while (lnc.FirstChild != null) renamed.AppendChild(lnc.FirstChild);
                        wrap.AppendChild(renamed);
                        Line l = LineOf(wrap, null, ctx);
                        if (!renamed.HasAttribute("w")) l.Width = 1;
                        if (side == "lnL") st.L = l; else if (side == "lnR") st.R = l; else if (side == "lnT") st.T = l; else st.B = l;
                    }
                    StringBuilder css = new StringBuilder();
                    if (st.Fill != null && st.Fill.Kind == 1) css.Append("background:").Append(H.Css(st.Fill.Color)).Append(';');
                    else if (st.Fill != null && st.Fill.Kind == 2) css.Append("background:").Append(H.Css(st.Fill.Stops[0].Value)).Append(';');
                    Border(css, "left", st.L); Border(css, "right", st.R); Border(css, "top", st.T); Border(css, "bottom", st.B);
                    string anchor = H.A(tcPr, "anchor");
                    css.Append("vertical-align:").Append(anchor == "ctr" ? "middle" : anchor == "b" ? "bottom" : "top").Append(';');
                    css.Append("padding:").Append(H.N(H.D(tcPr, "marT", 45720) / Emu)).Append("px ").Append(H.N(H.D(tcPr, "marR", 91440) / Emu)).Append("px ")
                       .Append(H.N(H.D(tcPr, "marB", 45720) / Emu)).Append("px ").Append(H.N(H.D(tcPr, "marL", 91440) / Emu)).Append("px");
                    sb.Append("<td").Append(cs > 1 ? " colspan=\"" + cs + "\"" : "").Append(rs > 1 ? " rowspan=\"" + rs + "\"" : "").Append(" style=\"").Append(css).Append("\">");
                    XmlElement tx = H.Ch(tc, "txBody");
                    if (tx != null)
                    {
                        PStyle[] lst = new PStyle[9];
                        for (int i = 0; i < 9; i++) { lst[i] = baseList[i].Copy(); if (st.Bold != null) lst[i].Def.B = st.Bold; if (st.Color != null) lst[i].Def.Clr = st.Color; }
                        MergeList(lst, ReadList(H.Ch(tx, "lstStyle"), ctx));
                        BStyle bs = new BStyle();
                        string ps = Paragraphs(tx, lst, bs, ctx, null, 0);
                        if (ps != null) sb.Append(ps);
                    }
                    sb.Append("</td>");
                }
                sb.Append("</tr>");
            }
            sb.Append("</table>");
        }

        static void Border(StringBuilder css, string side, Line l)
        {
            if (l == null) return;
            if (!l.On) { css.Append("border-").Append(side).Append(":none;"); return; }
            css.Append("border-").Append(side).Append(':').Append(H.N(Math.Max(0.75, l.Width))).Append("px solid ").Append(H.Css(l.Color)).Append(';');
        }

        string builtinAccent;

        static readonly Dictionary<string, string> Medium2 = new Dictionary<string, string>
        {
            { "{5C22544A-7EE6-4342-B048-85BDC9FD1C3A}", "accent1" }, { "{21E4AEA4-8DFA-4A89-87EB-49C32662AFE8}", "accent2" },
            { "{F5AB1C69-6EDB-4FF4-983F-18BD219EF322}", "accent3" }, { "{00A15C55-8517-42AA-B614-E9B94910E393}", "accent4" },
            { "{7DF18680-E054-41AD-8BC1-D1AEF772440D}", "accent5" }, { "{93296810-A885-4BE3-A3E7-6D5BEEA58F35}", "accent6" },
            { "{073A0DAA-6AF3-43AB-8588-CEC1D06C72B9}", "dk1" }
        };

        // 보통 스타일 2: 전체 강조색 20%, 줄무늬 40%, 머리 행 강조색·흰 굵은 글자, 칸 사이 흰 선
        void Builtin(string name, CellStyle st, Ctx ctx, bool top, bool bottom)
        {
            Color acc = MapColor(builtinAccent, ctx), lt1 = MapColor("bg1", ctx), dk1 = MapColor("tx1", ctx);
            Line white = new Line(); white.On = true; white.Color = lt1; white.Width = 1.33;
            Func<double, Color> tint = delegate (double t) { return Color.FromArgb((int)(acc.R * t + 255 * (1 - t)), (int)(acc.G * t + 255 * (1 - t)), (int)(acc.B * t + 255 * (1 - t))); };
            switch (name)
            {
                case "wholeTbl":
                    st.Fill = new Fill { Kind = 1, Color = tint(0.2) }; st.Color = dk1;
                    st.L = st.R = st.T = st.B = white;
                    break;
                case "band1H": case "band1V": st.Fill = new Fill { Kind = 1, Color = tint(0.4) }; break;
                case "firstRow": case "lastRow": case "firstCol": case "lastCol":
                    st.Fill = new Fill { Kind = 1, Color = acc }; st.Color = lt1; st.Bold = true;
                    if (name == "firstRow") { Line thick = new Line { On = true, Color = lt1, Width = 4 }; st.B = thick; }
                    if (name == "lastRow") { Line thick = new Line { On = true, Color = lt1, Width = 4 }; st.T = thick; }
                    break;
            }
        }

        void ApplyPart(XmlElement ts, string name, CellStyle st, Ctx ctx, bool top, bool bottom, bool left, bool right)
        {
            if (ts == null && builtinAccent != null) { Builtin(name, st, ctx, top, bottom); return; }
            if (ts == null)
            {
                if (name == "wholeTbl")
                {
                    Line l = new Line(); l.On = true; l.Color = Color.FromArgb(160, 160, 160); l.Width = 1;
                    st.L = st.R = st.T = st.B = l;
                }
                return;
            }
            XmlElement part = H.Ch(ts, name);
            if (part == null) return;
            XmlElement tx = H.Ch(part, "tcTxStyle");
            if (tx != null)
            {
                if (tx.HasAttribute("b")) st.Bold = tx.GetAttribute("b") == "on";
                Color? c = ColorIn(tx, ctx, null);
                if (c == null) c = ColorIn(H.Ch(tx, "fontRef"), ctx, null);
                if (c != null) st.Color = c;
            }
            XmlElement tcs = H.Ch(part, "tcStyle");
            XmlElement fill = H.Ch(tcs, "fill");
            if (fill != null) { Fill f = FillOf(fill, ctx, null, null); if (f != null) st.Fill = f; }
            XmlElement fr = H.Ch(tcs, "fillRef");
            if (fr != null) { XmlElement w = fr.OwnerDocument.CreateElement("x"); w.AppendChild(fr.CloneNode(true)); Fill f = StyleFill(w, ctx); if (f != null) st.Fill = f; }
            XmlElement bdr = H.Ch(tcs, "tcBdr");
            if (bdr != null)
            {
                Line l;
                if ((l = BdrLine(bdr, left ? "left" : "insideV", ctx)) != null) st.L = l;
                if ((l = BdrLine(bdr, right ? "right" : "insideV", ctx)) != null) st.R = l;
                if ((l = BdrLine(bdr, top ? "top" : "insideH", ctx)) != null) st.T = l;
                if ((l = BdrLine(bdr, bottom ? "bottom" : "insideH", ctx)) != null) st.B = l;
                if (name != "wholeTbl")
                {
                    if (left && (l = BdrLine(bdr, "left", ctx)) != null) st.L = l;
                    if (top && (l = BdrLine(bdr, "top", ctx)) != null) st.T = l;
                    if (bottom && (l = BdrLine(bdr, "bottom", ctx)) != null) st.B = l;
                    if (right && (l = BdrLine(bdr, "right", ctx)) != null) st.R = l;
                }
            }
        }

        Line BdrLine(XmlElement bdr, string side, Ctx ctx)
        {
            XmlElement s = H.Ch(bdr, side);
            if (s == null) return null;
            XmlElement ln = H.Ch(s, "ln");
            if (ln != null)
            {
                XmlElement w = ln.OwnerDocument.CreateElement("x");
                w.AppendChild(ln.CloneNode(true));
                Line l = LineOf(w, null, ctx);
                if (!ln.HasAttribute("w")) l.Width = 1;
                return l;
            }
            XmlElement lr = H.Ch(s, "lnRef");
            if (lr != null)
            {
                XmlElement w = lr.OwnerDocument.CreateElement("x");
                w.AppendChild(lr.CloneNode(true));
                return LineOf(null, w, ctx);
            }
            return null;
        }
    }
}
