using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace QuadPane
{
    // PDF 한 개를 쪽 단위로 그려 주는 것 (윈도우 PDF 엔진 또는 시험용 가짜)
    interface IPdfRenderer : IDisposable
    {
        int PageCount { get; }
        SizeF PageSize(int i);            // 1/96인치 단위
        Bitmap Render(int i, int width);  // 폭 width 픽셀로 그린 그림
    }

    // 윈도우 10·11에 들어 있는 PDF 엔진(Windows.Data.Pdf, PowerToys도 쓰는 것)을 리플렉션으로 부름.
    // 따로 설치할 것이 없고, 쪽수 제한도 없음.
    static class WinPdf
    {
        static readonly object initLock = new object();
        static bool tried, ok;
        static Type tDoc, tPage, tOpts, tRas;
        static MethodInfo mLoad, mAsTaskOp, mAsTaskAction, mAsRas, mGetPage, mRender;
        static PropertyInfo pCount, pSize, pDestW, pDestH;
        public static string Error;

        public static bool Available { get { if (TestOverride != null) return true; Init(); return ok; } }
        // 이미 확인했는지 (화면 스레드에서는 확인을 미리 하지 않으려고)
        public static bool Checked { get { return TestOverride != null || tried; } }

        // 시험용: 윈도우 PDF 엔진 대신 쓸 것 (평소에는 null)
        internal static Func<byte[], IPdfRenderer> TestOverride;

        static Type Need(string name)
        {
            Type t = Type.GetType(name, false);
            if (t == null) throw new TypeLoadException(name.Substring(0, name.IndexOf(',')) + " 형식을 찾지 못했습니다.");
            return t;
        }

        static void Init()
        {
            lock (initLock)
            {
                if (tried) return;
                tried = true;
                if (!Native.IsWindows) { Error = "윈도우에서만 쓸 수 있습니다."; return; }
                try
                {
                    tDoc = Need("Windows.Data.Pdf.PdfDocument, Windows.Data, ContentType=WindowsRuntime");
                    tPage = Need("Windows.Data.Pdf.PdfPage, Windows.Data, ContentType=WindowsRuntime");
                    tOpts = Need("Windows.Data.Pdf.PdfPageRenderOptions, Windows.Data, ContentType=WindowsRuntime");
                    tRas = Need("Windows.Storage.Streams.IRandomAccessStream, Windows.Storage, ContentType=WindowsRuntime");
                    Assembly rt = Assembly.Load("System.Runtime.WindowsRuntime, Version=4.0.0.0, Culture=neutral, PublicKeyToken=b77a5c561934e089");
                    Type ext = rt.GetType("System.WindowsRuntimeSystemExtensions", true);
                    foreach (MethodInfo m in ext.GetMethods(BindingFlags.Public | BindingFlags.Static))
                    {
                        if (m.Name != "AsTask") continue;
                        ParameterInfo[] ps = m.GetParameters();
                        if (ps.Length != 1) continue;
                        Type pt = ps[0].ParameterType;
                        if (m.IsGenericMethodDefinition && pt.IsGenericType && pt.Name == "IAsyncOperation`1") mAsTaskOp = m;
                        else if (!m.IsGenericMethodDefinition && pt.Name == "IAsyncAction") mAsTaskAction = m;
                    }
                    Type sx = rt.GetType("System.IO.WindowsRuntimeStreamExtensions", true);
                    mAsRas = sx.GetMethod("AsRandomAccessStream", BindingFlags.Public | BindingFlags.Static, null, new Type[] { typeof(Stream) }, null);
                    mLoad = tDoc.GetMethod("LoadFromStreamAsync", new Type[] { tRas });
                    mGetPage = tDoc.GetMethod("GetPage", new Type[] { typeof(uint) });
                    pCount = tDoc.GetProperty("PageCount");
                    pSize = tPage.GetProperty("Size");
                    mRender = tPage.GetMethod("RenderToStreamAsync", new Type[] { tRas, tOpts });
                    pDestW = tOpts.GetProperty("DestinationWidth");
                    pDestH = tOpts.GetProperty("DestinationHeight");
                    if (mAsTaskOp == null || mAsTaskAction == null || mAsRas == null || mLoad == null || mGetPage == null
                        || pCount == null || pSize == null || mRender == null || pDestW == null || pDestH == null)
                        throw new MissingMethodException("윈도우 PDF 엔진의 일부 기능을 찾지 못했습니다.");
                    ok = true;
                }
                catch (Exception ex) { Error = Msg(ex); ok = false; }
            }
        }

        public static string Msg(Exception ex)
        {
            while ((ex is TargetInvocationException || ex is AggregateException) && ex.InnerException != null) ex = ex.InnerException;
            return ex.Message;
        }

        static object Call(MethodInfo m, object target, params object[] a)
        {
            try { return m.Invoke(target, a); }
            catch (TargetInvocationException te) { throw te.InnerException ?? te; }
        }

        static void Wait(Task t)
        {
            try
            {
                if (!t.Wait(120000)) throw new TimeoutException("윈도우 PDF 엔진이 응답하지 않습니다.");
            }
            catch (AggregateException ae) { throw ae.InnerException ?? ae; }
        }

        static object Await(object op, Type result)
        {
            Task t = (Task)Call(mAsTaskOp.MakeGenericMethod(result), null, op);
            Wait(t);
            return t.GetType().GetProperty("Result").GetValue(t, null);
        }

        // 파일 내용을 통째로 받아 엶 (파일을 잡고 있지 않으므로 미리보기 중에도 이름 바꾸기·지우기가 됨)
        public static IPdfRenderer Load(byte[] data)
        {
            if (TestOverride != null) return TestOverride(data);
            Init();
            if (!ok) throw new InvalidOperationException(Error);
            MemoryStream ms = new MemoryStream(data, 0, data.Length, false, true);
            object ras = Call(mAsRas, null, ms);
            object doc = Await(Call(mLoad, null, ras), tDoc);
            return new Doc(doc, ms, ras);
        }

        static void Close(object o)
        {
            IDisposable d = o as IDisposable;
            if (d != null) try { d.Dispose(); } catch { }
        }

        class Doc : IPdfRenderer
        {
            object doc, ras;
            readonly MemoryStream ms;
            readonly int count;
            readonly SizeF[] sizes;

            public Doc(object doc, MemoryStream ms, object ras)
            {
                this.doc = doc; this.ms = ms; this.ras = ras;
                count = (int)Convert.ToUInt32(pCount.GetValue(doc, null));
                sizes = new SizeF[count];
            }

            public int PageCount { get { return count; } }

            SizeF SizeOf(object page)
            {
                object s = pSize.GetValue(page, null);
                float w = Num(s, "Width"), h = Num(s, "Height");
                if (w < 1 || h < 1 || float.IsNaN(w) || float.IsNaN(h)) return new SizeF(816, 1056);
                return new SizeF(w, h);
            }

            // Windows.Foundation.Size의 Width·Height (속성이든 필드든)
            static float Num(object s, string name)
            {
                Type st = s.GetType();
                PropertyInfo p = st.GetProperty(name);
                if (p != null) return Convert.ToSingle(p.GetValue(s, null));
                FieldInfo f = st.GetField(name);
                if (f != null) return Convert.ToSingle(f.GetValue(s));
                return 0;
            }

            public SizeF PageSize(int i)
            {
                if (sizes[i].IsEmpty)
                {
                    object page = Call(mGetPage, doc, (uint)i);
                    try { sizes[i] = SizeOf(page); }
                    finally { Close(page); }
                }
                return sizes[i];
            }

            public Bitmap Render(int i, int width)
            {
                object page = Call(mGetPage, doc, (uint)i);
                MemoryStream outMs = new MemoryStream();
                try
                {
                    SizeF s = sizes[i].IsEmpty ? (sizes[i] = SizeOf(page)) : sizes[i];
                    int height = Math.Max(1, (int)Math.Round(width * s.Height / s.Width));
                    object opts = Activator.CreateInstance(tOpts);
                    pDestW.SetValue(opts, (uint)width, null);
                    pDestH.SetValue(opts, (uint)height, null);
                    object outRas = Call(mAsRas, null, outMs);
                    Wait((Task)Call(mAsTaskAction, null, Call(mRender, page, outRas, opts)));
                    outMs.Position = 0;
                    using (Image im = Image.FromStream(outMs)) return new Bitmap(im);
                }
                finally { Close(page); outMs.Dispose(); }
            }

            public void Dispose()
            {
                try { if (doc != null && Marshal.IsComObject(doc)) Marshal.FinalReleaseComObject(doc); } catch { }
                doc = null;
                Close(ras); ras = null;
                ms.Dispose();
            }
        }
    }

    // 파일 하나를 여는 동안 쓰는 작업 스레드: 열기·쪽 크기 읽기·보이는 쪽 그리기
    class PdfSession
    {
        readonly Control ui;
        readonly Func<IPdfRenderer> open;
        readonly object sync = new object();
        readonly AutoResetEvent ev = new AutoResetEvent(false);
        volatile bool stop;
        List<KeyValuePair<int, int>> want = new List<KeyValuePair<int, int>>();
        readonly HashSet<long> done = new HashSet<long>();
        public Action<PdfSession, SizeF[]> Loaded;
        public Action<PdfSession, string> Failed;
        public Action<PdfSession, int, int, Bitmap, string> Rendered;

        public PdfSession(Control ui, Func<IPdfRenderer> open)
        {
            this.ui = ui; this.open = open;
        }

        public void Start()
        {
            Thread t = new Thread(Run);
            t.IsBackground = true;
            t.Name = "QuadPane PDF";
            t.Start();
        }

        static long Key(int page, int width) { return (long)page * 100000 + width; }

        void Post(MethodInvoker m, Bitmap orphan)
        {
            try
            {
                if (!ui.IsDisposed && ui.IsHandleCreated) { ui.BeginInvoke(m); return; }
            }
            catch { }
            if (orphan != null) orphan.Dispose();
        }

        void Run()
        {
            HangDump.NameThisThread("PDF 그리기");
            IPdfRenderer doc = null;
            try
            {
                try
                {
                    doc = open();
                    int n = doc.PageCount;
                    if (n <= 0) throw new InvalidDataException("쪽이 없는 PDF입니다.");
                    SizeF[] sz = new SizeF[n];
                    for (int i = 0; i < n && !stop; i++)
                    {
                        try { sz[i] = doc.PageSize(i); }
                        catch { sz[i] = i > 0 ? sz[i - 1] : new SizeF(816, 1056); }
                    }
                    if (stop) return;
                    Post(delegate { if (Loaded != null) Loaded(this, sz); }, null);
                }
                catch (Exception ex)
                {
                    string m = WinPdf.Msg(ex);
                    if (!stop) Post(delegate { if (Failed != null) Failed(this, m); }, null);
                    return;
                }
                while (!stop)
                {
                    int page = -1, width = 0;
                    lock (sync)
                    {
                        foreach (KeyValuePair<int, int> kv in want)
                        {
                            long k = Key(kv.Key, kv.Value);
                            if (done.Contains(k)) continue;
                            done.Add(k);
                            page = kv.Key; width = kv.Value;
                            break;
                        }
                    }
                    if (page < 0) { ev.WaitOne(2000); continue; }
                    Bitmap b = null; string err = null;
                    try { b = doc.Render(page, width); }
                    catch (Exception ex) { err = WinPdf.Msg(ex); }
                    if (stop) { if (b != null) b.Dispose(); break; }
                    int p = page, w = width; Bitmap bb = b; string e = err;
                    Post(delegate
                    {
                        if (Rendered != null) Rendered(this, p, w, bb, e);
                        else if (bb != null) bb.Dispose();
                    }, b);
                }
            }
            finally
            {
                if (doc != null) try { doc.Dispose(); } catch { }
            }
        }

        // 그릴 쪽 (앞에 있을수록 먼저)
        public void Want(List<KeyValuePair<int, int>> list)
        {
            lock (sync) want = list;
            ev.Set();
        }

        // 화면에서 지운 쪽은 다시 그릴 수 있게
        public void Forget(int page)
        {
            lock (sync) done.RemoveWhere(delegate (long k) { return k / 100000 == page; });
        }

        public void Close()
        {
            stop = true;
            ev.Set();
        }
    }

    // PDF 미리보기: 모든 쪽을 세로로 이어서, 보이는 쪽만 그때그때 그림
    class PdfView : Panel
    {
        static readonly int[] Zooms = { 40, 50, 67, 75, 90, 100, 110, 125, 150, 175, 200, 250, 300, 400 };
        const int MaxCache = 14, MaxRenderW = 3000, MaxRenderH = 6000;

        PdfSession session;
        SizeF[] sizes;
        int count;
        int zoom = 100;              // 100 = 폭에 맞춤
        int[] tops = new int[0], ws = new int[0], hs = new int[0];
        int widest, contentW;
        bool inLayout;
        string status = "";
        readonly Dictionary<int, Bitmap> cache = new Dictionary<int, Bitmap>();
        readonly Dictionary<int, int> cacheW = new Dictionary<int, int>();
        readonly Dictionary<int, string> errors = new Dictionary<int, string>();
        Action<int> onLoaded;
        Action<string> onFailed;
        Point dragFrom; Point dragScroll; bool dragging;
        int lastPage = -1;

        public event EventHandler UseHandlerRequested;
        public event EventHandler PageChanged;
        public int PageCount { get { return count; } }
        public int Zoom { get { return zoom; } }

        public PdfView()
        {
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer
                | ControlStyles.ResizeRedraw | ControlStyles.Selectable, true);
            AutoScroll = true;
            BackColor = Color.FromArgb(226, 229, 234);
            TabStop = true;
            ContextMenuStrip m = Ui.NewMenu();
            ToolStripMenuItem fit = new ToolStripMenuItem("폭에 맞추기", null, delegate { SetZoom(100); });
            ToolStripMenuItem zin = new ToolStripMenuItem("확대 (Ctrl+휠 위로)", null, delegate { StepZoom(1); });
            ToolStripMenuItem zout = new ToolStripMenuItem("축소 (Ctrl+휠 아래로)", null, delegate { StepZoom(-1); });
            ToolStripMenuItem first = new ToolStripMenuItem("첫 쪽으로 (Home)", null, delegate { GoPage(0); });
            ToolStripMenuItem last = new ToolStripMenuItem("마지막 쪽으로 (End)", null, delegate { GoPage(count - 1); });
            ToolStripMenuItem handler = new ToolStripMenuItem("윈도우 미리보기 처리기로 보기", null, delegate { if (UseHandlerRequested != null) UseHandlerRequested(this, EventArgs.Empty); });
            m.Opening += delegate
            {
                fit.Checked = zoom == 100;
                fit.Enabled = zin.Enabled = zout.Enabled = first.Enabled = last.Enabled = count > 0;
            };
            m.Items.AddRange(new ToolStripItem[] { fit, zin, zout, new ToolStripSeparator(), first, last, new ToolStripSeparator(), handler });
            ContextMenuStrip = m;
        }

        // ---------- 열기·닫기 ----------
        public void Open(Func<IPdfRenderer> open, Action<int> loaded, Action<string> failed)
        {
            Clear();
            onLoaded = loaded; onFailed = failed;
            status = "PDF 여는 중...";
            PdfSession s = new PdfSession(this, open);
            s.Loaded = OnLoaded;
            s.Failed = OnFailed;
            s.Rendered = OnRendered;
            session = s;
            Invalidate();
            if (!IsHandleCreated) CreateHandle();
            s.Start();
        }

        public void Clear()
        {
            if (session != null) session.Close();
            session = null;
            onLoaded = null; onFailed = null;
            count = 0; sizes = null;
            tops = ws = hs = new int[0];
            foreach (Bitmap b in cache.Values) if (b != null) b.Dispose();
            cache.Clear(); cacheW.Clear(); errors.Clear();
            zoom = 100; lastPage = -1; status = "";
            inLayout = true;
            try { AutoScrollMinSize = Size.Empty; AutoScrollPosition = Point.Empty; }
            finally { inLayout = false; }
            Invalidate();
        }

        void OnLoaded(PdfSession s, SizeF[] sz)
        {
            if (s != session) return;
            sizes = sz;
            count = sz.Length;
            status = "";
            Relayout(false);
            if (onLoaded != null) onLoaded(count);
            FirePage();
        }

        void OnFailed(PdfSession s, string msg)
        {
            if (s != session) return;
            status = "PDF를 열지 못했습니다.\n" + msg;
            Invalidate();
            Action<string> f = onFailed;
            if (f != null) f(msg);
        }

        void OnRendered(PdfSession s, int page, int width, Bitmap b, string err)
        {
            if (s != session || page >= count) { if (b != null) b.Dispose(); return; }
            if (b == null) { errors[page] = err ?? "알 수 없는 오류"; Invalidate(); return; }
            errors.Remove(page);
            Bitmap old;
            if (cache.TryGetValue(page, out old) && old != null) old.Dispose();
            cache[page] = b;
            cacheW[page] = width;
            Invalidate();
            Evict();
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing) Clear();
            base.Dispose(disposing);
        }

        // ---------- 배치 ----------
        int Margin2 { get { return Ui.S(10); } }
        int Gap { get { return Ui.S(10); } }

        void Relayout(bool keepAnchor)
        {
            if (inLayout) return;
            inLayout = true;
            try
            {
                if (count == 0) { AutoScrollMinSize = Size.Empty; Invalidate(); return; }
                int ap = -1; float af = 0;
                int sy = -AutoScrollPosition.Y;
                if (keepAnchor && tops.Length == count)
                {
                    ap = PageAt(sy);
                    af = (sy - tops[ap]) / (float)Math.Max(1, hs[ap] + Gap);
                }
                // 대부분의 쪽(가운데 값) 폭을 창 폭에 맞추고, 그보다 넓은 쪽(가로 도면 등)만 창 폭으로 줄임
                float[] wsort = new float[count];
                for (int i = 0; i < count; i++) wsort[i] = Math.Max(1f, sizes[i].Width);
                Array.Sort(wsort);
                float typical = wsort[count / 2];
                int m = Margin2;
                int avail = Math.Max(Ui.S(60), Width - SystemInformation.VerticalScrollBarWidth - 2 * m - 2);
                widest = Math.Max(Ui.S(30), (int)(avail * zoom / 100f));
                float scale = widest / typical;
                tops = new int[count]; ws = new int[count]; hs = new int[count];
                int y = m;
                for (int i = 0; i < count; i++)
                {
                    float sc = Math.Min(scale, widest / Math.Max(1f, sizes[i].Width));
                    ws[i] = Math.Max(10, (int)Math.Round(sizes[i].Width * sc));
                    hs[i] = Math.Max(10, (int)Math.Round(sizes[i].Height * sc));
                    tops[i] = y;
                    y += hs[i] + Gap;
                }
                int contentH = y - Gap + m;
                contentW = widest + 2 * m;
                AutoScrollMinSize = new Size(contentW > Width - SystemInformation.VerticalScrollBarWidth ? contentW : 0, contentH);
                if (ap >= 0)
                {
                    int ny = tops[ap] + (int)(af * (hs[ap] + Gap));
                    AutoScrollPosition = new Point(-AutoScrollPosition.X, ny);
                }
            }
            finally { inLayout = false; }
            Invalidate();
        }

        protected override void OnResize(EventArgs e)
        {
            base.OnResize(e);
            if (count > 0) Relayout(true);
        }

        protected override void OnScroll(ScrollEventArgs se)
        {
            base.OnScroll(se);
            Invalidate();
            FirePage();
        }

        // y(내용 기준)에 있는 쪽
        int PageAt(int y)
        {
            if (count == 0) return 0;
            int lo = 0, hi = count - 1;
            while (lo < hi)
            {
                int mid = (lo + hi + 1) / 2;
                if (tops[mid] <= y) lo = mid; else hi = mid - 1;
            }
            return lo;
        }

        // 지금 화면 가운데 있는 쪽 (0부터)
        public int CurrentPage
        {
            get
            {
                if (count == 0) return 0;
                int sy = -AutoScrollPosition.Y;
                if (sy + ClientSize.Height >= AutoScrollMinSize.Height - 2 && AutoScrollMinSize.Height > ClientSize.Height) return count - 1;
                return PageAt(sy + ClientSize.Height / 3);
            }
        }

        void FirePage()
        {
            int p = CurrentPage;
            if (p != lastPage) { lastPage = p; if (PageChanged != null) PageChanged(this, EventArgs.Empty); }
        }

        public void GoPage(int p)
        {
            if (count == 0) return;
            p = Math.Max(0, Math.Min(count - 1, p));
            AutoScrollPosition = new Point(-AutoScrollPosition.X, Math.Max(0, tops[p] - Margin2));
            Invalidate();
            FirePage();
        }

        public void SetZoom(int z)
        {
            z = Math.Max(Zooms[0], Math.Min(Zooms[Zooms.Length - 1], z));
            if (z == zoom) return;
            zoom = z;
            Relayout(true);
            FirePage();
        }

        public void StepZoom(int dir)
        {
            int i = 0;
            while (i < Zooms.Length && Zooms[i] < zoom) i++;
            if (dir > 0) i = (i < Zooms.Length && Zooms[i] == zoom) ? i + 1 : i;
            else i = i - 1;
            SetZoom(Zooms[Math.Max(0, Math.Min(Zooms.Length - 1, i))]);
        }

        // ---------- 그리기 ----------
        int RenderWidth(int i)
        {
            int w = Math.Min(ws[i], MaxRenderW);
            if (hs[i] > 0 && (long)w * hs[i] / Math.Max(1, ws[i]) > MaxRenderH) w = (int)((long)MaxRenderH * ws[i] / hs[i]);
            return Math.Max(16, w);
        }

        Rectangle PageRect(int i)
        {
            int sx = -AutoScrollPosition.X, sy = -AutoScrollPosition.Y;
            int cw = ClientSize.Width;
            int x = contentW <= cw ? (cw - ws[i]) / 2 : Margin2 + (widest - ws[i]) / 2 - sx;
            return new Rectangle(x, tops[i] - sy, ws[i], hs[i]);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.Clear(BackColor);
            if (count == 0)
            {
                TextRenderer.DrawText(g, status, Ui.Font, ClientRectangle, Ui.SubText,
                    TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.WordBreak);
                return;
            }
            int sy = -AutoScrollPosition.Y;
            int first = PageAt(sy), last = PageAt(sy + ClientSize.Height);
            using (SolidBrush shadow = new SolidBrush(Color.FromArgb(40, 0, 0, 0)))
            using (Pen border = new Pen(Color.FromArgb(196, 200, 208)))
            {
                for (int i = first; i <= last; i++)
                {
                    Rectangle r = PageRect(i);
                    g.FillRectangle(shadow, r.X + 2, r.Y + 2, r.Width, r.Height);
                    Bitmap b;
                    if (cache.TryGetValue(i, out b) && b != null)
                    {
                        if (b.Width == r.Width && b.Height == r.Height) g.DrawImageUnscaled(b, r.X, r.Y);
                        else
                        {
                            g.InterpolationMode = InterpolationMode.HighQualityBilinear;
                            g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                            g.DrawImage(b, r);
                        }
                    }
                    else
                    {
                        g.FillRectangle(Brushes.White, r);
                        string err;
                        string t = errors.TryGetValue(i, out err) ? (i + 1) + "쪽을 그리지 못했습니다.\n" + err : (i + 1) + "쪽";
                        TextRenderer.DrawText(g, t, Ui.Font, r, Color.FromArgb(150, 154, 162),
                            TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.WordBreak);
                    }
                    g.DrawRectangle(border, r.X - 1, r.Y - 1, r.Width + 1, r.Height + 1);
                }
            }
            DrawBadge(g);
            RequestVisible(first, last);
        }

        void DrawBadge(Graphics g)
        {
            string t = (CurrentPage + 1) + " / " + count + "쪽" + (zoom != 100 ? "  ·  " + zoom + "%" : "");
            Size ts = TextRenderer.MeasureText(t, Ui.SmallFont);
            Rectangle r = new Rectangle(ClientSize.Width - ts.Width - Ui.S(22), ClientSize.Height - ts.Height - Ui.S(16), ts.Width + Ui.S(14), ts.Height + Ui.S(6));
            g.SmoothingMode = SmoothingMode.AntiAlias;
            using (GraphicsPath p = Ui.RoundRect(r, Ui.S(6)))
            using (SolidBrush b = new SolidBrush(Color.FromArgb(190, 40, 44, 52)))
                g.FillPath(b, p);
            g.SmoothingMode = SmoothingMode.Default;
            TextRenderer.DrawText(g, t, Ui.SmallFont, r, Color.White, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding);
        }

        // 보이는 쪽부터, 그다음 앞뒤 한 쪽씩 미리
        void RequestVisible(int first, int last)
        {
            if (session == null || count == 0) return;
            List<KeyValuePair<int, int>> l = new List<KeyValuePair<int, int>>();
            List<int> order = new List<int>();
            int mid = (first + last) / 2;
            for (int d = 0; mid - d >= first || mid + d <= last; d++)
            {
                if (mid + d <= last) order.Add(mid + d);
                if (d > 0 && mid - d >= first) order.Add(mid - d);
            }
            if (last + 1 < count) order.Add(last + 1);
            if (first - 1 >= 0) order.Add(first - 1);
            foreach (int i in order)
            {
                int w = RenderWidth(i), have;
                if (cacheW.TryGetValue(i, out have) && have == w && cache.ContainsKey(i)) continue;
                l.Add(new KeyValuePair<int, int>(i, w));
            }
            session.Want(l);
        }

        // 그려 둔 쪽이 많으면 지금 쪽에서 먼 것부터 버림
        void Evict()
        {
            if (cache.Count <= MaxCache) return;
            int cur = CurrentPage;
            List<int> keys = new List<int>(cache.Keys);
            keys.Sort(delegate (int a, int b) { return Math.Abs(b - cur).CompareTo(Math.Abs(a - cur)); });
            for (int k = 0; k < keys.Count && cache.Count > MaxCache; k++)
            {
                int i = keys[k];
                if (Math.Abs(i - cur) <= 3) break;
                Bitmap b = cache[i];
                if (b != null) b.Dispose();
                cache.Remove(i); cacheW.Remove(i);
                if (session != null) session.Forget(i);
            }
        }

        // ---------- 마우스·키보드 ----------
        void ScrollTo(int y)
        {
            int max = Math.Max(0, AutoScrollMinSize.Height - ClientSize.Height);
            AutoScrollPosition = new Point(-AutoScrollPosition.X, Math.Max(0, Math.Min(max, y)));
            Invalidate();
            FirePage();
        }

        protected override void OnMouseWheel(MouseEventArgs e)
        {
            if ((ModifierKeys & Keys.Control) != 0)
            {
                StepZoom(e.Delta > 0 ? 1 : -1);
                return;
            }
            if (count == 0) return;
            ScrollTo(-AutoScrollPosition.Y - e.Delta * Ui.S(150) / 120);
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            Focus();
            if (e.Button == MouseButtons.Left && count > 0)
            {
                dragging = true;
                dragFrom = e.Location;
                dragScroll = new Point(-AutoScrollPosition.X, -AutoScrollPosition.Y);
                Cursor = Cursors.Hand;
            }
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            if (!dragging) return;
            AutoScrollPosition = new Point(dragScroll.X - (e.X - dragFrom.X), dragScroll.Y - (e.Y - dragFrom.Y));
            Invalidate();
            FirePage();
        }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            base.OnMouseUp(e);
            if (dragging) { dragging = false; Cursor = Cursors.Default; }
        }

        protected override void OnMouseDoubleClick(MouseEventArgs e)
        {
            base.OnMouseDoubleClick(e);
            if (e.Button == MouseButtons.Left) SetZoom(zoom == 100 ? 150 : 100);
        }

        protected override bool IsInputKey(Keys k)
        {
            Keys c = k & Keys.KeyCode;
            if (c == Keys.Up || c == Keys.Down || c == Keys.PageUp || c == Keys.PageDown || c == Keys.Home || c == Keys.End) return true;
            return base.IsInputKey(k);
        }

        protected override void OnKeyDown(KeyEventArgs e)
        {
            base.OnKeyDown(e);
            if (count == 0) return;
            int y = -AutoScrollPosition.Y, page = Math.Max(Ui.S(40), ClientSize.Height - Ui.S(40));
            switch (e.KeyCode)
            {
                case Keys.Down: ScrollTo(y + Ui.S(60)); break;
                case Keys.Up: ScrollTo(y - Ui.S(60)); break;
                case Keys.PageDown: case Keys.Space: ScrollTo(y + page); break;
                case Keys.PageUp: ScrollTo(y - page); break;
                case Keys.Home: GoPage(0); break;
                case Keys.End: GoPage(count - 1); break;
                case Keys.Add: case Keys.Oemplus: if (e.Control) StepZoom(1); break;
                case Keys.Subtract: case Keys.OemMinus: if (e.Control) StepZoom(-1); break;
                case Keys.D0: case Keys.NumPad0: if (e.Control) SetZoom(100); break;
                default: return;
            }
            e.Handled = true;
        }
    }
}
