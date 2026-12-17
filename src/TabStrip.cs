using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;

namespace QuadPane
{
    // 창 위쪽의 탭 줄 (창 번호 배지 + 탭 + 새 탭 버튼)
    class TabStrip : Control
    {
        public class Tab { public string Title, Tip; public Color Color = Color.Empty; }

        public readonly List<Tab> Tabs = new List<Tab>();
        public int Active = -1;
        public int PaneNumber;
        bool paneActive;
        int hover = -1; bool hoverClose, hoverPlus, pressClose;
        int scroll;
        int dragIndex = -1; Point downAt; bool dragging;
        readonly ToolTip tip = new ToolTip();
        string tipText;
        readonly Timer dragHoverTimer = new Timer();
        int dragHoverTab = -1;

        public event Action<int> TabClicked, TabClosing;
        public event Action NewTabClicked;
        public event Action<int, int> TabMoved;
        public event Action<int, Point> TabMenu;
        public event EventHandler StripMouseDown;
        public event DragEventHandler TabDragOver, TabDragDrop;
        public event Action<int> WidthWheel;   // Ctrl+휠: +1 넓게, -1 좁게
        public int DragTargetTab = -1;
        // 탭마다 왼쪽 위치·폭 (스크롤 전, 배지 오른쪽 기준)
        int[] xs = new int[0], ws = new int[0];
        int total;
        bool layoutDirty = true;
        readonly Dictionary<string, int> textW = new Dictionary<string, int>();

        public TabStrip()
        {
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
            SetStyle(ControlStyles.Selectable, false);
            Height = StripHeight();
            Dock = DockStyle.Top;
            AllowDrop = true;
            dragHoverTimer.Interval = 600;
            dragHoverTimer.Tick += delegate
            {
                dragHoverTimer.Stop();
                if (dragHoverTab >= 0 && dragHoverTab < Tabs.Count && dragHoverTab != Active && TabClicked != null) TabClicked(dragHoverTab);
            };
        }

        public bool PaneActive
        {
            get { return paneActive; }
            set { if (paneActive != value) { paneActive = value; Invalidate(); } }
        }

        // 기본 글자(9pt)일 때 32점, 글자를 키운 만큼 높아짐
        public static int StripHeight()
        {
            int th = TextRenderer.MeasureText("가Ag", Ui.TabBoldFont ?? Ui.BoldFont).Height;
            int t0 = TextRenderer.MeasureText("가Ag", Ui.BoldFont).Height;
            return Math.Max(Ui.S(32), Ui.S(32) + th - t0);
        }

        // 글자 크기·탭 폭 설정이 바뀐 뒤
        public void ApplyLook()
        {
            textW.Clear();
            badgeW = 0;
            int h = StripHeight();
            if (Height != h) Height = h;
            TabsChanged();
        }

        public void TabsChanged()
        {
            layoutDirty = true;
            scroll = Math.Max(0, Math.Min(MaxScroll, scroll));
            Invalidate();
        }

        int badgeW;
        int BadgeW
        {
            get
            {
                if (badgeW == 0) badgeW = Math.Max(Ui.S(28), TextRenderer.MeasureText("4", Ui.TabBoldFont).Width + Ui.S(14));
                return badgeW;
            }
        }
        int PlusW { get { return Ui.S(30); } }
        int Avail { get { return Math.Max(10, Width - BadgeW - PlusW - Ui.S(4)); } }

        int TextW(string t)
        {
            t = t ?? "";
            int w;
            if (textW.TryGetValue(t, out w)) return w;
            if (textW.Count > 400) textW.Clear();
            w = TextRenderer.MeasureText(t, Ui.TabBoldFont, Size.Empty, TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine | TextFormatFlags.NoPadding).Width;
            textW[t] = w;
            return w;
        }

        // 탭 폭 정하기: 같은 폭(최대 폭 → 모자라면 최소 폭까지 줄임) 또는 이름 길이에 맞춤
        void EnsureLayout()
        {
            int n = Tabs.Count;
            if (!layoutDirty && xs.Length == n) return;
            layoutDirty = false;
            xs = new int[n]; ws = new int[n];
            total = 0;
            if (n == 0) return;
            int avail = Avail;
            int maxW = Ui.S(AppSettings.TabMaxWidth);
            int minW = Math.Min(maxW, Ui.S(AppSettings.TabMinWidth));
            if (!AppSettings.TabFitText)
            {
                int w = Math.Max(minW, Math.Min(maxW, avail / n));
                for (int i = 0; i < n; i++) ws[i] = w;
            }
            else
            {
                int pad = Ui.S(9) + Ui.S(28);
                int sum = 0;
                for (int i = 0; i < n; i++)
                {
                    ws[i] = Math.Max(minW, Math.Min(maxW, TextW(Tabs[i].Title) + pad));
                    sum += ws[i];
                }
                if (sum > avail)
                {
                    // 넘치면 긴 탭부터 같은 폭으로 줄임 (최소 폭까지)
                    int lo = minW, hi = maxW;
                    while (lo < hi)
                    {
                        int mid = (lo + hi + 1) / 2, s = 0;
                        for (int i = 0; i < n; i++) s += Math.Min(ws[i], mid);
                        if (s <= avail) lo = mid; else hi = mid - 1;
                    }
                    for (int i = 0; i < n; i++) ws[i] = Math.Min(ws[i], lo);
                }
            }
            int x = 0;
            for (int i = 0; i < n; i++) { xs[i] = x; x += ws[i]; }
            total = x;
        }

