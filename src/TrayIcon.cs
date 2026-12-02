// Raw Shell_NotifyIcon tray icon: reports whether the shell accepted the icon and
// the Win32 error when it did not, which WinForms' NotifyIcon hides.

using System;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace KeepAwake
{
    internal static class ShellNotify
    {
        public const int NIM_ADD = 0;
        public const int NIM_MODIFY = 1;
        public const int NIM_DELETE = 2;

        public const int NIF_MESSAGE = 0x00000001;
        public const int NIF_ICON = 0x00000002;
        public const int NIF_TIP = 0x00000004;
        public const int NIF_GUID = 0x00000020;

        /// <summary>NOTIFYICONDATAW, full Vista+ size.</summary>
        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        public struct NOTIFYICONDATA
        {
            public int cbSize;
            public IntPtr hWnd;
            public uint uID;
            public uint uFlags;
            public uint uCallbackMessage;
            public IntPtr hIcon;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string szTip;
            public uint dwState;
            public uint dwStateMask;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)] public string szInfo;
            public uint uVersion;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 64)] public string szInfoTitle;
            public uint dwInfoFlags;
            public Guid guidItem;
            public IntPtr hBalloonIcon;
        }

        [DllImport("shell32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static extern bool Shell_NotifyIcon(int message, ref NOTIFYICONDATA data);
    }

    /// <summary>
    /// One notification-area icon owned by a hidden window. Every call reports the
    /// Win32 error, so a shell that refuses the icon can be diagnosed.
    /// </summary>
    internal sealed class TrayIcon : IDisposable
    {
        private const int CallbackMessage = 0x8000 + 1;
        private const int WM_LBUTTONUP = 0x0202;
        private const int WM_LBUTTONDBLCLK = 0x0203;
        private const int WM_RBUTTONUP = 0x0205;
        private const int WM_CONTEXTMENU = 0x007B;

        private readonly MessageWindow window;
        private readonly uint id;
        private bool added;
        private Guid identity = StableIdentity;

        /// <summary>Stable icon identity, so Windows keeps this app's tray preferences across runs.</summary>
        private static readonly Guid StableIdentity = new Guid("7C4A9E54-1F63-4C0E-BB3A-2F0D3E5A9C11");

        /// <summary>Raised on a left click or double click.</summary>
        public event Action Activated;

        /// <summary>Raised on a right click or context-menu request.</summary>
        public event Action ContextMenuRequested;

        public TrayIcon()
        {
            window = new MessageWindow(this);
            // A per-process id additionally separates this run from a stale registration
            // that a killed previous run may have left behind.
            id = (uint)System.Diagnostics.Process.GetCurrentProcess().Id;
        }

        public bool IsAdded
        {
            get { return added; }
        }

        /// <summary>The tray data size and window identity, for diagnostics.</summary>
        public int DataSize
        {
            get { return Marshal.SizeOf(typeof(ShellNotify.NOTIFYICONDATA)); }
        }

        public IntPtr WindowHandle
        {
            get { return window.Handle; }
        }

        public uint Id
        {
            get { return id; }
        }

        /// <summary>
        /// Add the icon. A stale registration (a previous run killed before it cleaned up)
        /// makes the shell answer ERROR_ALREADY_EXISTS; the retry uses a fresh identity.
        /// </summary>
        public bool Add(Icon icon, string tooltip, out int errorCode)
        {
            errorCode = 0;
            DeleteIdentity();
            if (TryAdd(icon, tooltip, out errorCode))
            {
                added = true;
                return true;
            }
            AppSettings.Log("tray NIM_ADD failed: error=" + errorCode
                + " hWnd=" + window.Handle + " id=" + id + " guid=" + identity + " cbSize=" + DataSize);
            identity = Guid.NewGuid();
            System.Threading.Thread.Sleep(100);
            if (TryAdd(icon, tooltip, out errorCode))
            {
                added = true;
                AppSettings.Log("tray NIM_ADD succeeded with a fresh identity: " + identity);
                return true;
            }
            AppSettings.Log("tray NIM_ADD failed with a fresh identity: error=" + errorCode
                + " hWnd=" + window.Handle + " id=" + id + " guid=" + identity + " cbSize=" + DataSize);
            return false;
        }

        private bool TryAdd(Icon icon, string tooltip, out int errorCode)
        {
            ShellNotify.NOTIFYICONDATA data = CreateData(icon, tooltip);
            data.uFlags = ShellNotify.NIF_MESSAGE | ShellNotify.NIF_ICON | ShellNotify.NIF_TIP | ShellNotify.NIF_GUID;
            data.guidItem = identity;
            bool ok = ShellNotify.Shell_NotifyIcon(ShellNotify.NIM_ADD, ref data);
            errorCode = ok ? 0 : Marshal.GetLastWin32Error();
            return ok;
        }

        /// <summary>Replace the icon and tooltip of the registered entry.</summary>
        public bool Update(Icon icon, string tooltip, out int errorCode)
        {
            errorCode = 0;
            if (!added) return false;
            ShellNotify.NOTIFYICONDATA data = CreateData(icon, tooltip);
            data.uFlags = ShellNotify.NIF_ICON | ShellNotify.NIF_TIP | ShellNotify.NIF_GUID;
            data.guidItem = identity;
            if (ShellNotify.Shell_NotifyIcon(ShellNotify.NIM_MODIFY, ref data)) return true;
            errorCode = Marshal.GetLastWin32Error();
            return false;
        }

        public void Remove()
        {
            if (!added) return;
            DeleteIdentity();
            added = false;
        }

        private void DeleteIdentity()
        {
            ShellNotify.NOTIFYICONDATA data = CreateData(null, string.Empty);
            data.uFlags = ShellNotify.NIF_GUID;
            data.guidItem = identity;
            ShellNotify.Shell_NotifyIcon(ShellNotify.NIM_DELETE, ref data);
        }

        public void Dispose()
        {
            Remove();
            window.DestroyHandle();
        }

        private ShellNotify.NOTIFYICONDATA CreateData(Icon icon, string tooltip)
        {
            ShellNotify.NOTIFYICONDATA data = new ShellNotify.NOTIFYICONDATA();
            data.cbSize = Marshal.SizeOf(typeof(ShellNotify.NOTIFYICONDATA));
            data.hWnd = window.Handle;
            data.uID = id;
            data.uCallbackMessage = CallbackMessage;
            data.hIcon = icon == null ? IntPtr.Zero : icon.Handle;
            string text = tooltip ?? string.Empty;
            data.szTip = text.Length > 127 ? text.Substring(0, 127) : text;
            return data;
        }

        private void WndProc(ref Message message)
        {
            if (message.Msg != CallbackMessage) return;
            int code = (int)(message.LParam.ToInt64() & 0xFFFF);
            if (code == WM_LBUTTONUP || code == WM_LBUTTONDBLCLK)
            {
                Action handler = Activated;
                if (handler != null) handler();
            }
            else if (code == WM_RBUTTONUP || code == WM_CONTEXTMENU)
            {
                Action handler = ContextMenuRequested;
                if (handler != null) handler();
            }
        }

        /// <summary>Hidden top-level window that receives the shell's callback message.</summary>
        private sealed class MessageWindow : NativeWindow
        {
            private readonly TrayIcon owner;

            public MessageWindow(TrayIcon owner)
            {
                this.owner = owner;
                CreateParams parameters = new CreateParams();
                parameters.Caption = "KeepAwakeTrayIcon";
                CreateHandle(parameters);
            }

            protected override void WndProc(ref Message message)
            {
                owner.WndProc(ref message);
                base.WndProc(ref message);
            }
        }
    }
}
