using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO;
using System.Windows.Forms;

namespace QuadPane
{
    class MainForm : Form
    {
        public readonly PaneControl[] Panes = new PaneControl[4];
        readonly Panel host;
        readonly MenuStrip menu;
        readonly ToolStrip tools;
        readonly List<SplitContainer> splits = new List<SplitContainer>();
        int layout = -1;
        int activePane;
        bool syncing;
        readonly string[] startArgs;
        readonly ToolStripButton[] layoutBtns = new ToolStripButton[6];
        readonly ToolStripMenuItem[] layoutItems = new ToolStripMenuItem[6];
        ToolStripButton tbPreview, tbHidden;
        readonly Timer saveTimer;

        static readonly int[] PaneCounts = { 1, 2, 2, 3, 3, 4 };
        public static readonly string[] LayoutNames = { "1창", "2창 (좌우)", "2창 (위아래)", "3창 (왼쪽 1 + 오른쪽 2)", "3창 (위 2 + 아래 1)", "4창 (2×2)" };

        public MainForm(string[] args)
        {
            startArgs = args ?? new string[0];
            Text = Program.AppName;
            Font = Ui.Font;
            BackColor = Ui.Line;
            AutoScaleMode = AutoScaleMode.None;
            Icon ic = Program.AppIcon();
            if (ic != null) Icon = ic;
            MinimumSize = new Size(Ui.S(640), Ui.S(420));

            Rectangle wa = Screen.PrimaryScreen.WorkingArea;
            Size def = new Size(Math.Min(wa.Width - 40, Ui.S(1560)), Math.Min(wa.Height - 40, Ui.S(940)));
            Rectangle b = AppSettings.Bounds;
            bool onScreen = false;
            if (b.Width > 300 && b.Height > 200)
                foreach (Screen s in Screen.AllScreens)
                {
                    Rectangle x = Rectangle.Intersect(s.WorkingArea, b);
                    if (x.Width > 200 && x.Height > 150) { onScreen = true; break; }
                }
            if (onScreen) { StartPosition = FormStartPosition.Manual; Bounds = b; }
            else { StartPosition = FormStartPosition.CenterScreen; Size = def; }
            if (AppSettings.Maximized) WindowState = FormWindowState.Maximized;

            host = new Panel();
            host.Dock = DockStyle.Fill;
            host.BackColor = Ui.Line;
            menu = BuildMenu();
            tools = BuildTools();
            Controls.Add(host);
            Controls.Add(tools);
            Controls.Add(menu);
            MainMenuStrip = menu;

            for (int i = 0; i < 4; i++)
            {
                Panes[i] = new PaneControl(this, i);
                Panes[i].Dock = DockStyle.Fill;
                PaneState ps = AppSettings.Panes[i] ?? new PaneState();
                if (ps.Tabs.Count == 0) { TabState t = new TabState(); t.Path = FolderView.PC; ps.Tabs.Add(t); }
                foreach (TabState t in ps.Tabs) Panes[i].AddTab(t, false, -1);
                Panes[i].Select(Math.Max(0, Math.Min(ps.Tabs.Count - 1, ps.Active)));
            }
            ApplyLayout(Math.Max(0, Math.Min(5, AppSettings.Layout)));
            activePane = -1;
            SetActivePane(Panes[Math.Max(0, Math.Min(VisiblePaneCount - 1, AppSettings.ActivePane))]);

            FileOps.Changed += OnFilesChanged;
            saveTimer = new Timer();
            saveTimer.Interval = 90000;
            saveTimer.Tick += delegate { if (WindowState != FormWindowState.Minimized) SaveSession(); };
            saveTimer.Start();
        }

        // ---------- 메뉴 ----------
        static ToolStripMenuItem Item(string text, string keys, EventHandler click)
        {
            ToolStripMenuItem it = new ToolStripMenuItem(text, null, click);
            if (keys != null) it.ShortcutKeyDisplayString = keys;
            return it;
        }

