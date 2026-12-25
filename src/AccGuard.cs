using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows.Forms;

namespace QuadPane
{
    // 다른 프로그램(화면 읽기·번역·캡처·원격 도구 등)이 윈도우 접근성 기능(MSAA/UIA)으로
    // 이 앱 화면을 읽어 갈 때, 그 일을 이 앱의 화면 스레드에서 하지 않게 한다.
    //
    // 원래 WinForms는 WM_GETOBJECT에 답하며 접근성 개체를 화면 스레드 안에 만들어 넘겨준다.
    // 그러면 그 프로그램이 묻는 것마다 화면 스레드가 대신 처리하는데, 그 처리 중에
    // 다른 스레드·프로그램의 창에 SendMessage를 보내고 답을 못 받으면 화면이 통째로 멈춘다.
    // (v1.5.5 멈춤 기록: 화면 스레드 → OLEACC.dll → SendMessageW에서 멈춤)
    //
    // WM_GETOBJECT에 0을 돌려주면 윈도우가 묻는 쪽 프로그램 안에 기본 대리 개체를 만들어
    // 거기서 처리하므로, 무엇을 기다리든 그 프로그램이 기다리고 이 앱은 멈추지 않는다.
    static class AccGuard
    {
        const int WH_CBT = 5, HCBT_CREATEWND = 3;
        const int WM_GETOBJECT = 0x003D, WM_NCDESTROY = 0x0082;
        const int GWLP_WNDPROC = -4, GWL_STYLE = -16;
        const int OBJID_QUERYCLASSNAMEIDX = -12;   // 창 종류 번호만 묻는 것 — 원래대로 답한다
        const long WS_CHILD = 0x40000000L;
        const uint GA_ROOT = 2;

        delegate IntPtr HookProc(int code, IntPtr w, IntPtr l);
        delegate IntPtr WndProcD(IntPtr h, int msg, IntPtr w, IntPtr l);

        static HookProc hookProc;
        static IntPtr hook;
        static readonly WndProcD proc = Sub;
        static IntPtr procPtr;
        static uint uiTid;
        static readonly Dictionary<IntPtr, IntPtr> old = new Dictionary<IntPtr, IntPtr>();   // 화면 스레드에서만
        static readonly List<IntPtr> pending = new List<IntPtr>();                          // 화면 스레드에서만

        public static bool Active;
        public static volatile int Guarded, Refused;
        public static string Problem;

        // 화면 스레드(Main)에서 창을 만들기 전에 한 번
        public static void Install()
        {
            if (!Native.IsWindows) return;
            try
            {
                uiTid = GetCurrentThreadId();
                procPtr = Marshal.GetFunctionPointerForDelegate(proc);
                hookProc = Hook;
                hook = SetWindowsHookEx(WH_CBT, hookProc, IntPtr.Zero, uiTid);
                if (hook == IntPtr.Zero) { Problem = "후크 설치 실패 " + Marshal.GetLastWin32Error(); return; }
                Application.Idle += OnIdle;
                Active = true;
            }
            catch (Exception ex) { Problem = ex.Message; }
        }

        // 이 앱이 WM_GETOBJECT를 받으면 0을 돌려줄지 (시험용으로도 씀)
        public static bool Blocks(int msg, IntPtr l)
        {
            return msg == WM_GETOBJECT && unchecked((int)(long)l) != OBJID_QUERYCLASSNAMEIDX;
        }

        // 화면 스레드에서 창이 만들어질 때마다 — 여기서는 적어 두기만 (WinForms가 아직 창을 다 만들지 않았음)
        static IntPtr Hook(int code, IntPtr w, IntPtr l)
        {
            try { if (code == HCBT_CREATEWND && w != IntPtr.Zero) pending.Add(w); } catch { }
            return CallNextHookEx(hook, code, w, l);
        }

        // 메시지를 다 처리하고 한가해지면 새로 만든 창들에 덧씌운다
        static void OnIdle(object s, EventArgs e)
        {
            if (pending.Count == 0) return;
            IntPtr[] a = pending.ToArray();
            pending.Clear();
            HashSet<IntPtr> seen = new HashSet<IntPtr>();
            foreach (IntPtr h in a)
            {
                if (!seen.Add(h)) continue;
                try { Guard(h); } catch { }
            }
        }

        static void Guard(IntPtr h)
        {
            if (!IsWindow(h)) return;
            uint pid;
            if (GetWindowThreadProcessId(h, out pid) != uiTid) return;
            if (GetLong(h, GWLP_WNDPROC) == procPtr) return;
            // WinForms 창, 그리고 WinForms 창 안에 든 하위 창(웹 미리보기·미리보기 처리기·목록 머리글 등)만.
            // 메뉴·입력기·COM 창 같은 최상위 시스템 창은 건드리지 않는다.
            bool ok = NativeWindow.FromHandle(h) != null;
            if (!ok && ((long)GetLong(h, GWL_STYLE) & WS_CHILD) != 0)
            {
                IntPtr root = GetAncestor(h, GA_ROOT);
                ok = root != IntPtr.Zero && NativeWindow.FromHandle(root) != null;
            }
            if (!ok) return;
            IntPtr prev = SetLong(h, GWLP_WNDPROC, procPtr);
            if (prev == IntPtr.Zero) return;
            old[h] = prev;
            Guarded++;
        }

