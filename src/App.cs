using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using Timer = System.Windows.Forms.Timer;

namespace GameNap
{
    internal static class Entry
    {
        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        static extern IntPtr FindWindow(string cls, string title);
        internal static void DelayLogin(Action<int> delay, Func<bool> trayReady)
        {
            delay(35000);
            for (int i = 0; i < 25 && !trayReady(); i++)
                delay(2000);
        }

        [STAThread]
        internal static int Main(string[] args)
        {
            if (args.Length > 0 && args[0] == "--observe")
                return Observer.Run(args);
            bool login = args.Length > 0 && args[0] == "--login";
            if (login)
                DelayLogin(Thread.Sleep, () => FindWindow("Shell_TrayWnd", null) != IntPtr.Zero);
            string name = "Local\\GameNap.4402." + Win.User.Value;
            bool leader;
            using (var reopen = new EventWaitHandle(false, EventResetMode.AutoReset, name + ".Open"))
            using (var mutex = new Mutex(true, name, out leader))
            {
                if (!leader)
                {
                    if (!login)
                        reopen.Set();
                    return 0;
                }

                Win.SetProcessDPIAware();
                Application.EnableVisualStyles();
                Application.SetCompatibleTextRenderingDefault(false);
                try
                {
                    var s = Settings.Read();
                    Journal.Level = s.Logging;
                    if (File.Exists(Settings.FileName)) Journal.Write("session.start", null, "版本=" + typeof(Entry).Assembly.GetName().Version.ToString(3) + " 系统版本=" + Environment.OSVersion.Version.Build + " 登录启动=" + login + " 规则数=" + s.Rules.Count);
                    if (login && !s.Start)
                        return 0;
                    int rescued = Rescue.Restore(s);
                    using (var app = new Manager(s, false))
                    {
                        if (rescued > 0)
                        {
                            Journal.Write("recovery.startup", null, "窗口数=" + rescued);
                            app.Tell("异常恢复", "已尝试恢复上次隐藏的 " + rescued + " 个窗口。", false);
                        }
                        Application.ThreadException += (o,e)=>app.UiFault(e.Exception);
                        var waiter = ThreadPool.RegisterWaitForSingleObject(reopen, (o, timedOut) => app.Post(app.Show), null, Timeout.Infinite, false);
                        try
                        {
                            if (!login)
                                app.Show();
                            Application.Run();
                        }
                        finally
                        {
                            waiter.Unregister(null);
                            if (File.Exists(Settings.FileName)) Journal.Write("session.end");
                        }
                    }
                }
                catch (Exception e)
                {
                    Journal.Error("session.failed", e);
                    if (!login)
                        MessageBox.Show("GameNap 无法启动。\n" + e.Message + "\n\n配置目录：" + Settings.Dir, "GameNap", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                    return 1;
                }
            }

            return 0;
        }
    }

    internal sealed class Record
    {
        public Rule R;
        public Target T;
        public Parked Sleep;
        public NotifyIcon Tray;
        public Icon TrayArt;
        public MemorySample Memory = MemorySample.Unknown, BeforeSleep = MemorySample.Unknown;
        public void SampleMemory() { Memory = Win.Memory(T); }
        public string MemoryText { get { return Manager.Size(Memory.Resident); } }
        public string MemoryInfo { get { return "内存占用 " + MemoryText; } }
        public string MemoryHint
        {
            get
            {
                if (Memory.Resident < 0) return "暂时无法读取此应用的内存占用。";
                bool exclusive = Memory.PrivateWorking >= 0;
                string text = exclusive ? "主进程独占的物理内存：" : "主进程占用的物理内存（含共享部分）：";
                text += MemoryText;
                // Compare like with like even if only one query returned EX2.
                long before = exclusive ? BeforeSleep.PrivateWorking : BeforeSleep.Working;
                if (Sleep != null && Sleep.Frozen && before >= 0)
                    text += "\n休眠前：" + Manager.Size(before);
                if (Memory.Committed >= 0)
                    text += "\n应用申请了 " + Manager.Size(Memory.Committed) + "，不一定都在物理内存中。";
                return text;
            }
        }
        public long[] Video;
        public string Status
        {
            get
            {
                return Sleep == null ? "运行中" : Sleep.Frozen ? "已休眠" : "仅收纳";
            }
        }
    }