        MenuStrip BuildMenu()
        {
            MenuStrip m = new MenuStrip();
            m.Font = Ui.Font;
            m.BackColor = Ui.NavBack;
            m.Padding = new Padding(Ui.S(4), Ui.S(2), 0, Ui.S(2));

            ToolStripMenuItem file = new ToolStripMenuItem("파일(&F)");
            ToolStripMenuItem newItems = new ToolStripMenuItem("새로 만들기");
            newItems.DropDownItems.Add("(불러오는 중)");
            newItems.DropDownOpening += delegate
            {
                newItems.DropDownItems.Clear();
                FolderView v = ActiveView;
                foreach (ShellMenu.NewItem ni in ShellMenu.NewItems())
                {
                    ShellMenu.NewItem cap = ni;
                    newItems.DropDownItems.Add(ni.TypeName + "  (" + ni.Ext + ")", null, delegate { if (ActiveView != null) ActiveView.NewFile(cap); });
                }
                if (newItems.DropDownItems.Count == 0) newItems.DropDownItems.Add("(없음)").Enabled = false;
            };
            file.DropDownItems.AddRange(new ToolStripItem[] {
                Item("새 탭", "Ctrl+T", delegate { NewTab(Panes[activePane]); }),
                Item("탭 닫기", "Ctrl+W", delegate { CloseTab(); }),
                new ToolStripSeparator(),
                Item("새 폴더", "Ctrl+Shift+N", delegate { WithView(delegate (FolderView v) { v.NewFolder(); }); }),
                newItems,
                new ToolStripSeparator(),
                Item("열기", "Enter", delegate { WithView(delegate (FolderView v) { v.OpenSelected(); }); }),
                Item("탐색기에서 열기", null, delegate { WithView(delegate (FolderView v) { if (v.Path != FolderView.PC) Shell.ShowInExplorer(v.Path, false); }); }),
                Item("명령 프롬프트 열기", null, delegate { WithView(delegate (FolderView v) { if (v.Path != FolderView.PC) Shell.RunIn("cmd.exe", v.Path); }); }),
                Item("PowerShell 열기", null, delegate { WithView(delegate (FolderView v) { if (v.Path != FolderView.PC) Shell.RunIn("powershell.exe", v.Path); }); }),
                new ToolStripSeparator(),
                Item("끝내기", "Alt+F4", delegate { Close(); })
            });

            ToolStripMenuItem edit = new ToolStripMenuItem("편집(&E)");
            ToolStripMenuItem copyTo = new ToolStripMenuItem("다른 창으로 복사");
            ToolStripMenuItem moveTo = new ToolStripMenuItem("다른 창으로 이동");
            copyTo.DropDownItems.Add("-"); moveTo.DropDownItems.Add("-");
            copyTo.DropDownOpening += delegate { FillPaneTargets(copyTo, false); };
            moveTo.DropDownOpening += delegate { FillPaneTargets(moveTo, true); };
            ToolStripMenuItem paste = Item("붙여넣기", "Ctrl+V", delegate { WithView(delegate (FolderView v) { v.Paste(); }); });
            edit.DropDownOpening += delegate { paste.Enabled = FileOps.ClipboardHasFiles(); };
            edit.DropDownItems.AddRange(new ToolStripItem[] {
                Item("잘라내기", "Ctrl+X", delegate { WithView(delegate (FolderView v) { v.CopySel(true); }); }),
                Item("복사", "Ctrl+C", delegate { WithView(delegate (FolderView v) { v.CopySel(false); }); }),
                paste,
                Item("삭제 (휴지통)", "Del", delegate { WithView(delegate (FolderView v) { v.DeleteSel(false); }); }),
                Item("완전히 삭제", "Shift+Del", delegate { WithView(delegate (FolderView v) { v.DeleteSel(true); }); }),
                Item("이름 바꾸기", "F2", delegate { WithView(delegate (FolderView v) { v.BeginRename(); }); }),
                new ToolStripSeparator(),
                Item("모두 선택", "Ctrl+A", delegate { WithView(delegate (FolderView v) { v.SelectAll(); }); }),
                Item("선택 반전", null, delegate { WithView(delegate (FolderView v) { v.InvertSelection(); }); }),
                new ToolStripSeparator(),
                Item("경로 복사", "Ctrl+Shift+C", delegate { WithView(delegate (FolderView v) { v.CopyPath(); }); }),
                copyTo, moveTo,
                new ToolStripSeparator(),
                Item("속성", "Alt+Enter", delegate { WithView(delegate (FolderView v) { v.ShowProperties(); }); })
            });

            ToolStripMenuItem viewM = new ToolStripMenuItem("보기(&V)");
            ToolStripMenuItem lay = new ToolStripMenuItem("창 배치");
            for (int i = 0; i < 6; i++)
            {
                int l = i;
                layoutItems[i] = new ToolStripMenuItem(LayoutNames[i], LayoutIcon(i), delegate { ApplyLayout(l); });
                lay.DropDownItems.Add(layoutItems[i]);
            }
            ToolStripMenuItem pv = Item("미리보기 창 (현재 탭)", "Alt+P", delegate { TogglePreviewActive(); });
            ToolStripMenuItem hid = Item("숨김 파일 표시", null, delegate { ToggleHidden(); });
            ToolStripMenuItem[] modes = {
                Item("자세히", null, delegate { WithView(delegate (FolderView v) { v.SetViewMode(0); }); }),
                Item("큰 아이콘", null, delegate { WithView(delegate (FolderView v) { v.SetViewMode(1); }); }),
                Item("목록", null, delegate { WithView(delegate (FolderView v) { v.SetViewMode(2); }); })
            };
            viewM.DropDownOpening += delegate
            {
                FolderView v = ActiveView;
                pv.Checked = v != null && v.PreviewOn;
                hid.Checked = AppSettings.ShowHidden;
                for (int i = 0; i < 3; i++) modes[i].Checked = v != null && v.ViewMode == i;
                for (int i = 0; i < 6; i++) layoutItems[i].Checked = layout == i;
            };
            viewM.DropDownItems.AddRange(new ToolStripItem[] {
                lay,
                Item("창 크기 똑같이 나누기", null, delegate { Equalize(); }),
                new ToolStripSeparator(),
                pv,
                Item("모든 탭 미리보기 켜기", null, delegate { SetAllPreview(true); }),
                Item("모든 탭 미리보기 끄기", null, delegate { SetAllPreview(false); }),
                new ToolStripSeparator(),
                modes[0], modes[1], modes[2],
                new ToolStripSeparator(),
                hid,
                new ToolStripSeparator(),
                Item("새로 고침", "F5", delegate { WithView(delegate (FolderView v) { v.Reload(true); }); })
            });

            ToolStripMenuItem fav = new ToolStripMenuItem("즐겨찾기(&A)");
            fav.DropDownItems.Add("-");
            fav.DropDownOpening += delegate
            {
                fav.DropDownItems.Clear();
                FillGoMenu(fav.DropDownItems, null);
            };

            ToolStripMenuItem tool = new ToolStripMenuItem("도구(&T)");
            tool.DropDownItems.AddRange(new ToolStripItem[] {
                Item("설정...", null, delegate { ShowSettings(); }),
                Item("설정 폴더 열기", null, delegate { Shell.ShowInExplorer(AppSettings.DataDir, false); })
            });

            ToolStripMenuItem help = new ToolStripMenuItem("도움말(&H)");
            help.DropDownItems.AddRange(new ToolStripItem[] {
                Item("사용설명서", "F1", delegate { ShowManual(); }),
                Item("단축키", null, delegate { Ui.Info(this, Shortcuts); }),
                new ToolStripSeparator(),
                Item(Program.AppName + " 정보", null, delegate { ShowAbout(); })
            });

            m.Items.AddRange(new ToolStripItem[] { file, edit, viewM, fav, tool, help });
            return m;
        }

