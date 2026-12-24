using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows.Forms;
using Microsoft.Win32;

namespace QuadPane
{
    // 윈도우 탐색기와 같은 마우스 오른쪽 메뉴 (반디집·한컴·백신 등 등록된 메뉴 포함)
    static class ShellMenu
    {
        public class Extra
        {
            public string Text; public int Id; public bool Enabled = true; public bool Separator, Checked;
            public Color Swatch = Color.Empty;   // 색 견본 (폴더 색 메뉴)
            public List<Extra> Children;
            public Extra(string text, int id) { Text = text; Id = id; }
            public static Extra Sep() { Extra e = new Extra(null, 0); e.Separator = true; return e; }
        }

        const int FirstCmd = 1, LastCmd = 0x7FFF, ExtraBase = 0x8000;

        class MenuHook : NativeWindow
        {
            public IContextMenu2 Cm2; public IContextMenu3 Cm3;
            protected override void WndProc(ref Message m)
            {
                try
                {
                    if (m.Msg == Native.WM_INITMENUPOPUP || m.Msg == Native.WM_DRAWITEM || m.Msg == Native.WM_MEASUREITEM || m.Msg == Native.WM_MENUCHAR)
                    {
                        if (Cm3 != null)
                        {
                            IntPtr res = Marshal.AllocHGlobal(IntPtr.Size);
                            try
                            {
                                Marshal.WriteIntPtr(res, IntPtr.Zero);
                                if (Cm3.HandleMenuMsg2((uint)m.Msg, m.WParam, m.LParam, res) == 0)
                                {
                                    m.Result = Marshal.ReadIntPtr(res);
                                    if (m.Msg == Native.WM_DRAWITEM || m.Msg == Native.WM_MEASUREITEM) m.Result = (IntPtr)1;
                                    return;
                                }
                            }
                            finally { Marshal.FreeHGlobal(res); }
                        }
                        else if (Cm2 != null && m.Msg != Native.WM_MENUCHAR)
                        {
                            if (Cm2.HandleMenuMsg((uint)m.Msg, m.WParam, m.LParam) == 0)
                            {
                                m.Result = (m.Msg == Native.WM_INITMENUPOPUP) ? IntPtr.Zero : (IntPtr)1;
                                return;
                            }
                        }
                    }
                }
                catch { }
                base.WndProc(ref m);
            }
        }

        static void AddExtras(IntPtr hMenu, List<Extra> extras, ref uint pos, List<IntPtr> subMenus, List<IntPtr> bitmaps)
        {
            foreach (Extra e in extras)
            {
                if (e.Separator) { Native.InsertMenu(hMenu, pos++, Native.MF_BYPOSITION | Native.MF_SEPARATOR, IntPtr.Zero, null); continue; }
                uint f = Native.MF_BYPOSITION | Native.MF_STRING | (e.Enabled ? 0 : Native.MF_GRAYED);
                if (e.Children != null && e.Children.Count > 0)
                {
                    IntPtr sub = Native.CreatePopupMenu();
                    subMenus.Add(sub);
                    foreach (Extra c in e.Children)
                    {
                        if (c.Separator) { Native.AppendMenu(sub, Native.MF_SEPARATOR, IntPtr.Zero, null); continue; }
                        uint id = (uint)(ExtraBase + c.Id);
                        Native.AppendMenu(sub, Native.MF_STRING | (c.Enabled ? 0 : Native.MF_GRAYED) | (c.Checked ? Native.MF_CHECKED : 0), (IntPtr)id, c.Text);
                        if (!c.Swatch.IsEmpty) SetSwatch(sub, id, c.Swatch, bitmaps);
                    }
                    Native.InsertMenu(hMenu, pos++, f | Native.MF_POPUP, sub, e.Text);
                }
                else
                {
                    Native.InsertMenu(hMenu, pos++, f | (e.Checked ? Native.MF_CHECKED : 0), (IntPtr)(ExtraBase + e.Id), e.Text);
                }
            }
        }

        static void SetSwatch(IntPtr menu, uint id, Color c, List<IntPtr> bitmaps)
        {
            try
            {
                IntPtr hb = FolderColors.SwatchHbitmap(c, Math.Max(12, Ui.S(14)));
                if (hb == IntPtr.Zero) return;
                bitmaps.Add(hb);
                Native.MENUITEMINFO mi = new Native.MENUITEMINFO();
                mi.cbSize = (uint)Marshal.SizeOf(typeof(Native.MENUITEMINFO));
                mi.fMask = Native.MIIM_BITMAP;
                mi.hbmpItem = hb;
                Native.SetMenuItemInfo(menu, id, false, ref mi);
            }
            catch { }
        }

