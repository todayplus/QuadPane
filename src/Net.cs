using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;

namespace QuadPane
{
    // 내부 서버(\\서버\공유) 연결: 공유 목록, 로그인 창, 오류 안내
    static class Net
    {
        // 한글 자판에서 '\' 대신 들어오는 원화 기호(₩, ￦)와 전각 '＼'를 '\'로, 앞의 '//'도 '\\'로
        public static string FixSlashes(string s)
        {
            if (string.IsNullOrEmpty(s)) return s;
            s = s.Replace('\u20A9', '\\').Replace('\uFFE6', '\\').Replace('\uFF3C', '\\');
            if (s.StartsWith("//")) s = s.Replace('/', '\\');
            return s;
        }

        public static bool IsUnc(string p)
        {
            return p != null && p.Length > 2 && p.StartsWith(@"\\") && !p.StartsWith(@"\\?\") && !p.StartsWith(@"\\.\") && p[2] != '\\';
        }

        // \\서버 (공유 이름 없이 서버만)
        public static bool IsServerRoot(string p)
        {
            return IsUnc(p) && Regex.IsMatch(p, @"^\\\\[^\\/]+\\?$");
        }

        public static string Server(string p)
        {
            if (!IsUnc(p)) return null;
            string rest = p.Substring(2);
            int i = rest.IndexOf('\\');
            return i < 0 ? rest : rest.Substring(0, i);
        }

        // \\서버\공유 (공유 뿌리), 서버만이면 null
        public static string ShareRoot(string p)
        {
            if (!IsUnc(p)) return null;
            string[] parts = p.Substring(2).Split(new char[] { '\\' }, StringSplitOptions.RemoveEmptyEntries);
            return parts.Length >= 2 ? @"\\" + parts[0] + @"\" + parts[1] : null;
        }

        public static bool IsShareRoot(string p)
        {
            string r = ShareRoot(p);
            return r != null && string.Equals(r, p.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase);
        }

        // ---------- Win32 ----------
        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        struct SHARE_INFO_1
        {
            [MarshalAs(UnmanagedType.LPWStr)] public string netname;
            public uint type;
            [MarshalAs(UnmanagedType.LPWStr)] public string remark;
        }

        [DllImport("netapi32.dll", CharSet = CharSet.Unicode)]
        static extern int NetShareEnum(string server, int level, out IntPtr buf, int prefMax, out int read, out int total, ref int resume);

        [DllImport("netapi32.dll")]
        static extern int NetApiBufferFree(IntPtr buf);

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        class NETRESOURCE
        {
            public int dwScope, dwType, dwDisplayType, dwUsage;
            public string lpLocalName, lpRemoteName, lpComment, lpProvider;
        }

        [DllImport("mpr.dll", CharSet = CharSet.Unicode)]
        static extern int WNetAddConnection3(IntPtr owner, NETRESOURCE res, string password, string user, int flags);

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        static extern uint GetFileAttributes(string path);

        public class Share { public string Name, Remark, Path; }

        // 디스크 공유만 (관리 공유 C$·ADMIN$·IPC$는 뺌)
        public static List<Share> Shares(string server, out int err)
        {
            List<Share> l = new List<Share>();
            err = 0;
            if (!Native.IsWindows) { err = 50; return l; }
            IntPtr buf = IntPtr.Zero;
            int read, total, resume = 0;
            try
            {
                err = NetShareEnum(server, 1, out buf, -1, out read, out total, ref resume);
                if (err != 0 && err != 234) return l;
                err = 0;
                int size = Marshal.SizeOf(typeof(SHARE_INFO_1));
                for (int i = 0; i < read; i++)
                {
                    SHARE_INFO_1 si = (SHARE_INFO_1)Marshal.PtrToStructure(new IntPtr(buf.ToInt64() + (long)i * size), typeof(SHARE_INFO_1));
                    if ((si.type & 0xFF) != 0 || (si.type & 0x80000000) != 0) continue;
                    if (string.IsNullOrEmpty(si.netname) || si.netname.EndsWith("$")) continue;
                    Share s = new Share();
                    s.Name = si.netname; s.Remark = si.remark ?? ""; s.Path = @"\\" + server + @"\" + si.netname;
                    l.Add(s);
                }
            }
            catch (Exception ex) { Program.Log(ex); err = 50; }
            finally { if (buf != IntPtr.Zero) NetApiBufferFree(buf); }
            l.Sort(delegate (Share a, Share b) { return string.Compare(a.Name, b.Name, StringComparison.CurrentCultureIgnoreCase); });
            return l;
        }

        // 경로에 닿을 수 있는지 (0이면 됨, 아니면 Win32 오류 번호). 오래 걸릴 수 있어 백그라운드에서 부름
        public static int Probe(string p)
        {
            if (!Native.IsWindows) return System.IO.Directory.Exists(p) || System.IO.File.Exists(p) ? 0 : 3;
            if (IsServerRoot(p))
            {
                int err;
                Shares(Server(p), out err);
                return err;
            }
            uint a = GetFileAttributes(p);
            if (a != 0xFFFFFFFF) return 0;
            int e = Marshal.GetLastWin32Error();
            return e == 0 ? 3 : e;
        }

        public static bool IsFileAt(string p)
        {
            if (!Native.IsWindows) return System.IO.File.Exists(p);
            uint a = GetFileAttributes(p);
            return a != 0xFFFFFFFF && (a & 0x10) == 0;
        }

        // 로그인이 필요해서 막힌 오류인지
        public static bool NeedsLogin(int code)
        {
            switch (code)
            {
                case 5: case 86: case 1326: case 1327: case 1328: case 1329: case 1330: case 1331: case 1244: case 1385: case 2202: case 1907: case 1909:
                    return true;
            }
            return false;
        }

        // 윈도우 로그인 창을 띄워 서버에 연결 (드라이브 문자 없이). 0이면 성공, 1223이면 사용자가 취소
        public static int Connect(IntPtr owner, string uncPath, bool forcePrompt)
        {
            if (!Native.IsWindows) return 50;
            string target = ShareRoot(uncPath) ?? (@"\\" + Server(uncPath) + @"\IPC$");
            NETRESOURCE nr = new NETRESOURCE();
            nr.dwType = target.EndsWith("IPC$", StringComparison.OrdinalIgnoreCase) ? 0 : 1;   // RESOURCETYPE_ANY / DISK
            nr.lpRemoteName = target;
            int flags = 0x8 | (forcePrompt ? 0x10 : 0) | 0x4;   // CONNECT_INTERACTIVE | CONNECT_PROMPT | CONNECT_TEMPORARY
            try { return WNetAddConnection3(owner, nr, null, null, flags); }
            catch (Exception ex) { Program.Log(ex); return 50; }
        }

        public static string ErrorText(int code)
        {
            switch (code)
            {
                case 2: case 3: return "폴더를 찾을 수 없습니다.";
                case 5: return "접근 권한이 없습니다.";
                case 53: return "네트워크 경로를 찾을 수 없습니다. 서버 이름과 네트워크 연결(회사 망·VPN)을 확인해 주세요.";
                case 67: return "공유 이름을 찾을 수 없습니다. 서버 이름만 넣어(예: \\\\서버) 공유 목록에서 고르세요.";
                case 64: case 59: return "서버와 연결이 끊겼습니다. 잠시 뒤 다시 해 주세요.";
                case 1231: case 1232: return "서버에 닿을 수 없습니다. 네트워크 연결을 확인해 주세요.";
                case 1326: case 86: return "사용자 이름 또는 암호가 올바르지 않습니다.";
                case 1219: return "이 서버에 다른 사용자 이름으로 이미 연결되어 있습니다. 윈도우 탐색기에서 쓰던 연결을 끊거나 같은 계정으로 연결해 주세요.";
                case 1223: return "취소했습니다.";
                case 50: return "이 기능을 쓸 수 없습니다.";
                case 2250: return "연결되어 있지 않습니다.";
            }
            try { return new Win32Exception(code).Message + " (오류 " + code + ")"; }
            catch { return "오류 " + code; }
        }
    }
}