        ToolStrip BuildTools()
        {
            ToolStrip t = new ToolStrip();
            t.GripStyle = ToolStripGripStyle.Hidden;
            t.BackColor = Ui.NavBack;
            t.Padding = new Padding(Ui.S(6), Ui.S(1), Ui.S(4), Ui.S(2));
            t.ImageScalingSize = new Size(Ui.S(20), Ui.S(16));
            t.RenderMode = ToolStripRenderMode.System;
            t.Items.Add(new ToolStripLabel("창 배치"));
            for (int i = 0; i < 6; i++)
            {
                int l = i;
                ToolStripButton b = new ToolStripButton(null, LayoutIcon(i), delegate { ApplyLayout(l); });
                b.ToolTipText = LayoutNames[i];
                b.DisplayStyle = ToolStripItemDisplayStyle.Image;
                layoutBtns[i] = b;
                t.Items.Add(b);
            }
            ToolStripButton eq = new ToolStripButton("똑같이", null, delegate { Equalize(); });
            eq.ToolTipText = "창 크기 똑같이 나누기";
            t.Items.Add(eq);
            t.Items.Add(new ToolStripSeparator());
            tbPreview = new ToolStripButton("미리보기", null, delegate { TogglePreviewActive(); });
            tbPreview.ToolTipText = "현재 탭의 미리보기 창 켜기/끄기 (Alt+P)";
            t.Items.Add(tbPreview);
            ToolStripButton allOn = new ToolStripButton("모두 켜기", null, delegate { SetAllPreview(true); });
            allOn.ToolTipText = "모든 탭의 미리보기 창 켜기";
            ToolStripButton allOff = new ToolStripButton("모두 끄기", null, delegate { SetAllPreview(false); });
            allOff.ToolTipText = "모든 탭의 미리보기 창 끄기";
            t.Items.Add(allOn);
            t.Items.Add(allOff);
            t.Items.Add(new ToolStripSeparator());
            tbHidden = new ToolStripButton("숨김 파일", null, delegate { ToggleHidden(); });
            tbHidden.ToolTipText = "숨김 파일 표시";
            t.Items.Add(tbHidden);
            t.Items.Add(new ToolStripSeparator());
            ToolStripButton nt = new ToolStripButton("새 탭", null, delegate { NewTab(Panes[activePane]); });
            nt.ToolTipText = "현재 창에 새 탭 (Ctrl+T)";
            t.Items.Add(nt);
            ToolStripButton nf = new ToolStripButton("새 폴더", null, delegate { WithView(delegate (FolderView v) { v.NewFolder(); }); });
            nf.ToolTipText = "새 폴더 (Ctrl+Shift+N)";
            t.Items.Add(nf);
            return t;
        }

