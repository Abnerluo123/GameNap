using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Management;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Windows.Forms;

namespace GameNap
{
    class Tests
    {
        const string LOG = "tests.txt";
        static int passed;
        static string dir;
        static void Log(string text)
        {
            File.AppendAllText(LOG, text + Environment.NewLine);
        }

        static void Check(bool result, string text)
        {
            if (!result)
                throw new Exception("FAILED: " + text);
            Log("PASS " + (++passed) + "  " + text);
        }

        static void Pump(int ms)
        {
            var w = Stopwatch.StartNew();
            do
            {
                Application.DoEvents();
                Thread.Sleep(12);
            }
            while (w.ElapsedMilliseconds < ms);
        }

        static bool Wait(Func<bool> condition, int timeout)
        {
            var w = Stopwatch.StartNew();
            while (!condition() && w.ElapsedMilliseconds < timeout)
                Pump(30);
            return condition();
        }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        struct SI
        {
            public int cb;
            public string reserved, desktop, title;
            public int x, y, xs, ys, cx, cy, attr, flags;
            public short show, cb2;
            public IntPtr reserved2, input, output, error;
        }

        [StructLayout(LayoutKind.Sequential)]
        struct PI
        {
            public IntPtr process, thread;
            public int pid, tid;
        }

        [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        static extern IntPtr CreateDesktop(string name, IntPtr device, IntPtr mode, uint flags, uint access, IntPtr security);
        [DllImport("user32.dll")]
        static extern bool CloseDesktop(IntPtr desk);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        static extern bool CreateProcess(string path, StringBuilder cmd, IntPtr sa, IntPtr ta, bool inherit, int flags, IntPtr env, string cwd, ref SI si, out PI pi);
        [DllImport("kernel32.dll")]
        static extern bool GetExitCodeProcess(IntPtr p, out int code);
        // Never switch desktops or send synthetic input. All UI tests are on a new,
        // non-interactive desktop, not on top of the user's windows.
        static int Isolate()
        {
            string name = "GameNapTests" + Guid.NewGuid().ToString("N");
            var desk = CreateDesktop(name, IntPtr.Zero, IntPtr.Zero, 0, 0x1ff, IntPtr.Zero);
            if (desk == IntPtr.Zero)
                throw new System.ComponentModel.Win32Exception();
            try
            {
                var si = new SI
                {
                    desktop = name,
                    cb = Marshal.SizeOf(typeof(SI))
                };
                PI pi;
                string exe = Path.GetFullPath("ChecksWin.exe");
                File.WriteAllText(LOG, "");
                if (!CreateProcess(exe, new StringBuilder("\"" + exe + "\" --run"), IntPtr.Zero, IntPtr.Zero, false, 0x08000000, IntPtr.Zero, Environment.CurrentDirectory, ref si, out pi))
                    throw new System.ComponentModel.Win32Exception();
                Win.CloseHandle(pi.thread);
                try
                {
                    int result;
                    if (Win.WaitForSingleObject(pi.process, 130000) != 0)
                        return 5;
                    GetExitCodeProcess(pi.process, out result);
                    return result;
                }
                finally
                {
                    Console.WriteLine(File.ReadAllText(LOG));
                    Win.CloseHandle(pi.process);
                }
            }
            finally
            {
                CloseDesktop(desk);
            }
        }

        class Game : IDisposable
        {
            public Process P;
            public Target T;
            public string FileBase;
            public string Beat
            {
                get
                {
                    using (var st = new StreamReader(new FileStream(FileBase, FileMode.Open, FileAccess.Read, FileShare.ReadWrite)))
                        return st.ReadToEnd();
                }
            }

            public Game(string exe, bool multi = false)
            {
                FileBase = Path.Combine(dir, Guid.NewGuid().ToString("N"));
                P = Process.Start(new ProcessStartInfo(exe, "\"" + FileBase + "\"" + (multi ? " multi" : "")) { UseShellExecute = false });
                if (!Wait(() => File.Exists(FileBase + ".window") && File.Exists(FileBase), 4000))
                    throw new Exception("Mock failed to start");
                Pump(100);
                T = Target.Read(new IntPtr(Int64.Parse(File.ReadAllText(FileBase + ".window"))));
                if (T == null || T.Pid != P.Id)
                    throw new Exception("Mock not recognized on isolated desktop");
            }

            public void Dispose()
            {
                try
                {
                    if (!P.HasExited)
                    {
                        P.CloseMainWindow();
                        if (!P.WaitForExit(500))
                        {
                            P.Kill();
                            P.WaitForExit(1200);
                        }
                    }
                }
                finally
                {
                    P.Dispose();
                }
            }
        }

        static void Capture(Form f, string name)
        {
            f.Show();
            Pump(130);
            using (var b = new Bitmap(f.Width, f.Height))
            {
                f.DrawToBitmap(b, new Rectangle(0, 0, f.Width, f.Height));
                b.Save(name + ".png");
            }
        }

        static string Make(string folder, string basename, params string[] markers)
        {
            var root = Path.Combine(dir, folder);
            Directory.CreateDirectory(root);
            string path = Path.Combine(root, basename + ".exe");
            File.Copy("Mock.exe", path, true);
            foreach (string marker in markers)
                File.WriteAllText(Path.Combine(root, marker), "");
            return path;
        }

        static int Crash(string[] a)
        {
            var t = Target.Read(new IntPtr(long.Parse(a[1])));
            if (t == null || Path.GetFileName(t.Path) != "Mock.exe" || !t.Path.StartsWith(Environment.CurrentDirectory, StringComparison.OrdinalIgnoreCase) || t.Pid != Int32.Parse(a[2]))
                return 6;
            var o = new Observer();
            var h = new Parked(t);
            h.Park(o, true, false);
            File.WriteAllText(a[3], "ready");
            Thread.Sleep(12000);
            h.Wake(false);
            o.Dispose();
            return 0;
        }

        // Exercise the actual .NET Framework notification callback translation.
        // No system input: only the test process's NotifyIcon receives messages.
        static void TrayMessage(NotifyIcon icon, params int[] messages)
        {
            var flags = System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic;
            var type = typeof(NotifyIcon);
            var host = (NativeWindow)type.GetField("window",flags).GetValue(icon);
            int id = (int)type.GetField("id",flags).GetValue(icon);
            foreach (int code in messages)
            {
                if (host.Handle == IntPtr.Zero || !Win.PostMessage(host.Handle, 0x800, (IntPtr)id, (IntPtr)code))
                    throw new Exception("Could not post to private NotifyIcon");
            }
            Pump(100);
        }

        static void TrayAndLogs(string mock, string game, string xbox, string unknown)
        {
            string original = Settings.Dir;
            Settings.Dir = Path.Combine(dir, "sandbox-settings");
            try
            {
                Journal.Level = 0;
                Journal.Write("disabled");
                Check(!Directory.Exists(Settings.Dir), "Disabled logging writes no directory or files");
                Directory.CreateDirectory(Settings.Dir);
                File.WriteAllText(Settings.FileName, "{\"Rules\":[{\"Path\":\"C:\\\\Example\\\\old.exe\",\"Source\":\"保护程序\",\"Name\":\"old\",\"Enabled\":true}]}");
                var migrated=Settings.Read();
                Check(migrated.Logging==0 && migrated.Opacity==85 && migrated.Rules.First().Protected && !migrated.Rules.First().CanPark, "Legacy settings keep protection flags, opacity and log defaults");
                Check(migrated.SingleTray, "Existing settings default to single-slot mode");
                File.WriteAllText(Settings.FileName,"{\"Logging\":1,\"Rules\":[]}");
                File.WriteAllText(Journal.Current,"existing record\r\n");
                Check(Settings.Read().Logging==0 && new Settings().Logging==0 && Journal.Read().Contains("existing record"),"New and v0.3 profiles disable recording without erasing prior logs");
                var s=new Settings { Auto=false, Logging=2, Opacity=70, SingleTray=false };
                s.Save(); var loaded=Settings.Read();
                Check(loaded.Opacity==70 && loaded.Logging==2 && !loaded.Auto && !loaded.SingleTray, "Tray opacity and log preference survive restart");
                s.SingleTray = true;
                using(var art=TrayArt.Pixels(null,50,32))
                {
                    int max=0;
                    for (int y=0;y<32;y++) for(int x=0;x<32;x++) max=Math.Max(max, art.GetPixel(x,y).A);
                    Check(max>=126 && max<=129 && art.GetPixel(0,0).A==0,"Logo pixels keep transparent corners and 50% opacity");
                }
                using(var strip = new Bitmap(480,128))
                using(var brush = Graphics.FromImage(strip))
                {
                    brush.Clear(Color.FromArgb(26,28,34));
                    brush.FillRectangle(Brushes.White,0,64,480,64);
                    for (int row=0;row<2;row++)
                    {
                        Ink.Set(row==0,row==1);
                        int x=0;
                        foreach(var alpha in TrayArt.Levels)
                        {
                            foreach(var size in new[]{16,24,32})
                            {
                                using(var mark = TrayArt.Pixels(null,alpha,size))
                                {
                                    brush.DrawImageUnscaled(mark,x+(40-size)/2,row*64+(64-size)/2);
                                    if (size==32 && alpha==100)
                                    {
                                        int blank=0;
                                        for(int i=0;i<size;i++) for(int j=0;j<size;j++) if(mark.GetPixel(i,j).A==0) blank++;
                                        Check(blank>size*size/2 && mark.GetPixel(0,16).A==0 && mark.GetPixel(16,0).A==0, "Floating glyph has no tile, outline or white matte, theme="+row);
                                    }
                                }
                                x+=40;
                            }
                        }
                    }
                    strip.Save("glyphs.png");
                }
                Ink.ReadSystem();
                foreach(int opacity in TrayArt.Levels)
                {
                    using(var icon=TrayArt.Create(null,opacity))using(var pixels=icon.ToBitmap()){
                        int max=0; for (int y=0;y<pixels.Height;y++) for(int x=0;x<pixels.Width;x++) max=Math.Max(max,pixels.GetPixel(x,y).A);
                        Check(Math.Abs(max-opacity*2.55)<2,"Native tray HICON alpha "+opacity+"% (max="+max+")");
                    }
                }
                using(var a=new Manager(s,true))using(var one=new Game(mock))using(var two=new Game(game))using(var disabled=new Game(unknown))using(var box=new Game(xbox))
                {
                    var manual=new Rule{Path=mock,Name="测试计数器",Source="Manual",Enabled=true,Manual=true,TrayOnly=true};
                    var off=new Rule{Path=unknown,Name="Excluded",Source="Manual",Enabled=false,Manual=true};
                    s.Rules.Add(manual);s.Rules.Add(off);
                    foreach(var g in new[]{one,two,disabled,box})a.Admit(g.T,Policy.Detect(g.T.Path,false));
                    Check(a.menu.MenuItems[0].Text == "打开 GameNap" && !a.menu.MenuItems.OfType<MenuItem>().Any(m=>m.Text.Contains("日志")) && a.menu.MenuItems.OfType<MenuItem>().Any(m=>m.Text=="设置…") && a.menu.MenuItems[a.menu.MenuItems.Count-1].Text=="退出 GameNap", "Chinese tray menu, GameNap as the only brand");
                    Check(Dashboard.SourceLabel("Manual")=="手动添加" && Dashboard.SourceLabel("Protected")=="受保护" && Dashboard.SourceLabel("Steam")=="Steam", "Rule labels localized without changing saved IDs or platform names");
                    var right=new MouseEventArgs(MouseButtons.Right,1,0,0,0);
                    var left=new MouseEventArgs(MouseButtons.Left,1,0,0,0);
                    a.RootClicked(null,right);Check(!a.Asleep,"Right-click never parks anything");
                    a.RootClicked(null,left);Pump(120);
                    var h=a.Items[0];var f=a.Items[1];string t1=one.Beat, t2=two.Beat;Pump(240);
                    Check(h.Sleep!=null&&!h.Sleep.Frozen && f.Sleep!=null&&f.Sleep.Frozen && one.Beat!=t1 && two.Beat==t2,"Root left-click follows per-app policies even when auto-close is off");
                    Check(Win.IsWindowVisible(box.T.H)&&Win.IsWindowVisible(disabled.T.H)&&!Win.IsWindowVisible(one.T.H)&&!Win.IsWindowVisible(two.T.H),"Batch ignores Xbox and disabled rules; both eligible windows hidden");
                    Check(a.LastMessage.Contains("1 个已休眠，1 个仍在运行") && a.LastMessage.Contains("尚未退出"),"Batch summary reports both modes without per-app popups");
                    var prior=h.TrayArt;a.S.Opacity=50;a.SyncTrayArt();Check(h.TrayArt!=null&&h.TrayArt!=prior&&h.Tray.Icon==h.TrayArt,"Changing opacity refreshes parked icons without waking apps");
                    var previous=f.Sleep; a.RootClicked(null,left);
                    Check(f.Sleep==previous&&a.LastMessage.Contains("已有 2 个应用在托盘中"),"Repeated click does not re-park or toggle a suspended process");
                    a.FillRestoreMenu();
                    Check(a.restoreMenu.Enabled && a.restoreMenu.MenuItems.Count == 2, "Root menu lists each parked process for direct restore");
                    a.restoreMenu.MenuItems[0].PerformClick();Pump(100);
                    Check(h.Sleep == null && f.Sleep != null && Win.IsWindowVisible(one.T.H), "Menu restores one app and leaves the other asleep");
                    a.WakeAll();Pump(150);
                    a.FillRestoreMenu();
                    Check(!a.restoreMenu.Enabled && a.restoreMenu.MenuItems.Count == 0, "No stale menu entries after restore");
                    Check(!a.Asleep&&Win.IsWindowVisible(one.T.H)&&Win.IsWindowVisible(two.T.H)&&Directory.GetFiles(Settings.Dir,"*.resume").Length==0,"Restore-all removes each ticket and releases icons");
                    long stamp=one.T.Started;one.T.Started++;a.ParkAll();one.T.Started=stamp;
                    Check(h.Sleep==null && f.Sleep!=null && a.LastMessage.Contains("失败 1 个") && Win.IsWindowVisible(one.T.H),"Failure of one target rolls it back and does not block the next");
                    a.WakeAll();
                    Journal.Error("park.failed",new IOException("PRIVATE:"+Settings.Dir),one.T);
                    var text=Journal.Read();
                    Check(text.Contains("batch.end") && text.Contains("park.failed") && text.Contains("window.hidden") && text.Contains("Mock.exe")&&!text.Contains("PRIVATE:")&&!text.Contains(dir)&&!text.Contains("\\"),"Detailed logs keep diagnostic codes, not full paths or raw exception messages");
                    Check(text.Contains("一键收纳完成") && text.Contains("收纳失败") && text.Contains("来源=一键收纳") && text.Contains("错误码=0x"), "Diagnostics give Chinese explanations with stable error codes");
                    var simple = LogViewer.Readable(text);
                    Check(simple.Contains("收纳失败") && simple.Contains("错误码=0x") && !simple.Contains("[park.failed]") && !simple.Contains("Exception"), "Default Chinese log view hides technical IDs but retains error numbers");
                    a.Show(); Ink.Set(false,true); a.RepaintTheme(); a.UI.OpenSettings(2);
                    a.UI.LoggingLevel(0); Capture(a.UI,"logs");
                    Check(a.UI.logText.Text.Contains("收纳失败") && Settings.Read().Logging==0,"Turning logs off still permits reviewing previous records in Settings");
                    a.UI.Home(); Check(a.UI.logText==null,"Leaving diagnostics releases the log editor");
                }
                using(var b=new Game(game,true))using(var a=new Manager(new Settings(),true))
                {
                    a.Admit(b.T,Policy.Detect(game,false));a.ParkAll();
                    Check(!a.Asleep&&a.LastMessage.Contains("跳过 1 个")&&Win.IsWindowVisible(b.T.H),"Multiple-window batch guard leaves app visible and explains skip");
                }
                Journal.Level=1;
                using (var locked = new FileStream(Journal.Current, FileMode.Open, FileAccess.Read, FileShare.Read))
                {
                    Journal.Write("blocked.write");
                    Check(Journal.Failed, "Unwritable log is non-fatal");
                }
                Journal.Write("test.hidden.detail",null,"",true);
                Check(!Journal.Read().Contains("test.hidden.detail"),"Standard log suppresses detailed events");
                for(int pass=0;pass<2;pass++){
                    File.WriteAllBytes(Journal.Current,new byte[Journal.MaxBytes]);Journal.Write("rotation.test");
                }
                var logs=Directory.GetFiles(Settings.Dir,"*.log");
                Check(logs.Length==2&&logs.All(file=>new FileInfo(file).Length<=Journal.MaxBytes),"Bounded rotation: two logs of at most 256 KiB each");
                Check(Journal.Clear()&&Directory.GetFiles(Settings.Dir).Length==1&&File.Exists(Settings.FileName),"Clear logs preserves settings; no extra files remain");
            }
            finally { Settings.Dir=original;Journal.Level=0; }
        }

        static void Click(Dashboard ui,int x,int y)
        {
            Pump(60);
            double scale=ui.ClientSize.Width/900.0;
            var mouse=new MouseEventArgs(MouseButtons.Left,1,(int)Math.Round(x*scale),(int)Math.Round(y*scale),0);
            var method=typeof(Dashboard).GetMethod("OnMouseClick",System.Reflection.BindingFlags.NonPublic|System.Reflection.BindingFlags.Instance);
            method.Invoke(ui,new object[]{mouse});
            Pump(60);
        }
        [DllImport("dwmapi.dll")] static extern int DwmGetWindowAttribute(IntPtr hwnd,int attribute,out int value,int size);
        [DllImport("user32.dll")] static extern bool EndMenu();
        // Observe only modal surfaces owned by this isolated test process. No
        // machine-wide input, focus changes or folder selection are required.
        static bool NativeSurface(Dashboard ui,int x,int y,bool menu,bool answerNo=false)
        {
            bool seen=false;
            var watch=Stopwatch.StartNew();
            IntPtr owner=ui.Handle;
            using(var watcher=new System.Windows.Forms.Timer { Interval=80 })
            using(var safety=new System.Threading.Timer(_=>Win.PostMessage(owner,0x1F,IntPtr.Zero,IntPtr.Zero),null,5000,Timeout.Infinite))
            {
                watcher.Tick+=delegate {
                    Win.EnumWindows(delegate(IntPtr h,IntPtr ignored) {
                        if(Win.Pid(h)!=Win.Self || !Win.IsWindowVisible(h)) return true;
                        var str=new StringBuilder(128);
                        Win.GetClassName(h,str,str.Capacity);
                        if(menu && str.ToString()=="#32768") { seen=true; EndMenu(); return false; }
                        if(!menu && str.ToString()=="#32770" && Win.GetWindow(h,4)==owner)
                        {
                            seen=true;
                            // A Yes/No message box intentionally disables the close button.
                            if(answerNo) Win.PostMessage(h,0x111,new IntPtr(7),IntPtr.Zero); // IDNO
                            else Win.PostMessage(h,0x10,IntPtr.Zero,IntPtr.Zero);
                            return false;
                        }
                        return true;
                    },IntPtr.Zero);
                    if(watch.ElapsedMilliseconds>4000) { EndMenu(); Win.PostMessage(owner,0x1F,IntPtr.Zero,IntPtr.Zero); }
                };
                watcher.Start(); Click(ui,x,y); watcher.Stop();
            }
            return seen;
        }
        static void UiChecks(string mock,string game,string epic,string xbox,string unknown,string guarded)
        {
            var original=Settings.Dir;
            Settings.Dir=Path.Combine(dir,"picker-settings");
            try
            {
                using(var a=new Manager(new Settings(),true))
                using(var one=new Game(mock))
                using(var two=new Game(game))
                using(var three=new Game(unknown))
                using(var bg=new Game(epic))
                using(var excluded=new Game(guarded))
                {
                    Win.ShowWindowAsync(bg.T.H,0);
                    Check(Wait(()=>!Win.IsWindowVisible(bg.T.H),1500),"Background-only mock has no visible window");
                    a.Show(); Ink.Set(false,true); a.RepaintTheme(); var ui=a.UI;
                    ui.DemoProcesses=new[]{bg.P.Id};
                    Check(ui.Region==null,"No competing WinForms window region for the DWM corner and border");
                    Log("FRAME Native Win11 DWM corner and border attributes accepted: "+ui.nativeFrame);
                    int c0,b0;
                    if(ui.nativeFrame && DwmGetWindowAttribute(ui.Handle,33,out c0,4)==0 && DwmGetWindowAttribute(ui.Handle,34,out b0,4)==0)
                        Check(c0==2 && b0==ColorTranslator.ToWin32(Ink.Edge),"Compositor returned the requested corner preference and border color");
                    Click(ui,822,91);
                    Check(ui.screen==Dashboard.View.Add && Wait(()=>!ui.scanning,3000) && ui.matches.Count==3 && ui.matches.All(c=>c.Window),"Main Add button reads eligible foreground mocks and excludes protected and background processes");
                    Check(!Directory.Exists(Settings.Dir),"Browsing running processes writes no rule, settings or log");
                    Click(ui,562,92);
                    Check(Wait(()=>!ui.scanning,3000) && ui.matches.Count==4 && ui.matches.Any(c=>!c.Window && c.Pid==bg.P.Id),"Include background processes requests a new snapshot with hidden mock");
                    Capture(ui,"picker");
                    ui.search.Text=two.P.Id.ToString();
                    Check(ui.matches.Any(c=>c.Pid==two.P.Id) && ui.matches.All(c=>c.Pid.ToString().Contains(ui.search.Text)),"Process list filters on PID");
                    ui.search.Text="moCK.ExE";
                    Check(ui.matches.Count==1 && ui.matches[0].Pid==one.P.Id,"Case insensitive executable search selects the expected process");
                    Click(ui,645,93);
                    Check(Wait(()=>!ui.scanning,3000) && ui.matches.Count==1 && ui.search.Text=="moCK.ExE","Refresh preserves search and candidate identity");
                    var stale=ui.matches[0]; stale.Started++;
                    ui.Pick(stale);
                    Check(Wait(()=>!ui.scanning,3000) && a.S.Rules.Count==0,"PID creation time mismatch rejects stale selection and refreshes");
                    Click(ui,815,189);
                    Check(ui.InLibrary && a.S.Find(mock)!=null && a.S.Find(mock).Enabled && Settings.Read().Rules.Count==1 && !a.Asleep,"Add from process persists an enabled manual rule and returns to library without parking");
                    ui.Choose(); Wait(()=>!ui.scanning,3000); ui.search.Text="mock"; Pump(75);
                    var doubleClick=typeof(Dashboard).GetMethod("OnMouseDoubleClick",System.Reflection.BindingFlags.NonPublic|System.Reflection.BindingFlags.Instance);
                    double scale=ui.Width/900.0;
                    doubleClick.Invoke(ui,new object[]{new MouseEventArgs(MouseButtons.Left,2,(int)(115*scale),(int)(190*scale),0)});
                    Check(ui.InLibrary && a.S.Rules.Count==1,"Double-click process locates existing rule instead of duplicating it");
                    ui.Choose(); ui.Home(); Pump(150);
                    Check(ui.InLibrary && !ui.scanning && ui.matches.Count==0,"Leaving picker cancels pending results and releases rows");
                    ui.Choose(); Pump(100);
                    Check(NativeSurface(ui,790,91,false) && ui.screen==Dashboard.View.Add && a.S.Rules.Count==1,"Native Windows EXE dialog opens from the button and cancels without changing the list");
                    ui.Home();
                    int dialogs=0;
                    ui.SelectExe=()=>{dialogs++;return new string[0];};
                    Click(ui,824,90); Click(ui,790,91);
                    Check(dialogs==1 && ui.screen==Dashboard.View.Add && a.S.Rules.Count==1,"EXE button reaches selector; cancelling stays in picker without writing");
                    ui.SelectExe=()=>{dialogs++;return new[]{unknown,xbox,unknown};};
                    Click(ui,790,91);
                    Check(dialogs==2 && ui.InLibrary && a.S.Rules.Count==3 && a.S.Find(unknown).Manual && a.S.Find(unknown).Enabled && !a.S.Find(xbox).Enabled,"EXE selection handles multiple files and duplicates; Xbox remains off");
                    Check(!File.Exists(Journal.Current) && !File.Exists(Journal.Previous),"Default log level creates no log while adding apps");
                    Click(ui,704,29); Click(ui,838,216);
                    Check(ui.screen==Dashboard.View.Settings && !a.S.Auto && !Settings.Read().Auto,"Settings page auto-park switch updates and saves immediately");
                    Click(ui,88,143); Click(ui,834,193);
                    Check(ui.settingsTab==1 && !Settings.Read().SingleTray,"Tray settings are in the same frame and save independently");
                    Capture(ui,"tray-settings");
                    Check(NativeSurface(ui,767,261,true) && a.S.Opacity==85,"Native option menu opens from tray settings; cancelling preserves opacity");
                    Click(ui,87,185);
                    Check(ui.settingsTab==2 && ui.logText!=null && !File.Exists(Journal.Current),"Opening diagnostics does not opt into logging or create a log");
                    ui.LoggingLevel(2); Journal.Write("session.start");
                    Check(Settings.Read().Logging==2 && Journal.Read().Contains("session.start"),"Explicit logging opt-in persists and starts recording immediately");
                    ui.LoggingLevel(0); string before=Journal.Read();Journal.Write("session.end");
                    Check(before==Journal.Read() && Settings.Read().Logging==0,"Turning off logs stops writes without deleting old records");
                    Click(ui,36,29);
                    Check(ui.InLibrary && ui.logText==null,"Back arrow returns to the main app list");
                    ui.Edit(a.S.Find(unknown)); Click(ui,835,205);
                    Check(!Settings.Read().Find(unknown).Enabled && Settings.Read().Find(mock).Enabled,"App settings switch saves only the selected rule");
                    ui.Home(); Pump(90);
                    Click(ui,825,193);
                    Check(ui.screen==Dashboard.View.Rule && ui.SelectedRecord==null,"Inactive row has one action, opening its app settings directly");
                    Check(NativeSurface(ui,806,446,false) && a.S.Rules.Count==3,"Removing a rule prompts in app settings and cancellation keeps the list intact");
                    ui.Home(); Click(ui,95,194);
                    Check(ui.screen==Dashboard.View.Rule,"App name opens single-app settings without an overflow menu");
                    ui.Home();
                    ui.Choose(); ui.Close(); Pump(130);
                    Check(!ui.Visible && ui.InLibrary && ui.matches.Count==0,"Closing picker hides dashboard and drops the snapshot");
                }
            }
            finally { Settings.Dir=original; Journal.Level=0; }
        }
        static void SafetyChecks(string mock,string game)
        {
            string prior=Settings.Dir;
            Settings.Dir=Path.Combine(dir,"safety-profile");
            try
            {
                using(var owner=new Manager(new Settings(),true))
                using(var one=new Game(mock))
                using(var two=new Game(game))
                {
                    var r=new Rule { Name="计数器", Path=mock, Source="Manual", Enabled=true, Manual=true };
                    owner.S.Rules.Add(r);
                    owner.Admit(one.T,Policy.Detect(mock,false));
                    owner.Admit(two.T,Policy.Detect(game,false));
                    var x=owner.Items[0]; var y=owner.Items[1];
                    owner.Park(x,true);owner.Park(y,true);
                    Check(x.Sleep!=null && y.Sleep!=null && x.Sleep.Frozen && y.Sleep.Frozen,"Safety test holds two isolated mock processes");
                    owner.UiFault(new Exception("simulated UI error"));
                    Check(!x.Sleep.Frozen && !y.Sleep.Frozen,"UI error releases all pause handles before notification or cleanup");
                    owner.Pulse();
                    Check(!owner.Asleep && Wait(()=>Win.IsWindowVisible(one.T.H) && Win.IsWindowVisible(two.T.H),1600),"UI exception restores both mock windows");
                    owner.Park(x,true);
                    Check(owner.Forget(r) && Wait(()=>Win.IsWindowVisible(one.T.H),1500) && !one.P.HasExited && Settings.Read().Find(mock)==null,"Removing a held rule unfreezes first, never terminates the app, and persists removal");
                    owner.S.Rules.Add(r);owner.Admit(one.T,Policy.Detect(mock,false));
                    x=owner.Items.First(rec=>rec.R==r); y.R.TrayOnly=true;
                    owner.Park(x,true); owner.Park(y,true);
                    var frozen=x.Sleep; var hidden=y.Sleep;
                    Check(frozen!=null && hidden!=null && frozen.Frozen && !hidden.Frozen,"Watchdog armed for frozen and tray-only mocks");
                    owner.Pulse();
                    string b=one.Beat;var sw=Stopwatch.StartNew();
                    // Block this WinForms thread for the full release timeout. Do not
                    // pump messages until the independent callback restores both.
                    Thread.Sleep(1300);
                    Check(one.Beat==b && !Win.IsWindowVisible(one.T.H) && !Win.IsWindowVisible(two.T.H),"Short UI delay does not accidentally wake held apps");
                    while (sw.ElapsedMilliseconds<39000 && (b==one.Beat || !Win.IsWindowVisible(one.T.H) || !Win.IsWindowVisible(two.T.H))) Thread.Sleep(80);
                    Check(sw.ElapsedMilliseconds>=29500 && frozen.Emergency && hidden.Emergency && !frozen.Frozen && b!=one.Beat && Win.IsWindowVisible(one.T.H) && Win.IsWindowVisible(two.T.H),"Blocked UI: independent timeout restored heartbeat and both windows after "+sw.ElapsedMilliseconds+" ms, without UI message pumping");
                    owner.Pulse();
                    Check(!owner.Asleep && owner.merged==null && !Directory.GetFiles(Settings.Dir,"*.resume").Any(),"After the UI returns it reconciles icons, observer and recovery tickets");
                    Check(!File.Exists(Journal.Current),"The safety mechanism does not depend on diagnostic logging");
                }
            }
            finally { Settings.Dir=prior; Journal.Level=0; }
        }
        // Test-only, independent PerfProc readings for one known mock PID. Never
        // load WMI or enumerate processes for display in the shipping application.
        static void CrossCheck(Target t, MemorySample sample, string phase)
        {
            long ws = -1, priv = -1;
            using (var q = new ManagementObjectSearcher("SELECT WorkingSet, WorkingSetPrivate FROM Win32_PerfRawData_PerfProc_Process WHERE IDProcess=" + t.Pid))
            {
                for (int i = 0; i < 6; i++)
                {
                    if (i != 0) Thread.Sleep(240); // A performance provider can cache its last snapshot.
                    using (var rows = q.Get())
                        foreach (ManagementObject row in rows)
                        using (row)
                        {
                            ws = Convert.ToInt64(row["WorkingSet"]);
                            priv = Convert.ToInt64(row["WorkingSetPrivate"]);
                        }
                    if (ws == sample.Working && (sample.PrivateWorking < 0 || priv == sample.PrivateWorking)) break;
                }
            }
            long expected = sample.PrivateWorking >= 0 ? priv : ws;
            Check(expected >= 0 && sample.Resident == expected && sample.Working == ws,
                phase + ": display=" + sample.Resident + " B, PerfProc private=" + priv + " B, total=" + ws + " B, commit=" + sample.Committed + " B");
        }

        static void CheckMemoryLabels()
        {
            Check(Marshal.SizeOf(typeof(Win.Counters)) == 96 && Marshal.OffsetOf(typeof(Win.Counters), "PrivateWorking").ToInt32() == 80, "x64 EX2 layout and EX prefix");
            var c = new Win.Counters { Size = 96, Working = (UIntPtr)262144U, PrivateWorking = (UIntPtr)163840U, PrivateUsage = new UIntPtr(24UL << 30) };
            var row = new Record { Memory = Win.DecodeMemory(c) };
            Check(row.MemoryText == "160 KB" && row.MemoryInfo == "内存占用 160 KB" && row.MemoryHint.Contains("独占") && row.MemoryHint.Contains(Manager.Size(24L << 30)), "Use private resident memory, not 24 GB of application commit, in all primary labels");
            c.PrivateWorking = UIntPtr.Zero;
            row.Memory = Win.DecodeMemory(c);
            Check(row.MemoryText == "0 B" && row.Memory.Working > 0, "A valid private zero is not replaced by shared pages or commit");
            c.Size = 80;
            row.Memory = Win.DecodeMemory(c);
            Check(row.MemoryText == "256 KB" && row.MemoryHint.Contains("含共享部分"), "An EX-only read shows total resident pages with a shared memory note");
            c.Size = 96;
            c.SharedCommit = ulong.MaxValue; c.PrivateWorking = new UIntPtr(ulong.MaxValue);
            Check(Win.DecodeMemory(c).Resident == 262144, "An unwritten EX2 suffix is not mistaken for zero or for application commit");
            c.SharedCommit = 0; c.PrivateWorking = (UIntPtr)524288U;
            Check(Win.DecodeMemory(c).Resident == 262144, "An inconsistent private value cannot exceed the entire working set");
            row.Memory = MemorySample.Unknown;
            Check(row.MemoryInfo == "内存占用 —" && row.MemoryHint.Contains("无法读取"), "Unavailable physical memory is never shown as zero");
        }

        static void Run()
        {
            CheckMemoryLabels();
            int delay = 0, probes = 0;
            Entry.DelayLogin(ms => delay += ms, () => ++probes == 3);
            Check(delay == 39000 && probes == 3, "35-second login delay and 2-second retries with a simulated shell");
            Settings.Dir = dir = Path.GetFullPath("test-" + Guid.NewGuid().ToString("N").Substring(0, 6));
            Directory.CreateDirectory(dir);
            string mock = Path.GetFullPath("Mock.exe"), game = Make(@"Steam\steamapps\common\Test", "NightRun", "steam_api64.dll"), epic = Make("EpicDemo", "Fly-Shipping"), xbox = Make(@"XboxGames\Test\Content", "BoxGame"), unknown = Make("Local", "Ordinary"), suspect = Make("LocalGame", "Pilot-Shipping"), protectedGame = Make(@"Steam\steamapps\common\Guarded", "NoGo", "steam_api64.dll", "EasyAntiCheat.exe");
            Directory.CreateDirectory(Path.Combine(dir, "EpicDemo", ".egstore"));
            Check(Policy.Detect(game, false).Certain && Policy.Detect(epic, false).Certain, "Steam + game evidence and Epic + engine are admitted");
            Check(Policy.Detect(suspect, false).Ask && !Policy.Detect(unknown, false).Certain, "Unknown engine asks first; ordinary program ignored");
            Check(Policy.Detect(protectedGame, false).Skip && Policy.Blocked(Path.Combine(Environment.SystemDirectory, "notepad.exe")), "Known protection and Windows directories excluded");
            Rule xr = Policy.Detect(xbox, false).NewRule(xbox, false);
            Check(xr.IsXbox && !xr.Enabled && !xr.CanPark, "Xbox off and inaccessible until explicit warning accepted");
            TrayAndLogs(mock,game,xbox,unknown);
            UiChecks(mock,game,epic,xbox,unknown,protectedGame);
            var settings = new Settings();
            settings.Rules.Add(xr);
            settings.Save();
            settings.Memory = 2;
            settings.Save();
            var copy = Settings.Read();
            Check(copy.Memory == 2 && !copy.Rules[0].CanPark && copy.Rules[0].Memory == -1, "Atomic settings round trip retains independent policy and safety gate");
            using (var g = new Game(mock, true))
            {
                using (var a = new Parked(g.T))
                using (var o = new Observer())
                {
                    bool refused = false;
                    try
                    {
                        a.Park(o, true, false);
                    }
                    catch (InvalidOperationException)
                    {
                        refused = true;
                    }

                    Check(refused && Win.IsWindowVisible(g.T.H), "Multiple main windows: refuses to hide or freeze");
                }
            }

            using (var g = new Game(mock))
            using (var o = new Observer())
            {
                long start = g.T.Started;
                g.T.Started++;
                bool stale = false;
                using (var held = new Parked(g.T))
                {
                    try
                    {
                        held.Park(o, true, false);
                    }
                    catch (InvalidOperationException)
                    {
                        stale = true;
                    }
                }

                g.T.Started = start;
                Check(stale && Win.IsWindowVisible(g.T.H), "Stale PID/creation time rejected without hiding");
                using (var held = new Parked(g.T))
                {
                    held.Park(o, true, false);
                    Pump(100);
                    string before = g.Beat;
                    Pump(480);
                    Check(held.Frozen && !Win.IsWindowVisible(g.T.H) && before == g.Beat, "Heartbeats paused and window hidden: " + before + " -> " + g.Beat);
                    var baseline = Win.Memory(g.T);
                    CrossCheck(g.T, baseline, "Before trim");
                    bool trimmed = held.Trim();
                    var after = Win.Memory(g.T);
                    CrossCheck(g.T, after, "After trim");
                    Check(trimmed && !held.Trim() && baseline.Resident > 0 && after.Resident >= 0 && after.Resident < baseline.Resident, "One-shot trim: displayed RAM " + Manager.Size(baseline.Resident) + " -> " + Manager.Size(after.Resident));
                    Check(after.Committed > 24*1024*1024 && baseline.Committed > 24*1024*1024, "Application commit remains measurable: " + Manager.Size(baseline.Committed) + " -> " + Manager.Size(after.Committed));
                    Check(Manager.Size(65536)=="64 KB" && Manager.Size(0)=="0 B" && Manager.Size(-1)=="—","Small memory values are not clamped to one MB; missing and zero are distinct");
                    g.T.Started++; var wrong = Win.Memory(g.T); g.T.Started--;
                    Check(wrong.Resident == -1 && wrong.Working == -1 && wrong.Committed == -1, "Stale process cannot supply memory values for a recycled PID");
                    held.Wake(false);
                    o.Forget(g.T);
                    Pump(340);
                    Check(Win.IsWindowVisible(g.T.H) && before != g.Beat, "After wake: " + g.Beat + "; same process and original window");
                }

                using (var held = new Parked(g.T))
                {
                    held.Park(o, false, false);
                    string before = g.Beat;
                    Pump(280);
                    Check(!held.Frozen && !Win.IsWindowVisible(g.T.H) && before != g.Beat, "Tray only: hidden and heartbeat advances");
                    held.Wake(false);
                    o.Forget(g.T);
                    Pump(80);
                }

                var rescueSettings = new Settings();
                rescueSettings.Rules.Add(new Rule { Path = mock, Source = "Manual", Name = "Test" });
                Rescue.Prepare(g.T);
                Win.ShowWindowAsync(g.T.H, 0);
                Wait(() => !Win.IsWindowVisible(g.T.H), 900);
                Check(Rescue.Restore(rescueSettings) == 1 && Wait(() => Win.IsWindowVisible(g.T.H), 900) && Rescue.Restore(rescueSettings) == 0, "Lost observer + UI: startup recovery ticket re-shows only original window once");
                string signal = Path.Combine(dir, "signal");
                using (var host = Process.Start(new ProcessStartInfo(Application.ExecutablePath, "--crash " + g.T.H + " " + g.P.Id + " \"" + signal + "\"") { UseShellExecute = false, CreateNoWindow = true }))
                {
                    Check(Wait(() => File.Exists(signal) && !Win.IsWindowVisible(g.T.H), 5000), "Disposable mock controller is holding the sleep handle");
                    string before = g.Beat;
                    host.Kill();
                    host.WaitForExit(2000);
                    Check(Wait(() => Win.IsWindowVisible(g.T.H) && g.Beat != before, 4000), "Controller crash: kernel thawed process and observer restored window");
                }
            }

            using (var a = new Manager(new Settings{Logging=1}, true))
            {
                a.Show();
                Ink.Set(false,true); a.RepaintTheme();
                Capture(a.UI, "empty");
                Check((Win.Style(a.UI.Handle,-16)&0x00C00000)==0 && a.UI.Size==a.UI.ClientSize && a.UI.ChromeHit(new Point(160,35))==2 && a.UI.ChromeHit(new Point(1,100))==10 && a.UI.ChromeHit(new Point(a.UI.Width-23,30))==1,"Unified title area supports drag, edge resize and client controls");
                a.UI.Preferences();
                Capture(a.UI,"settings");
                Ink.Set(true,false);a.RepaintTheme();Capture(a.UI,"settings-dark");
                Check(a.UI.screen==Dashboard.View.Settings && a.UI.BackColor.GetBrightness()<.2f,"Settings and dashboard update immediately on theme change");
                a.UI.Home();

                a.UI.Hide();
                using (var g = new Game(mock))
                using (var b = new Game(game))
                {
                    var mr = new Rule
                    {
                        Path = mock,
                        Name = "测试计数器",
                        Source = "Manual",
                        Manual = true,
                        Enabled = true
                    };
                    a.S.Rules.Add(mr);
                    a.Admit(g.T, Policy.Detect(mock, false));
                    a.Admit(b.T, Policy.Detect(game, false));
                    var first = a.Items[0];
                    var second = a.Items[1];
                    Check(first.Memory.Resident > 0 && second.Memory.Resident > 0, "Show live memory immediately when adding a running application");
                    Check(a.Auto(first) && a.Auto(second), "Manual EXE and automatic game both managed");
                    a.Toggle(mr);
                    a.HandleClose(g.T);
                    Check(!a.Asleep && a.Auto(second) && !a.Auto(first), "One rule disabled does not affect another");
                    a.Toggle(mr);
                    a.S.Auto = false;
                    a.HandleClose(g.T);
                    Check(!a.Asleep, "Global interception off prevents auto-sleep");
                    a.S.Auto = true;
                    Win.Rect r;
                    Win.GetWindowRect(b.T.H, out r);
                    Win.Point pt = new Win.Point(r.Right - 30, r.Top + 15);
                    bool found = false;
                    for (int y = 6; y < 40 && !found; y += 3)
                        for (int x = 8; x < 68; x += 4)
                        {
                            pt = new Win.Point(r.Right - x, r.Top + y);
                            if (Win.HitClose(b.T.H, pt))
                            {
                                found = true;
                                break;
                            }
                        }

                    Check(found, "Win32 caption hit testing located HTCLOSE");
                    using (var mouse = new CloseClicks(a.HandleClose))
                    {
                        mouse.Set(new[] { g.T, b.T });
                        Pump(110);
                        Check(mouse.Installed, "Low-level close click hook installed on test desktop");
                        Check(!mouse.Click(0x201, new Win.Point(r.Left + 50, r.Top + 80)), "Ordinary client-area clicks pass through");
                        Check(mouse.Click(0x201, pt) && mouse.Click(0x202, pt) && second.Sleep != null, "Caption down and up route into sleep without closing");
                    }

                    a.Park(first, true);
                    Pump(120);
                    Check(first.Sleep != null && second.Sleep != null && a.LastMessage.Contains("尚未退出"), "Two held programs, per-app entries, not-exited notification text");
                    Check(first.BeforeSleep.Resident > 0 && first.MemoryHint.Contains("休眠前：" + Manager.Size(first.BeforeSleep.Resident)), "Capture a physical baseline before hiding and pausing");
                    a.Wake(first, false);
                    Pump(140);
                    Check(first.BeforeSleep.Resident == -1 && !first.MemoryHint.Contains("休眠前"), "A wake discards its in-memory comparison");
                    Check(first.Sleep == null && second.Sleep != null && Win.IsWindowVisible(g.T.H), "Restoring one leaves the other frozen");
                    a.S.Rules.Add(xr);
                    a.S.Rules.Add(new Rule { Path = unknown, Name = "本地应用", Source = "Manual", Enabled = false });
                    a.S.Rules.Add(new Rule { Path = epic, Name = "Fly", Source = "Epic", Enabled = true });
                    a.Show();
                    Pump(230);
                    // Example data for screenshots only, never supplied to the sampler.
                    second.Memory = new MemorySample(192*1024, 160*1024, 24L << 30);
                    a.RefreshTip(second);
                    Check((second.Tray ?? a.root).Text.Contains("内存占用 160 KB") && second.MemoryInfo == "内存占用 160 KB", "Tray and details agree with the row, including sub-MB values");
                    second.Memory = new MemorySample(384L << 20, 320L << 20, (long)(8.19*1073741824d));
                    second.BeforeSleep = new MemorySample(5L << 30, 4L << 30, (long)(8.19*1073741824d));
                    second.Video = new long[]{(long)(9.08*1073741824d),0};
                    a.RefreshTip(second);
                    Ink.Set(false,true); a.RepaintTheme(); Capture(a.UI,"panel");
                    Click(a.UI,100,191);
                    Check(a.UI.SelectedRecord==second && a.UI.screen==Dashboard.View.Rule,"The held row selects its own process, not merely the first executable match");
                    Check(NativeSurface(a.UI,676,444,false,true) && second.Sleep!=null && !b.P.HasExited,"Cancel exit in app settings leaves the selected mock sleeping");
                    Check(NativeSurface(a.UI,806,444,false) && second.Sleep!=null && a.S.Rules.Contains(second.R),"Cancel removal inside a held rule leaves its process and settings untouched");
                    string testPath=second.R.Path;
                    try { second.R.Path=@"D:\Games\NightRun\NightRun.exe"; Capture(a.UI,"held-settings"); } finally { second.R.Path=testPath; }
                    a.UI.Home();
                    Ink.Set(true,false); a.RepaintTheme(); Capture(a.UI,"panel-dark");
                    Check(a.UI.BackColor == Ink.Bg && a.UI.BackColor.GetBrightness() < .2f, "Dark palette applied to live dashboard");
                    var normalSize=a.UI.Size;
                    IntPtr chromeReply; Win.SendMessageTimeout(a.UI.Handle, 0xA3, new IntPtr(2), IntPtr.Zero, 0, 800, out chromeReply); Pump(130);
                    Check(a.UI.WindowState==FormWindowState.Maximized && a.UI.ClientSize.Width>0 && a.UI.ClientSize.Height>0,"Unified frame maximizes with nonempty client area");
                    Win.SendMessageTimeout(a.UI.Handle, 0xA3, new IntPtr(2), IntPtr.Zero, 0, 800, out chromeReply); Pump(130); Check(a.UI.WindowState==FormWindowState.Normal,"Caption double-click restores normal window size");
                    Check(a.UI.Region==null && a.UI.Size==normalSize,"Restore keeps original dimensions and rounded border: "+normalSize+" => "+a.UI.Size);
                    a.UI.WindowState=FormWindowState.Maximized; Pump(100); a.UI.WindowState=FormWindowState.Normal; Pump(100);
                    Check(a.UI.Size==normalSize && a.UI.Region==null,"Maximize button restores without accumulating border pixels");
                    a.UI.Edit(xr); Capture(a.UI,"rule"); a.UI.Home();

                    a.UI.Hide();
                    a.RequestClose(second);
                    Check(Wait(() => b.P.HasExited, 2600), "Exit request resumes first then closes via WM_CLOSE");
                    a.Park(first, true);
                    using (var other = new Game(mock))
                    {
                        a.Admit(other.T, Policy.Detect(mock, false));
                        Pump(120);
                        Check(!a.Asleep && !other.P.HasExited && Win.IsWindowVisible(g.T.H), "New instance restores old one without killing new instance");
                    }

                    a.Park(first, true);
                    g.P.Kill();
                    g.P.WaitForExit();
                    a.Pulse();
                    Check(!a.Asleep && !a.Items.Contains(first), "External mock exit cleans up held record");
                }
            }

            using (var g = new Game(mock))
            {
                var quick = new Settings { Auto = false, Logging = 0 };
                quick.Rules.Add(new Rule { Path = mock, Source = "Manual", Name = "计数器", Enabled = true, Manual = true });
                using (var a = new Manager(quick, false))
                {
                    int rawCount=-1; var slot = a.root;
                    slot.MouseClick += (o,e) => rawCount=e.Clicks;
                    Check(slot.ContextMenu == a.menu && slot.ContextMenuStrip == null && a.menu.Handle != IntPtr.Zero, "Win32 popup menu wired to root tray slot");
                    TrayMessage(slot, 0x201, 0x202);
                    Check(rawCount==0 && a.Asleep, "Framework WM_LBUTTONUP produces Clicks=0 and successfully parks the mock");
                    Check(a.Items.Count==1 && a.Items[0].Sleep!=null && a.Items[0].T.Pid==g.P.Id, "Click before discovery can still park an enabled mock");
                    var rec = a.Items[0];
                    Check(a.merged==rec && rec.Tray==null && slot==a.root && slot.Visible && slot.Text.Contains("计数器"), "Single held app reuses the existing icon; no second registration");
                    a.FillRestoreMenu();
                    Check(a.menu.MenuItems.OfType<MenuItem>().Any(m=>m.Visible && m.Text.StartsWith("彻底退出")), "Merged menu exposes confirmed exit for the app");
                    TrayMessage(slot,0x203,0x202);
                    Check(a.merged==rec && rec.Sleep!=null, "Double-click second half does not immediately undo sleep");
                    a.S.Opacity=50;
                    a.SyncTrayArt();
                    using(var pixels=slot.Icon.ToBitmap())
                    {
                        int max=0;for(int j=0;j<pixels.Height;j++)for(int i=0;i<pixels.Width;i++) max=Math.Max(max,pixels.GetPixel(i,j).A);
                        Check(max>0 && max<=129,"Opacity applies to the real application icon in the reused slot");
                    }
                    a.S.SingleTray=false;a.SyncTrayArt();
                    Check(a.merged==null && rec.Tray!=null && rec.Tray.Visible && rec.Tray.ContextMenu!=null && rec.Sleep!=null,"Optional separate icon mode changes in place without waking app");
                    a.S.SingleTray=true;a.SyncTrayArt();
                    TrayMessage(slot,0x201,0x202);
                    Check(!a.Asleep && a.merged==null && slot.Text.Contains("GameNap") && Win.IsWindowVisible(g.T.H), "Second native single click restores app and swaps back to Zzz");
                    a.menu.MenuItems[0].PerformClick(); Pump(100);
                    Check(a.UI != null && a.UI.Visible && a.UI.Text == "GameNap", "Open GameNap tray command displays the dashboard");
                }
            }

            using (var app = new Manager(new Settings{Logging=1}, false))
            {
                using (var g = new Game(game))
                {
                    var ok = Wait(() => app.Items.Any(z => z.T.Pid == g.P.Id), 1800);
                    Check(ok, "Real WinEvent discovery on private desktop");
                    var x = app.Items.First(i => i.T.Pid == g.P.Id);
                    app.events.Foreground = () => g.T.H;
                    app.Refresh();
                    bool night = Ink.Night; bool trayLight = Ink.TrayLight;
                    Ink.Set(!night,!trayLight); app.RepaintTheme();
                    IntPtr themeResult;
                    Win.SendMessageTimeout(app.events.Handle, 0x1A, IntPtr.Zero, IntPtr.Zero, 0, 1000, out themeResult);
                    Check(Wait(()=>Ink.Night==night && Ink.TrayLight==trayLight, 1500), "WM_SETTINGCHANGE reads system app and taskbar themes independently");
                    Check(Wait(() => app.mouse.Armed, 1000), "Alt+F4 filter installed for simulated foreground on private desktop");
                    Check(!app.mouse.AltClose(IntPtr.Zero) && app.mouse.AltClose(g.T.H), "Close shortcut ignores focus mismatch, accepts mock window");
                    Check(Wait(() => x.Sleep != null && app.merged==x && app.root.Visible && x.Tray==null, 2000), "Shortcut handler sleeps foreground mock and reuses root icon");
                    Check(Wait(() => !app.mouse.Armed, 1000), "Alt+F4 filter removed after hiding target");
                    Check(Journal.Read().Contains("来源=Alt+F4") && Journal.Read().Contains("来源=标题栏关闭"), "Distinguish both close actions in local logs");
                    Pump(500);
                    using (var proc = Process.GetCurrentProcess())
                    {
                        var cpu = proc.TotalProcessorTime;
                        var wall = Stopwatch.StartNew();
                        Pump(3050);
                        proc.Refresh();
                        Log("METRIC test harness idle, 1 held: CPU time=" + (proc.TotalProcessorTime - cpu).TotalMilliseconds + "ms / " + wall.ElapsedMilliseconds + "ms; working set=" + Manager.Size(proc.WorkingSet64));
                    }

                    app.WakeAll();
                    Check(Wait(() => Win.IsWindowVisible(g.T.H), 2000), "Recover all before manager shutdown");
                }
            }

            using (var lab = Process.Start(new ProcessStartInfo(Path.GetFullPath("NapLab.exe")) { UseShellExecute = false }))
            {
                try
                {
                    Check(Wait(() => Win.Windows(lab.Id).Count == 1, 2800), "Packaged NapLab counter creates a normal desktop window");
                    Pump(230);
                    var target = Target.Read(Win.Windows(lab.Id).First());
                    using (var manager = new Manager(new Settings(), false))
                    {
                        manager.Show();
                        manager.UI.SelectExe=()=>new[]{target.Path};
                        manager.UI.Choose(); manager.UI.Browse();
                        var rule = manager.S.Find(target.Path);
                        Check(rule != null && rule.Enabled && rule.Manual, "Manual Add path recognizes optional NapLab as a non-game");
                        Check(Wait(()=>manager.Items.Any(item=>item.T.Pid==target.Pid),2500),"Manual EXE addition attaches to the already-running test counter via regular discovery");
                        var rec = manager.Items.First();
                        manager.HandleClose(target);
                        Pump(250);
                        Check(rec.Sleep != null && rec.Sleep.Frozen && !Win.IsWindowVisible(target.H), "NapLab hibernates through manual app rule");
                        manager.RequestClose(rec);
                        Check(Wait(() => lab.HasExited, 2000), "NapLab graceful exit after sleep");
                    }
                }
                finally
                {
                    if (!lab.HasExited)
                        lab.Kill();
                }
            }

            using (var perf = Process.Start(new ProcessStartInfo(Application.ExecutablePath, "--measure \"" + dir + "\"") { UseShellExecute = false, CreateNoWindow = true }))
            {
                Check(Wait(() => File.Exists(Path.Combine(dir, "perf-start")), 4000), "WinExe startup / dashboard close leaves manager running");
                var watch = Stopwatch.StartNew();
                perf.Refresh();
                var time = perf.TotalProcessorTime;
                Thread.Sleep(5200);
                perf.Refresh();
                Log("IDLE dashboard hidden, no active game: " + (perf.TotalProcessorTime - time).TotalMilliseconds + " ms CPU / " + watch.ElapsedMilliseconds + " ms elapsed; WS=" + Manager.Size(perf.WorkingSet64) + " private=" + Manager.Size(perf.PrivateMemorySize64));
                using (var g = new Game(game))
                {
                    Check(Wait(() => File.Exists(Path.Combine(dir, "perf-sleep")), 4900), "Fresh WinExe auto-identified fake game, parked it and launched a WinExe observer");
                    int gid = int.Parse(File.ReadAllText(Path.Combine(dir, "perf-sleep")));
                    using (var guardian = Process.GetProcessById(gid))
                    {
                        string before = g.Beat;
                        watch.Restart();
                        perf.Refresh();
                        guardian.Refresh();
                        time = perf.TotalProcessorTime + guardian.TotalProcessorTime;
                        Thread.Sleep(6100);
                        perf.Refresh();
                        guardian.Refresh();
                        var cpu = perf.TotalProcessorTime + guardian.TotalProcessorTime - time;
                        Log("IDLE one frozen game: " + cpu.TotalMilliseconds + " ms CPU / " + watch.ElapsedMilliseconds + " ms elapsed; WS UI=" + Manager.Size(perf.WorkingSet64) + " observer=" + Manager.Size(guardian.WorkingSet64) + " private combined=" + Manager.Size(perf.PrivateMemorySize64 + guardian.PrivateMemorySize64));
                        Check(before == g.Beat && !Win.IsWindowVisible(g.T.H), "No mock heartbeat drift during measurement");
                        guardian.Kill();
                        guardian.WaitForExit(1000);
                        Check(Wait(() => Win.IsWindowVisible(g.T.H) && before != g.Beat, 5000), "Observer loss triggers controller recovery");
                    }

                    File.WriteAllText(Path.Combine(dir, "perf-stop"), "stop");
                    Check(perf.WaitForExit(5000) && perf.ExitCode == 0, "WinExe shutdown");
                }
            }

            // Never read or modify a pre-existing user's GameNap state. The actual
            // shipping binary is only smoke-tested on a clean, private desktop.
            if (!Directory.Exists(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "GameNap")))
            {
                string actual = Path.GetFullPath("GameNap.exe");
                using (var release = Process.Start(new ProcessStartInfo(actual) { UseShellExecute = false }))
                {
                    try
                    {
                        Check(Wait(() => Win.Windows(release.Id).Count > 0, 4000), "Shipping GameNap.exe opens a visible dashboard on private desktop");
                        Pump(320);
                        var top = Win.Windows(release.Id).First();
                        Win.PostMessage(top, 0x10, IntPtr.Zero, IntPtr.Zero);
                        Check(Wait(() => !Win.IsWindowVisible(top), 2000) && !release.HasExited, "Shipping binary close button hides manager instead of quitting");
                        using (var again = Process.Start(new ProcessStartInfo(actual) { UseShellExecute = false }))
                        {
                            try
                            {
                                bool ended = again.WaitForExit(3000);
                                bool shown = Wait(() => Win.Windows(release.Id).Count > 0, 2800);
                                if (!ended || !shown)
                                    Log("Duplicate exited=" + ended + " original exited=" + release.HasExited + " shown=" + shown);
                                Check(ended && shown, "Second launch reopens original dashboard");
                                top = Win.Windows(release.Id).First();
                            }
                            finally
                            {
                                if (!again.HasExited)
                                    again.Kill();
                            }
                        }

                        Win.PostMessage(top, 0x10, IntPtr.Zero, IntPtr.Zero);
                        Thread.Sleep(600);
                        release.Refresh();
                        var clock = Stopwatch.StartNew();
                        var cpu = release.TotalProcessorTime;
                        Thread.Sleep(6000);
                        release.Refresh();
                        Check(!Directory.Exists(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "GameNap")), "Empty release launch and reopen did not create a user data directory");
                        Log("RELEASE hidden, no applications: CPU " + (release.TotalProcessorTime - cpu).TotalMilliseconds + " ms / " + clock.ElapsedMilliseconds + " ms, WS=" + Manager.Size(release.WorkingSet64) + ", private=" + Manager.Size(release.PrivateMemorySize64));
                    }
                    finally
                    {
                        if (!release.HasExited)
                        {
                            release.Kill();
                            release.WaitForExit(1500);
                        }
                    }
                }
            }