    internal sealed partial class Manager : IDisposable
    {
        public Settings S;
        public readonly List<Record> Items = new List<Record>();
        public Dashboard UI;
        readonly Control pump = new Control();
        public readonly bool Demo;
        internal readonly NotifyIcon root;
        internal readonly ContextMenu menu;
        readonly Observer observer = new Observer();
        readonly SafetyWatch safety = new SafetyWatch();
        internal readonly Events events;
        internal readonly CloseClicks mouse;
        readonly Timer poll = new Timer
        {
            Interval = 3000
        }, sweep = new Timer
        {
            Interval = 30000
        }, batch = new Timer
        {
            Interval = 325
        };
        readonly HashSet<IntPtr> pending = new HashSet<IntPtr>();
        readonly Dictionary<IntPtr, int> ignored = new Dictionary<IntPtr, int>();
        readonly HashSet<IntPtr> probing = new HashSet<IntPtr>();
        readonly Dictionary<string, Icon> icons = new Dictionary<string, Icon>(StringComparer.OrdinalIgnoreCase);
        readonly HashSet<int> busy = new HashSet<int>();
        bool disposed, scanningGpu, pressure, quitting;
        int high;
        public uint Load;
        public string LastMessage;
        public Icon Logo;
        public Manager(Settings s, bool demo)
        {
            S = s;
            Journal.Level = s.Logging;
            Demo = demo;
            var handle = pump.Handle;
            Logo = Icon.ExtractAssociatedIcon(Application.ExecutablePath) ?? SystemIcons.Application;
            Ink.ReadSystem();
            menu = new ContextMenu();
            menu.MenuItems.Add("打开 GameNap", (o, e) => Show());
            menu.MenuItems.Add("-");
            menu.MenuItems.Add("一键收纳全部已启用应用", (o, e) => ParkAll());
            menu.MenuItems.Add(restoreMenu);
            menu.MenuItems.Add("全部恢复", (o, e) => WakeAll());
            menu.MenuItems.Add(disableCurrent);
            menu.MenuItems.Add(exitCurrent);
            disableCurrent.Click += (o,e) => RestoreAndDisable(merged);
            exitCurrent.Click += (o,e) => { if (merged != null) ConfirmClose(merged); };
            menu.Popup += (o, e) => FillRestoreMenu();
            menu.MenuItems.Add("-");
            menu.MenuItems.Add("设置…", (o, e) => { Show(); UI.Preferences(); });
            menu.MenuItems.Add("-");
            menu.MenuItems.Add("退出 GameNap", (o, e) => Quit());
            root = new NotifyIcon { Icon = Logo, ContextMenu = menu };
            SyncTrayArt();
            root.MouseClick += RootClicked;
            root.BalloonTipClicked += (o, e) => Show();
            root.Visible = !demo;
            poll.Tick += (o, e) => Pulse();
            sweep.Tick += (o, e) => Sweep();
            batch.Tick += (o, e) => Batch();
            if (!demo)
            {
                mouse = new CloseClicks((t, shortcut) => Post(() => HandleClose(t, shortcut)),
                    (kind, error) => Post(() => Journal.Write(kind, null, "系统错误=" + error)));
                events = new Events(Changed, WakeAll);
                events.AppearanceChanged = RefreshTheme;
                foreach (var h in Win.Windows(0))
                    Queue(h);
                sweep.Start();
            }

            Load = Win.Load();
        }

        public void Post(Action a)
        {
            try
            {
                if (!disposed)
                    pump.BeginInvoke(new Action(() =>
                    {
                        if (!disposed)
                            a();
                    }));
            }
            catch (InvalidOperationException)
            {
            }
        }

        public void Show()
        {
            if (disposed)
                return;
            if (UI == null || UI.IsDisposed)
                UI = new Dashboard(this);
            UI.Home();
            UI.Show();
            if (UI.WindowState == FormWindowState.Minimized)
                UI.WindowState = FormWindowState.Normal;
            UI.Activate();
            Refresh();
            Pulse();
        }

