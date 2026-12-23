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
[assembly: AssemblyVersion("1.5.0.0")]
[assembly: AssemblyFileVersion("1.5.0.0")]

namespace QuadPane
{
    static class Program
    {
        public const string AppName = "4분할 탐색기";
        public const string Version = "1.5.0";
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
            Application.Run(new MainForm(args));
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
}
