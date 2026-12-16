using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace GameNap
{
    internal sealed partial class Dashboard
    {
        protected override CreateParams CreateParams
        {
            get
            {
                var p = base.CreateParams;
                // Retain native resizing, Aero Snap, minimize/maximize and Alt+Space,
                // but remove WS_CAPTION, including during WM_PRINT/thumbnail capture.
                p.Style = (p.Style & ~0x00C00000) | 0x000F0000;
                return p;
            }
        }
        internal bool nativeFrame;
        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            nativeFrame=Ink.Frame(this);
        }
        public void ApplyTheme()
        {
            BackColor = Ink.Bg;
            search.BackColor = Ink.Paper;
            search.ForeColor = Ink.Text;
            if (logText != null) { logText.BackColor = Ink.Paper; logText.ForeColor = Ink.Text; }
            nativeFrame=Ink.Frame(this);
            Invalidate(true);
        }

        // Use the native resizable window and system menu, but paint the entire
        // top row as client content. HTCAPTION delegates dragging, snap and
        // double-click maximize to Windows instead of moving the form by hand.
        internal int ChromeHit(Point p)
        {
            int x = p.X, y = p.Y, w = ClientSize.Width, h = ClientSize.Height;
            int rim = Math.Max(4, P(5));
            if (WindowState != FormWindowState.Maximized)
            {
                bool l = x < rim, r = x >= w-rim, t = y < rim, b = y >= h-rim;
                if (t && l) return 13;
                if (b && l) return 16;
                if (b && r) return 17;
                if (t && r) return 14;
                if (t) return 12;
                if (l) return 10;
                if (r) return 11;
                if (b) return 15;
            }
            if (y < P(55) && x < w-P(342) && (InLibrary || x > P(65))) return 2;
            return 1;
        }
        // Form adds the system resize border to its remembered client size
        // during a restore. In this window the client is already edge-to-edge.
        Size restoring;
        protected override void SetBoundsCore(int x,int y,int width,int height,BoundsSpecified specified)
        {
            if (!restoring.IsEmpty && WindowState==FormWindowState.Normal &&
                new Size(width,height)==base.SizeFromClientSize(restoring))
            {
                width=restoring.Width;
                height=restoring.Height;
            }
            base.SetBoundsCore(x,y,width,height,specified);
        }
        protected override void WndProc(ref Message m)
        {
            if (m.Msg==0x31E && ready) // WM_DWMCOMPOSITIONCHANGED
            {
                base.WndProc(ref m);
                nativeFrame=Ink.Frame(this);
                Invalidate();
                return;
            }
            if (m.Msg == 0x83) // WM_NCCALCSIZE: no duplicate system title row
            {
                if (m.LParam != IntPtr.Zero && Win.IsZoomed(m.HWnd))
                {
                    var rc = (Win.Rect)Marshal.PtrToStructure(m.LParam, typeof(Win.Rect));
                    var work = Screen.FromRectangle(Rectangle.FromLTRB(rc.Left,rc.Top,rc.Right,rc.Bottom)).WorkingArea;
                    rc.Left = Math.Max(rc.Left,work.Left); rc.Top = Math.Max(rc.Top,work.Top);
                    rc.Right = Math.Min(rc.Right,work.Right); rc.Bottom = Math.Min(rc.Bottom,work.Bottom);
                    Marshal.StructureToPtr(rc,m.LParam,false);
                }
                m.Result = IntPtr.Zero;
                return;
            }
            if (ready && m.Msg == 0x84) // WM_NCHITTEST
            {
                long xy = m.LParam.ToInt64();
                m.Result = (IntPtr)ChromeHit(PointToClient(new Point((short)xy,(short)(xy>>16))));
                return;
            }
            if (m.Msg == 0x85) { m.Result = IntPtr.Zero; return; }
            if (m.Msg == 0x86) m.LParam = new IntPtr(-1);
            if (m.Msg == 0x317) m.LParam = (IntPtr)(m.LParam.ToInt64() & ~2L); // no non-client printing
            if (m.Msg == 0xAE || m.Msg == 0xAF) { m.Result = IntPtr.Zero; return; }
            if (ready && m.Msg==0x47 && WindowState!=FormWindowState.Normal &&
                !Win.IsZoomed(m.HWnd) && restoring.IsEmpty) // WM_WINDOWPOSCHANGED
            {
                restoring=RestoreBounds.Size;
                try { base.WndProc(ref m); }
                finally { restoring=Size.Empty; }
                return;
            }
            base.WndProc(ref m);
        }

        void DrawOutline(Graphics g)
        {
            // No hand-drawn arc and no region: they used to cut different radii
            // into the same pixels. Only use a plain hairline on older systems.
            if (nativeFrame || WindowState != FormWindowState.Normal) return;
            var old=g.SmoothingMode;
            g.SmoothingMode=SmoothingMode.None;
            using (var pen = new Pen(Ink.Edge,1))
                g.DrawRectangle(pen,0,0,ClientSize.Width-1,ClientSize.Height-1);
            g.SmoothingMode=old;
        }

        void WindowButtons(Graphics g, int w)
        {
            bool max = WindowState == FormWindowState.Maximized;
            for (int i = 0; i < 3; i++)
            {
                int index = i, x = w - 138 + i*46;
                bool over = R(x,0,46,55).Contains(mx,my);
                if (over) Box(g,x,0,46,55,i==2 ? Ink.Hex("C42B1C") : Ink.Hover,0);
                int cx = x+23, cy = 28;
                var smooth = g.SmoothingMode;
                g.SmoothingMode = i==2 ? SmoothingMode.AntiAlias : SmoothingMode.None;
                using (var pen = new Pen(over && i==2 ? Color.White : Ink.Text, Math.Max(1f,scale)))
                {
                    if (i==0) g.DrawLine(pen,P(cx-5),P(cy),P(cx+5),P(cy));
                    else if (i==1 && !max) g.DrawRectangle(pen,R(cx-5,cy-5,10,10));
                    else if (i==1)
                    {
                        g.DrawLines(pen,new[]{new Point(P(cx-3),P(cy-3)),new Point(P(cx-3),P(cy-6)),new Point(P(cx+6),P(cy-6)),new Point(P(cx+6),P(cy+3)),new Point(P(cx+3),P(cy+3))});
                        g.DrawRectangle(pen,R(cx-6,cy-3,9,9));
                    }
                    else
                    {
                        g.DrawLine(pen,P(cx-5),P(cy-5),P(cx+5),P(cy+5));
                        g.DrawLine(pen,P(cx+5),P(cy-5),P(cx-5),P(cy+5));
                    }
                }
                g.SmoothingMode = smooth;
                HitArea(x,0,46,55,()=>{
                    if (index==0) WindowState=FormWindowState.Minimized;
                    else if (index==1) WindowState=WindowState==FormWindowState.Maximized ? FormWindowState.Normal : FormWindowState.Maximized;
                    else Close();
                }, i==0 ? "最小化" : i==1 ? (max ? "向下还原" : "最大化") : "关闭面板，GameNap 继续在托盘运行");
            }
        }
    }
}
