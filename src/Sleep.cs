using System;
using System.IO;
using System.Collections.Generic;
using System.Diagnostics;
using System.Threading;
using System.Windows.Forms;

namespace GameNap
{
    // The UI is the sole owner of the state handle. Windows removes our suspend
    // when this handle closes, even if the UI process dies without a finally block.
    // The observer never has authority to suspend or terminate anything.
    internal sealed class Observer : IDisposable
    {
        Process child;
        public bool Alive
        {
            get
            {
                return child != null && !child.HasExited;
            }
        }

        public int Id
        {
            get
            {
                return child.Id;
            }
        }

        void Command(string cmd)
        {
            child.StandardInput.WriteLine(cmd);
            child.StandardInput.Flush();
            var response = child.StandardOutput.ReadLineAsync();
            if (!response.Wait(2500) || response.Result != "OK")
                throw new IOException("恢复助手未就绪，已取消收纳。");
        }

        public void Track(Target t, bool max)
        {
            if (!Alive)
            {
                Dispose();
                var info = new ProcessStartInfo(Application.ExecutablePath, "--observe " + Win.Self)
                {
                    UseShellExecute = false,
                    CreateNoWindow = true,
                    RedirectStandardInput = true,
                    RedirectStandardOutput = true,
                    WindowStyle = ProcessWindowStyle.Hidden
                };
                child = Process.Start(info);
            }

            Command("+ " + t.Pid + " " + t.Started + " " + t.H.ToInt64() + " " + (max ? 1 : 0));
        }

        public void Forget(Target t)
        {
            if (Alive)
                try
                {
                    Command("- " + t.Pid);
                }
                catch
                {
                    Dispose();
                }
        }

        public void Dispose()
        {
            if (child != null)
            {
                try
                {
                    child.StandardInput.Close();
                }
                catch
                {
                }

                child.Dispose();
                child = null;
            }
        }

        class Watched
        {
            public long Birth;
            public IntPtr H;
            public bool Max;
        }

        public static int Run(string[] args)
        {
            int parent;
            if (args.Length != 2 || !Int32.TryParse(args[1], out parent) || !Console.IsInputRedirected || !Console.IsOutputRedirected)
                return 2;
            IntPtr p = Win.OpenProcess(Win.ProcQuery | Win.Sync, false, parent);
            if (p == IntPtr.Zero)
                return 3;
            if (!String.Equals(Win.Image(p), Application.ExecutablePath, StringComparison.OrdinalIgnoreCase) || !Win.Own(p))
            {
                Win.CloseHandle(p);
                return 4;
            }

            var map = new Dictionary<int, Watched>();
            try
            {
                using (var input = new StreamReader(Console.OpenStandardInput()))
                using (var output = new StreamWriter(Console.OpenStandardOutput()))
                {
                    output.AutoFlush = true;
                    string line;
                    while ((line = input.ReadLine()) != null)
                    {
                        var fields = line.Split(' ');
                        int id = Int32.Parse(fields[1]);
                        if (fields[0] == "-")
                            map.Remove(id);
                        else if (fields[0] == "+" && fields.Length == 5)
                            map[id] = new Watched
                            {
                                Birth = Int64.Parse(fields[2]),
                                H = new IntPtr(Int64.Parse(fields[3])),
                                Max = fields[4] == "1"
                            };
                        else
                            break;
                        output.WriteLine("OK");
                    }
                }
            }
            catch
            {
            }
            finally
            {
                if (map.Count != 0)
                {
                    Win.WaitForSingleObject(p, 700);
                    foreach (var pair in map)
                    {
                        var v = pair.Value;
                        IntPtr h = Win.OpenProcess(Win.ProcQuery | Win.Sync, false, pair.Key);
                        try
                        {
                            if (Win.Running(h) && Win.Own(h) && Win.Birth(h) == v.Birth && Win.Pid(v.H) == pair.Key)
                                Win.Reveal(v.H, pair.Key, v.Max, false);
                        }
                        finally
                        {
                            if (h != IntPtr.Zero)
                                Win.CloseHandle(h);
                        }
                    }
                }

                Win.CloseHandle(p);
            }

            return 0;
        }
    }

    internal sealed class Parked : IDisposable
    {
        public readonly Target App;
        public readonly DateTime Since = DateTime.UtcNow;
        IntPtr process, state;
        readonly object stateGate=new object();
        readonly SafetyWatch safety;
        bool hiding, disposed, restored;
        internal volatile bool Emergency;
        public bool Max, Trimmed;
        public bool Frozen
        {
            get
            {
                lock(stateGate) return state != IntPtr.Zero && suspended;
            }
        }

        public bool Alive
        {
            get
            {
                return Win.Running(process);
            }
        }

        public bool Valid
        {
            get
            {
                return Alive && Win.Pid(App.H) == App.Pid;
            }
        }

        bool suspended;
        public Parked(Target t,SafetyWatch safety=null)
        {
            this.safety=safety;
            App = t;
        }

