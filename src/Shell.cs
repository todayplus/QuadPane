using System;
using System.Collections.Generic;
using System.Collections.Specialized;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Windows.Forms;

namespace QuadPane
{
    // 아이콘·유형 이름·열기·바로가기 등 셸 기능
    static class Shell
    {
        static IntPtr smallList = IntPtr.Zero, largeList = IntPtr.Zero;
        static readonly Dictionary<string, int> iconCache = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        static readonly Dictionary<string, string> typeCache = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        static readonly HashSet<string> perFileIcon = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        { ".exe", ".lnk", ".ico", ".url", ".cur", ".ani", ".scr", ".appref-ms", ".msc", ".cpl" };

        public static IntPtr SmallImageList
        {
            get
            {
                if (smallList == IntPtr.Zero && Native.IsWindows)
                {
                    try
                    {
                        Native.SHFILEINFO fi = new Native.SHFILEINFO();
                        smallList = Native.SHGetFileInfo("C:\\", 0, ref fi, (uint)Marshal.SizeOf(fi), Native.SHGFI_SYSICONINDEX | Native.SHGFI_SMALLICON);
                    }
                    catch { }
                }
                return smallList;
            }
        }

        public static IntPtr LargeImageList
        {
            get
            {
                if (largeList == IntPtr.Zero && Native.IsWindows)
                {
                    try
                    {
                        Guid iid = Native.IID_IImageList;
                        IntPtr p;
                        if (Native.SHGetImageList(2 /*SHIL_EXTRALARGE 48px*/, ref iid, out p) == 0) largeList = p;
                    }
                    catch { }
                    if (largeList == IntPtr.Zero)
                    {
                        try
                        {
                            Native.SHFILEINFO fi = new Native.SHFILEINFO();
                            largeList = Native.SHGetFileInfo("C:\\", 0, ref fi, (uint)Marshal.SizeOf(fi), Native.SHGFI_SYSICONINDEX | Native.SHGFI_LARGEICON);
                        }
                        catch { }
                    }
                }
                return largeList;
            }
        }

        public static bool NeedsPerFileIcon(string ext) { return perFileIcon.Contains(ext ?? ""); }

        // 파일마다 따로 읽어야 하는 아이콘인가 (바로 가기·인터넷 바로 가기·프로그램·드라이브)
        public static bool IsPerFile(string path, bool isDir, bool isDrive)
        {
            return isDrive || (!isDir && NeedsPerFileIcon(Path.GetExtension(path)));
        }

        // 이미 읽어 둔 아이콘
        public static bool TryCachedIcon(string path, bool isDir, bool isDrive, out int idx)
        {
            string key = IsPerFile(path, isDir, isDrive) ? path : (isDir ? "\\dir" : (Path.GetExtension(path) ?? ""));
            lock (iconCache) return iconCache.TryGetValue(key, out idx);
        }

        // 그 종류의 기본 아이콘 (파일을 읽지 않으므로 빠름) — 진짜 아이콘을 따로 읽는 동안 보여줌
        public static int GenericIcon(string path, bool isDir, bool isDrive)
        {
            if (isDrive || isDir) return IconIndex("folder", true, false);
            return IconIndex("file" + Path.GetExtension(path), false, false, true);
        }

        // 시스템 이미지 목록의 아이콘 번호
        public static int IconIndex(string path, bool isDir, bool isDrive)
        {
            return IconIndex(path, isDir, isDrive, false);
        }

        // typeOnly: 파일마다 다른 종류라도 종류 기본 아이콘만 (파일을 읽지 않음)
        static int IconIndex(string path, bool isDir, bool isDrive, bool typeOnly)
        {
            if (!Native.IsWindows) return -1;
            string ext = isDir ? (isDrive ? null : "\\dir") : Path.GetExtension(path);
            bool perFile = !typeOnly && (isDrive || (!isDir && NeedsPerFileIcon(ext)));
            string key = perFile ? path : (typeOnly ? "\\type" + ext : (ext ?? ""));
            int idx;
            lock (iconCache) if (iconCache.TryGetValue(key, out idx)) return idx;
            try
            {
                Native.SHFILEINFO fi = new Native.SHFILEINFO();
                uint flags = Native.SHGFI_SYSICONINDEX | Native.SHGFI_SMALLICON;
                if (!perFile)
                {
                    flags |= Native.SHGFI_USEFILEATTRIBUTES;
                    string probe = isDir ? "folder" : ("file" + ext);
                    Native.SHGetFileInfo(probe, isDir ? Native.FILE_ATTRIBUTE_DIRECTORY : Native.FILE_ATTRIBUTE_NORMAL, ref fi, (uint)Marshal.SizeOf(fi), flags);
                }
                else
                {
                    Native.SHGetFileInfo(path, 0, ref fi, (uint)Marshal.SizeOf(fi), flags);
                }
                idx = fi.iIcon;
            }
            catch { idx = -1; }
            lock (iconCache)
            {
                if (iconCache.Count > 5000) iconCache.Clear();
                iconCache[key] = idx;
            }
            return idx;
        }

