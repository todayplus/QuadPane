using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;
using System.Windows.Forms;

namespace QuadPane
{
    // 이미지 미리보기: 창에 맞춤 / 실제 크기, 휠 확대·축소, 끌어서 이동, GIF 움직임, 여러 쪽 TIFF
    class ImageView : Control
    {
        Image img;
        MemoryStream src;
        bool fit = true;
        float zoom = 1f;
        PointF center;            // 확대 모드에서 화면 가운데에 오는 이미지 좌표
        Point dragStart; PointF dragCenter; bool dragging;
        Bitmap cache; Size cacheFor;
        bool animating;
        public int Pages = 1, Page;
        public event EventHandler InfoChanged;

        public ImageView()
        {
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.ResizeRedraw | ControlStyles.Selectable, true);
            BackColor = Color.White;
        }

        public bool HasImage { get { return img != null; } }

        public string Info
        {
            get
            {
                if (img == null) return "";
                string s = img.Width + " × " + img.Height;
                s += fit ? " · 창에 맞춤" : " · " + Math.Round(zoom * 100) + "%";
                if (Pages > 1) s += " · " + (Page + 1) + "/" + Pages + "쪽";
                return s;
            }
        }

        public static Image Load(byte[] data, out MemoryStream ms)
        {
            ms = new MemoryStream(data);
            Image im = Image.FromStream(ms);
            try
            {
                int frames = 1;
                try { frames = im.GetFrameCount(FrameDimension.Time); } catch { }
                if (frames <= 1 && Array.IndexOf(im.PropertyIdList, 0x0112) >= 0)
                {
                    int o = im.GetPropertyItem(0x0112).Value[0];
                    RotateFlipType t = RotateFlipType.RotateNoneFlipNone;
                    switch (o)
                    {
                        case 2: t = RotateFlipType.RotateNoneFlipX; break;
                        case 3: t = RotateFlipType.Rotate180FlipNone; break;
                        case 4: t = RotateFlipType.Rotate180FlipX; break;
                        case 5: t = RotateFlipType.Rotate90FlipX; break;
                        case 6: t = RotateFlipType.Rotate90FlipNone; break;
                        case 7: t = RotateFlipType.Rotate270FlipX; break;
                        case 8: t = RotateFlipType.Rotate270FlipNone; break;
                    }
                    if (t != RotateFlipType.RotateNoneFlipNone) im.RotateFlip(t);
                }
            }
            catch { }
            return im;
        }

        public void SetImage(Image image, MemoryStream stream)
        {
            Clear();
            img = image; src = stream;
            fit = true; zoom = 1f;
            center = new PointF(img.Width / 2f, img.Height / 2f);
            Pages = 1; Page = 0;
            try { Pages = Math.Max(1, img.GetFrameCount(FrameDimension.Page)); } catch { }
            if (ImageAnimator.CanAnimate(img))
            {
                try { ImageAnimator.Animate(img, OnFrame); animating = true; } catch { }
            }
            Invalidate();
            RaiseInfo();
        }

        public void SetPage(int p)
        {
            if (img == null || Pages <= 1) return;
            p = Math.Max(0, Math.Min(Pages - 1, p));
            try { img.SelectActiveFrame(FrameDimension.Page, p); Page = p; } catch { }
            DropCache();
            Invalidate();
            RaiseInfo();
        }

        void OnFrame(object o, EventArgs e)
        {
            try { if (IsHandleCreated && !IsDisposed) BeginInvoke((MethodInvoker)Invalidate); } catch { }
        }

        public void Clear()
        {
            if (img != null)
            {
                if (animating) { try { ImageAnimator.StopAnimate(img, OnFrame); } catch { } animating = false; }
                img.Dispose(); img = null;
            }
            if (src != null) { src.Dispose(); src = null; }
            DropCache();
            Invalidate();
        }

        void DropCache() { if (cache != null) { cache.Dispose(); cache = null; } }

        void RaiseInfo() { if (InfoChanged != null) InfoChanged(this, EventArgs.Empty); }

