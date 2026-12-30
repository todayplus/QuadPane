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
        ToolStripButton tbHidden, tbTree;
        ToolStripSplitButton tbPreview;
        readonly Timer saveTimer;
        SearchForm searchForm;
        Workspace lastBefore;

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
            Ui.MenuFonts(menu.Items);
            Ui.MenuFonts(tools.Items);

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
            FolderColors.Changed += FolderColorsChanged;
            saveTimer = new Timer();
            saveTimer.Interval = 90000;
            saveTimer.Tick += delegate { if (WindowState != FormWindowState.Minimized) SaveSession(); };
            saveTimer.Start();
            // 자동 업데이트: 켜고 20초 뒤, 그다음 6시간마다
            updateTimer = new Timer();
            updateTimer.Interval = 20000;
            updateTimer.Tick += delegate
            {
                updateTimer.Interval = 6 * 3600 * 1000;
                if (AppSettings.AutoUpdate && Native.IsWindows) CheckUpdate(false);
            };
            updateTimer.Start();
        }

        // ---------- 자동 업데이트 ----------
        Timer updateTimer;
        string promptedVersion, noticedVersion;

        public void CheckUpdate(bool manual)
        {
            System.Threading.ThreadPool.QueueUserWorkItem(delegate
            {
                Updater.Result r = Updater.Run();
                Program.Post(delegate { UpdateDone(r, manual); });
            });
            if (manual) { FolderView v = ActiveView; if (v != null) v.ShowNotice("새 버전을 확인하는 중…", 5); }
        }

        void UpdateDone(Updater.Result r, bool manual)
        {
            if (IsDisposed) return;
            string ver = r.Release != null && r.Release.Version != null ? "v" + r.Release.Version : "";
            switch (r.State)
            {
                case Updater.State.Latest:
                    if (manual) Ui.Info(this, "지금 쓰는 v" + Program.Version + "이 최신 버전입니다.");
                    break;
                case Updater.State.Applied:
                case Updater.State.AlreadyApplied:
                    if (!manual && promptedVersion == ver) break;   // 한 번만 묻기
                    promptedVersion = ver;
                    string notes = Updater.Notes(r.Release, 600);
                    if (Ui.Ask(this, "새 버전 " + ver + "을 받아 두었습니다. (지금 v" + Program.Version + ")\n\n" +
                        (notes.Length > 0 ? "바뀐 점:\n" + notes + "\n\n" : "") +
                        "지금 다시 시작할까요? 열린 탭은 그대로 다시 열립니다.\n'아니요'를 누르면 다음에 켤 때 새 버전으로 실행됩니다."))
                        RestartForUpdate(r.Exe);
                    else
                    {
                        FolderView v = ActiveView;
                        if (v != null) v.ShowNotice("새 버전 " + ver + " 준비됨 — 다시 켜면 적용됩니다", 10);
                    }
                    break;
                case Updater.State.NotWritable:
                    if (!manual && noticedVersion == ver) break;
                    noticedVersion = ver;
                    if (Ui.Ask(this, "새 버전 " + ver + "이 나왔지만, 프로그램이 있는 폴더에 쓸 수 없어 자동으로 바꾸지 못했습니다.\n" +
                        Path.GetDirectoryName(r.Exe) + "\n\n설치 프로그램(QuadPane_Setup.exe)으로 설치하면 자동 업데이트가 됩니다.\n릴리스 페이지를 열까요?"))
                        try { System.Diagnostics.Process.Start(r.Release != null && r.Release.Page != null ? r.Release.Page : Updater.ReleasesPage); } catch { }
                    break;
                default:
                    if (manual) Ui.Error(this, "업데이트를 확인하지 못했습니다.\n\n" + r.Message);
                    break;
            }
        }

        // 정상 종료(탭 저장) 뒤 새 exe 실행
        void RestartForUpdate(string exe)
        {
            Program.RestartExe = exe;
            Close();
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
            m.Font = Ui.MenuFont;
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
            edit.DropDownOpening += delegate { paste.Enabled = FileOps.ClipboardCanPaste(); };
            edit.DropDownItems.AddRange(new ToolStripItem[] {
                Item("잘라내기", "Ctrl+X", delegate { WithView(delegate (FolderView v) { v.CopySel(true); }); }),
                Item("복사", "Ctrl+C", delegate { WithView(delegate (FolderView v) { v.CopySel(false); }); }),
                paste,
                Item("삭제 (휴지통)", "Del", delegate { WithView(delegate (FolderView v) { v.DeleteSel(false); }); }),
                Item("완전히 삭제", "Shift+Del", delegate { WithView(delegate (FolderView v) { v.DeleteSel(true); }); }),
                Item("이름 바꾸기", "F2", delegate { WithView(delegate (FolderView v) { v.BeginRename(); }); }),
                Item("이름 일괄 바꾸기...", "Ctrl+M", delegate { WithView(delegate (FolderView v) { v.BatchRename(); }); }),
                new ToolStripSeparator(),
                Item("모두 선택", "Ctrl+A", delegate { WithView(delegate (FolderView v) { v.SelectAll(); }); }),
                Item("선택 반전", null, delegate { WithView(delegate (FolderView v) { v.InvertSelection(); }); }),
                new ToolStripSeparator(),
                Item("이름 복사", null, delegate { WithView(delegate (FolderView v) { v.CopyName(); }); }),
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
            ToolStripMenuItem tr = Item("폴더 트리 (현재 탭)", "Ctrl+Shift+E", delegate { ToggleTreeActive(); });
            ToolStripMenuItem[] modes = {
                Item("자세히", null, delegate { WithView(delegate (FolderView v) { v.SetViewMode(0); }); }),
                Item("큰 아이콘", null, delegate { WithView(delegate (FolderView v) { v.SetViewMode(1); }); }),
                Item("목록", null, delegate { WithView(delegate (FolderView v) { v.SetViewMode(2); }); }),
                Item("미리 보기 그림 (썸네일)", null, delegate { WithView(delegate (FolderView v) { v.SetViewMode(3); }); })
            };
            ToolStripMenuItem tabW = new ToolStripMenuItem("탭 폭");
            tabW.DropDownItems.Add("-");
            tabW.DropDownOpening += delegate { FillTabWidthMenu(tabW); };
            ToolStripMenuItem fontM = new ToolStripMenuItem("글자 크기");
            fontM.DropDownItems.Add("-");
            fontM.DropDownOpening += delegate { FillFontMenu(fontM); };
            ToolStripMenuItem colorM = new ToolStripMenuItem("현재 폴더 색");
            colorM.DropDownItems.Add("-");
            colorM.DropDownOpening += delegate
            {
                colorM.DropDownItems.Clear();
                FolderView v = ActiveView;
                List<string> one = new List<string>();
                if (v != null && v.Path != null && v.Path != FolderView.PC && !Net.IsServerRoot(v.Path)) one.Add(v.Path);
                FolderColors.Fill(colorM.DropDownItems, one, this, FolderColorsChanged);
            };
            viewM.DropDownOpening += delegate
            {
                FolderView v = ActiveView;
                colorM.Enabled = v != null && v.Path != null && v.Path != FolderView.PC && !Net.IsServerRoot(v.Path);
                pv.Checked = v != null && v.PreviewOn;
                tr.Checked = v != null && v.TreeOn;
                hid.Checked = AppSettings.ShowHidden;
                for (int i = 0; i < 4; i++) modes[i].Checked = v != null && v.ViewMode == i;
                for (int i = 0; i < 6; i++) layoutItems[i].Checked = layout == i;
            };
            viewM.DropDownItems.AddRange(new ToolStripItem[] {
                lay,
                Item("창 크기 똑같이 나누기", null, delegate { Equalize(); }),
                new ToolStripSeparator(),
                pv,
                Item("모든 탭 미리보기 켜기", null, delegate { SetAllPreview(true); }),
                Item("모든 탭 미리보기 끄기", null, delegate { SetAllPreview(false); }),
                tr,
                new ToolStripSeparator(),
                modes[0], modes[1], modes[2], modes[3],
                new ToolStripSeparator(),
                hid,
                new ToolStripSeparator(),
                colorM, tabW, fontM,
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

            ToolStripMenuItem work = new ToolStripMenuItem("작업 공간(&W)");
            work.DropDownItems.Add("-");
            work.DropDownOpening += delegate { work.DropDownItems.Clear(); FillWorkspaceMenu(work.DropDownItems); };

            ToolStripMenuItem tool = new ToolStripMenuItem("도구(&T)");
            tool.DropDownItems.AddRange(new ToolStripItem[] {
                Item("검색 (파일 이름·본문)...", "Ctrl+Shift+F", delegate { OpenSearch(); }),
                Item("두 창 폴더 비교·맞추기...", "Shift+F2", delegate { OpenCompare(); }),
                Item("이름 일괄 바꾸기...", "Ctrl+M", delegate { WithView(delegate (FolderView v) { v.BatchRename(); }); }),
                new ToolStripSeparator(),
                Item("연결 앱 설정...", null, delegate { ShowApps(); }),
                Item("설정...", null, delegate { ShowSettings(); }),
                Item("설정 폴더 열기", null, delegate { Shell.ShowInExplorer(AppSettings.DataDir, false); })
            });

            ToolStripMenuItem help = new ToolStripMenuItem("도움말(&H)");
            help.DropDownItems.AddRange(new ToolStripItem[] {
                Item("사용설명서", "F1", delegate { ShowManual(); }),
                Item("단축키", null, delegate { Ui.Info(this, Shortcuts); }),
                new ToolStripSeparator(),
                Item("업데이트 확인", null, delegate { CheckUpdate(true); }),
                Item("멈춤·오류 기록 보기", null, delegate
                {
                    string f = Program.ProblemLog();
                    if (f == null) Ui.Info(this, "남은 멈춤·오류 기록이 없습니다.\n\n화면이 6초 넘게 멈추면(응답 없음) 그때 하던 일이 설정 폴더의 hang.log에 남습니다.");
                    else Shell.ShowInExplorer(f, true);
                }),
                Item(Program.AppName + " 정보", null, delegate { ShowAbout(); })
            });

            m.Items.AddRange(new ToolStripItem[] { file, edit, viewM, fav, work, tool, help });
            return m;
        }

        ToolStrip BuildTools()
        {
            ToolStrip t = new ToolStrip();
            t.Font = Ui.MenuFont;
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
            tbPreview = new ToolStripSplitButton("미리보기");
            tbPreview.ToolTipText = "현재 탭의 미리보기 창 켜기/끄기 (Alt+P)";
            tbPreview.ButtonClick += delegate { TogglePreviewActive(); };
            tbPreview.DropDownItems.Add("모든 탭 미리보기 켜기", null, delegate { SetAllPreview(true); });
            tbPreview.DropDownItems.Add("모든 탭 미리보기 끄기", null, delegate { SetAllPreview(false); });
            t.Items.Add(tbPreview);
            tbTree = new ToolStripButton("트리", null, delegate { ToggleTreeActive(); });
            tbTree.ToolTipText = "현재 탭의 폴더 트리 켜기/끄기 (Ctrl+Shift+E)";
            t.Items.Add(tbTree);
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
            t.Items.Add(new ToolStripSeparator());
            ToolStripDropDownButton ws = new ToolStripDropDownButton("작업 공간");
            ws.ToolTipText = "창 배치와 탭 구성을 이름 붙여 저장하고 불러오기";
            ws.DropDownItems.Add("-");
            ws.DropDownOpening += delegate { ws.DropDownItems.Clear(); FillWorkspaceMenu(ws.DropDownItems); };
            t.Items.Add(ws);
            ToolStripButton sr = new ToolStripButton("검색", null, delegate { OpenSearch(); });
            sr.ToolTipText = "파일 이름·본문 검색 (Ctrl+Shift+F)";
            t.Items.Add(sr);
            ToolStripButton cp = new ToolStripButton("폴더 비교", null, delegate { OpenCompare(); });
            cp.ToolTipText = "두 창의 폴더 비교·맞추기 (Shift+F2)";
            t.Items.Add(cp);
            ToolStripButton rn = new ToolStripButton("이름 일괄 바꾸기", null, delegate { WithView(delegate (FolderView v) { v.BatchRename(); }); });
            rn.ToolTipText = "고른 파일(또는 폴더 전체)의 이름을 규칙으로 바꾸기 (Ctrl+M)";
            t.Items.Add(rn);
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

        public void ApplyLayout(int l) { ApplyLayout(l, true); }

        void ApplyLayout(int l, bool saveCurrent)
        {
            if (l < 0 || l > 5) l = 5;
            if (saveCurrent) SaveRatios();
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
            if (tbPreview != null)
            {
                tbPreview.Text = v != null && v.PreviewOn ? "미리보기 ✓" : "미리보기";
                tbPreview.BackColor = v != null && v.PreviewOn ? Ui.AccentLight : Color.Transparent;
            }
            if (tbTree != null) tbTree.Checked = v != null && v.TreeOn;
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
            st.ViewMode = AppSettings.DefaultView;
            if (!AppSettings.NewTabSame || cur == null) st.Path = FolderView.PC;
            FolderView v = pane.AddTab(st, true, pane.ActiveIndex + 1);
            SetActivePane(pane);
            v.FocusList();
        }

        public void OpenNewTab(PaneControl pane, string path, bool activate)
        {
            FolderView cur = pane.ActiveView;
            TabState st = cur != null ? cur.GetState() : new TabState();
            st.ViewMode = AppSettings.DefaultView;
            st.Path = path;
            FolderView v = pane.AddTab(st, activate, pane.ActiveIndex + 1);
            if (activate) { SetActivePane(pane); v.FocusList(); }
        }

        void CloseTab()
        {
            PaneControl p = Panes[activePane];
            p.Close(p.ActiveIndex);
        }

        // 탭을 다른 창으로 옮김 (at: 들어갈 자리, -1이면 맨 뒤). 창의 마지막 탭이면 그 자리에 '내 PC' 탭을 남김
        public void MoveTabToPane(PaneControl from, int index, int target, int at)
        {
            if (target < 0 || target > 3 || Panes[target] == from) return;
            if (index < 0 || index >= from.Views.Count) return;
            if (from.Views.Count == 1)
            {
                TabState st = new TabState();
                st.ViewMode = AppSettings.DefaultView;
                st.Path = FolderView.PC;
                from.AddTab(st, false, 1);
            }
            FolderView v = from.Detach(index);
            if (v == null) return;
            Panes[target].Attach(v, true, at);
            SetActivePane(Panes[target]);
            v.FocusList();
        }

        // 탭을 끌어 다른 창 위에 있을 때: mode 0 표시 / 3 표시+가장자리 넘김 / 1 놓기 / 2 표시 지우기
        public bool TabDragTo(PaneControl from, int index, Point screen, int mode)
        {
            PaneControl target = null; int at = -1;
            if (mode != 2)
            {
                for (int i = 0; i < VisiblePaneCount; i++)
                {
                    PaneControl p = Panes[i];
                    if (p == from || !p.Visible) continue;
                    if (!p.RectangleToScreen(p.ClientRectangle).Contains(screen)) continue;
                    target = p;
                    Rectangle sr = p.Strip.RectangleToScreen(p.Strip.ClientRectangle);
                    sr.Inflate(0, Ui.S(6));
                    if (sr.Contains(screen))
                    {
                        Point c = p.Strip.PointToClient(screen);
                        if (mode == 3) p.Strip.EdgeScroll(c.X);
                        at = p.Strip.InsertIndexAt(c.X);
                    }
                    else at = p.Views.Count;   // 탭 줄이 아닌 곳(파일 목록 등)에 놓으면 맨 뒤
                    break;
                }
            }
            foreach (PaneControl p in Panes)
                p.Strip.DropMarker = p == target && (mode == 0 || mode == 3) ? at : -1;
            if (mode == 1 && target != null) MoveTabToPane(from, index, target.Index, at);
            return target != null;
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

        void ToggleTreeActive()
        {
            FolderView v = ActiveView;
            if (v != null) v.ToggleTree();
            UpdateToolStates();
        }

        public void ShowInActiveView(string pathOrFile)
        {
            FolderView v = ActiveView;
            if (v == null) return;
            v.Navigate(pathOrFile, true, null);
            Activate();
            v.FocusList();
        }

        public void ShowInNewTab(string pathOrFile)
        {
            OpenNewTab(Panes[activePane], pathOrFile, true);
            Activate();
        }

        void OpenSearch()
        {
            FolderView v = ActiveView;
            string start = v != null && v.Path != null && v.Path != FolderView.PC ? v.Path : Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);
            if (searchForm == null || searchForm.IsDisposed)
            {
                searchForm = new SearchForm(this, start);
                searchForm.Owner = this;
                searchForm.Show();
            }
            else
            {
                searchForm.SetLocation(start);
                if (searchForm.WindowState == FormWindowState.Minimized) searchForm.WindowState = FormWindowState.Normal;
                searchForm.Activate();
            }
        }

        void OpenCompare()
        {
            FolderView v = ActiveView;
            if (v == null || v.Path == null || v.Path == FolderView.PC) { Ui.Info(this, "폴더를 연 창에서 실행하세요. 지금 창이 왼쪽, 다른 창이 오른쪽이 됩니다."); return; }
            using (CompareForm f = new CompareForm(this, v.Path, OtherTargets(Panes[activePane]))) f.ShowDialog(this);
        }

        public void ShowApps()
        {
            using (AppsDialog d = new AppsDialog()) d.ShowDialog(this);
            AppSettings.Save();
        }

        // ---------- 작업 공간 ----------
        Workspace CaptureWorkspace(string name)
        {
            SaveRatios();
            Workspace w = new Workspace();
            w.Name = name;
            w.Layout = layout;
            w.ActivePane = activePane;
            w.Ratios = new List<double>(AppSettings.GetRatios(layout, splits.Count));
            for (int i = 0; i < 4; i++) w.Panes[i] = Panes[i].SaveState();
            return w;
        }

        void FillWorkspaceMenu(ToolStripItemCollection items)
        {
            items.Add(Item("지금 배치를 작업 공간으로 저장...", "Ctrl+Shift+S", delegate { SaveWorkspace(); }));
            ToolStripItem org = items.Add("작업 공간 정리...", null, delegate { ManageWorkspaces(); });
            org.Enabled = AppSettings.Workspaces.Count > 0;
            if (AppSettings.Workspaces.Count > 0)
            {
                items.Add(new ToolStripSeparator());
                foreach (Workspace w0 in AppSettings.Workspaces)
                {
                    Workspace w = w0;
                    int tabs = 0;
                    for (int i = 0; i < PaneCounts[Math.Max(0, Math.Min(5, w.Layout))]; i++) if (w.Panes[i] != null) tabs += w.Panes[i].Tabs.Count;
                    ToolStripItem it = items.Add(w.Name.Replace("&", "&&"), MainForm.LayoutIcon(w.Layout), delegate { LoadWorkspace(w); });
                    it.ToolTipText = LayoutNames[Math.Max(0, Math.Min(5, w.Layout))] + " · 탭 " + tabs + "개";
                }
            }
            if (lastBefore != null)
            {
                items.Add(new ToolStripSeparator());
                items.Add("되돌리기: 불러오기 전 배치로", null, delegate { Workspace b = lastBefore; lastBefore = null; ApplyWorkspace(b); });
            }
        }

        void SaveWorkspace()
        {
            FolderView v = ActiveView;
            string name = InputBox.Show(this, "작업 공간 저장", "작업 공간 이름 (예: SP26-144 OA 대응):", v != null ? v.Title : "");
            if (name == null || name.Trim().Length == 0) return;
            name = name.Trim();
            Workspace w = CaptureWorkspace(name);
            int at = AppSettings.Workspaces.FindIndex(delegate (Workspace x) { return string.Equals(x.Name, name, StringComparison.OrdinalIgnoreCase); });
            if (at >= 0)
            {
                if (!Ui.Ask(this, "'" + name + "' 작업 공간이 이미 있습니다. 지금 배치로 바꿀까요?")) return;
                AppSettings.Workspaces[at] = w;
            }
            else AppSettings.Workspaces.Add(w);
            AppSettings.Save();
        }

        void LoadWorkspace(Workspace w)
        {
            lastBefore = CaptureWorkspace("(불러오기 전 배치)");
            ApplyWorkspace(w);
        }

        void ApplyWorkspace(Workspace w)
        {
            SaveRatios();
            for (int i = 0; i < 4; i++) Panes[i].ReplaceTabs(w.Panes[i]);
            AppSettings.Ratios[w.Layout] = new List<double>(w.Ratios);
            ApplyLayout(w.Layout, false);
            activePane = -1;
            SetActivePane(Panes[Math.Max(0, Math.Min(VisiblePaneCount - 1, w.ActivePane))]);
            Panes[activePane].FocusList();
            UpdateTitle();
        }

        void ManageWorkspaces()
        {
            using (ListManagerDialog<Workspace> d = new ListManagerDialog<Workspace>("작업 공간 정리", AppSettings.Workspaces,
                new string[] { "이름", "창 배치", "탭" }, new int[] { 260, 200, 80 },
                delegate (Workspace w)
                {
                    int tabs = 0;
                    foreach (PaneState ps in w.Panes) if (ps != null) tabs += ps.Tabs.Count;
                    return new string[] { w.Name, LayoutNames[Math.Max(0, Math.Min(5, w.Layout))], tabs + "개" };
                },
                delegate (Workspace w) { return w.Name; },
                delegate (Workspace w, string n) { w.Name = n; }))
                d.ShowDialog(this);
            AppSettings.Save();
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
            RefreshTrees();
        }

        void ShowFavorites()
        {
            using (ListManagerDialog<Favorite> d = new ListManagerDialog<Favorite>("즐겨찾기 정리", AppSettings.Favorites,
                new string[] { "이름", "경로" }, new int[] { 170, 330 },
                delegate (Favorite f) { return new string[] { f.Name, f.Path }; },
                delegate (Favorite f) { return f.Name; },
                delegate (Favorite f, string n) { f.Name = n; }))
                d.ShowDialog(this);
            AppSettings.Save();
            RefreshTrees();
        }

        void RefreshTrees()
        {
            foreach (FolderView v in AllViews()) v.RefreshTree();
        }

        public void ShowSettings() { ShowSettings(0); }

        public void ShowSettings(int page)
        {
            bool hidden = AppSettings.ShowHidden, sys = AppSettings.ShowSystem, handlers = AppSettings.UseHandlers;
            string look = LookKey();
            using (SettingsDialog d = new SettingsDialog(page))
            {
                if (d.ShowDialog(this) != DialogResult.OK) return;
                if (d.ApplyViewToAll) foreach (FolderView v in AllViews()) v.SetViewMode(AppSettings.DefaultView);
                if (d.ColorsChanged) FolderColorsChanged();
            }
            if (hidden != AppSettings.ShowHidden || sys != AppSettings.ShowSystem)
            {
                foreach (FolderView v in AllViews()) v.ApplySettings();
                RefreshTrees();
            }
            if (handlers != AppSettings.UseHandlers)
            {
                PreviewHandlerHost.ClearCache();
                foreach (FolderView v in AllViews()) v.UpdatePreview(true);
            }
            if (look != LookKey()) ApplyLook();
            foreach (PaneControl p in Panes) p.RefreshTitles();
            UpdateToolStates();
            AppSettings.Save();
        }

        static string LookKey()
        {
            return string.Join("|", new string[] {
                AppSettings.TabFitText ? "1" : "0", AppSettings.TabMaxWidth.ToString(), AppSettings.TabMinWidth.ToString(),
                AppSettings.MenuFontSize.ToString(), AppSettings.TabFontSize.ToString(), AppSettings.ListFontSize.ToString() });
        }

        // ---------- 탭 폭 · 글자 크기 · 폴더 색 ----------
        static readonly int[][] TabWidthPresets = { new int[] { 260, 120 }, new int[] { 210, 96 }, new int[] { 150, 72 }, new int[] { 100, 48 } };
        static readonly string[] TabWidthNames = { "넓게", "보통", "좁게", "아주 좁게" };

        public ToolStripMenuItem TabWidthMenu()
        {
            ToolStripMenuItem m = new ToolStripMenuItem("탭 폭");
            FillTabWidthMenu(m);
            return m;
        }

        void FillTabWidthMenu(ToolStripMenuItem m)
        {
            m.DropDownItems.Clear();
            for (int i = 0; i < TabWidthPresets.Length; i++)
            {
                int[] pr = TabWidthPresets[i];
                ToolStripMenuItem it = new ToolStripMenuItem(TabWidthNames[i], null, delegate { SetTabWidth(pr[0], pr[1]); });
                it.Checked = AppSettings.TabMaxWidth == pr[0] && AppSettings.TabMinWidth == pr[1];
                m.DropDownItems.Add(it);
            }
            m.DropDownItems.Add(new ToolStripSeparator());
            ToolStripMenuItem fit = new ToolStripMenuItem("이름 길이에 맞추기", null, delegate
            {
                AppSettings.TabFitText = !AppSettings.TabFitText;
                ApplyTabLayout();
            });
            fit.Checked = AppSettings.TabFitText;
            m.DropDownItems.Add(fit);
            m.DropDownItems.Add(new ToolStripSeparator());
            ToolStripItem hint = m.DropDownItems.Add("탭 줄에서 Ctrl+마우스 휠로도 조절");
            hint.Enabled = false;
            m.DropDownItems.Add("직접 정하기...", null, delegate { ShowSettings(1); });
        }

        void SetTabWidth(int max, int min)
        {
            AppSettings.TabMaxWidth = max;
            AppSettings.TabMinWidth = min;
            AppSettings.ClampLook();
            ApplyTabLayout();
        }

        // 탭 줄에서 Ctrl+휠
        public void NudgeTabWidth(int dir)
        {
            AppSettings.TabMaxWidth += dir * 20;
            AppSettings.ClampLook();
            if (dir < 0 && AppSettings.TabMinWidth > AppSettings.TabMaxWidth - 20) AppSettings.TabMinWidth = Math.Max(AppSettings.TabWidthMin, AppSettings.TabMaxWidth - 20);
            AppSettings.ClampLook();
            ApplyTabLayout();
            FolderView v = ActiveView;
            if (v != null) v.ShowNotice("탭 폭: " + AppSettings.TabMinWidth + " ~ " + AppSettings.TabMaxWidth + " (Ctrl+휠로 조절)", 3);
        }

        void ApplyTabLayout()
        {
            foreach (PaneControl p in Panes) { p.Strip.ApplyLook(); if (p.ActiveIndex >= 0) p.Strip.EnsureVisible(p.ActiveIndex); }
        }

        static readonly float[] FontPresets = { 8f, 9f, 10f, 11f, 12f, 14f };
        static readonly string[] FontPresetNames = { "작게", "보통", "조금 크게", "크게", "아주 크게", "가장 크게" };

        void FillFontMenu(ToolStripMenuItem m)
        {
            m.DropDownItems.Clear();
            bool same = AppSettings.MenuFontSize == AppSettings.TabFontSize && AppSettings.TabFontSize == AppSettings.ListFontSize;
            for (int i = 0; i < FontPresets.Length; i++)
            {
                float pt = FontPresets[i];
                ToolStripMenuItem it = new ToolStripMenuItem(FontPresetNames[i] + "  (" + pt + "pt)", null, delegate
                {
                    AppSettings.MenuFontSize = AppSettings.TabFontSize = AppSettings.ListFontSize = pt;
                    AppSettings.ClampLook();
                    ApplyLook();
                    AppSettings.Save();
                });
                it.Checked = same && Math.Abs(AppSettings.MenuFontSize - pt) < 0.01f;
                m.DropDownItems.Add(it);
            }
            m.DropDownItems.Add(new ToolStripSeparator());
            ToolStripItem cur = m.DropDownItems.Add("지금: 메뉴 " + AppSettings.MenuFontSize + " · 탭 " + AppSettings.TabFontSize + " · 목록 " + AppSettings.ListFontSize + "pt");
            cur.Enabled = false;
            m.DropDownItems.Add("메뉴·탭·목록 따로 정하기...", null, delegate { ShowSettings(1); });
        }

        // 글자 크기·탭 폭을 모든 창에 다시 적용
        public void ApplyLook()
        {
            Ui.ApplyFontSettings();
            SuspendLayout();
            try
            {
                if (menu.Font != Ui.MenuFont) menu.Font = Ui.MenuFont;
                if (tools.Font != Ui.MenuFont) tools.Font = Ui.MenuFont;
                Ui.MenuFonts(menu.Items);
                Ui.MenuFonts(tools.Items);
                foreach (PaneControl p in Panes) p.Strip.ApplyLook();
                foreach (FolderView v in AllViews()) v.ApplyFonts();
            }
            finally { ResumeLayout(true); }
            ApplyTabLayout();
        }

        // 폴더 색을 바꾼 뒤: 탭 색·목록 아이콘·트리 다시 그림, 바로 저장
        public void FolderColorsChanged()
        {
            foreach (PaneControl p in Panes) p.RefreshTitles();
            foreach (FolderView v in AllViews()) v.ColorsChanged();
            SaveSession();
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
                "설정 폴더: " + AppSettings.DataDir + "\n" +
                "설치 위치: " + Path.GetDirectoryName(Updater.ExePath) + "\n" +
                "자동 업데이트: " + (AppSettings.AutoUpdate ? "켬" : "끔") + " (도움말 → 업데이트 확인)");
        }

        const string Shortcuts =
            "창·탭\n" +
            "  Ctrl+T 새 탭   Ctrl+W 탭 닫기   Ctrl+Tab 다음 탭\n" +
            "  Ctrl+1~4 해당 창으로   F6 다음 창\n\n" +
            "이동\n" +
            "  Enter 열기   Backspace·Alt+↑ 상위 폴더\n" +
            "  Alt+← 뒤로   Alt+→ 앞으로   F5 새로 고침\n" +
            "  Ctrl+L·Ctrl+G·F4 주소·사건번호 입력   Ctrl+F 필터   Ctrl+D 즐겨찾기 추가\n\n" +
            "파일\n" +
            "  Ctrl+C 복사   Ctrl+X 잘라내기   Ctrl+V 붙여넣기\n" +
            "  Del 휴지통   Shift+Del 완전히 삭제   F2 이름 바꾸기\n" +
            "  Ctrl+Shift+N 새 폴더   Ctrl+Shift+C 경로 복사   Alt+Enter 속성\n\n" +
            "도구\n" +
            "  Ctrl+Shift+F 검색   Shift+F2 두 창 폴더 비교   Ctrl+M 이름 일괄 바꾸기\n" +
            "  Ctrl+Shift+S 작업 공간 저장   Ctrl+Shift+E 폴더 트리\n\n" +
            "미리보기\n" +
            "  Alt+P 현재 탭 미리보기 창 켜기/끄기   Ctrl+V 캡처 그림을 png로 붙여넣기";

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
            if (v != null) v.HideTip();   // 단축키로 처리되는 키는 목록의 KeyDown이 불리지 않으므로 여기서 긴 이름 팝업을 숨김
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
                case Keys.Control | Keys.Shift | Keys.F: OpenSearch(); return true;
                case Keys.Control | Keys.Shift | Keys.S: SaveWorkspace(); return true;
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
                    case Keys.Control | Keys.Shift | Keys.E: ToggleTreeActive(); return true;
                    case Keys.Control | Keys.L:
                    case Keys.Control | Keys.G:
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
                        case Keys.Control | Keys.M: v.BatchRename(); return true;
                        case Keys.Shift | Keys.F2: OpenCompare(); return true;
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
            FolderColors.Changed -= FolderColorsChanged;
            foreach (FolderView v in AllViews()) { try { v.Preview.Suspend(); } catch { } }
        }
    }
}