        public static string TypeName(string ext, bool isDir)
        {
            string key = isDir ? "\\dir" : (ext ?? "");
            string name;
            if (typeCache.TryGetValue(key, out name)) return name;
            name = null;
            if (Native.IsWindows)
            {
                try
                {
                    Native.SHFILEINFO fi = new Native.SHFILEINFO();
                    string probe = isDir ? "folder" : ("file" + ext);
                    Native.SHGetFileInfo(probe, isDir ? Native.FILE_ATTRIBUTE_DIRECTORY : Native.FILE_ATTRIBUTE_NORMAL, ref fi, (uint)Marshal.SizeOf(fi),
                        Native.SHGFI_TYPENAME | Native.SHGFI_USEFILEATTRIBUTES);
                    name = fi.szTypeName;
                }
                catch { }
            }
            if (string.IsNullOrEmpty(name))
                name = isDir ? "파일 폴더" : (string.IsNullOrEmpty(ext) ? "파일" : ext.TrimStart('.').ToUpperInvariant() + " 파일");
            typeCache[key] = name;
            return name;
        }

        public static string DisplayName(string path)
        {
            if (Native.IsWindows)
            {
                try
                {
                    Native.SHFILEINFO fi = new Native.SHFILEINFO();
                    Native.SHGetFileInfo(path, 0, ref fi, (uint)Marshal.SizeOf(fi), Native.SHGFI_DISPLAYNAME);
                    if (!string.IsNullOrEmpty(fi.szDisplayName)) return fi.szDisplayName;
                }
                catch { }
            }
            return path;
        }

        // 32px 아이콘 (미리보기 머리글용)
        public static Bitmap FileIcon(string path, bool large)
        {
            if (!Native.IsWindows) return null;
            try
            {
                Native.SHFILEINFO fi = new Native.SHFILEINFO();
                Native.SHGetFileInfo(path, 0, ref fi, (uint)Marshal.SizeOf(fi), Native.SHGFI_ICON | (large ? Native.SHGFI_LARGEICON : Native.SHGFI_SMALLICON));
                if (fi.hIcon == IntPtr.Zero) return null;
                Bitmap bmp;
                using (Icon ic = Icon.FromHandle(fi.hIcon)) bmp = ic.ToBitmap();
                Native.DestroyIcon(fi.hIcon);
                return bmp;
            }
            catch { return null; }
        }

        // 탐색기가 쓰는 미리 보기 그림(썸네일)
        public static Bitmap Thumbnail(string path, int size, bool thumbnailOnly)
        {
            if (!Native.IsWindows) return null;
            IntPtr pItem = IntPtr.Zero;
            try
            {
                Guid iid = Native.IID_IShellItem;
                if (Native.SHCreateItemFromParsingName(path, IntPtr.Zero, ref iid, out pItem) != 0 || pItem == IntPtr.Zero) return null;
                object o = Marshal.GetObjectForIUnknown(pItem);
                IShellItemImageFactory f = o as IShellItemImageFactory;
                if (f == null) { Marshal.ReleaseComObject(o); return null; }
                Native.SIZE sz = new Native.SIZE(); sz.cx = size; sz.cy = size;
                IntPtr hbm;
                uint flags = Native.SIIGBF_BIGGERSIZEOK | (thumbnailOnly ? Native.SIIGBF_THUMBNAILONLY : 0);
                int hr = f.GetImage(sz, flags, out hbm);
                Marshal.ReleaseComObject(o);
                if (hr != 0 || hbm == IntPtr.Zero) return null;
                try { return Native.HBitmapToBitmap(hbm); }
                finally { Native.DeleteObject(hbm); }
            }
            catch { return null; }
            finally { if (pItem != IntPtr.Zero) Marshal.Release(pItem); }
        }

