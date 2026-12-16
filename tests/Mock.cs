using System;
using System.Diagnostics;
using System.IO;
using System.Windows.Forms;
using System.Drawing;

class Mock : Form
{
    string dir;
    Timer tick = new Timer();
    int i;
    byte[] buffer;
    public Mock(string[] a)
    {
        dir = a[0];
        Text = "GameNap · 假游戏";
        StartPosition = FormStartPosition.Manual;
        Location = new Point(64, 60);
        Size = new Size(540, 300);
        buffer = new byte[24 * 1024 * 1024];
        for (int j = 0; j < buffer.Length; j += 4096)
            buffer[j] = 12;
        tick.Interval = 40;
        tick.Tick += delegate
        {
            try
            {
                using (var f = new FileStream(dir, FileMode.OpenOrCreate, FileAccess.Write, FileShare.ReadWrite))
                {
                    byte[] b = System.Text.Encoding.ASCII.GetBytes((++i).ToString("D6"));
                    f.Write(b, 0, b.Length);
                }
            }
            catch
            {
            }

            if (i > 2000)
                Close();
        };
        tick.Start();
        Shown += delegate
        {
            File.WriteAllText(dir + ".window", Handle.ToInt64().ToString());
            if (a.Length > 1)
                new Form
                {
                    Text = "secondary"
                }.Show();
        };
    }

    [STAThread]
    static void Main(string[] a)
    {
        if (a.Length == 0)
            return;
        Application.Run(new Mock(a));
    }
}
