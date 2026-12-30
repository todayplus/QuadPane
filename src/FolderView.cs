using System;
using System.Collections.Generic;
using System.Collections.Specialized;
using System.Drawing;
using System.IO;
using System.Text.RegularExpressions;
using System.Threading;
using System.Windows.Forms;

namespace QuadPane
{
    class FileItem
    {
        public string Name, Path, Ext, Type, DriveFormat;
        public bool IsDir, IsDrive, Hidden;
        public long Size = -1, Free = -1, Total = -1;
        public DateTime Modified;
        public int Icon = -2;
    }

    // 시스템 아이콘 목록을 같이 쓰는 목록 (닫혀도 시스템 아이콘 목록을 지우지 않음)
    class ShareListView : ListView
    {
        protected override CreateParams CreateParams
        {
            get
            {
                CreateParams cp = base.CreateParams;
                cp.Style |= 0x40;   // LVS_SHAREIMAGELISTS
                return cp;
            }
        }

        // v1.4.1~v1.5.3은 윈도우 목록의 label tip(LVS_EX_LABELTIP)으로 긴 이름을 펼쳤으나,
        // 목록 내용이 바뀌는 순간(정렬·다시 읽기) 그 윈도우 툴팁 창 안에서 앱이 멈추는 일이 있어
        // v1.5.4부터는 QuadPane이 직접 그림 (LabelTip)
        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            ApplyImageLists();
            Native.ExplorerTheme(Handle);
        }

        protected virtual IntPtr SmallList { get { return Shell.SmallImageList; } }
        protected virtual IntPtr LargeList { get { return Shell.LargeImageList; } }

