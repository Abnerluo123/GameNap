using System;
using System.Diagnostics;
using System.Drawing;
using System.Windows.Forms;
using System.Reflection;

[assembly: AssemblyProduct("NapLab")]
[assembly: AssemblyTitle("NapLab")]
namespace NapLab
{
    // Deliberately not a game: the user can add this as an ordinary application.
    // A UI timer counts actual callbacks, not time derived from the system clock.
    internal sealed class Counter : Form
    {
        readonly Timer timer = new Timer
        {
            Interval = 100
        };
        readonly Label value = new Label(), amount = new Label();
        readonly Stopwatch wall = Stopwatch.StartNew();
        int ticks;
        long previous, largest;
        Label Add(string text, int x, int y, int w, int h, int size, bool bold, Color color)
        {
            var label = new Label();
            Place(label, text, x, y, w, h, size, bold, color);
            return label;
        }

        void Place(Label label, string text, int x, int y, int w, int h, int size, bool bold, Color color)
        {
            label.Text = text;
            label.Font = new Font("Microsoft YaHei UI", size, bold ? FontStyle.Bold : FontStyle.Regular, GraphicsUnit.Pixel);
            label.ForeColor = color;
            label.TextAlign = ContentAlignment.MiddleCenter;
            label.Bounds = new Rectangle(x, y, w, h);
            Controls.Add(label);
        }

        Counter()
        {
            Text = "NapLab";
            StartPosition = FormStartPosition.CenterScreen;
            MaximizeBox = false;
            AutoScaleMode = AutoScaleMode.None;
            FormBorderStyle = FormBorderStyle.FixedSingle;
            ClientSize = new Size(524, 328);
            BackColor = Color.FromArgb(250, 250, 250);
            var dark = Color.FromArgb(18, 18, 18);
            var gray = Color.FromArgb(85, 103, 125);
            var teal = Color.FromArgb(34, 67, 154);
            Add("休眠测试计数器", 10, 25, 504, 30, 15, true, dark);
            Place(value, "000000", 10, 52, 504, 81, 53, true, teal);
            Place(amount, "最长计数间隔    —", 10, 137, 504, 30, 15, false, dark);
            Add("将 NapLab.exe 添加到 GameNap，左键单击 GameNap 托盘图标。\n等待几秒后，单击 NapLab 的托盘图标恢复。", 24, 184, 476, 62, 15, false, gray);
            Add("休眠时计数会暂停。恢复后，请查看最长计数间隔。", 24, 258, 476, 35, 13, false, teal);
            float scale;
            using (var g = CreateGraphics())
                scale = Math.Min(g.DpiX / 96f, Math.Min(Screen.PrimaryScreen.WorkingArea.Width / 580f, Screen.PrimaryScreen.WorkingArea.Height / 410f));
            if (scale != 1)
            {
                foreach (Control c in Controls)
                {
                    c.Font = new Font(c.Font.FontFamily, c.Font.Size * scale, c.Font.Style, GraphicsUnit.Pixel);
                    c.Scale(new SizeF(scale, scale));
                }

                ClientSize = new Size((int)(524 * scale), (int)(328 * scale));
            }

            timer.Tick += delegate
            {
                long now = wall.ElapsedMilliseconds;
                if (previous > 0)
                    largest = Math.Max(largest, now - previous);
                previous = now;
                value.Text = (++ticks).ToString("000000");
                if (largest > 0)
                    amount.Text = "最长计数间隔    " + (largest / 1000d).ToString("0.00") + " 秒";
            };
            timer.Start();
        }

        protected override void Dispose(bool releasing)
        {
            if (releasing)
                timer.Dispose();
            base.Dispose(releasing);
        }

        [STAThread]
        static void Main()
        {
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            Application.Run(new Counter());
        }
    }
}
