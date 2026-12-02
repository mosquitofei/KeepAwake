// 保持唤醒 (Keep awake) — a small tray application that keeps this Windows computer awake.
//
// It holds SetThreadExecutionState(ES_CONTINUOUS | ES_SYSTEM_REQUIRED | ES_DISPLAY_REQUIRED)
// on a dedicated worker thread, so the system does not sleep and the display stays on.
// On an interval it also moves the pointer one pixel and back, which resets the idle
// timers that screensavers and policy-defined inactivity locks use.
//
// Built with the in-box C# 5 compiler (no SDK, no packages): see build.ps1.

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Globalization;
using System.IO;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Windows.Forms;
using Microsoft.Win32;

namespace KeepAwake
{
    internal static class Native
    {
        public const uint ES_CONTINUOUS = 0x80000000;
        public const uint ES_SYSTEM_REQUIRED = 0x00000001;
        public const uint ES_DISPLAY_REQUIRED = 0x00000002;
        public const uint MOUSEEVENTF_MOVE = 0x0001;

        [DllImport("kernel32.dll", SetLastError = true)]
        public static extern uint SetThreadExecutionState(uint flags);

        [DllImport("user32.dll")]
        public static extern void mouse_event(uint flags, int dx, int dy, uint data, UIntPtr extra);

        [DllImport("kernel32.dll")]
        public static extern bool AttachConsole(int processId);

        [DllImport("user32.dll")]
        public static extern bool SetProcessDPIAware();

        [DllImport("user32.dll", SetLastError = true)]
        public static extern bool DestroyIcon(IntPtr icon);

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        public static extern int RegisterWindowMessage(string message);
    }

    /// <summary>One immutable view of the wake state for the UI and the CLI.</summary>
    internal sealed class AwakeState
    {
        public readonly bool Active;
        public readonly DateTime StartedAt;
        public readonly DateTime? ExpiresAt;
        public readonly int JiggleSeconds;
        public readonly string Error;
        public readonly long Jiggles;

        public AwakeState(bool active, DateTime startedAt, DateTime? expiresAt, int jiggleSeconds, string error, long jiggles)
        {
            Active = active;
            StartedAt = startedAt;
            ExpiresAt = expiresAt;
            JiggleSeconds = jiggleSeconds;
            Error = error;
            Jiggles = jiggles;
        }
    }

    /// <summary>
    /// Owns the worker thread that holds the execution state. The state belongs to the
    /// thread that requested it, so one run per session object; stopping joins that thread.
    /// </summary>
    internal sealed class AwakeEngine
    {
        private sealed class Session
        {
            public Thread Worker;
            public ManualResetEventSlim Finished;
            public ManualResetEventSlim Ready;
            public volatile bool Stopping;
            public DateTime StartedAt;
            public DateTime? ExpiresAt;
            public int JiggleSeconds;
            public long Jiggles;
            public string Error;
        }

        private readonly object gate = new object();
        private Session current;

        /// <summary>Raised from the worker thread whenever the run ends on its own.</summary>
        public Action Changed;

        public bool Active
        {
            get
            {
                Session session;
                lock (gate) { session = current; }
                return session != null && !session.Finished.IsSet;
            }
        }

        public AwakeState Snapshot()
        {
            Session session;
            lock (gate) { session = current; }
            if (session == null) return new AwakeState(false, DateTime.MinValue, null, 0, null, 0);
            bool active = !session.Finished.IsSet;
            if (!active) return new AwakeState(false, session.StartedAt, session.ExpiresAt, session.JiggleSeconds, session.Error, session.Jiggles);
            return new AwakeState(true, session.StartedAt, session.ExpiresAt, session.JiggleSeconds, session.Error, session.Jiggles);
        }

        /// <summary>
        /// Start keeping the machine awake. A run that is already active is replaced.
        /// </summary>
        /// <param name="minutes">Auto-stop delay; 0 keeps it on until stopped.</param>
        /// <param name="jiggleSeconds">Pointer jiggle interval; 0 disables simulated input.</param>
        /// <param name="failure">Why the start failed, when it did.</param>
        /// <returns>whether the execution state is held.</returns>
        public bool Start(int minutes, int jiggleSeconds, out string failure)
        {
            failure = null;
            Stop();
            Session session = new Session();
            session.StartedAt = DateTime.Now;
            session.ExpiresAt = minutes > 0 ? (DateTime?)session.StartedAt.AddMinutes(minutes) : null;
            session.JiggleSeconds = Math.Max(0, jiggleSeconds);
            session.Finished = new ManualResetEventSlim(false);
            session.Ready = new ManualResetEventSlim(false);
            session.Worker = new Thread(delegate() { Loop(session); });
            session.Worker.IsBackground = true;
            session.Worker.Name = "keep-awake";
            session.Worker.Priority = ThreadPriority.BelowNormal;
            lock (gate) { current = session; }
            session.Worker.Start();
            if (!session.Ready.Wait(3000))
            {
                session.Stopping = true;
                session.Finished.Wait(3000);
                failure = "启动超时：辅助线程没有在 3 秒内持有唤醒状态";
                Clear(session);
                return false;
            }
            if (session.Error != null)
            {
                failure = session.Error;
                Clear(session);
                return false;
            }
            return true;
        }

