using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;

namespace QuadPane
{
    // 화면이 오래 멈췄을 때, 이 프로그램 안 모든 스레드가 지금 어느 DLL의 어디쯤에 있는지 기록 (멈춤 원인 찾기용).
    // 스레드마다 아주 잠깐 세워 스택 메모리만 복사하고 바로 다시 움직인 뒤, 복사본에서 '돌아갈 주소'처럼 보이는 값을 찾아
    // DLL 이름과 가장 가까운 내보낸 함수 이름으로 바꿈 (기호 파일 없이 하는 근사치지만 위쪽 몇 줄은 실제 호출 순서와 거의 같음).
    static class HangDump
    {
        [DllImport("kernel32.dll")] static extern IntPtr OpenThread(uint access, bool inherit, uint tid);
        [DllImport("kernel32.dll")] static extern uint SuspendThread(IntPtr h);
        [DllImport("kernel32.dll")] static extern uint ResumeThread(IntPtr h);
        [DllImport("kernel32.dll")] static extern bool CloseHandle(IntPtr h);
        [DllImport("kernel32.dll")] static extern bool GetThreadContext(IntPtr h, IntPtr ctx);
        [DllImport("kernel32.dll")] static extern uint GetCurrentThreadId();
        [DllImport("kernel32.dll")] static extern IntPtr VirtualQuery(IntPtr addr, out MBI info, IntPtr len);
        [DllImport("kernel32.dll")] static extern IntPtr GetCurrentProcess();
        [DllImport("kernel32.dll")] static extern bool ReadProcessMemory(IntPtr proc, IntPtr addr, byte[] buf, IntPtr size, out IntPtr read);

        [StructLayout(LayoutKind.Sequential)]
        struct MBI { public IntPtr BaseAddress, AllocationBase; public uint AllocationProtect; public IntPtr RegionSize; public uint State, Protect, Type; }

        const uint THREAD_ACCESS = 0x0002 | 0x0008 | 0x0040;   // SUSPEND_RESUME | GET_CONTEXT | QUERY_INFORMATION
        const int MaxStack = 128 * 1024;

        static IntPtr ctxRaw, ctx;
        static byte[] buf = new byte[MaxStack];
        static bool ready;
        public static uint UiTid;
        static readonly Dictionary<uint, string> names = new Dictionary<uint, string>();

        // 시작할 때 한 번 (멈춘 뒤에 JIT·마샬링 준비 때문에 막히지 않도록 미리)
        public static void Prepare()
        {
            if (!Native.IsWindows) return;
            try
            {
                ctxRaw = Marshal.AllocHGlobal(4096 + 16);
                long a = ((long)ctxRaw + 15) & ~15L;
                ctx = (IntPtr)a;
                UiTid = GetCurrentThreadId();
                Name(UiTid, "화면");
                // P/Invoke 준비 (실패해도 되는 부름)
                CloseHandle(OpenThread(0, false, 0));
                SuspendThread(IntPtr.Zero); ResumeThread(IntPtr.Zero);
                GetThreadContext(IntPtr.Zero, ctx);
                MBI mi; VirtualQuery(ctx, out mi, (IntPtr)Marshal.SizeOf(typeof(MBI)));
                long sp; CopyStack(0, out sp, out sp);
                RuntimeHelpers.PrepareMethod(typeof(HangDump).GetMethod("CopyStack", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static).MethodHandle);
                new FinalizerTag();   // 다음 가비지 수집 때 정리 스레드 이름을 붙임
                ready = true;
            }
            catch { ready = false; }
        }

        // 지금 스레드에 이름 붙이기 (기록에 보일 이름)
        public static void NameThisThread(string name)
        {
            if (!Native.IsWindows) return;
            try { Name(GetCurrentThreadId(), name); } catch { }
        }

        static void Name(uint tid, string n) { lock (names) names[tid] = n; }

