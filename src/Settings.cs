using System;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Text;
using System.Xml;

namespace QuadPane
{
    class TabState
    {
        public string Path;
        public bool Preview = true;
        public double PreviewRatio = 0.42;
        public int SortCol;
        public bool SortAsc = true;
        public int ViewMode = AppSettings.DefaultView;   // 0 자세히, 1 큰 아이콘, 2 목록, 3 미리 보기 그림
        public int[] ColWidths;
        public bool Tree;
        public int TreeWidth = 220;   // 96 DPI 기준 픽셀

        public TabState Clone()
        {
            TabState t = (TabState)MemberwiseClone();
            if (ColWidths != null) t.ColWidths = (int[])ColWidths.Clone();
            return t;
        }
    }

    class PaneState
    {
        public List<TabState> Tabs = new List<TabState>();
        public int Active;
    }

    // 작업 공간: 창 배치·분할 비율·창마다 탭 구성을 이름 붙여 저장
    class Workspace
    {
        public string Name;
        public int Layout = 5;
        public List<double> Ratios = new List<double>();
        public PaneState[] Panes = new PaneState[4];
        public int ActivePane;
    }

    // 연결 앱 (PDF 듀얼뷰어 · HWP&DOC 변환기 · 메일 경과 정리기 등)
    class ExternalApp
    {
        public string Key = "", Name = "", Target = "", Args = "{files}", Exts = "", Web = "";
        public bool PerFile;
        public ExternalApp Clone() { return (ExternalApp)MemberwiseClone(); }
    }

    class Favorite
    {
        public string Name, Path;
        public Favorite(string name, string path) { Name = name; Path = path; }
    }

    // 설정 저장 (%APPDATA%\QuadPane\settings.xml, exe 옆 portable.txt가 있으면 exe 옆 QuadPaneData)
    static class AppSettings
    {
        public static int Layout = 5;
        public static Dictionary<int, List<double>> Ratios = new Dictionary<int, List<double>>();
        public static Rectangle Bounds = Rectangle.Empty;
        public static bool Maximized;
        public static bool ShowHidden, ShowSystem;
        public static bool UseHandlers = true, RestoreTabs = true, NewTabSame = true, LinkSplitters = true;
        public static int PreviewDelay = 250;
        // PDF 미리보기: 0 자동(PowerToys처럼 쪽수 제한 있는 처리기거나 처리기가 없으면 QuadPane이 직접), 1 항상 직접, 2 항상 윈도우 처리기
        public static int PdfPreview = 0;
        public static int DefaultView = 2;   // 새 탭 보기 방식 (기본: 목록)
        public static HashSet<string> OwnPreview = new HashSet<string>(StringComparer.OrdinalIgnoreCase);   // 윈도우 처리기 대신 직접 그릴 확장자
        // 새 버전이 나오면 자동으로 받아 바꾸기 (1.4)
        public static bool AutoUpdate = true;

        // 탭 모양·글자 크기 (1.3)
        public static bool TabFitText;                 // 탭 폭을 이름 길이에 맞춤
        public static int TabMaxWidth = 210, TabMinWidth = 96;
        public static float MenuFontSize = 9f, TabFontSize = 9f, ListFontSize = 9f;
        // 폴더 색 → 탭 색
        public static bool TabColor = true, TabColorInherit = true;
        public const int TabWidthMin = 40, TabWidthMax = 480;

        public static void ClampLook()
        {
            TabMaxWidth = Math.Max(TabWidthMin + 20, Math.Min(TabWidthMax, TabMaxWidth));
            TabMinWidth = Math.Max(TabWidthMin, Math.Min(TabMaxWidth, TabMinWidth));
            MenuFontSize = FontSize(MenuFontSize); TabFontSize = FontSize(TabFontSize); ListFontSize = FontSize(ListFontSize);
        }

        static float FontSize(float v) { return float.IsNaN(v) ? 9f : (float)Math.Round(Math.Max(7f, Math.Min(20f, v)) * 2) / 2f; }

        public static int ActivePane;
        public static PaneState[] Panes = new PaneState[4];
        public static List<Favorite> Favorites = new List<Favorite>();
        public static List<string> History = new List<string>();
        public static List<string> CaseRoots = new List<string>();
        public static int CaseDepth = 3;
        public static List<Workspace> Workspaces = new List<Workspace>();
        public static List<ExternalApp> Apps = new List<ExternalApp>();
        public static bool AppsLoaded;
        public static string DataDir;
        static string file;

