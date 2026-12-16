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
        public class Tab { public string Title, Tip; }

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
        public int DragTargetTab = -1;

        public TabStrip()
        {
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
            SetStyle(ControlStyles.Selectable, false);
            Height = Ui.S(32);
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

        int BadgeW { get { return Ui.S(28); } }
        int PlusW { get { return Ui.S(30); } }
        int Avail { get { return Math.Max(10, Width - BadgeW - PlusW - Ui.S(4)); } }

        int TabW
        {
            get
            {
                if (Tabs.Count == 0) return 0;
                int w = Avail / Tabs.Count;
                return Math.Max(Ui.S(96), Math.Min(Ui.S(210), w));
            }
        }

        int MaxScroll { get { return Math.Max(0, TabW * Tabs.Count - Avail); } }

        Rectangle TabRect(int i)
        {
            int w = TabW;
            return new Rectangle(BadgeW + i * w - scroll, Ui.S(5), w - Ui.S(2), Height - Ui.S(5));
        }

        Rectangle CloseRect(Rectangle t)
        {
            int s = Ui.S(18);
            return new Rectangle(t.Right - s - Ui.S(5), t.Y + (t.Height - s) / 2, s, s);
        }

        Rectangle PlusRect()
        {
            int x = Tabs.Count == 0 ? BadgeW : Math.Min(TabRect(Tabs.Count - 1).Right + Ui.S(4), Width - PlusW);
            return new Rectangle(x, Ui.S(5), PlusW - Ui.S(4), Height - Ui.S(8));
        }

        public void EnsureVisible(int i)
        {
            if (i < 0 || i >= Tabs.Count) return;
            int w = TabW;
            int left = i * w, right = left + w;
            if (left < scroll) scroll = left;
            else if (right > scroll + Avail) scroll = right - Avail;
            scroll = Math.Max(0, Math.Min(MaxScroll, scroll));
            Invalidate();
        }

        int HitTab(Point p)
        {
            if (p.X < BadgeW || p.X > Width - PlusW + Ui.S(2) && TabW * Tabs.Count > Avail) return -1;
            for (int i = 0; i < Tabs.Count; i++) if (TabRect(i).Contains(p)) return i;
            return -1;
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.Clear(paneActive ? Ui.StripBackActive : Ui.StripBack);
            g.SmoothingMode = SmoothingMode.AntiAlias;

            // 창 번호 배지
            Rectangle br = new Rectangle(Ui.S(5), Ui.S(7), BadgeW - Ui.S(9), Height - Ui.S(13));
            using (GraphicsPath p = Ui.RoundRect(br, Ui.S(4)))
            using (SolidBrush b = new SolidBrush(paneActive ? Ui.Accent : Color.FromArgb(150, 156, 166))) g.FillPath(b, p);
            TextRenderer.DrawText(g, PaneNumber.ToString(), Ui.BoldFont, br, Color.White, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding);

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
            if (act)
            {
                using (GraphicsPath p = Ui.TabShape(r, Ui.S(6)))
                {
                    using (SolidBrush b = new SolidBrush(Ui.NavBack)) g.FillPath(b, p);
                    using (Pen pen = new Pen(Ui.Line)) g.DrawPath(pen, p);
                }
                using (SolidBrush b = new SolidBrush(paneActive ? Ui.Accent : Color.FromArgb(160, 166, 176)))
                    g.FillRectangle(b, r.X + Ui.S(5), r.Y, r.Width - Ui.S(10), Ui.S(2));
            }
            else
            {
                if (hov || i == DragTargetTab)
                    using (GraphicsPath p = Ui.TabShape(r, Ui.S(6)))
                    using (SolidBrush b = new SolidBrush(Color.FromArgb(120, 255, 255, 255))) g.FillPath(b, p);
                else if (i + 1 != Active && i < Tabs.Count - 1)
                    using (Pen pen = new Pen(Color.FromArgb(200, 204, 210)))
                        g.DrawLine(pen, r.Right, r.Y + Ui.S(7), r.Right, r.Bottom - Ui.S(7));
            }
            bool showClose = act || hov;
            Rectangle tr = new Rectangle(r.X + Ui.S(9), r.Y, r.Width - Ui.S(9) - (showClose ? Ui.S(26) : Ui.S(8)), r.Height);
            TextRenderer.DrawText(g, Tabs[i].Title ?? "", act ? Ui.BoldFont : Ui.Font, tr, act ? Color.FromArgb(24, 28, 34) : Color.FromArgb(70, 76, 86),
                TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine);
            if (showClose)
            {
                Rectangle c = CloseRect(r);
                if (hov && hoverClose)
                    using (GraphicsPath p = Ui.RoundRect(c, Ui.S(4))) using (SolidBrush b = new SolidBrush(Color.FromArgb(218, 222, 230))) g.FillPath(b, p);
                int m = Ui.S(5);
                using (Pen pen = new Pen(Color.FromArgb(80, 86, 96), Math.Max(1f, Ui.Scale * 1.2f)))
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
                    int w = TabW;
                    int target = Math.Max(0, Math.Min(Tabs.Count - 1, (e.X - BadgeW + scroll) / Math.Max(1, w)));
                    if (target != dragIndex && TabMoved != null)
                    {
                        TabMoved(dragIndex, target);
                        dragIndex = target;
                    }
                    return;
                }
            }
            int h = HitTab(e.Location);
            bool hc = h >= 0 && CloseRect(TabRect(h)).Contains(e.Location);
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
                if (h >= 0 && CloseRect(TabRect(h)).Contains(e.Location) && (h == Active || h == hover)) { pressClose = true; return; }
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
            if (MaxScroll > 0)
            {
                scroll = Math.Max(0, Math.Min(MaxScroll, scroll - Math.Sign(e.Delta) * TabW / 2));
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
