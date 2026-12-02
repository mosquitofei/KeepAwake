// Runtime environment diagnostics: why a shell call can be denied is almost always
// visible in the session, integrity level, or window station/desktop of the process.

using System;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Text;

namespace KeepAwake
{
    internal static class RuntimeDiagnostics
    {
        private const int TOKEN_QUERY = 0x0008;
        private const int TokenIntegrityLevel = 25;
        private const int TokenIsAppContainer = 29;
        private const int UOI_NAME = 2;

        private static string integrity;

        /// <summary>
        /// The process integrity level. A Low or Untrusted process cannot send the
        /// Shell_NotifyIcon message to the Medium-integrity shell, so the tray icon is
        /// refused with ERROR_ACCESS_DENIED.
        /// </summary>
        public static string Integrity
        {
            get
            {
                if (integrity == null) integrity = ReadIntegrityLevel();
                return integrity;
            }
        }

        public static bool IsLowIntegrity
        {
            get { return Integrity == "Low" || Integrity == "Untrusted"; }
        }

        [DllImport("advapi32.dll", SetLastError = true)]
        private static extern bool OpenProcessToken(IntPtr process, int access, out IntPtr token);

        [DllImport("advapi32.dll", SetLastError = true)]
        private static extern bool GetTokenInformation(IntPtr token, int informationClass, IntPtr information, int length, out int returned);

        [DllImport("kernel32.dll")]
        private static extern IntPtr GetCurrentProcess();

        [DllImport("user32.dll")]
        private static extern IntPtr GetProcessWindowStation();

        [DllImport("user32.dll")]
        private static extern IntPtr GetThreadDesktop(int threadId);

        [DllImport("kernel32.dll")]
        private static extern int GetCurrentThreadId();

        [DllImport("user32.dll", SetLastError = true)]
        private static extern bool GetUserObjectInformation(IntPtr handle, int index, StringBuilder buffer, int length, out int needed);

