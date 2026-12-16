using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;
using System.Windows.Forms;
using Microsoft.Win32;

namespace GameNap
{
    internal static partial class Ink
    {
        // Windows can use independent light/dark modes for apps and the taskbar.
        public static bool Night, TrayLight;
        public static Color Bg, Paper, Text, Muted, Soft, Line, Accent, Action, Tint, Quiet, Hover, ActionHover, Off;
        public static readonly Color White = Color.White, Dark = Hex("171719");
        static Ink() { ReadSystem(); }
        internal static bool ReadSystem()
        {
            bool night = false, light = false;
            try
            {
                using (var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize"))
                {
                    if (key != null)
                    {
                        night = Convert.ToInt32(key.GetValue("AppsUseLightTheme", 1)) == 0;
                        light = Convert.ToInt32(key.GetValue("SystemUsesLightTheme", 0)) != 0;
                    }
                }
            }
            catch { }
            if (SystemInformation.HighContrast)
            {
                night = SystemColors.Window.GetBrightness() < 0.5f;
                light = !night;
            }
            return Set(night, light);
        }

        internal static bool Set(bool night, bool light)
        {
            if (!Paper.IsEmpty && Night == night && TrayLight == light) return false;
            Night = night;
            TrayLight = light;
            Bg = Hex(night ? "141416" : "F6F6F8");
            Paper = Hex(night ? "1D1D20" : "FFFFFF");
            Text = Hex(night ? "F2F2F5" : "19191D");
            Muted = Hex(night ? "B0B1BB" : "5C5E6B");
            Soft = Hex(night ? "8F919D" : "737582");
            Line = Hex(night ? "323236" : "E3E3E8");
            Accent = Hex(night ? "9BB6FF" : "2546A2");
            Action = Hex(night ? "375DC3" : "2546A2");
            ActionHover = Hex(night ? "466CD4" : "1B3688");
            Tint = Hex(night ? "233153" : "EAF0FF");
            Quiet = Hex(night ? "2D2E33" : "EEEEF1");
            Hover = Hex(night ? "3A3B42" : "E2E2E7");
            Off = Hex(night ? "54555E" : "BFC0C8");
            return true;
        }

        [DllImport("dwmapi.dll")]
        static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int value, int size);
        internal static Color Edge { get { return Hex(Night ? "575960" : "B1B5C0"); } }
        internal static bool Frame(Form window)
        {
            if (!window.IsHandleCreated) return false;
            int enabled = Night ? 1 : 0, corners = 2, edge=ColorTranslator.ToWin32(Edge);
            DwmSetWindowAttribute(window.Handle, 20, ref enabled, 4);
            // A window region disables compositor rounding. Leave the complete
            // silhouette (including its single physical-pixel border) to DWM.
            int shape=DwmSetWindowAttribute(window.Handle,33,ref corners,4);
            int outline=DwmSetWindowAttribute(window.Handle,34,ref edge,4);
            return shape>=0 && outline>=0;
        }

        // Tray artwork has no tile, matte or outline. Its stroke is the only
        // non-transparent part. The standalone .ico uses a separate black tile.
        internal static void TrayMark(Graphics g, int w)
        {
            var save = g.Save();
            g.ScaleTransform(w / 100f, w / 100f);
            Color main = TrayLight ? Hex("171821") : White;
            Color small = TrayLight ? Hex("2546A2") : Hex("B4CAFF");
            if (w < 24)
            {
                Z(g, main, 12, 41, 47, 13);
                Z(g, small, 65, 10, 24, 10);
            }
            else
            {
                Z(g, main, 10, 48, 43, 11.5f);
                Z(g, main, 40, 15, 23, 8);
                Z(g, small, 76, 8, 15, 6.5f);
            }
            g.Restore(save);
        }
    }

    internal sealed partial class Manager
    {
        bool themeQueued;
        void RefreshTheme()
        {
            if (disposed || themeQueued) return;
            themeQueued = true;
            Post(() => {
                themeQueued = false;
                if (Ink.ReadSystem()) RepaintTheme();
            });
        }
        internal void RepaintTheme()
        {
            if (UI != null && !UI.IsDisposed) UI.ApplyTheme();
            SyncTrayArt();
        }
    }

}
