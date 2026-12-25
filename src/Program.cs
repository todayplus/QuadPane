using System;
using System.IO;
using System.Reflection;
using System.Threading;
using System.Windows.Forms;

[assembly: AssemblyTitle("4분할 탐색기")]
[assembly: AssemblyDescription("4분할 창·탭·미리보기 파일 탐색기")]
[assembly: AssemblyProduct("4분할 탐색기 (QuadPane)")]
[assembly: AssemblyCompany("jkwoo")]
[assembly: AssemblyCopyright("© 2026 jkwoo")]
[assembly: AssemblyVersion("1.5.6.0")]
[assembly: AssemblyFileVersion("1.5.6.0")]

namespace QuadPane
{
    static class Program
    {
        public const string AppName = "4분할 탐색기";
        public const string Version = "1.5.6";
        public static SynchronizationContext UiContext;
        public static string RestartExe;   // 업데이트 뒤 '지금 다시 시작'을 고르면 끝난 뒤 이 파일을 실행

        [STAThread]
        static void Main(string[] args)
        {
            if (Native.IsWindows) { try { Native.SetProcessDPIAware(); } catch { } }
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            Application.SetUnhandledExceptionMode(UnhandledExceptionMode.CatchException);
            Application.ThreadException += delegate (object s, ThreadExceptionEventArgs e) { Report(e.Exception); };
            AppDomain.CurrentDomain.UnhandledException += delegate (object s, UnhandledExceptionEventArgs e) { Log(e.ExceptionObject as Exception); };
            SynchronizationContext.SetSynchronizationContext(new WindowsFormsSynchronizationContext());
            UiContext = SynchronizationContext.Current;
            AccGuard.Install();   // 창을 만들기 전에 (다른 프로그램의 접근성 요청을 화면 스레드에서 처리하지 않게)
            Ui.Init();
            HtmlView.SetFeatures();
            AppSettings.Load();
            Ui.ApplyFontSettings();
            ExtApps.EnsureDefaults();
            FileOps.BeforeChange += PreviewRegistry.ReleaseAll;
            System.Threading.ThreadPool.QueueUserWorkItem(delegate { PreviewTemp.CleanOld(); });
            System.Threading.ThreadPool.QueueUserWorkItem(delegate { Thread.Sleep(5000); Updater.CleanOld(); });
            MainForm main = new MainForm(args);
            UiWatch.Start();
            Application.Run(main);
            PreviewTemp.CleanMine();
            if (RestartExe != null)
                try { System.Diagnostics.Process.Start(RestartExe); } catch (Exception ex) { Log(ex); }
        }

        // 화면 스레드에서 실행
        public static void Post(Action a)
        {
            SynchronizationContext c = UiContext;
            if (c == null) return;
            try
            {
                c.Post(delegate (object o)
                {
                    try { a(); } catch (Exception ex) { Report(ex); }
                }, null);
            }
            catch { }
        }

