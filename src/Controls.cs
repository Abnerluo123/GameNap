using System;
using System.Drawing;
using System.Windows.Forms;

namespace GameNap
{
    // Keep the native editing, accessibility and drop-down logic. Only the
    // watermark and combo rendering need help on a dark Windows Forms surface.
    internal sealed class SearchField : TextBox
    {
        public string Hint = "搜索应用";
        protected override void WndProc(ref Message m)
        {
            base.WndProc(ref m);
            bool print = m.Msg == 0x318 || m.Msg == 0x317;
            if (!(m.Msg == 15 || print) || TextLength != 0) return;
            using (var g = print && m.WParam != IntPtr.Zero ? Graphics.FromHdc(m.WParam) : CreateGraphics())
                TextRenderer.DrawText(g, Hint, Font, ClientRectangle, Ink.Soft, TextFormatFlags.SingleLine | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding);
        }
    }

}
