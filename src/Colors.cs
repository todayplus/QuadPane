using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace QuadPane
{
    // 폴더 색 (폴더 경로 → 색). settings.xml에 함께 저장
    static class FolderColors
    {
        public static readonly Dictionary<string, Color> Map = new Dictionary<string, Color>(StringComparer.OrdinalIgnoreCase);

        public static readonly string[] Names = { "빨강", "주황", "노랑", "초록", "청록", "하늘", "파랑", "보라", "분홍", "갈색", "회색" };
        public static readonly Color[] Palette = {
            Color.FromArgb(229, 72, 77), Color.FromArgb(242, 140, 40), Color.FromArgb(240, 196, 40), Color.FromArgb(56, 163, 88),
            Color.FromArgb(24, 160, 160), Color.FromArgb(52, 160, 230), Color.FromArgb(47, 98, 214), Color.FromArgb(142, 91, 217),
            Color.FromArgb(226, 101, 172), Color.FromArgb(150, 104, 66), Color.FromArgb(132, 138, 148) };

        // 비교용 경로 (끝의 \ 제거, / → \, 드라이브 뿌리는 C:\ 그대로)
        public static string Norm(string p)
        {
            if (string.IsNullOrEmpty(p) || p == FolderView.PC) return null;
            p = p.Trim().Replace('/', '\\');
            if (p.Length > 3) p = p.TrimEnd('\\');
            if (p.Length == 2 && p[1] == ':') p += "\\";
            return p.Length == 0 ? null : p;
        }

        // 이 폴더에 직접 지정한 색 (없으면 Color.Empty)
        public static Color Get(string p)
        {
            if (Map.Count == 0) return Color.Empty;
            string n = Norm(p);
            Color c;
            return n != null && Map.TryGetValue(n, out c) ? c : Color.Empty;
        }

        // inherit이면 가장 가까운 상위 폴더의 색까지 찾음 (탭 색)
        public static Color Find(string p, bool inherit)
        {
            if (Map.Count == 0) return Color.Empty;
            string n = Norm(p);
            int guard = 0;
            while (n != null && guard++ < 64)
            {
                Color c;
                if (Map.TryGetValue(n, out c)) return c;
                if (!inherit) break;
                n = Parent(n);
            }
            return Color.Empty;
        }

        public static string Parent(string n)
        {
            if (n == null || (n.Length <= 3 && n.EndsWith(":\\"))) return null;
            int i = n.LastIndexOf('\\');
            if (i <= 1) return null;   // \\server 위로는 없음
            string p = n.Substring(0, i);
            if (p.Length == 2 && p[1] == ':') p += "\\";
            return p;
        }

        public static void Set(IEnumerable<string> paths, Color c)
        {
            foreach (string p in paths)
            {
                string n = Norm(p);
                if (n == null) continue;
                if (c.IsEmpty) Map.Remove(n);
                else Map[n] = Color.FromArgb(255, c.R, c.G, c.B);
            }
        }

        // 색을 바꾸거나 폴더를 옮겨 색이 따라갔을 때 (화면 다시 그리기·저장)
        public static event Action Changed;
        public static void RaiseChanged() { if (Changed != null) Changed(); }

        // QuadPane에서 폴더 이름을 바꾸거나 옮기면 색도 따라감 (하위 폴더 색 포함)
        public static bool Renamed(string oldPath, string newPath)
        {
            List<KeyValuePair<string, string>> one = new List<KeyValuePair<string, string>>();
            one.Add(new KeyValuePair<string, string>(oldPath, newPath));
            return RenamedMany(one);
        }

        // 여러 개를 한꺼번에 (A↔B 맞바꾸기도 맞게): 옛 경로 → 새 경로
        public static bool RenamedMany(IList<KeyValuePair<string, string>> moves)
        {
            if (Map.Count == 0 || moves == null || moves.Count == 0) return false;
            List<KeyValuePair<string, string>> norm = new List<KeyValuePair<string, string>>();
            foreach (KeyValuePair<string, string> m in moves)
            {
                string o = Norm(m.Key), n = Norm(m.Value);
                if (o != null && n != null && !string.Equals(o, n, StringComparison.OrdinalIgnoreCase)) norm.Add(new KeyValuePair<string, string>(o, n));
            }
            if (norm.Count == 0) return false;
            Dictionary<string, Color> next = new Dictionary<string, Color>(StringComparer.OrdinalIgnoreCase);
            List<KeyValuePair<string, Color>> movedIn = new List<KeyValuePair<string, Color>>();
            bool any = false;
            foreach (KeyValuePair<string, Color> kv in Map)
            {
                string to = null;
                foreach (KeyValuePair<string, string> m in norm)
                {
                    if (string.Equals(kv.Key, m.Key, StringComparison.OrdinalIgnoreCase)) { to = m.Value; break; }
                    if (kv.Key.StartsWith(m.Key + "\\", StringComparison.OrdinalIgnoreCase)) { to = m.Value + kv.Key.Substring(m.Key.Length); break; }
                }
                if (to == null) next[kv.Key] = kv.Value;
                else { movedIn.Add(new KeyValuePair<string, Color>(to, kv.Value)); any = true; }
            }
            if (!any) return false;
            foreach (KeyValuePair<string, Color> kv in movedIn) next[kv.Key] = kv.Value;   // 옮겨 온 색이 우선
            Map.Clear();
            foreach (KeyValuePair<string, Color> kv in next) Map[kv.Key] = kv.Value;
            return true;
        }

        // 옮길 것 가운데 색이 걸린 폴더 (자신이나 하위 폴더에 색이 있는 것)
        public static List<string> WithColors(IEnumerable<string> paths)
        {
            List<string> l = new List<string>();
            if (Map.Count == 0) return l;
            foreach (string p in paths)
            {
                string n = Norm(p);
                if (n == null) continue;
                foreach (string k in Map.Keys)
                    if (string.Equals(k, n, StringComparison.OrdinalIgnoreCase) || k.StartsWith(n + "\\", StringComparison.OrdinalIgnoreCase)) { l.Add(p); break; }
            }
            return l;
        }

        public static string Hex(Color c) { return "#" + c.R.ToString("X2") + c.G.ToString("X2") + c.B.ToString("X2"); }

        public static Color Parse(string s)
        {
            s = (s ?? "").Trim().TrimStart('#');
            int v;
            if (s.Length == 6 && int.TryParse(s, System.Globalization.NumberStyles.HexNumber, System.Globalization.CultureInfo.InvariantCulture, out v))
                return Color.FromArgb(255, (v >> 16) & 255, (v >> 8) & 255, v & 255);
            return Color.Empty;
        }

        public static string NameOf(Color c)
        {
            if (c.IsEmpty) return "";
            for (int i = 0; i < Palette.Length; i++) if (Palette[i].ToArgb() == c.ToArgb()) return Names[i];
            return Hex(c);
        }

        // 목록에서 직접 그림을 못 바꿀 때 쓰는 글자색 (너무 밝은 색은 어둡게)
        public static Color TextColor(Color c)
        {
            return Ui.Blend(c, Color.Black, 0.72);
        }

        // 색 견본 그림 (메뉴용)
        public static Bitmap Swatch(Color c, int size)
        {
            Bitmap b = new Bitmap(size, size, PixelFormat.Format32bppArgb);
            using (Graphics g = Graphics.FromImage(b))
            {
                g.Clear(Color.Transparent);
                g.SmoothingMode = SmoothingMode.AntiAlias;
                Rectangle r = new Rectangle(1, 1, size - 3, size - 3);
                using (GraphicsPath p = Ui.RoundRect(r, Math.Max(2, size / 5)))
                {
                    using (SolidBrush br = new SolidBrush(c)) g.FillPath(br, p);
                    using (Pen pen = new Pen(Ui.Blend(c, Color.Black, 0.7))) g.DrawPath(pen, p);
                }
            }
            return b;
        }

        // 네이티브 메뉴용 견본 (불투명 사각형)
        public static IntPtr SwatchHbitmap(Color c, int size)
        {
            using (Bitmap b = new Bitmap(size, size, PixelFormat.Format32bppArgb))
            {
                using (Graphics g = Graphics.FromImage(b))
                {
                    g.Clear(c);
                    using (Pen pen = new Pen(Ui.Blend(c, Color.Black, 0.65))) g.DrawRectangle(pen, 0, 0, size - 1, size - 1);
                }
                return b.GetHbitmap(Color.White);
            }
        }

        // 고를 색 묻기 (지금 색을 먼저 보여 줌)
        public static Color Pick(IWin32Window owner, Color current)
        {
            using (ColorDialog d = new ColorDialog())
            {
                d.FullOpen = true;
                d.AnyColor = true;
                int[] custom = new int[16];
                for (int i = 0; i < Palette.Length && i < 16; i++) custom[i] = Palette[i].R | (Palette[i].G << 8) | (Palette[i].B << 16);
                d.CustomColors = custom;
                if (!current.IsEmpty) d.Color = current;
                return d.ShowDialog(owner) == DialogResult.OK ? Color.FromArgb(255, d.Color) : Color.Empty;
            }
        }

        // 고른 폴더들의 공통 색 (모두 같을 때만)
        public static Color Common(IList<string> paths)
        {
            Color c = Color.Empty;
            for (int i = 0; i < paths.Count; i++)
            {
                Color x = Get(paths[i]);
                if (i == 0) c = x;
                else if (x.ToArgb() != c.ToArgb() || x.IsEmpty != c.IsEmpty) return Color.Empty;
            }
            return c;
        }

        public static bool AnyColored(IList<string> paths)
        {
            foreach (string p in paths) if (!Get(p).IsEmpty) return true;
            return false;
        }

        // QuadPane 메뉴(탭·빈 곳·기본 메뉴)에 넣는 '폴더 색' 하위 메뉴
        public static ToolStripMenuItem MenuItem(string text, IList<string> paths, IWin32Window owner, Action changed)
        {
            ToolStripMenuItem root = new ToolStripMenuItem(text);
            Fill(root.DropDownItems, paths, owner, changed);
            root.Enabled = paths.Count > 0;
            return root;
        }

        // 색 견본 항목들을 메뉴에 채움
        public static void Fill(ToolStripItemCollection items, IList<string> paths, IWin32Window owner, Action changed)
        {
            Color cur = Common(paths);
            int sw = Ui.S(16);
            for (int i = 0; i < Palette.Length; i++)
            {
                Color c = Palette[i];
                ToolStripMenuItem it = new ToolStripMenuItem(Names[i], Swatch(c, sw), delegate { Set(paths, c); changed(); });
                it.Checked = !cur.IsEmpty && cur.ToArgb() == c.ToArgb();
                it.Enabled = paths.Count > 0;
                items.Add(it);
            }
            items.Add(new ToolStripSeparator());
            bool custom = !cur.IsEmpty && Array.FindIndex(Palette, delegate (Color p) { return p.ToArgb() == cur.ToArgb(); }) < 0;
            ToolStripMenuItem other = new ToolStripMenuItem(custom ? "다른 색... (" + Hex(cur) + ")" : "다른 색...", custom ? Swatch(cur, sw) : null, delegate
            {
                Color c = Pick(owner, cur.IsEmpty ? Get(paths.Count > 0 ? paths[0] : null) : cur);
                if (!c.IsEmpty) { Set(paths, c); changed(); }
            });
            other.Checked = custom;
            other.Enabled = paths.Count > 0;
            items.Add(other);
            ToolStripItem clear = items.Add("색 지우기", null, delegate { Set(paths, Color.Empty); changed(); });
            clear.Enabled = AnyColored(paths);
        }

        // 윈도우 오른쪽 메뉴에 넣는 '폴더 색' 하위 메뉴 (번호: baseId + 색 번호, +40 다른 색, +41 지우기)
        public static ShellMenu.Extra Extra(string text, IList<string> paths, int baseId)
        {
            ShellMenu.Extra m = new ShellMenu.Extra(text, 0);
            m.Children = new List<ShellMenu.Extra>();
            Color cur = Common(paths);
            for (int i = 0; i < Palette.Length; i++)
            {
                ShellMenu.Extra e = new ShellMenu.Extra(Names[i], baseId + i);
                e.Swatch = Palette[i];
                e.Checked = !cur.IsEmpty && cur.ToArgb() == Palette[i].ToArgb();
                m.Children.Add(e);
            }
            m.Children.Add(ShellMenu.Extra.Sep());
            m.Children.Add(new ShellMenu.Extra("다른 색...", baseId + 40));
            ShellMenu.Extra clear = new ShellMenu.Extra("색 지우기", baseId + 41);
            clear.Enabled = AnyColored(paths);
            m.Children.Add(clear);
            return m;
        }

        // Extra 번호를 실행. 바꿨으면 true
        public static bool RunExtra(int id, int baseId, IList<string> paths, IWin32Window owner)
        {
            int k = id - baseId;
            if (k >= 0 && k < Palette.Length) { Set(paths, Palette[k]); return true; }
            if (k == 40)
            {
                Color c = Pick(owner, Common(paths));
                if (c.IsEmpty) return false;
                Set(paths, c);
                return true;
            }
            if (k == 41) { Set(paths, Color.Empty); return true; }
            return false;
        }
    }

    // 셸 아이콘 목록 (IImageList) — comctl32를 직접 부르지 않고 COM으로 씀
    [ComImport, Guid("46EB5926-582E-4017-9FDF-E8998DAA0950"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IImageList
    {
        [PreserveSig] int Add(IntPtr hbmImage, IntPtr hbmMask, ref int pi);
        [PreserveSig] int ReplaceIcon(int i, IntPtr hicon, ref int pi);
        [PreserveSig] int SetOverlayImage(int iImage, int iOverlay);
        [PreserveSig] int Replace(int i, IntPtr hbmImage, IntPtr hbmMask);
        [PreserveSig] int AddMasked(IntPtr hbmImage, int crMask, ref int pi);
        [PreserveSig] int Draw(IntPtr pimldp);
        [PreserveSig] int Remove(int i);
        [PreserveSig] int GetIcon(int i, int flags, ref IntPtr picon);
        [PreserveSig] int GetImageInfo(int i, IntPtr pImageInfo);
        [PreserveSig] int Copy(int iDst, IntPtr punkSrc, int iSrc, int uFlags);
        [PreserveSig] int Merge(int i1, IntPtr punk2, int i2, int dx, int dy, ref Guid riid, ref IntPtr ppv);
        [PreserveSig] int Clone(ref Guid riid, ref IntPtr ppv);
        [PreserveSig] int GetImageRect(int i, IntPtr prc);
        [PreserveSig] int GetIconSize(ref int cx, ref int cy);
    }

    // 색 지정 폴더가 있는 목록에서만 쓰는 아이콘 목록.
    // 시스템 아이콘을 필요할 때 한 개씩 옮겨 담고, 색 폴더는 그 색으로 물들인 아이콘을 담음.
    static class IconMirror
    {
        static bool tried, ok;
        static IImageList sysSmall, sysLarge;
        static ImageList small, large;
        static readonly Dictionary<long, int> map = new Dictionary<long, int>();
        public static int Gen;

        public static bool Ok { get { Init(); return ok; } }
        public static IntPtr SmallHandle { get { return Ok ? small.Handle : IntPtr.Zero; } }
        public static IntPtr LargeHandle { get { return Ok ? large.Handle : IntPtr.Zero; } }

        static void Init()
        {
            if (tried) return;
            tried = true;
            if (!Native.IsWindows) return;
            try
            {
                sysSmall = Sys(1);                      // SHIL_SMALL
                sysLarge = Sys(2) ?? Sys(0);            // SHIL_EXTRALARGE (48), 없으면 SHIL_LARGE
                if (sysSmall == null || sysLarge == null) return;
                int sx = 0, sy = 0, lx = 0, ly = 0;
                if (sysSmall.GetIconSize(ref sx, ref sy) != 0 || sx <= 0 || sy <= 0) return;
                if (sysLarge.GetIconSize(ref lx, ref ly) != 0 || lx <= 0 || ly <= 0) return;
                small = new ImageList(); small.ColorDepth = ColorDepth.Depth32Bit; small.ImageSize = new Size(Math.Min(256, sx), Math.Min(256, sy));
                large = new ImageList(); large.ColorDepth = ColorDepth.Depth32Bit; large.ImageSize = new Size(Math.Min(256, lx), Math.Min(256, ly));
                IntPtr h1 = small.Handle, h2 = large.Handle;
                if (h1 == IntPtr.Zero || h2 == IntPtr.Zero) return;
                AddBlank();
                ok = true;
            }
            catch (Exception ex) { Program.Log(ex); ok = false; }
        }

        static IImageList Sys(int shil)
        {
            Guid iid = Native.IID_IImageList;
            IntPtr p;
            try
            {
                if (Native.SHGetImageList(shil, ref iid, out p) != 0 || p == IntPtr.Zero) return null;
            }
            catch { return null; }
            try { return Marshal.GetObjectForIUnknown(p) as IImageList; }
            catch { return null; }
            finally { Marshal.Release(p); }
        }

        // 0번은 빈 그림 (실패했을 때 씀)
        static void AddBlank()
        {
            using (Bitmap a = new Bitmap(small.ImageSize.Width, small.ImageSize.Height, PixelFormat.Format32bppArgb))
            using (Bitmap b = new Bitmap(large.ImageSize.Width, large.ImageSize.Height, PixelFormat.Format32bppArgb))
            {
                small.Images.Add(a);
                large.Images.Add(b);
            }
        }

        // 시스템 아이콘 번호 → 이 목록의 번호 (color가 있으면 물들인 아이콘)
        public static int Map(int sys, Color color)
        {
            if (sys < 0) return 0;
            if (!Ok) return sys;
            long key = ((long)sys << 32) | (uint)(color.IsEmpty ? 0 : color.ToArgb());
            int idx;
            if (map.TryGetValue(key, out idx)) return idx;
            try
            {
                if (small.Images.Count >= 3000)
                {
                    small.Images.Clear(); large.Images.Clear(); map.Clear();
                    AddBlank();
                    Gen++;
                }
                Bitmap s = FromList(sysSmall, sys, small.ImageSize), l = FromList(sysLarge, sys, large.ImageSize);
                if (!color.IsEmpty)
                {
                    Bitmap s2 = Tint(s, color), l2 = Tint(l, color);
                    s.Dispose(); l.Dispose(); s = s2; l = l2;
                }
                small.Images.Add(s);
                large.Images.Add(l);
                s.Dispose(); l.Dispose();
                idx = small.Images.Count - 1;
                if (large.Images.Count - 1 != idx)
                {
                    // 두 목록 번호가 어긋나면 처음부터 다시
                    small.Images.Clear(); large.Images.Clear(); map.Clear(); AddBlank(); Gen++;
                    return 0;
                }
                map[key] = idx;
                return idx;
            }
            catch (Exception ex) { Program.Log(ex); return 0; }
        }

        static Bitmap FromList(IImageList il, int i, Size size)
        {
            IntPtr h = IntPtr.Zero;
            try
            {
                if (il.GetIcon(i, 1 /*ILD_TRANSPARENT*/, ref h) == 0 && h != IntPtr.Zero)
                    using (Icon ic = Icon.FromHandle(h))
                    using (Bitmap b = ic.ToBitmap())
                        return Fit(b, size);
            }
            catch { }
            finally { if (h != IntPtr.Zero) Native.DestroyIcon(h); }
            return new Bitmap(size.Width, size.Height, PixelFormat.Format32bppArgb);
        }

        public static Bitmap Fit(Bitmap b, Size size)
        {
            if (b.Width == size.Width && b.Height == size.Height)
                return b.Clone(new Rectangle(0, 0, b.Width, b.Height), PixelFormat.Format32bppArgb);
            Bitmap r = new Bitmap(size.Width, size.Height, PixelFormat.Format32bppArgb);
            using (Graphics g = Graphics.FromImage(r))
            {
                g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                float k = Math.Min((float)size.Width / b.Width, (float)size.Height / b.Height);
                int w = Math.Max(1, (int)Math.Round(b.Width * k)), hh = Math.Max(1, (int)Math.Round(b.Height * k));
                g.DrawImage(b, new Rectangle((size.Width - w) / 2, (size.Height - hh) / 2, w, hh));
            }
            return r;
        }

        // 그림의 밝기를 살려 원하는 색으로 물들임 (노란 폴더 → 고른 색 폴더)
        public static Bitmap Tint(Bitmap src, Color c)
        {
            Bitmap b = src.Clone(new Rectangle(0, 0, src.Width, src.Height), PixelFormat.Format32bppArgb);
            Rectangle rect = new Rectangle(0, 0, b.Width, b.Height);
            BitmapData d = b.LockBits(rect, ImageLockMode.ReadWrite, PixelFormat.Format32bppArgb);
            try
            {
                int n = Math.Abs(d.Stride) * b.Height;
                byte[] px = new byte[n];
                Marshal.Copy(d.Scan0, px, 0, n);
                for (int k = 0; k + 3 < n; k += 4)
                {
                    if (px[k + 3] == 0) continue;
                    double l = (0.114 * px[k] + 0.587 * px[k + 1] + 0.299 * px[k + 2]) / 255.0;
                    double f = 0.2 + 0.98 * l;
                    double r, g, bl;
                    if (f <= 1)
                    {
                        r = c.R * f; g = c.G * f; bl = c.B * f;
                    }
                    else
                    {
                        double t = Math.Min(1.0, (f - 1) * 2.4);
                        r = c.R + (255 - c.R) * t; g = c.G + (255 - c.G) * t; bl = c.B + (255 - c.B) * t;
                    }
                    px[k] = (byte)Math.Max(0, Math.Min(255, (int)Math.Round(bl)));
                    px[k + 1] = (byte)Math.Max(0, Math.Min(255, (int)Math.Round(g)));
                    px[k + 2] = (byte)Math.Max(0, Math.Min(255, (int)Math.Round(r)));
                }
                Marshal.Copy(px, 0, d.Scan0, n);
            }
            finally { b.UnlockBits(d); }
            return b;
        }
    }
}