            else Log("SKIP  4 real-profile launch checks: existing user data preserved");
            SafetyChecks(mock,game);
            Log("Completed " + passed + " checks. No installed application was frozen.");
        }

        static int Measure(string path)
        {
            Settings.Dir = Path.Combine(path, "measure");
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            using (var a = new Manager(new Settings(), false))
            {
                a.Show();
                Pump(350);
                a.UI.Close();
                Pump(150);
                if (a.UI.Visible)
                    return 2;
                File.WriteAllText(Path.Combine(path, "perf-start"), "ready");
                bool did = false;
                var watch = Stopwatch.StartNew();
                using (var t = new System.Windows.Forms.Timer
                {
                    Interval = 250
                }

                )
                {
                    t.Tick += delegate
                    {
                        if (watch.ElapsedMilliseconds > 30000 || File.Exists(Path.Combine(path, "perf-stop")))
                        {
                            Application.ExitThread();
                            return;
                        }

                        if (!did && a.Items.Count == 1 && a.Items[0].R.Path.StartsWith(path + "\\", StringComparison.OrdinalIgnoreCase))
                        {
                            did = true;
                            a.Park(a.Items[0], true);
                            if (!a.Asleep)
                            {
                                Log("Perf park error: " + a.LastMessage);
                                Application.ExitThread();
                                return;
                            }

                            File.WriteAllText(Path.Combine(path, "perf-sleep"), a.ObserverId.ToString());
                        }
                    };
                    t.Start();
                    Application.Run();
                }
            }

            return 0;
        }

        [STAThread]
        static int Main(string[] a)
        {
            if (a.Length == 0)
                return Isolate();
            if (a[0] == "--observe")
                return Observer.Run(a);
            try
            {
                if (a[0] == "--measure")
                    return Measure(a[1]);
                if (a[0] == "--crash")
                    return Crash(a);
                Application.EnableVisualStyles();
                Application.SetCompatibleTextRenderingDefault(false);
                Application.SetUnhandledExceptionMode(UnhandledExceptionMode.ThrowException);
                Run();
                return 0;
            }
            catch (Exception ex)
            {
                Log(ex.ToString());
                return 1;
            }
        }
    }
}