        // .lnk 바로가기의 대상 경로
        public static string ResolveShortcut(string lnk)
        {
            if (!Native.IsWindows) return null;
            object link = null;
            try
            {
                link = new ShellLinkCoClass();
                ((System.Runtime.InteropServices.ComTypes.IPersistFile)link).Load(lnk, 0);
                StringBuilder sb = new StringBuilder(1024);
                ((IShellLinkW)link).GetPath(sb, sb.Capacity, IntPtr.Zero, 0);
                string t = sb.ToString();
                return string.IsNullOrEmpty(t) ? null : Environment.ExpandEnvironmentVariables(t);
            }
            catch { return null; }
            finally { if (link != null) try { Marshal.ReleaseComObject(link); } catch { } }
        }

        // 바로가기의 대상·인수·작업 폴더
        public static bool ReadShortcut(string lnk, out string target, out string args, out string workDir)
        {
            target = args = workDir = null;
            if (!Native.IsWindows) return false;
            object link = null;
            try
            {
                link = new ShellLinkCoClass();
                ((System.Runtime.InteropServices.ComTypes.IPersistFile)link).Load(lnk, 0);
                IShellLinkW l = (IShellLinkW)link;
                StringBuilder sb = new StringBuilder(1024);
                l.GetPath(sb, sb.Capacity, IntPtr.Zero, 0); target = Environment.ExpandEnvironmentVariables(sb.ToString());
                sb = new StringBuilder(4096);
                l.GetArguments(sb, sb.Capacity); args = sb.ToString();
                sb = new StringBuilder(1024);
                l.GetWorkingDirectory(sb, sb.Capacity); workDir = Environment.ExpandEnvironmentVariables(sb.ToString());
                return !string.IsNullOrEmpty(target);
            }
            catch { return false; }
            finally { if (link != null) try { Marshal.ReleaseComObject(link); } catch { } }
        }

        // 확장자·폴더의 기본 아이콘 (파일이 없어도 됨)
        public static Bitmap TypeIcon(string ext, bool isDir, bool large)
        {
            if (!Native.IsWindows) return null;
            try
            {
                Native.SHFILEINFO fi = new Native.SHFILEINFO();
                Native.SHGetFileInfo(isDir ? "folder" : "file" + ext, isDir ? Native.FILE_ATTRIBUTE_DIRECTORY : Native.FILE_ATTRIBUTE_NORMAL, ref fi, (uint)Marshal.SizeOf(fi),
                    Native.SHGFI_ICON | Native.SHGFI_USEFILEATTRIBUTES | (large ? Native.SHGFI_LARGEICON : Native.SHGFI_SMALLICON));
                if (fi.hIcon == IntPtr.Zero) return null;
                Bitmap bmp;
                using (Icon ic = Icon.FromHandle(fi.hIcon)) bmp = ic.ToBitmap();
                Native.DestroyIcon(fi.hIcon);
                return bmp;
            }
            catch { return null; }
        }

        // 기본 앱으로 열기. 연결된 앱이 늦게 응답해도(DDE로 여는 PDF 앱, 인터넷에서 받은 파일 검사 등)
        // 화면이 멈추지 않도록 따로 스레드에서 엶 (윈도우 탐색기도 이렇게 함)
        public static void Open(IWin32Window owner, string path)
        {
            UiWatch.Doing("파일 열기: " + path);
            Thread t = new Thread(delegate ()
            {
                HangDump.NameThisThread("파일 열기");
                try
                {
                    ProcessStartInfo psi = new ProcessStartInfo(path);
                    psi.UseShellExecute = true;
                    string dir = Path.GetDirectoryName(path);
                    if (!string.IsNullOrEmpty(dir)) psi.WorkingDirectory = dir;
                    Process p = Process.Start(psi);
                    if (p != null) p.Dispose();
                }
                catch (System.ComponentModel.Win32Exception ex)
                {
                    int code = ex.NativeErrorCode;
                    string msg = ex.Message;
                    if (code == 1155) OpenWith(path);   // 연결된 프로그램 없음
                    else if (code != 1223) Program.Post(delegate { Ui.Error(owner, "열 수 없습니다.\n" + msg); });  // 1223 = 사용자가 취소
                }
                catch (Exception ex)
                {
                    string msg = ex.Message;
                    Program.Post(delegate { Ui.Error(owner, "열 수 없습니다.\n" + msg); });
                }
            });
            t.SetApartmentState(ApartmentState.STA);
            t.IsBackground = true;
            t.Name = "QuadPane 열기";
            t.Start();
        }

