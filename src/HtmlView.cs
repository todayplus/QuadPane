using System;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Windows.Forms;
using Microsoft.Win32;

namespace QuadPane
{
    // 직접 그린 문서(HTML)를 보여주는 창 — 윈도우에 들어 있는 IE 엔진, 스크립트·ActiveX는 끔
    class HtmlView : WebBrowser
    {
        double contentWidth;
        double userZoom = 1;
        string current;
        readonly Timer zoomTimer;
        public event EventHandler Loaded;

        // DLCTL_DLIMAGES | NO_SCRIPTS | NO_JAVA | NO_RUNACTIVEXCTLS | NO_DLACTIVEXCTLS | NO_FRAMEDOWNLOAD | NO_BEHAVIORS | NO_CLIENTPULL | SILENT
        const int DlControl = 0x10 | 0x80 | 0x100 | 0x200 | 0x400 | 0x1000 | 0x8000 | 0x20000000 | 0x40000000;

        static bool featureSet;

        // 이 프로그램 안의 IE를 IE11 표준 모드로 (HKCU, 관리자 권한 필요 없음)
        public static void SetFeatures()
        {
            if (featureSet || !Native.IsWindows) return;
            featureSet = true;
            try
            {
                string exe = System.IO.Path.GetFileName(Application.ExecutablePath);
                using (RegistryKey k = Registry.CurrentUser.CreateSubKey(@"Software\Microsoft\Internet Explorer\Main\FeatureControl\FEATURE_BROWSER_EMULATION"))
                    if (k != null) k.SetValue(exe, 11001, RegistryValueKind.DWord);
                // 고해상도 화면에서 글자가 작아지지 않게 (CSS 픽셀을 화면 배율에 맞춤)
                using (RegistryKey k = Registry.CurrentUser.CreateSubKey(@"Software\Microsoft\Internet Explorer\Main\FeatureControl\FEATURE_96DPI_PIXEL"))
                    if (k != null) k.SetValue(exe, 1, RegistryValueKind.DWord);
            }
            catch { }
        }

        public HtmlView()
        {
            SetFeatures();
            ScriptErrorsSuppressed = true;
            IsWebBrowserContextMenuEnabled = false;
            WebBrowserShortcutsEnabled = false;
            AllowWebBrowserDrop = false;
            zoomTimer = new Timer();
            zoomTimer.Interval = 120;
            zoomTimer.Tick += delegate { zoomTimer.Stop(); ApplyZoom(); };
            Navigating += delegate (object s, WebBrowserNavigatingEventArgs e)
            {
                // 우리 파일과 빈 페이지만 (문서 안 링크로 다른 곳에 가지 않음)
                string u = e.Url == null ? "" : e.Url.ToString();
                if (u == "about:blank" || (current != null && e.Url.IsFile && string.Equals(e.Url.LocalPath, current, StringComparison.OrdinalIgnoreCase))) return;
                e.Cancel = true;
            };
            NewWindow += delegate (object s, System.ComponentModel.CancelEventArgs e) { e.Cancel = true; };
            DocumentCompleted += delegate
            {
                ApplyZoom();
                if (Loaded != null && current != null) Loaded(this, EventArgs.Empty);
            };
            PreviewKeyDown += OnKeys;

            ContextMenuStrip cm = new ContextMenuStrip();
            cm.Items.Add("복사", null, delegate { Exec("Copy"); });
            cm.Items.Add("모두 선택", null, delegate { Exec("SelectAll"); });
            cm.Items.Add(new ToolStripSeparator());
            cm.Items.Add("창 너비에 맞춤", null, delegate { userZoom = 1; ApplyZoom(); });
            cm.Items.Add("크게 (Ctrl++)", null, delegate { ZoomBy(1.2); });
            cm.Items.Add("작게 (Ctrl+-)", null, delegate { ZoomBy(1 / 1.2); });
            ContextMenuStrip = cm;
        }

        protected override WebBrowserSiteBase CreateWebBrowserSiteBase() { return new Site(this); }

        // IE가 물어보는 '다운로드 제어' 값을 돌려줘 스크립트·ActiveX를 끔
        [ComVisible(true)]
        protected class Site : WebBrowserSite
        {
            public Site(WebBrowser host) : base(host) { }

            [DispId(-5512)]
            public virtual int IDispatch_Invoke_Handler() { return DlControl; }
        }

        public void ShowDoc(DocView v)
        {
            contentWidth = v.ContentWidth;
            userZoom = 1;
            current = v.HtmlPath;
            try { Navigate(new Uri(v.HtmlPath)); }
            catch (Exception ex) { Program.Log(ex); }
        }

        public void Clear()
        {
            if (current == null) return;
            current = null;
            try { Navigate("about:blank"); } catch { }
        }

        public bool HasDoc { get { return current != null; } }

        void Exec(string cmd)
        {
            try { if (Document != null) Document.ExecCommand(cmd, false, null); } catch { }
        }

        void ZoomBy(double k)
        {
            userZoom = Math.Max(0.25, Math.Min(4, userZoom * k));
            ApplyZoom();
        }

        void OnKeys(object sender, PreviewKeyDownEventArgs e)
        {
            if (!e.Control) return;
            if (e.KeyCode == Keys.C) Exec("Copy");
            else if (e.KeyCode == Keys.A) Exec("SelectAll");
            else if (e.KeyCode == Keys.Oemplus || e.KeyCode == Keys.Add) ZoomBy(1.2);
            else if (e.KeyCode == Keys.OemMinus || e.KeyCode == Keys.Subtract) ZoomBy(1 / 1.2);
            else if (e.KeyCode == Keys.D0 || e.KeyCode == Keys.NumPad0) { userZoom = 1; ApplyZoom(); }
        }

        protected override void OnResize(EventArgs e)
        {
            base.OnResize(e);
            zoomTimer.Stop();
            zoomTimer.Start();
        }

        // 쪽·슬라이드 너비를 창 너비에 맞춤 (#doc 요소에 zoom)
        void ApplyZoom()
        {
            try
            {
                HtmlDocument d = Document;
                if (d == null || current == null) return;
                HtmlElement doc = d.GetElementById("doc");
                if (doc == null) return;
                double z = userZoom;
                if (contentWidth > 0)
                {
                    double cw = 0;
                    HtmlElement root = d.Body != null ? d.Body.Parent : null;
                    if (root != null) cw = root.ClientRectangle.Width;
                    if (cw <= 0) cw = ClientSize.Width / Math.Max(1, Ui.Scale);
                    z = Math.Max(0.1, Math.Min(3, (cw - 4) / contentWidth)) * userZoom;
                }
                doc.Style = "zoom:" + z.ToString("0.###", System.Globalization.CultureInfo.InvariantCulture);
            }
            catch { }
        }

        public bool FocusInside()
        {
            if (!Native.IsWindows || !IsHandleCreated) return false;
            IntPtr f = Native.GetFocus();
            return f != IntPtr.Zero && (f == Handle || Native.IsChild(Handle, f));
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing) zoomTimer.Dispose();
            base.Dispose(disposing);
        }
    }
}
