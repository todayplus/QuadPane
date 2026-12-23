using System;
using System.Collections.Generic;
using System.Drawing;
using System.Windows.Forms;

namespace QuadPane
{
    // 분할 창 하나: 탭 줄 + 탭마다 폴더 보기
    class PaneControl : Panel
    {
        public readonly int Index;
        public readonly TabStrip Strip;
        public readonly List<FolderView> Views = new List<FolderView>();
        readonly MainForm main;
        readonly Panel content;
        int active = -1;

        public PaneControl(MainForm m, int index)
        {
            main = m; Index = index;
            BackColor = Ui.NavBack;
            content = new Panel();
            content.Dock = DockStyle.Fill;
            content.BackColor = Color.White;
            Strip = new TabStrip();
            Strip.PaneNumber = index + 1;
            Controls.Add(content);
            Controls.Add(Strip);

            Strip.TabClicked += delegate (int i) { Select(i); FocusList(); };
            Strip.TabClosing += delegate (int i) { Close(i); };
            Strip.NewTabClicked += delegate { main.NewTab(this); };
            Strip.TabMoved += MoveTab;
            Strip.TabMenu += ShowTabMenu;
            Strip.StripMouseDown += delegate { main.SetActivePane(this); };
            Strip.WidthWheel += delegate (int d) { main.NudgeTabWidth(d); };
            Strip.TabDragOut += delegate (int i, Point screen, int mode) { return main.TabDragTo(this, i, screen, mode); };
            Strip.TabDragOver += delegate (object s, DragEventArgs e)
            {
                int t = Strip.DragTargetTab;
                if (t >= 0 && t < Views.Count) Views[t].TabDragOver(e);
            };
            Strip.TabDragDrop += delegate (object s, DragEventArgs e)
            {
                int t = Strip.DragTargetTab;
                if (t >= 0 && t < Views.Count) Views[t].TabDrop(e);
            };
        }

        public int ActiveIndex { get { return active; } }
        public FolderView ActiveView { get { return active >= 0 && active < Views.Count ? Views[active] : null; } }

        public bool IsActivePane
        {
            get { return Strip.PaneActive; }
            set { Strip.PaneActive = value; }
        }

        // 작업 공간을 불러올 때 탭을 통째로 바꿈
        public void ReplaceTabs(PaneState ps)
        {
            foreach (FolderView v in Views) { content.Controls.Remove(v); v.Dispose(); }
            Views.Clear();
            active = -1;
            if (ps == null || ps.Tabs.Count == 0)
            {
                ps = new PaneState();
                TabState t = new TabState(); t.Path = FolderView.PC;
                ps.Tabs.Add(t);
            }
            foreach (TabState t in ps.Tabs) AddTab(t.Clone(), false, -1);
            Select(Math.Max(0, Math.Min(Views.Count - 1, ps.Active)));
            RefreshTitles();
        }

        public FolderView AddTab(TabState st, bool activate, int at)
        {
            FolderView v = new FolderView(main);
            v.Pane = this;
            v.Dock = DockStyle.Fill;
            v.Visible = false;
            // 탭을 다른 창으로 옮길 수 있으므로 늘 '지금 속한 창'(v.Pane) 기준으로
            v.PathChanged += delegate { if (v.Pane != null) v.Pane.RefreshTitles(); main.UpdateTitle(); };
            v.Enter += delegate { if (v.Pane != null) main.SetActivePane(v.Pane); };
            if (at < 0 || at > Views.Count) at = Views.Count;
            Views.Insert(at, v);
            content.Controls.Add(v);
            v.ApplyState(st);
            if (active >= at && Views.Count > 1) active++;
            if (activate || active < 0) Select(at);
            RefreshTitles();
            return v;
        }

        public void Select(int i)
        {
            if (i < 0 || i >= Views.Count) return;
            if (i == active && Views[i].Visible) { Strip.EnsureVisible(i); return; }
            FolderView old = ActiveView;
            active = i;
            FolderView nv = Views[i];
            nv.Visible = true;
            nv.BringToFront();
            if (old != null && old != nv) old.Visible = false;
            Strip.Active = i;
            Strip.EnsureVisible(i);
            Strip.Invalidate();
            main.UpdateTitle();
        }

        public void NextTab(int dir)
        {
            if (Views.Count < 2) return;
            Select((active + dir + Views.Count) % Views.Count);
            FocusList();
        }

        public void Close(int i)
        {
            if (i < 0 || i >= Views.Count) return;
            if (Views.Count == 1)
            {
                // 마지막 탭은 닫지 않고 내 PC로
                Views[0].Navigate(FolderView.PC, true, null);
                return;
            }
            FolderView v = Views[i];
            Views.RemoveAt(i);
            content.Controls.Remove(v);
            if (i < active) active--;
            else if (i == active) { active = -1; Select(Math.Min(i, Views.Count - 1)); }
            v.Dispose();
            Strip.Active = active;
            RefreshTitles();
            if (Strip.PaneActive) FocusList();
        }

        public void CloseOthers(int keep)
        {
            FolderView k = Views[keep];
            for (int i = Views.Count - 1; i >= 0; i--) if (Views[i] != k) Close(i);
        }