        public void ApplyImageLists()
        {
            if (!Native.IsWindows || !IsHandleCreated) return;
            try
            {
                Native.SendMessage(Handle, Native.LVM_SETIMAGELIST, (IntPtr)Native.LVSIL_SMALL, SmallList);
                if (LargeImageList == null) Native.SendMessage(Handle, Native.LVM_SETIMAGELIST, (IntPtr)Native.LVSIL_NORMAL, LargeList);
            }
            catch { }
        }
    }

    // 시스템 아이콘을 쓰는 가상 목록
    class FileListView : ShareListView
    {
        // 색 지정 폴더가 보이는 동안만 물들인 아이콘이 든 목록을 씀
        public bool UseMirror;
        protected override IntPtr SmallList { get { return UseMirror ? IconMirror.SmallHandle : Shell.SmallImageList; } }
        protected override IntPtr LargeList { get { return UseMirror ? IconMirror.LargeHandle : Shell.LargeImageList; } }

        // ---------- '목록' 보기의 칸 너비와 가로 스크롤 ----------
        // 윈도우 목록 보기는 가로 위치를 점(픽셀)으로 기억하고 스크롤은 칸 단위로 움직여서,
        // 오른쪽으로 넘겨 둔 채 칸 너비를 바꾸면 위치가 칸 경계와 어긋나 맨 왼쪽으로 가도 첫 칸이 잘림.
        // 그래서 너비를 바꾸기 전에 맨 앞으로 되돌리고, 어긋난 것이 보이면 바로잡음.
        public int ListWidth;

        // 정해 둔 너비를 다시 적용 (탭이 보일 때, 아이콘 목록을 바꾼 뒤 등)
        public void ReapplyListWidth()
        {
            if (ListWidth > 0) SetListWidth(ListWidth);
        }

        public void SetListWidth(int width)
        {
            ListWidth = width;
            if (!Native.IsWindows || !IsHandleCreated || View != View.List) return;
            try
            {
                int cur = (int)Native.SendMessage(Handle, Native.LVM_GETCOLUMNWIDTH, IntPtr.Zero, IntPtr.Zero);
                if (cur != width)
                {
                    int keep = -1;
                    if (VirtualListSize > 0 && ListOffset() > 0)
                    {
                        try { if (TopItem != null) keep = TopItem.Index; } catch { }
                        EnsureVisible(0);   // 옛 너비 기준으로 맨 앞으로
                    }
                    Native.SendMessage(Handle, Native.LVM_SETCOLUMNWIDTH, IntPtr.Zero, (IntPtr)width);
                    if (keep > 0 && keep < VirtualListSize) EnsureVisible(keep);   // 보던 곳 근처로
                }
            }
            catch (Exception ex) { Program.Log(ex); }
            FixListOrigin();
        }

        // 첫 항목이 화면 왼쪽에서 몇 점 밀려 있는지 (맨 앞이면 0)
        int ListOffset()
        {
            try { return VirtualListSize > 0 ? -GetItemRect(0, ItemBoundsPortion.Entire).Left : 0; }
            catch { return 0; }
        }

        // 첫 항목이 칸 경계가 아닌 곳에서 잘려 있음 (몇 점 차이는 여백으로 봄)
        bool Misaligned()
        {
            int off = ListOffset();
            if (off <= 0) return false;
            int w = (int)Native.SendMessage(Handle, Native.LVM_GETCOLUMNWIDTH, IntPtr.Zero, IntPtr.Zero);
            if (w <= 0) return false;
            int r = off % w, tol = Math.Max(4, (int)Math.Round(6 * Ui.Scale));
            return r > tol && r < w - tol;
        }

        bool fixing;
        DateTime lastRecreate = DateTime.MinValue;

        // 가로 위치가 칸 경계와 어긋났으면 맨 앞으로 되돌림
        public void FixListOrigin()
        {
            if (fixing || !Native.IsWindows || !IsHandleCreated || View != View.List || VirtualListSize == 0) return;
            fixing = true;
            try
            {
                if (!Misaligned()) return;
                EnsureVisible(0);
                if (!Misaligned()) return;
                // 보기 방식을 잠깐 바꿨다 돌려 위치를 처음으로 (화면 그리기는 멈춘 채)
                Native.SendMessage(Handle, Native.WM_SETREDRAW, IntPtr.Zero, IntPtr.Zero);
                try
                {
                    View = View.Details;
                    View = View.List;
                    if (ListWidth > 0) Native.SendMessage(Handle, Native.LVM_SETCOLUMNWIDTH, IntPtr.Zero, (IntPtr)ListWidth);
                    EnsureVisible(0);
                }
                finally
                {
                    Native.SendMessage(Handle, Native.WM_SETREDRAW, (IntPtr)1, IntPtr.Zero);
                    Invalidate();
                }
                if (!Misaligned()) return;
                // 그래도 어긋나 있으면 목록 창을 새로 만듦 (마지막 방법, 자주 하지 않음)
                if ((DateTime.Now - lastRecreate).TotalSeconds < 10) return;
                lastRecreate = DateTime.Now;
                Program.Log(new Exception("목록 가로 위치 어긋남 → 목록 다시 만들기 (" + ListOffset() + ")"));
                RecreateHandle();
            }
            catch (Exception ex) { Program.Log(ex); }
            finally { fixing = false; }
        }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            if (ListWidth > 0 && View == View.List && Native.IsWindows)
                try { Native.SendMessage(Handle, Native.LVM_SETCOLUMNWIDTH, IntPtr.Zero, (IntPtr)ListWidth); } catch { }
        }

        protected override void OnVisibleChanged(EventArgs e)
        {
            base.OnVisibleChanged(e);
            if (Visible) ReapplyListWidth();
        }

        // 휠(가운데 버튼) 클릭: 목록 컨트롤에 넘기지 않고 뗄 때 한 번 알림 (빨리 두 번 눌러 생기는 두 번 클릭 메시지도 한 번 누름으로)
        public event Action<Point, bool> MiddleClicked;
        public event Action Scrolled;
        const int WM_MBUTTONDOWN = 0x0207, WM_MBUTTONUP = 0x0208, WM_MBUTTONDBLCLK = 0x0209;
        bool midDown;

        protected override void WndProc(ref Message m)
        {
            if (m.Msg == WM_MBUTTONDOWN || m.Msg == WM_MBUTTONDBLCLK) { midDown = true; return; }
            if (m.Msg == WM_MBUTTONUP)
            {
                if (!midDown) return;
                midDown = false;
                long lp = (long)m.LParam;
                Point pt = new Point((short)(lp & 0xFFFF), (short)((lp >> 16) & 0xFFFF));
                if (ClientRectangle.Contains(pt) && MiddleClicked != null) MiddleClicked(pt, (Control.ModifierKeys & Keys.Control) != 0);
                return;
            }
            if ((m.Msg == 0x114 || m.Msg == 0x115) && Scrolled != null) Scrolled();   // WM_HSCROLL·WM_VSCROLL
            base.WndProc(ref m);
            // 가로 스크롤을 끝낸 뒤 첫 칸이 잘려 있으면 바로잡음 (스크롤바를 맨 왼쪽으로 끌었을 때 등)
            if (m.Msg == Native.WM_HSCROLL && ((int)(long)m.WParam & 0xFFFF) == Native.SB_ENDSCROLL && View == View.List && IsHandleCreated)
                BeginInvoke((MethodInvoker)FixListOrigin);
        }

        public FileListView()
        {
            DoubleBuffered = true;
            VirtualMode = true;
            View = View.Details;
            FullRowSelect = true;
            HideSelection = false;
            MultiSelect = true;
            AllowDrop = true;
            BorderStyle = BorderStyle.None;
            HeaderStyle = ColumnHeaderStyle.Clickable;
            AllowColumnReorder = true;
            LabelEdit = false;
        }

        public void SetItemStateBit(int index, uint bit, bool on)
        {
            if (!Native.IsWindows || !IsHandleCreated) return;
            try
            {
                Native.LVITEM it = new Native.LVITEM();
                it.mask = Native.LVIF_STATE;
                it.stateMask = bit;
                it.state = on ? bit : 0;
                Native.SendMessage(Handle, Native.LVM_SETITEMSTATE, (IntPtr)index, ref it);
            }
            catch { }
        }

        public void SetSortArrow(int col, bool asc)
        {
            if (!Native.IsWindows || !IsHandleCreated) return;
            try
            {
                IntPtr hdr = Native.SendMessage(Handle, Native.LVM_GETHEADER, IntPtr.Zero, IntPtr.Zero);
                for (int i = 0; i < Columns.Count; i++)
                {
                    Native.HDITEM h = new Native.HDITEM();
                    h.mask = Native.HDI_FORMAT;
                    Native.SendMessage(hdr, Native.HDM_GETITEMW, (IntPtr)i, ref h);
                    h.fmt &= ~(Native.HDF_SORTUP | Native.HDF_SORTDOWN);
                    if (i == col) h.fmt |= asc ? Native.HDF_SORTUP : Native.HDF_SORTDOWN;
                    Native.SendMessage(hdr, Native.HDM_SETITEMW, (IntPtr)i, ref h);
                }
            }
            catch { }
        }
    }

    // 탭 하나의 내용: 주소줄 + 파일 목록 + 미리보기 + 상태줄
    class FolderView : UserControl
    {
        public const string PC = "::PC";

        readonly MainForm main;
        public PaneControl Pane;
        string path;
        readonly List<string> back = new List<string>(), fwd = new List<string>();
        List<FileItem> all = new List<FileItem>(), view = new List<FileItem>();
        ListViewItem[] lvCache = new ListViewItem[0];
        int sortCol; bool sortAsc = true; int viewMode;
        string filter = "";
        bool previewOn = true; double previewRatio = 0.42;
        FileSystemWatcher watcher;
        bool dirty, loading;
        string loadingPath;   // 불러오는 중인 폴더 (GoUp 기준)
        readonly System.Windows.Forms.Timer refreshTimer, previewTimer, filterTimer, refocusTimer;
        string pendingSelect; bool pendingRename;
        int loadGen;
        string loadError;
        long freeSpace = -1;
        DateTime lastListUse;
        bool suppressFilter;

        readonly Panel nav, status;
        readonly IconButton bBack, bFwd, bUp, bRefresh, bFav, bView, bPreview, bTree;
        readonly Panel treePanel, body;
        readonly Splitter treeSplitter;
        FolderTree tree;
        bool treeOn, treeDragging; int treeWidth = 220;
        // 미리 보기 그림(썸네일) 보기
        readonly ImageList thumbs;
        readonly Dictionary<string, int> thumbIdx = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        readonly Dictionary<string, int> viewIndex = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        readonly Stack<string> thumbQueue = new Stack<string>();
        readonly HashSet<string> thumbQueued = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        readonly object thumbLock = new object();
        Thread thumbThread;
        int thumbGen;
        List<ExternalApp> menuApps = new List<ExternalApp>();
        readonly ComboBox addr;
        readonly TextBox filterBox;
        readonly SplitContainer split;
        public readonly FileListView List;
        public readonly PreviewPane Preview;
        readonly Label stLeft, stRight;
        TextBox renameBox; FileItem renameItem;
        int dropHi = -1;
        int mirrorGen;

        public event EventHandler PathChanged;

        public string Path { get { return path; } }
        public bool PreviewOn { get { return previewOn; } }

        public string DisplayPath { get { return path == null ? "" : path == PC ? "내 PC" : path; } }

        public string Title
        {
            get
            {
                if (path == null) return "…";
                if (path == PC) return "내 PC";
                string n = System.IO.Path.GetFileName(path.TrimEnd('\\'));
                return string.IsNullOrEmpty(n) ? path : n;
            }
        }

        public FolderView(MainForm m)
        {
            main = m;
            BackColor = Color.White;

            // ---------- 주소줄 ----------
            nav = new Panel();
            nav.Dock = DockStyle.Top;
            nav.Height = Ui.S(34);
            nav.BackColor = Ui.NavBack;
            bBack = new IconButton(Ui.G("", "←"), "뒤로 (Alt+←)");
            bFwd = new IconButton(Ui.G("", "→"), "앞으로 (Alt+→)");
            bUp = new IconButton(Ui.G("", "↑"), "상위 폴더 (Backspace, Alt+↑)");
            bRefresh = new IconButton(Ui.G("", "⟳"), "새로 고침 (F5)");
            bFav = new IconButton(Ui.G("", "★"), "즐겨찾기 · 빠른 이동");
            bView = new IconButton(Ui.G("", "≡"), "보기 방식 · 정렬");
            bPreview = new IconButton(Ui.G("", "미리"), "미리보기 창 켜기/끄기 (Alt+P)");
            bTree = new IconButton(Ui.G("", "트리"), "폴더 트리 켜기/끄기 (Ctrl+Shift+E)");
            addr = new ComboBox();
            addr.DropDownStyle = ComboBoxStyle.DropDown;
            addr.Font = Ui.Font;
            addr.MaxDropDownItems = 20;
            try
            {
                addr.AutoCompleteMode = AutoCompleteMode.SuggestAppend;
                addr.AutoCompleteSource = AutoCompleteSource.FileSystemDirectories;
            }
            catch { }
            filterBox = new TextBox();
            filterBox.Font = Ui.Font;
            nav.Controls.AddRange(new Control[] { bBack, bFwd, bUp, bRefresh, addr, filterBox, bTree, bFav, bView, bPreview });
            new ToolTip().SetToolTip(addr, "폴더 경로를 입력하세요. 사건번호·폴더 이름 일부(예: SP26-144)를 넣으면\n설정한 사건 폴더 기준 위치에서 찾아갑니다. (Ctrl+L, Ctrl+G)");
            nav.Resize += delegate { LayoutNav(); };
            nav.Paint += delegate (object s, PaintEventArgs e) { using (Pen p = new Pen(Ui.Line)) e.Graphics.DrawLine(p, 0, nav.Height - 1, nav.Width, nav.Height - 1); };

            bBack.Click += delegate { GoBack(); FocusList(); };
            bFwd.Click += delegate { GoForward(); FocusList(); };
            bUp.Click += delegate { GoUp(); FocusList(); };
            bRefresh.Click += delegate { Reload(true); };
            bPreview.Click += delegate { TogglePreview(); };
            bTree.Click += delegate { ToggleTree(); };
            bFav.Click += delegate { ShowFavMenu(); };
            bView.Click += delegate { ShowViewMenu(bView, new Point(0, bView.Height)); };
            addr.KeyDown += AddrKeyDown;
            addr.DropDown += delegate { FillAddrDrop(); };
            // 칸 크기가 바뀌거나(창·분할선) 입력을 마치면 글자 위치를 다시 맞춤
            addr.SizeChanged += delegate { FitAddrScroll(); };
            addr.Leave += delegate { if (IsHandleCreated) BeginInvoke((MethodInvoker)FitAddrScroll); };
            addr.DropDownClosed += delegate { if (IsHandleCreated) BeginInvoke((MethodInvoker)FitAddrScroll); };
            addr.SelectionChangeCommitted += delegate
            {
                AddrItem it = addr.SelectedItem as AddrItem;
                if (it != null) BeginInvoke((MethodInvoker)delegate { Navigate(it.Path, true, null); FocusList(); });
            };
            filterBox.TextChanged += delegate { if (!suppressFilter) { filterTimer.Stop(); filterTimer.Start(); } };
            filterBox.KeyDown += delegate (object s, KeyEventArgs e)
            {
                if (e.KeyCode == Keys.Escape) { filterBox.Text = ""; FocusList(); e.SuppressKeyPress = true; }
                else if (e.KeyCode == Keys.Enter || e.KeyCode == Keys.Down) { ApplyFilterNow(); FocusList(); e.SuppressKeyPress = true; }
            };

            // ---------- 상태줄 ----------
            status = new Panel();
            status.Dock = DockStyle.Bottom;
            status.Height = Ui.S(22);
            status.BackColor = Ui.NavBack;
            status.Padding = new Padding(Ui.S(6), 0, Ui.S(6), 0);
            stLeft = new Label(); stLeft.Dock = DockStyle.Fill; stLeft.TextAlign = ContentAlignment.MiddleLeft; stLeft.ForeColor = Ui.SubText; stLeft.AutoEllipsis = true;
            stRight = new Label(); stRight.Dock = DockStyle.Right; stRight.AutoSize = false; stRight.Width = Ui.S(150); stRight.TextAlign = ContentAlignment.MiddleRight; stRight.ForeColor = Ui.SubText;
            status.Controls.Add(stLeft);
            status.Controls.Add(stRight);
            status.Paint += delegate (object s, PaintEventArgs e) { using (Pen p = new Pen(Ui.Line)) e.Graphics.DrawLine(p, 0, 0, status.Width, 0); };

            // ---------- 목록 + 미리보기 ----------
            split = new SplitContainer();
            split.Size = new Size(1000, 600);
            split.Orientation = Orientation.Vertical;
            split.SplitterWidth = Math.Max(4, Ui.S(5));
            split.Panel1MinSize = Ui.S(120);
            split.Panel2MinSize = Ui.S(120);
            split.SplitterDistance = 580;
            split.Dock = DockStyle.Fill;
            split.BackColor = Ui.Line;
            split.Panel1.BackColor = Color.White;
            split.Panel2.BackColor = Color.White;
            split.TabStop = false;
            split.SplitterMoved += delegate
            {
                if (previewOn && !split.Panel2Collapsed && split.Width > Ui.S(300))
                    previewRatio = Math.Max(0.1, Math.Min(0.85, 1.0 - (double)split.SplitterDistance / split.Width));
            };
            split.Resize += delegate { if (previewOn && !applyingSplit) ApplyPreviewSplit(); };

            List = new FileListView();
            List.Dock = DockStyle.Fill;
            List.Font = Ui.ListFont;
            List.Columns.Add("이름", Ui.S(250));
            List.Columns.Add("수정한 날짜", Ui.S(132));
            List.Columns.Add("유형", Ui.S(110));
            ColumnHeader size = List.Columns.Add("크기", Ui.S(86));
            size.TextAlign = HorizontalAlignment.Right;
            split.Panel1.Controls.Add(List);

            Preview = new PreviewPane();
            Preview.Dock = DockStyle.Fill;
            Preview.HandlerLoaded += delegate { Refocus(); refocusTimer.Stop(); refocusTimer.Start(); };
            split.Panel2.Controls.Add(Preview);

            // 왼쪽 폴더 트리 영역 (켜고 끌 때 Visible만 바꿈)
            body = new Panel();
            body.Dock = DockStyle.Fill;
            body.BackColor = Color.White;
            treePanel = new Panel();
            treePanel.Dock = DockStyle.Left;
            treePanel.Width = Ui.S(220);
            treePanel.BackColor = Color.White;
            treePanel.Visible = false;
            treeSplitter = new Splitter();
            treeSplitter.Dock = DockStyle.Left;
            treeSplitter.Width = Math.Max(4, Ui.S(5));
            treeSplitter.BackColor = Ui.Line;
            treeSplitter.MinSize = Ui.S(80);
            treeSplitter.MinExtra = Ui.S(200);
            treeSplitter.Visible = false;
            // 사용자가 경계선을 끌었을 때만 폭을 기억 (창 크기 변화로 생긴 이동은 무시)
            treeSplitter.SplitterMoving += delegate { treeDragging = true; };
            treeSplitter.SplitterMoved += delegate
            {
                if (treeOn && treeDragging) treeWidth = Math.Max(80, (int)(treePanel.Width / Ui.Scale));
                treeDragging = false;
            };
            body.Controls.Add(split);
            body.Controls.Add(treeSplitter);
            body.Controls.Add(treePanel);
            body.Resize += delegate { FitTree(); };

            thumbs = new ImageList();
            thumbs.ColorDepth = ColorDepth.Depth32Bit;
            thumbs.ImageSize = new Size(ThumbSize, ThumbSize);
            // 그림 모음을 먼저 만들어 두면 Add가 그림을 바로 복사하므로, 넣은 뒤 원본을 지워도 안전함
            IntPtr thumbsHandle = thumbs.Handle;

            Controls.Add(body);
            Controls.Add(status);
            Controls.Add(nav);

            List.RetrieveVirtualItem += OnRetrieve;
            List.SearchForVirtualItem += OnSearch;
            List.ColumnClick += delegate (object s, ColumnClickEventArgs e) { SortBy(e.Column); };
            List.SelectedIndexChanged += delegate { OnSelChanged(); };
            List.VirtualItemsSelectionRangeChanged += delegate { OnSelChanged(); };
            List.MouseDoubleClick += OnListDoubleClick;
            List.MouseUp += OnListMouseUp;
            List.MiddleClicked += delegate (Point pt, bool ctrl) { lastListUse = DateTime.Now; ListMiddleClick(pt, ctrl); };
            List.MouseDown += delegate { lastListUse = DateTime.Now; CommitRename(true); HideLabelTip(); };
            List.KeyDown += delegate { lastListUse = DateTime.Now; HideLabelTip(); };
            List.MouseWheel += delegate { CommitRename(true); HideLabelTip(); };
            List.MouseMove += delegate (object s, MouseEventArgs e) { TrackLabelTip(e.Location); };
            // 팝업이 목록 위에 뜨면서 생기는 '나감'은 무시 (마우스가 정말 목록 밖으로 나갔을 때만 숨김)
            List.MouseLeave += delegate
            {
                if (LabelTipTest) return;
                try { if (List.ClientRectangle.Contains(List.PointToClient(Cursor.Position))) return; } catch { }
                HideLabelTip();
            };
            List.Scrolled += HideLabelTip;
            labelTimer.Interval = 450;
            labelTimer.Tick += delegate { labelTimer.Stop(); ShowLabelTip(); };
            List.ItemDrag += OnItemDrag;
            List.DragEnter += OnListDragOver;
            List.DragOver += OnListDragOver;
            List.DragLeave += delegate { SetDropHi(-1); };
            List.DragDrop += OnListDrop;

            refreshTimer = new System.Windows.Forms.Timer(); refreshTimer.Interval = 450;
            refreshTimer.Tick += delegate { refreshTimer.Stop(); if (dirty && Visible && !loading) Reload(true); };
            previewTimer = new System.Windows.Forms.Timer(); previewTimer.Interval = Math.Max(50, AppSettings.PreviewDelay);
            previewTimer.Tick += delegate { previewTimer.Stop(); UpdateStatus(); UpdatePreview(false); };
            filterTimer = new System.Windows.Forms.Timer(); filterTimer.Interval = 180;
            filterTimer.Tick += delegate { filterTimer.Stop(); ApplyFilterNow(); };
            refocusTimer = new System.Windows.Forms.Timer(); refocusTimer.Interval = 400;
            refocusTimer.Tick += delegate { refocusTimer.Stop(); Refocus(); };

            LayoutNav();
            UpdateNavButtons();
        }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            Native.SetCue(filterBox, "필터 (예: *.pdf)");
        }

        void LayoutNav()
        {
            int h = nav.Height - 1, bw = bBack.Width, bh = bBack.Height;
            int y = (h - bh) / 2, x = Ui.S(3);
            foreach (IconButton b in new IconButton[] { bBack, bFwd, bUp, bRefresh }) { b.Location = new Point(x, y); x += bw; }
            int right = nav.Width - Ui.S(3);
            foreach (IconButton b in new IconButton[] { bPreview, bView, bFav, bTree }) { right -= bw; b.Location = new Point(right, y); }
            int fw = nav.Width > Ui.S(560) ? Ui.S(140) : nav.Width > Ui.S(420) ? Ui.S(96) : 0;
            filterBox.Visible = fw > 0;
            if (fw > 0)
            {
                right -= fw + Ui.S(4);
                filterBox.SetBounds(right, (h - filterBox.Height) / 2, fw, filterBox.Height);
            }
            int aw = Math.Max(Ui.S(60), right - Ui.S(4) - (x + Ui.S(4)));
            addr.SetBounds(x + Ui.S(4), (h - addr.Height) / 2, aw, addr.Height);
        }

        // ---------- 상태 저장·복원 ----------
        public TabState GetState()
        {
            TabState t = new TabState();
            t.Path = path ?? loadingPath ?? PC;
            t.Preview = previewOn;
            t.PreviewRatio = previewRatio;
            t.SortCol = sortCol;
            t.SortAsc = sortAsc;
            t.ViewMode = viewMode;
            t.ColWidths = new int[List.Columns.Count];
            for (int i = 0; i < List.Columns.Count; i++) t.ColWidths[i] = List.Columns[i].Width;
            t.Tree = treeOn;
            t.TreeWidth = treeWidth;
            return t;
        }

        public void ApplyState(TabState t)
        {
            if (t == null) t = new TabState();
            sortCol = Math.Max(0, Math.Min(3, t.SortCol));
            sortAsc = t.SortAsc;
            previewOn = t.Preview;
            previewRatio = t.PreviewRatio;
            if (t.ColWidths != null)
                for (int i = 0; i < t.ColWidths.Length && i < List.Columns.Count; i++)
                    if (t.ColWidths[i] > 10) List.Columns[i].Width = t.ColWidths[i];
            SetViewMode(t.ViewMode);
            ApplyPreviewSplit();
            treeWidth = Math.Max(80, t.TreeWidth);
            if (t.Tree) SetTree(true);
            string p = t.Path;
            if (string.IsNullOrEmpty(p)) p = PC;
            Navigate(p, false, null);
        }

        // ---------- 이동 ----------
        public static string Normalize(string p)
        {
            if (p == null) return null;
            p = Net.FixSlashes(p.Trim().Trim('"').Trim());
            if (p.Length == 0) return null;
            if (p == PC || p == "내 PC" || p == "내 컴퓨터" || string.Equals(p, "This PC", StringComparison.OrdinalIgnoreCase)) return PC;
            p = Environment.ExpandEnvironmentVariables(p);
            if (p.StartsWith("shell:", StringComparison.OrdinalIgnoreCase))
            {
                string k = p.Substring(6).ToLowerInvariant();
                if (k == "desktop") p = Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);
                else if (k == "downloads") p = Shell.Downloads;
                else if (k == "personal" || k == "documents") p = Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);
                else if (k == "my pictures" || k == "pictures") p = Environment.GetFolderPath(Environment.SpecialFolder.MyPictures);
                else if (k == "mycomputerfolder") return PC;
                else return null;
            }
            if (p.StartsWith("file:", StringComparison.OrdinalIgnoreCase)) { try { p = new Uri(p).LocalPath; } catch { return null; } }
            if (p.Length == 2 && p[1] == ':') p += "\\";
            if (Net.IsServerRoot(p)) return @"\\" + Net.Server(p);   // \\서버 → 공유 목록
            try { p = System.IO.Path.GetFullPath(p); } catch { return null; }
            if (p.Length > 3 && p.EndsWith("\\") && !p.StartsWith("\\\\")) p = p.TrimEnd('\\');
            return p;
        }

        static bool Same(string a, string b) { return string.Equals(a, b, StringComparison.OrdinalIgnoreCase); }

        public void Navigate(string target, bool addHistory, string select)
        {
            UiWatch.Doing("폴더 열기: " + target);
            target = Net.FixSlashes(target);
            string raw = (target ?? "").Trim().Trim('"').Trim();
            if (Normalize(raw) != PC && CaseFinder.LooksLikeQuery(raw))
            {
                // 지금 폴더 안의 이름이면 그리로, 아니면 사건 폴더 기준 위치에서 찾기
                if (path != null && path != PC)
                {
                    string rel = System.IO.Path.Combine(path, raw);
                    if (Directory.Exists(rel) || File.Exists(rel)) { target = rel; raw = null; }
                }
                if (raw != null) { FindCase(raw); return; }
            }
            string np = Normalize(target);
            if (np == null) { Ui.Error(FindForm(), "경로를 찾을 수 없습니다.\n" + target); UpdateAddress(true); return; }
            if (Net.IsUnc(np)) { NavigateUnc(np, addHistory, select, false); return; }
            if (np != PC && !Directory.Exists(np))
            {
                if (File.Exists(np))
                {
                    select = System.IO.Path.GetFileName(np);
                    np = System.IO.Path.GetDirectoryName(np);
                }
                else if (path == null)
                {
                    np = PC;   // 저장된 폴더가 사라졌으면 내 PC로
                }
                else
                {
                    Ui.Error(FindForm(), "폴더를 찾을 수 없습니다.\n" + np);
                    UpdateAddress(true);
                    return;
                }
            }
            Commit(np, addHistory, select);
        }

        void Commit(string np, bool addHistory, string select)
        {
            if (path != null && !Same(path, np))
            {
                if (addHistory)
                {
                    back.Add(path);
                    if (back.Count > 60) back.RemoveAt(0);
                    fwd.Clear();
                }
            }
            CommitRename(false);
            pendingSelect = select;
            StartLoad(np);
        }

        // 내부 서버(\\서버\공유): 닿는지 백그라운드에서 확인하고, 로그인이 필요하면 윈도우 로그인 창을 띄움
        int uncGen;
        void NavigateUnc(string np, bool addHistory, string select, bool afterLogin)
        {
            int g = ++uncGen;
            bool startup = path == null;
            stLeft.Text = np + (afterLogin ? " 다시 확인하는 중..." : " 연결하는 중...");
            Cursor = Cursors.AppStarting;
            ThreadPool.QueueUserWorkItem(delegate
            {
                int code = 3;
                bool isFile = false;
                try
                {
                    code = Net.Probe(np);
                    isFile = code == 0 && !Net.IsServerRoot(np) && Net.IsFileAt(np);
                }
                catch (Exception ex) { Program.Log(ex); }
                Program.Post(delegate
                {
                    if (IsDisposed || g != uncGen) return;
                    Cursor = Cursors.Default;
                    if (code == 0)
                    {
                        string dest = np, sel = select;
                        if (isFile) { sel = System.IO.Path.GetFileName(np); dest = System.IO.Path.GetDirectoryName(np) ?? np; }
                        Commit(dest, addHistory, sel);
                        return;
                    }
                    // 프로그램을 켤 때 복원하는 탭은 로그인 창 없이 경로만 두고 오류를 목록에 표시 (F5로 다시 연결)
                    if (startup) { Commit(np, false, null); return; }
                    if (!afterLogin && Net.NeedsLogin(code))
                    {
                        int c = Net.Connect(FindForm().Handle, np, false);
                        if (c == 0) { NavigateUnc(np, addHistory, select, true); return; }
                        if (c == 1223) { UpdateStatus(); UpdateAddress(true); return; }
                        code = c;
                    }
                    UpdateStatus();
                    UpdateAddress(true);
                    Ui.Error(FindForm(), "서버에 연결하지 못했습니다.\n" + np + "\n\n" + Net.ErrorText(code));
                });
            });
        }

        static List<FileItem> EnumShares(string server)
        {
            int err;
            List<Net.Share> shares = Net.Shares(Net.Server(server), out err);
            if (err != 0) throw new IOException(Net.ErrorText(err));
            List<FileItem> list = new List<FileItem>();
            foreach (Net.Share sh in shares)
            {
                FileItem it = new FileItem();
                it.Name = sh.Name; it.Path = sh.Path; it.IsDir = true; it.Ext = "";
                it.Type = sh.Remark.Length > 0 ? "공유 폴더 · " + sh.Remark : "공유 폴더";
                list.Add(it);
            }
            return list;
        }

        void FindCase(string q)
        {
            if (AppSettings.CaseRoots.Count == 0)
            {
                UpdateAddress(true);
                if (Ui.Ask(FindForm(), "'" + q + "'(으)로 폴더를 찾으려면 사건 폴더 기준 위치를 먼저 정해야 합니다.\n(예: D:\\사건, \\\\서버\\사건)\n\n지금 정할까요?"))
                    main.ShowSettings();
                return;
            }
            stLeft.Text = "'" + q + "' 찾는 중...";
            List<string> roots = new List<string>(AppSettings.CaseRoots);
            int depth = AppSettings.CaseDepth;
            ThreadPool.QueueUserWorkItem(delegate
            {
                List<string> res = null;
                try { res = CaseFinder.Find(roots, q, depth, 40, 300000); } catch (Exception ex) { Program.Log(ex); }
                Program.Post(delegate
                {
                    if (IsDisposed) return;
                    UpdateStatus();
                    if (res == null || res.Count == 0)
                    {
                        UpdateAddress(true);
                        Ui.Info(FindForm(), "'" + q + "'이(가) 들어간 폴더를 찾지 못했습니다.\n\n찾은 위치: " + string.Join(", ", roots.ToArray()) + " (하위 " + depth + "단계까지)\n도구 → 설정에서 기준 위치를 바꿀 수 있습니다.");
                    }
                    else if (res.Count == 1) { Navigate(res[0], true, null); FocusList(); }
                    else ShowCaseChoices(res);
                });
            });
        }

        void ShowCaseChoices(List<string> res)
        {
            ContextMenuStrip m = Ui.NewMenu();
            foreach (string r in res)
            {
                string p = r;
                string parent = System.IO.Path.GetDirectoryName(p) ?? "";
                ToolStripItem it = m.Items.Add(System.IO.Path.GetFileName(p) + "      " + parent, null, delegate { Navigate(p, true, null); FocusList(); });
                it.ToolTipText = p;
            }
            ShowAndDispose(m, addr.PointToScreen(new Point(0, addr.Height)));
            if (m.Items.Count > 0) m.Items[0].Select();
        }

        public void GoBack()
        {
            if (back.Count == 0) return;
            string p = back[back.Count - 1];
            back.RemoveAt(back.Count - 1);
            if (path != null) fwd.Add(path);
            string parent = (path != null && path != PC) ? System.IO.Path.GetDirectoryName(path) : null;
            pendingSelect = (parent != null && Same(parent.TrimEnd('\\'), p.TrimEnd('\\'))) ? System.IO.Path.GetFileName(path) : null;
            StartLoad(p);
        }

        public void GoForward()
        {
            if (fwd.Count == 0) return;
            string p = fwd[fwd.Count - 1];
            fwd.RemoveAt(fwd.Count - 1);
            if (path != null) back.Add(path);
            pendingSelect = null;
            StartLoad(p);
        }

        public void GoUp()
        {
            // 아직 불러오는 중이면 불러오는 폴더 기준으로 (휠 클릭·Backspace를 빨리 여러 번 눌러도 그만큼 올라감)
            string cur = loading && loadingPath != null ? loadingPath : path;
            if (cur == null || cur == PC) return;
            if (Net.IsServerRoot(cur)) { Navigate(PC, true, null); return; }
            if (Net.IsShareRoot(cur)) { Navigate(@"\\" + Net.Server(cur), true, cur.TrimEnd('\\')); return; }
            DirectoryInfo parent = null;
            try { parent = Directory.GetParent(cur); } catch { }
            if (parent == null) Navigate(PC, true, cur);
            else Navigate(parent.FullName, true, System.IO.Path.GetFileName(cur.TrimEnd('\\')));
        }

        public void Reload(bool keepSel)
        {
            if (path == null) return;
            if (loadError != null && Net.IsUnc(path)) { NavigateUnc(path, false, null, false); return; }   // 못 연 서버 폴더는 다시 연결(로그인)부터
            StartLoad(path);
        }

        public void MarkDirty()
        {
            if (IsDisposed) return;
            dirty = true;
            if (Visible && !loading && !refreshTimer.Enabled) refreshTimer.Start();
        }

        void StartLoad(string np)
        {
            int gen = ++loadGen;
            loading = true;
            loadingPath = np;
            if (!Same(np, path)) stLeft.Text = "불러오는 중...";
            bool showHidden = AppSettings.ShowHidden, showSystem = AppSettings.ShowSystem;
            ThreadPool.QueueUserWorkItem(delegate
            {
                List<FileItem> items = null; string err = null; long free = -1;
                try { items = np == PC ? EnumPC() : Net.IsServerRoot(np) ? EnumShares(np) : EnumDir(np, showHidden, showSystem); }
                catch (UnauthorizedAccessException) { err = "이 폴더를 열 권한이 없습니다."; }
                catch (Exception ex) { err = ex.Message; }
                try
                {
                    if (np != PC && np.Length >= 2 && np[1] == ':')
                    {
                        DriveInfo di = new DriveInfo(np.Substring(0, 1));
                        if (di.IsReady) free = di.AvailableFreeSpace;
                    }
                }
                catch { }
                Program.Post(delegate { if (gen == loadGen && !IsDisposed) ApplyLoad(np, items, err, free); });
            });
        }

        static List<FileItem> EnumDir(string p, bool showHidden, bool showSystem)
        {
            List<FileItem> list = new List<FileItem>();
            DirectoryInfo di = new DirectoryInfo(p);
            if (!di.Exists) throw new DirectoryNotFoundException("폴더가 없습니다: " + p);
            foreach (FileSystemInfo fi in di.EnumerateFileSystemInfos())
            {
                FileAttributes a;
                try { a = fi.Attributes; } catch { continue; }
                bool hidden = (a & FileAttributes.Hidden) != 0, system = (a & FileAttributes.System) != 0;
                if (hidden && system && !showSystem) continue;
                if (hidden && !showHidden) continue;
                FileItem it = new FileItem();
                it.Name = fi.Name;
                it.Path = fi.FullName;
                it.IsDir = (a & FileAttributes.Directory) != 0;
                it.Hidden = hidden;
                try { it.Modified = fi.LastWriteTime; } catch { }
                if (it.IsDir) it.Ext = "";
                else
                {
                    it.Ext = System.IO.Path.GetExtension(fi.Name);
                    try { it.Size = ((FileInfo)fi).Length; } catch { }
                }
                list.Add(it);
            }
            return list;
        }

        static List<FileItem> EnumPC()
        {
            List<FileItem> list = new List<FileItem>();
            string[][] special = {
                new string[] { "바탕 화면", Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory) },
                new string[] { "다운로드", Shell.Downloads },
                new string[] { "문서", Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments) },
                new string[] { "사진", Environment.GetFolderPath(Environment.SpecialFolder.MyPictures) },
                new string[] { "음악", Environment.GetFolderPath(Environment.SpecialFolder.MyMusic) },
                new string[] { "동영상", Environment.GetFolderPath(Environment.SpecialFolder.MyVideos) },
            };
            foreach (string[] s in special)
            {
                if (string.IsNullOrEmpty(s[1]) || !Directory.Exists(s[1])) continue;
                FileItem it = new FileItem();
                it.Name = s[0]; it.Path = s[1]; it.IsDir = true; it.Ext = ""; it.Type = "폴더";
                list.Add(it);
            }
            foreach (DriveInfo d in DriveInfo.GetDrives())
            {
                FileItem it = new FileItem();
                it.IsDrive = true; it.IsDir = true; it.Path = d.Name; it.Ext = "";
                switch (d.DriveType)
                {
                    case DriveType.Fixed: it.Type = "로컬 디스크"; break;
                    case DriveType.Removable: it.Type = "이동식 디스크"; break;
                    case DriveType.Network: it.Type = "네트워크 드라이브"; break;
                    case DriveType.CDRom: it.Type = "CD/DVD 드라이브"; break;
                    case DriveType.Ram: it.Type = "RAM 디스크"; break;
                    default: it.Type = "드라이브"; break;
                }
                try
                {
                    if (d.IsReady)
                    {
                        it.Free = d.AvailableFreeSpace; it.Total = d.TotalSize; it.DriveFormat = d.DriveFormat;
                    }
                }
                catch { }
                string dn = null;
                try { dn = Shell.DisplayName(d.Name); } catch { }
                if (string.IsNullOrEmpty(dn) || dn == d.Name) dn = it.Type + " (" + d.Name.TrimEnd('\\') + ")";
                it.Name = dn;
                list.Add(it);
            }
            // 열어 본 적 있거나 즐겨찾기·사건 위치에 있는 내부 서버
            foreach (string server in RecentServers())
            {
                FileItem it = new FileItem();
                it.Name = @"\\" + server; it.Path = @"\\" + server; it.IsDir = true; it.Ext = ""; it.Type = "네트워크 서버";
                list.Add(it);
            }
            return list;
        }

        static List<string> RecentServers()
        {
            List<string> paths = new List<string>();
            try
            {
                paths.AddRange(AppSettings.History.ToArray());
                foreach (Favorite f in AppSettings.Favorites.ToArray()) paths.Add(f.Path);
                paths.AddRange(AppSettings.CaseRoots.ToArray());
            }
            catch { }
            List<string> res = new List<string>();
            foreach (string p in paths)
            {
                string sv = Net.Server(Net.FixSlashes(p ?? ""));
                if (string.IsNullOrEmpty(sv)) continue;
                if (!res.Exists(delegate (string x) { return Same(x, sv); })) res.Add(sv);
                if (res.Count >= 12) break;
            }
            return res;
        }

        void ApplyLoad(string np, List<FileItem> items, string err, long free)
        {
            UiWatch.Doing("목록 채우기: " + np + " (" + (items == null ? 0 : items.Count) + "개" + (Same(np, path) ? ", 바뀐 내용 다시 읽음" : "") + ")");
            loading = false;
            loadingPath = null;
            bool samePath = Same(np, path);
            HashSet<string> sel = null; string focusPath = null; int top = -1;
            if (samePath)
            {
                sel = new HashSet<string>(SelectedPaths(), StringComparer.OrdinalIgnoreCase);
                FileItem f = FocusedAny();
                if (f != null) focusPath = f.Path;
                top = TopIndex();
            }
            else
            {
                AppSettings.AddHistory(np);
                if (filter != "") { suppressFilter = true; filterBox.Text = ""; suppressFilter = false; filter = ""; }
            }
            if (!samePath) ResetThumbs();
            path = np;
            loadError = err;
            freeSpace = free;
            all = items ?? new List<FileItem>();
            dirty = false;
            UpdateMirror(false);
            UpdateColumns();
            Rebuild();

            try { List.SelectedIndices.Clear(); } catch { }
            if (pendingSelect != null)
            {
                SelectBy(pendingSelect);
                pendingSelect = null;
            }
            else if (sel != null && sel.Count > 0)
            {
                for (int i = 0; i < view.Count; i++) if (sel.Contains(view[i].Path)) List.SelectedIndices.Add(i);
                if (focusPath != null) SetFocusIndex(IndexOfPath(focusPath));
            }
            else if (!samePath && view.Count > 0)
            {
                SetFocusIndex(0);
                try { List.EnsureVisible(0); } catch { }
            }
            if (samePath && top > 0) SetTop(top);

            UpdateAddress();
            UpdateNavButtons();
            UpdateStatus();
            SetupWatcher();
            if (!samePath && treeOn && tree != null) tree.SyncTo(path);
            if (!samePath && PathChanged != null) PathChanged(this, EventArgs.Empty);
            if (pendingRename) { pendingRename = false; BeginRename(); }
            UpdatePreview(false);
        }

        // ---------- 긴 이름 팝업 (이름이 잘린 항목 위에 마우스를 올리면 전체 이름을 그 자리에) ----------
        readonly System.Windows.Forms.Timer labelTimer = new System.Windows.Forms.Timer();
        LabelTip labelTip;
        internal static bool LabelTipTest;   // 시험용: 창 활성·마우스 위치 검사를 건너뜀 (평소 false)
        int labelIndex = -1;

        void TrackLabelTip(Point p)
        {
            if (viewMode != 0 && viewMode != 2) return;
            int i = -1;
            try
            {
                ListViewHitTestInfo h = List.HitTest(p);
                if (h != null && h.Item != null && (h.Location & ListViewHitTestLocations.Label) != 0) i = h.Item.Index;
            }
            catch { }
            if (i == labelIndex) return;
            HideLabelTip();
            labelIndex = i;
            if (i >= 0 && (MouseButtons & MouseButtons.Left) == 0) labelTimer.Start();
        }

        void ShowLabelTip()
        {
            int i = labelIndex;
            if (i < 0 || i >= view.Count || IsDisposed || !List.IsHandleCreated || !List.Visible) return;
            if ((Form.ActiveForm == null && !LabelTipTest) || renameItem != null) return;
            try
            {
                Rectangle r = List.GetItemRect(i, ItemBoundsPortion.Label);
                if (r.Width <= 0) return;
                Rectangle client = List.ClientRectangle;
                if (!LabelTipTest && !client.Contains(List.PointToClient(Cursor.Position))) return;
                string name = view[i].Name;
                Size ts = TextRenderer.MeasureText(name, List.Font, Size.Empty, TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine);
                int pad = Ui.S(3);
                // 잘리지 않았으면 띄우지 않음 (오른쪽이 목록 밖으로 나가 가려진 것도 잘린 것으로 봄)
                bool cut = ts.Width + pad * 2 > r.Width || r.Right > client.Right;
                if (!cut) return;
                if (labelTip == null || labelTip.IsDisposed)
                {
                    labelTip = new LabelTip();
                    labelTip.StillValid = delegate
                    {
                        return !IsDisposed && labelIndex >= 0 && renameItem == null && List.Visible && (LabelTipTest
                            || (Form.ActiveForm != null && List.ClientRectangle.Contains(List.PointToClient(Cursor.Position))));
                    };
                }
                Point at = List.PointToScreen(new Point(r.Left, r.Top));
                labelTip.ShowText(name, List.Font, new Rectangle(at.X, at.Y, ts.Width + pad * 2 + 2, r.Height));
            }
            catch { }
        }

        public void HideTip() { HideLabelTip(); }

        void HideLabelTip()
        {
            labelTimer.Stop();
            labelIndex = -1;
            if (labelTip != null && !labelTip.IsDisposed && labelTip.Visible) labelTip.Hide();
        }

        void Rebuild()
        {
            HideLabelTip();
            List<FileItem> v;
            if (filter.Length > 0)
            {
                Regex re = null;
                if (filter.IndexOfAny(new char[] { '*', '?' }) >= 0)
                {
                    try { re = new Regex("^" + Regex.Escape(filter).Replace("\\*", ".*").Replace("\\?", ".") + "$", RegexOptions.IgnoreCase); } catch { }
                }
                string f = filter;
                v = all.FindAll(delegate (FileItem x)
                {
                    if (re != null) return re.IsMatch(x.Name);
                    return x.Name.IndexOf(f, StringComparison.OrdinalIgnoreCase) >= 0;
                });
            }
            else v = new List<FileItem>(all);
            if (path != PC) v.Sort(Compare);
            view = v;
            lvCache = new ListViewItem[v.Count];
            viewIndex.Clear();
            for (int i = 0; i < v.Count; i++) viewIndex[v[i].Path] = i;
            try { List.VirtualListSize = v.Count; } catch (Exception ex) { Program.Log(ex); }
            UpdateListWidth();
            List.Invalidate();
        }

        // '목록' 보기에서 칸 너비를 가장 긴 이름에 맞춤 (가상 목록은 스스로 재지 못해 이름이 잘림)
        // '목록' 보기 칸 너비 = 가장 긴 이름에 맞춤.
        // 목록 창이 아직 없을 때(뒤쪽 탭, 켤 때 되살린 탭)도 계산해 두고, 창이 만들어질 때 적용함
        void UpdateListWidth()
        {
            if (viewMode != 2) return;
            try
            {
                int max = 0, n = view.Count;
                int step = Math.Max(1, n / 3000);
                for (int i = 0; i < n; i += step)
                {
                    int w = TextRenderer.MeasureText(view[i].Name, List.Font, Size.Empty, TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine).Width;
                    if (w > max) max = w;
                }
                int width = Math.Max(Ui.S(120), Math.Min(Ui.S(460), max + Ui.S(34)));
                List.SetListWidth(width);
            }
            catch (Exception ex) { Program.Log(ex); }
        }

        public static int NameCmp(string a, string b)
        {
            if (Native.IsWindows) { try { return Native.StrCmpLogicalW(a, b); } catch { } }
            return string.Compare(a, b, StringComparison.CurrentCultureIgnoreCase);
        }

        int Compare(FileItem a, FileItem b)
        {
            if (a.IsDir != b.IsDir) return a.IsDir ? -1 : 1;
            int r = 0;
            switch (sortCol)
            {
                case 1: r = a.Modified.CompareTo(b.Modified); break;
                case 2: r = string.Compare(TypeOf(a), TypeOf(b), StringComparison.CurrentCultureIgnoreCase); break;
                case 3: r = a.Size.CompareTo(b.Size); break;
                default: r = NameCmp(a.Name, b.Name); break;
            }
            if (r != 0) return sortAsc ? r : -r;
            return NameCmp(a.Name, b.Name);
        }

        static string TypeOf(FileItem f)
        {
            if (f.Type == null) f.Type = Shell.TypeName(f.Ext, f.IsDir);
            return f.Type;
        }

        // 아이콘: 종류별 아이콘은 바로, 파일마다 따로 읽어야 하는 것은 화면 스레드 밖에서 (IconLoader)
        int IconFor(FileItem f)
        {
            if (!Native.IsWindows && IconLoader.TestOverride == null) return -1;
            int idx;
            if (!Shell.IsPerFile(f.Path, f.IsDir, f.IsDrive)) return Shell.IconIndex(f.Path, f.IsDir, f.IsDrive);
            if (Shell.TryCachedIcon(f.Path, f.IsDir, f.IsDrive, out idx)) return idx;
            FileItem ff = f;
            IconLoader.Request(f.Path, f.IsDir, f.IsDrive, delegate (int real) { IconArrived(ff, real); });
            return Shell.GenericIcon(f.Path, f.IsDir, f.IsDrive);
        }

        void IconArrived(FileItem f, int real)
        {
            if (IsDisposed || real < 0 || real == f.Icon) return;
            f.Icon = real;
            int i;
            if (!viewIndex.TryGetValue(f.Path, out i) || i >= view.Count || view[i] != f) return;
            if (i < lvCache.Length) lvCache[i] = null;
            try { if (List.IsHandleCreated && viewMode != 3) List.RedrawItems(i, i, true); } catch { }
        }

        public void SortBy(int col)
        {
            UiWatch.Doing("정렬 바꾸기: " + path + " (" + col + "번 칸)");
            if (path == PC) return;
            if (col == sortCol) sortAsc = !sortAsc;
            else { sortCol = col; sortAsc = col == 0 || col == 2; }
            ResortKeepSelection();
        }

        void ResortKeepSelection()
        {
            HashSet<string> sel = new HashSet<string>(SelectedPaths(), StringComparer.OrdinalIgnoreCase);
            FileItem f = FocusedAny();
            Rebuild();
            try { List.SelectedIndices.Clear(); } catch { }
            for (int i = 0; i < view.Count; i++) if (sel.Contains(view[i].Path)) List.SelectedIndices.Add(i);
            if (f != null) { int i = IndexOfPath(f.Path); SetFocusIndex(i); if (i >= 0) try { List.EnsureVisible(i); } catch { } }
            UpdateColumns();
        }

        void UpdateColumns()
        {
            bool pc = path == PC;
            string[] h = pc ? new string[] { "이름", "사용 가능", "종류", "전체 크기" } : new string[] { "이름", "수정한 날짜", "유형", "크기" };
            for (int i = 0; i < 4; i++) if (List.Columns[i].Text != h[i]) List.Columns[i].Text = h[i];
            List.SetSortArrow(pc ? -1 : sortCol, sortAsc);
        }

        void ApplyFilterNow()
        {
            string f = filterBox.Text.Trim();
            if (f == filter) return;
            filter = f;
            Rebuild();
            if (view.Count > 0) SetFocusIndex(0);
            UpdateStatus();
            UpdatePreview(false);
        }

        // ---------- 가상 목록 ----------
        void OnRetrieve(object sender, RetrieveVirtualItemEventArgs e)
        {
            int i = e.ItemIndex;
            if (i < 0 || i >= view.Count) { e.Item = new ListViewItem(new string[] { "", "", "", "" }); return; }
            if (List.UseMirror && mirrorGen != IconMirror.Gen)
            {
                mirrorGen = IconMirror.Gen;
                lvCache = new ListViewItem[view.Count];
                try { List.Invalidate(); } catch { }
            }
            if (lvCache.Length != view.Count) lvCache = new ListViewItem[view.Count];
            ListViewItem li = lvCache[i];
            if (li == null)
            {
                FileItem f = view[i];
                int img;
                if (viewMode == 3) img = ThumbImage(f);
                else
                {
                    if (f.Icon == -2) f.Icon = IconFor(f);
                    img = f.Icon;
                    if (List.UseMirror) img = IconMirror.Map(f.Icon, f.IsDir && !f.IsDrive ? FolderColors.Get(f.Path) : Color.Empty);
                }
                li = new ListViewItem(f.Name, img);
                if (path == PC)
                {
                    li.SubItems.Add(f.IsDrive && f.Total > 0 ? Ui.Size(f.Free) : "");
                    li.SubItems.Add(TypeOf(f));
                    li.SubItems.Add(f.IsDrive && f.Total > 0 ? Ui.Size(f.Total) : "");
                }
                else
                {
                    li.SubItems.Add(Ui.Date(f.Modified));
                    li.SubItems.Add(TypeOf(f));
                    li.SubItems.Add(f.IsDir ? "" : Ui.SizeKB(f.Size));
                }
                if (f.Hidden) li.ForeColor = Color.FromArgb(135, 140, 148);
                if (f.IsDir && !List.UseMirror && viewMode != 3 && FolderColors.Map.Count > 0)
                {
                    // 아이콘을 물들일 수 없을 때는 이름 글자색으로 표시
                    Color fc = FolderColors.Get(f.Path);
                    if (!fc.IsEmpty) li.ForeColor = FolderColors.TextColor(fc);
                }
                lvCache[i] = li;
            }
            e.Item = li;
        }

        void OnSearch(object sender, SearchForVirtualItemEventArgs e)
        {
            string t = e.Text;
            if (string.IsNullOrEmpty(t) || view.Count == 0) return;
            int start = Math.Max(0, e.StartIndex);
            for (int k = 0; k < view.Count; k++)
            {
                int idx = (start + k) % view.Count;
                if (view[idx].Name.StartsWith(t, StringComparison.OrdinalIgnoreCase)) { e.Index = idx; return; }
            }
        }

        // ---------- 선택 ----------
        public List<FileItem> SelectedItems()
        {
            List<FileItem> l = new List<FileItem>();
            try { foreach (int i in List.SelectedIndices) if (i >= 0 && i < view.Count) l.Add(view[i]); } catch { }
            return l;
        }

        public string[] SelectedPaths()
        {
            List<FileItem> s = SelectedItems();
            string[] a = new string[s.Count];
            for (int i = 0; i < a.Length; i++) a[i] = s[i].Path;
            return a;
        }

        FileItem FocusedAny()
        {
            try
            {
                ListViewItem fi = List.FocusedItem;
                if (fi != null && fi.Index >= 0 && fi.Index < view.Count) return view[fi.Index];
            }
            catch { }
            return null;
        }

        // 미리보기 대상: 선택된 항목 중 포커스가 있는 것
        public FileItem Current()
        {
            try
            {
                if (List.SelectedIndices.Count == 0) return null;
                ListViewItem fi = List.FocusedItem;
                if (fi != null && fi.Index >= 0 && fi.Index < view.Count && List.SelectedIndices.Contains(fi.Index)) return view[fi.Index];
                int i = List.SelectedIndices[0];
                return i < view.Count ? view[i] : null;
            }
            catch { return null; }
        }

        int IndexOfPath(string p)
        {
            for (int i = 0; i < view.Count; i++) if (Same(view[i].Path, p)) return i;
            return -1;
        }

        void SelectBy(string nameOrPath)
        {
            int idx = -1;
            for (int i = 0; i < view.Count; i++)
                if (Same(view[i].Name, nameOrPath) || Same(view[i].Path, nameOrPath)) { idx = i; break; }
            if (idx < 0) { if (view.Count > 0) SetFocusIndex(0); return; }
            List.SelectedIndices.Add(idx);
            SetFocusIndex(idx);
            try { List.EnsureVisible(idx); } catch { }
        }

        void SetFocusIndex(int i)
        {
            if (i < 0 || i >= view.Count) return;
            try { List.FocusedItem = List.Items[i]; } catch { }
        }

        int TopIndex()
        {
            try { if (List.View == View.Details && List.TopItem != null) return List.TopItem.Index; } catch { }
            return -1;
        }

        void SetTop(int i)
        {
            if (i < 0 || i >= view.Count || List.View != View.Details) return;
            try { List.TopItem = List.Items[i]; } catch { }
        }

        public void SelectAll()
        {
            try { for (int i = 0; i < view.Count; i++) List.SelectedIndices.Add(i); } catch { }
            OnSelChanged();
        }

        public void InvertSelection()
        {
            try
            {
                HashSet<int> s = new HashSet<int>();
                foreach (int i in List.SelectedIndices) s.Add(i);
                List.SelectedIndices.Clear();
                for (int i = 0; i < view.Count; i++) if (!s.Contains(i)) List.SelectedIndices.Add(i);
            }
            catch { }
            OnSelChanged();
        }

        void OnSelChanged()
        {
            lastListUse = DateTime.Now;
            previewTimer.Interval = Math.Max(50, AppSettings.PreviewDelay);
            previewTimer.Stop();
            previewTimer.Start();
        }

        public void UpdatePreview(bool force)
        {
            if (!previewOn || !Visible) return;
            Preview.ShowItem(Current(), force);
        }

        void Refocus()
        {
            // 미리보기 처리기가 키보드 포커스를 가져가면 목록으로 되돌림 (방향키로 계속 넘겨 보기)
            if ((DateTime.Now - lastListUse).TotalSeconds < 4 && Preview.HostHasFocus) List.Focus();
        }

        // 상태줄에 잠깐 띄우는 알림 (메일 저장 결과 등)
        string notice; DateTime noticeUntil;
        public void ShowNotice(string s, int seconds)
        {
            notice = s;
            noticeUntil = DateTime.Now.AddSeconds(seconds);
            stLeft.Text = s;
        }

        void UpdateStatus()
        {
            if (loadError != null) { stLeft.Text = loadError; stRight.Text = ""; return; }
            if (notice != null && DateTime.Now < noticeUntil) { stLeft.Text = notice; return; }
            notice = null;
            string s = "항목 " + all.Count.ToString("#,0") + "개";
            if (filter.Length > 0) s += " · 필터 결과 " + view.Count.ToString("#,0") + "개";
            int sc = 0; long sz = 0; bool anyFile = false;
            try
            {
                sc = List.SelectedIndices.Count;
                if (sc > 0 && sc <= 200000)
                    foreach (int i in List.SelectedIndices)
                        if (i < view.Count && !view[i].IsDir) { sz += Math.Max(0, view[i].Size); anyFile = true; }
            }
            catch { }
            if (sc > 0) s += " · " + sc.ToString("#,0") + "개 선택" + (anyFile ? " (" + Ui.Size(sz) + ")" : "");
            stLeft.Text = s;
            stRight.Text = freeSpace >= 0 ? "여유 공간 " + Ui.Size(freeSpace) : "";
        }

        void UpdateAddress() { UpdateAddress(false); }

        void UpdateAddress(bool force)
        {
            if (force || !addr.Focused) addr.Text = DisplayPath;
            if (addr.Focused) { try { addr.SelectionStart = addr.Text.Length; } catch { } }
            else FitAddrScroll();
        }

        // 주소줄 글자 위치: 칸에 다 들어가면 맨 앞부터, 넘치면 끝(지금 폴더 이름)이 보이게.
        // 윈도우 입력 칸은 뒤로 밀린 위치를 기억해서, 좁을 때 밀린 채로 칸이 넓어지면 앞부분이 잘려 보였음
        void FitAddrScroll()
        {
            if (!addr.IsHandleCreated || addr.Focused || addr.DroppedDown) return;
            try
            {
                string t = addr.Text ?? "";
                int avail = addr.ClientSize.Width - SystemInformation.VerticalScrollBarWidth - Ui.S(8);
                bool over = TextRenderer.MeasureText(t, addr.Font, Size.Empty, TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine).Width > avail;
                CaretTo(0);                    // 먼저 맨 앞으로 (밀려 있던 위치 되돌림)
                if (over) CaretTo(t.Length);   // 넘치면 끝이 보이게
            }
            catch { }
        }

        void CaretTo(int pos)
        {
            addr.Select(pos, 0);
            if (!Native.IsWindows) return;
            IntPtr edit = Native.FindWindowEx(addr.Handle, IntPtr.Zero, "Edit", null);
            if (edit == IntPtr.Zero) return;
            Native.SendMessage(edit, Native.EM_SETSEL, (IntPtr)pos, (IntPtr)pos);
            Native.SendMessage(edit, Native.EM_SCROLLCARET, IntPtr.Zero, IntPtr.Zero);
        }

        void UpdateNavButtons()
        {
            bBack.Enabled = back.Count > 0;
            bFwd.Enabled = fwd.Count > 0;
            bUp.Enabled = path != null && path != PC;
            bPreview.Checked = previewOn;
            bTree.Checked = treeOn;
        }

        // ---------- 감시 (다른 프로그램이 바꾼 내용 자동 반영) ----------
        void SetupWatcher()
        {
            DisposeWatcher();
            if (path == null || path == PC) return;
            try
            {
                FileSystemWatcher w = new FileSystemWatcher(path);
                w.IncludeSubdirectories = false;
                w.NotifyFilter = NotifyFilters.FileName | NotifyFilters.DirectoryName | NotifyFilters.LastWrite | NotifyFilters.Size | NotifyFilters.Attributes;
                FileSystemEventHandler h = delegate { Program.Post(MarkDirty); };
                w.Created += h; w.Deleted += h; w.Changed += h;
                w.Renamed += delegate { Program.Post(MarkDirty); };
                w.Error += delegate { Program.Post(MarkDirty); };
                w.EnableRaisingEvents = true;
                watcher = w;
            }
            catch { watcher = null; }
        }

        void DisposeWatcher()
        {
            if (watcher != null)
            {
                try { watcher.EnableRaisingEvents = false; watcher.Dispose(); } catch { }
                watcher = null;
            }
        }

        protected override void OnVisibleChanged(EventArgs e)
        {
            base.OnVisibleChanged(e);
            if (Visible)
            {
                if (dirty && !loading) Reload(true);
                previewTimer.Stop();
                previewTimer.Start();
            }
            else
            {
                CommitRename(true);
                Preview.Suspend();
            }
        }

        // ---------- 보기 ----------
        public int ViewMode { get { return viewMode; } }

        public void SetViewMode(int m)
        {
            int old = viewMode;
            viewMode = Math.Max(0, Math.Min(3, m));
            View v = viewMode == 1 || viewMode == 3 ? View.LargeIcon : viewMode == 2 ? View.List : View.Details;
            if (viewMode == 3) { if (List.LargeImageList != thumbs) List.LargeImageList = thumbs; }
            else if (List.LargeImageList != null) { List.LargeImageList = null; ResetThumbs(); }
            if (List.View != v) List.View = v;
            List.ApplyImageLists();
            if (old != viewMode) { lvCache = new ListViewItem[view.Count]; }
            UpdateListWidth();
            List.Invalidate();
        }

        // ---------- 미리 보기 그림 ----------
        int ThumbSize { get { return Ui.S(96); } }

        void ResetThumbs()
        {
            lock (thumbLock) { thumbGen++; thumbQueue.Clear(); thumbQueued.Clear(); }
            if (thumbIdx.Count > 0)
            {
                thumbIdx.Clear();
                try { thumbs.Images.Clear(); } catch { }
                lvCache = new ListViewItem[view.Count];
            }
        }

        int AddThumb(Bitmap b)
        {
            thumbs.Images.Add(b);
            return thumbs.Images.Count - 1;
        }

        Bitmap Frame(Bitmap src, bool photo)
        {
            int s = ThumbSize;
            Bitmap c = new Bitmap(s, s, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
            using (Graphics g = Graphics.FromImage(c))
            {
                g.InterpolationMode = System.Drawing.Drawing2D.InterpolationMode.HighQualityBicubic;
                g.PixelOffsetMode = System.Drawing.Drawing2D.PixelOffsetMode.HighQuality;
                if (src != null)
                {
                    int pad = Ui.S(3);
                    float k = Math.Min((float)(s - pad * 2) / src.Width, (float)(s - pad * 2) / src.Height);
                    if (!photo) k = Math.Min(k, Math.Max(1f, Ui.Scale * 1.5f));
                    int w = Math.Max(1, (int)(src.Width * k)), h = Math.Max(1, (int)(src.Height * k));
                    Rectangle r = new Rectangle((s - w) / 2, (s - h) / 2, w, h);
                    g.DrawImage(src, r);
                    if (photo && w > s / 3 && h > s / 3)
                        using (Pen p = new Pen(Color.FromArgb(60, 0, 0, 0))) g.DrawRectangle(p, r.X, r.Y, r.Width - 1, r.Height - 1);
                }
            }
            return c;
        }

        int ThumbImage(FileItem f)
        {
            int idx;
            if (thumbIdx.TryGetValue(f.Path, out idx)) return idx;
            EnqueueThumb(f.Path);
            Color tint = f.IsDir && !f.IsDrive ? FolderColors.Get(f.Path) : Color.Empty;
            string key = f.IsDir ? "\\dir" + (tint.IsEmpty ? "" : "#" + tint.ToArgb()) : "\\ext" + (f.Ext ?? "").ToLowerInvariant();
            if (!thumbIdx.TryGetValue(key, out idx))
            {
                Bitmap ic = f.IsDrive ? Shell.FileIcon(f.Path, true) : Shell.TypeIcon(f.Ext, f.IsDir, true);
                if (ic != null && !tint.IsEmpty) { Bitmap t = IconMirror.Tint(ic, tint); ic.Dispose(); ic = t; }
                using (Bitmap fr = Frame(ic, false)) idx = AddThumb(fr);
                if (ic != null) ic.Dispose();
                thumbIdx[key] = idx;
            }
            return idx;
        }

        void EnqueueThumb(string p)
        {
            lock (thumbLock)
            {
                if (!thumbQueued.Add(p)) return;
                thumbQueue.Push(p);
                if (thumbThread != null) return;
                thumbThread = new Thread(ThumbWorker);
                thumbThread.IsBackground = true;
                thumbThread.SetApartmentState(ApartmentState.STA);
                thumbThread.Start();
            }
        }

        void ThumbWorker()
        {
            while (true)
            {
                string p; int gen;
                lock (thumbLock)
                {
                    if (thumbQueue.Count == 0) { thumbThread = null; return; }
                    p = thumbQueue.Pop();
                    gen = thumbGen;
                }
                Bitmap b = null;
                try { b = Shell.Thumbnail(p, ThumbSize, false); } catch { }
                if (b == null) continue;
                Bitmap fr = Frame(b, b.Width > Ui.S(64) || b.Height > Ui.S(64));
                b.Dispose();
                string path0 = p;
                Program.Post(delegate
                {
                    if (gen != thumbGen || viewMode != 3 || IsDisposed) { fr.Dispose(); return; }
                    if (thumbs.Images.Count > 4000) { fr.Dispose(); return; }
                    Color tint = Color.Empty;
                    int tv;
                    if (FolderColors.Map.Count > 0 && viewIndex.TryGetValue(path0, out tv) && tv < view.Count && view[tv].IsDir) tint = FolderColors.Get(path0);
                    if (!tint.IsEmpty) { Bitmap t = IconMirror.Tint(fr, tint); fr.Dispose(); fr = t; }
                    int idx = AddThumb(fr);
                    fr.Dispose();
                    thumbIdx[path0] = idx;
                    int vi;
                    if (viewIndex.TryGetValue(path0, out vi) && vi < lvCache.Length)
                    {
                        lvCache[vi] = null;
                        try { List.RedrawItems(vi, vi, true); } catch { }
                    }
                });
            }
        }

        // ---------- 폴더 트리 ----------
        public bool TreeOn { get { return treeOn; } }

        public void SetTree(bool on)
        {
            treeOn = on;
            if (on && tree == null)
            {
                tree = new FolderTree();
                tree.Dock = DockStyle.Fill;
                tree.FolderPicked += delegate (string p) { if (!string.Equals(p, path, StringComparison.OrdinalIgnoreCase)) Navigate(p, true, null); };
                tree.MiddleClicked += TreeMiddleClick;
                treePanel.Controls.Add(tree);
            }
            if (on)
            {
                int w = Ui.S(treeWidth);
                if (body.Width > Ui.S(300)) w = Math.Min(w, body.Width - Ui.S(200));
                treePanel.Width = Math.Max(Ui.S(80), w);
            }
            treePanel.Visible = on;
            treeSplitter.Visible = on;
            if (on && path != null) tree.SyncTo(path);
            UpdateNavButtons();
            if (main != null) main.UpdateToolStates();
        }

        public void ToggleTree() { SetTree(!treeOn); }

        // 창 크기가 정해지거나 바뀐 뒤 트리 폭을 기억한 값으로 (목록 자리는 남김)
        void FitTree()
        {
            if (!treeOn || body.Width < Ui.S(300)) return;
            int w = Math.Max(Ui.S(80), Math.Min(Ui.S(treeWidth), body.Width - Ui.S(200)));
            if (Math.Abs(treePanel.Width - w) > 1) treePanel.Width = w;
        }

        // 색 지정 폴더가 이 목록에 있으면 물들인 아이콘이 든 목록으로 바꿈 (없으면 윈도우 아이콘 목록 그대로)
        void UpdateMirror(bool force)
        {
            bool want = false;
            if (FolderColors.Map.Count > 0 && path != null && path != PC && Native.IsWindows)
            {
                foreach (FileItem f in all) if (f.IsDir && !f.IsDrive && !FolderColors.Get(f.Path).IsEmpty) { want = true; break; }
                if (want && !IconMirror.Ok) want = false;
            }
            if (want == List.UseMirror && !force) return;
            List.UseMirror = want;
            mirrorGen = IconMirror.Gen;
            List.ApplyImageLists();
            List.ReapplyListWidth();
            lvCache = new ListViewItem[view.Count];
            try { List.Invalidate(); } catch { }
        }

        // 폴더 색을 바꾼 뒤
        public void ColorsChanged()
        {
            UpdateMirror(true);
            if (viewMode == 3) ResetThumbs();
            lvCache = new ListViewItem[view.Count];
            try { List.Invalidate(); } catch { }
            if (tree != null) tree.ColorsChanged();
        }

        // 설정한 목록 글자 크기
        public void ApplyFonts()
        {
            if (List.Font != Ui.ListFont) List.Font = Ui.ListFont;
            if (tree != null) tree.ApplyFont();
            if (renameBox != null) renameBox.Font = List.Font;
            lvCache = new ListViewItem[view.Count];
            UpdateListWidth();
            try { List.Invalidate(); } catch { }
        }

        public void RefreshTree()
        {
            if (tree != null) { tree.BuildRoots(); if (path != null) tree.SyncTo(path); }
        }

        bool applyingSplit;

        void ApplyPreviewSplit()
        {
            applyingSplit = true;
            try
            {
                if (!previewOn) { split.Panel2Collapsed = true; return; }
                split.Panel2Collapsed = false;
                if (split.Width < split.Panel1MinSize + split.Panel2MinSize + split.SplitterWidth + 2) return;
                int d = (int)Math.Round(split.Width * (1.0 - previewRatio));
                int max = split.Width - split.Panel2MinSize - split.SplitterWidth;
                d = Math.Max(split.Panel1MinSize, Math.Min(max, d));
                if (Math.Abs(split.SplitterDistance - d) > 2) split.SplitterDistance = d;
            }
            catch { }
            finally { applyingSplit = false; }
        }

        public void SetPreview(bool on)
        {
            if (previewOn == on) return;
            previewOn = on;
            ApplyPreviewSplit();
            if (on) UpdatePreview(true); else Preview.ClearPreview();
            UpdateNavButtons();
            main.UpdateToolStates();
        }

        public void TogglePreview() { SetPreview(!previewOn); }

        public void ApplySettings()
        {
            Reload(true);
        }

        // ---------- 열기 ----------
        public void OpenSelected()
        {
            List<FileItem> sel = SelectedItems();
            if (sel.Count == 0) return;
            if (sel.Count == 1) { OpenItem(sel[0]); return; }
            bool first = true;
            foreach (FileItem f in sel)
            {
                if (f.IsDir) { main.OpenNewTab(Pane, f.Path, false); continue; }
                if (!first && sel.Count > 15) break;
                Shell.Open(FindForm(), f.Path);
                first = false;
            }
        }

        public void OpenItem(FileItem f)
        {
            if (f.IsDir) { Navigate(f.Path, true, null); return; }
            if (string.Equals(f.Ext, ".lnk", StringComparison.OrdinalIgnoreCase))
            {
                string t = Shell.ResolveShortcut(f.Path);
                if (t != null && Directory.Exists(t)) { Navigate(t, true, null); return; }
            }
            Shell.Open(FindForm(), f.Path);
        }

        void OnListDoubleClick(object sender, MouseEventArgs e)
        {
            if (e.Button != MouseButtons.Left) return;
            ListViewHitTestInfo h = null;
            try { h = List.HitTest(e.Location); } catch { }
            if (h != null && h.Item != null && h.Item.Index < view.Count) OpenItem(view[h.Item.Index]);
            else if (h == null || h.Item == null) GoUp();   // 빈 곳을 두 번 클릭하면 상위 폴더
        }

        // ---------- 주소줄 ----------
        class AddrItem
        {
            public string Text, Path;
            public AddrItem(string t, string p) { Text = t; Path = p; }
            public override string ToString() { return Text; }
        }

        void FillAddrDrop()
        {
            addr.Items.Clear();
            addr.Items.Add(new AddrItem("내 PC", PC));
            try
            {
                foreach (DriveInfo d in DriveInfo.GetDrives()) addr.Items.Add(new AddrItem("    " + d.Name, d.Name));
            }
            catch { }
            foreach (string h in AppSettings.History) addr.Items.Add(new AddrItem(h, h));
        }

        void AddrKeyDown(object sender, KeyEventArgs e)
        {
            if (e.KeyCode == Keys.Enter)
            {
                e.SuppressKeyPress = true;
                string t = addr.Text;
                if (addr.DroppedDown) addr.DroppedDown = false;
                Navigate(t, true, null);
                FocusList();
            }
            else if (e.KeyCode == Keys.Escape)
            {
                e.SuppressKeyPress = true;
                UpdateAddress(true);
                FocusList();
            }
        }

        public void FocusAddress() { addr.Focus(); addr.SelectAll(); }
        public void FocusFilter() { if (filterBox.Visible) { filterBox.Focus(); filterBox.SelectAll(); } }

        public void FocusList()
        {
            try { List.Focus(); } catch { }
        }

        // ---------- 파일 작업 ----------
        bool CanWrite { get { return path != null && path != PC && !Net.IsServerRoot(path) && loadError == null; } }

        public void CopySel(bool cut)
        {
            if (path == PC) return;
            string[] p = SelectedPaths();
            if (p.Length == 0) return;
            FileOps.SetClipboard(p, cut);
            if (cut) PreviewRegistry.ReleaseAll(p);
        }

        public void Paste() { PasteInto(path); }

        void PasteInto(string dir)
        {
            if (dir == null || dir == PC || Net.IsServerRoot(dir)) return;
            bool cut;
            string[] files = FileOps.GetClipboard(out cut);
            if (files == null || files.Length == 0) { PasteImage(dir); return; }
            if (cut) FileOps.Move(this, files, dir, delegate (bool ok) { if (ok) try { Clipboard.Clear(); } catch { } });
            else FileOps.Copy(this, files, dir, null);
        }

        // 캡처한 그림을 png 파일로 저장
        bool PasteImage(string dir)
        {
            byte[] png = null;
            try
            {
                if (Clipboard.ContainsData("PNG"))
                {
                    MemoryStream ms = Clipboard.GetData("PNG") as MemoryStream;
                    if (ms != null)
                    {
                        byte[] b = ms.ToArray();
                        if (b.Length > 8 && b[0] == 0x89 && b[1] == 0x50 && b[2] == 0x4E && b[3] == 0x47) png = b;
                    }
                }
                if (png == null && Clipboard.ContainsImage())
                {
                    using (Image im = Clipboard.GetImage())
                    using (MemoryStream ms = new MemoryStream())
                    {
                        if (im != null) { im.Save(ms, System.Drawing.Imaging.ImageFormat.Png); png = ms.ToArray(); }
                    }
                }
            }
            catch (Exception ex) { Program.Log(ex); }
            if (png == null) return false;
            try
            {
                string name = FileOps.UniqueName(dir, "붙여넣은 그림 " + DateTime.Now.ToString("yyyyMMdd-HHmmss"), ".png");
                File.WriteAllBytes(System.IO.Path.Combine(dir, name), png);
                if (Same(dir, path)) { pendingSelect = name; pendingRename = true; Reload(true); }
                FileOps.NotifyChanged(new string[] { dir });
            }
            catch (Exception ex) { Ui.Error(FindForm(), "그림을 저장하지 못했습니다.\n" + ex.Message); }
            return true;
        }

        public void BatchRename()
        {
            if (!CanWrite) return;
            List<FileItem> items = SelectedItems();
            if (items.Count < 2) items = new List<FileItem>(view);
            if (items.Count == 0) return;
            using (RenameForm f = new RenameForm(path, items)) f.ShowDialog(FindForm());
            Reload(true);
        }

        public void DeleteSel(bool permanent)
        {
            if (path == PC || Net.IsServerRoot(path)) return;
            string[] p = SelectedPaths();
            if (p.Length == 0) return;
            FileOps.Delete(this, p, permanent, null);
        }

        // 고른 항목의 이름만 (여러 개면 줄마다 하나), 고른 것이 없으면 지금 폴더 이름
        public void CopyName()
        {
            List<string> names = new List<string>();
            foreach (string p0 in SelectedPaths())
            {
                string n = System.IO.Path.GetFileName(p0.TrimEnd('\\', '/'));
                names.Add(string.IsNullOrEmpty(n) ? p0 : n);
            }
            if (names.Count == 0 && path != null && path != PC)
            {
                string n = System.IO.Path.GetFileName(path.TrimEnd('\\', '/'));
                names.Add(string.IsNullOrEmpty(n) ? path : n);
            }
            if (names.Count == 0) return;
            try { Clipboard.SetText(string.Join("\r\n", names.ToArray())); } catch { }
        }

        public void CopyPath()
        {
            string[] p = SelectedPaths();
            string s = p.Length > 0 ? string.Join("\r\n", p) : (path == PC ? "" : path);
            if (string.IsNullOrEmpty(s)) return;
            try { Clipboard.SetText(s); } catch { }
        }

        public void ShowProperties()
        {
            string[] p = SelectedPaths();
            if (p.Length > 0) Shell.Properties(FindForm(), p[0]);
            else if (path != null && path != PC) Shell.Properties(FindForm(), path);
        }

        public void NewFolder()
        {
            if (!CanWrite) return;
            string name = FileOps.UniqueName(path, "새 폴더", "");
            try { Directory.CreateDirectory(System.IO.Path.Combine(path, name)); }
            catch (Exception ex) { Ui.Error(FindForm(), "폴더를 만들지 못했습니다.\n" + ex.Message); return; }
            pendingSelect = name; pendingRename = true;
            Reload(true);
        }

        public void NewFile(ShellMenu.NewItem ni)
        {
            if (!CanWrite) return;
            try
            {
                string p = ShellMenu.CreateNew(path, ni);
                pendingSelect = System.IO.Path.GetFileName(p); pendingRename = true;
                Reload(true);
            }
            catch (Exception ex) { Ui.Error(FindForm(), "파일을 만들지 못했습니다.\n" + ex.Message); }
        }

        public void CopyMoveTo(string dest, bool move)
        {
            string[] p = SelectedPaths();
            if (p.Length == 0 || dest == null || dest == PC || Net.IsServerRoot(dest)) return;
            if (move) FileOps.Move(this, p, dest, null); else FileOps.Copy(this, p, dest, null);
        }

        // ---------- 이름 바꾸기 (F2) ----------
        public void BeginRename()
        {
            HideLabelTip();   // 긴 이름 팝업이 떠 있으면 이름 칸을 덮어 글자를 고르거나 복사할 수 없음
            if (!CanWrite) return;
            FileItem it = Current();
            if (it == null) return;
            int idx = view.IndexOf(it);
            if (idx < 0) return;
            try { List.EnsureVisible(idx); } catch { }
            Rectangle r;
            try { r = List.GetItemRect(idx, ItemBoundsPortion.Label); } catch { return; }
            if (renameBox == null)
            {
                renameBox = new RenameBox();
                renameBox.BorderStyle = BorderStyle.FixedSingle;
                renameBox.Font = List.Font;
                renameBox.Visible = false;
                renameBox.KeyDown += delegate (object s, KeyEventArgs e)
                {
                    if (e.KeyCode == Keys.Enter) { e.SuppressKeyPress = true; CommitRename(true); }
                    else if (e.KeyCode == Keys.Escape) { e.SuppressKeyPress = true; CommitRename(false); }
                };
                renameBox.LostFocus += delegate { CommitRename(true); };
                List.Controls.Add(renameBox);
            }
            renameItem = it;
            renameBox.Text = it.Name;
            int w = Math.Max(r.Width, TextRenderer.MeasureText(it.Name, List.Font).Width + Ui.S(28));
            w = Math.Max(Ui.S(80), Math.Min(w, List.ClientSize.Width - r.X - Ui.S(4)));
            renameBox.Bounds = new Rectangle(r.X, r.Y + (r.Height - renameBox.Height) / 2, w, renameBox.Height);
            renameBox.Visible = true;
            renameBox.BringToFront();
            renameBox.Focus();
            int dot = it.IsDir ? -1 : it.Name.LastIndexOf('.');
            renameBox.Select(0, dot > 0 ? dot : it.Name.Length);
        }

        void CommitRename(bool apply)
        {
            if (renameItem == null || renameBox == null) return;
            FileItem it = renameItem;
            renameItem = null;
            string nn = renameBox.Text.Trim();
            renameBox.Visible = false;
            if (List.Visible) FocusList();
            if (!apply || nn.Length == 0 || nn == it.Name) return;
            if (nn.IndexOfAny(FileOps.BadNameChars) >= 0)
            {
                Ui.Error(FindForm(), "파일 이름에 다음 문자는 쓸 수 없습니다.\n\\ / : * ? \" < > |");
                return;
            }
            if (!it.IsDir && !string.Equals(System.IO.Path.GetExtension(nn), it.Ext, StringComparison.OrdinalIgnoreCase)
                && !Ui.Ask(FindForm(), "확장명을 바꾸면 파일을 열 수 없게 될 수도 있습니다.\n그래도 바꾸시겠습니까?")) return;
            pendingSelect = nn;
            if (!FileOps.Rename(this, it.Path, nn)) pendingSelect = null;
            Reload(true);
        }

        // ---------- 휠(가운데 버튼) 클릭 ----------
        // 그냥 누르면 상위 폴더로 (위쪽 화살표 단추와 같음).
        // Ctrl을 누른 채 폴더를 누르면 그 폴더를 새 탭으로 엽니다 (v1.4.1까지는 휠 클릭이 이 기능).
        internal void ListMiddleClick(Point pt, bool ctrl)
        {
            if (ctrl)
            {
                ListViewHitTestInfo mh = null;
                try { mh = List.HitTest(pt); } catch { }
                if (mh != null && mh.Item != null && mh.Item.Index < view.Count && view[mh.Item.Index].IsDir)
                    main.OpenNewTab(Pane, view[mh.Item.Index].Path, false);
                return;
            }
            WheelUp();
        }

        void TreeMiddleClick(string nodePath, bool ctrl)
        {
            if (ctrl)
            {
                if (nodePath != null && nodePath != PC) main.OpenNewTab(Pane, nodePath, false);
                return;
            }
            WheelUp();
        }

        void WheelUp()
        {
            if (renameItem != null) { CommitRename(true); return; }   // 이름 바꾸는 중이면 바꾼 이름만 적용
            GoUp();
            FocusList();
        }

        // ---------- 마우스 오른쪽 메뉴 ----------
        void OnListMouseUp(object sender, MouseEventArgs e)
        {
            if (e.Button == MouseButtons.Middle)
            {
                // 윈도우에서는 FileListView.WndProc가 가운데 버튼을 먼저 받아 처리하므로 여기 오지 않음 (다른 환경 대비)
                ListMiddleClick(e.Location, (Control.ModifierKeys & Keys.Control) != 0);
                return;
            }
            if (e.Button != MouseButtons.Right) return;
            if (DateTime.Now < noMenuUntil) return;
            ListViewHitTestInfo h = null;
            try { h = List.HitTest(e.Location); } catch { }
            if (h != null && h.Item != null)
            {
                if (!List.SelectedIndices.Contains(h.Item.Index))
                {
                    List.SelectedIndices.Clear();
                    List.SelectedIndices.Add(h.Item.Index);
                }
                SetFocusIndex(h.Item.Index);
                ShowItemMenu(List.PointToScreen(e.Location));
            }
            else
            {
                try { List.SelectedIndices.Clear(); } catch { }
                ShowBackgroundMenu(List.PointToScreen(e.Location));
            }
        }

        public void ShowContextMenuForSelection()
        {
            FileItem c = Current();
            Point pt;
            if (c != null)
            {
                int i = view.IndexOf(c);
                Rectangle r = Rectangle.Empty;
                try { r = List.GetItemRect(i, ItemBoundsPortion.Label); } catch { }
                pt = List.PointToScreen(new Point(r.Left + Ui.S(12), r.Bottom));
                ShowItemMenu(pt);
            }
            else ShowBackgroundMenu(List.PointToScreen(new Point(Ui.S(20), Ui.S(30))));
        }

        const int XNewTab = 1, XCopyPath = 2, XRename = 3, XCopyName = 4, XCopyTo = 100, XMoveTo = 200, XApp = 300, XMail = 400, XColor = 500;

        // 고른 것 가운데 색을 넣을 수 있는 폴더
        List<string> SelectedFolderPaths()
        {
            List<string> l = new List<string>();
            if (path == null || path == PC) return l;
            foreach (FileItem f in SelectedItems()) if (f.IsDir && !f.IsDrive) l.Add(f.Path);
            return l;
        }

        static string ColorMenuText(int n) { return n > 1 ? "폴더 색 (" + n + "개)" : "폴더 색"; }

        static bool IsMail(string p) { return p.EndsWith(".eml", StringComparison.OrdinalIgnoreCase); }

        List<string> SelectedMails()
        {
            List<string> l = new List<string>();
            foreach (FileItem f in SelectedItems()) if (!f.IsDir && IsMail(f.Path)) l.Add(f.Path);
            return l;
        }

        static ShellMenu.Extra MailMenu(int count)
        {
            ShellMenu.Extra m = new ShellMenu.Extra(count > 1 ? "메일 " + count + "개 → PDF·첨부 저장" : "메일 → PDF·첨부 저장", 0);
            m.Children = new List<ShellMenu.Extra>();
            m.Children.Add(new ShellMenu.Extra("본문 PDF + 첨부 저장", XMail));
            m.Children.Add(new ShellMenu.Extra("본문 PDF만 저장 (메일 옆)", XMail + 1));
            m.Children.Add(new ShellMenu.Extra("첨부만 저장 ('" + MailSave.AttDir + "' 폴더)", XMail + 2));
            return m;
        }

        static bool mailBusy;

        // 고른 메일마다 본문 PDF는 메일과 같은 폴더에, 첨부는 그 안의 '이메일첨부파일' 폴더에
        public void SaveMails(bool pdf, bool att)
        {
            List<string> mails = SelectedMails();
            if (mails.Count == 0) return;
            if (mailBusy) { Ui.Info(FindForm(), "메일을 저장하는 중입니다. 끝난 뒤 다시 해 주세요."); return; }
            mailBusy = true;
            string[] arr = mails.ToArray();
            string here = path;
            ShowNotice(pdf ? "메일 본문을 PDF로 만드는 중..." : "첨부를 저장하는 중...", 600);
            Cursor = Cursors.AppStarting;
            Thread t = new Thread(delegate ()
            {
                MailSave.Result r = null; Exception err = null;
                try
                {
                    r = MailSave.Run(arr, pdf, att, delegate (string s) { Program.Post(delegate { if (!IsDisposed) ShowNotice(s + " ...", 600); }); });
                }
                catch (Exception ex) { err = ex; Program.Log(ex); }
                Program.Post(delegate
                {
                    mailBusy = false;
                    if (IsDisposed) return;
                    Cursor = Cursors.Default;
                    if (err != null) { ShowNotice("", 0); Ui.Error(FindForm(), "메일을 저장하지 못했습니다.\n" + err.Message); return; }
                    List<string> dirs = new List<string>(r.Folders);
                    if (r.FirstAttDir != null) dirs.Add(r.FirstAttDir);
                    if (r.FirstPdf != null && Same(LongIO.DirOf(r.FirstPdf), here)) pendingSelect = System.IO.Path.GetFileName(r.FirstPdf);
                    FileOps.NotifyChanged(dirs.ToArray());
                    ShowNotice(MailSave.Summary(r), 12);
                    if (r.Simple > 0)
                    {
                        string d = r.Diag ?? "";
                        if (d.Length > 700) d = d.Substring(0, 700) + "…";
                        Ui.Info(FindForm(), "Microsoft Edge로 본문 PDF를 만들지 못해 " + r.Simple + "개는 간이 PDF로 저장했습니다.\n"
                            + "(머리 정보·본문 글자·본문 그림을 그림으로 담은 PDF라 글자 검색·복사는 되지 않습니다)\n\n"
                            + "Edge가 실패한 까닭:\n" + (d.Length > 0 ? d : "(알 수 없음)") + "\n\n"
                            + "이 창 내용을 알려 주시면 고칠 수 있습니다. 고친 뒤 간이 PDF를 지우고 다시 저장하면 일반 PDF로 만들어집니다.");
                    }
                    if (r.Failed.Count > 0)
                    {
                        List<string> f = r.Failed.Count > 12 ? r.Failed.GetRange(0, 12) : r.Failed;
                        Ui.Error(FindForm(), "일부를 저장하지 못했습니다.\n\n" + string.Join("\n", f.ToArray()) + (r.Failed.Count > 12 ? "\n…" : "")
                            + (r.PathTooLong ? "\n\n윈도우는 폴더 경로와 파일 이름을 합쳐 260자까지만 다룰 수 있습니다." :
                               pdf && r.Pdf + r.PdfSame == 0 && r.Diag != null ? "\n\n본문 PDF는 Microsoft Edge로 만듭니다. Edge가 설치되어 있는지 확인해 주세요." : ""));
                    }
                });
            });
            t.IsBackground = true;
            t.Start();
        }

        void ShowItemMenu(Point screen)
        {
            List<FileItem> sel = SelectedItems();
            if (sel.Count == 0) return;
            string[] paths = SelectedPaths();
            List<ShellMenu.Extra> extras = new List<ShellMenu.Extra>();
            if (sel.Count == 1 && sel[0].IsDir) extras.Add(new ShellMenu.Extra("새 탭에서 열기", XNewTab));
            menuApps = ExtApps.For(paths);
            for (int i = 0; i < menuApps.Count && i < 50; i++) extras.Add(new ShellMenu.Extra(ExtApps.MenuText(menuApps[i]), XApp + i));
            if (path != PC)
            {
                List<KeyValuePair<int, string>> targets = main.OtherTargets(Pane);
                if (targets.Count > 0)
                {
                    ShellMenu.Extra copy = new ShellMenu.Extra("다른 창으로 복사", 0);
                    ShellMenu.Extra move = new ShellMenu.Extra("다른 창으로 이동", 0);
                    copy.Children = new List<ShellMenu.Extra>();
                    move.Children = new List<ShellMenu.Extra>();
                    foreach (KeyValuePair<int, string> t in targets)
                    {
                        bool ok = t.Value != null && t.Value != PC && !Same(t.Value, path);
                        string label = "창 " + (t.Key + 1) + ":  " + (t.Value == PC ? "내 PC" : t.Value);
                        ShellMenu.Extra c = new ShellMenu.Extra(label, XCopyTo + t.Key); c.Enabled = ok; copy.Children.Add(c);
                        ShellMenu.Extra mv = new ShellMenu.Extra(label, XMoveTo + t.Key); mv.Enabled = ok; move.Children.Add(mv);
                    }
                    extras.Add(copy);
                    extras.Add(move);
                }
            }
            int mails = SelectedMails().Count;
            if (mails > 0) extras.Add(MailMenu(mails));
            List<string> dirs = SelectedFolderPaths();
            if (dirs.Count > 0) extras.Add(FolderColors.Extra(ColorMenuText(dirs.Count), dirs, XColor));
            extras.Add(new ShellMenu.Extra("이름 복사", XCopyName));
            extras.Add(new ShellMenu.Extra("경로 복사", XCopyPath));
            if (sel.Count > 1 && path != PC) extras.Add(new ShellMenu.Extra("이름 일괄 바꾸기... (Ctrl+M)", XRename));
            bool shift = (ModifierKeys & Keys.Shift) != 0;
            int r = ShellMenu.Show(List, paths, screen, extras, shift, BeginRename);
            if (r < 0) { ShowFallbackMenu(screen, sel); return; }
            RunExtra(r, sel);
        }

        void RunExtra(int r, List<FileItem> sel)
        {
            if (r == XNewTab && sel.Count > 0) main.OpenNewTab(Pane, sel[0].Path, false);
            else if (r == XCopyPath) CopyPath();
            else if (r == XCopyName) CopyName();
            else if (r == XRename) BatchRename();
            else if (r >= XMail && r <= XMail + 2) SaveMails(r != XMail + 2, r != XMail + 1);
            else if (r >= XColor && r <= XColor + 41) { if (FolderColors.RunExtra(r, XColor, SelectedFolderPaths(), FindForm())) main.FolderColorsChanged(); }
            else if (r >= XApp && r < XApp + 50 && r - XApp < menuApps.Count) ExtApps.Run(FindForm(), menuApps[r - XApp], SelectedPaths(), path, main.ShowApps);
            else if (r >= XMoveTo && r < XMoveTo + 4) CopyMoveTo(main.PanePath(r - XMoveTo), true);
            else if (r >= XCopyTo && r < XCopyTo + 4) CopyMoveTo(main.PanePath(r - XCopyTo), false);
        }

        // 윈도우 메뉴를 띄울 수 없을 때 쓰는 기본 메뉴
        void ShowFallbackMenu(Point screen, List<FileItem> sel)
        {
            ContextMenuStrip m = Ui.NewMenu();
            m.Items.Add("열기", null, delegate { OpenSelected(); });
            if (sel.Count == 1 && sel[0].IsDir) m.Items.Add("새 탭에서 열기", null, delegate { main.OpenNewTab(Pane, sel[0].Path, false); });
            string[] selPaths = SelectedPaths();
            foreach (ExternalApp a0 in ExtApps.For(selPaths))
            {
                ExternalApp a = a0;
                m.Items.Add(ExtApps.MenuText(a), null, delegate { ExtApps.Run(FindForm(), a, selPaths, path, main.ShowApps); });
            }
            m.Items.Add(new ToolStripSeparator());
            m.Items.Add("잘라내기", null, delegate { CopySel(true); });
            m.Items.Add("복사", null, delegate { CopySel(false); });
            m.Items.Add("삭제", null, delegate { DeleteSel(false); });
            m.Items.Add("이름 바꾸기", null, delegate { BeginRename(); });
            m.Items.Add(new ToolStripSeparator());
            AddOtherPaneItems(m.Items, true);
            if (SelectedMails().Count > 0)
            {
                ToolStripMenuItem mm = new ToolStripMenuItem(MailMenu(SelectedMails().Count).Text);
                mm.DropDownItems.Add("본문 PDF + 첨부 저장", null, delegate { SaveMails(true, true); });
                mm.DropDownItems.Add("본문 PDF만 저장 (메일 옆)", null, delegate { SaveMails(true, false); });
                mm.DropDownItems.Add("첨부만 저장 ('" + MailSave.AttDir + "' 폴더)", null, delegate { SaveMails(false, true); });
                m.Items.Add(mm);
            }
            List<string> dirs = SelectedFolderPaths();
            if (dirs.Count > 0) m.Items.Add(FolderColors.MenuItem(ColorMenuText(dirs.Count), dirs, FindForm(), main.FolderColorsChanged));
            m.Items.Add("이름 복사", null, delegate { CopyName(); });
            m.Items.Add("경로 복사", null, delegate { CopyPath(); });
            m.Items.Add("속성", null, delegate { ShowProperties(); });
            ShowAndDispose(m, screen);
        }

        void AddOtherPaneItems(ToolStripItemCollection items, bool forSelection)
        {
            List<KeyValuePair<int, string>> targets = main.OtherTargets(Pane);
            if (targets.Count == 0) return;
            if (forSelection)
            {
                ToolStripMenuItem copy = new ToolStripMenuItem("다른 창으로 복사");
                ToolStripMenuItem move = new ToolStripMenuItem("다른 창으로 이동");
                foreach (KeyValuePair<int, string> t in targets)
                {
                    string dest = t.Value;
                    bool ok = dest != null && dest != PC && !Same(dest, path);
                    string label = "창 " + (t.Key + 1) + ":  " + (dest == PC ? "내 PC" : dest);
                    ToolStripItem c = copy.DropDownItems.Add(label, null, delegate { CopyMoveTo(dest, false); }); c.Enabled = ok;
                    ToolStripItem mv = move.DropDownItems.Add(label, null, delegate { CopyMoveTo(dest, true); }); mv.Enabled = ok;
                }
                items.Add(copy);
                items.Add(move);
            }
            else
            {
                ToolStripMenuItem open = new ToolStripMenuItem("이 폴더를 다른 창에서 열기");
                foreach (KeyValuePair<int, string> t in targets)
                {
                    int pi = t.Key;
                    open.DropDownItems.Add("창 " + (pi + 1), null, delegate { main.OpenInPane(pi, path); });
                }
                items.Add(open);
            }
        }

        void ShowBackgroundMenu(Point screen)
        {
            ContextMenuStrip m = Ui.NewMenu();
            ToolStripMenuItem viewMenu = new ToolStripMenuItem("보기");
            AddViewItems(viewMenu.DropDownItems);
            m.Items.Add(viewMenu);
            m.Items.Add("새로 고침", null, delegate { Reload(true); });
            if (path != PC)
            {
                m.Items.Add(new ToolStripSeparator());
                ToolStripItem paste = m.Items.Add("붙여넣기", null, delegate { Paste(); });
                paste.Enabled = FileOps.ClipboardCanPaste() && CanWrite;
                m.Items.Add(new ToolStripSeparator());
                ToolStripItem nf = m.Items.Add("새 폴더", null, delegate { NewFolder(); });
                nf.Enabled = CanWrite;
                ToolStripMenuItem nw = new ToolStripMenuItem("새로 만들기");
                nw.Enabled = CanWrite;
                try
                {
                    foreach (ShellMenu.NewItem ni in ShellMenu.NewItems())
                    {
                        ShellMenu.NewItem cap = ni;
                        nw.DropDownItems.Add(ni.TypeName + "  (" + ni.Ext + ")", null, delegate { NewFile(cap); });
                    }
                }
                catch { }
                if (nw.DropDownItems.Count > 0) m.Items.Add(nw);
                m.Items.Add(new ToolStripSeparator());
                AddOtherPaneItems(m.Items, false);
                if (!Net.IsServerRoot(path)) m.Items.Add(FolderColors.MenuItem("이 폴더 색", new List<string> { path }, FindForm(), main.FolderColorsChanged));
                m.Items.Add("이 폴더 이름 복사", null, delegate { CopyName(); });
                m.Items.Add("경로 복사", null, delegate { CopyPath(); });
                m.Items.Add("탐색기에서 열기", null, delegate { Shell.ShowInExplorer(path, false); });
                m.Items.Add("명령 프롬프트 열기", null, delegate { Shell.RunIn("cmd.exe", path); });
                m.Items.Add("PowerShell 열기", null, delegate { Shell.RunIn("powershell.exe", path); });
                m.Items.Add(new ToolStripSeparator());
                m.Items.Add("속성", null, delegate { Shell.Properties(FindForm(), path); });
            }
            ShowAndDispose(m, screen);
        }

        void AddViewItems(ToolStripItemCollection items)
        {
            string[] modes = { "자세히", "큰 아이콘", "목록", "미리 보기 그림 (썸네일)" };
            for (int i = 0; i < 4; i++)
            {
                int mode = i;
                ToolStripMenuItem it = new ToolStripMenuItem(modes[i], null, delegate { SetViewMode(mode); });
                it.Checked = viewMode == i;
                items.Add(it);
            }
            if (path != PC)
            {
                items.Add(new ToolStripSeparator());
                string[] cols = { "이름순", "수정한 날짜순", "유형순", "크기순" };
                for (int i = 0; i < 4; i++)
                {
                    int c = i;
                    ToolStripMenuItem it = new ToolStripMenuItem(cols[i], null, delegate { if (sortCol != c) SortBy(c); });
                    it.Checked = sortCol == i;
                    items.Add(it);
                }
                ToolStripMenuItem asc = new ToolStripMenuItem("오름차순", null, delegate { if (!sortAsc) { sortAsc = true; ResortKeepSelection(); } });
                asc.Checked = sortAsc;
                ToolStripMenuItem desc = new ToolStripMenuItem("내림차순", null, delegate { if (sortAsc) { sortAsc = false; ResortKeepSelection(); } });
                desc.Checked = !sortAsc;
                items.Add(new ToolStripSeparator());
                items.Add(asc); items.Add(desc);
            }
            items.Add(new ToolStripSeparator());
            ToolStripMenuItem hid = new ToolStripMenuItem("숨김 파일 표시", null, delegate { main.ToggleHidden(); });
            hid.Checked = AppSettings.ShowHidden;
            items.Add(hid);
            ToolStripMenuItem pv = new ToolStripMenuItem("미리보기 창", null, delegate { TogglePreview(); });
            pv.Checked = previewOn;
            pv.ShortcutKeyDisplayString = "Alt+P";
            items.Add(pv);
            ToolStripMenuItem tv = new ToolStripMenuItem("폴더 트리", null, delegate { ToggleTree(); });
            tv.Checked = treeOn;
            tv.ShortcutKeyDisplayString = "Ctrl+Shift+E";
            items.Add(tv);
        }

        void ShowViewMenu(Control c, Point at)
        {
            ContextMenuStrip m = Ui.NewMenu();
            AddViewItems(m.Items);
            ShowAndDispose(m, c.PointToScreen(at));
        }

        void ShowFavMenu()
        {
            ContextMenuStrip m = Ui.NewMenu();
            main.FillGoMenu(m.Items, this);
            ShowAndDispose(m, bFav.PointToScreen(new Point(0, bFav.Height)));
        }

        static void ShowAndDispose(ContextMenuStrip m, Point screen)
        {
            m.Closed += delegate (object s, ToolStripDropDownClosedEventArgs e)
            {
                Program.Post(delegate { m.Dispose(); });
            };
            m.Show(screen);
        }

        // ---------- 끌어서 놓기 ----------
        void OnItemDrag(object sender, ItemDragEventArgs e)
        {
            if (path == PC) return;
            string[] p = SelectedPaths();
            if (p.Length == 0) return;
            PreviewRegistry.ReleaseAll(p);
            DataObject d = new DataObject();
            StringCollection sc = new StringCollection();
            sc.AddRange(p);
            d.SetFileDropList(sc);
            try { List.DoDragDrop(d, DragDropEffects.Copy | DragDropEffects.Move | DragDropEffects.Link); }
            catch (Exception ex) { Program.Log(ex); }
            // 오른쪽 단추로 끌었으면 놓을 때 나오는 오른쪽 메뉴를 띄우지 않음
            if (e.Button == MouseButtons.Right) noMenuUntil = DateTime.Now.AddMilliseconds(500);
            SetDropHi(-1);
            UpdatePreview(false);
        }

        static string[] DropFiles(IDataObject data)
        {
            try
            {
                if (data == null || !data.GetDataPresent(DataFormats.FileDrop)) return null;
                return data.GetData(DataFormats.FileDrop) as string[];
            }
            catch { return null; }
        }

        // 끄는 동안 오른쪽 단추가 눌려 있었는지 (놓는 순간에는 단추가 이미 떨어져 있어 끄는 동안 기억해 둠)
        static bool dragRight;
        DateTime noMenuUntil;

        public static bool RightDrag(int keyState)
        {
            if ((keyState & 3) != 0) dragRight = (keyState & 2) != 0;
            return dragRight;
        }

        public static DragDropEffects DropEffect(DragEventArgs e, string[] files, string target)
        {
            if (files == null || files.Length == 0 || target == null || target == PC || Net.IsServerRoot(target)) return DragDropEffects.None;
            bool sameFolder = true;
            foreach (string f in files)
            {
                if (Same(f, target)) return DragDropEffects.None;
                if (Directory.Exists(f) && FileOps.IsInside(target, f)) return DragDropEffects.None;
                if (!Same((System.IO.Path.GetDirectoryName(f) ?? "").TrimEnd('\\'), target.TrimEnd('\\'))) sameFolder = false;
            }
            bool ctrl = (e.KeyState & 8) != 0, shift = (e.KeyState & 4) != 0;
            bool right = RightDrag(e.KeyState);
            DragDropEffects eff;
            if (ctrl) eff = DragDropEffects.Copy;
            else if (shift || right) eff = DragDropEffects.Move;   // 오른쪽 단추로 끌어 놓으면 항상 이동
            else
            {
                string r1 = System.IO.Path.GetPathRoot(files[0]) ?? "", r2 = System.IO.Path.GetPathRoot(target) ?? "";
                eff = Same(r1, r2) ? DragDropEffects.Move : DragDropEffects.Copy;
            }
            if (sameFolder && eff == DragDropEffects.Move) return DragDropEffects.None;
            if ((e.AllowedEffect & eff) == 0) eff = (e.AllowedEffect & DragDropEffects.Copy) != 0 ? DragDropEffects.Copy : DragDropEffects.None;
            return eff;
        }

        string DropTarget(DragEventArgs e, string[] files, out int hiIndex)
        {
            hiIndex = -1;
            Point pt = List.PointToClient(new Point(e.X, e.Y));
            ListViewHitTestInfo h = null;
            try { h = List.HitTest(pt); } catch { }
            if (h != null && h.Item != null && h.Item.Index < view.Count)
            {
                FileItem f = view[h.Item.Index];
                bool dragged = false;
                foreach (string s in files) if (Same(s, f.Path)) { dragged = true; break; }
                if (f.IsDir && !dragged) { hiIndex = h.Item.Index; return f.Path; }
            }
            // 가장자리에서 자동 스크롤
            try
            {
                if (List.View == View.Details && List.TopItem != null)
                {
                    if (pt.Y < Ui.S(28) && List.TopItem.Index > 0) List.EnsureVisible(List.TopItem.Index - 1);
                    else if (pt.Y > List.ClientSize.Height - Ui.S(20))
                    {
                        int rows = Math.Max(1, List.ClientSize.Height / Math.Max(1, List.GetItemRect(List.TopItem.Index).Height));
                        int next = Math.Min(view.Count - 1, List.TopItem.Index + rows);
                        if (next >= 0) List.EnsureVisible(next);
                    }
                }
            }
            catch { }
            return CanWrite ? path : null;
        }

        void SetDropHi(int i)
        {
            if (dropHi == i) return;
            if (dropHi >= 0) List.SetItemStateBit(dropHi, Native.LVIS_DROPHILITED, false);
            dropHi = i;
            if (dropHi >= 0) List.SetItemStateBit(dropHi, Native.LVIS_DROPHILITED, true);
        }

        static DragDropEffects VirtualEffect(DragEventArgs e)
        {
            if ((e.AllowedEffect & DragDropEffects.Copy) != 0) return DragDropEffects.Copy;
            if ((e.AllowedEffect & DragDropEffects.Move) != 0) return DragDropEffects.Move;
            return DragDropEffects.None;
        }

        void SaveVirtual(IDataObject data, string dir)
        {
            Cursor old = Cursor.Current;
            Cursor.Current = Cursors.WaitCursor;
            List<string> saved = null;
            try { saved = VirtualDrop.Save(data, dir); }
            catch (Exception ex) { Program.Log(ex); Ui.Error(FindForm(), "끌어 놓은 항목을 저장하지 못했습니다.\n" + ex.Message); }
            finally { Cursor.Current = old; }
            if (saved != null && saved.Count > 0)
            {
                if (Same(dir, path)) pendingSelect = System.IO.Path.GetFileName(saved[0]);
                FileOps.NotifyChanged(new string[] { dir });
            }
        }

        void OnListDragOver(object sender, DragEventArgs e)
        {
            string[] files = DropFiles(e.Data);
            if (files == null)
            {
                if (VirtualDrop.Has(e.Data))
                {
                    int vhi;
                    string vt = DropTarget(e, new string[0], out vhi);
                    e.Effect = vt != null && vt != PC ? VirtualEffect(e) : DragDropEffects.None;
                    SetDropHi(e.Effect != DragDropEffects.None ? vhi : -1);
                }
                else e.Effect = DragDropEffects.None;
                return;
            }
            int hi;
            string target = DropTarget(e, files, out hi);
            e.Effect = DropEffect(e, files, target);
            SetDropHi(e.Effect != DragDropEffects.None ? hi : -1);
        }

        void OnListDrop(object sender, DragEventArgs e)
        {
            string[] files = DropFiles(e.Data);
            if (files == null && VirtualDrop.Has(e.Data))
            {
                int vhi;
                string vt = DropTarget(e, new string[0], out vhi);
                SetDropHi(-1);
                if (vt != null && vt != PC) { SaveVirtual(e.Data, vt); e.Effect = DragDropEffects.Copy; }
                else e.Effect = DragDropEffects.None;
                return;
            }
            int hi;
            string target = files == null ? null : DropTarget(e, files, out hi);
            SetDropHi(-1);
            DragDropEffects eff = DropEffect(e, files, target);
            DoDrop(files, target, eff);
            // 이동은 이 앱이 직접 하므로, 원본 프로그램이 지우지 않도록 '아무것도 안 함'으로 알림
            e.Effect = eff == DragDropEffects.Move ? DragDropEffects.None : eff;
        }

        void DoDrop(string[] files, string target, DragDropEffects eff)
        {
            if (files == null || target == null) return;
            if (eff == DragDropEffects.Move) FileOps.Move(this, files, target, null);
            else if (eff == DragDropEffects.Copy) FileOps.Copy(this, files, target, null);
        }

        // 탭 위로 끌어 놓을 때 (그 탭의 폴더가 대상)
        public void TabDragOver(DragEventArgs e)
        {
            string[] files = DropFiles(e.Data);
            if (files == null && VirtualDrop.Has(e.Data)) { e.Effect = CanWrite ? VirtualEffect(e) : DragDropEffects.None; return; }
            e.Effect = CanWrite ? DropEffect(e, files, path) : DragDropEffects.None;
        }

        public void TabDrop(DragEventArgs e)
        {
            string[] files = DropFiles(e.Data);
            if (!CanWrite) { e.Effect = DragDropEffects.None; return; }
            if (files == null && VirtualDrop.Has(e.Data)) { SaveVirtual(e.Data, path); e.Effect = DragDropEffects.Copy; return; }
            DragDropEffects eff = DropEffect(e, files, path);
            DoDrop(files, path, eff);
            e.Effect = eff == DragDropEffects.Move ? DragDropEffects.None : eff;
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                DisposeWatcher();
                lock (thumbLock) { thumbGen++; thumbQueue.Clear(); }
                thumbs.Dispose();
                refreshTimer.Dispose(); previewTimer.Dispose(); filterTimer.Dispose(); refocusTimer.Dispose();
                labelTimer.Dispose();
                if (labelTip != null) labelTip.Dispose();
                loadGen++;
            }
            base.Dispose(disposing);
        }
    }

    // 긴 이름 팝업 창: 활성화되지 않고, 마우스는 아래 목록으로 그대로 통과 (두 번 클릭·끌기 그대로)
    // 이름 바꾸기 칸: 복사·잘라내기·붙여넣기·모두 선택·되돌리기 키를 칸이 먼저 처리
    // (앱 단축키 Ctrl+C = 파일 복사 등으로 넘어가지 않게)
    class RenameBox : TextBox
    {
        protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
        {
            switch (keyData)
            {
                case Keys.Control | Keys.C:
                case Keys.Control | Keys.Insert: Copy(); return true;
                case Keys.Control | Keys.X:
                case Keys.Shift | Keys.Delete: Cut(); return true;
                case Keys.Control | Keys.V:
                case Keys.Shift | Keys.Insert: Paste(); return true;
                case Keys.Control | Keys.A: SelectAll(); return true;
                case Keys.Control | Keys.Z: Undo(); return true;
            }
            return base.ProcessCmdKey(ref msg, keyData);
        }
    }

    class LabelTip : Form
    {
        string text = "";
        Font font;
        readonly System.Windows.Forms.Timer check = new System.Windows.Forms.Timer();
        public Func<bool> StillValid;   // 아니면 스스로 숨음 (다른 앱으로 바꿨을 때 등)

        public LabelTip()
        {
            check.Interval = 250;
            check.Tick += delegate
            {
                bool ok = false;
                try { ok = StillValid != null && StillValid(); } catch { }
                if (!ok) Hide();
            };
            FormBorderStyle = FormBorderStyle.None;
            ShowInTaskbar = false;
            StartPosition = FormStartPosition.Manual;
            TopMost = true;
            BackColor = Color.White;
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint, true);
        }

        protected override bool ShowWithoutActivation { get { return true; } }

        protected override CreateParams CreateParams
        {
            get
            {
                CreateParams cp = base.CreateParams;
                cp.ExStyle |= 0x08000000 | 0x80;   // 활성화 안 함 · 작업 표시줄 없음
                return cp;
            }
        }

        protected override void WndProc(ref Message m)
        {
            if (m.Msg == 0x84) { m.Result = (IntPtr)(-1); return; }   // WM_NCHITTEST → HTTRANSPARENT: 마우스는 아래 목록으로
            if (m.Msg == 0x21) { m.Result = (IntPtr)3; return; }      // WM_MOUSEACTIVATE → MA_NOACTIVATE
            base.WndProc(ref m);
        }

        public void ShowText(string t, Font f, Rectangle screen)
        {
            text = t ?? ""; font = f;
            Rectangle wa = Screen.FromPoint(screen.Location).WorkingArea;
            if (screen.Right > wa.Right) screen.X = Math.Max(wa.Left, wa.Right - screen.Width);
            if (screen.Width > wa.Width) screen.Width = wa.Width;
            Bounds = screen;
            Invalidate();
            if (!Visible) Show();
            check.Start();
        }

        protected override void OnVisibleChanged(EventArgs e)
        {
            base.OnVisibleChanged(e);
            if (!Visible) check.Stop();
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing) check.Dispose();
            base.Dispose(disposing);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.Clear(Color.White);
            using (Pen p = new Pen(Color.FromArgb(118, 118, 118))) g.DrawRectangle(p, 0, 0, Width - 1, Height - 1);
            if (font != null)
                TextRenderer.DrawText(g, text, font, new Rectangle(Ui.S(3), 0, Width - Ui.S(4), Height), Color.Black,
                    TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis);
        }
    }
}