        int MaxScroll { get { EnsureLayout(); return Math.Max(0, total - Avail); } }

        Rectangle TabRect(int i)
        {
            EnsureLayout();
            if (i < 0 || i >= xs.Length) return Rectangle.Empty;
            return new Rectangle(BadgeW + xs[i] - scroll, Ui.S(5), ws[i] - Ui.S(2), Height - Ui.S(5));
        }

        Rectangle CloseRect(Rectangle t)
        {
            int s = Ui.S(18);
            return new Rectangle(t.Right - s - Ui.S(5), t.Y + (t.Height - s) / 2, s, s);
        }

        bool ShowsClose(Rectangle r) { return r.Width >= Ui.S(44); }

        Rectangle PlusRect()
        {
            int x = Tabs.Count == 0 ? BadgeW : Math.Min(TabRect(Tabs.Count - 1).Right + Ui.S(4), Width - PlusW);
            return new Rectangle(x, Ui.S(5), PlusW - Ui.S(4), Height - Ui.S(8));
        }

        public void EnsureVisible(int i)
        {
            if (i < 0 || i >= Tabs.Count) return;
            EnsureLayout();
            int left = xs[i], right = left + ws[i];
            if (left < scroll) scroll = left;
            else if (right > scroll + Avail) scroll = right - Avail;
            scroll = Math.Max(0, Math.Min(MaxScroll, scroll));
            Invalidate();
        }

        int HitTab(Point p)
        {
            if (p.X < BadgeW || p.X > Width - PlusW + Ui.S(2) && MaxScroll > 0) return -1;
            for (int i = 0; i < Tabs.Count; i++) if (TabRect(i).Contains(p)) return i;
            return -1;
        }

        // 탭 줄 바탕색: 지금 탭의 폴더에 색이 있으면 그 색을 옅게
        Color BackFor(Color c)
        {
            if (c.IsEmpty) return paneActive ? Ui.StripBackActive : Ui.StripBack;
            return Ui.Blend(c, paneActive ? Color.White : Ui.StripBack, paneActive ? 0.34 : 0.22);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            EnsureLayout();
            Color activeColor = Active >= 0 && Active < Tabs.Count ? Tabs[Active].Color : Color.Empty;
            g.Clear(BackFor(activeColor));
            g.SmoothingMode = SmoothingMode.AntiAlias;

            // 창 번호 배지
            Rectangle br = new Rectangle(Ui.S(5), Ui.S(7), BadgeW - Ui.S(9), Height - Ui.S(13));
            using (GraphicsPath p = Ui.RoundRect(br, Ui.S(4)))
            using (SolidBrush b = new SolidBrush(paneActive ? Ui.Accent : Color.FromArgb(150, 156, 166))) g.FillPath(b, p);
            TextRenderer.DrawText(g, PaneNumber.ToString(), Ui.TabBoldFont, br, Color.White, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding);

            Region old = g.Clip;
            g.SetClip(new Rectangle(BadgeW - Ui.S(2), 0, Width - BadgeW - PlusW + Ui.S(6), Height));
            for (int i = 0; i < Tabs.Count; i++)
            {
                if (i == Active) continue;
                DrawTab(g, i);
            }
            if (Active >= 0 && Active < Tabs.Count) DrawTab(g, Active);
            g.Clip = old;

            // 아래 경계선 (활성 탭 아래는 비움)
            using (Pen pen = new Pen(Ui.Line))
            {
                int y = Height - 1;
                if (Active >= 0 && Active < Tabs.Count)
                {
                    Rectangle a = TabRect(Active);
                    g.DrawLine(pen, 0, y, Math.Max(0, a.X), y);
                    g.DrawLine(pen, a.Right, y, Width, y);
                }
                else g.DrawLine(pen, 0, y, Width, y);
            }

            Rectangle pr = PlusRect();
            if (hoverPlus) using (GraphicsPath p = Ui.RoundRect(pr, Ui.S(4))) using (SolidBrush b = new SolidBrush(Ui.Hover)) g.FillPath(b, p);
            TextRenderer.DrawText(g, Ui.G("", "+"), Ui.HasGlyphs ? Ui.GlyphFont : Ui.BoldFont, pr, Color.FromArgb(60, 64, 72),
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding);
        }

