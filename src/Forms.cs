using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Threading;
using System.Windows.Forms;

namespace QuadPane
{
    static class F
    {
        public static Label Lbl(Control parent, string text, int x, int y, int w)
        {
            Label l = new Label(); l.Text = text; l.AutoSize = false; l.TextAlign = ContentAlignment.MiddleLeft;
            l.SetBounds(Ui.S(x), Ui.S(y), Ui.S(w), Ui.S(24)); parent.Controls.Add(l); return l;
        }
        public static TextBox Txt(Control parent, string text, int x, int y, int w)
        {
            TextBox t = new TextBox(); t.Text = text ?? ""; t.SetBounds(Ui.S(x), Ui.S(y), Ui.S(w), Ui.S(24)); parent.Controls.Add(t); return t;
        }
        public static Button Btn(Control parent, string text, int x, int y, int w, EventHandler h)
        {
            Button b = new Button(); b.Text = text; b.SetBounds(Ui.S(x), Ui.S(y), Ui.S(w), Ui.S(28)); if (h != null) b.Click += h; parent.Controls.Add(b); return b;
        }
        public static CheckBox Chk(Control parent, string text, bool value, int x, int y, int w)
        {
            CheckBox c = new CheckBox(); c.Text = text; c.Checked = value; c.AutoSize = false; c.SetBounds(Ui.S(x), Ui.S(y), Ui.S(w), Ui.S(24)); parent.Controls.Add(c); return c;
        }
        public static ComboBox Combo(Control parent, string[] items, int sel, int x, int y, int w)
        {
            ComboBox c = new ComboBox(); c.DropDownStyle = ComboBoxStyle.DropDownList; c.Items.AddRange(items); c.SelectedIndex = Math.Max(0, Math.Min(items.Length - 1, sel));
            c.SetBounds(Ui.S(x), Ui.S(y), Ui.S(w), Ui.S(24)); parent.Controls.Add(c); return c;
        }
        public static NumericUpDown Num(Control parent, int min, int max, int value, int x, int y, int w)
        {
            NumericUpDown n = new NumericUpDown(); n.Minimum = min; n.Maximum = max; n.Value = Math.Max(min, Math.Min(max, value));
            n.SetBounds(Ui.S(x), Ui.S(y), Ui.S(w), Ui.S(24)); parent.Controls.Add(n); return n;
        }
        public static void Setup(Form f, string title, int w, int h, bool sizable)
        {
            f.Text = title; f.Font = Ui.Font; f.AutoScaleMode = AutoScaleMode.None; f.StartPosition = FormStartPosition.CenterParent;
            f.ShowInTaskbar = false; f.MinimizeBox = false;
            f.ClientSize = new Size(Ui.S(w), Ui.S(h));
            if (!sizable) { f.FormBorderStyle = FormBorderStyle.FixedDialog; f.MaximizeBox = false; }
            Icon ic = Program.AppIcon(); if (ic != null) f.Icon = ic;
        }
        public static string PickFolder(IWin32Window owner, string start)
        {
            using (FolderBrowserDialog d = new FolderBrowserDialog())
            {
                d.Description = "폴더를 고르세요";
                if (!string.IsNullOrEmpty(start) && Directory.Exists(start)) d.SelectedPath = start;
                return d.ShowDialog(owner) == DialogResult.OK ? d.SelectedPath : null;
            }
        }
    }

    // ---------- 목록 정리 (즐겨찾기 · 작업 공간) ----------
    class ListManagerDialog<T> : Form where T : class
    {
        readonly List<T> items;
        readonly Func<T, string[]> cells;
        readonly Func<T, string> getName;
        readonly Action<T, string> setName;
        readonly ListView list;

        public ListManagerDialog(string title, List<T> items, string[] columns, int[] widths, Func<T, string[]> cells, Func<T, string> getName, Action<T, string> setName)
        {
            this.items = items; this.cells = cells; this.getName = getName; this.setName = setName;
            F.Setup(this, title, 660, 380, true);
            MinimumSize = new Size(Ui.S(480), Ui.S(300));
            list = new ListView();
            list.View = View.Details; list.FullRowSelect = true; list.HideSelection = false; list.MultiSelect = false; list.Dock = DockStyle.Fill;
            for (int i = 0; i < columns.Length; i++) list.Columns.Add(columns[i], Ui.S(widths[i]));
            FlowLayoutPanel side = new FlowLayoutPanel();
            side.Dock = DockStyle.Right; side.Width = Ui.S(120); side.FlowDirection = FlowDirection.TopDown; side.Padding = new Padding(Ui.S(8));
            side.Controls.Add(B("위로", delegate { MoveItem(-1); }));
            side.Controls.Add(B("아래로", delegate { MoveItem(1); }));
            side.Controls.Add(B("이름 바꾸기", delegate { Rename(); }));
            side.Controls.Add(B("삭제", delegate { Delete(); }));
            Button close = B("닫기", delegate { Close(); });
            close.Margin = new Padding(0, Ui.S(24), 0, 0);
            side.Controls.Add(close);
            CancelButton = close;
            Controls.Add(list); Controls.Add(side);
            list.DoubleClick += delegate { Rename(); };
            Fill(0);
        }

        Button B(string t, EventHandler h) { Button b = new Button(); b.Text = t; b.Size = new Size(Ui.S(100), Ui.S(30)); b.Click += h; return b; }

        void Fill(int sel)
        {
            list.Items.Clear();
            foreach (T it in items) list.Items.Add(new ListViewItem(cells(it)));
            if (sel >= 0 && sel < list.Items.Count) { list.Items[sel].Selected = true; list.Items[sel].Focused = true; }
        }

        int Sel { get { return list.SelectedIndices.Count > 0 ? list.SelectedIndices[0] : -1; } }

        void MoveItem(int d)
        {
            int i = Sel, j = i + d;
            if (i < 0 || j < 0 || j >= items.Count) return;
            T x = items[i]; items.RemoveAt(i); items.Insert(j, x);
            Fill(j); list.Focus();
        }

        void Rename()
        {
            int i = Sel;
            if (i < 0) return;
            string n = InputBox.Show(this, "이름 바꾸기", "표시할 이름:", getName(items[i]));
            if (n == null || n.Trim().Length == 0) return;
            setName(items[i], n.Trim());
            Fill(i);
        }