        static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

        public static void Init()
        {
            string exeDir = System.IO.Path.GetDirectoryName(System.Windows.Forms.Application.ExecutablePath);
            if (File.Exists(System.IO.Path.Combine(exeDir, "portable.txt"))) DataDir = System.IO.Path.Combine(exeDir, "QuadPaneData");
            else DataDir = System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "QuadPane");
            try { Directory.CreateDirectory(DataDir); } catch { }
            file = System.IO.Path.Combine(DataDir, "settings.xml");
        }

        public static void AddHistory(string p)
        {
            if (string.IsNullOrEmpty(p) || p == FolderView.PC) return;
            History.RemoveAll(delegate (string h) { return string.Equals(h, p, StringComparison.OrdinalIgnoreCase); });
            History.Insert(0, p);
            if (History.Count > 20) History.RemoveRange(20, History.Count - 20);
        }

        public static List<double> GetRatios(int layout, int count)
        {
            List<double> l;
            if (!Ratios.TryGetValue(layout, out l)) { l = new List<double>(); Ratios[layout] = l; }
            while (l.Count < count) l.Add(0.5);
            return l;
        }

        public static void Load()
        {
            Init();
            for (int i = 0; i < 4; i++) Panes[i] = new PaneState();
            if (!File.Exists(file)) { Defaults(); return; }
            try
            {
                XmlDocument d = new XmlDocument();
                d.Load(file);
                XmlElement r = d.DocumentElement;
                Layout = Int(r, "layout", 5);
                ShowHidden = Bool(r, "showHidden", false);
                ShowSystem = Bool(r, "showSystem", false);
                UseHandlers = Bool(r, "useHandlers", true);
                RestoreTabs = Bool(r, "restoreTabs", true);
                AutoUpdate = Bool(r, "autoUpdate", true);
                NewTabSame = Bool(r, "newTabSame", true);
                LinkSplitters = Bool(r, "linkSplitters", true);
                PreviewDelay = Math.Max(50, Math.Min(3000, Int(r, "previewDelay", 250)));
                PdfPreview = Math.Max(0, Math.Min(2, Int(r, "pdfPreview", 0)));
                DefaultView = Math.Max(0, Math.Min(3, Int(r, "defaultView", 2)));
                // 1.2.0 전에 저장된 탭은 '자세히'가 기본이었으므로 한 번만 새 기본(목록)으로 바꿈
                migrateView = OlderThan(r.GetAttribute("version"), 1, 2);
                OwnPreview.Clear();
                foreach (string x in r.GetAttribute("ownPreview").Split(new char[] { ',', ' ' }, StringSplitOptions.RemoveEmptyEntries)) OwnPreview.Add(x.StartsWith(".") ? x : "." + x);
                TabFitText = Bool(r, "tabFit", false);
                TabMaxWidth = Int(r, "tabMaxWidth", 210);
                TabMinWidth = Int(r, "tabMinWidth", 96);
                MenuFontSize = Float(r, "menuFont", 9f);
                TabFontSize = Float(r, "tabFont", 9f);
                ListFontSize = Float(r, "listFont", 9f);
                TabColor = Bool(r, "tabColor", true);
                TabColorInherit = Bool(r, "tabColorInherit", true);
                ClampLook();
                FolderColors.Map.Clear();
                foreach (XmlElement fc in r.SelectNodes("folderColor"))
                {
                    Color c = FolderColors.Parse(fc.GetAttribute("color"));
                    string fp = FolderColors.Norm(fc.GetAttribute("path"));
                    if (!c.IsEmpty && fp != null) FolderColors.Map[fp] = c;
                }
                ActivePane = Int(r, "activePane", 0);
                Maximized = Bool(r, "maximized", false);
                string b = r.GetAttribute("bounds");
                if (!string.IsNullOrEmpty(b))
                {
                    string[] p = b.Split(',');
                    if (p.Length == 4) Bounds = new Rectangle(int.Parse(p[0], Inv), int.Parse(p[1], Inv), int.Parse(p[2], Inv), int.Parse(p[3], Inv));
                }
                foreach (XmlElement e in r.SelectNodes("ratios"))
                    Ratios[Int(e, "layout", 0)] = ParseRatios(e.GetAttribute("values"));
                PaneState[] ps0 = ReadPanes(r);
                for (int i = 0; i < 4; i++) Panes[i] = ps0[i];
                Favorites.Clear();
                foreach (XmlElement fe in r.SelectNodes("favorite"))
                    Favorites.Add(new Favorite(fe.GetAttribute("name"), fe.GetAttribute("path")));
                History.Clear();
                foreach (XmlElement he in r.SelectNodes("history")) History.Add(he.GetAttribute("path"));
                CaseRoots.Clear();
                foreach (XmlElement ce in r.SelectNodes("caseRoot")) { string cp = ce.GetAttribute("path"); if (cp.Length > 0) CaseRoots.Add(cp); }
                CaseDepth = Math.Max(1, Math.Min(6, Int(r, "caseDepth", 3)));
                Workspaces.Clear();
                foreach (XmlElement we in r.SelectNodes("workspace"))
                {
                    Workspace w = new Workspace();
                    w.Name = we.GetAttribute("name");
                    w.Layout = Math.Max(0, Math.Min(5, Int(we, "layout", 5)));
                    w.ActivePane = Int(we, "activePane", 0);
                    w.Ratios = ParseRatios(we.GetAttribute("ratios"));
                    w.Panes = ReadPanes(we);
                    Workspaces.Add(w);
                }
                Apps.Clear();
                foreach (XmlElement ae in r.SelectNodes("app"))
                {
                    ExternalApp a = new ExternalApp();
                    a.Key = ae.GetAttribute("key"); a.Name = ae.GetAttribute("name"); a.Target = ae.GetAttribute("target");
                    a.Args = ae.HasAttribute("args") ? ae.GetAttribute("args") : "{files}";
                    a.Exts = ae.GetAttribute("exts"); a.Web = ae.GetAttribute("web"); a.PerFile = Bool(ae, "perFile", false);
                    Apps.Add(a);
                }
                AppsLoaded = r.SelectNodes("app").Count > 0 || Bool(r, "appsSet", false);
                if (!RestoreTabs) for (int i = 0; i < 4; i++) Panes[i] = new PaneState();
            }
            catch (Exception ex)
            {
                Program.Log(ex);
                try { File.Copy(file, file + ".bad", true); } catch { }
                Defaults();
            }
        }

