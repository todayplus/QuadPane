using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Windows.Forms;

namespace QuadPane
{
    // 탭 왼쪽의 폴더 트리 (즐겨찾기 · 내 PC)
    class FolderTree : TreeView
    {
        readonly ImageList icons;
        readonly Dictionary<string, int> iconIdx = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        TreeNode favRoot, pcRoot;
        bool syncing;
        public event Action<string> FolderPicked;
        // 휠(가운데 버튼) 클릭: (누른 자리의 폴더 경로 또는 null, Ctrl 눌림)
        public event Action<string, bool> MiddleClicked;
        const int WM_MBUTTONDOWN = 0x0207, WM_MBUTTONUP = 0x0208, WM_MBUTTONDBLCLK = 0x0209;
        bool midDown;

        // 가운데 버튼은 트리 컨트롤에 넘기지 않고 여기서 처리 (빨리 두 번 누르면 오는 두 번 클릭 메시지도 한 번 누름으로)
        protected override void WndProc(ref Message m)
        {
            if (m.Msg == WM_MBUTTONDOWN || m.Msg == WM_MBUTTONDBLCLK) { midDown = true; return; }
            if (m.Msg == WM_MBUTTONUP)
            {
                if (!midDown) return;
                midDown = false;
                long lp = (long)m.LParam;
                int x = (short)(lp & 0xFFFF), y = (short)((lp >> 16) & 0xFFFF);
                if (!ClientRectangle.Contains(x, y)) return;
                string p = null;
                try { TreeNode n = GetNodeAt(x, y); if (n != null) p = n.Tag as string; } catch { }
                if (MiddleClicked != null) MiddleClicked(p, (Control.ModifierKeys & Keys.Control) != 0);
                return;
            }
            base.WndProc(ref m);
        }

        public FolderTree()
        {
            HideSelection = false;
            ShowLines = false;
            ShowRootLines = true;
            HotTracking = true;
            FullRowSelect = true;
            BorderStyle = BorderStyle.None;
            Font = Ui.ListFont;
            ItemHeight = RowHeight();
            Indent = Ui.S(14);
            icons = new ImageList();
            icons.ColorDepth = ColorDepth.Depth32Bit;
            icons.ImageSize = new Size(Ui.S(16), Ui.S(16));
            ImageList = icons;
            BuildRoots();
        }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            Native.ExplorerTheme(Handle);
        }

        int Icon(string key, Func<Bitmap> make)
        {
            int i;
            if (iconIdx.TryGetValue(key, out i)) return i;
            Bitmap b = null;
            try { b = make(); } catch { }
            Bitmap fit = new Bitmap(icons.ImageSize.Width, icons.ImageSize.Height);
            using (Graphics g = Graphics.FromImage(fit))
            {
                g.InterpolationMode = System.Drawing.Drawing2D.InterpolationMode.HighQualityBicubic;
                if (b != null) g.DrawImage(b, new Rectangle(0, 0, fit.Width, fit.Height));
                else
                {
                    using (SolidBrush br = new SolidBrush(Color.FromArgb(240, 196, 80)))
                        g.FillRectangle(br, 1, fit.Height / 4, fit.Width - 2, fit.Height * 2 / 3);
                }
            }
            if (b != null) b.Dispose();
            icons.Images.Add(fit);
            i = icons.Images.Count - 1;
            iconIdx[key] = i;
            return i;
        }

        int FolderIcon { get { return Icon("\\dir", delegate { return Shell.TypeIcon("", true, false); }); } }

        // 색을 지정한 폴더는 그 색으로 물들인 폴더 아이콘
        int ColorImg(string path, int def)
        {
            Color c = FolderColors.Get(path);
            if (c.IsEmpty) return def;
            return Icon("\\dir#" + c.ToArgb(), delegate
            {
                Bitmap b = Shell.TypeIcon("", true, false);
                if (b == null) { b = new Bitmap(icons.ImageSize.Width, icons.ImageSize.Height); using (Graphics g = Graphics.FromImage(b)) using (SolidBrush br = new SolidBrush(Color.FromArgb(240, 196, 80))) g.FillRectangle(br, 1, b.Height / 4, b.Width - 2, b.Height * 2 / 3); }
                Bitmap t = IconMirror.Tint(b, c);
                b.Dispose();
                return t;
            });
        }