        void Delete()
        {
            int i = Sel;
            if (i < 0) return;
            if (!Ui.Ask(this, "'" + getName(items[i]) + "'을(를) 지울까요?")) return;
            items.RemoveAt(i);
            Fill(Math.Min(i, items.Count - 1));
        }
    }

    // ---------- 본문 검색 ----------
    class SearchForm : Form
    {
        readonly MainForm main;
        readonly TextBox tLoc, tName, tText;
        readonly CheckBox cSub, cCase;
        readonly Button bStart, bStop;
        readonly Label lStatus;
        readonly ShareListView list;
        readonly PreviewPane preview;
        readonly System.Windows.Forms.Timer previewTimer, flushTimer;
        volatile bool cancel;
        int gen;
        readonly List<ListViewItem> pending = new List<ListViewItem>();
        string progress;
        bool running;

        public SearchForm(MainForm m, string start)
        {
            main = m;
            F.Setup(this, "검색 - " + Program.AppName, 1100, 680, true);
            MinimizeBox = true; MaximizeBox = true;
            MinimumSize = new Size(Ui.S(700), Ui.S(420));

            Panel top = new Panel(); top.Dock = DockStyle.Top; top.Height = Ui.S(112); top.BackColor = Ui.NavBack; top.Width = ClientSize.Width;
            F.Lbl(top, "찾을 위치", 12, 10, 70);
            tLoc = F.Txt(top, start, 86, 10, 600); tLoc.Anchor = AnchorStyles.Left | AnchorStyles.Top | AnchorStyles.Right;
            Button bBrowse = F.Btn(top, "찾아보기...", 694, 8, 90, delegate { string p = F.PickFolder(this, tLoc.Text); if (p != null) tLoc.Text = p; });
            Button bCur = F.Btn(top, "현재 폴더", 790, 8, 90, delegate { FolderView v = main.ActiveView; if (v != null && v.Path != FolderView.PC) tLoc.Text = v.Path; });
            bBrowse.Anchor = bCur.Anchor = AnchorStyles.Top | AnchorStyles.Right;
            F.Lbl(top, "파일 이름", 12, 42, 70);
            tName = F.Txt(top, "", 86, 42, 260);
            Native.SetCue(tName, "예: *.hwp;*.pdf 또는 이름 일부 (비우면 모두)");
            F.Lbl(top, "내용", 362, 42, 40);
            tText = F.Txt(top, "", 404, 42, 282); tText.Anchor = AnchorStyles.Left | AnchorStyles.Top | AnchorStyles.Right;
            Native.SetCue(tText, "본문에 들어 있는 말 (빈칸으로 나누면 모두 포함)");
            cSub = F.Chk(top, "하위 폴더 포함", true, 86, 76, 130);
            cCase = F.Chk(top, "대소문자 구분", false, 222, 76, 130);
            bStart = F.Btn(top, "검색", 694, 40, 90, delegate { Start(); });
            bStop = F.Btn(top, "중지", 790, 40, 90, delegate { cancel = true; });
            bStart.Anchor = bStop.Anchor = AnchorStyles.Top | AnchorStyles.Right;
            bStop.Enabled = false;
            lStatus = F.Lbl(top, "본문 검색: 한글(hwp·hwpx) · 워드 · 엑셀 · 파워포인트 · 텍스트는 직접 읽고, PDF·예전 Office·메일은 윈도우 본문 필터로 읽습니다.", 362, 76, 520);
            lStatus.ForeColor = Ui.SubText; lStatus.AutoEllipsis = true; lStatus.Anchor = AnchorStyles.Left | AnchorStyles.Top | AnchorStyles.Right;
            AcceptButton = bStart;

            SplitContainer split = new SplitContainer();
            split.Size = new Size(1000, 500);
            split.Orientation = Orientation.Vertical;
            split.Panel1MinSize = Ui.S(200); split.Panel2MinSize = Ui.S(160);
            split.SplitterDistance = 620;
            split.Dock = DockStyle.Fill;
            split.BackColor = Ui.Line;
            split.Panel1.BackColor = split.Panel2.BackColor = Color.White;

            list = new ShareListView();
            list.View = View.Details; list.FullRowSelect = true; list.HideSelection = false; list.MultiSelect = true; list.Dock = DockStyle.Fill;
            list.BorderStyle = BorderStyle.None;
            list.Columns.Add("이름", Ui.S(220));
            list.Columns.Add("폴더", Ui.S(240));
            list.Columns.Add("수정한 날짜", Ui.S(130));
            ColumnHeader cs = list.Columns.Add("크기", Ui.S(80)); cs.TextAlign = HorizontalAlignment.Right;
            list.Columns.Add("찾은 내용", Ui.S(420));
            split.Panel1.Controls.Add(list);
            preview = new PreviewPane(); preview.Dock = DockStyle.Fill;
            split.Panel2.Controls.Add(preview);
            Controls.Add(split);
            Controls.Add(top);

            previewTimer = new System.Windows.Forms.Timer(); previewTimer.Interval = 220;
            previewTimer.Tick += delegate { previewTimer.Stop(); preview.ShowItem(CurrentItem(), false); };
            flushTimer = new System.Windows.Forms.Timer(); flushTimer.Interval = 250;
            flushTimer.Tick += delegate { Flush(); };
            list.SelectedIndexChanged += delegate { previewTimer.Stop(); previewTimer.Start(); };
            list.DoubleClick += delegate { FileItem f = CurrentItem(); if (f != null) OpenItem(f); };
            list.KeyDown += delegate (object s, KeyEventArgs e)
            {
                if (e.KeyCode == Keys.Enter) { FileItem f = CurrentItem(); if (f != null) OpenItem(f); e.Handled = true; }
                else if (e.KeyCode == Keys.C && e.Control) { CopyPaths(); e.Handled = true; }
            };
            list.MouseUp += delegate (object s, MouseEventArgs e) { if (e.Button == MouseButtons.Right && list.SelectedItems.Count > 0) ShowMenu(list.PointToScreen(e.Location)); };
            list.ColumnClick += delegate (object s, ColumnClickEventArgs e) { SortBy(e.Column); };
            list.ItemDrag += delegate
            {
                List<string> p = SelectedPaths();
                if (p.Count == 0) return;
                PreviewRegistry.ReleaseAll(p.ToArray());
                DataObject d = new DataObject();
                System.Collections.Specialized.StringCollection sc = new System.Collections.Specialized.StringCollection();
                sc.AddRange(p.ToArray()); d.SetFileDropList(sc);
                list.DoDragDrop(d, DragDropEffects.Copy | DragDropEffects.Move | DragDropEffects.Link);
            };
        }

