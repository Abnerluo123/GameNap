using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Text;

namespace GameNap
{
    // One sample for one process. A real zero after a trim is not a failed query.
    internal struct MemorySample
    {
        public static readonly MemorySample Unknown = new MemorySample(-1, -1, -1);
        public readonly long Working, PrivateWorking, Committed;
        public MemorySample(long working, long privateWorking, long committed)
        {
            Working = working;
            PrivateWorking = privateWorking >= 0 && privateWorking <= working ? privateWorking : -1;
            Committed = committed;
        }
        public long Resident { get { return PrivateWorking >= 0 ? PrivateWorking : Working; } }
    }

    internal static class Win
    {
        public const uint ProcQuery = 0x1000, ProcPause = 0xA00, Sync = 0x100000;
        public static readonly int Self = Process.GetCurrentProcess().Id;
        public static readonly int Session = Process.GetCurrentProcess().SessionId;
        public static readonly SecurityIdentifier User = WindowsIdentity.GetCurrent().User;
        [DllImport("kernel32.dll")]
        public static extern bool CloseHandle(IntPtr h);
        [DllImport("kernel32.dll", SetLastError = true)]
        public static extern IntPtr OpenProcess(uint flags, bool inherit, int pid);
        [DllImport("kernel32.dll")]
        public static extern bool GetProcessTimes(IntPtr h, out long started, out long exit, out long kernel, out long user);
        [DllImport("kernel32.dll")]
        public static extern uint WaitForSingleObject(IntPtr h, uint ms);
        [DllImport("kernel32.dll")]
        public static extern bool IsProcessCritical(IntPtr h, out bool critical);
        [DllImport("kernel32.dll")]
        public static extern bool ProcessIdToSessionId(int id, out int session);
        [DllImport("advapi32.dll")]
        static extern bool OpenProcessToken(IntPtr p, uint access, out IntPtr token);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
        static extern bool QueryFullProcessImageName(IntPtr h, int flags, StringBuilder name, ref int size);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
        static extern int GetPackageFamilyName(IntPtr process, ref int length, StringBuilder name);
        [DllImport("ntdll.dll")]
        public static extern int NtCreateProcessStateChange(out IntPtr state, uint access, IntPtr attr, IntPtr process, ulong reserved);
        [DllImport("ntdll.dll")]
        public static extern int NtChangeProcessState(IntPtr state, IntPtr process, int change, IntPtr extra, UIntPtr length, ulong reserved);
        [DllImport("psapi.dll")]
        public static extern bool EmptyWorkingSet(IntPtr h);
        [StructLayout(LayoutKind.Sequential)]
        internal struct Status
        {
            public uint Size, Load;
            public ulong Physical, Available, Page, FreePage, Virtual, FreeVirtual, Ext;
        }

        [DllImport("kernel32.dll")]
        static extern bool GlobalMemoryStatusEx(ref Status s);
        public static uint Load()
        {
            Status s = new Status();
            s.Size = (uint)Marshal.SizeOf(s);
            return GlobalMemoryStatusEx(ref s) ? s.Load : 0;
        }

        // PROCESS_MEMORY_COUNTERS_EX2 extends EX by two fields. The same buffer
        // also accepts an EX-only response on older Windows installations.
        [StructLayout(LayoutKind.Sequential)]
        internal struct Counters
        {
            public uint Size, Faults;
            public UIntPtr Peak, Working, PP, P, PN, N, File, PeakFile, PrivateUsage;
            public UIntPtr PrivateWorking;
            public ulong SharedCommit;
        }
        static readonly uint ExSize = (uint)Marshal.OffsetOf(typeof(Counters), "PrivateWorking").ToInt32();
        static readonly uint Ex2Size = (uint)Marshal.SizeOf(typeof(Counters));

        [DllImport("psapi.dll")]
        static extern bool GetProcessMemoryInfo(IntPtr h, ref Counters c, uint len);

        internal static MemorySample DecodeMemory(Counters c)
        {
            if (c.Size < ExSize) return MemorySample.Unknown;
            // Some implementations succeed after writing only the EX prefix.
            // Never use PrivateUsage (commit) to fill a missing physical reading.
            bool full = c.Size >= Ex2Size && c.PrivateWorking.ToUInt64() != ulong.MaxValue && c.SharedCommit != ulong.MaxValue;
            return new MemorySample((long)c.Working.ToUInt64(), full ? (long)c.PrivateWorking.ToUInt64() : -1, (long)c.PrivateUsage.ToUInt64());
        }