        float FitScale()
        {
            if (img == null || Width < 4 || Height < 4) return 1f;
            float s = Math.Min((Width - 8f) / img.Width, (Height - 8f) / img.Height);
            return Math.Min(1f, Math.Max(0.01f, s));
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.Clear(BackColor);
            if (img == null) return;
            if (animating) { try { ImageAnimator.UpdateFrames(img); } catch { } DropCache(); }
            try
            {
                if (fit)
                {
                    float s = FitScale();
                    int w = Math.Max(1, (int)(img.Width * s)), h = Math.Max(1, (int)(img.Height * s));
                    Rectangle dst = new Rectangle((Width - w) / 2, (Height - h) / 2, w, h);
                    if (!animating && (img.Width * img.Height > 4000000 || s < 0.5f))
                    {
                        if (cache == null || cacheFor != dst.Size)
                        {
                            DropCache();
                            cache = new Bitmap(w, h, PixelFormat.Format32bppPArgb);
                            using (Graphics cg = Graphics.FromImage(cache))
                            {
                                cg.InterpolationMode = InterpolationMode.HighQualityBicubic;
                                cg.PixelOffsetMode = PixelOffsetMode.HighQuality;
                                cg.DrawImage(img, new Rectangle(0, 0, w, h));
                            }
                            cacheFor = dst.Size;
                        }
                        g.DrawImageUnscaled(cache, dst.Location);
                    }
                    else
                    {
                        g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                        g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                        g.DrawImage(img, dst);
                    }
                }
                else
                {
                    g.InterpolationMode = zoom >= 2f ? InterpolationMode.NearestNeighbor : InterpolationMode.HighQualityBilinear;
                    g.PixelOffsetMode = PixelOffsetMode.Half;
                    float x = Width / 2f - center.X * zoom, y = Height / 2f - center.Y * zoom;
                    g.DrawImage(img, x, y, img.Width * zoom, img.Height * zoom);
                }
            }
            catch { }
        }

        protected override void OnResize(EventArgs e) { base.OnResize(e); if (fit) RaiseInfo(); }

        protected override void OnMouseWheel(MouseEventArgs e)
        {
            base.OnMouseWheel(e);
            if (img == null) return;
            float cur = fit ? FitScale() : zoom;
            if (fit) center = new PointF(img.Width / 2f, img.Height / 2f);
            // 마우스 위치의 이미지 좌표 유지
            PointF before = new PointF(center.X + (e.X - Width / 2f) / cur, center.Y + (e.Y - Height / 2f) / cur);
            float nz = e.Delta > 0 ? cur * 1.25f : cur / 1.25f;
            nz = Math.Max(0.02f, Math.Min(32f, nz));
            fit = false; zoom = nz;
            center = new PointF(before.X - (e.X - Width / 2f) / zoom, before.Y - (e.Y - Height / 2f) / zoom);
            Invalidate(); RaiseInfo();
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            Focus();
            if (e.Button == MouseButtons.Left && img != null && !fit)
            {
                dragging = true; dragStart = e.Location; dragCenter = center; Cursor = Cursors.SizeAll;
            }
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            if (dragging)
            {
                center = new PointF(dragCenter.X - (e.X - dragStart.X) / zoom, dragCenter.Y - (e.Y - dragStart.Y) / zoom);
                Invalidate();
            }
        }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            base.OnMouseUp(e);
            if (dragging) { dragging = false; Cursor = Cursors.Default; }
        }

        protected override void OnDoubleClick(EventArgs e)
        {
            base.OnDoubleClick(e);
            if (img == null) return;
            if (fit) { fit = false; zoom = 1f; Point p = PointToClient(MousePosition); float s = FitScale(); center = new PointF(img.Width / 2f + (p.X - Width / 2f) / s, img.Height / 2f + (p.Y - Height / 2f) / s); }
            else fit = true;
            Invalidate(); RaiseInfo();
        }

        public void ToggleFit()
        {
            if (img == null) return;
            fit = !fit; zoom = 1f; center = new PointF(img.Width / 2f, img.Height / 2f);
            Invalidate(); RaiseInfo();
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing) Clear();
            base.Dispose(disposing);
        }
    }
}