        // 보통 폴더 노드 (Name = "d": 색이 바뀌면 아이콘을 다시 고름)
        TreeNode FolderNode(string text, string path, int img)
        {
            bool plain = img == FolderIcon;
            if (plain) img = ColorImg(path, img);
            TreeNode n = new TreeNode(text, img, img);
            n.Tag = path;
            if (plain) n.Name = "d";
            n.Nodes.Add(new TreeNode(""));   // 펼치면 채움
            return n;
        }

        int RowHeight() { return Math.Max(Ui.S(22), TextRenderer.MeasureText("가Ag", Font).Height + Ui.S(6)); }

        public void ApplyFont()
        {
            if (Font != Ui.ListFont) Font = Ui.ListFont;
            ItemHeight = RowHeight();
        }

        public void ColorsChanged()
        {
            BeginUpdate();
            try { foreach (TreeNode n in Nodes) Recolor(n); }
            finally { EndUpdate(); }
        }

        void Recolor(TreeNode n)
        {
            if (n.Name == "d")
            {
                int img = ColorImg(n.Tag as string, FolderIcon);
                if (n.ImageIndex != img) { n.ImageIndex = img; n.SelectedImageIndex = img; }
            }
            foreach (TreeNode c in n.Nodes) Recolor(c);
        }

