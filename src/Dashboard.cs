using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace GameNap
{
    internal static partial class Ink
    {
        public static Color Hex(string s)
        {
            return ColorTranslator.FromHtml("#" + s);
        }

        public static Font Font(float n, bool bold)
        {
            return new Font("Microsoft YaHei UI", n, bold ? FontStyle.Bold : FontStyle.Regular, GraphicsUnit.Pixel);
        }

        public static void Box(Graphics g, Rectangle r, Color c, int radius)
        {
            using (var b = new SolidBrush(c))
            {
                if (radius < 1)
                {
                    g.FillRectangle(b, r);
                    return;
                }

                using (var p = new GraphicsPath())
                {
                    int d = Math.Min(Math.Min(r.Width, r.Height), radius * 2);
                    p.AddArc(r.X, r.Y, d, d, 180, 90);
                    p.AddArc(r.Right - d, r.Y, d, d, 270, 90);
                    p.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
                    p.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
                    p.CloseAllFigures();
                    g.FillPath(b, p);
                }
            }
        }

        // Three custom stepped Z strokes; the smaller variant is simplified at tray sizes.
        static void Z(Graphics g, Color color, float x, float y, float width, float stroke)
        {
            using (var p = new Pen(color, stroke))
            {
                p.StartCap = p.EndCap = LineCap.Square;
                p.LineJoin = LineJoin.Bevel;
                float h = width * .93f;
                g.DrawLines(p, new[] { new PointF(x, y), new PointF(x + width, y),
                    new PointF(x, y + h), new PointF(x + width, y + h) });
            }
        }
        public static void Mark(Graphics g, int x, int y, int w)
        {
            var save = g.Save();
            g.TranslateTransform(x, y);
            g.ScaleTransform(w / 100f, w / 100f);
            Box(g, new Rectangle(2, 2, 96, 96), Dark, 23);
            if (w <= 32)
            {
                Z(g, White, 20, 45, 35, 11);
                Z(g, Hex("A0BBFF"), 63, 19, 18, 8);
            }
            else
            {
                Z(g, White, 19, 51, 30, 9.2f);
                Z(g, White, 43, 24, 18, 6.3f);
                Z(g, Hex("93B2FF"), 71, 16, 11, 4.7f);
            }
            g.Restore(save);
        }
    }

    internal sealed partial class Dashboard : Form
    {
        readonly Manager app;
        readonly float scale;
        internal readonly SearchField search;
        readonly Dictionary<int, Font> fonts = new Dictionary<int, Font>();
        readonly List<Hit> areas = new List<Hit>();
        int tab, scroll;
        internal enum View { Library, Settings, Add, Rule }
        internal View screen;
        internal bool InLibrary { get { return screen==View.Library; } }
        string previousQuery = "", notification = "";
        int previousScroll;
        readonly Timer noticeTimer = new Timer { Interval = 2800 };
        readonly ToolTip hint = new ToolTip { InitialDelay = 650, ReshowDelay = 250, ShowAlways = false };
        internal void Flash(string text)
        {
            notification = text;
            noticeTimer.Stop();
            noticeTimer.Start();
            Invalidate();
        }
        string hover = "";
        int mx = -1, my = -1;
        bool ready;
        class Hit
        {
            public Rectangle R;
            public Action Action;
            public string Help;
        }

        public Dashboard(Manager a)
        {
            app = a;
            Text = "GameNap";
            FormBorderStyle = FormBorderStyle.None;
            Icon = a.Logo;
            StartPosition = FormStartPosition.CenterScreen;
            BackColor = Ink.Bg;
            DoubleBuffered = true;
            AutoScaleMode = AutoScaleMode.None;
            var bounds = Screen.FromPoint(Cursor.Position).WorkingArea;
            using (var g = CreateGraphics())
                scale = Math.Max(.88f, Math.Min(g.DpiX / 96f, Math.Min((bounds.Width - 64) / 900f, (bounds.Height - 72) / 484f)));
            Size = new Size(P(900), P(484));
            MinimumSize = new Size(P(830), P(466));
            ResizeRedraw = true;
            KeyPreview = true;
            AllowDrop = true;
            search = new SearchField
            {
                BorderStyle = BorderStyle.None,
                BackColor = Ink.Paper,
                ForeColor = Ink.Text,
                Font = F(13, false),
                MaxLength = 100
            };
            Controls.Add(search);
            search.GotFocus += (o,e)=>Invalidate();
            search.LostFocus += (o,e)=>Invalidate();
            noticeTimer.Tick += (o,e) => { noticeTimer.Stop(); notification = ""; Invalidate(); };
            search.TextChanged += (o, e) =>
            {
                scroll = 0;
                if (screen == View.Add) FilterProcesses();
                Invalidate();
            };
            DragEnter += (o, e) =>
            {
                e.Effect = e.Data.GetDataPresent(DataFormats.FileDrop) ? DragDropEffects.Copy : DragDropEffects.None;
            };
            DragDrop += (o, e) =>
            {
                foreach (string path in (string[])e.Data.GetData(DataFormats.FileDrop))
                    AddPath(path);
            };
            ready = true;
            ApplyTheme();
            LayoutSearch();
        }

        int P(double n)
        {
            return (int)Math.Round(n * scale);
        }

        int W
        {
            get
            {
                return (int)Math.Round(ClientSize.Width / scale);
            }
        }

        int H
        {
            get
            {
                return (int)Math.Round(ClientSize.Height / scale);
            }
        }

        int Limit
        {
            get
            {
                return Math.Max(1, (H - 183) / 60);
            }
        }

        Font F(int n, bool bold)
        {
            int key = bold ? -n : n;
            if (!fonts.ContainsKey(key))
                fonts[key] = Ink.Font(n * scale, bold);
            return fonts[key];
        }

        Rectangle R(int x, int y, int w, int h)
        {
            return new Rectangle(P(x), P(y), P(w), P(h));
        }

        void Box(Graphics g, int x, int y, int w, int h, Color c, int radius)
        {
            Ink.Box(g, R(x, y, w, h), c, P(radius));
        }

        void T(Graphics g, string text, int x, int y, int w, int h, int size, Color c, bool bold = false, bool centered = false)
        {
            TextRenderer.DrawText(g, text, F(size, bold), R(x, y, w, h), c, TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding | TextFormatFlags.SingleLine | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | (centered ? TextFormatFlags.HorizontalCenter : TextFormatFlags.Left));
        }

        void HitArea(int x, int y, int w, int h, Action action, string help)
        {
            areas.Add(new Hit { R = R(x, y, w, h), Action = action, Help = help });
        }

        void Button(Graphics g, string label, int x, int y, int w, int h, bool primary, Action action, string help)
        {
            bool over = R(x, y, w, h).Contains(mx, my);
            Color fill = primary ? (over ? Ink.ActionHover : Ink.Action) : (over ? Ink.Hover : Ink.Quiet);
            Box(g, x, y, w, h, fill, 6);
            T(g, label, x, y, w, h, 13, primary ? Ink.White : Ink.Text, true, true);
            HitArea(x, y, w, h, action, help);
        }

        void Switch(Graphics g, int x, int y, bool on, Action click, string hint)
        {
            Box(g, x, y, 36, 20, on ? Ink.Action : Ink.Off, 10);
            Box(g, x + (on ? 19 : 3), y + 3, 14, 14, Ink.White, 7);
            HitArea(x - 6, y - 7, 48, 34, click, hint);
        }

        void LayoutSearch()
        {
            if (!ready) return;
            search.Bounds = screen == View.Add ? R(56,82,Math.Max(100,W-550),23) : R(W-302,82,148,23);
            if (logText != null && logText.Visible) logText.Bounds=R(212,221,Math.Max(80,W-256),Math.Max(40,H-302));
        }
        void Navigate(View next)
        {
            if (screen == next) return;
            if (InLibrary) { previousQuery=search.Text; previousScroll=scroll; }
            if (screen == View.Add) ReleaseProcesses();
            if (screen == View.Settings) CloseLogs();
            if (screen == View.Rule) { editing=null; editingRecord=null; }
            screen = next;
            ResetNavigation();
            search.Visible = InLibrary || next==View.Add;
            search.Hint = InLibrary ? "搜索应用" : "搜索应用、进程名或 PID";
            search.Text = InLibrary ? previousQuery : "";
            scroll = InLibrary ? previousScroll : 0;
            LayoutSearch();
            search.Invalidate();
            if (screen==View.Add) search.Focus();
            Invalidate();
        }
        void ResetNavigation()
        {
            areas.Clear();
            grabOffset=-1;
            track=thumb=Rectangle.Empty;
            hover = "";
            notification="";
            hint.RemoveAll();
            Cursor = Cursors.Default;
        }
        public void Home() { Navigate(View.Library); }

        protected override void OnResize(EventArgs e)
        {
            base.OnResize(e);
            if (ready)
            {
                LayoutSearch();
                app.Refresh();
            }
        }

        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            if (e.CloseReason == CloseReason.UserClosing)
            {
                e.Cancel = true;
                Home();
                Hide();
                BufferedGraphicsManager.Current.Invalidate();
                app.Refresh();
            }

            base.OnFormClosing(e);
        }

        public void Redraw()
        {
            Invalidate();
        }

        Rectangle track, thumb;
        int scrollRange, grabOffset=-1;
        void DragScroll(int mouseY)
        {
            int travel=track.Height-thumb.Height;
            if (travel<=0) return;
            int y=Math.Max(0,Math.Min(travel,mouseY-grabOffset-track.Top));
            int next=(int)Math.Round((double)y*scrollRange/travel);
            if (next!=scroll) { scroll=next; Invalidate(); }
        }
        protected override void OnMouseDown(MouseEventArgs e)
        {
            if(e.Button==MouseButtons.Left && track.Contains(e.Location))
            {
                grabOffset=thumb.Contains(e.Location) ? e.Y-thumb.Y : thumb.Height/2;
                Capture=true;
                DragScroll(e.Y);
            }
            base.OnMouseDown(e);
        }
        protected override void OnMouseCaptureChanged(EventArgs e)
        {
            if(!Capture) grabOffset=-1;
            base.OnMouseCaptureChanged(e);
        }
        protected override void OnMouseWheel(MouseEventArgs e)
        {
            if (InLibrary || screen == View.Add) scroll = Math.Max(0, scroll - e.Delta / 120);
            Invalidate();
            base.OnMouseWheel(e);
        }

        protected override void OnMouseLeave(EventArgs e)
        {
            mx = my = -1;
            hover = "";
            hint.RemoveAll();
            Invalidate();
            base.OnMouseLeave(e);
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            if (grabOffset>=0 && Capture) { DragScroll(e.Y); return; }
            mx = e.X;
            my = e.Y;
            var hit = areas.LastOrDefault(z => z.R.Contains(e.Location));
            string next = hit == null ? "" : hit.Help;
            if (next != hover)
            {
                hover = next;
                if (next.Length > 0) hint.SetToolTip(this, next); else hint.RemoveAll();
                Cursor = hit == null ? Cursors.Default : Cursors.Hand;
                Invalidate();
            }

            base.OnMouseMove(e);
        }

        protected override void OnMouseClick(MouseEventArgs e)
        {
            if (e.Button == MouseButtons.Left)
            {
                var h = areas.LastOrDefault(z => z.R.Contains(e.Location));
                if (h != null)
                {
                    hover = "";
                    hint.RemoveAll();
                    h.Action();
                }
            }

            base.OnMouseClick(e);
        }

        protected override bool ProcessCmdKey(ref Message msg, Keys key)
        {
            if (key == Keys.Escape)
            {
                if (search.Visible && search.Text.Length > 0) search.Clear();
                else if (!InLibrary) Home();
                else Close();
                return true;
            }

            if (screen == View.Add && ProcessPickerKey(key)) return true;
            if (search.Visible && key == (Keys.Control | Keys.F))
            {
                search.Focus();
                return true;
            }

            if (search.Visible && key == (Keys.Control | Keys.O))
            {
                Browse();
                return true;
            }

            if (InLibrary && (key == Keys.PageDown || key == Keys.PageUp))
            {
                scroll = Math.Max(0, scroll + (key == Keys.PageDown ? Limit : -Limit));
                Invalidate();
                return true;
            }

            return base.ProcessCmdKey(ref msg, key);
        }

        List<Record> Rows()
        {
            var items = new List<Record>(app.Items);
            foreach (var r in app.S.Rules)
                if (!items.Any(z => z.R == r))
                    items.Add(new Record { R = r });
            string q = search.Text.Trim();
            return items.Where(z => (tab == 0 || tab == 1 && z.T != null && z.Sleep == null || tab == 2 && z.Sleep != null || tab == 3 && !z.R.Enabled) && (q.Length == 0 || z.R.Name.IndexOf(q, StringComparison.CurrentCultureIgnoreCase) >= 0 || Path.GetFileName(z.R.Path).IndexOf(q, StringComparison.OrdinalIgnoreCase) >= 0)).OrderBy(z => z.Sleep != null ? 0 : z.T != null ? 1 : 2).ThenBy(z => z.R.Name).ToList();
        }

        public void FocusRule(Rule rule)
        {
            Home();
            tab = 0;
            search.Clear();
            scroll = Math.Max(0, Rows().FindIndex(x => x.R == rule));
            Invalidate();
        }

        void Card(Graphics g, int x, int y, int w, int h)
        {
            Box(g,x,y,w,h,Ink.Line,11);
            Box(g,x+1,y+1,w-2,h-2,Ink.Paper,10);
        }
        void SearchBox(Graphics g, int x, int width)
        {
            Box(g,x,74,width,35,search.Focused ? Ink.Accent : Ink.Line,8);
            Box(g,x+1,75,width-2,33,Ink.Paper,7);
            using (var pen = new Pen(Ink.Muted,1.5f*scale))
            {
                g.DrawEllipse(pen,R(x+12,84,11,11));
                g.DrawLine(pen,P(x+21),P(94),P(x+25),P(98));
            }
        }
        void Scrollbar(Graphics g, int top, int length, int visible, int total)
        {
            if (total<=visible) return;
            int height = Math.Max(20, length*visible/total);
            int y = top + (length-height)*scroll/(total-visible);
            track=R(W-35,top,12,length);
            thumb=R(W-35,y,12,height);
            scrollRange=total-visible;
            Box(g,W-31,y,4,height,Ink.Off,2);
        }
        void Header(Graphics g)
        {
            int w = W;
            Box(g,0,0,w,55,Ink.Paper,0);
            Box(g,0,55,w,1,Ink.Line,0);
            if (InLibrary)
            {
                T(g,"GameNap",23,0,145,55,19,Ink.Text,true);
                int parked = app.Items.Count(i=>i.Sleep!=null);
                bool running = app.Items.Any(i => i.Sleep==null && i.R.Enabled && i.R.CanPark);
                if (running || parked>0)
                    Button(g,running ? "一键收纳" : "全部恢复",w-326,13,86,30,false,
                        running ? (Action)app.ParkAll : app.WakeAll,running ? "收纳所有已启用的应用" : "恢复全部已收纳的应用");
                Button(g,"设置",w-229,13,64,30,false,Preferences,"打开设置");
            }
            else
            {
                if(R(14,10,38,35).Contains(mx,my)) Box(g,14,10,38,35,Ink.Quiet,7);
                using(var pen = new Pen(Ink.Text,1.55f*scale))
                {
                    g.DrawLines(pen,new[]{new Point(P(33),P(21)),new Point(P(26),P(28)),new Point(P(33),P(35))});
                    g.DrawLine(pen,P(26),P(28),P(41),P(28));
                }
                HitArea(10,6,48,43,Home,"返回应用列表  ·  Esc");
                T(g,screen==View.Add ? "添加应用" : screen==View.Settings ? "设置" : "应用设置",61,0,160,55,17,Ink.Text,true);
                if (screen==View.Settings || screen==View.Rule) T(g,"更改自动保存",w-268,0,112,55,12,Ink.Soft,false,true);
            }
            Box(g,w-151,17,1,22,Ink.Line,0);
            WindowButtons(g,w);
        }
        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);
            if (!ready || W < 300 || H < 200) return;
            var g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            areas.Clear();
            track=thumb=Rectangle.Empty;
            Header(g);
            if (screen==View.Library) Library(g);
            else if (screen==View.Add) PaintPicker(g);
            else if (screen==View.Settings) PaintPreferences(g);
            else PaintRule(g);
            if (notification.Length>0)
            {
                int span = Math.Min(W-516,Math.Max(134,(int)(TextRenderer.MeasureText(notification,F(12,false)).Width/scale)+36));
                int start=InLibrary ? (W-172-span)/2 : (W-42-span)/2;
                Box(g,start,12,span,31,Ink.Tint,8);
                T(g,notification,start+8,12,span-16,31,12,Ink.Accent,true,true);
            }
            DrawOutline(g);
        }
        void Library(Graphics g)
        {
            int w=W;
            var names = new[]{"全部应用","运行中","已收纳","已停用"};
            int left=22;
            for(int i=0;i<names.Length;i++)
            {
                int index=i, width=i==0 ? 82 : 70;
                bool active = tab==i;
                if(active) Box(g,left,75,width,33,Ink.Tint,8);
                else if(R(left,75,width,33).Contains(mx,my)) Box(g,left,75,width,33,Ink.Quiet,8);
                T(g,names[i],left,75,width,33,14,active ? Ink.Accent : Ink.Muted,active,true);
                HitArea(left,75,width,33,()=>{tab=index;scroll=0;Invalidate();},"筛选："+names[i]);
                left+=width+4;
            }
            SearchBox(g,w-336,196);
            Button(g,"＋  添加应用",w-129,74,107,35,true,Choose,"从运行中的进程或本地 EXE 添加");
            var rows = Rows();
            scroll = Math.Max(0,Math.Min(scroll,rows.Count-Limit));
            int top=126, bottom=H-20;
            Card(g,22,top,w-44,bottom-top);
            if (rows.Count==0)
            {
                int y=(top+bottom)/2-36;
                bool empty=tab==0 && search.Text.Length==0;
                T(g,empty ? "还没有应用" : "没有符合条件的应用",40,y,w-80,34,17,Ink.Text,true,true);
                T(g,empty ? "启动游戏后会自动识别，也可以点击「添加应用」或拖入 EXE。" : "试试其他筛选条件或搜索词。",40,y+37,w-80,26,13,Ink.Muted,false,true);
                return;
            }
            T(g,"应用",43,top,w-611,36,12,Ink.Muted,true);
            T(g,"状态",w-541,top,80,36,12,Ink.Muted,true,true);
            T(g,"内存占用",w-435,top,106,36,12,Ink.Muted,true,true);
            T(g,"独立显存",w-324,top,100,36,12,Ink.Muted,true,true);
            T(g,"启用",w-213,top,76,36,12,Ink.Muted,true,true);
            T(g,"操作",w-116,top,72,36,12,Ink.Muted,true,true);
            Box(g,23,top+36,w-46,1,Ink.Line,0);
            int row=163;
            foreach (var x in rows.Skip(scroll).Take(Limit)) { Row(g,x,row); row+=60; }
            Scrollbar(g,168,bottom-175,Limit,rows.Count);
        }

        internal static string SourceLabel(string value)
        {
            switch (value)
            {
                case "Manual": return "手动添加";
                case "Local": return "本地游戏";
                case "Protected": return "受保护";
                case "System": return "系统应用";
                default: return value;
            }
        }

        void Row(Graphics g, Record x, int y)
        {
            int w=W;
            Rule r=x.R;
            bool live=x.T!=null, held=x.Sleep!=null;
            if (y>163) Box(g,43,y,w-86,1,Ink.Line,0);
            bool hoverName=R(34,y,w-583,60).Contains(mx,my);
            var icon=app.GetIcon(r);
            if(icon==SystemIcons.Application && !String.IsNullOrEmpty(r.Name))
            {
                Box(g,43,y+15,30,30,held ? Ink.Tint : Ink.Quiet,8);
                T(g,System.Globalization.StringInfo.GetNextTextElement(r.Name).ToUpperInvariant(),43,y+15,30,30,15,held ? Ink.Accent : Ink.Muted,true,true);
            }
            else g.DrawIcon(icon,R(43,y+15,30,30));
            T(g,r.Name,86,y,w-656,60,14,hoverName ? Ink.Accent : Ink.Text,true);
            if (hoverName)
                using(var p=new Pen(Ink.Accent,1.4f*scale))
                    g.DrawLines(p,new[]{new Point(P(w-564),P(y+26)),new Point(P(w-560),P(y+30)),new Point(P(w-564),P(y+34))});
            HitArea(34,y,w-583,60,()=>Edit(x),"应用设置  ·  "+SourceLabel(r.Source)+"  ·  "+r.Path);
            string state=held ? x.Status : r.Protected ? "受保护" : r.IsXbox && !r.Experimental ? "未测试" : live ? "运行中" : "未运行";
            if(held || live) Box(g,w-537,y+17,72,26,held ? Ink.Tint : Ink.Quiet,6);
            T(g,state,w-541,y,80,60,13,held ? Ink.Accent : live ? Ink.Text : Ink.Muted,held || live,true);
            string mode=held ? "已收纳 "+Manager.Duration(x.Sleep) : r.Protected ? "受保护，无法收纳" : r.IsXbox && !r.Experimental ? "Xbox 尚未测试，默认关闭" : !r.Enabled ? "已停用自动收纳与一键收纳" : r.TrayOnly ? "仅隐藏窗口" : "收纳时暂停主进程";
            HitArea(w-549,y,110,60,()=>Edit(x),mode);
            T(g,x.MemoryText,w-435,y,106,60,13,x.Memory.Resident<0 ? Ink.Soft : Ink.Text,false,true);
            T(g,x.Video==null ? "—" : Manager.Size(x.Video[0]),w-324,y,100,60,13,x.Video==null || x.Video[0]<0 ? Ink.Soft : Ink.Text,false,true);
            if(live)
            {
                HitArea(w-439,y,112,60,()=>Edit(x),x.MemoryHint);
                HitArea(w-327,y,106,60,()=>Edit(x),"独立显存 "+(x.Video==null ? "—" : Manager.Size(x.Video[0]))+"  ·  共享显存 "+(x.Video==null ? "—" : Manager.Size(x.Video[1])));
            }
            if(!r.Protected)
                Switch(g,w-193,y+20,r.Enabled,()=>app.Toggle(r),"参与自动收纳和一键收纳，不改变当前状态");
            if(live && (held || !r.Protected))
                Button(g,held ? "恢复" : r.TrayOnly ? "收纳" : "休眠",w-116,y+14,72,32,held,()=>{
                    if(held) app.Wake(x,true); else app.Park(x,true);
                },held ? "恢复并显示窗口" : "收纳前请先保存进度");
            else Button(g,"设置",w-116,y+14,72,32,false,()=>Edit(x),"应用设置");
        }

        void AddPath(string path)
        {
            if (path.EndsWith(".lnk", StringComparison.OrdinalIgnoreCase))
            {
                try
                {
                    Type type = Type.GetTypeFromProgID("WScript.Shell");
                    object shell = Activator.CreateInstance(type);
                    object link = type.InvokeMember("CreateShortcut", System.Reflection.BindingFlags.InvokeMethod, null, shell, new object[] { path });
                    path = (string)link.GetType().InvokeMember("TargetPath", System.Reflection.BindingFlags.GetProperty, null, link, null);
                    Marshal.FinalReleaseComObject(link);
                    Marshal.FinalReleaseComObject(shell);
                }
                catch
                {
                    MessageBox.Show(this, "无法解析这个快捷方式，请选择实际的 EXE 文件。");
                    return;
                }
            }

            if (!String.IsNullOrWhiteSpace(path))
                app.Add(path);
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                ReleaseProcesses();
                noticeTimer.Dispose(); hint.Dispose();
                foreach (var f in fonts.Values) f.Dispose();
            }
            base.Dispose(disposing);
        }
    }
}