        void DrawTab(Graphics g, int i)
        {
            Rectangle r = TabRect(i);
            bool act = i == Active;
            bool hov = i == hover;
            Color tc = Tabs[i].Color;
            if (act)
            {
                using (GraphicsPath p = Ui.TabShape(r, Ui.S(6)))
                {
                    using (SolidBrush b = new SolidBrush(Ui.NavBack)) g.FillPath(b, p);
                    using (Pen pen = new Pen(tc.IsEmpty ? Ui.Line : Ui.Blend(tc, Ui.Line, 0.55))) g.DrawPath(pen, p);
                }
                Color bar = !tc.IsEmpty ? (paneActive ? tc : Ui.Blend(tc, Color.White, 0.6)) : (paneActive ? Ui.Accent : Color.FromArgb(160, 166, 176));
                int bh = tc.IsEmpty ? Ui.S(2) : Ui.S(3);
                using (SolidBrush b = new SolidBrush(bar))
                    g.FillRectangle(b, r.X + Ui.S(5), r.Y, r.Width - Ui.S(10), bh);
            }
            else
            {
                if (!tc.IsEmpty)
                {
                    using (GraphicsPath p = Ui.TabShape(new Rectangle(r.X + Ui.S(1), r.Y + Ui.S(2), r.Width - Ui.S(2), r.Height - Ui.S(4)), Ui.S(6)))
                    using (SolidBrush b = new SolidBrush(Ui.Blend(tc, Color.White, hov || i == DragTargetTab ? 0.32 : 0.46))) g.FillPath(b, p);
                }
                else if (hov || i == DragTargetTab)
                    using (GraphicsPath p = Ui.TabShape(r, Ui.S(6)))
                    using (SolidBrush b = new SolidBrush(Color.FromArgb(120, 255, 255, 255))) g.FillPath(b, p);
                else if (i + 1 != Active && i < Tabs.Count - 1 && Tabs[i + 1].Color.IsEmpty)
                    using (Pen pen = new Pen(Color.FromArgb(200, 204, 210)))
                        g.DrawLine(pen, r.Right, r.Y + Ui.S(7), r.Right, r.Bottom - Ui.S(7));
            }
            bool showClose = (act || hov) && ShowsClose(r);
            Rectangle tr = new Rectangle(r.X + Ui.S(9), r.Y, r.Width - Ui.S(9) - (showClose ? Ui.S(26) : Ui.S(8)), r.Height);
            if (r.Width < Ui.S(60)) tr = new Rectangle(r.X + Ui.S(4), r.Y, r.Width - Ui.S(6) - (showClose ? Ui.S(22) : 0), r.Height);
            TextRenderer.DrawText(g, Tabs[i].Title ?? "", act ? Ui.TabBoldFont : Ui.TabFont, tr, act ? Color.FromArgb(24, 28, 34) : Color.FromArgb(56, 62, 72),
                TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine);
            if (showClose)
            {
                Rectangle c = CloseRect(r);
                if (hov && hoverClose)
                    using (GraphicsPath p = Ui.RoundRect(c, Ui.S(4))) using (SolidBrush b = new SolidBrush(Color.FromArgb(90, 0, 0, 0))) g.FillPath(b, p);
                int m = Ui.S(5);
                using (Pen pen = new Pen(hov && hoverClose ? Color.White : Color.FromArgb(80, 86, 96), Math.Max(1f, Ui.Scale * 1.2f)))
                {
                    g.DrawLine(pen, c.X + m, c.Y + m, c.Right - m - 1, c.Bottom - m - 1);
                    g.DrawLine(pen, c.Right - m - 1, c.Y + m, c.X + m, c.Bottom - m - 1);
                }
            }
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            if (dragIndex >= 0 && e.Button == MouseButtons.Left)
            {
                if (!dragging && Math.Abs(e.X - downAt.X) > Ui.S(6)) dragging = true;
                if (dragging)
                {
                    // 옆 탭의 가운데를 넘으면 한 칸씩 옮김 (폭이 달라도 흔들리지 않게)
                    for (int guard = 0; guard < 64 && TabMoved != null; guard++)
                    {
                        EnsureLayout();
                        int x = e.X - BadgeW + scroll;
                        int to = -1;
                        if (dragIndex + 1 < Tabs.Count && x > xs[dragIndex + 1] + ws[dragIndex + 1] / 2) to = dragIndex + 1;
                        else if (dragIndex > 0 && x < xs[dragIndex - 1] + ws[dragIndex - 1] / 2) to = dragIndex - 1;
                        if (to < 0) break;
                        TabMoved(dragIndex, to);
                        dragIndex = to;
                        layoutDirty = true;
                    }
                    return;
                }
            }
            int h = HitTab(e.Location);
            bool hc = h >= 0 && ShowsClose(TabRect(h)) && CloseRect(TabRect(h)).Contains(e.Location);
            bool hp = PlusRect().Contains(e.Location);
            if (h != hover || hc != hoverClose || hp != hoverPlus)
            {
                hover = h; hoverClose = hc; hoverPlus = hp;
                Invalidate();
            }
            string t = h >= 0 ? Tabs[h].Tip : (hp ? "새 탭 (Ctrl+T)" : null);
            if (t != tipText) { tipText = t; tip.SetToolTip(this, t); }
        }