        public static Bitmap LayoutIcon(int l)
        {
            int w = Ui.S(20), h = Ui.S(16);
            Bitmap bmp = new Bitmap(w, h);
            using (Graphics g = Graphics.FromImage(bmp))
            {
                g.SmoothingMode = SmoothingMode.None;
                Rectangle r = new Rectangle(1, 1, w - 3, h - 3);
                using (SolidBrush fill = new SolidBrush(Color.FromArgb(232, 240, 252))) g.FillRectangle(fill, r);
                using (Pen p = new Pen(Color.FromArgb(70, 90, 120), Math.Max(1f, Ui.Scale)))
                {
                    g.DrawRectangle(p, r);
                    int mx = r.X + r.Width / 2, my = r.Y + r.Height / 2;
                    switch (l)
                    {
                        case 1: g.DrawLine(p, mx, r.Y, mx, r.Bottom); break;
                        case 2: g.DrawLine(p, r.X, my, r.Right, my); break;
                        case 3: g.DrawLine(p, mx, r.Y, mx, r.Bottom); g.DrawLine(p, mx, my, r.Right, my); break;
                        case 4: g.DrawLine(p, r.X, my, r.Right, my); g.DrawLine(p, mx, r.Y, mx, my); break;
                        case 5: g.DrawLine(p, mx, r.Y, mx, r.Bottom); g.DrawLine(p, r.X, my, r.Right, my); break;
                    }
                }
            }
            return bmp;
        }

        // ---------- 창 배치 ----------
        public int VisiblePaneCount { get { return PaneCounts[Math.Max(0, layout)]; } }

        SplitContainer NewSplit(Orientation o)
        {
            SplitContainer s = new SplitContainer();
            s.Size = new Size(Math.Max(Ui.S(600), host.Width), Math.Max(Ui.S(400), host.Height));
            s.Orientation = o;
            s.SplitterWidth = Math.Max(4, Ui.S(5));
            s.Panel1MinSize = Ui.S(160);
            s.Panel2MinSize = Ui.S(160);
            s.SplitterDistance = (o == Orientation.Vertical ? s.Width : s.Height) / 2;
            s.Dock = DockStyle.Fill;
            s.BackColor = Ui.Line;
            s.TabStop = false;
            s.SplitterMoved += OnSplitMoved;
            splits.Add(s);
            return s;
        }

        static void Put(Control parent, Control c)
        {
            c.Dock = DockStyle.Fill;
            parent.Controls.Add(c);
        }

        public void ApplyLayout(int l)
        {
            if (l < 0 || l > 5) l = 5;
            SaveRatios();
            SuspendLayout();
            host.SuspendLayout();
            foreach (PaneControl p in Panes) if (p.Parent != null) p.Parent.Controls.Remove(p);
            host.Controls.Clear();
            foreach (SplitContainer s in splits) { s.SplitterMoved -= OnSplitMoved; s.Dispose(); }
            splits.Clear();
            PaneControl p0 = Panes[0], p1 = Panes[1], p2 = Panes[2], p3 = Panes[3];
            switch (l)
            {
                case 0: Put(host, p0); break;
                case 1: { SplitContainer s = NewSplit(Orientation.Vertical); Put(host, s); Put(s.Panel1, p0); Put(s.Panel2, p1); break; }
                case 2: { SplitContainer s = NewSplit(Orientation.Horizontal); Put(host, s); Put(s.Panel1, p0); Put(s.Panel2, p1); break; }
                case 3:
                    {
                        SplitContainer s = NewSplit(Orientation.Vertical); Put(host, s); Put(s.Panel1, p0);
                        SplitContainer s2 = NewSplit(Orientation.Horizontal); Put(s.Panel2, s2); Put(s2.Panel1, p1); Put(s2.Panel2, p2);
                        break;
                    }
                case 4:
                    {
                        SplitContainer s = NewSplit(Orientation.Horizontal); Put(host, s);
                        SplitContainer s2 = NewSplit(Orientation.Vertical); Put(s.Panel1, s2); Put(s2.Panel1, p0); Put(s2.Panel2, p1);
                        Put(s.Panel2, p2);
                        break;
                    }
                default:
                    {
                        SplitContainer s = NewSplit(Orientation.Vertical); Put(host, s);
                        SplitContainer a = NewSplit(Orientation.Horizontal); Put(s.Panel1, a); Put(a.Panel1, p0); Put(a.Panel2, p2);
                        SplitContainer b = NewSplit(Orientation.Horizontal); Put(s.Panel2, b); Put(b.Panel1, p1); Put(b.Panel2, p3);
                        break;
                    }
            }
            layout = l;
            AppSettings.Layout = l;
            host.ResumeLayout(true);
            ResumeLayout(true);
            ApplyRatios();
            for (int i = VisiblePaneCount; i < 4; i++)
                foreach (FolderView v in Panes[i].Views) v.Preview.Suspend();
            if (activePane >= VisiblePaneCount) SetActivePane(Panes[0]);
            UpdateToolStates();
        }

