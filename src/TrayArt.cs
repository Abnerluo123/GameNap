using System;
using System.Drawing;
using System.Drawing.Imaging;
using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;
using System.IO;
using System.Windows.Forms;

namespace GameNap
{
    // Render one native, alpha-aware HICON per visible tray entry. No icon files
    // are written. The dashboard and executable icon are always fully opaque.
    internal static class TrayArt
    {
        internal static readonly int[] Levels = { 100, 85, 70, 50 };

        [DllImport("user32.dll", SetLastError = true)]
        static extern IntPtr CreateIconFromResourceEx(byte[] data, uint length, bool icon, uint version, int width, int height, uint flags);

        internal static Bitmap Pixels(Icon source, int percent, int size)
        {
            using (var original = new Bitmap(size, size, PixelFormat.Format32bppArgb))
            using (var g = Graphics.FromImage(original))
            {
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                if (source == null)
                    Ink.TrayMark(g, size);
                else
                {
                    // Drawing an HICON directly into a transparent GDI surface
                    // can discard the alpha channel. Scale with GDI+ instead.
                    using (var image = source.ToBitmap())
                    {
                        g.CompositingMode = CompositingMode.SourceCopy;
                        g.PixelOffsetMode = PixelOffsetMode.Half;
                        g.DrawImage(image, new Rectangle(0, 0, size, size), 0, 0, image.Width, image.Height, GraphicsUnit.Pixel);
                    }
                }
                var result = new Bitmap(size, size, PixelFormat.Format32bppArgb);
                using (var dest = Graphics.FromImage(result))
                using (var attributes = new ImageAttributes())
                {
                    var matrix = new ColorMatrix { Matrix33 = Math.Max(50, Math.Min(percent, 100)) / 100f };
                    attributes.SetColorMatrix(matrix);
                    dest.DrawImage(original, new Rectangle(0, 0, size, size), 0, 0, size, size, GraphicsUnit.Pixel, attributes);
                }
                return result;
            }
        }

        internal static Icon Create(Icon source, int percent)
        {
            int size = Math.Max(16, Math.Min(64, Win.GetSystemMetrics(49)));
            using (var pixels = Pixels(source, percent, size))
            using (var ms = new MemoryStream())
            {
                pixels.Save(ms, ImageFormat.Png);
                byte[] bytes = ms.ToArray();
                var h = CreateIconFromResourceEx(bytes, (uint)bytes.Length, true, 0x30000, size, size, 0);
                if (h == IntPtr.Zero) throw new System.ComponentModel.Win32Exception();
                try { using (var borrowed = Icon.FromHandle(h)) return (Icon)borrowed.Clone(); }
                finally { Win.DestroyIcon(h); }
            }
        }
    }
}
