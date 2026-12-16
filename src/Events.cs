using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Forms;

namespace GameNap
{
    // Windows reserves Alt+F4 on some desktops (RegisterHotKey error 1409).
    // Enable only an Alt+F4 filter when a managed app is foreground. No input is saved.
    // The low-level mouse callback lives on its own pump and never reads files or
    // performs suspension. It only consumes a confirmed non-client close click.
    internal sealed class CloseClicks : IDisposable
    {
        readonly Action<Target, bool> request;
        readonly Action<string, int> report;
        Control pump;
        Thread thread;
        Win.MouseFn callback, altCallback;
        IntPtr hook, altHook;
        volatile Target focus;
        volatile Target[] active = new Target[0];
        Target down;
        internal bool Installed
        {
            get
            {
                return hook != IntPtr.Zero;
            }
        }

        internal bool Armed
        {
            get
            {
                return altHook != IntPtr.Zero;
            }
        }

        public void Arm(Target t)
        {
            if (focus == t)
                return;
            focus = t;
            if (pump == null)
                return;
            pump.BeginInvoke(new Action(delegate
            {
                if (focus == null)
                {
                    if (altHook != IntPtr.Zero)
                        Win.UnhookWindowsHookEx(altHook);
                    altHook = IntPtr.Zero;
                }
                else if (altHook == IntPtr.Zero)
                {
                    altHook = Win.SetWindowsHookEx(13, altCallback, Win.GetModuleHandle(null), 0);
                    if (altHook == IntPtr.Zero && report != null)
                        report("hook.alt.failed", Marshal.GetLastWin32Error());
                }
            }));
        }

        internal bool AltClose(IntPtr foreground)
        {
            var t = focus;
            if (t == null || foreground == IntPtr.Zero || foreground != t.H || Win.Pid(t.H) != t.Pid || !Win.Solo(t.H, t.Pid))
                return false;
            request(t, true);
            return true;
        }

        IntPtr AltF4Only(int code, IntPtr msg, IntPtr info)
        {
            // WM_SYSKEYDOWN, VK_F4 and LLKHF_ALTDOWN. No character translation.
            if (code >= 0 && msg.ToInt64() == 0x104 && Marshal.ReadInt32(info) == 0x73 && (Marshal.ReadInt32(info, 8) & 0x20) != 0)
            {
                try
                {
                    if ((Win.GetAsyncKeyState(0x11) & 0x8000) == 0 && (Win.GetAsyncKeyState(0x10) & 0x8000) == 0 && AltClose(Win.GetForegroundWindow()))
                        return new IntPtr(1);
                }
                catch
                {
                }
            }

            return Win.CallNextHookEx(IntPtr.Zero, code, msg, info);
        }

        public CloseClicks(Action<Target, bool> post, Action<string, int> failed = null)
        {
            request = post;
            report = failed;
        }

        public void Set(IEnumerable<Target> list)
        {
            var next = list.ToArray();
            active = next;
            if (next.Length == 0 && thread == null)
                return;
            if (thread == null)
            {
                var ready = new ManualResetEvent(false);
                thread = new Thread(new ThreadStart(delegate
                {
                    using (pump = new Control())
                    {
                        var h = pump.Handle;
                        callback = Mouse;
                        altCallback = AltF4Only;
                        ready.Set();
                        Application.Run();
                        if (hook != IntPtr.Zero)
                            Win.UnhookWindowsHookEx(hook);
                        if (altHook != IntPtr.Zero)
                            Win.UnhookWindowsHookEx(altHook);
                    }
                }));
                thread.IsBackground = true;
                thread.SetApartmentState(ApartmentState.STA);
                thread.Start();
                ready.WaitOne();
                ready.Dispose();
            }

            pump.BeginInvoke(new Action(delegate
            {
                if (active.Length == 0)
                {
                    if (hook != IntPtr.Zero)
                        Win.UnhookWindowsHookEx(hook);
                    hook = IntPtr.Zero;
                    down = null;
                }
                else if (hook == IntPtr.Zero)
                {
                    hook = Win.SetWindowsHookEx(14, callback, Win.GetModuleHandle(null), 0);
                    if (hook == IntPtr.Zero && report != null)
                        report("hook.mouse.failed", Marshal.GetLastWin32Error());
                }
            }));
        }

        internal bool Click(int msg, Win.Point pt)
        {
            if (msg == 0x202 && down != null)
            {
                var t = down;
                down = null;
                if (Win.Pid(t.H) == t.Pid && Win.HitClose(t.H, pt))
                    request(t, false);
                return true;
            }

            if (msg == 0x201)
            {
                down = null;
                IntPtr w = Win.GetAncestor(Win.WindowFromPoint(pt), 2);
                foreach (Target t in active)
                {
                    if (t.H == w && Win.Pid(w) == t.Pid && Win.HitClose(w, pt) && Win.Solo(w, t.Pid))
                    {
                        down = t;
                        return true;
                    }
                }
            }

            return false;
        }

        IntPtr Mouse(int code, IntPtr w, IntPtr l)
        {
            if (code >= 0 && (w.ToInt64() == 0x201 || w.ToInt64() == 0x202))
            {
                try
                {
                    if (Click((int)w.ToInt64(), (Win.Point)Marshal.PtrToStructure(l, typeof(Win.Point))))
                        return new IntPtr(1);
                }
                catch
                {
                }
            }

            return Win.CallNextHookEx(IntPtr.Zero, code, w, l);
        }

        public void Dispose()
        {
            if (thread != null && thread.IsAlive)
            {
                pump.BeginInvoke(new Action(Application.ExitThread));
                thread.Join(500);
            }
        }
    }

    internal sealed class Events : NativeWindow, IDisposable
    {
        readonly Win.EventFn listener;
        readonly Action<IntPtr> window;
        readonly Action quit;
        readonly IntPtr fg, show, destroy;
        internal Action AppearanceChanged;
        internal Func<IntPtr> Foreground = Win.GetForegroundWindow;
        public Events(Action<IntPtr> win, Action stop)
        {
            window = win;
            quit = stop;
            CreateHandle(new CreateParams { Caption = "GameNap.EventHub.4402", Style = 0, ExStyle = 0x80 });
            listener = OnEvent;
            fg = Win.SetWinEventHook(3, 3, IntPtr.Zero, listener, 0, 0, 0);
            show = Win.SetWinEventHook(0x8002, 0x8003, IntPtr.Zero, listener, 0, 0, 2);
            destroy = Win.SetWinEventHook(0x8001, 0x8001, IntPtr.Zero, listener, 0, 0, 2);
        }

        void OnEvent(IntPtr id, uint ev, IntPtr h, int obj, int child, uint tid, uint time)
        {
            if (h == IntPtr.Zero || obj != 0 || child != 0)
                return;
            try
            {
                if (ev != 3 && (Win.Style(h, -16) & 0x40000000) != 0)
                    return;
                window(h);
            }
            catch
            {
            }
        }

        protected override void WndProc(ref Message m)
        {
            if ((m.Msg == 0x1A || m.Msg == 0x031A || m.Msg == 0x0320) && AppearanceChanged != null)
                AppearanceChanged();
            if (m.Msg == 0x11)
            {
                quit();
                m.Result = new IntPtr(1);
                return;
            }

            base.WndProc(ref m);
        }

        public void Dispose()
        {
            foreach (var e in new[]
            {
                fg,
                show,
                destroy
            }

            )
                if (e != IntPtr.Zero)
                    Win.UnhookWinEvent(e);
            DestroyHandle();
        }
    }
}