        public static void OpenWith(string path)
        {
            try { Process.Start("rundll32.exe", "shell32.dll,OpenAs_RunDLL " + path); } catch { }
        }

        public static void ShowInExplorer(string path, bool select)
        {
            try
            {
                if (select) Process.Start("explorer.exe", "/select,\"" + path + "\"");
                else Process.Start("explorer.exe", "\"" + path + "\"");
            }
            catch { }
        }

        public static void Properties(IWin32Window owner, string path)
        {
            if (!Native.IsWindows) return;
            try { Native.SHObjectProperties(owner == null ? IntPtr.Zero : owner.Handle, Native.SHOP_FILEPATH, path, null); } catch { }
        }

        public static void RunIn(string exe, string dir)
        {
            try
            {
                ProcessStartInfo psi = new ProcessStartInfo(exe);
                psi.UseShellExecute = true;
                psi.WorkingDirectory = dir;
                Process.Start(psi);
            }
            catch (Exception ex) { Ui.Error(null, exe + " 를 실행할 수 없습니다.\n" + ex.Message); }
        }

        public static string Downloads
        {
            get
            {
                string p = Native.KnownFolder(Native.FOLDERID_Downloads);
                if (string.IsNullOrEmpty(p)) p = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads");
                return p;
            }
        }
    }

    // 복사·이동·삭제·이름 바꾸기 (윈도우 기본 진행 창 사용)
    static class FileOps
    {
        public static event Action<string[]> BeforeChange;   // 미리보기 해제용
        public static event Action<string[]> Changed;        // 새로 고침용

        static int Run(IntPtr hwnd, uint func, string[] from, string to, ushort flags, out bool aborted)
        {
            aborted = false;
            if (!Native.IsWindows) return -1;
            IntPtr pFrom = Marshal.StringToHGlobalUni(string.Join("\0", from) + "\0");
            IntPtr pTo = to == null ? IntPtr.Zero : Marshal.StringToHGlobalUni(to + "\0");
            try
            {
                if (IntPtr.Size == 8)
                {
                    Native.SHFILEOPSTRUCT64 op = new Native.SHFILEOPSTRUCT64();
                    op.hwnd = hwnd; op.wFunc = func; op.pFrom = pFrom; op.pTo = pTo; op.fFlags = flags;
                    int r = Native.SHFileOperation64(ref op);
                    aborted = op.fAnyOperationsAborted != 0;
                    return r;
                }
                else
                {
                    Native.SHFILEOPSTRUCT32 op = new Native.SHFILEOPSTRUCT32();
                    op.hwnd = hwnd; op.wFunc = func; op.pFrom = pFrom; op.pTo = pTo; op.fFlags = flags;
                    int r = Native.SHFileOperation32(ref op);
                    aborted = op.fAnyOperationsAborted != 0;
                    return r;
                }
            }
            finally
            {
                Marshal.FreeHGlobal(pFrom);
                if (pTo != IntPtr.Zero) Marshal.FreeHGlobal(pTo);
            }
        }

        static void RunAsync(Control owner, uint func, string[] from, string to, ushort flags, Action<bool> done)
        {
            string[] touched = Touched(from, to);
            if (BeforeChange != null) BeforeChange(from);
            IntPtr hwnd = owner.FindForm() != null ? owner.FindForm().Handle : owner.Handle;
            Thread t = new Thread(delegate ()
            {
                bool aborted = false; int r = -1;
                try { r = Run(hwnd, func, from, to, flags, out aborted); }
                catch (Exception ex) { Program.Log(ex); }
                bool ok = r == 0 && !aborted;
                Program.Post(delegate
                {
                    if (Changed != null) Changed(touched);
                    if (done != null) done(ok);
                });
            });
            t.SetApartmentState(ApartmentState.STA);
            t.IsBackground = true;
            t.Start();
        }