        // 반환값: 고른 추가 메뉴 번호, 셸 메뉴를 실행했거나 취소하면 0
        public static int Show(Control owner, string[] paths, Point screen, List<Extra> extras, bool extended, Action rename)
        {
            UiWatch.Doing("오른쪽 메뉴: " + (paths != null && paths.Length > 0 ? paths[0] + (paths.Length > 1 ? " 외 " + (paths.Length - 1) + "개" : "") : ""));
            if (!Native.IsWindows || paths == null || paths.Length == 0) return 0;
            Form form = owner.FindForm();
            IntPtr hwnd = form != null ? form.Handle : owner.Handle;
            List<IntPtr> abs = new List<IntPtr>();
            List<IntPtr> subMenus = new List<IntPtr>();
            List<IntPtr> bitmaps = new List<IntPtr>();
            IShellFolder parent = null;
            IContextMenu cm = null;
            IntPtr hMenu = IntPtr.Zero;
            MenuHook hook = null;
            try
            {
                IntPtr[] rel = new IntPtr[paths.Length];
                IntPtr parentPtr = IntPtr.Zero;
                for (int i = 0; i < paths.Length; i++)
                {
                    IntPtr pidl; uint attr;
                    if (Native.SHParseDisplayName(paths[i], IntPtr.Zero, out pidl, 0, out attr) != 0 || pidl == IntPtr.Zero) return 0;
                    abs.Add(pidl);
                    Guid iid = Native.IID_IShellFolder;
                    IntPtr ppv, last;
                    if (Native.SHBindToParent(pidl, ref iid, out ppv, out last) != 0) return 0;
                    if (i == 0) parentPtr = ppv; else Marshal.Release(ppv);
                    rel[i] = last;
                }
                parent = (IShellFolder)Marshal.GetObjectForIUnknown(parentPtr);
                Marshal.Release(parentPtr);
                Guid iidCm = Native.IID_IContextMenu;
                IntPtr pcm;
                if (parent.GetUIObjectOf(hwnd, (uint)rel.Length, rel, ref iidCm, IntPtr.Zero, out pcm) != 0 || pcm == IntPtr.Zero) return 0;
                cm = (IContextMenu)Marshal.GetObjectForIUnknown(pcm);
                Marshal.Release(pcm);

                hMenu = Native.CreatePopupMenu();
                uint flags = Native.CMF_NORMAL | Native.CMF_EXPLORE | Native.CMF_CANRENAME | (extended ? Native.CMF_EXTENDEDVERBS : 0);
                cm.QueryContextMenu(hMenu, 0, FirstCmd, LastCmd, flags);
                uint pos = 0;
                if (extras != null && extras.Count > 0)
                {
                    AddExtras(hMenu, extras, ref pos, subMenus, bitmaps);
                    Native.InsertMenu(hMenu, pos++, Native.MF_BYPOSITION | Native.MF_SEPARATOR, IntPtr.Zero, null);
                }

                hook = new MenuHook();
                hook.Cm2 = cm as IContextMenu2;
                hook.Cm3 = cm as IContextMenu3;
                hook.AssignHandle(hwnd);
                int cmd = Native.TrackPopupMenuEx(hMenu, Native.TPM_RETURNCMD | Native.TPM_RIGHTBUTTON, screen.X, screen.Y, hwnd, IntPtr.Zero);
                hook.ReleaseHandle(); hook = null;

                if (cmd >= ExtraBase) return cmd - ExtraBase;
                if (cmd < FirstCmd) return 0;

                string verb = GetVerb(cm, (uint)(cmd - FirstCmd));
                if (string.Equals(verb, "rename", StringComparison.OrdinalIgnoreCase))
                {
                    if (rename != null) rename();
                    return 0;
                }
                if (string.Equals(verb, "delete", StringComparison.OrdinalIgnoreCase) || string.Equals(verb, "cut", StringComparison.OrdinalIgnoreCase))
                    PreviewRegistry.ReleaseAll(paths);
                Invoke(cm, cmd - FirstCmd, hwnd, Path.GetDirectoryName(paths[0]) ?? paths[0], screen);
                return 0;
            }
            catch (Exception ex) { Program.Log(ex); return 0; }
            finally
            {
                if (hook != null) try { hook.ReleaseHandle(); } catch { }
                if (hMenu != IntPtr.Zero) Native.DestroyMenu(hMenu);
                foreach (IntPtr s in subMenus) Native.DestroyMenu(s);
                foreach (IntPtr b in bitmaps) Native.DeleteObject(b);
                if (cm != null) try { Marshal.ReleaseComObject(cm); } catch { }
                if (parent != null) try { Marshal.ReleaseComObject(parent); } catch { }
                foreach (IntPtr p in abs) Marshal.FreeCoTaskMem(p);
            }
        }

        static string GetVerb(IContextMenu cm, uint id)
        {
            IntPtr buf = Marshal.AllocHGlobal(520);
            try
            {
                Marshal.WriteInt16(buf, 0);
                if (cm.GetCommandString((UIntPtr)id, Native.GCS_VERBW, IntPtr.Zero, buf, 260) == 0) return Marshal.PtrToStringUni(buf);
            }
            catch { }
            finally { Marshal.FreeHGlobal(buf); }
            return null;
        }

