// User interface for KeepAwake: the iOS-style wake switch, the tray icon, the tray
// settings menu, and the local command pipe. Built with the in-box C# 5 compiler.

using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Globalization;
using System.IO;
using System.IO.Pipes;
using System.Text;
using System.Threading;
using System.Windows.Forms;
using Microsoft.Win32;

namespace KeepAwake
{
    /// <summary>Builds the window, tray, and executable icons while preserving 32-bit alpha.</summary>
    internal static class IconFactory
    {
        /// <summary>
        /// Draw one state as a 32px tray icon. The bitmap's HICON is used directly:
        /// System.Drawing cannot decode the PNG-compressed ICO entries that Windows'
        /// shell accepts, so a hand-written ICO would hand the tray a broken image.
        /// </summary>
        public static Icon Create(bool active)
        {
            using (Bitmap bitmap = Draw(active, 32))
            {
                IntPtr handle = bitmap.GetHicon();
                try
                {
                    using (Icon temporary = Icon.FromHandle(handle))
                    {
                        return (Icon)temporary.Clone();
                    }
                }
                finally
                {
                    Native.DestroyIcon(handle);
                }
            }
        }

        private static Bitmap Draw(bool active, int size)
        {
            Bitmap bitmap = new Bitmap(size, size, PixelFormat.Format32bppArgb);
            using (Graphics graphics = Graphics.FromImage(bitmap))
            {
                graphics.SmoothingMode = SmoothingMode.AntiAlias;
                graphics.Clear(Color.Transparent);
                using (GraphicsPath crescent = new GraphicsPath(FillMode.Alternate))
                {
                    crescent.AddEllipse(size * 0.06f, size * 0.14f, size * 0.62f, size * 0.62f);
                    crescent.AddEllipse(size * 0.24f, size * 0.02f, size * 0.56f, size * 0.56f);
                    Color fill = active ? Color.FromArgb(52, 199, 89) : Color.FromArgb(138, 146, 156);
                    using (SolidBrush brush = new SolidBrush(fill))
                    {
                        graphics.FillPath(brush, crescent);
                    }
                }
                if (active)
                {
                    using (SolidBrush dot = new SolidBrush(Color.FromArgb(240, 176, 64)))
                    {
                        graphics.FillEllipse(dot, size * 0.66f, size * 0.66f, size * 0.28f, size * 0.28f);
                    }
                }
            }
            return bitmap;
        }

        /// <summary>The icon embedded in the executable, for the window and taskbar.</summary>
        public static Icon LoadApplicationIcon()
        {
            try
            {
                Icon embedded = Icon.ExtractAssociatedIcon(Application.ExecutablePath);
                if (embedded != null) return embedded;
            }
            catch (Exception) { }
            return Create(false);
        }
    }

    /// <summary>An iOS-style switch: a large rounded track with a sliding white knob.</summary>
    internal sealed class SwitchControl : Control
    {
        private bool isChecked;

        public event EventHandler CheckedChanged;

        public SwitchControl()
        {
            SetStyle(ControlStyles.AllPaintingInWmPaint
                | ControlStyles.UserPaint
                | ControlStyles.OptimizedDoubleBuffer
                | ControlStyles.ResizeRedraw
                | ControlStyles.Selectable, true);
            TabStop = true;
            Cursor = Cursors.Hand;
            AccessibleRole = AccessibleRole.CheckButton;
            AccessibleName = "保持唤醒";
        }

        /// <summary>Whether the switch is on; the switch itself is the only state indicator.</summary>
        public bool Checked
        {
            get { return isChecked; }
            set
            {
                if (isChecked == value) return;
                isChecked = value;
                Invalidate();
                EventHandler changed = CheckedChanged;
                if (changed != null) changed(this, EventArgs.Empty);
            }
        }

        protected override void OnClick(EventArgs e)
        {
            base.OnClick(e);
            Focus();
        }

