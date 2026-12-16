using System;
using System.IO;
using System.Text;

namespace GameNap
{
    // If an external tool closes the whole process tree, the kernel releases the
    // suspend, but the observer may die before it can re-show the hidden window.
    // Keep one small local recovery ticket per affected process. No memory dumps.
    internal static class Rescue
    {
        static string Ticket(Target t)
        {
            return Path.Combine(Settings.Dir, "window-" + t.Pid + "-" + t.Started + ".resume");
        }

        public static void Prepare(Target t)
        {
            Directory.CreateDirectory(Settings.Dir);
            File.WriteAllLines(Ticket(t), new[] { t.Path, t.Pid.ToString(), t.Started.ToString(), t.H.ToInt64().ToString(), Win.IsZoomed(t.H) ? "1" : "0" }, new UTF8Encoding(false));
        }

        public static void Clear(Target t)
        {
            try
            {
                File.Delete(Ticket(t));
            }
            catch (IOException)
            {
            }
            catch (UnauthorizedAccessException)
            {
            }
        }

        public static void ClearIfSafe(Target t)
        {
            // A queued asynchronous show request is not evidence that the
            // window came back. Retain the ticket on an uncertain outcome.
            if(Win.Pid(t.H)!=t.Pid || Win.IsWindowVisible(t.H)) Clear(t);
        }
        public static int Restore(Settings options)
        {
            if (!Directory.Exists(Settings.Dir))
                return 0;
            int count = 0;
            foreach (string file in Directory.GetFiles(Settings.Dir, "window-*.resume"))
            {
                try
                {
                    if (new FileInfo(file).Length > 16384)
                        continue;
                    string[] lines = File.ReadAllLines(file);
                    if (lines.Length != 5)
                        continue;
                    var t = new Target
                    {
                        Path = lines[0],
                        Pid = Int32.Parse(lines[1]),
                        Started = Int64.Parse(lines[2]),
                        H = new IntPtr(Int64.Parse(lines[3]))
                    };
                    if (!String.Equals(Ticket(t), file, StringComparison.OrdinalIgnoreCase))
                        continue;
                    if (Win.Pid(t.H)!=t.Pid || Win.IsWindowVisible(t.H)) { Clear(t); continue; }
                    var current = Target.Read(t.H);
                    if(current==null) continue; // permission failure may be temporary
                    if (current.Same(t) && String.Equals(current.Path, t.Path, StringComparison.OrdinalIgnoreCase) && options.Find(t.Path) != null && !Win.IsWindowVisible(t.H))
                    {
                        Win.Reveal(t.H, t.Pid, lines[4] == "1", false);
                        for(int n=0;n<20 && Win.Pid(t.H)==t.Pid && !Win.IsWindowVisible(t.H);n++) System.Threading.Thread.Sleep(10);
                        if(!Win.IsWindowVisible(t.H)) continue;
                        count++;
                    }

                    Clear(t);
                }
                catch (IOException)
                {
                }
                catch (UnauthorizedAccessException)
                {
                }
                catch (FormatException)
                {
                }
                catch (OverflowException)
                {
                }
            }

            return count;
        }
    }
}
