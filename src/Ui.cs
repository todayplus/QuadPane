using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Text;
using System.Globalization;
using System.Windows.Forms;

namespace QuadPane
{
    // 화면 크기 배율·글꼴·색·공통 대화상자
    static class Ui
    {
        public static float Scale = 1f;
        public static Font Font, BoldFont, SmallFont, GlyphFont, MonoFont;
        public static bool HasGlyphs;
        public static readonly CultureInfo Ko = new CultureInfo("ko-KR");

        public static readonly Color Accent = Color.FromArgb(47, 111, 222);
        public static readonly Color AccentLight = Color.FromArgb(225, 236, 252);
        public static readonly Color StripBack = Color.FromArgb(236, 238, 241);
        public static readonly Color StripBackActive = Color.FromArgb(222, 232, 250);
        public static readonly Color NavBack = Color.FromArgb(250, 250, 251);
        public static readonly Color Line = Color.FromArgb(218, 221, 226);
        public static readonly Color Hover = Color.FromArgb(229, 236, 247);
        public static readonly Color Pressed = Color.FromArgb(204, 218, 240);
        public static readonly Color SubText = Color.FromArgb(96, 104, 114);

        public static int S(int px) { return (int)Math.Round(px * Scale); }

        public static void Init()
        {
            try { using (Graphics g = Graphics.FromHwnd(IntPtr.Zero)) Scale = Math.Max(1f, g.DpiX / 96f); } catch { Scale = 1f; }
            Font = new Font("Malgun Gothic", 9f);
            BoldFont = new Font("Malgun Gothic", 9f, FontStyle.Bold);
            SmallFont = new Font("Malgun Gothic", 8.25f);
            MonoFont = new Font("Consolas", 9.75f);
            string glyph = null;
            try
            {
                using (InstalledFontCollection fc = new InstalledFontCollection())
                    foreach (FontFamily f in fc.Families)
                    {
                        if (f.Name == "Segoe Fluent Icons") { glyph = f.Name; break; }
                        if (f.Name == "Segoe MDL2 Assets") glyph = f.Name;
                    }
            }
            catch { }
            HasGlyphs = glyph != null;
            GlyphFont = HasGlyphs ? new Font(glyph, 10f) : Font;
        }

        // MDL2 글리프가 없으면 대체 문자
        public static string G(string glyph, string fallback) { return HasGlyphs ? glyph : fallback; }

        public static void Error(IWin32Window owner, string msg)
        {
            MessageBox.Show(owner, msg, Program.AppName, MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }

        public static void Info(IWin32Window owner, string msg)
        {
            MessageBox.Show(owner, msg, Program.AppName, MessageBoxButtons.OK, MessageBoxIcon.Information);
        }

        public static bool Ask(IWin32Window owner, string msg)
        {
            return MessageBox.Show(owner, msg, Program.AppName, MessageBoxButtons.YesNo, MessageBoxIcon.Question) == DialogResult.Yes;
        }

        // 1.2 MB 형식
        public static string Size(long b)
        {
            if (b < 0) return "";
            if (b < 1024) return b + " 바이트";
            double v = b; string[] u = { "KB", "MB", "GB", "TB", "PB" }; int i = -1;
            do { v /= 1024; i++; } while (v >= 1024 && i < u.Length - 1);
            return (v >= 100 ? v.ToString("0") : v >= 10 ? v.ToString("0.#") : v.ToString("0.##")) + " " + u[i];
        }

        // 탐색기식 크기 (KB 단위, 올림)
        public static string SizeKB(long b)
        {
            if (b < 0) return "";
            long kb = (b + 1023) / 1024;
            if (b > 0 && kb == 0) kb = 1;
            return kb.ToString("#,0") + " KB";
        }

        public static string Date(DateTime d)
        {
            if (d == DateTime.MinValue || d.Year < 1980) return "";
            return d.ToString("yyyy-MM-dd tt h:mm", Ko);
        }

        public static GraphicsPath RoundRect(Rectangle r, int rad)
        {
            GraphicsPath p = new GraphicsPath();
            int d = rad * 2;
            if (d <= 0) { p.AddRectangle(r); return p; }
            p.AddArc(r.X, r.Y, d, d, 180, 90);
            p.AddArc(r.Right - d, r.Y, d, d, 270, 90);
            p.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
            p.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
            p.CloseFigure();
            return p;
        }

        // 위쪽만 둥근 탭 모양
        public static GraphicsPath TabShape(Rectangle r, int rad)
        {
            GraphicsPath p = new GraphicsPath();
            int d = rad * 2;
            p.AddLine(r.X, r.Bottom, r.X, r.Y + rad);
            p.AddArc(r.X, r.Y, d, d, 180, 90);
            p.AddArc(r.Right - d, r.Y, d, d, 270, 90);
            p.AddLine(r.Right, r.Y + rad, r.Right, r.Bottom);
            p.CloseFigure();
            return p;
        }
    }

    // 글리프 아이콘 버튼 (포커스를 가져가지 않음)
    class IconButton : Control
    {
        static readonly ToolTip tip = new ToolTip();
        bool hover, down;
        bool isChecked;
        public string Glyph;
        public bool TextMode;

        public IconButton(string glyph, string tooltip)
        {
            Glyph = glyph;
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
            SetStyle(ControlStyles.Selectable, false);
            Size = new Size(Ui.S(28), Ui.S(26));
            Margin = Padding.Empty;
            if (!string.IsNullOrEmpty(tooltip)) tip.SetToolTip(this, tooltip);
        }

        public void SetTip(string t) { tip.SetToolTip(this, t); }

        public bool Checked
        {
            get { return isChecked; }
            set { if (isChecked != value) { isChecked = value; Invalidate(); } }
        }

        protected override void OnMouseEnter(EventArgs e) { hover = true; Invalidate(); base.OnMouseEnter(e); }
        protected override void OnMouseLeave(EventArgs e) { hover = false; down = false; Invalidate(); base.OnMouseLeave(e); }
        protected override void OnMouseDown(MouseEventArgs e) { if (e.Button == MouseButtons.Left) { down = true; Invalidate(); } base.OnMouseDown(e); }
        protected override void OnMouseUp(MouseEventArgs e) { down = false; Invalidate(); base.OnMouseUp(e); }
        protected override void OnEnabledChanged(EventArgs e) { Invalidate(); base.OnEnabledChanged(e); }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            Color back = Parent != null ? Parent.BackColor : SystemColors.Control;
            g.Clear(back);
            g.SmoothingMode = SmoothingMode.AntiAlias;
            Rectangle r = new Rectangle(1, 1, Width - 3, Height - 3);
            Color fill = Color.Empty;
            if (Enabled && down) fill = Ui.Pressed;
            else if (Enabled && hover) fill = Ui.Hover;
            else if (isChecked) fill = Ui.AccentLight;
            if (fill != Color.Empty)
                using (GraphicsPath p = Ui.RoundRect(r, Ui.S(4)))
                using (SolidBrush b = new SolidBrush(fill)) g.FillPath(b, p);
            Color fore = !Enabled ? Color.FromArgb(170, 174, 180) : isChecked ? Ui.Accent : Color.FromArgb(40, 44, 52);
            Font f = (TextMode || !Ui.HasGlyphs) ? Ui.Font : Ui.GlyphFont;
            TextRenderer.DrawText(g, Glyph ?? "", f, ClientRectangle, fore,
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding | TextFormatFlags.SingleLine);
        }
    }
}