        public void SetLocation(string p) { if (!running && !string.IsNullOrEmpty(p) && p != FolderView.PC) tLoc.Text = p; }

        protected override void OnShown(EventArgs e) { base.OnShown(e); tText.Focus(); }

        FileItem CurrentItem()
        {
            if (list.SelectedItems.Count == 0) return null;
            ListViewItem it = list.FocusedItem != null && list.FocusedItem.Selected ? list.FocusedItem : list.SelectedItems[0];
            return it.Tag as FileItem;
        }

        List<string> SelectedPaths()
        {
            List<string> l = new List<string>();
            foreach (ListViewItem it in list.SelectedItems) { FileItem f = it.Tag as FileItem; if (f != null) l.Add(f.Path); }
            return l;
        }

        void CopyPaths()
        {
            List<string> p = SelectedPaths();
            if (p.Count > 0) try { Clipboard.SetText(string.Join("\r\n", p.ToArray())); } catch { }
        }

        void OpenItem(FileItem f)
        {
            if (f.IsDir) main.ShowInActiveView(f.Path);
            else Shell.Open(this, f.Path);
        }

        void ShowMenu(Point screen)
        {
            FileItem f = CurrentItem();
            if (f == null) return;
            ContextMenuStrip m = Ui.NewMenu();
            m.Items.Add("열기", null, delegate { OpenItem(f); });
            m.Items.Add("현재 창에서 파일 위치 열기", null, delegate { main.ShowInActiveView(f.Path); });
            m.Items.Add("새 탭에서 파일 위치 열기", null, delegate { main.ShowInNewTab(f.Path); });
            m.Items.Add("탐색기에서 보기", null, delegate { Shell.ShowInExplorer(f.Path, true); });
            m.Items.Add(new ToolStripSeparator());
            m.Items.Add("경로 복사", null, delegate { CopyPaths(); });
            m.Items.Add("윈도우 메뉴...", null, delegate { ShellMenu.Show(list, new string[] { f.Path }, screen, null, false, null); });
            m.Closed += delegate { Program.Post(delegate { m.Dispose(); }); };
            m.Show(screen);
        }

        int sortCol = -1; bool sortAsc = true;

        void SortBy(int col)
        {
            if (col == sortCol) sortAsc = !sortAsc; else { sortCol = col; sortAsc = true; }
            int c = col; bool asc = sortAsc;
            list.ListViewItemSorter = new ItemComparer(c, asc);
            list.Sort();
        }

        class ItemComparer : System.Collections.IComparer
        {
            readonly int col; readonly bool asc;
            public ItemComparer(int c, bool a) { col = c; asc = a; }
            public int Compare(object x, object y)
            {
                FileItem a = ((ListViewItem)x).Tag as FileItem, b = ((ListViewItem)y).Tag as FileItem;
                int r;
                if (col == 2) r = a.Modified.CompareTo(b.Modified);
                else if (col == 3) r = a.Size.CompareTo(b.Size);
                else r = string.Compare(((ListViewItem)x).SubItems[col].Text, ((ListViewItem)y).SubItems[col].Text, StringComparison.CurrentCultureIgnoreCase);
                return asc ? r : -r;
            }
        }

        void Start()
        {
            string root = tLoc.Text.Trim().Trim('"');
            if (!Directory.Exists(root)) { Ui.Error(this, "찾을 위치가 없습니다.\n" + root); return; }
            string name = tName.Text.Trim(), text = tText.Text.Trim();
            if (name.Length == 0 && text.Length == 0) { Ui.Error(this, "파일 이름이나 내용 중 하나는 넣어 주세요."); return; }
            cancel = true;
            int g = ++gen;
            cancel = false;
            list.Items.Clear();
            list.ListViewItemSorter = null;
            preview.ClearPreview();
            lock (pending) pending.Clear();
            Func<string, bool> nameOk = TextExtract.NameMatcher(name);
            string[] words = text.Split(new char[] { ' ', '\t' }, StringSplitOptions.RemoveEmptyEntries);
            bool sub = cSub.Checked, mc = cCase.Checked;
            running = true;
            bStart.Enabled = false; bStop.Enabled = true;
            flushTimer.Start();
            Thread t = new Thread(delegate () { Work(g, root, nameOk, words, sub, mc); });
            t.IsBackground = true;
            t.SetApartmentState(ApartmentState.STA);
            t.Start();
        }

        void Work(int g, string root, Func<string, bool> nameOk, string[] words, bool sub, bool matchCase)
        {
            int seen = 0, found = 0;
            Stack<string> st = new Stack<string>();
            st.Push(root);
            DateTime start = DateTime.Now;
            while (st.Count > 0 && !cancel && g == gen)
            {
                string dir = st.Pop();
                progress = dir;
                List<string> subs = new List<string>();
                try
                {
                    foreach (FileSystemInfo fi in new DirectoryInfo(dir).EnumerateFileSystemInfos())
                    {
                        if (cancel || g != gen) break;
                        FileAttributes a;
                        try { a = fi.Attributes; } catch { continue; }
                        bool hidden = (a & FileAttributes.Hidden) != 0;
                        if (hidden && (a & FileAttributes.System) != 0) continue;
                        if (hidden && !AppSettings.ShowHidden) continue;
                        bool isDir = (a & FileAttributes.Directory) != 0;
                        if (isDir)
                        {
                            if (sub && (a & FileAttributes.ReparsePoint) == 0) subs.Add(fi.FullName);
                            if (words.Length == 0 && nameOk(fi.Name)) { Add(fi, true, null); found++; }
                            continue;
                        }
                        if (!nameOk(fi.Name)) continue;
                        seen++;
                        if (words.Length == 0) { Add(fi, false, null); found++; continue; }
                        long size = 0;
                        try { size = ((FileInfo)fi).Length; } catch { }
                        string ext = Path.GetExtension(fi.Name);
                        if (!TextExtract.CanRead(ext) || size > 300L * 1024 * 1024) continue;
                        progress = fi.FullName;
                        string body = null;
                        try { body = TextExtract.Get(fi.FullName, 4000000); } catch { }
                        string snip;
                        if (TextExtract.Match(body, words, matchCase, out snip)) { Add(fi, false, snip); found++; }
                    }
                }
                catch { }
                subs.Sort(delegate (string x, string y) { return string.Compare(y, x, StringComparison.CurrentCultureIgnoreCase); });
                foreach (string s in subs) st.Push(s);
                progress = "확인한 파일 " + seen.ToString("#,0") + "개 · 찾은 항목 " + found.ToString("#,0") + "개 · " + dir;
            }
            bool stopped = cancel;
            double secs = (DateTime.Now - start).TotalSeconds;
            Program.Post(delegate
            {
                if (g != gen) return;
                Flush();
                flushTimer.Stop();
                running = false;
                bStart.Enabled = true; bStop.Enabled = false;
                lStatus.Text = (stopped ? "중지함 · " : "끝 · ") + "확인한 파일 " + seen.ToString("#,0") + "개 · 찾은 항목 " + list.Items.Count.ToString("#,0") + "개 (" + secs.ToString("0.0") + "초)";
            });
        }