        static string[] Touched(string[] from, string to)
        {
            List<string> l = new List<string>();
            foreach (string f in from) { string d = Path.GetDirectoryName(f); if (d != null) l.Add(d); }
            if (to != null) l.Add(to);
            return l.ToArray();
        }

        public static void NotifyChanged(string[] dirs)
        {
            if (Changed != null) Changed(dirs);
        }

        public static void NotifyBefore(string[] paths)
        {
            if (BeforeChange != null) BeforeChange(paths);
        }

        // 각 파일을 정해진 경로로 복사 (폴더 맞추기용). 대상 폴더가 없으면 만듦, 덮어쓰기 확인은 미리 받음
        public static void CopyPairs(Control owner, string[] from, string[] to, Action<bool> done)
        {
            if (from == null || from.Length == 0) return;
            List<string> dirs = new List<string>();
            foreach (string t in to) { string d = Path.GetDirectoryName(t); if (d != null) dirs.Add(d); }
            if (BeforeChange != null) BeforeChange(to);
            IntPtr hwnd = owner.FindForm() != null ? owner.FindForm().Handle : owner.Handle;
            Thread t0 = new Thread(delegate ()
            {
                bool aborted = false; int r = -1;
                try
                {
                    if (Native.IsWindows)
                        r = RunMulti(hwnd, from, to, (ushort)(0x1 /*FOF_MULTIDESTFILES*/ | Native.FOF_ALLOWUNDO | Native.FOF_NOCONFIRMMKDIR | Native.FOF_NOCONFIRMATION), out aborted);
                    else
                    {
                        for (int i = 0; i < from.Length; i++) { Directory.CreateDirectory(Path.GetDirectoryName(to[i])); File.Copy(from[i], to[i], true); }
                        r = 0;
                    }
                }
                catch (Exception ex) { Program.Log(ex); }
                bool ok = r == 0 && !aborted;
                Program.Post(delegate
                {
                    if (Changed != null) Changed(dirs.ToArray());
                    if (done != null) done(ok);
                });
            });
            t0.SetApartmentState(ApartmentState.STA);
            t0.IsBackground = true;
            t0.Start();
        }

        static int RunMulti(IntPtr hwnd, string[] from, string[] to, ushort flags, out bool aborted)
        {
            aborted = false;
            IntPtr pFrom = Marshal.StringToHGlobalUni(string.Join("\0", from) + "\0");
            IntPtr pTo = Marshal.StringToHGlobalUni(string.Join("\0", to) + "\0");
            try
            {
                if (IntPtr.Size == 8)
                {
                    Native.SHFILEOPSTRUCT64 op = new Native.SHFILEOPSTRUCT64();
                    op.hwnd = hwnd; op.wFunc = Native.FO_COPY; op.pFrom = pFrom; op.pTo = pTo; op.fFlags = flags;
                    int r = Native.SHFileOperation64(ref op); aborted = op.fAnyOperationsAborted != 0; return r;
                }
                else
                {
                    Native.SHFILEOPSTRUCT32 op = new Native.SHFILEOPSTRUCT32();
                    op.hwnd = hwnd; op.wFunc = Native.FO_COPY; op.pFrom = pFrom; op.pTo = pTo; op.fFlags = flags;
                    int r = Native.SHFileOperation32(ref op); aborted = op.fAnyOperationsAborted != 0; return r;
                }
            }
            finally { Marshal.FreeHGlobal(pFrom); Marshal.FreeHGlobal(pTo); }
        }

        public static bool IsInside(string child, string parent)
        {
            string c = child.TrimEnd('\\') + "\\";
            string p = parent.TrimEnd('\\') + "\\";
            return c.StartsWith(p, StringComparison.OrdinalIgnoreCase);
        }