        void OnSplitMoved(object sender, SplitterEventArgs e)
        {
            if (syncing || layout != 5 || !AppSettings.LinkSplitters || splits.Count < 3) return;
            SplitContainer sc = sender as SplitContainer;
            SplitContainer other = sc == splits[1] ? splits[2] : sc == splits[2] ? splits[1] : null;
            if (other == null || sc.Height < 50) return;
            syncing = true;
            try { SafeSplit(other, (double)sc.SplitterDistance / sc.Height); }
            finally { syncing = false; }
        }

        static void SafeSplit(SplitContainer sc, double ratio)
        {
            int size = sc.Orientation == Orientation.Vertical ? sc.Width : sc.Height;
            int min = sc.Panel1MinSize, max = size - sc.Panel2MinSize - sc.SplitterWidth;
            if (max <= min) return;
            int d = (int)Math.Round(size * ratio);
            d = Math.Max(min, Math.Min(max, d));
            try { if (sc.SplitterDistance != d) sc.SplitterDistance = d; } catch { }
        }

        void SaveRatios()
        {
            if (layout < 0 || splits.Count == 0) return;
            List<double> l = AppSettings.GetRatios(layout, splits.Count);
            for (int i = 0; i < splits.Count; i++)
            {
                SplitContainer s = splits[i];
                int size = s.Orientation == Orientation.Vertical ? s.Width : s.Height;
                if (size > 200) l[i] = Math.Max(0.08, Math.Min(0.92, (double)s.SplitterDistance / size));
            }
        }

        void ApplyRatios()
        {
            if (layout < 0) return;
            List<double> l = AppSettings.GetRatios(layout, splits.Count);
            syncing = true;
            try { for (int i = 0; i < splits.Count; i++) SafeSplit(splits[i], l[i]); }
            finally { syncing = false; }
        }

        void Equalize()
        {
            List<double> l = AppSettings.GetRatios(layout, splits.Count);
            for (int i = 0; i < l.Count; i++) l[i] = 0.5;
            ApplyRatios();
        }

        // ---------- 활성 창 ----------
        public FolderView ActiveView
        {
            get { return activePane >= 0 && activePane < 4 ? Panes[activePane].ActiveView : null; }
        }

        public void SetActivePane(PaneControl p)
        {
            if (p == null) return;
            if (activePane == p.Index && p.IsActivePane) return;
            for (int i = 0; i < 4; i++) Panes[i].IsActivePane = Panes[i] == p;
            activePane = p.Index;
            UpdateTitle();
            UpdateToolStates();
        }

        void FocusPane(int i)
        {
            if (i < 0 || i >= VisiblePaneCount) return;
            SetActivePane(Panes[i]);
            Panes[i].FocusList();
        }

        public void UpdateTitle()
        {
            FolderView v = ActiveView;
            Text = v == null ? Program.AppName : v.DisplayPath + " - " + Program.AppName;
        }

        public void UpdateToolStates()
        {
            FolderView v = ActiveView;
            if (tbPreview != null) tbPreview.Checked = v != null && v.PreviewOn;
            if (tbHidden != null) tbHidden.Checked = AppSettings.ShowHidden;
            for (int i = 0; i < 6; i++) if (layoutBtns[i] != null) layoutBtns[i].Checked = layout == i;
        }

        void WithView(Action<FolderView> a)
        {
            FolderView v = ActiveView;
            if (v != null) a(v);
        }

        IEnumerable<FolderView> AllViews()
        {
            foreach (PaneControl p in Panes) foreach (FolderView v in p.Views) yield return v;
        }

        // ---------- 탭 ----------
        public void NewTab(PaneControl pane)
        {
            FolderView cur = pane.ActiveView;
            TabState st = cur != null ? cur.GetState() : new TabState();
            if (!AppSettings.NewTabSame || cur == null) st.Path = FolderView.PC;
            FolderView v = pane.AddTab(st, true, pane.ActiveIndex + 1);
            SetActivePane(pane);
            v.FocusList();
        }

        public void OpenNewTab(PaneControl pane, string path, bool activate)
        {
            FolderView cur = pane.ActiveView;
            TabState st = cur != null ? cur.GetState() : new TabState();
            st.Path = path;
            FolderView v = pane.AddTab(st, activate, pane.ActiveIndex + 1);
            if (activate) { SetActivePane(pane); v.FocusList(); }
        }