        // 스레드를 잠깐 세우고 스택 메모리를 buf로 복사 (복사한 바이트 수). 세운 동안에는 메모리 할당을 하지 않음
        static int CopyStack(uint tid, out long sp, out long ip)
        {
            sp = 0; ip = 0;
            if (tid == 0) return 0;
            IntPtr h = OpenThread(THREAD_ACCESS, false, tid);
            if (h == IntPtr.Zero) return 0;
            int n = 0;
            try
            {
                if (SuspendThread(h) == 0xFFFFFFFF) return 0;
                try
                {
                    bool x64 = IntPtr.Size == 8;
                    if (x64) Marshal.WriteInt32(ctx, 0x30, 0x00100001);   // CONTEXT_AMD64 | CONTEXT_CONTROL
                    else Marshal.WriteInt32(ctx, 0, 0x00010001);          // CONTEXT_i386 | CONTEXT_CONTROL
                    if (GetThreadContext(h, ctx))
                    {
                        if (x64) { sp = Marshal.ReadInt64(ctx, 0x98); ip = Marshal.ReadInt64(ctx, 0xF8); }
                        else { sp = (uint)Marshal.ReadInt32(ctx, 0xC4); ip = (uint)Marshal.ReadInt32(ctx, 0xB8); }
                        MBI mi;
                        if (sp != 0 && VirtualQuery((IntPtr)sp, out mi, (IntPtr)Marshal.SizeOf(typeof(MBI))) != IntPtr.Zero && mi.State == 0x1000)
                        {
                            long end = (long)mi.BaseAddress + (long)mi.RegionSize;
                            long len = Math.Min(end - sp, buf.Length);
                            if (len > 0) { Marshal.Copy((IntPtr)sp, buf, 0, (int)len); n = (int)len; }
                        }
                    }
                }
                finally { ResumeThread(h); }
            }
            finally { CloseHandle(h); }
            return n;
        }

        class Mod { public long Base, Size; public string Name; public List<KeyValuePair<long, string>> Exports; }

        class FinalizerTag
        {
            ~FinalizerTag() { NameThisThread("정리(.NET finalizer: 다 쓴 COM 객체를 놓는 곳)"); }
        }

        // 모든 스레드의 기록
        public static string Dump()
        {
            if (!ready) return "(DLL 흔적: 준비되지 않음)";
            StringBuilder sb = new StringBuilder();
            try
            {
                List<Mod> mods = Modules();
                uint me = GetCurrentThreadId();
                List<uint> tids = new List<uint>();
                foreach (ProcessThread t in Process.GetCurrentProcess().Threads) tids.Add((uint)t.Id);
                // 화면 스레드 먼저
                tids.Remove(UiTid); tids.Insert(0, UiTid);
                foreach (uint tid in tids)
                {
                    if (tid == me) continue;
                    long sp, ip;
                    int n = CopyStack(tid, out sp, out ip);
                    if (n == 0) continue;
                    string nm;
                    lock (names) names.TryGetValue(tid, out nm);
                    List<string> frames = Frames(mods, n, ip, tid == UiTid ? 40 : 14);
                    // 할 일 없이 기다리는 흔한 스레드는 한 줄로
                    sb.Append("   스레드 ").Append(tid).Append(nm != null ? " (" + nm + ")" : "").Append(": ");
                    if (tid == UiTid) { sb.Append("\r\n"); foreach (string f in frames) sb.Append("      ").Append(f).Append("\r\n"); }
                    else sb.Append(string.Join(" ← ", frames.ToArray())).Append("\r\n");
                }
            }
            catch (Exception ex) { sb.Append("(DLL 흔적을 읽다 오류: ").Append(ex.Message).Append(")\r\n"); }
            return sb.ToString();
        }

        static List<Mod> Modules()
        {
            List<Mod> l = new List<Mod>();
            foreach (ProcessModule m in Process.GetCurrentProcess().Modules)
            {
                try { l.Add(new Mod { Base = (long)m.BaseAddress, Size = m.ModuleMemorySize, Name = m.ModuleName }); } catch { }
            }
            l.Sort(delegate (Mod a, Mod b) { return a.Base.CompareTo(b.Base); });
            return l;
        }

        static Mod Find(List<Mod> mods, long a)
        {
            int lo = 0, hi = mods.Count - 1;
            while (lo <= hi)
            {
                int mid = (lo + hi) / 2;
                Mod m = mods[mid];
                if (a < m.Base) hi = mid - 1;
                else if (a >= m.Base + m.Size) lo = mid + 1;
                else return m;
            }
            return null;
        }

        static bool Exec(long a)
        {
            MBI mi;
            if (VirtualQuery((IntPtr)a, out mi, (IntPtr)Marshal.SizeOf(typeof(MBI))) == IntPtr.Zero) return false;
            return mi.State == 0x1000 && (mi.Protect & 0xF0) != 0;   // PAGE_EXECUTE*
        }

        static readonly byte[] code = new byte[8];

