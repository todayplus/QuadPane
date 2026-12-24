using System;
using System.Collections.Generic;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows.Forms;
using Microsoft.Win32;
using ComTypes = System.Runtime.InteropServices.ComTypes;

namespace QuadPane
{
    // 윈도우 탐색기의 미리 보기 창과 같은 '미리보기 처리기'(워드·엑셀·한글·PDF 등)를 띄우는 컨트롤
    class PreviewHandlerHost : Control
    {
        object obj;
        IPreviewHandler handler;
        ComTypes.IStream stream;
        object shellItem;

        static readonly Dictionary<string, string> cache = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        public PreviewHandlerHost()
        {
            BackColor = Color.White;
            SetStyle(ControlStyles.Selectable, true);
        }

        public bool Loaded { get { return handler != null; } }

        // 확장자에 등록된 미리보기 처리기 CLSID (없으면 null)
        public static Guid? FindHandler(string ext)
        {
            if (!Native.IsWindows || string.IsNullOrEmpty(ext)) return null;
            string s;
            if (!cache.TryGetValue(ext, out s))
            {
                s = null;
                try
                {
                    StringBuilder sb = new StringBuilder(128);
                    uint n = 128;
                    if (Native.AssocQueryString(0, Native.ASSOCSTR_SHELLEXTENSION, ext, Native.IID_IPreviewHandler_String, sb, ref n) == 0)
                        s = sb.ToString();
                }
                catch { }
                if (string.IsNullOrEmpty(s)) s = FromRegistry(ext);
                cache[ext] = s;
            }
            Guid g;
            if (!string.IsNullOrEmpty(s) && Guid.TryParse(s, out g)) return g;
            return null;
        }

        public static void ClearCache() { cache.Clear(); }