        public void CloseRight(int from)
        {
            for (int i = Views.Count - 1; i > from; i--) Close(i);
        }

        void MoveTab(int from, int to)
        {
            if (from == to || from < 0 || to < 0 || from >= Views.Count || to >= Views.Count) return;
            FolderView a = ActiveView;
            FolderView v = Views[from];
            Views.RemoveAt(from);
            Views.Insert(to, v);
            active = Views.IndexOf(a);
            Strip.Active = active;
            RefreshTitles();
        }

        public FolderView Detach(int i)
        {
            if (i < 0 || i >= Views.Count || Views.Count < 2) return null;
            FolderView v = Views[i];
            bool wasActive = i == active;
            Views.RemoveAt(i);
            content.Controls.Remove(v);
            if (i < active) active--;
            else if (wasActive) { active = -1; Select(Math.Min(i, Views.Count - 1)); }
            Strip.Active = active;
            RefreshTitles();
            return v;
        }

        public void Attach(FolderView v, bool activate, int at)
        {
            v.Pane = this;
            v.Visible = false;
            if (at < 0 || at > Views.Count) at = Views.Count;
            Views.Insert(at, v);
            content.Controls.Add(v);
            if (active >= at && Views.Count > 1) active++;
            if (activate || active < 0) Select(at);
            RefreshTitles();
        }

        public void RefreshTitles()
        {
            Strip.Tabs.Clear();
            foreach (FolderView v in Views)
            {
                TabStrip.Tab t = new TabStrip.Tab();
                t.Title = v.Title;
                t.Tip = v.DisplayPath;
                if (AppSettings.TabColor) t.Color = FolderColors.Find(v.Path, AppSettings.TabColorInherit);
                if (!t.Color.IsEmpty) t.Tip += "\n폴더 색: " + FolderColors.NameOf(t.Color);
                Strip.Tabs.Add(t);
            }
            Strip.Active = active;
            Strip.TabsChanged();
        }

        public void FocusList()
        {
            FolderView v = ActiveView;
            if (v != null) v.FocusList();
        }

        void ShowTabMenu(int i, Point screen)
        {
            main.SetActivePane(this);
            ContextMenuStrip m = Ui.NewMenu();
            m.Items.Add("새 탭", null, delegate { main.NewTab(this); });
            m.Items.Add("탭 복제", null, delegate
            {
                TabState st = Views[i].GetState();
                AddTab(st, true, i + 1);
            });
            m.Items.Add(new ToolStripSeparator());
            ToolStripMenuItem move = new ToolStripMenuItem("다른 창으로 옮기기");
            for (int p = 0; p < main.VisiblePaneCount; p++)
            {
                if (p == Index) continue;
                int target = p;
                move.DropDownItems.Add(new ToolStripMenuItem("창 " + (p + 1), null, delegate { main.MoveTabToPane(this, i, target, -1); }));
            }
            if (move.DropDownItems.Count > 0) m.Items.Add(move);
            ToolStripMenuItem open = new ToolStripMenuItem("이 폴더를 다른 창에서 열기");
            for (int p = 0; p < main.VisiblePaneCount; p++)
            {
                if (p == Index) continue;
                int target = p;
                open.DropDownItems.Add(new ToolStripMenuItem("창 " + (p + 1), null, delegate { main.OpenInPane(target, Views[i].Path); }));
            }
            if (open.DropDownItems.Count > 0) m.Items.Add(open);
            m.Items.Add(new ToolStripSeparator());
            string tp = Views[i].Path;
            bool colorable = tp != null && tp != FolderView.PC && !Net.IsServerRoot(tp);
            List<string> one = new List<string>();
            if (colorable) one.Add(tp);
            ToolStripMenuItem color = FolderColors.MenuItem("폴더 색", one, main, main.FolderColorsChanged);
            if (colorable)
            {
                Color inherited = FolderColors.Get(tp).IsEmpty ? FolderColors.Find(tp, true) : Color.Empty;
                if (!inherited.IsEmpty) color.ToolTipText = "상위 폴더의 색(" + FolderColors.NameOf(inherited) + ")을 따르는 중입니다.";
            }
            m.Items.Add(color);
            m.Items.Add(main.TabWidthMenu());
            m.Items.Add(new ToolStripSeparator());
            m.Items.Add("탭 닫기", null, delegate { Close(i); });
            ToolStripItem others = m.Items.Add("다른 탭 모두 닫기", null, delegate { CloseOthers(i); });
            others.Enabled = Views.Count > 1;
            ToolStripItem right = m.Items.Add("오른쪽 탭 닫기", null, delegate { CloseRight(i); });
            right.Enabled = i < Views.Count - 1;
            m.Closed += delegate { BeginInvoke((MethodInvoker)delegate { m.Dispose(); }); };
            m.Show(screen);
        }

        public PaneState SaveState()
        {
            PaneState ps = new PaneState();
            foreach (FolderView v in Views) ps.Tabs.Add(v.GetState());
            ps.Active = Math.Max(0, active);
            return ps;
        }
    }
}
