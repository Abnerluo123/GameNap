using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace GameNap
{
    internal sealed partial class Dashboard
    {
        internal sealed class Candidate
        {
            public string Path, Name;
            public int Pid;
            public long Started;
            public bool Window, Packaged;
        }
        readonly List<Candidate> candidates=new List<Candidate>();
        internal List<Candidate> matches=new List<Candidate>();
        internal bool scanning;
        bool includeBackground, scanFailed;
        int selected=-1, generation;
#if CHECKS
        internal Func<string[]> SelectExe { get; set; }
        internal int[] DemoProcesses { get; set; }
#endif
        int Capacity { get { return Math.Max(1,(H-183)/53); } }
        internal void Choose()
        {
            Navigate(View.Add);
            includeBackground=false;
            RefreshProcesses();
        }
        void ReleaseProcesses()
        {
            Interlocked.Increment(ref generation);
            scanning=false;
            candidates.Clear();
            matches.Clear();
            selected=-1;
        }
        // Query-only handles. No process is registered, opened for suspension or
        // logged when browsing. Re-read identity on selection to reject PID reuse.
        static Candidate Inspect(int pid)
        {
            int session;
            if(pid<=4 || pid==Win.Self || !Win.ProcessIdToSessionId(pid,out session) || session!=Win.Session) return null;
            IntPtr p=Win.OpenProcess(Win.ProcQuery | Win.Sync,false,pid);
            if(p==IntPtr.Zero) return null;
            try
            {
                if(!Win.Running(p) || !Win.Own(p)) return null;
                string path=Win.Image(p);
                long start=Win.Birth(p);
                if(start<=0 || Policy.Blocked(path)) return null;
                return new Candidate { Pid=pid, Started=start, Path=path, Packaged=Win.Packaged(p) };
            }
            finally { Win.CloseHandle(p); }
        }
        internal void RefreshProcesses()
        {
            if(scanning || screen!=View.Add) return;
            ReleaseProcesses();
            int stamp=generation;
            bool background=includeBackground;
#if CHECKS
            int[] demoIds=DemoProcesses;
#endif
            scanning=true;
            scanFailed=false;
            scroll=0;
            Invalidate();
            Task.Run(delegate {
                var result=new List<Candidate>();
                bool failed=false;
                try
                {
                    var windows=new HashSet<int>(Win.Windows(0).Select(Win.Pid));
                    var pids=new HashSet<int>(windows);
                    // Only enumerate processes without windows on explicit opt-in.
                    if(background)
                    {
#if CHECKS
                        if(demoIds!=null) pids.UnionWith(demoIds);
#else
                        foreach(Process process in Process.GetProcesses())
                            using(process) { try { pids.Add(process.Id); } catch(InvalidOperationException) {} }
#endif
                    }
                    var names=new Dictionary<string,string>(StringComparer.OrdinalIgnoreCase);
                    foreach(int pid in pids)
                    {
                        if(Volatile.Read(ref generation)!=stamp) return;
                        try
                        {
                            Candidate c=Inspect(pid);
                            if(c==null) continue;
                            string name;
                            if(!names.TryGetValue(c.Path,out name))
                            {
                                name=Policy.Detect(c.Path,c.Packaged).Source=="Protected" ? null : Policy.Display(c.Path);
                                names.Add(c.Path,name);
                            }
                            if(name==null) continue;
                            c.Name=name;
                            c.Window=windows.Contains(pid);
                            result.Add(c);
                        }
                        catch(Exception) { /* exited, inaccessible or invalid executable */ }
                    }
                    result=result.OrderByDescending(c=>c.Window).ThenBy(c=>c.Name).ThenBy(c=>c.Pid).ToList();
                }
                catch(Exception) { failed=true; }
                app.Post(()=>{
                    if(stamp!=generation || IsDisposed || screen!=View.Add) return;
                    scanning=false;
                    scanFailed=failed;
                    candidates.AddRange(result);
                    FilterProcesses();
                });
            });
        }
        internal void FilterProcesses()
        {
            string q=search.Text.Trim();
            matches=candidates.Where(c=>(includeBackground || c.Window) && (q.Length==0 ||
                c.Name.IndexOf(q,StringComparison.CurrentCultureIgnoreCase)>=0 ||
                Path.GetFileName(c.Path).IndexOf(q,StringComparison.OrdinalIgnoreCase)>=0 ||
                c.Pid.ToString().Contains(q))).ToList();
            selected=matches.Count==0 ? -1 : 0;
            scroll=0;
            Invalidate();
        }
        internal void Pick(Candidate c)
        {
            Candidate now=null;
            try { now=Inspect(c.Pid); } catch(Exception) { }
            if(now==null || now.Started!=c.Started || !String.Equals(c.Path,now.Path,StringComparison.OrdinalIgnoreCase))
            {
                RefreshProcesses();
                Flash("进程已变化，已重新读取列表");
                return;
            }
            app.Add(c.Path,now.Packaged);
        }
        string[] SelectFiles()
        {
            using(var file=new OpenFileDialog { Title="选择要管理的应用", Filter="应用程序 (*.exe)|*.exe", DefaultExt="exe",
                CheckFileExists=true, CheckPathExists=true, Multiselect=true, RestoreDirectory=true, DereferenceLinks=true })
                return file.ShowDialog(this)==DialogResult.OK ? file.FileNames : new string[0];
        }
        internal void Browse()
        {
            try
            {
#if CHECKS
                var paths=SelectExe==null ? SelectFiles() : SelectExe();
#else
                var paths=SelectFiles();
#endif
                if(paths==null || paths.Length==0) return;
                int count=0, found=0;
                foreach(string path in paths.Distinct(StringComparer.OrdinalIgnoreCase))
                {
                    bool exists=app.S.Find(path)!=null;
                    if(app.Add(path)==null) continue;
                    if(exists) found++; else count++;
                }
                if(paths.Length>1) Flash("新增 "+count+" 个，已在列表中 "+found+" 个");
            }
            catch(Exception e) { MessageBox.Show(this,e.Message,"无法选择文件",MessageBoxButtons.OK,MessageBoxIcon.Warning); }
        }
        bool ProcessPickerKey(Keys key)
        {
            if(key==Keys.F5) { RefreshProcesses(); return true; }
            if(matches.Count==0) return false;
            if(key==Keys.Enter) { if(selected>=0) Pick(matches[selected]); return true; }
            if(key!=Keys.Up && key!=Keys.Down && key!=Keys.PageDown && key!=Keys.PageUp) return false;
            int step=key==Keys.Up ? -1 : key==Keys.Down ? 1 : key==Keys.PageUp ? -Capacity : Capacity;
            selected=Math.Max(0,Math.Min(matches.Count-1,selected+step));
            scroll=Math.Max(selected-Capacity+1,Math.Min(selected,scroll));
            Invalidate();
            return true;
        }
        protected override void OnMouseDoubleClick(MouseEventArgs e)
        {
            if (screen==View.Add && e.Button==MouseButtons.Left && R(24,163,W-163,Capacity*53).Contains(e.Location))
            {
                int index=scroll+(int)((e.Y-P(163))/(53*scale));
                if(index>=0 && index<matches.Count && index==selected) Pick(matches[index]);
            }
            base.OnMouseDoubleClick(e);
        }
        void PaintPicker(Graphics g)
        {
            int w=W;
            SearchBox(g,22,w-500);
            T(g,"包含后台进程",w-455,74,96,35,13,Ink.Muted);
            Switch(g,w-357,82,includeBackground,()=>{includeBackground=!includeBackground;ReleaseProcesses();RefreshProcesses();},"后台进程仅登记路径，出现可管理窗口后才生效");
            Button(g,scanning ? "读取中…" : "刷新",w-292,74,87,35,false,RefreshProcesses,"重新读取进程  ·  F5");
            Button(g,"选择 EXE 文件…",w-192,74,170,35,true,Browse,"从本机选择一个或多个 EXE  ·  Ctrl + O");
            Card(g,22,126,w-44,H-146);
            T(g,scanning ? "读取进程…" : "应用  ·  "+matches.Count+" 个进程",43,126,w-552,36,12,Ink.Muted,true);
            T(g,"进程名",w-547,126,213,36,12,Ink.Muted,true);
            T(g,"PID",w-322,126,80,36,12,Ink.Muted,true,true);
            T(g,"状态",w-234,126,90,36,12,Ink.Muted,true,true);
            T(g,"操作",w-123,126,76,36,12,Ink.Muted,true,true);
            Box(g,23,162,w-46,1,Ink.Line,0);
            if(matches.Count==0)
            {
                int y=(H+143)/2-30;
                string info=scanning ? "正在读取进程…" : scanFailed ? "无法读取进程，请刷新重试" : "没有符合条件的进程";
                T(g,info,40,y,w-80,30,16,Ink.Text,true,true);
                if(!scanning) T(g,"可开启「包含后台进程」，或直接选择 EXE 文件。",40,y+34,w-80,22,13,Ink.Muted,false,true);
                return;
            }
            scroll=Math.Min(scroll,Math.Max(0,matches.Count-Capacity));
            selected=Math.Max(scroll,Math.Min(selected,scroll+Capacity-1));
            int row=163;
            for(int i=scroll;i<Math.Min(scroll+Capacity,matches.Count);i++,row+=53)
            {
                Candidate c=matches[i];
                bool known=app.S.Find(c.Path)!=null;
                int index=i;
                if(i==selected) Box(g,24,row,w-48,52,Ink.Tint,6);
                else if(R(24,row,w-48,52).Contains(mx,my)) Box(g,24,row,w-48,52,Ink.Bg,6);
                T(g,c.Name,43,row,w-608,52,14,Ink.Text,true);
                T(g,Path.GetFileName(c.Path),w-547,row,217,52,13,Ink.Muted);
                T(g,c.Pid.ToString(),w-322,row,80,52,13,Ink.Muted,false,true);
                T(g,c.Window ? "有窗口" : "后台",w-234,row,90,52,13,Ink.Muted,false,true);
                HitArea(24,row,w-163,52,()=>{selected=index;Invalidate();},c.Path+(c.Window ? "" : "  ·  仅登记路径，等待主窗口"));
                Button(g,known ? "已添加" : "添加",w-123,row+11,76,30,i==selected && !known,()=>Pick(c),known ? "定位到已有应用" : "按可执行文件路径添加，不会立即收纳");
                if(i+1<matches.Count) Box(g,43,row+52,w-90,1,Ink.Line,0);
            }
            Scrollbar(g,168,H-195,Capacity,matches.Count);
        }
    }
}
