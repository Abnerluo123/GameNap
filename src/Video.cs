using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;

namespace GameNap
{
    internal static class Video
    {
        [DllImport("pdh.dll", CharSet = CharSet.Unicode)]
        static extern uint PdhOpenQuery(string src, UIntPtr n, out IntPtr query);
        [DllImport("pdh.dll", CharSet = CharSet.Unicode)]
        static extern uint PdhAddEnglishCounter(IntPtr q, string path, UIntPtr n, out IntPtr c);
        [DllImport("pdh.dll")]
        static extern uint PdhCollectQueryData(IntPtr q);
        [DllImport("pdh.dll", CharSet = CharSet.Unicode)]
        static extern uint PdhGetFormattedCounterArray(IntPtr c, uint format, ref uint bytes, ref uint count, IntPtr items);
        [DllImport("pdh.dll")]
        static extern uint PdhCloseQuery(IntPtr q);
        // x64 PDH_FMT_COUNTERVALUE_ITEM_W: name pointer + status + alignment + int64.
        static void Read(IntPtr c, Dictionary<int, long[]> data, int index)
        {
            uint bytes = 0, count = 0;
            PdhGetFormattedCounterArray(c, 0x400, ref bytes, ref count, IntPtr.Zero);
            if (bytes == 0 || bytes > 4194304)
                return;
            IntPtr b = Marshal.AllocHGlobal((int)bytes);
            try
            {
                if (PdhGetFormattedCounterArray(c, 0x400, ref bytes, ref count, b) != 0 || count > bytes / 24)
                    return;
                for (int i = 0; i < count; i++)
                {
                    int offset = i * 24;
                    if ((uint)Marshal.ReadInt32(b, offset + 8) > 1)
                        continue;
                    string name = Marshal.PtrToStringUni(Marshal.ReadIntPtr(b, offset));
                    if (name == null || !name.StartsWith("pid_"))
                        continue;
                    int end = name.IndexOf('_', 4), pid;
                    if (end < 5 || !Int32.TryParse(name.Substring(4, end - 4), out pid))
                        continue;
                    if (!data.ContainsKey(pid))
                        data.Add(pid, new long[] { -1, -1 });
                    data[pid][index] = Math.Max(0L, data[pid][index]) + Marshal.ReadInt64(b, offset + 16);
                }
            }
            finally
            {
                Marshal.FreeHGlobal(b);
            }
        }

        public static Dictionary<int, long[]> Snapshot()
        {
            var data = new Dictionary<int, long[]>();
            IntPtr q = IntPtr.Zero, d, s;
            try
            {
                if (PdhOpenQuery(null, UIntPtr.Zero, out q) != 0)
                    return data;
                if (PdhAddEnglishCounter(q, @"\GPU Process Memory(*)\Dedicated Usage", UIntPtr.Zero, out d) != 0 || PdhAddEnglishCounter(q, @"\GPU Process Memory(*)\Shared Usage", UIntPtr.Zero, out s) != 0)
                    return data;
                if (PdhCollectQueryData(q) == 0)
                {
                    Read(d, data, 0);
                    Read(s, data, 1);
                }
            }
            catch
            {
            }
            finally
            {
                if (q != IntPtr.Zero)
                    PdhCloseQuery(q);
            }

            return data;
        }
    }
}