        public bool Save()
        {
            try
            {
                Journal.Level = S.Logging;
                S.Save();
                return true;
            }
            catch (Exception ex)
            {
                Journal.Error("settings.save.failed", ex);
                Error("无法保存设置：" + ex.Message);
                return false;
            }
        }

        public void Tell(string title, string text, bool warn)
        {
            LastMessage = title + " · " + text;
            if (!Demo)
                try { root.ShowBalloonTip(7000, title, text, warn ? ToolTipIcon.Warning : ToolTipIcon.Info); }
                catch (Exception ex) { Journal.Error("notification.failed", ex); }
            if (UI != null && UI.Visible)
                UI.Invalidate();
        }

        public void Error(string text)
        {
            Tell("操作未完成", text, true);
        }

        [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
        static extern uint ExtractIconEx(string file, int index, IntPtr large, IntPtr small, uint count);
        public Icon GetIcon(Rule r)
        {
            Icon icon;
            if (icons.TryGetValue(r.Path, out icon))
                return icon;
            try
            {
                if (!Policy.Blocked(r.Path) && File.Exists(r.Path) && ExtractIconEx(r.Path,-1,IntPtr.Zero,IntPtr.Zero,0)>0)
                    icon = Icon.ExtractAssociatedIcon(r.Path);
            }
            catch
            {
            }

            icons[r.Path] = icon ?? SystemIcons.Application;
            return icons[r.Path];
        }

        internal int ObserverId
        {
            get
            {
                return observer.Id;
            }
        }

        public bool Asleep
        {
            get
            {
                return Items.Any(i => i.Sleep != null);
            }
        }

        public void Refresh()
        {
            if (disposed)
                return;
            if (collecting != null) return;
            SyncTrayArt();
            if (events != null)
            {
                var snapshot = Items.Where(Auto).Select(x => x.T).ToArray();
                mouse.Set(snapshot);
                Arm();
            }

            if (Asleep || UI != null && UI.Visible && UI.WindowState != FormWindowState.Minimized)
                poll.Start();
            else
                poll.Stop();
            if (UI != null && UI.Visible)
                UI.Redraw();
        }

        public bool Auto(Record x)
        {
            return S.Auto && x.Sleep == null && x.R.Enabled && x.R.CanPark && Win.IsWindowEnabled(x.T.H) && Win.IsWindowVisible(x.T.H) && !Items.Any(y => y != x && y.T.Pid == x.T.Pid && Win.IsWindowVisible(y.T.H));
        }

        void Arm()
        {
            var fg = events.Foreground();
            var item = S.Alt ? Items.FirstOrDefault(x => x.T.H == fg && Auto(x) && Win.Solo(fg, x.T.Pid)) : null;
            mouse.Arm(item == null ? null : item.T);
        }

        void Changed(IntPtr h)
        {
            if (disposed)
                return;
            if (h == Win.GetForegroundWindow())
                Arm();
            if (Items.Any(x => x.T.H == h))
            {
                Queue(h);
                return;
            }

            int pid = Win.Pid(h);
            if (pid == 0)
            {
                ignored.Remove(h);
                return;
            }

            if (pid == Win.Self)
                return;
            int prev;
            if (ignored.TryGetValue(h, out prev) && prev == pid)
                return;
            Queue(h);
        }

        void Queue(IntPtr h)
        {
            if (pending.Count < 512)
                pending.Add(h);
            if (!batch.Enabled)
                batch.Start();
        }

        void Batch()
        {
            batch.Stop();
            var handles = pending.ToArray();
            pending.Clear();
            bool update = false;
            foreach (IntPtr h in handles)
            {
                var rec = Items.FirstOrDefault(x => x.T.H == h);
                if (rec != null)
                {
                    if (rec.Sleep != null)
                    {
                        if (!rec.Sleep.Valid || Win.IsWindowVisible(h))
                            Wake(rec, false);
                        continue;
                    }

                    if (Win.Pid(h) != rec.T.Pid || !Win.IsMain(h))
                    {
                        Items.Remove(rec);
                        update = true;
                    }
                    else
                    {
                        update = true;
                        continue;
                    }
                }

                if (Win.IsMain(h))
                    Probe(h);
            }

            if (update)
                Refresh();
        }

        void Probe(IntPtr h)
        {
            if (!probing.Add(h))
                return;
            Task.Run(delegate
            {
                Target t = null;
                Detection d = null;
                try
                {
                    t = Target.Read(h);
                    if (t != null)
                        d = Policy.Detect(t.Path, t.Package);
                }
                catch (Exception error)
                {
                    if (t != null) Post(() => { if (S.Find(t.Path) != null) Journal.Error("app.probe.failed", error, t); });
                }

                Post(delegate
                {
                    probing.Remove(h);
                    if (!Win.IsMain(h))
                        return;
                    if (t == null || d == null)
                    {
                        ignored[h] = Win.Pid(h);
                        return;
                    }

                    if (Win.Pid(h) != t.Pid)
                        return;
                    if (!Admit(t, d))
                        ignored[h] = t.Pid;
                });
            });
        }

        internal bool Admit(Target t, Detection d)
        {
            if (Items.Any(x => x.T.Same(t)))
                return true;
            var r = S.Find(t.Path);
            if (r == null)
            {
                if (d.Skip || (!d.Certain && !d.Ask && d.Source != "Xbox"))
                    return false;
                r = d.NewRule(t.Path, false);
                S.Rules.Add(r);
                Save();
                if (d.Ask)
                    Tell("可能是游戏 · " + r.Name, "需要点 × 时收纳这个应用吗？请在 GameNap 里开启它的开关。默认不接管。", false);
            }
            else
            {
                string origin = r.Source;
                Policy.Recheck(r, d);
                if (origin != r.Source)
                    Save();
            }

            if (r.Protected && !r.Manual)
            {
                Journal.Write("app.protected", t, "", true);
                return false;
            }
            var twin = Items.FirstOrDefault(x => x.R == r && x.Sleep != null && x.T.Pid != t.Pid);
            if (twin != null && S.RestoreTwin && S.Auto && r.Enabled && r.CanPark)
            {
                Wake(twin, true);
                Tell("已恢复原窗口", r.Name + " 打开了新窗口。GameNap 没有结束任何进程。", false);
            }

            Journal.Write("app.detected", t, "启用=" + r.Enabled + " Xbox=" + r.IsXbox + " 手动添加=" + r.Manual);
            Items.Add(new Record { R = r, T = t, Memory = Win.Memory(t) });
            Refresh();
            return true;
        }

        public Rule Add(string path, bool packaged=false)
        {
            try
            {
                path = Path.GetFullPath(path);
                if (Policy.Blocked(path) || !File.Exists(path))
                    throw new Exception("请选择本机的桌面应用（.exe）。不支持系统进程、启动器和安全服务。");
                Detection d = Policy.Detect(path, packaged);
                if (path.IndexOf(@"\WindowsApps\", StringComparison.OrdinalIgnoreCase) >= 0 && d.Source != "Protected")
                    d.Source = "Xbox";
                if (d.Source == "Protected")
                    throw new Exception("检测到已知保护组件，无法接管这个应用。");
                Rule r = S.Find(path);
                bool existing = r != null;
                string oldSource=existing ? r.Source : null;
                if (r == null)
                {
                    r = d.NewRule(path, true);
                    r.Enabled = !r.IsXbox;
                    S.Rules.Add(r);
                }
                else
                    Policy.Recheck(r, d);
                bool changed=!existing || oldSource!=r.Source;
                if (changed && !Save())
                {
                    if (!existing) S.Rules.Remove(r);
                    if (UI != null) UI.Flash("保存失败，请检查配置目录的写入权限");
                    return null;
                }
                if (!Demo)
                {
                    ignored.Clear();
                    foreach (var h in Win.Windows(0))
                        Queue(h);
                }

                if (changed) Journal.Write(existing ? "rule.updated" : "rule.added", null, "启用=" + r.Enabled);
                Refresh();
                if (UI != null)
                {
                    UI.FocusRule(r);
                    UI.Flash((existing ? "已在列表中：" : "已添加：") + r.Name + (r.Enabled ? "" : "（未启用）"));
                }
                return r;
            }
            catch (Exception ex)
            {
                MessageBox.Show(UI, ex.Message, "添加应用", MessageBoxButtons.OK, MessageBoxIcon.Information);
                return null;
            }
        }

        public bool Forget(Rule r)
        {
            foreach (var x in Items.Where(x => x.R==r && x.Sleep!=null).ToArray())
                if (!Wake(x,false)) return false;
            int index=S.Rules.IndexOf(r);
            if(index<0) return false;
            S.Rules.RemoveAt(index);
            if(!Save()) { S.Rules.Insert(index,r); return false; }
            foreach(var x in Items.Where(x=>x.R==r).ToArray())
            {
                ignored[x.T.H]=x.T.Pid;
                Items.Remove(x);
            }
            Journal.Write("rule.removed");
            Refresh();
            return true;
        }

        public void Toggle(Rule r)
        {
            bool oldExperimental = r.Experimental;
            if (!r.Enabled && (r.Protected || !Policy.PermitXbox(r, UI)))
                return;
            r.Enabled = !r.Enabled;
            var live = Items.FirstOrDefault(x => x.R == r);
            Journal.Write("rule.toggle", live == null ? null : live.T, "启用=" + r.Enabled);
            if (!Save()) { r.Enabled=!r.Enabled; r.Experimental=oldExperimental; if(UI!=null) UI.Flash("保存失败，未应用更改"); }
            Refresh();
        }

        internal void HandleClose(Target target, bool shortcut = false)
        {
            var rec = Items.FirstOrDefault(x => target.Same(x.T));
            if (rec != null && Auto(rec)) Park(rec, false, shortcut);
            else Journal.Write("close.skipped", target, "原因=不符合自动收纳条件", true);
        }

        public void Park(Record x, bool manual, bool shortcut = false)
        {
            if (x.Sleep != null || !busy.Add(x.T.Pid))
                return;
            var watch = Stopwatch.StartNew();
            var group = collecting;
            try
            {
                var r = x.R;
                var t = x.T;
                Journal.Write("park.begin", t, "来源=" + (group != null ? "一键收纳" : manual ? "单独操作" : shortcut ? "Alt+F4" : "标题栏关闭") + " 方式=" + (r.TrayOnly ? "仅收纳" : "休眠"));
                var d = Policy.Detect(t.Path, t.Package);
                Policy.Recheck(r, d);
                if (r.IsXbox && !r.Experimental && manual)
                {
                    if (!Policy.PermitXbox(r, UI))
                        return;
                    Save();
                }

                if (!r.CanPark)
                {
                    Save();
                    throw new Exception("应用受保护，或尚未确认启用 Xbox 实验功能。");
                }

                if (Items.Any(z => z.T.Pid == t.Pid && z.Sleep != null))
                    throw new Exception("这个进程已经收纳到托盘。");
                if (Asleep && !observer.Alive)
                {
                    safety.ReleaseNow();
                    WakeAll();
                    throw new InvalidOperationException("恢复助手已停止，已取消收纳并尝试恢复其他应用。");
                }
                var item = new Parked(t,safety);
                try
                {
                    Rescue.Prepare(t);
                    var before = r.TrayOnly ? MemorySample.Unknown : Win.Memory(t);
                    item.Park(observer, !r.TrayOnly, (r.Memory < 0 ? S.Memory : r.Memory) == 2);
                    x.Sleep = item;
                    x.BeforeSleep = before;
                    x.SampleMemory();
                    if (group == null) SyncTrayArt();
                }
                catch
                {
                    item.Wake(false);
                    observer.Forget(t);
                    item.Dispose();
                    Rescue.ClearIfSafe(t);
                    x.Sleep = null;
                    x.BeforeSleep = MemorySample.Unknown;
                    DropTray(x);
                    if (!Asleep)
                        observer.Dispose();
                    throw;
                }

                Journal.Write("park.success", t, (item.Frozen ? "已休眠" : "仍在运行") + " 耗时=" + watch.ElapsedMilliseconds + "ms");
                if (group != null)
                {
                    if (item.Frozen) group.Frozen++; else group.Hidden++;
                    if (!r.Silent && S.Notify != 2 && (S.Notify == 0 || !r.Notified))
                    {
                        group.Announce = true;
                        if (!r.Notified) { r.Notified = true; group.SaveRules = true; }
                    }
                    return;
                }
                if (!r.Silent && S.Notify != 2 && (S.Notify == 0 || !r.Notified))
                {
                    string title = r.Name + (item.Frozen ? " 已休眠" : " 已收纳到托盘");
                    string text = (item.Frozen ? "应用尚未退出，主进程已暂停。" : "应用尚未退出，仍在后台运行。") + (merged==x ? "原托盘图标已换成应用图标，左键恢复，右键可退出应用。" : "左键单击该应用的托盘图标可恢复，右键可选择退出。");
                    LastMessage = title + " · " + text;
                    if (!Demo)
                        try
                        {
                            (x.Tray ?? root).ShowBalloonTip(6500, title, text, ToolTipIcon.Info);
                        }
                        catch (Exception ex)
                        {
                            Journal.Error("notification.failed", ex, t);
                            Tell(title, text, false);
                        }

                    if (!r.Notified)
                    {
                        r.Notified = true;
                        Save();
                    }
                }
            }
            catch (Exception ex)
            {
                Journal.Error("park.failed", ex, x.T);
                if (group != null)
                {
                    group.Failed++;
                    group.Problem(x.R.Name + "：" + ex.Message);
                }
                else Error(ex.Message);
            }
            finally
            {
                busy.Remove(x.T.Pid);
                Refresh();
            }
        }

        void RestoreAndDisable(Record x)
        {
            if (x != null && x.Sleep != null && Wake(x, true))
            {
                x.R.Enabled = false;
                Save();
                Refresh();
            }
        }

        // This is called only when an application really needs a separate slot.
        NotifyIcon MakeTray(Record x)
        {
            var m = new ContextMenu();
            m.MenuItems.Add("恢复  ·  " + x.R.Name.Replace("&", "&&"), (o,e) => Wake(x, true));
            m.MenuItems.Add("恢复并停用收纳", (o,e) => RestoreAndDisable(x));
            m.MenuItems.Add("管理此应用", (o,e) => { Show(); UI.FocusRule(x.R); });
            m.MenuItems.Add("-");
            m.MenuItems.Add("彻底退出应用…", (o,e) => ConfirmClose(x));
            var icon = new NotifyIcon { Icon = GetIcon(x.R), ContextMenu = m, Text = Tip(x) };
            try { UpdateArt(icon, GetIcon(x.R), ref x.TrayArt); }
            catch (Exception ex) { Journal.Error("tray.fallback", ex, x.T); }
            icon.MouseClick += (o,e) => { if (e.Button == MouseButtons.Left) Wake(x,true); };
            icon.BalloonTipClicked += (o,e) => Wake(x,true);
            try { icon.Visible = !Demo; }
            catch { icon.Dispose(); m.Dispose(); if (x.TrayArt != null) { x.TrayArt.Dispose(); x.TrayArt = null; } throw; }
            return icon;
        }

        static string Tip(Record x)
        {
            string n = x.R.Name;
            if (n.Length > 18)
                n = n.Substring(0, 17) + "…";
            var tip = n + " · " + x.Status + "\n" + Duration(x.Sleep) + "  " + x.MemoryInfo + " · 单击恢复";
            return tip.Length > 63 ? tip.Substring(0, 63) : tip;
        }

        static void DropTray(Record x)
        {
            if (x.Tray == null)
                return;
            var m = x.Tray.ContextMenu;
            x.Tray.Visible = false;
            x.Tray.Dispose();
            if (m != null)
                m.Dispose();
            x.Tray = null;
            if (x.TrayArt != null) { x.TrayArt.Dispose(); x.TrayArt = null; }
        }

        public void ConfirmClose(Record x)
        {
            var selected=x.Sleep;
            if (selected==null || !Items.Contains(x)) return;
            if (MessageBox.Show(UI != null && UI.Visible ? UI : null, "确认退出 " + x.R.Name + "？\n\nGameNap 将先恢复应用，再请求正常关闭。未保存的进度可能会丢失。如果应用提示保存，请在应用内确认。", "彻底退出应用", MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2) != DialogResult.Yes)
                return;
            if (x.Sleep==selected && Items.Contains(x)) RequestClose(x);
        }

        internal void RequestClose(Record x)
        {
            if (x.Sleep==null || !Items.Contains(x) || !Wake(x,true)) return;
            var current=Target.Read(x.T.H);
            if (x.T.Same(current) && String.Equals(x.T.Path,current.Path,StringComparison.OrdinalIgnoreCase))
                Journal.Write(Win.PostMessage(x.T.H, 0x10, IntPtr.Zero, IntPtr.Zero) ? "exit.requested" : "exit.request.failed", x.T);
        }

        public bool Wake(Record x, bool focus)
        {
            if (x.Sleep == null)
                return true;
            if (!busy.Add(x.T.Pid))
                return false;
            try
            {
                var held = x.Sleep;
                var watch = Stopwatch.StartNew();
                Journal.Write("restore.begin", x.T, "切到前台=" + focus, true);
                held.Wake(focus);
                for (int n = 0; n < 30 && held.Valid && !Win.IsWindowVisible(x.T.H); n++)
                    Thread.Sleep(10);
                if (held.Valid && !Win.IsWindowVisible(x.T.H))
                {
                    Journal.Write("restore.timeout", x.T);
                    Error("进程已恢复，但窗口仍被隐藏。请再点一次该应用的托盘图标。");
                    return false;
                }

                if (held.Valid) x.SampleMemory();
                if (focus && held.Valid)
                    Win.SetForegroundWindow(x.T.H);
                observer.Forget(x.T);
                Rescue.Clear(x.T);
                LastMessage = null;
                bool gone = !held.Valid;
                Journal.Write(gone ? "restore.target_gone" : "restore.success", x.T, "耗时=" + watch.ElapsedMilliseconds + "ms 收纳时长=" + (long)(DateTime.UtcNow - held.Since).TotalSeconds + "秒");
                held.Dispose();
                x.Sleep = null;
                x.BeforeSleep = MemorySample.Unknown;
                DropTray(x);
                if (gone)
                    Items.Remove(x);
                if (!Asleep)
                    observer.Dispose();
                return true;
            }
            finally
            {
                busy.Remove(x.T.Pid);
                Refresh();
            }
        }

        internal void WakeAll()
        {
            foreach (var x in Items.Where(z => z.Sleep != null).ToArray())
                Wake(x, false);
        }

        internal void UiFault(Exception error)
        {
            safety.ReleaseNow();
            Journal.Error("ui.exception",error);
            Error("界面发生异常，已尝试解除所有休眠并恢复窗口。");
        }

        internal void Pulse()
        {
            safety.Beat();
            if (Items.Any(x=>x.Sleep!=null && x.Sleep.Emergency))
            {
                Journal.Write("recovery.watchdog");
                foreach(var rec in Items.Where(x=>x.Sleep!=null && x.Sleep.Emergency).ToArray()) Wake(rec,false);
                Tell("GameNap 安全恢复","检测到界面异常或长时间无响应，已尝试恢复受影响的应用。请检查游戏并保存进度。",true);
            }
            if (Asleep && !observer.Alive)
            {
                safety.ReleaseNow();
                Journal.Write("observer.lost");
                WakeAll();
                Error("恢复助手已停止，已尝试恢复所有收纳的应用。");
            }

            foreach (var x in Items.ToArray())
            {
                if (x.Sleep != null && (!x.Sleep.Valid || Win.IsWindowVisible(x.T.H)))
                {
                    Wake(x, false);
                    continue;
                }

                if (x.Sleep == null && Win.Pid(x.T.H) != x.T.Pid)
                {
                    Items.Remove(x);
                    Refresh();
                    continue;
                }

                x.SampleMemory();
                if (x.Sleep != null) RefreshTip(x);
            }

            Load = Win.Load();
            if (UI == null || !UI.Visible || UI.WindowState == FormWindowState.Minimized)
                return;
            UI.Invalidate();
            if (!Demo && UI.InLibrary && Items.Count > 0 && !scanningGpu)
            {
                scanningGpu = true;
                Task.Run(delegate
                {
                    var result = Video.Snapshot();
                    Post(delegate
                    {
                        scanningGpu = false;
                        foreach (var x in Items)
                            result.TryGetValue(x.T.Pid, out x.Video);
                        if (UI != null && UI.Visible)
                            UI.Invalidate();
                    });
                });
            }
        }

        void Sweep()
        {
            foreach (var x in Items.ToArray())
                if (x.Sleep == null && (!Win.IsMain(x.T.H) || Win.Pid(x.T.H) != x.T.Pid))
                {
                    Items.Remove(x);
                    Refresh();
                }

            foreach (var h in Win.Windows(0))
            {
                int last;
                if ((!ignored.TryGetValue(h, out last) || last != Win.Pid(h)) && !Items.Any(z => z.T.H == h))
                    Queue(h);
            }

            Arm();
            if (ignored.Count > 400)
                ignored.Clear();
            if (!Asleep)
            {
                pressure = false;
                high = 0;
                return;
            }

            Load = Win.Load();
            if (Load < 80)
                pressure = false;
            if (Load < 85)
            {
                high = 0;
                return;
            }

            if (++high < 2)
                return;
            if (!pressure && S.Alerts)
            {
                pressure = true;
                Tell("系统内存占用已达 " + Load + "%", "单击查看已收纳的应用。GameNap 不会自动关闭它们。", true);
            }

            var trim = Items.Where(x => x.Sleep != null && x.Sleep.Frozen && !x.Sleep.Trimmed && (x.R.Memory < 0 ? S.Memory : x.R.Memory) == 1 && (DateTime.UtcNow - x.Sleep.Since).TotalMinutes >= 10).OrderBy(x => x.Sleep.Since).FirstOrDefault();
            if (trim != null)
            {
                Journal.Write(trim.Sleep.Trim() ? "trim.ok" : "trim.denied", trim.T, "策略=智能优化");
                trim.SampleMemory();
                RefreshTip(trim);
                if (UI != null && UI.Visible) UI.Invalidate();
            }
        }

        public static string Size(long b)
        {
            if(b<0) return "—";
            if(b==0) return "0 B";
            if(b<1024) return b+" B";
            if(b<1048576) return (b/1024d).ToString("0.#")+" KB";
            if(b<1073741824) return (b/1048576d).ToString("0.#")+" MB";
            return (b/1073741824d).ToString("0.00")+" GB";
        }

        public static string Duration(Parked item)
        {
            var d = DateTime.UtcNow - item.Since;
            return d.TotalMinutes < 1 ? "不足 1 分钟" : d.TotalHours < 1 ? (int)d.TotalMinutes + " 分钟" : (int)d.TotalHours + " 小时 " + d.Minutes + " 分钟";
        }

        public void Quit()
        {
            if (quitting)
                return;
            quitting = true;
            try
            {
                if (Asleep && MessageBox.Show("要先恢复已收纳的应用，再退出 GameNap 吗？", "退出 GameNap", MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes)
                    return;
                WakeAll();
                if (!Asleep)
                    Application.ExitThread();
                else
                    Show();
            }
            finally
            {
                quitting = false;
            }
        }

        public void Dispose()
        {
            if (disposed)
                return;
            disposed = true;
            try { WakeAll(); } finally { safety.Dispose(); }
            poll.Dispose();
            batch.Dispose();
            sweep.Dispose();
            if (events != null)
                events.Dispose();
            if (mouse != null)
                mouse.Dispose();
            foreach (var x in Items)
            {
                if (x.Sleep != null)
                {
                    x.Sleep.Wake(false);
                    x.Sleep.Dispose();
                }

                DropTray(x);
            }

            observer.Dispose();
            root.Visible = false;
            root.Dispose();
            if (trayLogo != null) trayLogo.Dispose();
            menu.Dispose();
            if (UI != null)
                UI.Dispose();
            pump.Dispose();
            foreach (var icon in icons.Values)
                if (icon != SystemIcons.Application)
                    icon.Dispose();
            Logo.Dispose();
        }
    }
}
