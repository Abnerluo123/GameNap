using System;
using System.Drawing;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace GameNap
{
    internal sealed partial class Dashboard
    {
        [DllImport("user32.dll")] static extern IntPtr CreatePopupMenu();
        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        static extern bool AppendMenu(IntPtr menu, uint flags, UIntPtr id, string text);
        [DllImport("user32.dll")] static extern int TrackPopupMenuEx(IntPtr menu, uint flags, int x, int y, IntPtr owner, IntPtr options);
        [DllImport("user32.dll")] static extern bool DestroyMenu(IntPtr menu);

        int Popup(string[] options, int current, Point position)
        {
            // Keep the native menu alive until the user has chosen or cancelled.
            IntPtr menu = CreatePopupMenu();
            if (menu == IntPtr.Zero) return -1;
            try
            {
                for (int i=0; i<options.Length; i++)
                    if (!AppendMenu(menu, i==current ? 8u : 0u, (UIntPtr)(i+1), options[i])) return -1;
                return TrackPopupMenuEx(menu, 0x182, position.X, position.Y, Handle, IntPtr.Zero)-1;
            }
            finally { DestroyMenu(menu); }
        }

        internal int settingsTab;
        internal TextBox logText;
        bool technical;
        Rule editing;
        Record editingRecord;
        internal Record SelectedRecord
        {
            get { return editingRecord!=null && app.Items.Contains(editingRecord) ? editingRecord : null; }
        }
        static readonly string[] Navigation = { "常规", "托盘与内存", "诊断日志" };
        static readonly string[] LoggingModes = { "关闭", "标准", "详细" };
        static readonly string[] MemoryModes = { "快速恢复", "智能优化", "节省内存" };
        static readonly string[] MemoryTips = { "不主动腾出内存，优先快速恢复。", "系统内存紧张时，尝试腾出空间。", "休眠后尝试腾出内存，恢复时可能稍慢。" };

        public void Preferences() { OpenSettings(0); }
        internal void OpenSettings(int index)
        {
            Navigate(View.Settings);
            ResetNavigation();
            settingsTab=index;
            if (index==2) OpenLogs(); else CloseLogs();
            Invalidate();
        }
        internal void Edit(Rule rule)
        {
            Edit(app.Items.FirstOrDefault(x=>x.R==rule) ?? new Record{R=rule});
        }
        internal void Edit(Record item)
        {
            editing=item.R;
            editingRecord=item.T==null ? null : item;
            Navigate(View.Rule);
            Invalidate();
        }
        void RemoveRule(Rule rule)
        {
            if (MessageBox.Show(this,"从列表移除「"+rule.Name+"」？已收纳的窗口会先恢复，不会退出应用或删除文件。\n\n如需长期忽略自动识别的游戏，请关闭启用开关。","从列表移除",MessageBoxButtons.OKCancel,MessageBoxIcon.Question,MessageBoxDefaultButton.Button2)!=DialogResult.OK) return;
            if (app.Forget(rule)) { Home(); Flash("已从列表移除"); }
            else Flash("移除未完成，请检查恢复状态和配置");
        }
        bool Commit(Action undo)
        {
            bool saved=app.Save();
            if (!saved)
            {
                undo();
                Journal.Level=app.S.Logging;
                Flash("保存失败，未应用更改");
            }
            if (saved) Journal.Write(screen==View.Rule ? "rule.updated" : "settings.updated");
            app.Refresh();
            return saved;
        }
        void Change<T>(T value, T previous, Action<T> set)
        {
            set(value);
            Commit(()=>set(previous));
        }
        void ToggleLogin()
        {
            bool old=app.S.Start;
            try
            {
                if (!app.Demo) Settings.Login(!old);
                app.S.Start=!old;
                if (!Commit(()=>app.S.Start=old) && !app.Demo) Settings.Login(old);
            }
            catch(Exception ex)
            {
                MessageBox.Show(this,ex.Message,"无法更新自启动设置",MessageBoxButtons.OK,MessageBoxIcon.Warning);
            }
        }
        void Field(Graphics g, int x, int y, int h, string title, string note, bool separator=true)
        {
            if (separator) Box(g,x,y-1,W-x-44,1,Ink.Line,0);
            T(g,title,x,y+h/2-22,W-x-239,23,14,Ink.Text,true);
            T(g,note,x,y+h/2+1,W-x-227,21,12,Ink.Muted);
        }
        void ToggleRow(Graphics g, int x, int y, int h, string title, string note, bool value, Action onToggle, bool separator=true)
        {
            Field(g,x,y,h,title,note,separator);
            Switch(g,W-82,y+h/2-10,value,onToggle,title);
        }
        void Choice(Graphics g,int y,string[] labels,int current,Action<int> change)
        {
            int x=W-206;
            Box(g,x,y,162,32,R(x,y,162,32).Contains(mx,my) ? Ink.Hover : Ink.Quiet,6);
            T(g,labels[current],x+13,y,122,32,13,Ink.Text);
            using (var p = new Pen(Ink.Muted,1.35f*scale))
                g.DrawLines(p,new[]{new Point(P(x+137),P(y+14)),new Point(P(x+142),P(y+19)),new Point(P(x+147),P(y+14))});
            HitArea(x,y,162,32,()=>{
                int i=Popup(labels,current,PointToScreen(new Point(P(x),P(y+33))));
                if(i>=0 && i!=current && !IsDisposed) change(i);
            },"当前："+labels[current]);
        }
        void PaintPreferences(Graphics g)
        {
            for (int i=0;i<Navigation.Length;i++)
            {
                int index=i,y=74+i*48;
                bool active=settingsTab==index;
                if(active || R(22,y,146,41).Contains(mx,my)) Box(g,22,y,146,41,active ? Ink.Tint : Ink.Quiet,8);
                if(active) Box(g,22,y+11,3,19,Ink.Action,2);
                T(g,Navigation[i],40,y,121,41,14,active ? Ink.Accent : Ink.Muted,active);
                HitArea(22,y,146,41,()=>OpenSettings(index),Navigation[i]);
            }
            T(g,"GameNap  "+typeof(Dashboard).Assembly.GetName().Version.ToString(3),30,H-49,145,24,12,Ink.Soft);
            if (settingsTab==0) General(g);
            else if (settingsTab==1) TraySettings(g);
            else LogSettings(g);
        }
        void General(Graphics g)
        {
            var s=app.S;
            int held=app.Items.Count(i=>i.Sleep!=null),width=W-212;
            Card(g,190,74,width,87);
            string[] values={(app.Items.Count-held).ToString(),held.ToString(),app.Load+"%"};
            string[] labels={"运行中","已收纳","系统内存占用"};
            for (int i=0;i<3;i++)
            {
                int x=190+i*width/3;
                if(i>0) Box(g,x,97,1,41,Ink.Line,0);
                T(g,labels[i],x+22,87,width/3-36,23,12,Ink.Muted);
                T(g,values[i],x+21,108,width/3-36,37,23,i==1 ? Ink.Accent : Ink.Text,true);
            }
            int h=Math.Min(86,(H-197)/4);
            Card(g,190,177,width,h*4);
            ToggleRow(g,212,177,h,"自动收纳","点击已启用应用的关闭按钮时，收纳到托盘而不退出。",s.Auto,()=>Change(!s.Auto,s.Auto,v=>s.Auto=v),false);
            ToggleRow(g,212,177+h,h,"使用 Alt + F4 收纳",s.Auto ? "按下快捷键时收纳当前应用。" : "开启自动收纳后生效。",s.Alt,()=>Change(!s.Alt,s.Alt,v=>s.Alt=v));
            ToggleRow(g,212,177+2*h,h,"再次启动时恢复",s.Auto ? "尝试恢复已收纳的同一应用，不会结束新进程。" : "开启自动收纳后生效。",s.RestoreTwin,()=>Change(!s.RestoreTwin,s.RestoreTwin,v=>s.RestoreTwin=v));
            ToggleRow(g,212,177+3*h,h,"登录时启动 GameNap","登录 Windows 后延迟 35 秒启动，不预加载游戏。",s.Start,ToggleLogin);
        }
        void TraySettings(Graphics g)
        {
            var s=app.S;
            Card(g,190,74,W-212,72);
            T(g,app.merged==null ? "当前托盘图标：GameNap" : "当前托盘图标："+app.merged.R.Name,212,85,W-256,24,14,Ink.Text,true);
            T(g,app.merged==null ? "左键单击收纳全部已启用应用，右键打开菜单。单击应用图标可恢复。" : "左键单击恢复此应用，右键打开菜单，可一键收纳其他应用。",212,109,W-256,23,12,Ink.Muted);
            int h=Math.Min(78,(H-182)/5), y=162;
            Card(g,190,y,W-212,h*5);
            ToggleRow(g,212,y,h,"合并单个应用图标","仅收纳一个应用且无其他待收纳应用时，显示其图标。",s.SingleTray,()=>Change(!s.SingleTray,s.SingleTray,v=>s.SingleTray=v),false);
            y+=h;
            Field(g,212,y,h,"图标不透明度","同时应用于 GameNap 和已收纳的应用图标。");
            Choice(g,y+h/2-16,new[]{"100%","85%","70%","50%"},Array.IndexOf(TrayArt.Levels,s.Opacity),i=>Change(TrayArt.Levels[i],s.Opacity,v=>s.Opacity=v));
            y+=h;
            Field(g,212,y,h,"收纳通知","提醒你应用已收纳，并未退出。");
            Choice(g,y+h/2-16,new[]{"每次提醒","每个应用仅一次","不提醒"},s.Notify,i=>Change(i,s.Notify,v=>s.Notify=v));
            y+=h;
            Field(g,212,y,h,"休眠时的内存策略",MemoryTips[s.Memory]);
            Choice(g,y+h/2-16,MemoryModes,s.Memory,i=>Change(i,s.Memory,v=>s.Memory=v));
            y+=h;
            ToggleRow(g,212,y,h,"内存占用提醒","系统内存占用持续达到 85% 时提醒，不会关闭应用。",s.Alerts,()=>Change(!s.Alerts,s.Alerts,v=>s.Alerts=v));
        }
        void OpenLogs()
        {
            if(logText==null)
            {
                logText=new TextBox { Multiline=true, ScrollBars=ScrollBars.Vertical, ReadOnly=true,
                    BorderStyle=BorderStyle.None, Font=F(12,false), ForeColor=Ink.Text, BackColor=Ink.Paper,
                    WordWrap=true, ShortcutsEnabled=true };
                Controls.Add(logText);
            }
            LayoutSearch();
            ReadLogs();
        }
        void CloseLogs()
        {
            if(logText!=null) { logText.Dispose(); logText=null; }
            technical=false;
        }
        void ReadLogs()
        {
            string text=Journal.Read();
            logText.Text=technical ? text : LogViewer.Readable(text);
            logText.Visible=logText.TextLength>0;
            LayoutSearch();
            logText.Select(logText.TextLength,0);
            logText.ScrollToCaret();
            Invalidate();
        }
        internal void LoggingLevel(int value)
        {
            Change(value,app.S.Logging,v=>app.S.Logging=v);
            if (logText!=null) ReadLogs();
        }
        void CopyLogs()
        {
            if (logText.TextLength==0) { Flash("没有可复制的日志"); return; }
            try { Clipboard.SetText(logText.SelectionLength>0 ? logText.SelectedText : logText.Text); Flash("已复制日志"); }
            catch(ExternalException) { Flash("剪贴板正忙，请重试"); }
        }
        void ClearLogs()
        {
            if(logText.TextLength==0) return;
            if(MessageBox.Show(this,"清空本机的诊断日志？应用规则和设置不会被删除。","清空日志",MessageBoxButtons.YesNo,MessageBoxIcon.Question,MessageBoxDefaultButton.Button2)!=DialogResult.Yes) return;
            Flash(Journal.Clear() ? "已清空日志" : "清空失败，请检查文件权限");
            ReadLogs();
        }
        void LogSettings(Graphics g)
        {
            Card(g,190,74,W-212,78);
            string[] tips={"不写入新日志，已保存的记录仍可查看。","仅记录操作与错误，不记录完整路径。","额外记录处理步骤，排查结束后建议关闭。"};
            Field(g,212,74,78,"本地日志",tips[app.S.Logging],false);
            Choice(g,97,LoggingModes,app.S.Logging,LoggingLevel);
            Card(g,190,168,W-212,H-188);
            T(g,"最近记录",212,170,130,48,14,Ink.Text,true);
            Switch(g,W-82,184,technical,()=>{technical=!technical;ReadLogs();},"切换时间精度和技术字段");
            T(g,"技术详情",W-153,170,65,48,12,Ink.Muted);
            if(logText==null || logText.TextLength==0) T(g,"暂无日志",212,(H+140)/2-15,W-256,30,14,Ink.Soft,false,true);
            Box(g,212,H-74,W-256,1,Ink.Line,0);
            T(g,Journal.Failed ? "上次写入失败，请检查文件权限。" : "仅保存在本机，最多 2 份，每份 256 KiB。",212,H-72,W-475,49,12,Ink.Muted);
            Button(g,"刷新",W-243,H-62,60,30,false,ReadLogs,"重新读取本地日志");
            Button(g,"复制",W-173,H-62,60,30,false,CopyLogs,"复制选中内容，未选择时复制全部");
            Button(g,"清空",W-103,H-62,60,30,false,ClearLogs,"仅删除本地日志，保留所有应用与设置");
        }
        void PaintRule(Graphics g)
        {
            var r=editing;
            var item=SelectedRecord;
            int card=item==null ? 76 : 96;
            Card(g,22,74,W-44,card);
            T(g,r.Name,44,85,W-220,26,16,Ink.Text,true);
            T(g,SourceLabel(r.Source),W-162,85,118,26,12,Ink.Muted,false,true);
            T(g,r.Path,44,111,W-88,23,12,Ink.Muted);
            HitArea(43,110,W-85,25,()=>MessageBox.Show(this,r.Path,"应用路径"),r.Path);
            if (item!=null)
            {
                string details="PID "+item.T.Pid+"   ·   "+item.MemoryInfo;
                if(item.Sleep!=null) details+="   ·   "+item.Status+" "+Manager.Duration(item.Sleep);
                T(g,details,44,135,W-88,23,12,Ink.Muted);
                HitArea(44,135,W-88,23,()=>MessageBox.Show(this,item.MemoryHint,"内存占用"),item.MemoryHint);
            }
            int y=74+card+14, h=Math.Min(85,(H-y-70)/4);
            Card(g,22,y,W-44,4*h);
            if (r.Protected) Field(g,44,y,h,"无法收纳","检测到保护组件，已跳过此应用。",false);
            else ToggleRow(g,44,y,h,"启用收纳","加入一键收纳，并在全局自动收纳开启时接管关闭操作。",r.Enabled,()=>app.Toggle(r),false);
            y+=h;
            Field(g,44,y,h,"收纳方式",r.TrayOnly ? "仅隐藏窗口，应用仍在后台运行。" : "隐藏窗口并暂停主进程，独立子进程不受影响。");
            Choice(g,y+h/2-16,new[]{"休眠并收纳","仅收纳到托盘"},r.TrayOnly ? 1 : 0,i=>Change(i==1,r.TrayOnly,v=>r.TrayOnly=v));
            y+=h;
            Field(g,44,y,h,"内存策略",r.TrayOnly ? "仅收纳到托盘时不调整内存。" : MemoryTips[r.Memory<0 ? app.S.Memory : r.Memory]);
            if(!r.TrayOnly) Choice(g,y+h/2-16,new[]{"跟随全局设置","快速恢复","智能优化","节省内存"},r.Memory+1,i=>Change(i-1,r.Memory,v=>r.Memory=v));
            else T(g,"不适用",W-106,y,62,h,13,Ink.Soft,false,true);
            y+=h;
            ToggleRow(g,44,y,h,"静默收纳","不显示此应用收纳成功的通知。",r.Silent,()=>Change(!r.Silent,r.Silent,v=>r.Silent=v));
            int bottom=y+h+14;
            if(r.IsXbox) T(g,"Xbox / 微软商店游戏尚未测试，可能丢失进度。",26,bottom,W-345,34,12,Ink.Accent);
            if(item!=null && item.Sleep!=null)
                Button(g,"彻底退出应用…",W-288,bottom,132,34,false,()=>app.ConfirmClose(item),"先恢复，再请求正常退出，需确认");
            Button(g,"从列表移除…",W-144,bottom,122,34,false,()=>RemoveRule(r),"只移除规则，不删除文件或退出应用");
        }
    }
}