        // 바로 앞이 call 명령인가 (돌아갈 주소처럼 보이는가). 메모리는 ReadProcessMemory로 읽어 못 읽는 곳이어도 죽지 않게
        static bool AfterCall(long v)
        {
            try
            {
                if (!Exec(v - 1)) return false;
                IntPtr got;
                if (!ReadProcessMemory(GetCurrentProcess(), (IntPtr)(v - 8), code, (IntPtr)8, out got) || (long)got != 8) return false;
                // code[0..7] = v-8 .. v-1
                if (code[3] == 0xE8) return true;                                       // call rel32
                if (code[2] == 0xFF && code[3] == 0x15) return true;                    // call [rip+disp32]
                byte b2 = code[6], b1 = code[7];
                if (b2 == 0xFF && b1 >= 0xD0 && b1 <= 0xD7) return true;               // call reg
                if (code[5] == 0xFF && b2 >= 0x50 && b2 <= 0x57) return true;          // call [reg+disp8]
                if (code[2] == 0xFF && code[3] >= 0x90 && code[3] <= 0x97) return true; // call [reg+disp32]
                if (code[5] == 0xFF && b2 == 0x14) return true;                         // call [reg*s+...]
                if (code[4] == 0xFF && code[5] == 0x54) return true;                    // call [reg*s+disp8]
                return false;
            }
            catch { return false; }
        }

        static List<string> Frames(List<Mod> mods, int n, long ip, int max)
        {
            List<string> l = new List<string>();
            l.Add(Where(mods, ip) + " (지금)");
            int step = IntPtr.Size;
            for (int o = 0; o + step <= n && l.Count < max; o += step)
            {
                long v = step == 8 ? BitConverter.ToInt64(buf, o) : (uint)BitConverter.ToInt32(buf, o);
                if (v < 0x10000) continue;
                Mod m = Find(mods, v);
                if (m == null) continue;
                if (!AfterCall(v)) continue;
                string w = Where(mods, v);
                if (l.Count > 0 && l[l.Count - 1] == w) continue;
                l.Add(w);
            }
            return l;
        }

        static string Where(List<Mod> mods, long a)
        {
            Mod m = Find(mods, a);
            if (m == null) return "0x" + a.ToString("X");
            if (m.Exports == null) m.Exports = Exports(m.Base);
            long rva = a - m.Base;
            string best = null; long bestRva = 0;
            List<KeyValuePair<long, string>> ex = m.Exports;
            int lo = 0, hi = ex.Count - 1;
            while (lo <= hi)
            {
                int mid = (lo + hi) / 2;
                if (ex[mid].Key <= rva) { best = ex[mid].Value; bestRva = ex[mid].Key; lo = mid + 1; }
                else hi = mid - 1;
            }
            if (best != null && rva - bestRva < 0x4000) return m.Name + "!" + best + "+0x" + (rva - bestRva).ToString("X");
            return m.Name + "+0x" + rva.ToString("X");
        }

        // DLL의 내보낸 함수 목록 (메모리에 올라온 PE 머리에서 읽음). 모두 ReadProcessMemory로 읽어 잘못된 곳이어도 죽지 않게
        static readonly byte[] rb = new byte[260];

        static bool Rd(long a, int n)
        {
            IntPtr got;
            return ReadProcessMemory(GetCurrentProcess(), (IntPtr)a, rb, (IntPtr)n, out got) && (long)got == n;
        }

        static int R32(long a) { return Rd(a, 4) ? BitConverter.ToInt32(rb, 0) : 0; }
        static int R16(long a) { return Rd(a, 2) ? BitConverter.ToUInt16(rb, 0) : 0; }

        static string RStr(long a)
        {
            if (!Rd(a, 1)) return null;
            int n = 0;
            for (int k = 128; k >= 1; k /= 2) if (Rd(a, k)) { n = k; break; }
            int len = 0;
            while (len < n && rb[len] != 0) len++;
            return Encoding.ASCII.GetString(rb, 0, len);
        }

        static List<KeyValuePair<long, string>> Exports(long b)
        {
            List<KeyValuePair<long, string>> l = new List<KeyValuePair<long, string>>();
            try
            {
                if (R16(b) != 0x5A4D) return l;
                int nt = R32(b + 0x3C);
                if (nt <= 0 || nt > 0x1000) return l;
                int opt = nt + 0x18;
                int magic = R16(b + opt);
                int dd = opt + (magic == 0x20B ? 0x70 : 0x60);
                int expRva = R32(b + dd);
                if (expRva <= 0) return l;
                int nNames = R32(b + expRva + 0x18);
                int funcs = R32(b + expRva + 0x1C);
                int namesRva = R32(b + expRva + 0x20);
                int ords = R32(b + expRva + 0x24);
                for (int i = 0; i < nNames && i < 20000; i++)
                {
                    int nameRva = R32(b + namesRva + i * 4);
                    int ord = R16(b + ords + i * 2);
                    int fRva = R32(b + funcs + ord * 4);
                    string name = nameRva > 0 ? RStr(b + nameRva) : null;
                    if (name != null && fRva > 0) l.Add(new KeyValuePair<long, string>(fRva, name));
                }
                l.Sort(delegate (KeyValuePair<long, string> x, KeyValuePair<long, string> y) { return x.Key.CompareTo(y.Key); });
            }
            catch { }
            return l;
        }
    }
}