        void CloseTab()
        {
            PaneControl p = Panes[activePane];
            p.Close(p.ActiveIndex);
        }

        public void MoveTabToPane(PaneControl from, int index, int target)
        {
            if (target < 0 || target > 3 || Panes[target] == from) return;
            FolderView v = from.Detach(index);
            if (v == null) return;
            Panes[target].Attach(v, true);
            SetActivePane(Panes[target]);
            v.FocusList();
        }

        public void OpenInPane(int i, string path)
        {
            if (i < 0 || i > 3 || path == null) return;
            FolderView v = Panes[i].ActiveView;
            if (v != null) v.Navigate(path, true, null);
        }

        public List<KeyValuePair<int, string>> OtherTargets(PaneControl except)
        {
            List<KeyValuePair<int, string>> l = new List<KeyValuePair<int, string>>();
            for (int i = 0; i < VisiblePaneCount; i++)
            {
                if (except != null && i == except.Index) continue;
                FolderView v = Panes[i].ActiveView;
                l.Add(new KeyValuePair<int, string>(i, v == null ? null : v.Path));
            }
            return l;
        }

        public string PanePath(int i)
        {
            if (i < 0 || i > 3) return null;
            FolderView v = Panes[i].ActiveView;
            return v == null ? null : v.Path;
        }

        void FillPaneTargets(ToolStripMenuItem parent, bool move)
        {
            parent.DropDownItems.Clear();
            FolderView cur = ActiveView;
            foreach (KeyValuePair<int, string> t in OtherTargets(Panes[activePane]))
            {
                string dest = t.Value;
                string label = "창 " + (t.Key + 1) + ":  " + (dest == FolderView.PC ? "내 PC" : dest);
                ToolStripItem it = parent.DropDownItems.Add(label, null, delegate { if (ActiveView != null) ActiveView.CopyMoveTo(dest, move); });
                it.Enabled = cur != null && cur.Path != FolderView.PC && dest != null && dest != FolderView.PC && !string.Equals(dest, cur.Path, StringComparison.OrdinalIgnoreCase);
            }
            if (parent.DropDownItems.Count == 0) parent.DropDownItems.Add("(창이 하나뿐입니다)").Enabled = false;
        }

        // ---------- 미리보기 · 숨김 ----------
        void TogglePreviewActive()
        {
            FolderView v = ActiveView;
            if (v != null) v.TogglePreview();
            UpdateToolStates();
        }

        void SetAllPreview(bool on)
        {
            foreach (FolderView v in AllViews()) v.SetPreview(on);
            UpdateToolStates();
        }

        public void ToggleHidden()
        {
            AppSettings.ShowHidden = !AppSettings.ShowHidden;
            foreach (FolderView v in AllViews()) v.ApplySettings();
            UpdateToolStates();
        }

        void OnFilesChanged(string[] dirs)
        {
            if (dirs == null) return;
            foreach (FolderView v in AllViews())
            {
                if (v.Path == null || v.Path == FolderView.PC) continue;
                foreach (string d in dirs)
                    if (d != null && string.Equals(d.TrimEnd('\\'), v.Path.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase)) { v.MarkDirty(); break; }
            }
        }