        public void Park(Observer observer, bool freeze, bool trim)
        {
            if (!Win.Solo(App.H, App.Pid))
            {
                Journal.Write("park.refused", App, "原因=多个窗口或对话框");
                throw new InvalidOperationException("请先关闭此应用的其他窗口或对话框。");
            }
            process = Win.OpenProcess(Win.ProcQuery | Win.Sync | (freeze ? Win.ProcPause : 0), false, App.Pid);
            if (!App.Matches(process) || !Win.Own(process) || Policy.Blocked(App.Path))
            {
                Journal.Write("park.refused", App, "原因=" + (process == IntPtr.Zero ? "访问被拒绝" : "进程身份或规则不符"));
                throw new InvalidOperationException("没有操作权限，或窗口对应的进程已变化。");
            }
            Max = Win.IsZoomed(App.H);
            try
            {
                if (freeze)
                {
                    int status = Win.NtCreateProcessStateChange(out state, 1, IntPtr.Zero, process, 0);
                    if (status < 0)
                    {
                        Journal.Write("state.create.failed", App, "状态码=0x" + status.ToString("X8"));
                        state = IntPtr.Zero;
                        throw new InvalidOperationException("Windows 拒绝了休眠请求（0x" + status.ToString("X8") + "）。请尝试“仅收纳到托盘”。");
                    }
                }

                observer.Track(App, Max);
                Journal.Write("observer.ready", App, "最大化=" + Max, true);
                if (!App.Matches(process) || !Win.Solo(App.H, App.Pid))
                    throw new InvalidOperationException("窗口状态已变化，已取消收纳。");
                if(safety!=null) safety.Track(this);
                bool hideSent;
                lock(stateGate)
                {
                    CheckLease();
                    hiding=true;
                    hideSent=Win.ShowWindowAsync(App.H,0);
                }
                if (!hideSent)
                {
                    Journal.Write("window.hide.failed", App);
                    throw new InvalidOperationException("无法隐藏这个窗口。");
                }
                for (int n = 0; n < 75 && Win.IsWindowVisible(App.H); n++)
                    Thread.Sleep(8);
                if (Win.IsWindowVisible(App.H) || !Valid || !observer.Alive)
                {
                    Journal.Write("window.hide.timeout", App, "恢复助手正常=" + observer.Alive + " 窗口有效=" + Valid);
                    throw new InvalidOperationException("窗口未能隐藏，已取消收纳。");
                }
                Journal.Write("window.hidden", App, "", true);
                if (freeze)
                {
                    int status;
                    lock(stateGate)
                    {
                        CheckLease();
                        status=Win.NtChangeProcessState(state,process,0,IntPtr.Zero,UIntPtr.Zero,0);
                        suspended=status>=0;
                    }
                    if (status < 0)
                    {
                        Journal.Write("state.pause.failed", App, "状态码=0x" + status.ToString("X8"));
                        throw new InvalidOperationException("休眠失败（0x" + status.ToString("X8") + "），正在恢复窗口。");
                    }
                    if (trim)
                        Journal.Write(Trim() ? "trim.ok" : "trim.denied", App, "策略=立即修剪");
                }
                lock(stateGate) CheckLease();
            }
            catch (EntryPointNotFoundException)
            {
                Rollback(observer);
                throw new InvalidOperationException("安全休眠需要 Windows 11，请尝试“仅收纳到托盘”。");
            }
            catch
            {
                Rollback(observer);
                throw;
            }
        }

        void Rollback(Observer observer)
        {
            Wake(false);
            observer.Forget(App);
            Journal.Write("park.rollback", App);
        }

        public bool Trim()
        {
            if (!Frozen || !Valid || Trimmed)
                return false;
            Trimmed = true;
            IntPtr q = Win.OpenProcess(Win.ProcQuery | Win.Sync | 0x100, false, App.Pid);
            if (q == IntPtr.Zero)
                return false;
            try
            {
                return App.Matches(q) && Win.EmptyWorkingSet(q);
            }
            finally
            {
                Win.CloseHandle(q);
            }
        }

        void CheckLease()
        {
            if(Emergency || restored || disposed) throw new InvalidOperationException("已触发安全恢复，本次收纳已取消。");
        }
        void ReleaseState()
        {
            if(state==IntPtr.Zero) return;
            // Close exactly our own state-change handle, never resume arbitrary
            // threads or undo a pause owned by someone else.
            Win.CloseHandle(state);
            state=IntPtr.Zero;
            suspended=false;
        }
        internal void ReleaseForSafety()
        {
            lock(stateGate)
            {
                if(restored || disposed) return;
                Emergency=true;
                ReleaseState();
            }
        }
        internal void RevealForSafety()
        {
            lock(stateGate)
            {
                if(!Emergency || restored || disposed || !hiding || !Valid) return;
                Win.Reveal(App.H,App.Pid,Max,false);
            }
        }
        public void Wake(bool foreground)
        {
            lock(stateGate)
            {
                if(disposed) return;
                restored=true;
                ReleaseState();
                if(hiding && Valid) Win.Reveal(App.H,App.Pid,Max,foreground);
            }
            if(safety!=null) safety.Forget(this);
        }
        public void Dispose()
        {
            lock(stateGate)
            {
                if(disposed) return;
                disposed=true;
                ReleaseState();
                if(hiding && !restored && Valid) Win.Reveal(App.H,App.Pid,Max,false);
                if(process!=IntPtr.Zero)
                {
                    Win.CloseHandle(process);
                    process=IntPtr.Zero;
                }
            }
            if(safety!=null) safety.Forget(this);
        }
    }
}