        public static void Copy(Control owner, string[] from, string destDir, Action<bool> done)
        {
            if (from == null || from.Length == 0 || string.IsNullOrEmpty(destDir)) return;
            foreach (string f in from)
                if (Directory.Exists(f) && IsInside(destDir, f) && !string.Equals(Path.GetDirectoryName(f), destDir, StringComparison.OrdinalIgnoreCase))
                { Ui.Error(owner, "폴더를 자기 자신의 안으로 복사할 수 없습니다.\n" + f); return; }
            string destN = destDir.TrimEnd('\\');
            bool same = true;
            foreach (string f in from)
                if (!string.Equals((Path.GetDirectoryName(f) ?? "").TrimEnd('\\'), destN, StringComparison.OrdinalIgnoreCase)) { same = false; break; }
            ushort flags = (ushort)(Native.FOF_ALLOWUNDO | Native.FOF_NOCONFIRMMKDIR | (same ? Native.FOF_RENAMEONCOLLISION : 0));
            RunAsync(owner, Native.FO_COPY, from, destDir, flags, done);
        }

        public static void Move(Control owner, string[] from, string destDir, Action<bool> done)
        {
            if (from == null || from.Length == 0 || string.IsNullOrEmpty(destDir)) return;
            List<string> list = new List<string>();
            foreach (string f in from)
            {
                if (string.Equals((Path.GetDirectoryName(f) ?? "").TrimEnd('\\'), destDir.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase)) continue;
                if (Directory.Exists(f) && IsInside(destDir, f)) { Ui.Error(owner, "폴더를 자기 자신의 안으로 옮길 수 없습니다.\n" + f); return; }
                list.Add(f);
            }
            if (list.Count == 0) return;
            // 색을 지정한 폴더를 옮기면 색도 새 위치로 (실제로 옮겨진 것만)
            List<string> colored = FolderColors.WithColors(list);
            Action<bool> after = done;
            if (colored.Count > 0)
                after = delegate (bool ok)
                {
                    List<KeyValuePair<string, string>> moves = new List<KeyValuePair<string, string>>();
                    foreach (string f in colored)
                    {
                        string to = Path.Combine(destDir, Path.GetFileName(f.TrimEnd('\\')));
                        try { if (!Directory.Exists(f) && Directory.Exists(to)) moves.Add(new KeyValuePair<string, string>(f, to)); } catch { }
                    }
                    if (FolderColors.RenamedMany(moves)) FolderColors.RaiseChanged();
                    if (done != null) done(ok);
                };
            RunAsync(owner, Native.FO_MOVE, list.ToArray(), destDir, (ushort)(Native.FOF_ALLOWUNDO | Native.FOF_NOCONFIRMMKDIR), after);
        }

        public static void Delete(Control owner, string[] paths, bool permanent, Action<bool> done)
        {
            if (paths == null || paths.Length == 0) return;
            ushort flags = permanent ? (ushort)0 : (ushort)(Native.FOF_ALLOWUNDO | Native.FOF_WANTNUKEWARNING);
            RunAsync(owner, Native.FO_DELETE, paths, null, flags, done);
        }

        public static bool Rename(Control owner, string path, string newName)
        {
            string dir = Path.GetDirectoryName(path);
            string target = Path.Combine(dir ?? "", newName);
            if (BeforeChange != null) BeforeChange(new string[] { path });
            bool aborted;
            IntPtr hwnd = owner.FindForm() != null ? owner.FindForm().Handle : owner.Handle;
            int r;
            if (Native.IsWindows) r = Run(hwnd, Native.FO_RENAME, new string[] { path }, target, Native.FOF_ALLOWUNDO, out aborted);
            else
            {
                aborted = false;
                try { if (Directory.Exists(path)) Directory.Move(path, target); else File.Move(path, target); r = 0; }
                catch { r = -1; }
            }
            if (Changed != null) Changed(new string[] { dir });
            bool ok = r == 0 && !aborted;
            if (ok && FolderColors.Renamed(path, target)) FolderColors.RaiseChanged();   // 폴더 색이 새 이름을 따라감
            return ok;
        }

        // ---------- 클립보드 ----------
        public static void SetClipboard(string[] paths, bool cut)
        {
            try
            {
                DataObject d = new DataObject();
                StringCollection sc = new StringCollection();
                sc.AddRange(paths);
                d.SetFileDropList(sc);
                d.SetData("Preferred DropEffect", new MemoryStream(BitConverter.GetBytes(cut ? 2 : 5)));
                Clipboard.SetDataObject(d, true);
            }
            catch (Exception ex) { Program.Log(ex); }
        }

