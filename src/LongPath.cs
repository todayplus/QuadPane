using System;
using System.ComponentModel;
using System.IO;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace QuadPane
{
    // 긴 경로 파일 다루기.
    // .NET 기본 파일 기능은 경로 260자(폴더 248자)를 넘으면 열지 못하지만, 윈도우 자체는 \\?\ 경로로 더 긴 경로를 다룸.
    // 다른 프로그램이 260자 넘는 경로에 만든 파일(메일 등)도 읽고, 그 폴더에 저장할 수 있게 함.
    static class LongIO
    {
        // 이 길이 이상이면 윈도우 긴 경로 방식으로 직접 다룸 (짧은 경로는 예전과 똑같이 .NET 기능으로)
        public const int Limit = 240;

        public static bool IsLong(string path)
        {
            return Native.IsWindows && path != null && path.Length >= Limit;
        }

        // C:\a → \\?\C:\a, \\서버\공유\a → \\?\UNC\서버\공유\a
        public static string Prefixed(string path)
        {
            if (path.StartsWith(@"\\?\")) return path;
            path = path.Replace('/', '\\');
            if (path.StartsWith(@"\\")) return @"\\?\UNC\" + path.Substring(2);
            return @"\\?\" + path;
        }

        // 폴더 부분 (긴 경로에서는 .NET Path.GetDirectoryName이 예외를 내므로 글자로 자름)
        public static string DirOf(string path)
        {
            if (!IsLong(path)) return Path.GetDirectoryName(path);
            return DirOfText(path);
        }

        public static string DirOfText(string path)
        {
            if (string.IsNullOrEmpty(path)) return null;
            int i = path.LastIndexOfAny(new char[] { '\\', '/' });
            if (i < 0) return null;
            string d = path.Substring(0, i);
            if (d.Length == 2 && d[1] == ':') d += "\\";
            return d.Length == 0 ? path.Substring(0, 1) : d;
        }

        const uint GENERIC_READ = 0x80000000, GENERIC_WRITE = 0x40000000;
        const uint SHARE_ALL = 0x1 | 0x2 | 0x4;   // 읽기·쓰기·지우기 함께 허용
        const uint OPEN_EXISTING = 3, CREATE_ALWAYS = 2;
        const uint INVALID_ATTR = 0xFFFFFFFF, ATTR_DIRECTORY = 0x10;

        [DllImport("kernel32.dll", EntryPoint = "CreateFileW", CharSet = CharSet.Unicode, SetLastError = true)]
        static extern SafeFileHandle CreateFile(string name, uint access, uint share, IntPtr security, uint disposition, uint flags, IntPtr template);

        [DllImport("kernel32.dll", EntryPoint = "GetFileAttributesW", CharSet = CharSet.Unicode, SetLastError = true)]
        static extern uint GetFileAttributes(string name);

        [DllImport("kernel32.dll", EntryPoint = "DeleteFileW", CharSet = CharSet.Unicode, SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        static extern bool DeleteFile(string name);

        [DllImport("kernel32.dll", EntryPoint = "MoveFileExW", CharSet = CharSet.Unicode, SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        static extern bool MoveFileEx(string from, string to, uint flags);

        [DllImport("kernel32.dll", EntryPoint = "CreateDirectoryW", CharSet = CharSet.Unicode, SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        static extern bool CreateDirectory(string name, IntPtr security);

        static IOException Error(int code, string path)
        {
            return new IOException(new Win32Exception(code).Message + " (" + path.Length + "자 경로)");
        }

        static uint Attr(string path) { return GetFileAttributes(Prefixed(path)); }

        public static bool FileExists(string path)
        {
            if (!IsLong(path)) return File.Exists(path);
            uint a = Attr(path);
            return a != INVALID_ATTR && (a & ATTR_DIRECTORY) == 0;
        }

        public static bool DirExists(string path)
        {
            if (!IsLong(path)) return Directory.Exists(path);
            uint a = Attr(path);
            return a != INVALID_ATTR && (a & ATTR_DIRECTORY) != 0;
        }

        // 한 단계만 만듦 (위 폴더는 있어야 함)
        public static void CreateDir(string path)
        {
            if (!IsLong(path)) { Directory.CreateDirectory(path); return; }
            if (DirExists(path)) return;
            if (!CreateDirectory(Prefixed(path), IntPtr.Zero))
            {
                int e = Marshal.GetLastWin32Error();
                if (e != 183) throw Error(e, path);   // 183: 이미 있음
            }
        }

        // 다른 프로그램이 쓰는 중이어도 읽기 (지우기·쓰기 함께 허용)
        public static FileStream OpenRead(string path)
        {
            if (!IsLong(path)) return new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            SafeFileHandle h = CreateFile(Prefixed(path), GENERIC_READ, SHARE_ALL, IntPtr.Zero, OPEN_EXISTING, 0, IntPtr.Zero);
            if (h.IsInvalid) { int e = Marshal.GetLastWin32Error(); h.Dispose(); throw Error(e, path); }
            return new FileStream(h, FileAccess.Read);
        }

        public static byte[] ReadAll(string path)
        {
            using (FileStream fs = OpenRead(path))
            {
                byte[] b = new byte[fs.Length];
                int off = 0;
                while (off < b.Length) { int n = fs.Read(b, off, b.Length - off); if (n <= 0) break; off += n; }
                if (off < b.Length) Array.Resize(ref b, off);
                return b;
            }
        }

        public static long Length(string path)
        {
            if (!IsLong(path)) return new FileInfo(path).Length;
            using (FileStream fs = OpenRead(path)) return fs.Length;
        }

        public static void WriteAll(string path, byte[] data)
        {
            if (!IsLong(path)) { File.WriteAllBytes(path, data); return; }
            SafeFileHandle h = CreateFile(Prefixed(path), GENERIC_WRITE, 0, IntPtr.Zero, CREATE_ALWAYS, 0x80 /*FILE_ATTRIBUTE_NORMAL*/, IntPtr.Zero);
            if (h.IsInvalid) { int e = Marshal.GetLastWin32Error(); h.Dispose(); throw Error(e, path); }
            using (FileStream fs = new FileStream(h, FileAccess.Write))
            {
                fs.Write(data, 0, data.Length);
                fs.Flush();
            }
        }

        public static void Delete(string path)
        {
            if (!IsLong(path)) { File.Delete(path); return; }
            if (!DeleteFile(Prefixed(path)))
            {
                int e = Marshal.GetLastWin32Error();
                if (e != 2 && e != 3) throw Error(e, path);   // 없는 파일은 그냥 넘어감 (File.Delete와 같게)
            }
        }

        public static void Move(string from, string to)
        {
            if (!IsLong(from) && !IsLong(to)) { File.Move(from, to); return; }
            if (!MoveFileEx(Prefixed(from), Prefixed(to), 0)) throw Error(Marshal.GetLastWin32Error(), to);
        }
    }
}