        public static MemorySample Memory(Target target)
        {
            if (target == null || target.Started <= 0) return MemorySample.Unknown;
            IntPtr p = OpenProcess(ProcQuery, false, target.Pid);
            if (p == IntPtr.Zero) return MemorySample.Unknown;
            try
            {
                if (Birth(p) != target.Started) return MemorySample.Unknown;
                var c = new Counters { Size = Ex2Size, PrivateWorking = new UIntPtr(ulong.MaxValue), SharedCommit = ulong.MaxValue };
                if (!GetProcessMemoryInfo(p, ref c, Ex2Size))
                {
                    c = new Counters { Size = ExSize };
                    if (!GetProcessMemoryInfo(p, ref c, ExSize)) return MemorySample.Unknown;
                }
                return DecodeMemory(c);
            }
            finally { CloseHandle(p); }
        }

        [DllImport("user32.dll")]
        public static extern bool IsWindow(IntPtr h);
        [DllImport("user32.dll")]
        public static extern bool IsWindowVisible(IntPtr h);
        [DllImport("user32.dll")]
        public static extern bool IsIconic(IntPtr h);
        [DllImport("user32.dll")]
        public static extern bool IsZoomed(IntPtr h);
        [DllImport("user32.dll")]
        public static extern IntPtr GetForegroundWindow();
        [DllImport("user32.dll")]
        public static extern bool SetForegroundWindow(IntPtr h);
        [DllImport("user32.dll")]
        public static extern bool ShowWindowAsync(IntPtr h, int n);
        [DllImport("user32.dll")]
        public static extern IntPtr GetWindow(IntPtr h, int rel);
        [DllImport("user32.dll", EntryPoint = "GetWindowLongW")]
        public static extern int Style(IntPtr h, int index);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        public static extern int GetClassName(IntPtr h, StringBuilder sb, int n);
        [DllImport("user32.dll")]
        public static extern uint GetWindowThreadProcessId(IntPtr h, out int id);
        [DllImport("user32.dll")]
        public static extern bool PostMessage(IntPtr h, int message, IntPtr w, IntPtr l);
        [DllImport("user32.dll")]
        public static extern short GetAsyncKeyState(int key);
        [DllImport("user32.dll")]
        public static extern IntPtr WindowFromPoint(Point pt);
        [DllImport("user32.dll")]
        public static extern IntPtr GetAncestor(IntPtr h, uint type);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        public static extern IntPtr SendMessageTimeout(IntPtr h, uint msg, IntPtr w, IntPtr l, uint flags, uint timeout, out IntPtr result);
        [DllImport("user32.dll")]
        public static extern bool GetWindowRect(IntPtr h, out Rect r);
        [DllImport("user32.dll")]
        public static extern int GetSystemMetrics(int index);
        [DllImport("user32.dll")]
        public static extern IntPtr GetSystemMenu(IntPtr h, bool reset);
        [DllImport("user32.dll")]
        public static extern uint GetMenuState(IntPtr menu, uint item, uint flags);
        [DllImport("user32.dll")]
        public static extern bool IsWindowEnabled(IntPtr h);
        [StructLayout(LayoutKind.Sequential)]
        internal struct Point
        {
            public int X, Y;
            public Point(int x, int y)
            {
                X = x;
                Y = y;
            }
        }

        [StructLayout(LayoutKind.Sequential)]
        internal struct Rect
        {
            public int Left, Top, Right, Bottom;
        }

        public delegate bool EnumFn(IntPtr h, IntPtr data);
        [DllImport("user32.dll")]
        public static extern bool EnumWindows(EnumFn fn, IntPtr data);
        public delegate IntPtr MouseFn(int code, IntPtr w, IntPtr l);
        [DllImport("user32.dll", SetLastError = true)]
        public static extern IntPtr SetWindowsHookEx(int id, MouseFn fn, IntPtr module, uint tid);
        [DllImport("user32.dll")]
        public static extern bool UnhookWindowsHookEx(IntPtr hook);
        [DllImport("user32.dll")]
        public static extern IntPtr CallNextHookEx(IntPtr hook, int code, IntPtr w, IntPtr l);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
        public static extern IntPtr GetModuleHandle(string name);
        public delegate void EventFn(IntPtr hook, uint evt, IntPtr window, int obj, int child, uint thread, uint time);
        [DllImport("user32.dll")]
        public static extern IntPtr SetWinEventHook(uint min, uint max, IntPtr module, EventFn cb, uint pid, uint tid, uint flags);
        [DllImport("user32.dll")]
        public static extern bool UnhookWinEvent(IntPtr hook);
        [DllImport("user32.dll")]
        public static extern bool SetProcessDPIAware();
        [DllImport("user32.dll")]
        public static extern bool DestroyIcon(IntPtr h);
        public static int Pid(IntPtr h)
        {
            int p;
            GetWindowThreadProcessId(h, out p);
            return p;
        }

        public static long Birth(IntPtr p)
        {
            long b, e, k, u;
            return GetProcessTimes(p, out b, out e, out k, out u) ? b : 0;
        }

        public static bool Running(IntPtr p)
        {
            return p != IntPtr.Zero && WaitForSingleObject(p, 0) == 258;
        }