        static IntPtr Sub(IntPtr h, int msg, IntPtr w, IntPtr l)
        {
            IntPtr prev;
            old.TryGetValue(h, out prev);
            if (Blocks(msg, l)) { Refused++; return IntPtr.Zero; }
            if (prev == IntPtr.Zero) return DefWindowProcW(h, msg, w, l);
            if (msg == WM_NCDESTROY) old.Remove(h);
            return CallWindowProcW(prev, h, msg, w, l);
        }

        // 멈춤 기록용 (감시 스레드에서 부름): 막은 횟수와, 이 앱 창 안에 든 다른 스레드·프로그램의 창
        public static string Report()
        {
            StringBuilder sb = new StringBuilder();
            sb.Append("접근성 요청 막기: ").Append(Active ? "켜짐" : "꺼짐" + (Problem != null ? " (" + Problem + ")" : ""))
              .Append(", 보호한 창 ").Append(Guarded).Append("개, 화면 스레드 대신 묻는 쪽에서 처리하게 한 요청 ").Append(Refused).Append("번\r\n");
            try
            {
                uint me = (uint)Process.GetCurrentProcess().Id;
                List<IntPtr> tops = new List<IntPtr>();
                EnumWindows(delegate (IntPtr h, IntPtr p) { uint pid; GetWindowThreadProcessId(h, out pid); if (pid == me) tops.Add(h); return true; }, IntPtr.Zero);
                int n = 0;
                foreach (IntPtr top in tops)
                {
                    EnumChildWindows(top, delegate (IntPtr h, IntPtr p)
                    {
                        uint pid;
                        uint tid = GetWindowThreadProcessId(h, out pid);
                        if (tid == uiTid || n >= 20) return true;
                        n++;
                        StringBuilder cls = new StringBuilder(256);
                        GetClassName(h, cls, 256);
                        string who = pid == me ? "이 앱의 다른 스레드" : ProcName(pid);
                        sb.Append("   이 앱 창 안에 든 다른 창: '").Append(cls).Append("' — ").Append(who)
                          .Append(", 스레드 ").Append(tid).Append(IsHungAppWindow(h) ? ", 응답 없음" : "").Append("\r\n");
                        return true;
                    }, IntPtr.Zero);
                }
            }
            catch (Exception ex) { sb.Append("   (창 목록을 읽지 못함: ").Append(ex.Message).Append(")\r\n"); }
            return sb.ToString();
        }

        static string ProcName(uint pid)
        {
            try { return Process.GetProcessById((int)pid).ProcessName + ".exe (프로세스 " + pid + ")"; }
            catch { return "프로세스 " + pid; }
        }

        static IntPtr GetLong(IntPtr h, int i) { return IntPtr.Size == 8 ? GetWindowLongPtrW(h, i) : GetWindowLongW(h, i); }
        static IntPtr SetLong(IntPtr h, int i, IntPtr v) { return IntPtr.Size == 8 ? SetWindowLongPtrW(h, i, v) : SetWindowLongW(h, i, v); }

        delegate bool EnumProc(IntPtr h, IntPtr p);
        [DllImport("user32.dll", SetLastError = true)] static extern IntPtr SetWindowsHookEx(int id, HookProc fn, IntPtr mod, uint tid);
        [DllImport("user32.dll")] static extern IntPtr CallNextHookEx(IntPtr hook, int code, IntPtr w, IntPtr l);
        [DllImport("user32.dll")] static extern bool IsWindow(IntPtr h);
        [DllImport("user32.dll")] static extern bool IsHungAppWindow(IntPtr h);
        [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr h, out uint pid);
        [DllImport("user32.dll")] static extern IntPtr GetAncestor(IntPtr h, uint flags);
        [DllImport("user32.dll")] static extern IntPtr GetWindowLongPtrW(IntPtr h, int i);
        [DllImport("user32.dll")] static extern IntPtr GetWindowLongW(IntPtr h, int i);
        [DllImport("user32.dll")] static extern IntPtr SetWindowLongPtrW(IntPtr h, int i, IntPtr v);
        [DllImport("user32.dll")] static extern IntPtr SetWindowLongW(IntPtr h, int i, IntPtr v);
        [DllImport("user32.dll")] static extern IntPtr CallWindowProcW(IntPtr prev, IntPtr h, int msg, IntPtr w, IntPtr l);
        [DllImport("user32.dll")] static extern IntPtr DefWindowProcW(IntPtr h, int msg, IntPtr w, IntPtr l);
        [DllImport("user32.dll")] static extern bool EnumWindows(EnumProc fn, IntPtr p);
        [DllImport("user32.dll")] static extern bool EnumChildWindows(IntPtr parent, EnumProc fn, IntPtr p);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int GetClassName(IntPtr h, StringBuilder sb, int n);
        [DllImport("kernel32.dll")] static extern uint GetCurrentThreadId();
    }
}