        protected override void OnMouseLeave(EventArgs e)
        {
            base.OnMouseLeave(e);
            hover = -1; hoverClose = hoverPlus = false;
            Invalidate();
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            if (StripMouseDown != null) StripMouseDown(this, EventArgs.Empty);
            int h = HitTab(e.Location);
            if (e.Button == MouseButtons.Left)
            {
                if (h >= 0 && ShowsClose(TabRect(h)) && CloseRect(TabRect(h)).Contains(e.Location) && (h == Active || h == hover)) { pressClose = true; return; }
                if (h >= 0)
                {
                    if (TabClicked != null) TabClicked(h);
                    dragIndex = h; downAt = e.Location; dragging = false;
                }
            }
        }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            base.OnMouseUp(e);
            int h = HitTab(e.Location);
            if (e.Button == MouseButtons.Left)
            {
                if (pressClose && h >= 0 && CloseRect(TabRect(h)).Contains(e.Location) && TabClosing != null) TabClosing(h);
                else if (!dragging && h < 0 && PlusRect().Contains(e.Location) && NewTabClicked != null) NewTabClicked();
            }
            else if (e.Button == MouseButtons.Middle && h >= 0 && TabClosing != null) TabClosing(h);
            else if (e.Button == MouseButtons.Right && h >= 0 && TabMenu != null) TabMenu(h, PointToScreen(e.Location));
            pressClose = false; dragIndex = -1; dragging = false;
        }

        protected override void OnMouseDoubleClick(MouseEventArgs e)
        {
            base.OnMouseDoubleClick(e);
            if (e.Button == MouseButtons.Left && HitTab(e.Location) < 0 && !PlusRect().Contains(e.Location) && e.X > BadgeW && NewTabClicked != null) NewTabClicked();
        }

        protected override void OnMouseWheel(MouseEventArgs e)
        {
            base.OnMouseWheel(e);
            if ((ModifierKeys & Keys.Control) != 0)
            {
                if (WidthWheel != null && e.Delta != 0) WidthWheel(Math.Sign(e.Delta));
                return;
            }
            if (MaxScroll > 0)
            {
                scroll = Math.Max(0, Math.Min(MaxScroll, scroll - Math.Sign(e.Delta) * Ui.S(80)));
                Invalidate();
            }
            else if (Tabs.Count > 1 && TabClicked != null)
            {
                int n = (Active - Math.Sign(e.Delta) + Tabs.Count) % Tabs.Count;
                TabClicked(n);
            }
        }

        protected override void OnResize(EventArgs e)
        {
            base.OnResize(e);
            layoutDirty = true;
            scroll = Math.Max(0, Math.Min(MaxScroll, scroll));
        }

        // 파일을 끌고 탭 위에 잠시 머무르면 그 탭으로 바뀜, 탭에 놓으면 그 폴더로 복사·이동
        protected override void OnDragOver(DragEventArgs e)
        {
            base.OnDragOver(e);
            int h = HitTab(PointToClient(new Point(e.X, e.Y)));
            if (h != dragHoverTab)
            {
                dragHoverTab = h;
                dragHoverTimer.Stop();
                if (h >= 0) dragHoverTimer.Start();
            }
            DragTargetTab = h;
            e.Effect = DragDropEffects.None;
            if (h >= 0 && TabDragOver != null) TabDragOver(this, e);
            Invalidate();
        }

        protected override void OnDragEnter(DragEventArgs e) { base.OnDragEnter(e); OnDragOver(e); }

        protected override void OnDragLeave(EventArgs e)
        {
            base.OnDragLeave(e);
            dragHoverTimer.Stop(); dragHoverTab = -1; DragTargetTab = -1;
            Invalidate();
        }

        protected override void OnDragDrop(DragEventArgs e)
        {
            base.OnDragDrop(e);
            dragHoverTimer.Stop();
            int h = HitTab(PointToClient(new Point(e.X, e.Y)));
            DragTargetTab = h;
            if (h >= 0 && TabDragDrop != null) TabDragDrop(this, e);
            DragTargetTab = -1; dragHoverTab = -1;
            Invalidate();
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing) { dragHoverTimer.Dispose(); tip.Dispose(); }
            base.Dispose(disposing);
        }
    }
}