        public static string Image(IntPtr p)
        {
            int n = 2048;
            var b = new StringBuilder(n);
            return QueryFullProcessImageName(p, 0, b, ref n) ? b.ToString() : null;
        }

        public static bool Packaged(IntPtr p)
        {
            int n = 512;
            var b = new StringBuilder(n);
            return GetPackageFamilyName(p, ref n, b) == 0;
        }

        public static bool Own(IntPtr p)
        {
            bool critical;
            IntPtr t;
            if (!IsProcessCritical(p, out critical) || critical || !OpenProcessToken(p, 8, out t))
                return false;
            try
            {
                using (var ident = new WindowsIdentity(t))
                {
                    return User.Equals(ident.User);
                }
            }
            catch
            {
                return false;
            }
            finally
            {
                CloseHandle(t);
            }
        }

        public static bool IsMain(IntPtr h)
        {
            if (!IsWindowVisible(h) || GetWindow(h, 4) != IntPtr.Zero || (Style(h, -20) & 0x08000080) != 0 || (Style(h, -16) & 0x40000000) != 0)
                return false;
            int pid = Pid(h);
            if (pid == 0 || pid == Self)
                return false;
            var b = new StringBuilder(128);
            GetClassName(h, b, b.Capacity);
            string c = b.ToString();
            return c != "#32770" && c != "Progman" && c != "WorkerW" && c != "Shell_TrayWnd" && c != "Windows.UI.Core.CoreWindow" && c != "ConsoleWindowClass";
        }

        public static List<IntPtr> Windows(int pid)
        {
            var a = new List<IntPtr>();
            EnumWindows(delegate (IntPtr h, IntPtr arg)
            {
                if ((pid == 0 || Pid(h) == pid) && IsMain(h))
                    a.Add(h);
                return true;
            }, IntPtr.Zero);
            return a;
        }

        public static bool Solo(IntPtr h, int pid)
        {
            if (!IsWindowEnabled(h) || Pid(h) != pid || !IsMain(h))
                return false;
            bool solo = true;
            EnumWindows(delegate (IntPtr w, IntPtr arg)
            {
                if (w != h && Pid(w) == pid && IsWindowVisible(w) && (IsMain(w) || GetWindow(w, 4) == h))
                {
                    solo = false;
                    return false;
                }

                return true;
            }, IntPtr.Zero);
            return solo;
        }

        public static void Reveal(IntPtr h, int pid, bool large, bool foreground)
        {
            if (Pid(h) != pid)
                return;
            ShowWindowAsync(h, large ? 3 : 9);
            if (foreground)
                SetForegroundWindow(h);
        }

        public static bool HitClose(IntPtr h, Point p)
        {
            Rect r;
            if (!IsWindowEnabled(h) || !GetWindowRect(h, out r))
                return false;
            // Avoid WM_NCHITTEST cross-process messages for gameplay clicks.
            if (p.Y < r.Top || p.Y > r.Top + Math.Max(75, GetSystemMetrics(4) * 3))
                return false;
            IntPtr result;
            long xy = (ushort)p.X | ((long)(ushort)p.Y << 16);
            if (SendMessageTimeout(h, 0x84, IntPtr.Zero, new IntPtr(xy), 0x22, 35, out result) == IntPtr.Zero || result.ToInt64() != 20)
                return false;
            var menu = GetSystemMenu(h, false);
            return menu == IntPtr.Zero || (GetMenuState(menu, 0xF060, 0) & 3) == 0;
        }
    }

    internal class Target
    {
        public string Path;
        public int Pid;
        public long Started;
        public IntPtr H;
        public bool Package;
        public static Target Read(IntPtr h)
        {
            int pid = Win.Pid(h), s;
            if (pid <= 4 || pid == Win.Self || !Win.ProcessIdToSessionId(pid, out s) || s != Win.Session)
                return null;
            IntPtr p = Win.OpenProcess(Win.ProcQuery, false, pid);
            if (p == IntPtr.Zero)
                return null;
            try
            {
                string path = Win.Image(p);
                long start = Win.Birth(p);
                if (start <= 0 || path == null || Policy.Blocked(path) || !Win.Own(p))
                    return null;
                return new Target
                {
                    Path = path,
                    Pid = pid,
                    H = h,
                    Started = start,
                    Package = Win.Packaged(p)
                };
            }
            finally
            {
                Win.CloseHandle(p);
            }
        }

        public bool Matches(IntPtr p)
        {
            return Win.Running(p) && Win.Pid(H) == Pid && Win.Birth(p) == Started && String.Equals(Win.Image(p), Path, StringComparison.OrdinalIgnoreCase);
        }

        public bool Same(Target b)
        {
            return b != null && Pid == b.Pid && Started == b.Started && H == b.H;
        }
    }
}