        static bool migrateView;

        static bool OlderThan(string ver, int major, int minor)
        {
            if (string.IsNullOrEmpty(ver)) return true;
            string[] p = ver.Split('.');
            int a, b = 0;
            if (!int.TryParse(p[0], out a)) return true;
            if (p.Length > 1) int.TryParse(p[1], out b);
            return a < major || (a == major && b < minor);
        }

        static void Defaults()
        {
            Layout = 5;
            string[] start = {
                FolderView.PC,
                Shell.Downloads,
                Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments),
                Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory)
            };
            for (int i = 0; i < 4; i++)
            {
                Panes[i] = new PaneState();
                TabState t = new TabState();
                t.Path = string.IsNullOrEmpty(start[i]) ? FolderView.PC : start[i];
                Panes[i].Tabs.Add(t);
            }
        }

        public static void Save()
        {
            try
            {
                XmlWriterSettings ws = new XmlWriterSettings();
                ws.Indent = true;
                ws.Encoding = new UTF8Encoding(false);
                string tmp = file + ".tmp";
                using (XmlWriter w = XmlWriter.Create(tmp, ws))
                {
                    w.WriteStartElement("quadpane");
                    w.WriteAttributeString("version", Program.Version);
                    w.WriteAttributeString("layout", Layout.ToString(Inv));
                    w.WriteAttributeString("showHidden", ShowHidden ? "1" : "0");
                    w.WriteAttributeString("showSystem", ShowSystem ? "1" : "0");
                    w.WriteAttributeString("useHandlers", UseHandlers ? "1" : "0");
                    w.WriteAttributeString("restoreTabs", RestoreTabs ? "1" : "0");
                    w.WriteAttributeString("autoUpdate", AutoUpdate ? "1" : "0");
                    w.WriteAttributeString("newTabSame", NewTabSame ? "1" : "0");
                    w.WriteAttributeString("linkSplitters", LinkSplitters ? "1" : "0");
                    w.WriteAttributeString("previewDelay", PreviewDelay.ToString(Inv));
                    w.WriteAttributeString("pdfPreview", PdfPreview.ToString(Inv));
                    w.WriteAttributeString("defaultView", DefaultView.ToString(Inv));
                    List<string> own = new List<string>(OwnPreview);
                    own.Sort(StringComparer.OrdinalIgnoreCase);
                    w.WriteAttributeString("ownPreview", string.Join(",", own.ToArray()));
                    w.WriteAttributeString("tabFit", TabFitText ? "1" : "0");
                    w.WriteAttributeString("tabMaxWidth", TabMaxWidth.ToString(Inv));
                    w.WriteAttributeString("tabMinWidth", TabMinWidth.ToString(Inv));
                    w.WriteAttributeString("menuFont", MenuFontSize.ToString("0.#", Inv));
                    w.WriteAttributeString("tabFont", TabFontSize.ToString("0.#", Inv));
                    w.WriteAttributeString("listFont", ListFontSize.ToString("0.#", Inv));
                    w.WriteAttributeString("tabColor", TabColor ? "1" : "0");
                    w.WriteAttributeString("tabColorInherit", TabColorInherit ? "1" : "0");
                    w.WriteAttributeString("activePane", ActivePane.ToString(Inv));
                    w.WriteAttributeString("maximized", Maximized ? "1" : "0");
                    w.WriteAttributeString("caseDepth", CaseDepth.ToString(Inv));
                    w.WriteAttributeString("appsSet", AppsLoaded ? "1" : "0");
                    if (Bounds != Rectangle.Empty)
                        w.WriteAttributeString("bounds", string.Format(Inv, "{0},{1},{2},{3}", Bounds.X, Bounds.Y, Bounds.Width, Bounds.Height));
                    foreach (KeyValuePair<int, List<double>> kv in Ratios)
                    {
                        w.WriteStartElement("ratios");
                        w.WriteAttributeString("layout", kv.Key.ToString(Inv));
                        w.WriteAttributeString("values", JoinRatios(kv.Value));
                        w.WriteEndElement();
                    }
                    WritePanes(w, Panes);
                    foreach (Favorite f in Favorites)
                    {
                        w.WriteStartElement("favorite");
                        w.WriteAttributeString("name", f.Name ?? "");
                        w.WriteAttributeString("path", f.Path ?? "");
                        w.WriteEndElement();
                    }
                    foreach (string h in History)
                    {
                        w.WriteStartElement("history");
                        w.WriteAttributeString("path", h);
                        w.WriteEndElement();
                    }
                    foreach (string c in CaseRoots)
                    {
                        w.WriteStartElement("caseRoot");
                        w.WriteAttributeString("path", c);
                        w.WriteEndElement();
                    }
                    List<string> colored = new List<string>(FolderColors.Map.Keys);
                    colored.Sort(StringComparer.OrdinalIgnoreCase);
                    foreach (string cp in colored)
                    {
                        w.WriteStartElement("folderColor");
                        w.WriteAttributeString("path", cp);
                        w.WriteAttributeString("color", FolderColors.Hex(FolderColors.Map[cp]));
                        w.WriteEndElement();
                    }
                    foreach (Workspace ws0 in Workspaces)
                    {
                        w.WriteStartElement("workspace");
                        w.WriteAttributeString("name", ws0.Name ?? "");
                        w.WriteAttributeString("layout", ws0.Layout.ToString(Inv));
                        w.WriteAttributeString("activePane", ws0.ActivePane.ToString(Inv));
                        w.WriteAttributeString("ratios", JoinRatios(ws0.Ratios));
                        WritePanes(w, ws0.Panes);
                        w.WriteEndElement();
                    }
                    foreach (ExternalApp a in Apps)
                    {
                        w.WriteStartElement("app");
                        w.WriteAttributeString("key", a.Key ?? "");
                        w.WriteAttributeString("name", a.Name ?? "");
                        w.WriteAttributeString("target", a.Target ?? "");
                        w.WriteAttributeString("args", a.Args ?? "");
                        w.WriteAttributeString("exts", a.Exts ?? "");
                        w.WriteAttributeString("web", a.Web ?? "");
                        w.WriteAttributeString("perFile", a.PerFile ? "1" : "0");
                        w.WriteEndElement();
                    }
                    w.WriteEndElement();
                }
                if (File.Exists(file)) File.Delete(file);
                File.Move(tmp, file);
            }
            catch (Exception ex) { Program.Log(ex); }
        }

        static List<double> ParseRatios(string text)
        {
            List<double> l = new List<double>();
            foreach (string x in (text ?? "").Split(new char[] { ',' }, StringSplitOptions.RemoveEmptyEntries))
            {
                double v;
                if (double.TryParse(x, NumberStyles.Float, Inv, out v)) l.Add(Math.Max(0.05, Math.Min(0.95, v)));
            }
            return l;
        }

        static string JoinRatios(List<double> l)
        {
            List<string> vs = new List<string>();
            if (l != null) foreach (double v in l) vs.Add(v.ToString("0.####", Inv));
            return string.Join(",", vs.ToArray());
        }

        static PaneState[] ReadPanes(XmlElement parent)
        {
            PaneState[] res = new PaneState[4];
            for (int i = 0; i < 4; i++) res[i] = new PaneState();
            int pi = 0;
            foreach (XmlElement pe in parent.SelectNodes("pane"))
            {
                if (pi >= 4) break;
                PaneState ps = new PaneState();
                ps.Active = Int(pe, "active", 0);
                foreach (XmlElement te in pe.SelectNodes("tab"))
                {
                    TabState t = new TabState();
                    t.Path = te.GetAttribute("path");
                    t.Preview = Bool(te, "preview", true);
                    double pr;
                    if (double.TryParse(te.GetAttribute("previewRatio"), NumberStyles.Float, Inv, out pr)) t.PreviewRatio = Math.Max(0.1, Math.Min(0.85, pr));
                    t.SortCol = Int(te, "sortCol", 0);
                    t.SortAsc = Bool(te, "sortAsc", true);
                    t.ViewMode = Math.Max(0, Math.Min(3, Int(te, "view", DefaultView)));
                    if (migrateView && t.ViewMode == 0) t.ViewMode = DefaultView;
                    t.Tree = Bool(te, "tree", false);
                    t.TreeWidth = Math.Max(80, Math.Min(800, Int(te, "treeWidth", 220)));
                    string cw = te.GetAttribute("cols");
                    if (!string.IsNullOrEmpty(cw))
                    {
                        string[] a = cw.Split(',');
                        t.ColWidths = new int[a.Length];
                        for (int k = 0; k < a.Length; k++) int.TryParse(a[k], NumberStyles.Integer, Inv, out t.ColWidths[k]);
                    }
                    ps.Tabs.Add(t);
                }
                res[pi++] = ps;
            }
            return res;
        }

        static void WritePanes(XmlWriter w, PaneState[] panes)
        {
            foreach (PaneState ps in panes)
            {
                w.WriteStartElement("pane");
                w.WriteAttributeString("active", (ps == null ? 0 : ps.Active).ToString(Inv));
                if (ps != null)
                    foreach (TabState t in ps.Tabs)
                    {
                        w.WriteStartElement("tab");
                        w.WriteAttributeString("path", t.Path ?? "");
                        w.WriteAttributeString("preview", t.Preview ? "1" : "0");
                        w.WriteAttributeString("previewRatio", t.PreviewRatio.ToString("0.####", Inv));
                        w.WriteAttributeString("sortCol", t.SortCol.ToString(Inv));
                        w.WriteAttributeString("sortAsc", t.SortAsc ? "1" : "0");
                        w.WriteAttributeString("view", t.ViewMode.ToString(Inv));
                        w.WriteAttributeString("tree", t.Tree ? "1" : "0");
                        w.WriteAttributeString("treeWidth", t.TreeWidth.ToString(Inv));
                        if (t.ColWidths != null)
                        {
                            List<string> cs = new List<string>();
                            foreach (int c in t.ColWidths) cs.Add(c.ToString(Inv));
                            w.WriteAttributeString("cols", string.Join(",", cs.ToArray()));
                        }
                        w.WriteEndElement();
                    }
                w.WriteEndElement();
            }
        }

        static int Int(XmlElement e, string name, int def)
        {
            int v;
            return int.TryParse(e.GetAttribute(name), NumberStyles.Integer, Inv, out v) ? v : def;
        }

        static float Float(XmlElement e, string name, float def)
        {
            float v;
            return float.TryParse(e.GetAttribute(name), NumberStyles.Float, Inv, out v) ? v : def;
        }

        static bool Bool(XmlElement e, string name, bool def)
        {
            string s = e.GetAttribute(name);
            if (s == "1") return true;
            if (s == "0") return false;
            return def;
        }
    }
}