        void Add(FileSystemInfo fi, bool isDir, string snippet)
        {
            FileItem f = new FileItem();
            f.Name = fi.Name; f.Path = fi.FullName; f.IsDir = isDir; f.Ext = isDir ? "" : Path.GetExtension(fi.Name);
            try { f.Modified = fi.LastWriteTime; } catch { }
            if (!isDir) try { f.Size = ((FileInfo)fi).Length; } catch { }
            ListViewItem it = new ListViewItem(new string[] { f.Name, Path.GetDirectoryName(f.Path), Ui.Date(f.Modified), isDir ? "" : Ui.SizeKB(f.Size), snippet ?? "" });
            it.Tag = f;
            lock (pending) pending.Add(it);
        }

        void Flush()
        {
            ListViewItem[] add;
            lock (pending) { add = pending.ToArray(); pending.Clear(); }
            if (add.Length > 0)
            {
                foreach (ListViewItem it in add)
                {
                    FileItem f = (FileItem)it.Tag;
                    it.ImageIndex = Shell.IsPerFile(f.Path, f.IsDir, false) ? Shell.GenericIcon(f.Path, f.IsDir, false) : Shell.IconIndex(f.Path, f.IsDir, false);
                }
                list.BeginUpdate();
                list.Items.AddRange(add);
                list.EndUpdate();
                if (list.Items.Count == add.Length && list.Items.Count > 0) { list.Items[0].Selected = true; list.Items[0].Focused = true; }
            }
            if (running && progress != null) lStatus.Text = "찾는 중 · " + progress;
        }

        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            cancel = true;
            gen++;
            flushTimer.Stop();
            preview.ClearPreview();
            base.OnFormClosing(e);
        }
    }

    // ---------- 두 창 폴더 비교 ----------
    class CompareForm : Form
    {
        readonly MainForm main;
        readonly string left;
        readonly ComboBox cRight;
        readonly CheckBox cSub, cSame;
        readonly ListView list;
        readonly Label lStatus;
        readonly Button bCompare;
        List<DiffItem> diffs = new List<DiffItem>();
        string right;
        bool busy;

        static readonly Color[] KindColors = {
            Color.FromArgb(20, 120, 60), Color.FromArgb(30, 90, 190), Color.FromArgb(190, 100, 0), Color.FromArgb(140, 60, 170), Color.FromArgb(200, 40, 40), Color.FromArgb(120, 126, 134) };

        public CompareForm(MainForm m, string leftPath, List<KeyValuePair<int, string>> others)
        {
            main = m; left = leftPath;
            F.Setup(this, "두 폴더 비교 - " + Program.AppName, 980, 620, true);
            MaximizeBox = true;
            MinimumSize = new Size(Ui.S(700), Ui.S(400));
            Panel top = new Panel(); top.Dock = DockStyle.Top; top.Height = Ui.S(104); top.BackColor = Ui.NavBack; top.Width = ClientSize.Width;
            F.Lbl(top, "왼쪽", 12, 10, 50);
            TextBox tl = F.Txt(top, left, 66, 10, 790); tl.ReadOnly = true; tl.Anchor = AnchorStyles.Left | AnchorStyles.Top | AnchorStyles.Right;
            F.Lbl(top, "오른쪽", 12, 40, 50);
            cRight = new ComboBox(); cRight.DropDownStyle = ComboBoxStyle.DropDown; cRight.SetBounds(Ui.S(66), Ui.S(40), Ui.S(690), Ui.S(24));
            cRight.Anchor = AnchorStyles.Left | AnchorStyles.Top | AnchorStyles.Right;
            foreach (KeyValuePair<int, string> o in others)
                if (o.Value != null && o.Value != FolderView.PC && !string.Equals(o.Value, left, StringComparison.OrdinalIgnoreCase)) cRight.Items.Add(o.Value);
            if (cRight.Items.Count > 0) cRight.SelectedIndex = 0;
            top.Controls.Add(cRight);
            Button br = F.Btn(top, "찾아보기...", 764, 38, 92, delegate { string p = F.PickFolder(this, cRight.Text); if (p != null) cRight.Text = p; });
            br.Anchor = AnchorStyles.Top | AnchorStyles.Right;
            cSub = F.Chk(top, "하위 폴더까지 비교", false, 66, 72, 160);
            cSame = F.Chk(top, "같은 항목도 보기", false, 232, 72, 150);
            cSame.CheckedChanged += delegate { Fill(); };
            bCompare = F.Btn(top, "비교", 764, 70, 92, delegate { Run(); });
            bCompare.Anchor = AnchorStyles.Top | AnchorStyles.Right;

            Panel bottom = new Panel(); bottom.Dock = DockStyle.Bottom; bottom.Height = Ui.S(74); bottom.BackColor = Ui.NavBack; bottom.Width = ClientSize.Width;
            lStatus = F.Lbl(bottom, "", 12, 6, 900); lStatus.ForeColor = Ui.SubText; lStatus.Anchor = AnchorStyles.Left | AnchorStyles.Top | AnchorStyles.Right;
            F.Btn(bottom, "모두 체크", 12, 36, 86, delegate { foreach (ListViewItem it in list.Items) it.Checked = true; });
            F.Btn(bottom, "체크 해제", 104, 36, 86, delegate { foreach (ListViewItem it in list.Items) it.Checked = false; });
            F.Btn(bottom, "체크한 항목 → 오른쪽으로 복사", 210, 36, 220, delegate { CopyChecked(true); });
            F.Btn(bottom, "← 체크한 항목 왼쪽으로 복사", 436, 36, 210, delegate { CopyChecked(false); });
            F.Btn(bottom, "새것으로 양쪽 맞추기", 652, 36, 160, delegate { SyncNewer(); });
            Button close = F.Btn(bottom, "닫기", 870, 36, 92, delegate { Close(); });
            close.Anchor = AnchorStyles.Top | AnchorStyles.Right;
            CancelButton = close;

            list = new ListView();
            list.View = View.Details; list.FullRowSelect = true; list.CheckBoxes = true; list.HideSelection = false; list.Dock = DockStyle.Fill;
            list.Columns.Add("상태", Ui.S(110));
            list.Columns.Add("이름", Ui.S(330));
            ColumnHeader a = list.Columns.Add("왼쪽 크기", Ui.S(90)); a.TextAlign = HorizontalAlignment.Right;
            list.Columns.Add("왼쪽 수정한 날짜", Ui.S(140));
            ColumnHeader b = list.Columns.Add("오른쪽 크기", Ui.S(90)); b.TextAlign = HorizontalAlignment.Right;
            list.Columns.Add("오른쪽 수정한 날짜", Ui.S(140));
            list.HandleCreated += delegate { Native.ExplorerTheme(list.Handle); };
            list.DoubleClick += delegate
            {
                if (list.SelectedItems.Count == 0) return;
                DiffItem d = (DiffItem)list.SelectedItems[0].Tag;
                string p = d.Kind == DiffKind.OnlyRight ? Path.Combine(right, d.Rel) : Path.Combine(left, d.Rel);
                if (!d.IsDir) Shell.Open(this, p);
            };
            Controls.Add(list); Controls.Add(bottom); Controls.Add(top);
            AcceptButton = bCompare;
        }

        protected override void OnShown(EventArgs e)
        {
            base.OnShown(e);
            if (cRight.Text.Length > 0) Run();
            else cRight.Focus();
        }

        void Run()
        {
            if (busy) return;
            string r = cRight.Text.Trim().Trim('"');
            if (!Directory.Exists(r)) { Ui.Error(this, "오른쪽 폴더가 없습니다.\n" + r); return; }
            if (string.Equals(r.TrimEnd('\\'), left.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase)) { Ui.Error(this, "같은 폴더입니다."); return; }
            right = r;
            busy = true; bCompare.Enabled = false; Cursor = Cursors.WaitCursor;
            lStatus.Text = "비교하는 중...";
            bool rec = cSub.Checked;
            ThreadPool.QueueUserWorkItem(delegate
            {
                List<DiffItem> res = null; string err = null;
                try { res = FolderComparer.Compare(left, r, rec); } catch (Exception ex) { err = ex.Message; }
                Program.Post(delegate
                {
                    if (IsDisposed) return;
                    busy = false; bCompare.Enabled = true; Cursor = Cursors.Default;
                    if (err != null) { lStatus.Text = "비교하지 못했습니다: " + err; return; }
                    diffs = res;
                    Fill();
                });
            });
        }

        void Fill()
        {
            list.BeginUpdate();
            list.Items.Clear();
            int[] counts = new int[6];
            foreach (DiffItem d in diffs)
            {
                counts[(int)d.Kind]++;
                if (d.Kind == DiffKind.Same && !cSame.Checked) continue;
                ListViewItem it = new ListViewItem(new string[] {
                    FolderComparer.KindText(d.Kind), d.Rel + (d.IsDir ? "\\" : ""),
                    d.LSize >= 0 ? Ui.SizeKB(d.LSize) : "", d.LSize >= 0 ? Ui.Date(d.LTime) : "",
                    d.RSize >= 0 ? Ui.SizeKB(d.RSize) : "", d.RSize >= 0 ? Ui.Date(d.RTime) : "" });
                it.Tag = d;
                it.ForeColor = KindColors[(int)d.Kind];
                it.Checked = d.Kind != DiffKind.Same && d.Kind != DiffKind.SizeDiff;
                list.Items.Add(it);
            }
            list.EndUpdate();
            lStatus.Text = "왼쪽에만 " + counts[0] + " · 오른쪽에만 " + counts[1] + " · 왼쪽이 새것 " + counts[2] + " · 오른쪽이 새것 " + counts[3] +
                " · 크기 다름(날짜 같음) " + counts[4] + " · 같음 " + counts[5] + (diffs.Count == counts[5] ? "   → 두 폴더가 같습니다." : "");
        }

        List<DiffItem> Checked()
        {
            List<DiffItem> l = new List<DiffItem>();
            foreach (ListViewItem it in list.Items) if (it.Checked) l.Add((DiffItem)it.Tag);
            return l;
        }

        void CopyChecked(bool toRight)
        {
            List<string> from = new List<string>(), to = new List<string>();
            int overwrite = 0, newerLost = 0;
            foreach (DiffItem d in Checked())
            {
                bool srcExists = toRight ? d.Kind != DiffKind.OnlyRight : d.Kind != DiffKind.OnlyLeft;
                if (!srcExists) continue;
                from.Add(Path.Combine(toRight ? left : right, d.Rel));
                to.Add(Path.Combine(toRight ? right : left, d.Rel));
                if (d.Kind == DiffKind.LeftNewer || d.Kind == DiffKind.RightNewer || d.Kind == DiffKind.SizeDiff || d.Kind == DiffKind.Same) overwrite++;
                if ((toRight && d.Kind == DiffKind.RightNewer) || (!toRight && d.Kind == DiffKind.LeftNewer)) newerLost++;
            }
            if (from.Count == 0) { Ui.Info(this, "복사할 항목이 없습니다. 복사할 쪽에 있는 항목을 체크하세요."); return; }
            string msg = from.Count + "개 항목을 " + (toRight ? "오른쪽" : "왼쪽") + " 폴더로 복사합니다.";
            if (overwrite > 0) msg += "\n그중 " + overwrite + "개는 같은 이름의 파일을 덮어씁니다.";
            if (newerLost > 0) msg += "\n주의: " + newerLost + "개는 받는 쪽 파일이 더 새것입니다.";
            if (!Ui.Ask(this, msg + "\n\n계속할까요?")) return;
            FileOps.CopyPairs(this, from.ToArray(), to.ToArray(), delegate (bool ok) { if (!IsDisposed) Run(); });
        }

        void SyncNewer()
        {
            List<string> f1 = new List<string>(), t1 = new List<string>(), f2 = new List<string>(), t2 = new List<string>();
            int skipped = 0;
            foreach (DiffItem d in diffs)
            {
                if (d.Kind == DiffKind.OnlyLeft || d.Kind == DiffKind.LeftNewer) { f1.Add(Path.Combine(left, d.Rel)); t1.Add(Path.Combine(right, d.Rel)); }
                else if (d.Kind == DiffKind.OnlyRight || d.Kind == DiffKind.RightNewer) { f2.Add(Path.Combine(right, d.Rel)); t2.Add(Path.Combine(left, d.Rel)); }
                else if (d.Kind == DiffKind.SizeDiff) skipped++;
            }
            if (f1.Count + f2.Count == 0) { Ui.Info(this, "맞출 항목이 없습니다." + (skipped > 0 ? "\n(크기만 다르고 날짜가 같은 " + skipped + "개는 어느 쪽이 맞는지 알 수 없어 건너뜁니다)" : "")); return; }
            string msg = "왼쪽 → 오른쪽 " + f1.Count + "개, 오른쪽 → 왼쪽 " + f2.Count + "개를 복사해 두 폴더를 새것으로 맞춥니다.";
            if (skipped > 0) msg += "\n크기만 다르고 날짜가 같은 " + skipped + "개는 건너뜁니다.";
            if (!Ui.Ask(this, msg + "\n\n계속할까요?")) return;
            Action second = delegate
            {
                if (f2.Count > 0) FileOps.CopyPairs(this, f2.ToArray(), t2.ToArray(), delegate (bool ok) { if (!IsDisposed) Run(); });
                else if (!IsDisposed) Run();
            };
            if (f1.Count > 0) FileOps.CopyPairs(this, f1.ToArray(), t1.ToArray(), delegate (bool ok) { second(); });
            else second();
        }
    }

    // ---------- 일괄 이름 바꾸기 ----------
    class RenameForm : Form
    {
        readonly string dir;
        readonly List<string> names = new List<string>();
        readonly List<bool> dirs = new List<bool>();
        readonly List<DateTime> times = new List<DateTime>();
        readonly TextBox tFind, tRep, tPre, tSuf, tNumSep, tDateSep, tExt;
        readonly CheckBox cRegex, cMatchCase, cNum, cDate, cExt;
        readonly ComboBox cNumPos, cDatePos, cDateSrc, cDateFmt, cCase;
        readonly NumericUpDown nStart, nDigits;
        readonly ListView list;
        readonly Label lStatus;
        readonly Button bApply, bUndo;
        List<string> preview = new List<string>();
        string[] problems = new string[0];
        List<KeyValuePair<string, string>> undo;

        public RenameForm(string folder, List<FileItem> items)
        {
            dir = folder;
            foreach (FileItem f in items) { names.Add(f.Name); dirs.Add(f.IsDir); times.Add(f.Modified); }
            F.Setup(this, "이름 일괄 바꾸기 (" + items.Count + "개) - " + Program.AppName, 900, 620, true);
            MaximizeBox = true;
            MinimumSize = new Size(Ui.S(760), Ui.S(480));
            Panel top = new Panel(); top.Dock = DockStyle.Top; top.Height = Ui.S(176); top.BackColor = Ui.NavBack; top.Width = ClientSize.Width;
            F.Lbl(top, "찾을 말", 12, 10, 60); tFind = F.Txt(top, "", 76, 10, 200);
            F.Lbl(top, "바꿀 말", 290, 10, 60); tRep = F.Txt(top, "", 352, 10, 200);
            cRegex = F.Chk(top, "정규식", false, 566, 10, 80); cMatchCase = F.Chk(top, "대소문자 구분", false, 650, 10, 130);
            F.Lbl(top, "앞에 붙이기", 12, 42, 80); tPre = F.Txt(top, "", 96, 42, 180);
            F.Lbl(top, "뒤에 붙이기", 290, 42, 80); tSuf = F.Txt(top, "", 374, 42, 178);
            F.Lbl(top, "(확장자 앞)", 556, 42, 100).ForeColor = Ui.SubText;
            cNum = F.Chk(top, "번호 붙이기", false, 12, 74, 100);
            cNumPos = F.Combo(top, new string[] { "앞에", "뒤에" }, 0, 116, 74, 70);
            F.Lbl(top, "시작", 196, 74, 34); nStart = F.Num(top, 0, 99999, 1, 232, 74, 70);
            F.Lbl(top, "자릿수", 312, 74, 46); nDigits = F.Num(top, 1, 9, 2, 360, 74, 50);
            F.Lbl(top, "구분", 420, 74, 34); tNumSep = F.Txt(top, "_", 456, 74, 40);
            cDate = F.Chk(top, "날짜 붙이기", false, 12, 106, 100);
            cDatePos = F.Combo(top, new string[] { "앞에", "뒤에" }, 0, 116, 106, 70);
            cDateSrc = F.Combo(top, new string[] { "수정한 날짜", "오늘" }, 0, 196, 106, 100);
            cDateFmt = F.Combo(top, new string[] { "yyMMdd", "yyyyMMdd", "yyyy-MM-dd", "yy.MM.dd" }, 0, 306, 106, 104);
            F.Lbl(top, "구분", 420, 106, 34); tDateSep = F.Txt(top, "_", 456, 106, 40);
            F.Lbl(top, "대소문자", 12, 140, 64); cCase = F.Combo(top, new string[] { "그대로", "소문자", "대문자" }, 0, 80, 140, 90);
            cExt = F.Chk(top, "확장자 바꾸기", false, 196, 140, 110); tExt = F.Txt(top, "", 310, 140, 90);

            Panel bottom = new Panel(); bottom.Dock = DockStyle.Bottom; bottom.Height = Ui.S(46); bottom.BackColor = Ui.NavBack; bottom.Width = ClientSize.Width;
            lStatus = F.Lbl(bottom, "", 12, 10, 520); lStatus.Anchor = AnchorStyles.Left | AnchorStyles.Top | AnchorStyles.Right;
            bApply = F.Btn(bottom, "바꾸기", 600, 9, 90, delegate { Apply(); });
            bUndo = F.Btn(bottom, "되돌리기", 696, 9, 90, delegate { Undo(); });
            Button close = F.Btn(bottom, "닫기", 792, 9, 90, delegate { Close(); });
            bApply.Anchor = bUndo.Anchor = close.Anchor = AnchorStyles.Top | AnchorStyles.Right;
            bUndo.Enabled = false;
            CancelButton = close;

            list = new ListView();
            list.View = View.Details; list.FullRowSelect = true; list.Dock = DockStyle.Fill; list.HideSelection = false;
            list.Columns.Add("지금 이름", Ui.S(330)); list.Columns.Add("새 이름", Ui.S(360)); list.Columns.Add("확인", Ui.S(140));
            list.HandleCreated += delegate { Native.ExplorerTheme(list.Handle); };
            Controls.Add(list); Controls.Add(bottom); Controls.Add(top);

            EventHandler upd = delegate { Recalc(); };
            foreach (Control c in top.Controls)
            {
                if (c is TextBox) c.TextChanged += upd;
                else if (c is CheckBox) ((CheckBox)c).CheckedChanged += upd;
                else if (c is ComboBox) ((ComboBox)c).SelectedIndexChanged += upd;
                else if (c is NumericUpDown) ((NumericUpDown)c).ValueChanged += upd;
            }
            Recalc();
        }

        RenameOptions Options()
        {
            RenameOptions o = new RenameOptions();
            o.Find = tFind.Text; o.Replace = tRep.Text; o.Regex = cRegex.Checked; o.IgnoreCase = !cMatchCase.Checked;
            o.Prefix = tPre.Text; o.Suffix = tSuf.Text;
            o.Number = cNum.Checked; o.NumberFront = cNumPos.SelectedIndex == 0; o.Start = (int)nStart.Value; o.Digits = (int)nDigits.Value; o.NumberSep = tNumSep.Text;
            o.Date = cDate.Checked; o.DateFront = cDatePos.SelectedIndex == 0; o.DateToday = cDateSrc.SelectedIndex == 1; o.DateFormat = (string)cDateFmt.SelectedItem; o.DateSep = tDateSep.Text;
            o.Case = cCase.SelectedIndex;
            o.ChangeExt = cExt.Checked; o.NewExt = tExt.Text;
            return o;
        }

        void Recalc()
        {
            RenameOptions o = Options();
            preview = new List<string>();
            string err = null;
            for (int i = 0; i < names.Count; i++)
            {
                string n;
                try { n = RenameRules.Apply(o, names[i], dirs[i], times[i], i, DateTime.Now); }
                catch (Exception ex) { n = names[i]; err = "정규식 오류: " + ex.Message; }
                preview.Add(n);
            }
            problems = RenameRules.Check(dir, names, preview);
            int changed = 0, bad = 0;
            list.BeginUpdate();
            list.Items.Clear();
            for (int i = 0; i < names.Count; i++)
            {
                bool ch = names[i] != preview[i];
                if (ch) changed++;
                if (problems[i] != null) bad++;
                ListViewItem it = new ListViewItem(new string[] { names[i], preview[i], problems[i] ?? (ch ? "바뀜" : "그대로") });
                if (problems[i] != null) it.ForeColor = Color.FromArgb(200, 40, 40);
                else if (!ch) it.ForeColor = Ui.SubText;
                list.Items.Add(it);
            }
            list.EndUpdate();
            lStatus.Text = err ?? (changed + "개가 바뀝니다" + (bad > 0 ? " · 문제 " + bad + "개 (빨간색)를 고쳐야 바꿀 수 있습니다" : ""));
            lStatus.ForeColor = (err != null || bad > 0) ? Color.FromArgb(200, 40, 40) : Ui.SubText;
            bApply.Enabled = err == null && bad == 0 && changed > 0;
        }

        void Apply()
        {
            List<string> olds = new List<string>(names), news = new List<string>(preview);
            List<string> paths = new List<string>();
            for (int i = 0; i < olds.Count; i++) if (olds[i] != news[i]) paths.Add(Path.Combine(dir, olds[i]));
            FileOps.NotifyBefore(paths.ToArray());
            string err;
            List<KeyValuePair<string, string>> done = RenameRules.Execute(dir, olds, news, out err);
            FileOps.NotifyChanged(new string[] { dir });
            if (err != null) { Ui.Error(this, "이름을 바꾸지 못했습니다. 바꾸기 전으로 되돌렸습니다.\n" + err); return; }
            undo = done;
            for (int i = 0; i < names.Count; i++) names[i] = news[i];
            bUndo.Enabled = undo.Count > 0;
            tFind.Text = tRep.Text = tPre.Text = tSuf.Text = "";
            cNum.Checked = cDate.Checked = cExt.Checked = false;
            cCase.SelectedIndex = 0;
            Recalc();
            lStatus.Text = done.Count + "개 이름을 바꿨습니다. 잘못 바꿨으면 [되돌리기]를 누르세요.";
            lStatus.ForeColor = Ui.Accent;
        }

        void Undo()
        {
            if (undo == null || undo.Count == 0) return;
            List<string> olds = new List<string>(), news = new List<string>();
            foreach (KeyValuePair<string, string> u in undo) { olds.Add(Path.GetFileName(u.Key)); news.Add(Path.GetFileName(u.Value)); }
            List<string> paths = new List<string>();
            foreach (string o in olds) paths.Add(Path.Combine(dir, o));
            FileOps.NotifyBefore(paths.ToArray());
            string err;
            RenameRules.Execute(dir, olds, news, out err);
            FileOps.NotifyChanged(new string[] { dir });
            if (err != null) { Ui.Error(this, "되돌리지 못했습니다.\n" + err); return; }
            for (int i = 0; i < names.Count; i++)
            {
                int k = olds.IndexOf(names[i]);
                if (k >= 0) names[i] = news[k];
            }
            undo = null;
            bUndo.Enabled = false;
            Recalc();
            lStatus.Text = "원래 이름으로 되돌렸습니다.";
        }
    }

    // ---------- 연결 앱 설정 ----------
    class AppsDialog : Form
    {
        readonly ListView list;

        public AppsDialog()
        {
            F.Setup(this, "연결 앱 설정", 820, 400, true);
            MinimumSize = new Size(Ui.S(640), Ui.S(320));
            Label help = new Label();
            help.Dock = DockStyle.Top; help.Height = Ui.S(46); help.Padding = new Padding(Ui.S(10), Ui.S(6), Ui.S(10), 0);
            help.ForeColor = Ui.SubText;
            help.Text = "파일을 고르고 오른쪽 클릭하면 확장자에 맞는 연결 앱이 메뉴 맨 위에 나옵니다. 대상이 비어 있으면 처음 쓸 때 이 PC에서 자동으로 찾습니다.\n대상에는 프로그램(.exe), 바로가기(.lnk), 웹 주소를 넣을 수 있습니다.";
            list = new ListView();
            list.View = View.Details; list.FullRowSelect = true; list.HideSelection = false; list.MultiSelect = false; list.Dock = DockStyle.Fill;
            list.Columns.Add("메뉴 이름", Ui.S(190)); list.Columns.Add("대상", Ui.S(330)); list.Columns.Add("확장자", Ui.S(150));
            FlowLayoutPanel side = new FlowLayoutPanel();
            side.Dock = DockStyle.Right; side.Width = Ui.S(124); side.FlowDirection = FlowDirection.TopDown; side.Padding = new Padding(Ui.S(8));
            side.Controls.Add(B("추가", delegate { Edit(-1); }));
            side.Controls.Add(B("편집", delegate { if (Sel >= 0) Edit(Sel); }));
            side.Controls.Add(B("삭제", delegate { if (Sel >= 0 && Ui.Ask(this, "지울까요?")) { AppSettings.Apps.RemoveAt(Sel); Fill(); } }));
            side.Controls.Add(B("자동 찾기", delegate { AutoFind(); }));
            side.Controls.Add(B("기본값으로", delegate
            {
                if (!Ui.Ask(this, "연결 앱 목록을 처음 상태(PDF 듀얼뷰어 · HWP&DOC 변환기 · 메일 경과 정리기)로 되돌릴까요?")) return;
                AppSettings.AppsLoaded = false; ExtApps.EnsureDefaults(); Fill();
            }));
            Button close = B("닫기", delegate { Close(); });
            close.Margin = new Padding(0, Ui.S(20), 0, 0);
            side.Controls.Add(close);
            CancelButton = close;
            Controls.Add(list); Controls.Add(side); Controls.Add(help);
            list.DoubleClick += delegate { if (Sel >= 0) Edit(Sel); };
            Fill();
        }

        Button B(string t, EventHandler h) { Button b = new Button(); b.Text = t; b.Size = new Size(Ui.S(104), Ui.S(30)); b.Click += h; return b; }
        int Sel { get { return list.SelectedIndices.Count > 0 ? list.SelectedIndices[0] : -1; } }

        void Fill()
        {
            int s = Sel;
            list.Items.Clear();
            foreach (ExternalApp a in AppSettings.Apps)
            {
                string t = string.IsNullOrEmpty(a.Target) ? "(자동으로 찾음)" + (string.IsNullOrEmpty(a.Web) ? "" : " · 없으면 웹 버전") : a.Target;
                list.Items.Add(new ListViewItem(new string[] { ExtApps.Label(a), t, a.Exts }));
            }
            if (s >= 0 && s < list.Items.Count) list.Items[s].Selected = true;
        }

        void AutoFind()
        {
            List<string> msg = new List<string>();
            foreach (ExternalApp a in AppSettings.Apps)
            {
                if (a.Key != ExtApps.KeyPdf && a.Key != ExtApps.KeyHwp) continue;
                string p = ExtApps.Detect(a);
                if (p != null) { a.Target = p; msg.Add(ExtApps.Label(a) + "\n   → " + p); }
                else msg.Add(ExtApps.Label(a) + "\n   → 찾지 못함" + (string.IsNullOrEmpty(a.Web) ? "" : " (웹 버전을 엽니다)"));
            }
            Fill();
            Ui.Info(this, msg.Count == 0 ? "자동으로 찾을 수 있는 앱이 목록에 없습니다." : string.Join("\n\n", msg.ToArray()));
        }

        void Edit(int i)
        {
            ExternalApp a = i >= 0 ? AppSettings.Apps[i].Clone() : new ExternalApp();
            using (Form f = new Form())
            {
                F.Setup(f, i >= 0 ? "연결 앱 편집" : "연결 앱 추가", 620, 300, false);
                F.Lbl(f, "메뉴 이름", 14, 14, 90); TextBox tn = F.Txt(f, a.Name, 110, 14, 490);
                F.Lbl(f, "대상", 14, 48, 90); TextBox tt = F.Txt(f, a.Target, 110, 48, 394);
                F.Btn(f, "찾아보기...", 510, 46, 90, delegate
                {
                    using (OpenFileDialog d = new OpenFileDialog())
                    {
                        d.Filter = "프로그램·바로가기 (*.exe;*.lnk;*.bat;*.cmd)|*.exe;*.lnk;*.bat;*.cmd|모든 파일 (*.*)|*.*";
                        d.DereferenceLinks = false;
                        if (d.ShowDialog(f) == DialogResult.OK) tt.Text = d.FileName;
                    }
                });
                F.Lbl(f, "인수", 14, 82, 90); TextBox ta = F.Txt(f, a.Args, 110, 82, 490);
                F.Lbl(f, "확장자", 14, 116, 90); TextBox te = F.Txt(f, a.Exts, 110, 116, 490);
                F.Lbl(f, "웹 주소", 14, 150, 90); TextBox tw = F.Txt(f, a.Web, 110, 150, 490);
                CheckBox cp = F.Chk(f, "파일마다 따로 실행", a.PerFile, 110, 182, 200);
                Label h = F.Lbl(f, "인수: {files} 고른 파일 모두, {file} 파일 하나씩, {folder} 현재 폴더 · 확장자는 빈칸으로 구분 (예: .pdf .tif)\n웹 주소: 대상 프로그램을 찾지 못할 때 대신 열 웹앱 주소", 14, 208, 590);
                h.Height = Ui.S(40); h.ForeColor = Ui.SubText;
                Button ok = F.Btn(f, "확인", 420, 260, 86, null); ok.DialogResult = DialogResult.OK;
                Button cancel = F.Btn(f, "취소", 514, 260, 86, null); cancel.DialogResult = DialogResult.Cancel;
                f.AcceptButton = ok; f.CancelButton = cancel;
                if (f.ShowDialog(this) != DialogResult.OK) return;
                a.Name = tn.Text.Trim(); a.Target = tt.Text.Trim().Trim('"'); a.Args = ta.Text.Trim(); a.Exts = te.Text.Trim(); a.Web = tw.Text.Trim(); a.PerFile = cp.Checked;
                if (a.Name.Length == 0) a.Name = Path.GetFileNameWithoutExtension(a.Target);
                if (i >= 0) AppSettings.Apps[i] = a; else AppSettings.Apps.Add(a);
                AppSettings.AppsLoaded = true;
                Fill();
            }
        }
    }
}