        private bool pressed;

        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            if (e.Button != MouseButtons.Left) return;
            pressed = true;
            Focus();
            Invalidate();
        }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            base.OnMouseUp(e);
            if (!pressed || e.Button != MouseButtons.Left) return;
            pressed = false;
            Invalidate();
            if (ClientRectangle.Contains(e.Location)) Checked = !Checked;
        }

        protected override void OnKeyDown(KeyEventArgs e)
        {
            base.OnKeyDown(e);
            if (e.KeyCode == Keys.Space || e.KeyCode == Keys.Enter)
            {
                Checked = !Checked;
                e.Handled = true;
            }
        }

        protected override void OnGotFocus(EventArgs e)
        {
            base.OnGotFocus(e);
            Invalidate();
        }

        protected override void OnLostFocus(EventArgs e)
        {
            base.OnLostFocus(e);
            Invalidate();
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics graphics = e.Graphics;
            graphics.SmoothingMode = SmoothingMode.AntiAlias;
            Rectangle bounds = new Rectangle(0, 0, Width - 1, Height - 1);
            using (GraphicsPath track = RoundedRectangle(bounds, Height / 2))
            {
                using (SolidBrush fill = new SolidBrush(isChecked ? Color.FromArgb(52, 199, 89) : Color.FromArgb(233, 233, 235)))
                {
                    graphics.FillPath(fill, track);
                }
            }
            int knob = Height - 12;
            int left = isChecked ? Width - knob - 6 : 6;
            using (SolidBrush shadow = new SolidBrush(Color.FromArgb(30, 0, 0, 0)))
            {
                graphics.FillEllipse(shadow, left, 8, knob, knob);
            }
            using (SolidBrush knobBrush = new SolidBrush(Color.White))
            {
                graphics.FillEllipse(knobBrush, left, 6, knob, knob);
            }
            using (Pen edge = new Pen(Color.FromArgb(24, 0, 0, 0)))
            {
                graphics.DrawEllipse(edge, left, 6, knob, knob);
            }
            if (Focused && ShowFocusCues)
            {
                using (Pen ring = new Pen(Color.FromArgb(120, 52, 120, 246), 2F))
                {
                    Rectangle ringBounds = new Rectangle(2, 2, Width - 5, Height - 5);
                    using (GraphicsPath focus = RoundedRectangle(ringBounds, ringBounds.Height / 2))
                    {
                        graphics.DrawPath(ring, focus);
                    }
                }
            }
        }

        protected override AccessibleObject CreateAccessibilityInstance()
        {
            return new SwitchAccessibleObject(this);
        }

        /// <summary>Exposes the switch to assistive technology as one named check button.</summary>
        private sealed class SwitchAccessibleObject : ControlAccessibleObject
        {
            private readonly SwitchControl owner;

            public SwitchAccessibleObject(SwitchControl owner) : base(owner)
            {
                this.owner = owner;
            }

            public override string Name
            {
                get { return "保持唤醒"; }
                set { }
            }

            public override AccessibleRole Role
            {
                get { return AccessibleRole.CheckButton; }
            }

            public override AccessibleStates State
            {
                get
                {
                    AccessibleStates state = base.State;
                    if (owner.Checked) state |= AccessibleStates.Checked;
                    return state;
                }
            }

            public override string DefaultAction
            {
                get { return owner.Checked ? "关闭保持唤醒" : "开启保持唤醒"; }
            }

            public override void DoDefaultAction()
            {
                owner.Checked = !owner.Checked;
            }
        }

        private static GraphicsPath RoundedRectangle(Rectangle bounds, int radius)
        {
            GraphicsPath path = new GraphicsPath();
            int diameter = radius * 2;
            path.AddArc(bounds.X, bounds.Y, diameter, diameter, 180, 90);
            path.AddArc(bounds.Right - diameter, bounds.Y, diameter, diameter, 270, 90);
            path.AddArc(bounds.Right - diameter, bounds.Bottom - diameter, diameter, diameter, 0, 90);
            path.AddArc(bounds.X, bounds.Bottom - diameter, diameter, diameter, 90, 90);
            path.CloseFigure();
            return path;
        }
    }

    /// <summary>Tray icon, main window, command pipe, and the wake engine they drive.</summary>
    internal sealed class KeepAwakeApp : ApplicationContext
    {
        private static readonly int[] DurationPresets = new int[] { 0, 30, 60, 120, 240 };
        private static readonly string[] DurationLabels = new string[] { "不自动关闭", "30 分钟", "1 小时", "2 小时", "4 小时" };

        private readonly AwakeEngine engine = new AwakeEngine();
        private readonly AppSettings settings = AppSettings.Load();
        private readonly Form form = new Form();
        private readonly SwitchControl wakeSwitch = new SwitchControl();
        private readonly ComboBox durationBox = new ComboBox();
        private readonly TrayIcon trayIcon = new TrayIcon();
        private readonly ContextMenuStrip trayMenu = new ContextMenuStrip();
        private readonly ToolStripMenuItem openItem = new ToolStripMenuItem("打开窗口");
        private readonly ToolStripMenuItem toggleItem = new ToolStripMenuItem("开始保持唤醒");
        private readonly ToolStripMenuItem jiggleItem = new ToolStripMenuItem("阻止自动锁屏");
        private readonly ToolStripMenuItem autoStartItem = new ToolStripMenuItem("开机自动启动");
        private readonly ToolStripMenuItem trayRetryItem = new ToolStripMenuItem("托盘图标诊断…");
        private readonly ToolStripMenuItem exitItem = new ToolStripMenuItem("退出");
        private readonly System.Windows.Forms.Timer ticker = new System.Windows.Forms.Timer();
        private SynchronizationContext ui;
        private bool exiting;
        private bool applyingState;
        private Icon idleIcon;
        private Icon activeIcon;
        private Icon fallbackIcon;
        private string trayError;
        private bool usingFallbackIcon;
        private TrayMessageWindow trayWindow;

        public KeepAwakeApp(bool startInTray)
        {
            settings.AutoStart = ReadAutoStart();
            AppSettings.Log("startup environment:\r\n" + RuntimeDiagnostics.Describe());
            if (RuntimeDiagnostics.IsLowIntegrity)
            {
                AppSettings.Log("low integrity: the shell will refuse the tray icon (UIPI); launch from File Explorer instead");
            }
            engine.Changed = delegate { PostRefresh(); };
            BuildWindow();
            BuildTray();
            ApplySettingsToUi();

            // Creating the handle installs the WinForms synchronization context, so the
            // pipe thread can marshal commands before the window is first shown.
            IntPtr unused = form.Handle;
            GC.KeepAlive(unused);
            ui = SynchronizationContext.Current;
            trayWindow = new TrayMessageWindow(this);
            StartPipeServer();

            ticker.Interval = 1000;
            ticker.Tick += delegate { RefreshUi(); };
            ticker.Start();

            // The shell registers a new tray icon more reliably once the message loop
            // is running, so add it one turn after startup.
            System.Windows.Forms.Timer trayTimer = new System.Windows.Forms.Timer();
            trayTimer.Interval = 300;
            trayTimer.Tick += delegate
            {
                trayTimer.Stop();
                trayTimer.Dispose();
                EnableTray();
            };
            trayTimer.Start();
            ScheduleTrayRetries();

            MainForm = form;
            if (!startInTray) form.Show();
            RefreshUi();
        }

        private void BuildWindow()
        {
            form.Text = AppInfo.Title;
            form.FormBorderStyle = FormBorderStyle.FixedSingle;
            form.MaximizeBox = false;
            form.StartPosition = FormStartPosition.CenterScreen;
            form.ClientSize = new Size(400, 230);
            form.BackColor = Color.FromArgb(245, 245, 247);
            try { form.Font = new Font("Microsoft YaHei UI", 9F); }
            catch (Exception) { }
            try { form.Icon = IconFactory.LoadApplicationIcon(); }
            catch (Exception) { }

            wakeSwitch.Location = new Point(90, 40);
            wakeSwitch.Size = new Size(220, 76);
            wakeSwitch.CheckedChanged += delegate
            {
                if (applyingState) return;
                if (wakeSwitch.Checked) StartWake(settings.DurationMinutes);
                else StopWake();
            };

            durationBox.Location = new Point(125, 152);
            durationBox.Size = new Size(150, 26);
            durationBox.DropDownStyle = ComboBoxStyle.DropDownList;
            durationBox.FlatStyle = FlatStyle.Flat;
            durationBox.Items.AddRange(DurationLabels);
            durationBox.SelectedIndexChanged += delegate
            {
                settings.DurationMinutes = DurationPresets[Math.Max(0, durationBox.SelectedIndex)];
                settings.Save();
            };

            form.Controls.Add(wakeSwitch);
            form.Controls.Add(durationBox);

            form.FormClosing += delegate(object sender, FormClosingEventArgs args)
            {
                if (exiting) return;
                args.Cancel = true;
                // Without a tray icon a hidden window would be unreachable, so closing exits instead.
                if (trayIcon.IsAdded) form.Hide();
                else ExitApp();
            };
            form.Resize += delegate
            {
                if (form.WindowState == FormWindowState.Minimized && trayIcon.IsAdded) form.Hide();
            };
        }

        private void BuildTray()
        {
            idleIcon = IconFactory.Create(false);
            activeIcon = IconFactory.Create(true);
            try { fallbackIcon = IconFactory.LoadApplicationIcon(); }
            catch (Exception) { fallbackIcon = null; }

            trayIcon.Activated += delegate { ShowWindow(); };
            trayIcon.ContextMenuRequested += delegate { ShowTrayMenu(); };

            openItem.Font = new Font(trayMenu.Font, FontStyle.Bold);
            openItem.Click += delegate { ShowWindow(); };
            toggleItem.Click += delegate { ToggleWake(); };
            jiggleItem.Click += delegate
            {
                settings.Jiggle = !settings.Jiggle;
                settings.Save();
                RefreshUi();
                if (engine.Active) RestartWake();
            };
            autoStartItem.Click += delegate
            {
                settings.AutoStart = !settings.AutoStart;
                ApplyAutoStart(settings.AutoStart);
                settings.Save();
                RefreshUi();
            };
            trayRetryItem.Click += delegate { RetryTrayIcon(); };
            exitItem.Click += delegate { ExitApp(); };

            trayMenu.Items.Add(openItem);
            trayMenu.Items.Add(new ToolStripSeparator());
            trayMenu.Items.Add(toggleItem);
            trayMenu.Items.Add(new ToolStripSeparator());
            trayMenu.Items.Add(jiggleItem);
            trayMenu.Items.Add(autoStartItem);
            trayMenu.Items.Add(new ToolStripSeparator());
            trayMenu.Items.Add(trayRetryItem);
            trayMenu.Items.Add(exitItem);
        }

        private void ShowTrayMenu()
        {
            try { trayMenu.Show(Cursor.Position); }
            catch (Exception) { }
        }

        /// <summary>Register the tray icon; a failure must not affect the window or the wake state.</summary>
        private void EnableTray()
        {
            TryAddTray();
        }

        /// <summary>
        /// Retry after startup: at sign-in the shell's notification area can still be
        /// initializing, and a first NIM_ADD may be dropped.
        /// </summary>
        private void ScheduleTrayRetries()
        {
            int[] delays = new int[] { 2000, 8000, 20000 };
            foreach (int delay in delays)
            {
                System.Windows.Forms.Timer retry = new System.Windows.Forms.Timer();
                retry.Interval = delay;
                retry.Tick += delegate
                {
                    retry.Stop();
                    retry.Dispose();
                    if (!trayIcon.IsAdded)
                    {
                        TryAddTray();
                        RefreshUi();
                    }
                };
                retry.Start();
            }
        }

        /// <summary>
        /// Add the notification icon, falling back to the icon embedded in the executable
        /// when the shell refuses the runtime-drawn one. Every failure is logged.
        /// </summary>
        private bool TryAddTray()
        {
            string tooltip = TrayTooltip(engine.Snapshot());
            int error;
            if (trayIcon.Add(idleIcon, tooltip, out error))
            {
                trayError = null;
                usingFallbackIcon = false;
                return true;
            }
            string firstFailure = "Shell_NotifyIcon(NIM_ADD) 失败，错误码 " + error;
            AppSettings.Log("tray add failed with drawn icon: error=" + error
                + " hWnd=" + trayIcon.WindowHandle + " id=" + trayIcon.Id + " cbSize=" + trayIcon.DataSize);
            if (fallbackIcon != null && trayIcon.Add(fallbackIcon, tooltip, out error))
            {
                trayError = firstFailure + "；已改用内嵌图标";
                usingFallbackIcon = true;
                AppSettings.Log("tray add succeeded with embedded icon after: " + firstFailure);
                return true;
            }
            trayError = firstFailure + "；内嵌图标也失败，错误码 " + error;
            usingFallbackIcon = true;
            AppSettings.Log("tray add failed with embedded icon too: error=" + error
                + " hWnd=" + trayIcon.WindowHandle + " id=" + trayIcon.Id + " cbSize=" + trayIcon.DataSize);
            return false;
        }

        private string TrayTooltip(AwakeState state)
        {
            return state.Active ? "保持唤醒：开 · " + DescribeRemaining(state) : "保持唤醒：关";
        }

        /// <summary>Keep the registered icon and tooltip in step with the wake state.</summary>
        private void UpdateTray(AwakeState state)
        {
            if (!trayIcon.IsAdded) return;
            Icon icon = usingFallbackIcon && fallbackIcon != null
                ? fallbackIcon
                : (state.Active ? activeIcon : idleIcon);
            int error;
            if (!trayIcon.Update(icon, TrayTooltip(state), out error))
            {
                AppSettings.Log("tray update failed: " + error);
            }
        }

        /// <summary>Menu/window action: try again and report the shell's answer.</summary>
        private void RetryTrayIcon()
        {
            trayIcon.Remove();
            bool ok = TryAddTray();
            string details = "托盘图标状态：" + (trayIcon.IsAdded ? "已注册" : "未注册");
            if (RuntimeDiagnostics.IsLowIntegrity)
            {
                details = "原因：当前进程以“低完整性级别（Low）”运行，Windows 的安全机制（UIPI）"
                    + "不允许这样的进程向任务栏注册托盘图标（Shell_NotifyIcon 返回 ACCESS_DENIED）。"
                    + "\r\n最常见原因：这个 exe 文件本身带有 Low 完整性标签（继承自它所在的目录，例如 DSH 工作区），"
                    + "Windows 会据此以 Low 完整性启动它——即使从资源管理器双击也一样。"
                    + "\r\n解决办法：把程序复制到普通目录后再运行，例如 %LOCALAPPDATA%\\KeepAwake"
                    + "（运行 tools\\install.ps1 会自动完成并建桌面快捷方式）；"
                    + "或由管理员执行 icacls \"<exe路径>\" /setintegritylevel Medium 去掉标签。"
                    + "\r\n\r\n" + details;
            }
            if (trayError != null) details += "\r\n最近错误：" + trayError;
            details += "\r\n日志：" + Path.Combine(AppSettings.SettingsDirectory, "tray.log");
            details += "\r\n\r\n" + RuntimeDiagnostics.Describe();
            details += "\r\n如果任务栏上仍然看不到："
                + "\r\n1. 点任务栏右下角的 ^ 展开按钮，找到“保持唤醒”并把它拖到任务栏；"
                + "\r\n2. 或打开 设置 > 个性化 > 任务栏 > 其他系统托盘图标，把 KeepAwake 打开；"
                + "\r\n3. 如果这里显示“未注册”，请把上面的诊断信息发给我（尤其是完整性级别和会话）。";
            MessageBox.Show(form, details, AppInfo.Title + " - 托盘图标", MessageBoxButtons.OK,
                ok ? MessageBoxIcon.Information : MessageBoxIcon.Warning);
            RefreshUi();
        }

        /// <summary>Re-add the icon after Explorer restarts and broadcasts TaskbarCreated.</summary>
        private void ReaddTrayIcon()
        {
            try
            {
                trayIcon.Remove();
                TryAddTray();
            }
            catch (Exception) { }
        }

        /// <summary>Hidden window that hears the shell's TaskbarCreated broadcast.</summary>
        private sealed class TrayMessageWindow : NativeWindow
        {
            private readonly KeepAwakeApp app;
            private readonly int taskbarCreated;

            public TrayMessageWindow(KeepAwakeApp app)
            {
                this.app = app;
                taskbarCreated = Native.RegisterWindowMessage("TaskbarCreated");
                CreateParams parameters = new CreateParams();
                parameters.Caption = "KeepAwakeTray";
                CreateHandle(parameters);
            }

            protected override void WndProc(ref Message message)
            {
                if (message.Msg == taskbarCreated) app.ReaddTrayIcon();
                base.WndProc(ref message);
            }
        }

        private void ApplySettingsToUi()
        {
            int index = Array.IndexOf(DurationPresets, settings.DurationMinutes);
            durationBox.SelectedIndex = index >= 0 ? index : 0;
        }

        private int JiggleValue()
        {
            return settings.Jiggle ? Math.Max(1, settings.JiggleSeconds) : 0;
        }

        private void PostRefresh()
        {
            SynchronizationContext context = ui;
            if (context == null) return;
            context.Post(delegate { RefreshUi(); }, null);
        }

        private void RefreshUi()
        {
            AwakeState state = engine.Snapshot();
            applyingState = true;
            wakeSwitch.Checked = state.Active;
            applyingState = false;
            toggleItem.Text = state.Active ? "停止保持唤醒" : "开始保持唤醒";
            jiggleItem.Checked = settings.Jiggle;
            autoStartItem.Checked = settings.AutoStart;
            UpdateTray(state);
        }

        private string DescribeRemaining(AwakeState state)
        {
            if (!state.ExpiresAt.HasValue) return "直到手动关闭";
            TimeSpan left = state.ExpiresAt.Value - DateTime.Now;
            if (left.TotalSeconds <= 0) return "已到期";
            if (left.TotalHours >= 1) return "剩余 " + (int)left.TotalHours + " 小时 " + left.Minutes + " 分钟";
            return "剩余 " + Math.Max(1, (int)Math.Ceiling(left.TotalMinutes)) + " 分钟";
        }

        private void ToggleWake()
        {
            if (engine.Active) StopWake();
            else StartWake(settings.DurationMinutes);
        }

        private void StartWake(int minutes)
        {
            string failure;
            if (!engine.Start(minutes, JiggleValue(), out failure))
            {
                MessageBox.Show(form, failure, AppInfo.Title, MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
            RefreshUi();
        }

        private void StopWake()
        {
            engine.Stop();
            RefreshUi();
        }

        /// <summary>Re-apply settings to a running session, keeping its remaining time.</summary>
        private void RestartWake()
        {
            AwakeState state = engine.Snapshot();
            int minutes = 0;
            if (state.ExpiresAt.HasValue)
            {
                TimeSpan left = state.ExpiresAt.Value - DateTime.Now;
                if (left.TotalSeconds > 0) minutes = (int)Math.Ceiling(left.TotalMinutes);
            }
            string failure;
            engine.Start(minutes, JiggleValue(), out failure);
            RefreshUi();
        }

        private void ShowWindow()
        {
            if (form.Visible && form.WindowState != FormWindowState.Minimized)
            {
                form.Activate();
                return;
            }
            form.Show();
            form.WindowState = FormWindowState.Normal;
            form.Activate();
        }

        private void HideWindow()
        {
            form.Hide();
        }

        private void ExitApp()
        {
            if (exiting) return;
            exiting = true;
            ticker.Stop();
            engine.Stop();
            settings.Save();
            try { trayIcon.Dispose(); }
            catch (Exception) { }
            try { form.Close(); }
            catch (Exception) { }
            try { form.Dispose(); }
            catch (Exception) { }
            ExitThread();
        }

        private void ApplyAutoStart(bool enabled)
        {
            try
            {
                using (RegistryKey key = Registry.CurrentUser.OpenSubKey(AppInfo.RunKey, true))
                {
                    if (key == null) return;
                    if (enabled) key.SetValue(AppInfo.RunValue, "\"" + Application.ExecutablePath + "\" --tray");
                    else key.DeleteValue(AppInfo.RunValue, false);
                }
            }
            catch (Exception) { }
        }

        private static bool ReadAutoStart()
        {
            try
            {
                using (RegistryKey key = Registry.CurrentUser.OpenSubKey(AppInfo.RunKey, false))
                {
                    return key != null && key.GetValue(AppInfo.RunValue) != null;
                }
            }
            catch (Exception)
            {
                return false;
            }
        }

        private void StartPipeServer()
        {
            Thread server = new Thread(delegate()
            {
                while (!exiting)
                {
                    try
                    {
                        using (NamedPipeServerStream pipe = new NamedPipeServerStream(
                            AppInfo.PipeName, PipeDirection.InOut, 1, PipeTransmissionMode.Byte, PipeOptions.None))
                        {
                            pipe.WaitForConnection();
                            string line;
                            using (StreamReader reader = new StreamReader(pipe, Encoding.UTF8, false, 1024, true))
                            {
                                line = reader.ReadLine();
                            }
                            string reply = ExecuteOnUi(line);
                            using (StreamWriter writer = new StreamWriter(pipe, new UTF8Encoding(false), 1024, true))
                            {
                                writer.WriteLine(reply);
                                writer.Flush();
                            }
                        }
                    }
                    catch (Exception)
                    {
                        if (exiting) return;
                        Thread.Sleep(250);
                    }
                }
            });
            server.IsBackground = true;
            server.Name = "keep-awake-pipe";
            server.Start();
        }

        private string ExecuteOnUi(string line)
        {
            SynchronizationContext context = ui;
            if (context == null) return "ERR|程序还在启动";
            if (line == null) return "ERR|空命令";
            string result = null;
            try
            {
                context.Send(delegate(object state) { result = HandleCommand((string)state); }, line.Trim());
            }
            catch (Exception error)
            {
                return "ERR|" + error.Message;
            }
            return result == null ? "ERR|没有结果" : result;
        }

        private string HandleCommand(string line)
        {
            try
            {
                string[] parts = line.Split(new char[] { ' ' }, StringSplitOptions.RemoveEmptyEntries);
                string verb = parts.Length == 0 ? "status" : parts[0].ToLowerInvariant();
                switch (verb)
                {
                    case "status":
                        return DescribeStatus();
                    case "start":
                        {
                            int minutes = settings.DurationMinutes;
                            if (parts.Length > 1)
                            {
                                int parsed;
                                if (int.TryParse(parts[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out parsed))
                                {
                                    minutes = Math.Max(0, Math.Min(1440, parsed));
                                }
                            }
                            string failure;
                            if (!engine.Start(minutes, JiggleValue(), out failure)) return "ERR|" + failure;
                            RefreshUi();
                            return DescribeStatus();
                        }
                    case "stop":
                        engine.Stop();
                        RefreshUi();
                        return DescribeStatus();
                    case "toggle":
                        if (engine.Active) engine.Stop();
                        else
                        {
                            string failure;
                            if (!engine.Start(settings.DurationMinutes, JiggleValue(), out failure)) return "ERR|" + failure;
                        }
                        RefreshUi();
                        return DescribeStatus();
                    case "show":
                        ShowWindow();
                        return "OK|窗口已显示";
                    case "diag":
                        return "OK|" + RuntimeDiagnostics.Describe().Replace("\r\n", " | ").Replace("\n", " ");
                    case "jiggle":
                        {
                            bool enable = ParseToggle(parts, settings.Jiggle);
                            settings.Jiggle = enable;
                            settings.Save();
                            if (engine.Active) RestartWake();
                            RefreshUi();
                            return "OK|阻止自动锁屏：" + (enable ? "已开启" : "已关闭");
                        }
                    case "autostart":
                        {
                            bool enable = ParseToggle(parts, settings.AutoStart);
                            settings.AutoStart = enable;
                            ApplyAutoStart(enable);
                            settings.Save();
                            RefreshUi();
                            return "OK|开机自动启动：" + (enable ? "已开启" : "已关闭");
                        }
                    case "hide":
                        HideWindow();
                        return "OK|窗口已隐藏";
                    case "exit":
                        ThreadPool.QueueUserWorkItem(delegate
                        {
                            Thread.Sleep(400);
                            SynchronizationContext context = ui;
                            if (context != null) context.Post(delegate { ExitApp(); }, null);
                        });
                        return "OK|正在退出";
                    default:
                        return "ERR|未知命令：" + verb;
                }
            }
            catch (Exception error)
            {
                return "ERR|" + error.Message;
            }
        }

        /// <summary>Read an on/off/toggle argument for the tray-owned settings.</summary>
        private static bool ParseToggle(string[] parts, bool current)
        {
            if (parts.Length < 2) return !current;
            string value = parts[1].ToLowerInvariant();
            if (value == "on" || value == "1" || value == "true" || value == "开") return true;
            if (value == "off" || value == "0" || value == "false" || value == "关") return false;
            return !current;
        }

        private string DescribeStatus()        {
            AwakeState state = engine.Snapshot();
            if (!state.Active) return "OFF|未保持唤醒（程序在运行）";
            StringBuilder text = new StringBuilder();
            text.Append("ON|正在保持唤醒");
            text.Append("；");
            text.Append(state.StartedAt.ToString("HH:mm", CultureInfo.CurrentCulture));
            text.Append(" 开始");
            if (state.ExpiresAt.HasValue)
            {
                text.Append("，");
                text.Append(state.ExpiresAt.Value.ToString("HH:mm", CultureInfo.CurrentCulture));
                text.Append(" 自动结束");
            }
            if (state.JiggleSeconds > 0)
            {
                text.Append("；每 ");
                text.Append(state.JiggleSeconds);
                text.Append(" 秒微动鼠标");
            }
            return text.ToString();
        }
    }
}