        // 앞 몇 쪽만 보여주는 처리기인가 (PowerToys PDF 처리기는 앞 10쪽만 그림)
        public static bool IsPageLimited(Guid g)
        {
            if (!Native.IsWindows) return false;
            string id = g.ToString("B").ToUpperInvariant();
            foreach (string root in new string[] { @"CLSID\", @"WOW6432Node\CLSID\" })
            {
                try
                {
                    using (RegistryKey k = Registry.ClassesRoot.OpenSubKey(root + id))
                    {
                        if (k == null) continue;
                        string name = k.GetValue("") as string ?? "";
                        string dll = "";
                        using (RegistryKey s = k.OpenSubKey("InprocServer32"))
                            if (s != null) dll = (s.GetValue("") as string ?? "") + " " + (s.GetValue("CodeBase") as string ?? "") + " " + (s.GetValue("Assembly") as string ?? "");
                        if ((name + " " + dll).IndexOf("PowerToys", StringComparison.OrdinalIgnoreCase) >= 0) return true;
                    }
                }
                catch { }
            }
            return false;
        }

        // 미리보기 정보 창용: 처리기 이름·파일·실행 방식
        public static string Describe(Guid g)
        {
            string id = g.ToString("B").ToUpperInvariant();
            StringBuilder sb = new StringBuilder();
            sb.Append("  ").Append(id).Append('\n');
            foreach (string root in new string[] { @"CLSID\", @"WOW6432Node\CLSID\" })
            {
                try
                {
                    using (RegistryKey k = Registry.ClassesRoot.OpenSubKey(root + id))
                    {
                        if (k == null) continue;
                        string name = k.GetValue("") as string;
                        if (!string.IsNullOrEmpty(name)) sb.Append("  이름: ").Append(name).Append('\n');
                        using (RegistryKey s = k.OpenSubKey("InprocServer32"))
                        {
                            string dll = s == null ? null : s.GetValue("") as string;
                            if (!string.IsNullOrEmpty(dll)) sb.Append("  파일: ").Append(dll).Append(root.StartsWith("WOW") ? " (32비트)" : "").Append('\n');
                        }
                        string app = k.GetValue("AppID") as string;
                        if (!string.IsNullOrEmpty(app)) sb.Append("  실행: ").Append(app.ToUpperInvariant() == "{6D2B5079-2F0B-48DD-AB7F-97CEC514D30B}" ? "별도 프로세스(prevhost, 64비트)" : app.ToUpperInvariant() == "{534A1E02-D58F-44F0-B58B-36CBED287C7C}" ? "별도 프로세스(prevhost, 32비트)" : app).Append('\n');
                    }
                }
                catch { }
            }
            return sb.ToString();
        }

        static string FromRegistry(string ext)
        {
            string sub = "ShellEx\\" + Native.IID_IPreviewHandler_String;
            List<string> keys = new List<string>();
            keys.Add(ext + "\\" + sub);
            string perceived = null;
            try
            {
                using (RegistryKey k = Registry.ClassesRoot.OpenSubKey(ext))
                {
                    if (k != null)
                    {
                        string prog = k.GetValue("") as string;
                        if (!string.IsNullOrEmpty(prog)) keys.Add(prog + "\\" + sub);
                        perceived = k.GetValue("PerceivedType") as string;
                    }
                }
            }
            catch { }
            keys.Add("SystemFileAssociations\\" + ext + "\\" + sub);
            if (!string.IsNullOrEmpty(perceived)) keys.Add("SystemFileAssociations\\" + perceived + "\\" + sub);
            foreach (string key in keys)
            {
                try
                {
                    using (RegistryKey k = Registry.ClassesRoot.OpenSubKey(key))
                    {
                        string v = k == null ? null : k.GetValue("") as string;
                        if (!string.IsNullOrEmpty(v)) return v;
                    }
                }
                catch { }
            }
            return null;
        }

        // 탐색기처럼 별도 프로세스(prevhost.exe)에서 먼저 시도 → 처리기가 멈춰도 이 앱은 안전
        static object Create(Guid clsid, out string err)
        {
            uint[] ctx = { Native.CLSCTX_LOCAL_SERVER, Native.CLSCTX_INPROC_SERVER, Native.CLSCTX_LOCAL_SERVER | Native.CLSCTX_ACTIVATE_32_BIT_SERVER };
            int last = 0;
            foreach (uint c in ctx)
            {
                try
                {
                    Guid iid = Native.IID_IUnknown;
                    IntPtr p;
                    int hr = Native.CoCreateInstance(ref clsid, IntPtr.Zero, c, ref iid, out p);
                    if (hr == 0 && p != IntPtr.Zero)
                    {
                        object o = Marshal.GetObjectForIUnknown(p);
                        Marshal.Release(p);
                        err = null;
                        return o;
                    }
                    last = hr;
                }
                catch (Exception ex) { last = Marshal.GetHRForException(ex); }
            }
            err = "0x" + last.ToString("X8");
            return null;
        }

        // 성공하면 null, 실패하면 오류 설명
        public string Open(string path, Guid clsid)
        {
            Unload();
            string err;
            object o = Create(clsid, out err);
            if (o == null) return "미리보기 처리기를 시작하지 못했습니다 (" + err + ")";
            obj = o;
            try
            {
                bool inited = false;
                IInitializeWithStream iws = o as IInitializeWithStream;
                if (iws != null)
                {
                    ComTypes.IStream s;
                    if (Native.SHCreateStreamOnFileEx(path, Native.STGM_READ | Native.STGM_SHARE_DENY_NONE, 0, false, IntPtr.Zero, out s) == 0 && s != null)
                    {
                        try { iws.Initialize(s, Native.STGM_READ); stream = s; inited = true; }
                        catch { try { Marshal.ReleaseComObject(s); } catch { } }
                    }
                }
                if (!inited)
                {
                    IInitializeWithItem iwi = o as IInitializeWithItem;
                    if (iwi != null)
                    {
                        Guid iid = Native.IID_IShellItem;
                        IntPtr p;
                        if (Native.SHCreateItemFromParsingName(path, IntPtr.Zero, ref iid, out p) == 0 && p != IntPtr.Zero)
                        {
                            object item = Marshal.GetObjectForIUnknown(p);
                            Marshal.Release(p);
                            try { iwi.Initialize((IShellItem)item, Native.STGM_READ); shellItem = item; inited = true; }
                            catch { try { Marshal.ReleaseComObject(item); } catch { } }
                        }
                    }
                }
                if (!inited)
                {
                    IInitializeWithFile iwf = o as IInitializeWithFile;
                    if (iwf != null) { iwf.Initialize(path, Native.STGM_READ); inited = true; }
                }
                if (!inited) { Unload(); return "이 미리보기 처리기는 파일을 받을 수 없습니다"; }

                handler = (IPreviewHandler)o;
                Native.RECT r = new Native.RECT(ClientRectangle);
                handler.SetWindow(Handle, ref r);
                IPreviewHandlerVisuals vis = o as IPreviewHandlerVisuals;
                if (vis != null)
                {
                    try { vis.SetBackgroundColor(0x00FFFFFF); vis.SetTextColor(0x00000000); } catch { }
                }
                handler.SetRect(ref r);
                handler.DoPreview();
                return null;
            }
            catch (Exception ex)
            {
                Unload();
                return "미리보기 처리기 오류 (0x" + Marshal.GetHRForException(ex).ToString("X8") + ")";
            }
        }

        public void Unload()
        {
            IPreviewHandler h = handler;
            handler = null;
            if (h != null) { try { h.Unload(); } catch { } }
            if (obj != null) { try { Marshal.FinalReleaseComObject(obj); } catch { } obj = null; }
            if (stream != null) { try { Marshal.FinalReleaseComObject(stream); } catch { } stream = null; }
            if (shellItem != null) { try { Marshal.FinalReleaseComObject(shellItem); } catch { } shellItem = null; }
            Invalidate();
        }

        public bool FocusInside()
        {
            if (!Native.IsWindows || !IsHandleCreated) return false;
            IntPtr f = Native.GetFocus();
            return f != IntPtr.Zero && (f == Handle || Native.IsChild(Handle, f));
        }

        protected override void OnResize(EventArgs e)
        {
            base.OnResize(e);
            if (handler != null)
            {
                try { Native.RECT r = new Native.RECT(ClientRectangle); handler.SetRect(ref r); } catch { }
            }
        }

        protected override void Dispose(bool disposing)
        {
            Unload();
            base.Dispose(disposing);
        }
    }
}
