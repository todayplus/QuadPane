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
[assembly: AssemblyVersion("1.5.3.0")]
[assembly: AssemblyFileVersion("1.5.3.0")]

namespace QuadPane
{
    static class Program
    {
        public const string AppName = "4분할 탐색기";
        public const string Version = "1.5.3";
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
            Thread.VolatileWrite(ref beat, Environment.TickCount);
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
                    Write("화면 스레드가 멈춰 있는 곳 (" + gap / 1000 + "초째):\r\n" + UiStack());
                }
                else if (hung && gap < 2000)
                {
                    hung = false;
                    Write("다시 움직임 — 약 " + unchecked(last - hungFrom) / 1000 + "초 멈춰 있었음 (" + (what.Length > 0 ? what : "알 수 없음") + ")");
                }
            }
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
