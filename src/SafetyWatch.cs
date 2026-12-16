using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Threading;

namespace GameNap
{
    // The observer covers controller death. This second path covers a blocked
    // UI with a still-live controller. It can only release our own holds. It
    // never reaches into the UI, sends synchronous messages or kills anything.
    internal sealed class SafetyWatch : IDisposable
    {
        readonly object gate=new object();
        readonly HashSet<Parked> tracked=new HashSet<Parked>();
        const int TimeoutMs=30000;
        Timer alarm;
        long lastBeat;
        bool disposed;
        [DllImport("kernel32.dll")]
        static extern bool QueryUnbiasedInterruptTime(out ulong ticks);
        static long Now()
        {
            // Exclude time the machine spent asleep or hibernating.
            ulong ticks;
            if(QueryUnbiasedInterruptTime(out ticks)) return (long)(ticks/10000);
            return (long)(System.Diagnostics.Stopwatch.GetTimestamp()*(1000.0/System.Diagnostics.Stopwatch.Frequency));
        }
        internal void Track(Parked item)
        {
            lock(gate)
            {
                if(disposed) throw new ObjectDisposedException("SafetyWatch");
                if(alarm==null) alarm=new Timer(Check,null,Timeout.Infinite,Timeout.Infinite);
                tracked.Add(item);
                lastBeat=Now();
                alarm.Change(TimeoutMs,Timeout.Infinite);
            }
        }
        internal void Forget(Parked item)
        {
            lock(gate)
            {
                if(!tracked.Remove(item) || tracked.Count!=0) return;
                if(alarm!=null) alarm.Dispose();
                alarm=null;
            }
        }
        internal void Beat()
        {
            lock(gate) if(tracked.Count!=0) lastBeat=Now();
        }
        Parked[] Snapshot()
        {
            var items=new Parked[tracked.Count];
            tracked.CopyTo(items);
            return items;
        }
        void Check(object unused)
        {
            Parked[] items;
            lock(gate)
            {
                if(alarm==null || disposed || tracked.Count==0) return;
                long remaining=TimeoutMs-(Now()-lastBeat);
                if(remaining>0)
                {
                    alarm.Change((int)Math.Min(TimeoutMs,remaining),Timeout.Infinite);
                    return;
                }
                items=Snapshot();
            }
            Release(items);
        }
        static void Release(Parked[] items)
        {
            // Release every state handle before any optional window work.
            foreach(var item in items)
                try { item.ReleaseForSafety(); } catch(Exception) { }
            foreach(var item in items)
                try { item.RevealForSafety(); } catch(Exception) { }
        }
        internal void ReleaseNow()
        {
            Parked[] items;
            lock(gate) items=Snapshot();
            Release(items);
        }
        public void Dispose()
        {
            Parked[] items;
            lock(gate)
            {
                if(disposed) return;
                disposed=true;
                if(alarm!=null) alarm.Dispose();
                alarm=null;
                items=Snapshot();
                tracked.Clear();
            }
            Release(items);
        }
    }
}