        // ---------- 즐겨찾기 · 빠른 이동 ----------
        public void FillGoMenu(ToolStripItemCollection items, FolderView target)
        {
            Func<FolderView> tv = delegate { return target ?? ActiveView; };
            items.Add(Item("현재 폴더를 즐겨찾기에 추가", "Ctrl+D", delegate { AddFavorite(tv()); }));
            items.Add(Item("즐겨찾기 정리...", null, delegate { ShowFavorites(); }));
            if (AppSettings.Favorites.Count > 0)
            {
                items.Add(new ToolStripSeparator());
                foreach (Favorite f in AppSettings.Favorites)
                {
                    string p = f.Path;
                    ToolStripMenuItem it = new ToolStripMenuItem(string.IsNullOrEmpty(f.Name) ? p : f.Name, null, delegate
                    {
                        FolderView v = tv();
                        if (v == null) return;
                        if ((ModifierKeys & Keys.Control) != 0 && v.Pane != null) OpenNewTab(v.Pane, p, true);
                        else { v.Navigate(p, true, null); v.FocusList(); }
                    });
                    it.ToolTipText = p + "\n(Ctrl을 누르고 고르면 새 탭)";
                    items.Add(it);
                }
            }
            items.Add(new ToolStripSeparator());
            string[][] quick = {
                new string[] { "내 PC", FolderView.PC },
                new string[] { "바탕 화면", Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory) },
                new string[] { "다운로드", Shell.Downloads },
                new string[] { "문서", Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments) },
                new string[] { "사진", Environment.GetFolderPath(Environment.SpecialFolder.MyPictures) }
            };
            ToolStripMenuItem go = new ToolStripMenuItem("빠른 이동");
            foreach (string[] q in quick)
            {
                string p = q[1];
                if (string.IsNullOrEmpty(p)) continue;
                go.DropDownItems.Add(q[0], null, delegate { FolderView v = tv(); if (v != null) { v.Navigate(p, true, null); v.FocusList(); } });
            }
            items.Add(go);
            ToolStripMenuItem recent = new ToolStripMenuItem("최근 폴더");
            foreach (string h in AppSettings.History)
            {
                string p = h;
                recent.DropDownItems.Add(p, null, delegate { FolderView v = tv(); if (v != null) { v.Navigate(p, true, null); v.FocusList(); } });
            }
            recent.Enabled = recent.DropDownItems.Count > 0;
            items.Add(recent);
        }

        void AddFavorite(FolderView v)
        {
            if (v == null || v.Path == null) return;
            string p = v.Path;
            foreach (Favorite f in AppSettings.Favorites)
                if (string.Equals(f.Path, p, StringComparison.OrdinalIgnoreCase)) { Ui.Info(this, "이미 즐겨찾기에 있습니다.\n" + p); return; }
            string name = InputBox.Show(this, "즐겨찾기 추가", "표시할 이름:", v.Title);
            if (name == null) return;
            AppSettings.Favorites.Add(new Favorite(name.Trim().Length == 0 ? v.Title : name.Trim(), p));
            AppSettings.Save();
        }

        void ShowFavorites()
        {
            using (FavoritesDialog d = new FavoritesDialog()) d.ShowDialog(this);
            AppSettings.Save();
        }

        void ShowSettings()
        {
            bool hidden = AppSettings.ShowHidden, sys = AppSettings.ShowSystem, handlers = AppSettings.UseHandlers;
            using (SettingsDialog d = new SettingsDialog())
            {
                if (d.ShowDialog(this) != DialogResult.OK) return;
            }
            if (hidden != AppSettings.ShowHidden || sys != AppSettings.ShowSystem)
                foreach (FolderView v in AllViews()) v.ApplySettings();
            if (handlers != AppSettings.UseHandlers)
            {
                PreviewHandlerHost.ClearCache();
                foreach (FolderView v in AllViews()) v.UpdatePreview(true);
            }
            UpdateToolStates();
            AppSettings.Save();
        }

        void ShowManual()
        {
            string p = System.IO.Path.Combine(System.IO.Path.GetDirectoryName(Application.ExecutablePath), "사용설명서.html");
            if (File.Exists(p)) Shell.Open(this, p);
            else Ui.Info(this, "사용설명서.html 파일이 프로그램 폴더에 없습니다.\n\n" + Shortcuts);
        }

        void ShowAbout()
        {
            Ui.Info(this, Program.AppName + " (QuadPane) v" + Program.Version + "\n\n" +
                "4분할 창 · 창마다 탭 · 탭마다 미리보기 창이 있는 파일 탐색기\n\n" +
                "© 2026 jkwoo. All rights reserved.\n" +
                "이 프로그램은 있는 그대로 제공되며, 사용으로 생긴 문제에 대해 책임지지 않습니다.\n\n" +
                "설정 폴더: " + AppSettings.DataDir);
        }

        const string Shortcuts =
            "창·탭\n" +
            "  Ctrl+T 새 탭   Ctrl+W 탭 닫기   Ctrl+Tab 다음 탭\n" +
            "  Ctrl+1~4 해당 창으로   F6 다음 창\n\n" +
            "이동\n" +
            "  Enter 열기   Backspace·Alt+↑ 상위 폴더\n" +
            "  Alt+← 뒤로   Alt+→ 앞으로   F5 새로 고침\n" +
            "  Ctrl+L·F4 주소 입력   Ctrl+F 필터   Ctrl+D 즐겨찾기 추가\n\n" +
            "파일\n" +
            "  Ctrl+C 복사   Ctrl+X 잘라내기   Ctrl+V 붙여넣기\n" +
            "  Del 휴지통   Shift+Del 완전히 삭제   F2 이름 바꾸기\n" +
            "  Ctrl+Shift+N 새 폴더   Ctrl+Shift+C 경로 복사   Alt+Enter 속성\n\n" +
            "미리보기\n" +
            "  Alt+P 현재 탭 미리보기 창 켜기/끄기";

        // ---------- 단축키 ----------
        static Control FocusedControl(Form f)
        {
            if (Native.IsWindows)
            {
                try
                {
                    IntPtr h = Native.GetFocus();
                    if (h != IntPtr.Zero) return Control.FromChildHandle(h);
                }
                catch { }
            }
            Control c = f.ActiveControl;
            while (c is ContainerControl && ((ContainerControl)c).ActiveControl != null) c = ((ContainerControl)c).ActiveControl;
            return c;
        }

        protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
        {
            FolderView v = ActiveView;
            PaneControl pane = Panes[Math.Max(0, activePane)];
            Control fc = FocusedControl(this);
            bool inText = fc is TextBoxBase || fc is ComboBox;
            bool inList = v != null && fc == v.List;
            switch (keyData)
            {
                case Keys.Control | Keys.T: NewTab(pane); return true;
                case Keys.Control | Keys.W: CloseTab(); return true;
                case Keys.Control | Keys.Tab: pane.NextTab(1); return true;
                case Keys.Control | Keys.Shift | Keys.Tab: pane.NextTab(-1); return true;
                case Keys.Control | Keys.D1: FocusPane(0); return true;
                case Keys.Control | Keys.D2: FocusPane(1); return true;
                case Keys.Control | Keys.D3: FocusPane(2); return true;
                case Keys.Control | Keys.D4: FocusPane(3); return true;
                case Keys.F6: FocusPane((activePane + 1) % VisiblePaneCount); return true;
                case Keys.Shift | Keys.F6: FocusPane((activePane - 1 + VisiblePaneCount) % VisiblePaneCount); return true;
                case Keys.F1: ShowManual(); return true;
            }
            if (v != null)
            {
                switch (keyData)
                {
                    case Keys.Alt | Keys.Left: v.GoBack(); return true;
                    case Keys.Alt | Keys.Right: v.GoForward(); return true;
                    case Keys.Alt | Keys.Up: v.GoUp(); return true;
                    case Keys.F5: v.Reload(true); return true;
                    case Keys.Alt | Keys.P: TogglePreviewActive(); return true;
                    case Keys.Control | Keys.L:
                    case Keys.Alt | Keys.D:
                    case Keys.F4: v.FocusAddress(); return true;
                    case Keys.Control | Keys.F:
                    case Keys.Control | Keys.E: v.FocusFilter(); return true;
                    case Keys.Control | Keys.D: AddFavorite(v); return true;
                }
                if (!inText)
                {
                    switch (keyData)
                    {
                        case Keys.Control | Keys.Shift | Keys.N: v.NewFolder(); return true;
                        case Keys.Control | Keys.Shift | Keys.C: v.CopyPath(); return true;
                    }
                }
                if (inList)
                {
                    switch (keyData)
                    {
                        case Keys.Enter: v.OpenSelected(); return true;
                        case Keys.Back: v.GoUp(); return true;
                        case Keys.Delete: v.DeleteSel(false); return true;
                        case Keys.Shift | Keys.Delete: v.DeleteSel(true); return true;
                        case Keys.F2: v.BeginRename(); return true;
                        case Keys.Control | Keys.C: v.CopySel(false); return true;
                        case Keys.Control | Keys.X: v.CopySel(true); return true;
                        case Keys.Control | Keys.V: v.Paste(); return true;
                        case Keys.Control | Keys.A: v.SelectAll(); return true;
                        case Keys.Alt | Keys.Enter: v.ShowProperties(); return true;
                        case Keys.Apps:
                        case Keys.Shift | Keys.F10: v.ShowContextMenuForSelection(); return true;
                    }
                }
            }
            return base.ProcessCmdKey(ref msg, keyData);
        }

        // ---------- 시작 · 종료 ----------
        protected override void OnShown(EventArgs e)
        {
            base.OnShown(e);
            ApplyRatios();
            foreach (FolderView v in AllViews()) if (v.Visible) v.UpdatePreview(true);
            if (startArgs.Length > 0 && !string.IsNullOrEmpty(startArgs[0]))
            {
                string p = FolderView.Normalize(startArgs[0]);
                if (p != null) OpenNewTab(Panes[activePane], p, true);
            }
            Panes[activePane].FocusList();
        }

        void SaveSession()
        {
            try
            {
                SaveRatios();
                for (int i = 0; i < 4; i++) AppSettings.Panes[i] = Panes[i].SaveState();
                AppSettings.ActivePane = activePane;
                AppSettings.Maximized = WindowState == FormWindowState.Maximized;
                AppSettings.Bounds = WindowState == FormWindowState.Normal ? Bounds : RestoreBounds;
                AppSettings.Save();
            }
            catch (Exception ex) { Program.Log(ex); }
        }

        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            base.OnFormClosing(e);
            if (e.Cancel) return;
            saveTimer.Stop();
            SaveSession();
            FileOps.Changed -= OnFilesChanged;
            foreach (FolderView v in AllViews()) { try { v.Preview.Suspend(); } catch { } }
        }
    }
}