        /// <summary>Stop the worker and release the execution state.</summary>
        public void Stop()
        {
            Session session = null;
            lock (gate)
            {
                session = current;
                current = null;
            }
            if (session == null) return;
            if (!session.Finished.IsSet)
            {
                session.Stopping = true;
                session.Finished.Wait(4000);
            }
        }

        private void Clear(Session session)
        {
            lock (gate)
            {
                if (current == session) current = null;
            }
        }

        private void Loop(Session session)
        {
            try
            {
                uint flags = Native.ES_CONTINUOUS | Native.ES_SYSTEM_REQUIRED | Native.ES_DISPLAY_REQUIRED;
                if (Native.SetThreadExecutionState(flags) == 0)
                {
                    session.Error = "SetThreadExecutionState 调用失败，系统可能拒绝保持唤醒";
                    return;
                }
                session.Ready.Set();
                DateTime nextJiggle = session.JiggleSeconds > 0
                    ? DateTime.Now.AddSeconds(session.JiggleSeconds)
                    : DateTime.MaxValue;
                while (!session.Stopping)
                {
                    Thread.Sleep(500);
                    if (session.Stopping) break;
                    if (session.ExpiresAt.HasValue && DateTime.Now >= session.ExpiresAt.Value) break;
                    if (nextJiggle != DateTime.MaxValue && DateTime.Now >= nextJiggle)
                    {
                        Native.mouse_event(Native.MOUSEEVENTF_MOVE, 1, 0, 0, UIntPtr.Zero);
                        Native.mouse_event(Native.MOUSEEVENTF_MOVE, -1, 0, 0, UIntPtr.Zero);
                        session.Jiggles++;
                        nextJiggle = DateTime.Now.AddSeconds(session.JiggleSeconds);
                    }
                }
            }
            catch (Exception error)
            {
                session.Error = error.Message;
            }
            finally
            {
                // Clear this thread's continuous request before it exits.
                Native.SetThreadExecutionState(Native.ES_CONTINUOUS);
                session.Ready.Set();
                session.Finished.Set();
                Action changed = Changed;
                if (changed != null)
                {
                    try { changed(); }
                    catch (Exception) { }
                }
            }
        }
    }

    /// <summary>Persisted user choices under %APPDATA%\KeepAwake\settings.txt.</summary>
    internal sealed class AppSettings
    {
        public int DurationMinutes = 0;
        public bool Jiggle = true;
        public int JiggleSeconds = 60;
        public bool AutoStart = false;

        private static string resolvedPath;

        /// <summary>
        /// The first writable settings location: KEEPAWAKE_HOME when set, then
        /// %APPDATA%\KeepAwake, then the folder holding the executable (portable use).
        /// </summary>
        private static string FilePath
        {
            get
            {
                if (resolvedPath != null) return resolvedPath;
                string custom = Environment.GetEnvironmentVariable("KEEPAWAKE_HOME");
                if (custom != null && custom.Trim().Length > 0)
                {
                    resolvedPath = Path.Combine(custom.Trim(), "settings.txt");
                    return resolvedPath;
                }
                string roaming = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "KeepAwake");
                if (IsWritableDirectory(roaming))
                {
                    resolvedPath = Path.Combine(roaming, "settings.txt");
                    return resolvedPath;
                }
                string besideExe = Path.GetDirectoryName(Application.ExecutablePath);
                resolvedPath = Path.Combine(besideExe, "settings.txt");
                return resolvedPath;
            }
        }

        private static bool IsWritableDirectory(string directory)
        {
            try
            {
                Directory.CreateDirectory(directory);
                string probe = Path.Combine(directory, ".write-test");
                File.WriteAllText(probe, "x");
                File.Delete(probe);
                return true;
            }
            catch (Exception)
            {
                return false;
            }
        }

        /// <summary>The directory that holds the settings file.</summary>
        public static string SettingsDirectory
        {
            get { return Path.GetDirectoryName(FilePath); }
        }