        [DllImport("kernel32.dll")]
        private static extern bool CloseHandle(IntPtr handle);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern IntPtr CreateToolhelp32Snapshot(uint flags, uint processId);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool Process32First(IntPtr snapshot, ref PROCESSENTRY32 entry);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool Process32Next(IntPtr snapshot, ref PROCESSENTRY32 entry);

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern IntPtr CreateFileW(string name, uint access, uint share, IntPtr security, uint creation, uint flags, IntPtr template);

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern bool DeleteFileW(string name);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern IntPtr OpenProcess(int access, bool inherit, int processId);

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct PROCESSENTRY32
        {
            public uint dwSize;
            public uint cntUsage;
            public uint th32ProcessID;
            public IntPtr th32DefaultHeapID;
            public uint th32ModuleID;
            public uint cntThreads;
            public uint th32ParentProcessID;
            public int pcPriClassBase;
            public uint dwFlags;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)] public string szExeFile;
        }

        /// <summary>One block of environment facts for the log and the diagnostic dialog.</summary>
        public static string Describe()
        {
            StringBuilder text = new StringBuilder();
            try
            {
                Process process = Process.GetCurrentProcess();
                text.Append("进程 ").Append(process.ProcessName).Append(" (pid ").Append(process.Id).Append(")，会话 ").Append(process.SessionId).Append("\r\n");
            }
            catch (Exception) { }

            text.Append("父进程：").Append(ParentDescription()).Append("\r\n");
            text.Append("完整性级别：").Append(Integrity).Append("；AppContainer：").Append(IsAppContainer() ? "是" : "否").Append("\r\n");
            text.Append("提升：").Append(IsElevated() ? "是（管理员）" : "否").Append("\r\n");
            text.Append("窗口站：").Append(ObjectName(GetProcessWindowStation())).Append("；桌面：").Append(ObjectName(GetThreadDesktop(GetCurrentThreadId()))).Append("\r\n");
            text.Append("Explorer：").Append(ExplorerDescription()).Append("\r\n");
            try
            {
                string executable = Process.GetCurrentProcess().MainModule.FileName;
                text.Append("下载标记（MOTW）：").Append(HasMarkOfTheWeb(executable) ? "有（SmartScreen 会作为下载文件检查）" : "无").Append("\r\n");
            }
            catch (Exception) { }
            return text.ToString();
        }

        /// <summary>The parent process name and integrity: Explorer means a normal launch.</summary>
        private static string ParentDescription()
        {
            try
            {
                uint parentId = ParentProcessId();
                if (parentId == 0) return "未知";
                string name = "未知";
                try
                {
                    using (Process parent = Process.GetProcessById((int)parentId)) name = parent.ProcessName;
                }
                catch (Exception) { }
                return name + " (pid " + parentId + ")，完整性 " + IntegrityOfPid((int)parentId);
            }
            catch (Exception)
            {
                return "未知";
            }
        }

        private static uint ParentProcessId()
        {
            IntPtr snapshot = CreateToolhelp32Snapshot(0x00000002, 0);
            if (snapshot == new IntPtr(-1)) return 0;
            try
            {
                PROCESSENTRY32 entry = new PROCESSENTRY32();
                entry.dwSize = (uint)Marshal.SizeOf(typeof(PROCESSENTRY32));
                uint self = (uint)Process.GetCurrentProcess().Id;
                if (Process32First(snapshot, ref entry))
                {
                    do
                    {
                        if (entry.th32ProcessID == self) return entry.th32ParentProcessID;
                    }
                    while (Process32Next(snapshot, ref entry));
                }
                return 0;
            }
            finally
            {
                CloseHandle(snapshot);
            }
        }

        private static string ExplorerDescription()
        {
            try
            {
                foreach (Process explorer in Process.GetProcessesByName("explorer"))
                {
                    return "pid " + explorer.Id + "，会话 " + explorer.SessionId + "，完整性 " + IntegrityOfPid(explorer.Id);
                }
                return "未找到";
            }
            catch (Exception)
            {
                return "未知";
            }
        }

        private static string IntegrityOfPid(int processId)
        {
            IntPtr process = OpenProcess(0x1000, false, processId);
            if (process == IntPtr.Zero) return "无法打开";
            try
            {
                return ReadIntegrity(process);
            }
            finally
            {
                CloseHandle(process);
            }
        }

        /// <summary>Whether the file carries the Mark of the Web (Zone.Identifier stream).</summary>
        public static bool HasMarkOfTheWeb(string path)
        {
            try
            {
                IntPtr handle = CreateFileW(path + ":Zone.Identifier", 0x80000000, 7, IntPtr.Zero, 3, 0, IntPtr.Zero);
                if (handle == new IntPtr(-1)) return false;
                CloseHandle(handle);
                return true;
            }
            catch (Exception)
            {
                return false;
            }
        }

        /// <summary>Delete the Zone.Identifier stream; fails while the image is in use.</summary>
        public static bool RemoveMarkOfTheWeb(string path)
        {
            try
            {
                return DeleteFileW(path + ":Zone.Identifier");
            }
            catch (Exception)
            {
                return false;
            }
        }

        private static bool IsElevated()
        {
            try
            {
                WindowsPrincipal principal = new WindowsPrincipal(WindowsIdentity.GetCurrent());
                return principal.IsInRole(WindowsBuiltInRole.Administrator);
            }
            catch (Exception)
            {
                return false;
            }
        }

        private static string ReadIntegrityLevel()
        {
            return ReadIntegrity(GetCurrentProcess());
        }

        private static string ReadIntegrity(IntPtr process)
        {
            IntPtr token = IntPtr.Zero;
            try
            {
                if (!OpenProcessToken(process, TOKEN_QUERY, out token)) return "未知";
                int size;
                GetTokenInformation(token, TokenIntegrityLevel, IntPtr.Zero, 0, out size);
                if (size <= 0) return "未知";
                IntPtr buffer = Marshal.AllocHGlobal(size);
                try
                {
                    if (!GetTokenInformation(token, TokenIntegrityLevel, buffer, size, out size)) return "未知";
                    IntPtr sid = Marshal.ReadIntPtr(buffer);
                    // SID: revision(1) + sub-authority count(1) + identifier authority(6),
                    // then `count` little-endian DWORDs; the last one is the integrity RID.
                    int count = Marshal.ReadByte(sid, 1);
                    if (count <= 0) return "未知";
                    IntPtr last = new IntPtr(sid.ToInt64() + 8 + (count - 1) * 4);
                    uint rid = (uint)Marshal.ReadInt32(last);
                    switch (rid)
                    {
                        case 0x0000: return "Untrusted";
                        case 0x1000: return "Low";
                        case 0x2000: return "Medium";
                        case 0x3000: return "High";
                        case 0x4000: return "System";
                        case 0x5000: return "Protected";
                        default: return "0x" + rid.ToString("X");
                    }
                }
                finally
                {
                    Marshal.FreeHGlobal(buffer);
                }
            }
            catch (Exception)
            {
                return "未知";
            }
            finally
            {
                if (token != IntPtr.Zero) CloseHandle(token);
            }
        }

        private static bool IsAppContainer()
        {
            IntPtr token = IntPtr.Zero;
            try
            {
                if (!OpenProcessToken(GetCurrentProcess(), TOKEN_QUERY, out token)) return false;
                IntPtr buffer = Marshal.AllocHGlobal(4);
                try
                {
                    int size;
                    if (!GetTokenInformation(token, TokenIsAppContainer, buffer, 4, out size)) return false;
                    return Marshal.ReadInt32(buffer) != 0;
                }
                finally
                {
                    Marshal.FreeHGlobal(buffer);
                }
            }
            catch (Exception)
            {
                return false;
            }
            finally
            {
                if (token != IntPtr.Zero) CloseHandle(token);
            }
        }

        private static string ObjectName(IntPtr handle)
        {
            try
            {
                StringBuilder buffer = new StringBuilder(256);
                int needed;
                if (GetUserObjectInformation(handle, UOI_NAME, buffer, buffer.Capacity, out needed)) return buffer.ToString();
            }
            catch (Exception) { }
            return "未知";
        }
    }
}
