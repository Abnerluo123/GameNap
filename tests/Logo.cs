using System;
using System.IO;
using System.Drawing;
using System.Drawing.Imaging;
using System.Drawing.Drawing2D;
using System.Collections.Generic;

namespace GameNap
{
    class Logo
    {
        static void Main()
        {
            var sizes = new[]
            {
                16,
                20,
                24,
                32,
                40,
                48,
                64,
                128,
                256
            };
            var data = new List<byte[]>();
            foreach (int s in sizes)
            {
                using (var b = new Bitmap(s, s))
                using (var g = Graphics.FromImage(b))
                using (var ms = new MemoryStream())
                {
                    g.SmoothingMode = SmoothingMode.AntiAlias;
                    Ink.Mark(g, 0, 0, s);
                    b.Save(ms, ImageFormat.Png);
                    data.Add(ms.ToArray());
                }
            }

            using (var w = new BinaryWriter(File.Create("src/GameNap.ico")))
            {
                w.Write((short)0);
                w.Write((short)1);
                w.Write((short)data.Count);
                int offset = 6 + 16 * data.Count;
                for (int i = 0; i < data.Count; i++)
                {
                    w.Write((byte)sizes[i]);
                    w.Write((byte)sizes[i]);
                    w.Write((short)0);
                    w.Write((short)1);
                    w.Write((short)32);
                    w.Write(data[i].Length);
                    w.Write(offset);
                    offset += data[i].Length;
                }

                foreach (var chunk in data)
                    w.Write(chunk);
            }
        }
    }
}