        /// <summary>Append one diagnostic line beside the settings file.</summary>
        public static void Log(string message)
        {
            try
            {
                string directory = SettingsDirectory;
                if (!Directory.Exists(directory)) Directory.CreateDirectory(directory);
                File.AppendAllText(Path.Combine(directory, "tray.log"),
                    DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture) + " " + message + "\r\n",
                    Encoding.UTF8);
            }
            catch (Exception) { }
        }

        public static AppSettings Load()
        {
            AppSettings settings = new AppSettings();
            try
            {
                if (!File.Exists(FilePath)) return settings;
                string[] lines = File.ReadAllLines(FilePath, Encoding.UTF8);
                foreach (string raw in lines)
                {
                    string line = raw.Trim();
                    if (line.Length == 0 || line.StartsWith("#", StringComparison.Ordinal)) continue;
                    int split = line.IndexOf('=');
                    if (split <= 0) continue;
                    string key = line.Substring(0, split).Trim();
                    string value = line.Substring(split + 1).Trim();
                    int number;
                    switch (key)
                    {
                        case "duration":
                            if (int.TryParse(value, out number)) settings.DurationMinutes = number;
                            break;
                        case "jiggle":
                            settings.Jiggle = value == "1" || value.Equals("true", StringComparison.OrdinalIgnoreCase);
                            break;
                        case "jiggleSeconds":
                            if (int.TryParse(value, out number)) settings.JiggleSeconds = number;
                            break;
                        case "autoStart":
                            settings.AutoStart = value == "1" || value.Equals("true", StringComparison.OrdinalIgnoreCase);
                            break;
                    }
                }
            }
            catch (Exception) { }
            return settings;
        }

        public void Save()
        {
            try
            {
                string dir = Path.GetDirectoryName(FilePath);
                if (!Directory.Exists(dir)) Directory.CreateDirectory(dir);
                List<string> lines = new List<string>();
                lines.Add("# KeepAwake settings");
                lines.Add("duration=" + DurationMinutes.ToString(CultureInfo.InvariantCulture));
                lines.Add("jiggle=" + (Jiggle ? "1" : "0"));
                lines.Add("jiggleSeconds=" + JiggleSeconds.ToString(CultureInfo.InvariantCulture));
                lines.Add("autoStart=" + (AutoStart ? "1" : "0"));
                File.WriteAllLines(FilePath, lines.ToArray(), Encoding.UTF8);
            }
            catch (Exception error)
            {
                Console.Error.WriteLine("save failed for " + FilePath + ": " + error.Message);
            }
        }
    }

    /// <summary>Shared facts for the GUI and the command line.</summary>
    internal static class AppInfo
    {
        public const string Title = "保持唤醒";
        public const string MutexName = "Local\\KeepAwake.SingleInstance";
        public const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
        public const string RunValue = "KeepAwake";

        public static string PipeName
        {
            get
            {
                string user = Environment.UserName;
                StringBuilder safe = new StringBuilder();
                foreach (char c in user)
                {
                    safe.Append(char.IsLetterOrDigit(c) || c == '-' || c == '_' ? c : '_');
                }
                return "KeepAwake." + safe;
            }
        }

        public static string Usage
        {
            get
            {
                return "保持唤醒 (KeepAwake)\r\n"
                    + "\r\n"
                    + "  KeepAwake.exe                  打开主窗口（托盘常驻）\r\n"
                    + "  KeepAwake.exe --tray           启动并只显示托盘图标\r\n"
                    + "  KeepAwake.exe --on [分钟]      开始保持唤醒（未运行时会先启动托盘程序）\r\n"
                    + "  KeepAwake.exe --off            停止保持唤醒\r\n"
                    + "  KeepAwake.exe --toggle         切换保持唤醒\r\n"
                    + "  KeepAwake.exe --status         打印当前状态（退出码 0）\r\n"
                    + "  KeepAwake.exe --jiggle on|off  开启/关闭阻止自动锁屏（鼠标微动）\r\n"
                    + "  KeepAwake.exe --autostart on|off  开启/关闭开机自启\r\n"
                    + "  KeepAwake.exe --show           显示正在运行的窗口\r\n"
                    + "  KeepAwake.exe --diag           打印运行环境诊断（会话/完整性/窗口站）\r\n"
                    + "  KeepAwake.exe --unblock        移除两个 exe 的“下载标记”（MOTW）\r\n"
                    + "  KeepAwake.exe --exit           退出正在运行的程序\r\n"
                    + "  KeepAwake.exe --selftest       无界面自检：持有唤醒状态 3 秒后退出\r\n"
                    + "\r\n"
                    + "状态是整机共享的；Win+L 仍会立即锁屏。";
            }
        }
    }

    internal static class Program
    {
        [STAThread]
        private static int Main(string[] args)
        {
            bool console = false;
#if CONSOLE_CLI
            console = true;
#endif
            PrepareConsole(console);
            try { Native.SetProcessDPIAware(); }
            catch (Exception) { }

            // A tray application has no console to report a crash to; show it instead.
            Application.SetUnhandledExceptionMode(UnhandledExceptionMode.CatchException);
            AppDomain.CurrentDomain.UnhandledException += delegate(object sender, UnhandledExceptionEventArgs e)
            {
                ShowFatal(e.ExceptionObject == null ? "未知错误" : e.ExceptionObject.ToString());
            };
            Application.ThreadException += delegate(object sender, ThreadExceptionEventArgs e)
            {
                ShowFatal(e.Exception == null ? "未知错误" : e.Exception.ToString());
            };

            if (args.Length == 0)
            {
                // The console build has no window of its own; it only documents itself.
                if (console)
                {
                    Console.WriteLine(AppInfo.Usage);
                    return 0;
                }
                return RunGui(false);
            }

            bool tray = false, selfTest = false, help = false, unblock = false;
            List<string> words = new List<string>();
            foreach (string arg in args)
            {
                string lower = arg.ToLowerInvariant();
                if (lower == "--tray") tray = true;
                else if (lower == "--selftest") selfTest = true;
                else if (lower == "--unblock") unblock = true;
                else if (lower == "--help" || lower == "-h" || lower == "/?") help = true;
                else words.Add(arg);
            }
            if (help || (console && args.Length == 0))
            {
                Console.WriteLine(AppInfo.Usage);
                return 0;
            }
            if (unblock) return UnblockFiles();
            if (selfTest) return SelfTest();
            if (tray)
            {
                // The console build never hosts the window; it starts the GUI build.
                return console ? Cli.Execute("show") : RunGui(true);
            }

            string command = Cli.BuildCommand(words);
            if (command == null)
            {
                Console.WriteLine(AppInfo.Usage);
                return 1;
            }
            return Cli.Execute(command);
        }

        /// <summary>
        /// Make CLI text readable: attach the GUI build to the caller's console first,
        /// then publish UTF-8 bytes so redirected output is not encoded as ANSI.
        /// </summary>
        private static void PrepareConsole(bool consoleBuild)
        {
            if (!consoleBuild)
            {
                try { Native.AttachConsole(-1); }
                catch (Exception) { }
            }
            try { Console.OutputEncoding = new UTF8Encoding(false); }
            catch (Exception) { }
        }

        private static void ShowFatal(string details)
        {
            try
            {
                MessageBox.Show(details, AppInfo.Title + " - 发生错误", MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
            catch (Exception) { }
        }

        private static int UnblockFiles()
        {
            int failures = 0;
            string directory = Path.GetDirectoryName(Application.ExecutablePath);
            foreach (string name in new string[] { "KeepAwake.exe", "KeepAwakeCli.exe" })
            {
                string path = Path.Combine(directory, name);
                if (!File.Exists(path))
                {
                    Console.WriteLine("skip (missing): " + name);
                    continue;
                }
                if (!RuntimeDiagnostics.HasMarkOfTheWeb(path))
                {
                    Console.WriteLine("no download mark: " + name);
                    continue;
                }
                if (RuntimeDiagnostics.RemoveMarkOfTheWeb(path))
                {
                    Console.WriteLine("unblocked: " + name);
                }
                else
                {
                    Console.WriteLine("could not unblock (close the running app first): " + name);
                    failures++;
                }
            }
            return failures == 0 ? 0 : 2;
        }

        private static int SelfTest()
        {
            AwakeEngine engine = new AwakeEngine();
            string failure;
            bool started = engine.Start(0, 2, out failure);
            Console.WriteLine("start=" + (started ? "ok" : "failed") + (failure == null ? "" : " failure=" + failure));
            if (!started) return 4;
            Thread.Sleep(3500);
            AwakeState state = engine.Snapshot();
            Console.WriteLine("active=" + state.Active + " jiggles=" + state.Jiggles + " jiggleSeconds=" + state.JiggleSeconds);
            engine.Stop();
            Thread.Sleep(300);
            bool stillActive = engine.Snapshot().Active;
            Console.WriteLine("afterStop active=" + stillActive);
            return !state.Active || state.Jiggles < 1 || stillActive ? 5 : 0;
        }

        private static int RunGui(bool startInTray)
        {
            bool createdNew;
            using (Mutex mutex = new Mutex(true, AppInfo.MutexName, out createdNew))
            {
                if (!createdNew)
                {
                    // Opening the app again brings the window up; a second --tray launch is a no-op.
                    if (!startInTray) Cli.Send("show", 2500);
                    return 0;
                }
                Application.EnableVisualStyles();
                Application.SetCompatibleTextRenderingDefault(false);
                KeepAwakeApp app = new KeepAwakeApp(startInTray);
                Application.Run(app);
                GC.KeepAlive(mutex);
            }
            return 0;
        }
    }

    internal static class Cli
    {
        /// <summary>Map parsed words to the pipe command, or null when unknown.</summary>
        public static string BuildCommand(List<string> words)
        {
            if (words.Count == 0) return null;
            string first = words[0].ToLowerInvariant();
            int minutes = 0;
            bool hasMinutes = false;
            for (int i = 1; i < words.Count; i++)
            {
                int parsed;
                if (int.TryParse(words[i], NumberStyles.Integer, CultureInfo.InvariantCulture, out parsed))
                {
                    minutes = parsed;
                    hasMinutes = true;
                }
                else if (words[i].StartsWith("--minutes=", StringComparison.OrdinalIgnoreCase))
                {
                    if (int.TryParse(words[i].Substring(10), out parsed)) { minutes = parsed; hasMinutes = true; }
                }
            }
            switch (first)
            {
                case "--status": return "status";
                case "--show": return "show";
                case "--hide": return "hide";
                case "--diag": return "diag";
                case "--jiggle": return "jiggle " + (words.Count > 1 ? words[1].ToLowerInvariant() : "toggle");
                case "--autostart": return "autostart " + (words.Count > 1 ? words[1].ToLowerInvariant() : "toggle");
                case "--exit":
                case "--quit": return "exit";
                case "--off":
                case "--stop": return "stop";
                case "--toggle": return "toggle";
                case "--on":
                case "--start":
                    return hasMinutes ? "start " + minutes.ToString(CultureInfo.InvariantCulture) : "start";
                default: return null;
            }
        }

        public static int Execute(string command)
        {
            string reply = Send(command, 2500);
            if (reply == null)
            {
                if (command == "status")
                {
                    Console.WriteLine("OFF|未运行，也未保持唤醒");
                    return 0;
                }
                StartSelfInTray();
                string deadlineReply = WaitForInstance(command, 12000);
                if (deadlineReply == null)
                {
                    Console.WriteLine("ERR|无法连接到刚启动的保持唤醒程序");
                    return 2;
                }
                Console.WriteLine(deadlineReply);
                return deadlineReply.StartsWith("ERR|", StringComparison.Ordinal) ? 3 : 0;
            }
            Console.WriteLine(reply);
            return reply.StartsWith("ERR|", StringComparison.Ordinal) ? 3 : 0;
        }

        private static string GuiExecutable()
        {
            try
            {
                string directory = Path.GetDirectoryName(Application.ExecutablePath);
                string preferred = Path.Combine(directory, "KeepAwake.exe");
                if (File.Exists(preferred)) return preferred;
            }
            catch (Exception) { }
            return Application.ExecutablePath;
        }

        private static void StartSelfInTray()
        {
            try
            {
                ProcessStartInfo info = new ProcessStartInfo(GuiExecutable(), "--tray");
                info.UseShellExecute = false;
                info.CreateNoWindow = true;
                Process.Start(info);
            }
            catch (Exception) { }
        }

        private static string WaitForInstance(string command, int timeoutMilliseconds)
        {
            Stopwatch watch = Stopwatch.StartNew();
            while (watch.ElapsedMilliseconds < timeoutMilliseconds)
            {
                Thread.Sleep(250);
                string reply = Send(command, 1500);
                if (reply != null) return reply;
            }
            return null;
        }

        /// <summary>Send one command line to the running instance and read its reply.</summary>
        public static string Send(string command, int timeoutMilliseconds)
        {
            try
            {
                using (NamedPipeClientStream client = new NamedPipeClientStream(".", AppInfo.PipeName, PipeDirection.InOut))
                {
                    client.Connect(timeoutMilliseconds);
                    using (StreamWriter writer = new StreamWriter(client, new UTF8Encoding(false), 1024, true))
                    {
                        writer.WriteLine(command);
                        writer.Flush();
                        using (StreamReader reader = new StreamReader(client, Encoding.UTF8, false, 1024, true))
                        {
                            return reader.ReadLine();
                        }
                    }
                }
            }
            catch (Exception) { return null; }
        }
    }
}
