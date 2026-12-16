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
        public int ViewMode;   // 0 자세히, 1 큰 아이콘, 2 목록
        public int[] ColWidths;
    }

    class PaneState
    {
        public List<TabState> Tabs = new List<TabState>();
        public int Active;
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
        public static int ActivePane;
        public static PaneState[] Panes = new PaneState[4];
        public static List<Favorite> Favorites = new List<Favorite>();
        public static List<string> History = new List<string>();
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
                NewTabSame = Bool(r, "newTabSame", true);
                LinkSplitters = Bool(r, "linkSplitters", true);
                PreviewDelay = Math.Max(50, Math.Min(3000, Int(r, "previewDelay", 250)));
                ActivePane = Int(r, "activePane", 0);
                Maximized = Bool(r, "maximized", false);
                string b = r.GetAttribute("bounds");
                if (!string.IsNullOrEmpty(b))
                {
                    string[] p = b.Split(',');
                    if (p.Length == 4) Bounds = new Rectangle(int.Parse(p[0], Inv), int.Parse(p[1], Inv), int.Parse(p[2], Inv), int.Parse(p[3], Inv));
                }
                foreach (XmlElement e in r.SelectNodes("ratios"))
                {
                    List<double> l = new List<double>();
                    foreach (string s in e.GetAttribute("values").Split(new char[] { ',' }, StringSplitOptions.RemoveEmptyEntries))
                    {
                        double v;
                        if (double.TryParse(s, NumberStyles.Float, Inv, out v)) l.Add(Math.Max(0.05, Math.Min(0.95, v)));
                    }
                    Ratios[Int(e, "layout", 0)] = l;
                }
                int pi = 0;
                foreach (XmlElement pe in r.SelectNodes("pane"))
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
                        t.ViewMode = Int(te, "view", 0);
                        string cw = te.GetAttribute("cols");
                        if (!string.IsNullOrEmpty(cw))
                        {
                            string[] a = cw.Split(',');
                            t.ColWidths = new int[a.Length];
                            for (int k = 0; k < a.Length; k++) int.TryParse(a[k], NumberStyles.Integer, Inv, out t.ColWidths[k]);
                        }
                        ps.Tabs.Add(t);
                    }
                    Panes[pi++] = ps;
                }
                Favorites.Clear();
                foreach (XmlElement fe in r.SelectNodes("favorite"))
                    Favorites.Add(new Favorite(fe.GetAttribute("name"), fe.GetAttribute("path")));
                History.Clear();
                foreach (XmlElement he in r.SelectNodes("history")) History.Add(he.GetAttribute("path"));
                if (!RestoreTabs) for (int i = 0; i < 4; i++) Panes[i] = new PaneState();
            }
            catch (Exception ex)
            {
                Program.Log(ex);
                try { File.Copy(file, file + ".bad", true); } catch { }
                Defaults();
            }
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
                    w.WriteAttributeString("newTabSame", NewTabSame ? "1" : "0");
                    w.WriteAttributeString("linkSplitters", LinkSplitters ? "1" : "0");
                    w.WriteAttributeString("previewDelay", PreviewDelay.ToString(Inv));
                    w.WriteAttributeString("activePane", ActivePane.ToString(Inv));
                    w.WriteAttributeString("maximized", Maximized ? "1" : "0");
                    if (Bounds != Rectangle.Empty)
                        w.WriteAttributeString("bounds", string.Format(Inv, "{0},{1},{2},{3}", Bounds.X, Bounds.Y, Bounds.Width, Bounds.Height));
                    foreach (KeyValuePair<int, List<double>> kv in Ratios)
                    {
                        w.WriteStartElement("ratios");
                        w.WriteAttributeString("layout", kv.Key.ToString(Inv));
                        List<string> vs = new List<string>();
                        foreach (double v in kv.Value) vs.Add(v.ToString("0.####", Inv));
                        w.WriteAttributeString("values", string.Join(",", vs.ToArray()));
                        w.WriteEndElement();
                    }
                    foreach (PaneState ps in Panes)
                    {
                        w.WriteStartElement("pane");
                        w.WriteAttributeString("active", ps.Active.ToString(Inv));
                        foreach (TabState t in ps.Tabs)
                        {
                            w.WriteStartElement("tab");
                            w.WriteAttributeString("path", t.Path ?? "");
                            w.WriteAttributeString("preview", t.Preview ? "1" : "0");
                            w.WriteAttributeString("previewRatio", t.PreviewRatio.ToString("0.####", Inv));
                            w.WriteAttributeString("sortCol", t.SortCol.ToString(Inv));
                            w.WriteAttributeString("sortAsc", t.SortAsc ? "1" : "0");
                            w.WriteAttributeString("view", t.ViewMode.ToString(Inv));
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
                    w.WriteEndElement();
                }
                if (File.Exists(file)) File.Delete(file);
                File.Move(tmp, file);
            }
            catch (Exception ex) { Program.Log(ex); }
        }

        static int Int(XmlElement e, string name, int def)
        {
            int v;
            return int.TryParse(e.GetAttribute(name), NumberStyles.Integer, Inv, out v) ? v : def;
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
