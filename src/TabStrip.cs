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
        // 탭을 두 번 클릭하면 닫기: 두 번 다 같은 탭(× 단추 말고)을 눌렀을 때만
        Tab firstClickTab; bool secondOnSame;
        bool dragOut;                 // 탭을 탭 줄 밖(다른 창)으로 끄는 중
        Point dragPt;                 // 끄는 중 마지막 마우스 위치 (이 탭 줄 기준)
        readonly Timer dragTimer = new Timer();   // 끄는 중 가장자리에서 탭 줄 자동 넘김
        TabGhost ghost;
        bool overflow;                // 탭이 넘쳐 ‹ › ▾ 단추를 보이는 중
        int hoverNav = -1;            // 0 ‹, 1 ›, 2 ▾
        readonly Timer repeatTimer = new Timer();
        int repeatDir;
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
        // 탭을 탭 줄 밖으로 끌 때: (탭 번호, 화면 좌표, 0 끄는 중 / 1 놓음 / 2 취소) → 놓을 수 있는 창 위인지
        public event Func<int, Point, int, bool> TabDragOut;
        public int DragTargetTab = -1;
        int dropMarker = -1;          // 다른 창에서 끌어온 탭이 들어갈 자리 (-1 없음)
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
            repeatTimer.Tick += delegate
            {
                repeatTimer.Interval = 90;
                if ((MouseButtons & MouseButtons.Left) == 0) { repeatTimer.Stop(); return; }
                Step(repeatDir);
            };
            dragTimer.Interval = 50;
            dragTimer.Tick += delegate
            {
                if (!dragging || dragIndex < 0) { dragTimer.Stop(); return; }
                if ((MouseButtons & MouseButtons.Left) == 0) { EndDrag(false); return; }
                DragTo(dragPt, true);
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
        int NavW { get { return Ui.S(22); } }
        int AvailFor(bool ov) { return Math.Max(10, Width - BadgeW - PlusW - (ov ? 3 * NavW : 0) - Ui.S(4)); }
        int Avail { get { EnsureLayout(); return AvailFor(overflow); } }
        // 탭이 그려지는 오른쪽 끝 (넘치면 ‹ › ▾ 단추 앞까지)
        int TabsRight { get { EnsureLayout(); return overflow ? Width - PlusW - 3 * NavW - Ui.S(2) : Width - PlusW + Ui.S(4); } }
        public bool Overflowing { get { EnsureLayout(); return overflow; } }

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
            overflow = false;
            LayoutWith(AvailFor(false));
            // 다 들어가지 않으면 ‹ › ▾ 단추 자리를 빼고 다시 (탭 폭은 이미 최소라 계속 넘침)
            if (total > AvailFor(false)) { overflow = true; LayoutWith(AvailFor(true)); }
        }

        void LayoutWith(int avail)
        {
            int n = Tabs.Count;
            xs = new int[n]; ws = new int[n];
            total = 0;
            if (n == 0) return;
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
        public int ScrollPos { get { return scroll; } }

        Rectangle NavRect(int k)
        {
            return new Rectangle(Width - PlusW - (3 - k) * NavW, Ui.S(5), NavW, Height - Ui.S(8));
        }

        int HitNav(Point p)
        {
            if (!Overflowing) return -1;
            for (int k = 0; k < 3; k++) if (NavRect(k).Contains(p)) return k;
            return -1;
        }

        // ‹ ›: 가려진 앞·뒤 탭이 한 개씩 다 보이도록 넘김
        void Step(int dir)
        {
            EnsureLayout();
            int av = Avail, old = scroll;
            if (dir < 0)
            {
                int s = 0;
                for (int i = 0; i < xs.Length; i++) if (xs[i] < scroll) s = xs[i];
                scroll = s;
            }
            else
            {
                for (int i = 0; i < xs.Length; i++)
                    if (xs[i] + ws[i] > scroll + av + Ui.S(2)) { scroll = xs[i] + ws[i] - av; break; }
            }
            scroll = Math.Max(0, Math.Min(MaxScroll, scroll));
            if (scroll != old) Invalidate();
        }

        ContextMenuStrip tabList;   // 지금 열린 모든 탭 목록 (시험용으로도 씀)
        void ShowTabList()
        {
            ContextMenuStrip m = Ui.NewMenu();
            tabList = m;
            m.ShowItemToolTips = true;
            List<Bitmap> bmps = new List<Bitmap>();
            for (int i = 0; i < Tabs.Count; i++)
            {
                int k = i;
                ToolStripMenuItem it = new ToolStripMenuItem((Tabs[i].Title ?? "").Replace("&", "&&"), null, delegate
                {
                    if (TabClicked != null) TabClicked(k);
                    EnsureVisible(k);
                });
                it.ToolTipText = Tabs[i].Tip;
                it.Checked = i == Active;
                if (!Tabs[i].Color.IsEmpty) { Bitmap b = FolderColors.Swatch(Tabs[i].Color, Ui.S(14)); bmps.Add(b); it.Image = b; }
                m.Items.Add(it);
            }
            m.Closed += delegate
            {
                BeginInvoke((MethodInvoker)delegate { if (tabList == m) tabList = null; m.Dispose(); foreach (Bitmap b in bmps) b.Dispose(); });
                hoverNav = -1; Invalidate();
            };
            Rectangle r = NavRect(2);
            m.Show(this, new Point(r.Right, r.Bottom), ToolStripDropDownDirection.BelowLeft);
        }

        // 다른 창에서 끌어온 탭이 들어갈 자리 (탭 줄 기준 x) → 탭 번호
        public int InsertIndexAt(int x)
        {
            EnsureLayout();
            int v = x - BadgeW + scroll;
            for (int i = 0; i < xs.Length; i++) if (v < xs[i] + ws[i] / 2) return i;
            return xs.Length;
        }

        public int DropMarker
        {
            get { return dropMarker; }
            set { if (dropMarker != value) { dropMarker = value; Invalidate(); } }
        }

        // 끌고 있는 탭이 가장자리 가까이 있으면 탭 줄을 조금씩 넘김
        public void EdgeScroll(int x)
        {
            if (!Overflowing) return;
            int old = scroll, zone = Ui.S(28), step = Ui.S(14);
            if (x < BadgeW + zone) scroll -= step;
            else if (x > TabsRight - zone) scroll += step;
            scroll = Math.Max(0, Math.Min(MaxScroll, scroll));
            if (scroll != old) Invalidate();
        }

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
            int x = Tabs.Count == 0 ? BadgeW : Overflowing ? Width - PlusW + Ui.S(2) : Math.Min(TabRect(Tabs.Count - 1).Right + Ui.S(4), Width - PlusW);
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
            if (p.X < BadgeW || p.X >= TabsRight) return -1;
            for (int i = 0; i < Tabs.Count; i++) if (TabRect(i).Contains(p)) return i;
            return -1;
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            EnsureLayout();
            g.Clear(paneActive ? Ui.StripBackActive : Ui.StripBack);   // 탭 줄 바탕은 늘 기본색 (색은 그 폴더의 탭에만)
            g.SmoothingMode = SmoothingMode.AntiAlias;

            // 창 번호 배지
            Rectangle br = new Rectangle(Ui.S(5), Ui.S(7), BadgeW - Ui.S(9), Height - Ui.S(13));
            using (GraphicsPath p = Ui.RoundRect(br, Ui.S(4)))
            using (SolidBrush b = new SolidBrush(paneActive ? Ui.Accent : Color.FromArgb(150, 156, 166))) g.FillPath(b, p);
            TextRenderer.DrawText(g, PaneNumber.ToString(), Ui.TabBoldFont, br, Color.White, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding);

            Region old = g.Clip;
            int tabsRight = TabsRight;
            if (dropMarker >= 0)
                using (SolidBrush b = new SolidBrush(Ui.Blend(Ui.Accent, paneActive ? Ui.StripBackActive : Ui.StripBack, 0.16)))
                    g.FillRectangle(b, BadgeW - Ui.S(2), 0, tabsRight - BadgeW + Ui.S(2), Height - 1);
            g.SetClip(new Rectangle(BadgeW - Ui.S(2), 0, tabsRight - BadgeW + Ui.S(2), Height));
            for (int i = 0; i < Tabs.Count; i++)
            {
                if (i == Active) continue;
                DrawTab(g, i);
            }
            if (Active >= 0 && Active < Tabs.Count) DrawTab(g, Active);
            // 가려진 탭이 있는 쪽 끝을 흐리게 (탭이 더 있다는 표시)
            if (overflow)
            {
                Color bg = paneActive ? Ui.StripBackActive : Ui.StripBack;
                int fw = Ui.S(18);
                if (scroll > 0)
                    using (LinearGradientBrush lb = new LinearGradientBrush(new Rectangle(BadgeW - Ui.S(2), 0, fw, Height), bg, Color.FromArgb(0, bg), LinearGradientMode.Horizontal))
                        g.FillRectangle(lb, BadgeW - Ui.S(2), 0, fw, Height - 1);
                if (scroll < MaxScroll)
                    using (LinearGradientBrush lb = new LinearGradientBrush(new Rectangle(tabsRight - fw, 0, fw, Height), Color.FromArgb(0, bg), bg, LinearGradientMode.Horizontal))
                        g.FillRectangle(lb, tabsRight - fw + 1, 0, fw, Height - 1);
            }
            // 다른 창에서 끌어온 탭이 들어갈 자리
            if (dropMarker >= 0)
            {
                int mx = BadgeW + (dropMarker < xs.Length ? xs[dropMarker] : total) - scroll - Ui.S(2);
                mx = Math.Max(BadgeW, Math.Min(tabsRight - Ui.S(3), mx));
                using (SolidBrush b = new SolidBrush(Ui.Accent))
                {
                    g.FillRectangle(b, mx, Ui.S(5), Ui.S(3), Height - Ui.S(8));
                    g.FillPolygon(b, new Point[] { new Point(mx - Ui.S(4), Ui.S(3)), new Point(mx + Ui.S(7), Ui.S(3)), new Point(mx + Ui.S(1) + 1, Ui.S(9)) });
                }
            }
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

            if (overflow)
            {
                string[] gl = { Ui.G("\uE96F", "‹"), Ui.G("\uE970", "›"), Ui.G("\uE96E", "▾") };
                bool[] en = { scroll > 0, scroll < MaxScroll, true };
                for (int k = 0; k < 3; k++)
                {
                    Rectangle nr = NavRect(k);
                    if (hoverNav == k && en[k])
                        using (GraphicsPath p = Ui.RoundRect(nr, Ui.S(4))) using (SolidBrush b = new SolidBrush(Ui.Hover)) g.FillPath(b, p);
                    TextRenderer.DrawText(g, gl[k], Ui.HasGlyphs ? Ui.GlyphFont : Ui.BoldFont, nr, en[k] ? Color.FromArgb(50, 54, 62) : Color.FromArgb(178, 182, 190),
                        TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding);
                }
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
                // 지금 탭: 색 폴더면 그 탭만 그 색으로 (다른 색 탭보다 진하게)
                using (GraphicsPath p = Ui.TabShape(r, Ui.S(6)))
                {
                    using (SolidBrush b = new SolidBrush(tc.IsEmpty ? Ui.NavBack : Ui.Blend(tc, Color.White, 0.42))) g.FillPath(b, p);
                    using (Pen pen = new Pen(tc.IsEmpty ? Ui.Line : Ui.Blend(tc, Color.Black, 0.75))) g.DrawPath(pen, p);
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
                    using (SolidBrush b = new SolidBrush(Ui.Blend(tc, Color.White, hov || i == DragTargetTab ? 0.36 : 0.26))) g.FillPath(b, p);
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
                if (!dragging && (Math.Abs(e.X - downAt.X) > Ui.S(6) || Math.Abs(e.Y - downAt.Y) > Ui.S(8)))
                {
                    dragging = true;
                    dragTimer.Start();
                }
                if (dragging)
                {
                    DragTo(e.Location, false);
                    return;
                }
            }
            int h = HitTab(e.Location);
            int hn = HitNav(e.Location);
            bool hc = h >= 0 && ShowsClose(TabRect(h)) && CloseRect(TabRect(h)).Contains(e.Location);
            bool hp = PlusRect().Contains(e.Location);
            if (h != hover || hc != hoverClose || hp != hoverPlus || hn != hoverNav)
            {
                hover = h; hoverClose = hc; hoverPlus = hp; hoverNav = hn;
                Invalidate();
            }
            string t = h >= 0 ? Tabs[h].Tip : hp ? "새 탭 (Ctrl+T)" : hn == 0 ? "앞쪽 탭 보기" : hn == 1 ? "뒤쪽 탭 보기" : hn == 2 ? "모든 탭 목록" : null;
            if (t != tipText) { tipText = t; tip.SetToolTip(this, t); }
        }

        // 끄는 중: 이 탭 줄 안이면 자리 바꾸기, 밖이면 다른 창으로 옮길 자리 표시
        void DragTo(Point pt, bool tick)
        {
            dragPt = pt;
            Rectangle own = ClientRectangle;
            own.Inflate(0, Ui.S(10));
            if (own.Contains(pt) || TabDragOut == null)
            {
                if (dragOut) { dragOut = false; HideGhost(); TabDragOut(dragIndex, Point.Empty, 2); Cursor.Current = Cursors.Default; }
                if (tick) EdgeScroll(pt.X);
                // 옆 탭의 가운데를 넘으면 한 칸씩 옮김 (폭이 달라도 흔들리지 않게)
                for (int guard = 0; guard < 64 && TabMoved != null; guard++)
                {
                    EnsureLayout();
                    int x = pt.X - BadgeW + scroll;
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
            dragOut = true;
            bool ok = TabDragOut(dragIndex, PointToScreen(pt), tick ? 3 : 0);
            ShowGhost(PointToScreen(pt), ok);
            Cursor.Current = ok ? Cursors.Default : Cursors.No;
        }

        void EndDrag(bool drop)
        {
            dragTimer.Stop();
            HideGhost();
            bool wasOut = dragOut;
            int idx = dragIndex;
            Point at = PointToScreen(dragPt);
            dragOut = false; dragging = false; dragIndex = -1;
            if (wasOut && TabDragOut != null)
            {
                TabDragOut(idx, at, 2);
                if (drop) TabDragOut(idx, at, 1);
            }
            Cursor.Current = Cursors.Default;
        }

        void ShowGhost(Point screen, bool ok)
        {
            if (dragIndex < 0 || dragIndex >= Tabs.Count) return;
            if (ghost == null || ghost.IsDisposed) ghost = new TabGhost();
            ghost.SetTab(Tabs[dragIndex].Title, Tabs[dragIndex].Color, ok);
            ghost.Location = new Point(screen.X + Ui.S(14), screen.Y + Ui.S(10));
            if (!ghost.Visible) ghost.Show();
        }

        void HideGhost()
        {
            if (ghost != null && !ghost.IsDisposed && ghost.Visible) ghost.Hide();
        }

        protected override void OnMouseCaptureChanged(EventArgs e)
        {
            base.OnMouseCaptureChanged(e);
            // 마우스를 다른 곳이 가져갔으면 (버튼을 뗀 경우는 OnMouseUp이 처리) 끌기 취소
            if (dragging && (MouseButtons & MouseButtons.Left) != 0) EndDrag(false);
            else if (dragging) BeginInvoke((MethodInvoker)delegate { if (dragging && (MouseButtons & MouseButtons.Left) == 0) EndDrag(false); });
        }

        protected override void OnMouseLeave(EventArgs e)
        {
            base.OnMouseLeave(e);
            hover = -1; hoverClose = hoverPlus = false;
            if (!repeatTimer.Enabled) hoverNav = -1;
            Invalidate();
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            if (StripMouseDown != null) StripMouseDown(this, EventArgs.Empty);
            int h = HitTab(e.Location);
            int hn = HitNav(e.Location);
            if (e.Button == MouseButtons.Left && hn >= 0)
            {
                if (hn == 2) { ShowTabList(); return; }
                repeatDir = hn == 0 ? -1 : 1;
                Step(repeatDir);
                repeatTimer.Interval = 400;
                repeatTimer.Start();
                return;
            }
            if (e.Button == MouseButtons.Left)
            {
                bool onClose = h >= 0 && ShowsClose(TabRect(h)) && CloseRect(TabRect(h)).Contains(e.Location) && (h == Active || h == hover);
                if (e.Clicks < 2) { firstClickTab = h >= 0 && !onClose ? Tabs[h] : null; secondOnSame = false; }
                else secondOnSame = h >= 0 && !onClose && firstClickTab != null && Tabs[h] == firstClickTab;
                if (onClose) { pressClose = true; return; }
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
            repeatTimer.Stop();
            int h = HitTab(e.Location);
            if (e.Button == MouseButtons.Left && dragging)
            {
                if (dragOut) DragTo(e.Location, false);
                EndDrag(true);
                pressClose = false;
                firstClickTab = null; secondOnSame = false;   // 끌었으면 두 번 클릭으로 보지 않음
                return;
            }
            if (e.Button == MouseButtons.Left)
            {
                if (pressClose && h >= 0 && CloseRect(TabRect(h)).Contains(e.Location) && TabClosing != null) TabClosing(h);
                else if (!dragging && h < 0 && PlusRect().Contains(e.Location) && NewTabClicked != null) NewTabClicked();
            }
            else if (e.Button == MouseButtons.Middle && h >= 0 && TabClosing != null) TabClosing(h);
            else if (e.Button == MouseButtons.Right && h >= 0 && TabMenu != null) TabMenu(h, PointToScreen(e.Location));
            pressClose = false; dragIndex = -1; dragging = false; dragTimer.Stop();
        }

        protected override void OnMouseDoubleClick(MouseEventArgs e)
        {
            base.OnMouseDoubleClick(e);
            if (e.Button == MouseButtons.Left)
            {
                int h = HitTab(e.Location);
                bool close = h >= 0 && secondOnSame && firstClickTab != null && Tabs[h] == firstClickTab;
                firstClickTab = null; secondOnSame = false;
                if (close) { if (TabClosing != null) TabClosing(h); return; }
            }
            if (e.Button == MouseButtons.Left && HitTab(e.Location) < 0 && HitNav(e.Location) < 0 && !PlusRect().Contains(e.Location) && e.X > BadgeW && e.X < TabsRight && NewTabClicked != null) NewTabClicked();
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
            // 크기가 바뀌면 지금 탭이 보이는 한도에서 앞쪽 탭부터 최대한 보이게
            if (Active >= 0 && Active < Tabs.Count && !dragging)
            {
                EnsureLayout();
                scroll = xs[Active] + ws[Active] - Avail;
            }
            scroll = Math.Max(0, Math.Min(MaxScroll, scroll));
            Invalidate();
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
            if (disposing)
            {
                dragHoverTimer.Dispose(); tip.Dispose(); repeatTimer.Dispose(); dragTimer.Dispose();
                if (ghost != null) ghost.Dispose();
            }
            base.Dispose(disposing);
        }
    }

    // 탭을 다른 창으로 끌 때 마우스를 따라다니는 작은 탭 그림
    class TabGhost : Form
    {
        string title = ""; Color color = Color.Empty; bool ok = true;

        public TabGhost()
        {
            FormBorderStyle = FormBorderStyle.None;
            ShowInTaskbar = false;
            StartPosition = FormStartPosition.Manual;
            TopMost = true;
            BackColor = Color.White;
            Opacity = 0.9;
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint, true);
        }

        protected override bool ShowWithoutActivation { get { return true; } }

        protected override CreateParams CreateParams
        {
            get
            {
                CreateParams cp = base.CreateParams;
                cp.ExStyle |= 0x08000000 | 0x80 | 0x20;   // 활성화 안 함 · 작업 표시줄 없음 · 마우스 통과
                return cp;
            }
        }

        public void SetTab(string t, Color c, bool canDrop)
        {
            t = t ?? "";
            if (t == title && c == color && canDrop == ok && Width > 1) return;
            title = t; color = c; ok = canDrop;
            Size sz = TextRenderer.MeasureText(title, Ui.TabBoldFont, Size.Empty, TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine);
            Size = new Size(Math.Min(Ui.S(260), sz.Width + Ui.S(24)), Ui.S(28));
            Invalidate();
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            Color back = color.IsEmpty ? Color.White : Ui.Blend(color, Color.White, 0.42);
            g.Clear(back);
            using (Pen p = new Pen(ok ? Ui.Accent : Color.FromArgb(170, 174, 182), Math.Max(1f, Ui.Scale * 1.5f)))
                g.DrawRectangle(p, 0, 0, Width - 1, Height - 1);
            TextRenderer.DrawText(g, title, Ui.TabBoldFont, new Rectangle(Ui.S(10), 0, Width - Ui.S(16), Height), ok ? Color.FromArgb(24, 28, 34) : Color.FromArgb(120, 124, 132),
                TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine);
        }
    }
}