        static void Invoke(IContextMenu cm, int id, IntPtr hwnd, string dir, Point pt)
        {
            Native.CMINVOKECOMMANDINFOEX ci = new Native.CMINVOKECOMMANDINFOEX();
            ci.cbSize = Marshal.SizeOf(typeof(Native.CMINVOKECOMMANDINFOEX));
            ci.fMask = Native.CMIC_MASK_UNICODE | Native.CMIC_MASK_PTINVOKE | Native.CMIC_MASK_ASYNCOK;
            if ((Control.ModifierKeys & Keys.Control) != 0) ci.fMask |= Native.CMIC_MASK_CONTROL_DOWN;
            if ((Control.ModifierKeys & Keys.Shift) != 0) ci.fMask |= Native.CMIC_MASK_SHIFT_DOWN;
            ci.hwnd = hwnd;
            ci.lpVerb = (IntPtr)id;
            ci.lpVerbW = (IntPtr)id;
            ci.nShow = 1;
            ci.lpDirectory = Marshal.StringToHGlobalAnsi(dir);
            ci.lpDirectoryW = Marshal.StringToHGlobalUni(dir);
            ci.ptInvoke.x = pt.X; ci.ptInvoke.y = pt.Y;
            IntPtr p = Marshal.AllocHGlobal(ci.cbSize);
            try
            {
                Marshal.StructureToPtr(ci, p, false);
                cm.InvokeCommand(p);
            }
            finally
            {
                Marshal.FreeHGlobal(p);
                Marshal.FreeHGlobal(ci.lpDirectory);
                Marshal.FreeHGlobal(ci.lpDirectoryW);
            }
        }

        // ---------- 새로 만들기 (탐색기의 '새로 만들기' 목록) ----------
        public class NewItem
        {
            public string Ext, TypeName, Template; public byte[] Data; public bool Empty;
        }

        static List<NewItem> newCache; static DateTime newCacheTime;

        public static List<NewItem> NewItems()
        {
            if (newCache != null && (DateTime.Now - newCacheTime).TotalSeconds < 120) return newCache;
            List<NewItem> list = new List<NewItem>();
            HashSet<string> exts = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            try
            {
                using (RegistryKey k = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Explorer\Discardable\PostSetup\ShellNew"))
                {
                    string[] cls = k == null ? null : k.GetValue("Classes") as string[];
                    if (cls != null) foreach (string c in cls) if (c.StartsWith(".")) exts.Add(c);
                }
            }
            catch { }
            foreach (string e in new string[] { ".txt", ".docx", ".xlsx", ".pptx", ".hwp", ".hwpx", ".rtf" }) exts.Add(e);
            exts.Remove(".lnk");
            foreach (string ext in exts)
            {
                try
                {
                    NewItem it = ReadShellNew(ext);
                    if (it != null) list.Add(it);
                }
                catch { }
            }
            list.Sort(delegate (NewItem a, NewItem b) { return string.Compare(a.TypeName, b.TypeName, StringComparison.CurrentCulture); });
            newCache = list; newCacheTime = DateTime.Now;
            return list;
        }

        static NewItem ReadShellNew(string ext)
        {
            using (RegistryKey k = Registry.ClassesRoot.OpenSubKey(ext))
            {
                if (k == null) return null;
                RegistryKey sn = null;
                string progId = k.GetValue("") as string;
                if (!string.IsNullOrEmpty(progId)) sn = k.OpenSubKey(progId + "\\ShellNew");
                if (sn == null) sn = k.OpenSubKey("ShellNew");
                if (sn == null) return null;
                using (sn)
                {
                    NewItem it = new NewItem();
                    it.Ext = ext;
                    it.TypeName = Shell.TypeName(ext, false);
                    if (sn.GetValue("NullFile") != null) it.Empty = true;
                    else if (sn.GetValue("FileName") is string) it.Template = (string)sn.GetValue("FileName");
                    else if (sn.GetValue("Data") != null)
                    {
                        object d = sn.GetValue("Data");
                        if (d is byte[]) it.Data = (byte[])d;
                        else it.Data = Encoding.Default.GetBytes(d.ToString());
                    }
                    else return null;
                    return it;
                }
            }
        }

        public static string CreateNew(string dir, NewItem it)
        {
            string name = FileOps.UniqueName(dir, "새 " + it.TypeName, it.Ext);
            string path = Path.Combine(dir, name);
            string tpl = null;
            if (!string.IsNullOrEmpty(it.Template))
            {
                string t = Environment.ExpandEnvironmentVariables(it.Template);
                if (Path.IsPathRooted(t) && File.Exists(t)) tpl = t;
                else
                {
                    string[] dirs = {
                        Environment.GetFolderPath(Environment.SpecialFolder.Templates),
                        Environment.GetFolderPath(Environment.SpecialFolder.CommonTemplates),
                        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "ShellNew")
                    };
                    foreach (string d in dirs)
                    {
                        if (string.IsNullOrEmpty(d)) continue;
                        string c = Path.Combine(d, Path.GetFileName(t));
                        if (File.Exists(c)) { tpl = c; break; }
                    }
                }
            }
            if (tpl != null) File.Copy(tpl, path);
            else if (it.Data != null) File.WriteAllBytes(path, it.Data);
            else File.WriteAllBytes(path, new byte[0]);
            return path;
        }
    }
}