        static void Report(Exception ex)
        {
            Log(ex);
            try
            {
                MessageBox.Show("오류가 생겼지만 계속 사용할 수 있습니다.\n\n" + (ex == null ? "" : ex.Message) +
                    "\n\n자세한 내용: " + Path.Combine(AppSettings.DataDir ?? "", "error.log"), AppName, MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
            catch { }
        }

        public static void Log(Exception ex)
        {
            if (ex == null) return;
            try
            {
                string dir = AppSettings.DataDir;
                if (string.IsNullOrEmpty(dir)) return;
                string f = Path.Combine(dir, "error.log");
                if (File.Exists(f) && new FileInfo(f).Length > 1024 * 1024) File.Delete(f);
                File.AppendAllText(f, DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") + " v" + Version + "\r\n" + ex + "\r\n\r\n");
            }
            catch { }
        }

        // 멈춤 기록·오류 기록 중 있는 것 (도움말 메뉴에서 엶)
        public static string ProblemLog()
        {
            string dir = AppSettings.DataDir ?? "";
            string h = Path.Combine(dir, "hang.log"), e = Path.Combine(dir, "error.log");
            if (File.Exists(h)) return h;
            if (File.Exists(e)) return e;
            return null;
        }

        public static System.Drawing.Icon AppIcon()
        {
            try
            {
                using (Stream s = Assembly.GetExecutingAssembly().GetManifestResourceStream("QuadPane.app.ico"))
                    if (s != null) return new System.Drawing.Icon(s);
            }
            catch { }
            return null;
        }
    }

    // 화면이 멈추면(제목 표시줄의 '응답 없음') 마지막으로 하던 일을 설정 폴더의 hang.log에 남김.
    // 화면 스레드가 0.5초마다 신호를 남기고, 따로 도는 스레드가 6초 넘게 신호가 없으면 기록함.
    static class UiWatch
    {
        static int beat;
        static Thread uiThread;
        // 화면 스레드가 마지막으로 꺼낸 메시지 (DispatchMessage 안에서 멈췄을 때 어느 창의 무슨 메시지인지)
        static IntPtr lastHwnd, lastW, lastL;
        static int lastMsg;

        class MsgSpy : IMessageFilter
        {
            public bool PreFilterMessage(ref Message m)
            {
                lastHwnd = m.HWnd; lastMsg = m.Msg; lastW = m.WParam; lastL = m.LParam;
                return false;
            }
        }
        static volatile string doing = "";
        static int doingAt;
        static System.Windows.Forms.Timer timer;

        public static void Doing(string what)
        {
            doing = what ?? "";
            Thread.VolatileWrite(ref doingAt, Environment.TickCount);
        }

        public static void Start()
        {
            uiThread = Thread.CurrentThread;
            HangDump.Prepare();
            Thread.VolatileWrite(ref beat, Environment.TickCount);
            try { Application.AddMessageFilter(new MsgSpy()); } catch { }
            timer = new System.Windows.Forms.Timer();
            timer.Interval = 500;
            timer.Tick += delegate { Thread.VolatileWrite(ref beat, Environment.TickCount); };
            timer.Start();
            Thread w = new Thread(Watch);
            w.IsBackground = true;
            w.Name = "QuadPane 멈춤 감시";
            w.Start();
        }

        static void Watch()
        {
            bool hung = false, traced = false;
            int hungFrom = 0;
            string what = "";
            while (true)
            {
                Thread.Sleep(1000);
                int now = Environment.TickCount;
                int last = Thread.VolatileRead(ref beat);
                int gap = unchecked(now - last);
                if (!hung && gap > 6000)
                {
                    hung = true;
                    hungFrom = last;
                    int ago = unchecked(now - Thread.VolatileRead(ref doingAt)) / 1000;
                    what = doing;
                    Write("화면 멈춤 (" + gap / 1000 + "초째) — 마지막으로 하던 일(" + ago + "초 전 시작): " + (what.Length > 0 ? what : "알 수 없음"));
                    traced = false;
                }
                else if (hung && !traced && gap > 12000)
                {
                    // 12초가 넘도록 풀리지 않으면 화면 스레드가 지금 어느 코드에 멈춰 있는지 한 번 기록
                    traced = true;
                    IntPtr h = lastHwnd, w = lastW, l = lastL; int msg = lastMsg;
                    string icon = IconLoader.Current;
                    string st = UiStack();
                    if (!st.EndsWith("\n")) st += "\r\n";
                    Write("화면 스레드가 멈춰 있는 곳 (" + gap / 1000 + "초째):\r\n" + st
                        + "   마지막으로 꺼낸 메시지: " + MsgText(msg) + " → 창 0x" + h.ToString("X") + "\r\n"
                        + (icon != null ? "   아이콘 읽는 중: " + icon + " (" + unchecked(Environment.TickCount - Thread.VolatileRead(ref IconLoader.CurrentSince)) / 1000 + "초째)\r\n" : ""));
                    // 창 종류·창 프로시저가 든 DLL (모듈 이름을 읽다 막힐 수 있어 따로 스레드에서, 3초까지만 기다림)
                    string more = null;
                    Thread t = new Thread(delegate () { more = WindowInfo(h, msg, l) + "\r\n   " + AccGuard.Report().TrimEnd(); });
                    t.IsBackground = true;
                    t.Start();
                    if (!t.Join(3000)) more = "(창 정보를 읽다 막힘)";
                    Write("   " + more);
                    // 모든 스레드가 지금 어느 DLL에 있는지 (화면 스레드를 부른 쪽과 화면 스레드가 막힌 곳)
                    string dump = null;
                    Thread d = new Thread(delegate () { dump = HangDump.Dump(); });
                    d.IsBackground = true;
                    d.Start();
                    if (!d.Join(15000)) dump = "(DLL 흔적을 읽다 막힘)";
                    Write("스레드별 DLL 흔적 (위가 지금, 아래로 갈수록 부른 쪽):\r\n" + dump);
                }
                else if (hung && gap < 2000)
                {
                    hung = false;
                    Write("다시 움직임 — 약 " + unchecked(last - hungFrom) / 1000 + "초 멈춰 있었음 (" + (what.Length > 0 ? what : "알 수 없음") + ")");
                }
            }
        }

        static string MsgText(int m)
        {
            string n;
            switch (m)
            {
                case 0x000F: n = "WM_PAINT"; break;
                case 0x0113: n = "WM_TIMER"; break;
                case 0x0118: n = "WM_SYSTIMER"; break;
                case 0x0200: n = "WM_MOUSEMOVE"; break;
                case 0x0201: n = "WM_LBUTTONDOWN"; break;
                case 0x0202: n = "WM_LBUTTONUP"; break;
                case 0x0204: n = "WM_RBUTTONDOWN"; break;
                case 0x0205: n = "WM_RBUTTONUP"; break;
                case 0x02A1: n = "WM_MOUSEHOVER"; break;
                case 0x02A3: n = "WM_MOUSELEAVE"; break;
                case 0x0100: n = "WM_KEYDOWN"; break;
                case 0x0101: n = "WM_KEYUP"; break;
                case 0x0010: n = "WM_CLOSE"; break;
                case 0x0012: n = "WM_QUIT"; break;
                default: n = m >= 0xC000 && m <= 0xFFFF ? "등록 메시지" : m >= 0x400 && m < 0x8000 ? "WM_USER+" + (m - 0x400) : ""; break;
            }
            return "0x" + m.ToString("X4") + (n.Length > 0 ? " " + n : "");
        }

        [System.Runtime.InteropServices.DllImport("user32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode)]
        static extern int GetClassName(IntPtr h, System.Text.StringBuilder sb, int n);
        [System.Runtime.InteropServices.DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")]
        static extern IntPtr GetWindowLongPtr64(IntPtr h, int i);
        [System.Runtime.InteropServices.DllImport("user32.dll", EntryPoint = "GetWindowLongW")]
        static extern IntPtr GetWindowLong32(IntPtr h, int i);
        [System.Runtime.InteropServices.DllImport("user32.dll")]
        static extern uint GetWindowThreadProcessId(IntPtr h, out uint pid);
        [System.Runtime.InteropServices.DllImport("kernel32.dll")]
        static extern IntPtr VirtualQuery(IntPtr addr, out MBI info, IntPtr len);
        [System.Runtime.InteropServices.DllImport("kernel32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode)]
        static extern uint GetModuleFileName(IntPtr mod, System.Text.StringBuilder sb, uint n);
        [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)]
        struct MBI { public IntPtr BaseAddress, AllocationBase; public uint AllocationProtect; public IntPtr RegionSize; public uint State, Protect, Type; }

        // 주소가 든 DLL 이름 (+위치)
        static string ModuleOf(IntPtr addr)
        {
            if (addr == IntPtr.Zero) return "없음";
            MBI mi;
            if (VirtualQuery(addr, out mi, (IntPtr)System.Runtime.InteropServices.Marshal.SizeOf(typeof(MBI))) == IntPtr.Zero || mi.AllocationBase == IntPtr.Zero)
                return "0x" + addr.ToString("X") + " (모듈 아님)";
            System.Text.StringBuilder sb = new System.Text.StringBuilder(520);
            if (GetModuleFileName(mi.AllocationBase, sb, 520) == 0) return "0x" + addr.ToString("X") + " (모듈 아님)";
            return Path.GetFileName(sb.ToString()) + "+0x" + ((long)addr - (long)mi.AllocationBase).ToString("X");
        }

        static string WindowInfo(IntPtr h, int msg, IntPtr l)
        {
            try
            {
                if (h == IntPtr.Zero)
                    return "창 없는 메시지" + (msg == 0x0113 && l != IntPtr.Zero ? ", 타이머 콜백: " + ModuleOf(l) : "");
                System.Text.StringBuilder cls = new System.Text.StringBuilder(256);
                GetClassName(h, cls, 256);
                IntPtr proc = IntPtr.Size == 8 ? GetWindowLongPtr64(h, -4) : GetWindowLong32(h, -4);   // GWLP_WNDPROC
                uint pid;
                uint tid = GetWindowThreadProcessId(h, out pid);
                string s = "창 종류: '" + cls + "', 창 프로시저: " + ModuleOf(proc) + ", 창 스레드 " + tid;
                if (msg == 0x0113 && l != IntPtr.Zero) s += ", 타이머 콜백: " + ModuleOf(l);
                return s;
            }
            catch (Exception ex) { return "(창 정보를 읽지 못함: " + ex.Message + ")"; }
        }

        // 화면 스레드의 지금 호출 스택 (잠깐 멈춰 세우고 읽은 뒤 바로 다시 움직임)
        static string UiStack()
        {
            Thread t = uiThread;
            if (t == null) return "(화면 스레드를 모름)";
            try
            {
#pragma warning disable 618
                t.Suspend();
                try { return new System.Diagnostics.StackTrace(t, false).ToString(); }
                finally { t.Resume(); }
#pragma warning restore 618
            }
            catch (Exception ex) { return "(스택을 읽지 못함: " + ex.Message + ")"; }
        }

        static void Write(string line)
        {
            try
            {
                string dir = AppSettings.DataDir;
                if (string.IsNullOrEmpty(dir)) return;
                string f = Path.Combine(dir, "hang.log");
                if (File.Exists(f) && new FileInfo(f).Length > 512 * 1024) File.Delete(f);
                File.AppendAllText(f, DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") + " v" + Program.Version + "  " + line + "\r\n");
            }
            catch { }
        }
    }
}