        public void BuildRoots()
        {
            BeginUpdate();
            Nodes.Clear();
            favRoot = null;
            if (AppSettings.Favorites.Count > 0)
            {
                int star = Icon("\\star", delegate { return StarIcon(); });
                favRoot = new TreeNode("즐겨찾기", star, star);
                foreach (Favorite f in AppSettings.Favorites)
                    favRoot.Nodes.Add(FolderNode(string.IsNullOrEmpty(f.Name) ? f.Path : f.Name, f.Path, FolderIcon));
                Nodes.Add(favRoot);
                favRoot.Expand();
            }
            int pc = Icon("\\pc", delegate { return Shell.FileIcon("::{20D04FE0-3AEA-1069-A2D8-08002B30309D}", false); });
            pcRoot = new TreeNode("내 PC", pc, pc);
            pcRoot.Tag = FolderView.PC;
            string[][] special = {
                new string[] { "바탕 화면", Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory) },
                new string[] { "다운로드", Shell.Downloads },
                new string[] { "문서", Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments) },
                new string[] { "사진", Environment.GetFolderPath(Environment.SpecialFolder.MyPictures) },
            };
            foreach (string[] s in special)
            {
                if (string.IsNullOrEmpty(s[1]) || !Directory.Exists(s[1])) continue;
                string p = s[1];
                pcRoot.Nodes.Add(FolderNode(s[0], p, Icon(p, delegate { return Shell.FileIcon(p, false); })));
            }
            try
            {
                // 드라이브에 접근하지 않고 이름을 만듦 (끊긴 네트워크 드라이브가 있어도 멈추지 않게)
                foreach (DriveInfo d in DriveInfo.GetDrives())
                {
                    string p = d.Name;
                    string kind;
                    switch (d.DriveType)
                    {
                        case DriveType.Fixed: kind = "로컬 디스크"; break;
                        case DriveType.Removable: kind = "이동식 디스크"; break;
                        case DriveType.Network: kind = "네트워크 드라이브"; break;
                        case DriveType.CDRom: kind = "CD/DVD 드라이브"; break;
                        default: kind = "드라이브"; break;
                    }
                    bool slow = d.DriveType == DriveType.Network || d.DriveType == DriveType.CDRom;
                    int img = slow ? FolderIcon : Icon(p, delegate { return Shell.FileIcon(p, false); });
                    pcRoot.Nodes.Add(FolderNode(kind + " (" + p.TrimEnd('\\') + ")", p, img));
                }
            }
            catch { }
            Nodes.Add(pcRoot);
            pcRoot.Expand();
            EndUpdate();
        }

        static Bitmap StarIcon()
        {
            int s = Ui.S(16);
            Bitmap b = new Bitmap(s, s);
            using (Graphics g = Graphics.FromImage(b))
            {
                g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
                PointF[] pts = new PointF[10];
                for (int i = 0; i < 10; i++)
                {
                    double a = -Math.PI / 2 + i * Math.PI / 5;
                    float r = (i % 2 == 0) ? s * 0.48f : s * 0.2f;
                    pts[i] = new PointF(s / 2f + (float)(Math.Cos(a) * r), s / 2f + (float)(Math.Sin(a) * r) + s * 0.03f);
                }
                using (SolidBrush br = new SolidBrush(Color.FromArgb(240, 180, 30))) g.FillPolygon(br, pts);
            }
            return b;
        }

        void Load(TreeNode n)
        {
            if (n.Nodes.Count != 1 || n.Nodes[0].Tag != null || n.Nodes[0].Text != "") return;
            string p = n.Tag as string;
            BeginUpdate();
            n.Nodes.Clear();
            if (p != null && p != FolderView.PC)
            {
                List<DirectoryInfo> subs = new List<DirectoryInfo>();
                try
                {
                    foreach (DirectoryInfo d in new DirectoryInfo(p).EnumerateDirectories())
                    {
                        FileAttributes a;
                        try { a = d.Attributes; } catch { continue; }
                        bool hidden = (a & FileAttributes.Hidden) != 0;
                        if (hidden && (a & FileAttributes.System) != 0 && !AppSettings.ShowSystem) continue;
                        if (hidden && !AppSettings.ShowHidden) continue;
                        subs.Add(d);
                    }
                }
                catch { }
                subs.Sort(delegate (DirectoryInfo a, DirectoryInfo b) { return FolderView.NameCmp(a.Name, b.Name); });
                int fi = FolderIcon;
                foreach (DirectoryInfo d in subs) n.Nodes.Add(FolderNode(d.Name, d.FullName, fi));
            }
            EndUpdate();
        }

        protected override void OnBeforeExpand(TreeViewCancelEventArgs e)
        {
            base.OnBeforeExpand(e);
            Load(e.Node);
        }

        protected override void OnAfterSelect(TreeViewEventArgs e)
        {
            base.OnAfterSelect(e);
            if (syncing || e.Action == TreeViewAction.Unknown) return;
            string p = e.Node.Tag as string;
            if (p != null && FolderPicked != null) FolderPicked(p);
        }

        protected override void OnNodeMouseClick(TreeNodeMouseClickEventArgs e)
        {
            base.OnNodeMouseClick(e);
            if (e.Button == MouseButtons.Left && e.Node == SelectedNode && (e.Node.Bounds.Contains(e.Location) || e.X > e.Node.Bounds.Left))
            {
                string p = e.Node.Tag as string;
                if (p != null && FolderPicked != null) FolderPicked(p);
            }
        }

        static bool Same(string a, string b) { return string.Equals((a ?? "").TrimEnd('\\'), (b ?? "").TrimEnd('\\'), StringComparison.OrdinalIgnoreCase); }

        // 지금 폴더를 트리에서 펼쳐 고름
        public void SyncTo(string path)
        {
            if (path == null) return;
            syncing = true;
            try
            {
                if (path == FolderView.PC) { SelectedNode = pcRoot; return; }
                string root = null;
                try { root = Path.GetPathRoot(path); } catch { }
                if (string.IsNullOrEmpty(root)) return;
                TreeNode cur = null;
                foreach (TreeNode n in pcRoot.Nodes) if (Same(n.Tag as string, root)) { cur = n; break; }
                if (cur == null) return;
                string rest = path.Substring(Math.Min(path.Length, root.Length)).Trim('\\', '/');
                string acc = root;
                BeginUpdate();
                try
                {
                    foreach (string seg in rest.Split(new char[] { '\\', '/' }, StringSplitOptions.RemoveEmptyEntries))
                    {
                        Load(cur);
                        cur.Expand();
                        acc = Path.Combine(acc, seg);
                        TreeNode next = null;
                        foreach (TreeNode c in cur.Nodes) if (Same(c.Tag as string, acc)) { next = c; break; }
                        if (next == null) break;
                        cur = next;
                    }
                }
                finally { EndUpdate(); }
                SelectedNode = cur;
                cur.EnsureVisible();
            }
            catch { }
            finally { syncing = false; }
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing) icons.Dispose();
            base.Dispose(disposing);
        }
    }
}