        public static string[] GetClipboard(out bool cut)
        {
            cut = false;
            try
            {
                if (!Clipboard.ContainsFileDropList()) return null;
                StringCollection sc = Clipboard.GetFileDropList();
                string[] a = new string[sc.Count];
                sc.CopyTo(a, 0);
                object eff = Clipboard.GetData("Preferred DropEffect");
                MemoryStream ms = eff as MemoryStream;
                if (ms != null && ms.Length >= 4)
                {
                    byte[] b = new byte[4];
                    ms.Position = 0; ms.Read(b, 0, 4);
                    cut = (BitConverter.ToInt32(b, 0) & 2) != 0;
                }
                return a;
            }
            catch { return null; }
        }

        public static bool ClipboardCanPaste()
        {
            try { return Clipboard.ContainsFileDropList() || Clipboard.ContainsImage() || Clipboard.ContainsData("PNG"); } catch { return false; }
        }

        public static bool ClipboardHasFiles()
        {
            try { return Clipboard.ContainsFileDropList(); } catch { return false; }
        }

        // 윈도우 파일 이름에 쓸 수 없는 문자 (\ / : * ? " < > | 와 제어 문자)
        public static readonly char[] BadNameChars = MakeBad();
        static char[] MakeBad()
        {
            List<char> l = new List<char>(Path.GetInvalidFileNameChars());
            foreach (char c in "\\/:*?\"<>|") if (!l.Contains(c)) l.Add(c);
            for (int i = 0; i < 32; i++) if (!l.Contains((char)i)) l.Add((char)i);
            return l.ToArray();
        }

        public static string UniqueName(string dir, string baseName, string ext)
        {
            string name = baseName + ext;
            int n = 2;
            while (File.Exists(Path.Combine(dir, name)) || Directory.Exists(Path.Combine(dir, name)))
            {
                name = baseName + " (" + n + ")" + ext;
                n++;
            }
            return name;
        }
    }

    // 파일마다 따로 읽어야 하는 아이콘(.lnk·.url·.exe·드라이브 등)을 화면 스레드 밖에서 읽음.
    // 바로 가기 대상이 끊긴 네트워크 드라이브·서버에 있으면 아이콘 하나에 수십 초가 걸릴 수 있어서,
    // 화면에는 종류 기본 아이콘을 먼저 보여주고 진짜 아이콘이 오면 바꿈 (윈도우 탐색기와 같은 방식)
    static class IconLoader
    {
        class Job { public string Path; public bool IsDir, IsDrive; public Action<int> Done; }
        static readonly object sync = new object();
        static readonly List<Job> jobs = new List<Job>();
        static readonly AutoResetEvent ev = new AutoResetEvent(false);
        static Thread worker;
        public static Func<string, int> TestOverride;   // 시험용 (평소 null)
        public static volatile string Current;          // 지금 읽는 파일 (멈춤 기록용)
        public static int CurrentSince;

        public static void Request(string path, bool isDir, bool isDrive, Action<int> done)
        {
            lock (sync)
            {
                jobs.Add(new Job { Path = path, IsDir = isDir, IsDrive = isDrive, Done = done });
                if (jobs.Count > 3000) jobs.RemoveRange(0, jobs.Count - 3000);
                if (worker == null)
                {
                    worker = new Thread(Run);
                    worker.IsBackground = true;
                    worker.SetApartmentState(ApartmentState.STA);
                    worker.Name = "QuadPane 아이콘";
                    worker.Start();
                }
            }
            ev.Set();
        }

        static void Run()
        {
            HangDump.NameThisThread("아이콘 읽기");
            while (true)
            {
                Job j = null;
                lock (sync)
                {
                    // 마지막에 부탁한 것(지금 화면에 보이는 것)부터
                    if (jobs.Count > 0) { j = jobs[jobs.Count - 1]; jobs.RemoveAt(jobs.Count - 1); }
                }
                if (j == null) { ev.WaitOne(); continue; }
                int idx = -1;
                Thread.VolatileWrite(ref CurrentSince, Environment.TickCount);
                Current = j.Path;
                try { idx = TestOverride != null ? TestOverride(j.Path) : Shell.IconIndex(j.Path, j.IsDir, j.IsDrive); }
                catch { }
                Current = null;
                Action<int> d = j.Done;
                int r = idx;
                Program.Post(delegate { d(r); });
            }
        }
    }
}
