// Regression harness for the CleanOutputHost video-delay queue.
// Drives the real compiled FLUXFORM.exe types through reflection so the test
// exercises shipping behavior, not a copy:
//
//   A. pooled storage detaches at enqueue time (the shared frame pool is not
//      held hostage for the whole delay);
//   B. a delay beyond the 300 ms freshness budget still presents (the capture
//      deadline is extended by the deliberate lag instead of expiring on
//      arrival);
//   C. ClearImmediate retires every queued frame (a privacy barrier cannot be
//      reopened by frames captured before it);
//   D. an unbounded (persistent) deadline stays unbounded through the queue.
//
// Usage: clean_output_delay_harness.exe <path-to-FLUXFORM.exe>
// Exit code 0 when every check passes.
using System;
using System.Diagnostics;
using System.Reflection;
using System.Threading;

internal static class CleanOutputDelayHarness
{
    private static int failures;

    private static void Check(bool ok, string name, string detail)
    {
        Console.WriteLine((ok ? "PASS " : "FAIL ") + name + (detail.Length == 0 ? "" : " - " + detail));
        if (!ok) failures++;
    }

    private static object NewFrame(Type frameType, byte[] bgr, int width, int height,
        long deadlineQpc, long sequence, Action release)
    {
        object frame = Activator.CreateInstance(frameType);
        frameType.GetField("Bgr").SetValue(frame, bgr);
        frameType.GetField("Width").SetValue(frame, width);
        frameType.GetField("Height").SetValue(frame, height);
        frameType.GetField("Stride").SetValue(frame, width * 3);
        frameType.GetField("Sequence").SetValue(frame, sequence);
        frameType.GetField("Generation").SetValue(frame, 1);
        frameType.GetField("DeadlineQpc").SetValue(frame, deadlineQpc);
        frameType.GetField("CaptureQpc").SetValue(frame, Stopwatch.GetTimestamp());
        frameType.GetField("Release").SetValue(frame, release);
        return frame;
    }

    private static bool BoolProp(object host, Type hostType, string name)
    {
        return (bool)hostType.GetProperty(name).GetValue(host, null);
    }

    private static long Ticks(double ms)
    {
        return (long)(ms * Stopwatch.Frequency / 1000.0);
    }

    private static int Main(string[] args)
    {
        if (args.Length != 1)
        {
            Console.WriteLine("usage: clean_output_delay_harness.exe <FLUXFORM.exe>");
            return 2;
        }
        var asm = Assembly.LoadFrom(args[0]);
        var hostType = asm.GetType("Fluxform.CleanOutputHost");
        var frameType = asm.GetType("Fluxform.OutputFrame");
        if (hostType == null || frameType == null)
        {
            Console.WriteLine("FAIL type discovery - CleanOutputHost/OutputFrame not found");
            return 2;
        }
        var delayProp = hostType.GetProperty("VideoDelayMs", BindingFlags.Static | BindingFlags.Public);
        var present = hostType.GetMethod("PresentFrame");
        var clear = hostType.GetMethod("ClearImmediate", Type.EmptyTypes);
        var show = hostType.GetMethod("Show");

        const int W = 64, H = 48;
        byte[] noise = new byte[W * H * 3];
        new Random(42).NextBytes(noise);

        object host = Activator.CreateInstance(hostType);
        try
        {
            show.Invoke(host, null);
            var deadline = DateTime.UtcNow.AddSeconds(4);
            while (!BoolProp(host, hostType, "IsOpen") && DateTime.UtcNow < deadline) Thread.Sleep(25);
            Check(BoolProp(host, hostType, "IsOpen"), "window opens", "");

            // A+B — delay 500 ms: pool reference released at enqueue, frame
            // presents after the delay and survives well past capture+300 ms.
            delayProp.SetValue(null, 500, null);
            int releaseCount = 0;
            long startQpc = Stopwatch.GetTimestamp();
            object frame = NewFrame(frameType, (byte[])noise.Clone(), W, H,
                startQpc + Ticks(300), 1, () => Interlocked.Increment(ref releaseCount));
            present.Invoke(host, new object[] { frame });
            Thread.Sleep(120);
            Check(releaseCount == 1, "pooled storage detaches at enqueue",
                "release count after 120 ms queued: " + releaseCount);
            Check(!BoolProp(host, hostType, "HasFrame"), "frame waits in the delay queue",
                "presented early");
            bool presented = false;
            var until = DateTime.UtcNow.AddMilliseconds(700);
            while (DateTime.UtcNow < until)
            {
                if (BoolProp(host, hostType, "HasFrame")) { presented = true; break; }
                Thread.Sleep(10);
            }
            Check(presented, "delayed frame presents after the configured lag", "");
            if (presented)
            {
                // Capture+300 ms expired before presentation; the frame must
                // still be alive 200 ms later because the deadline moved with
                // the deliberate delay.
                Thread.Sleep(200);
                Check(BoolProp(host, hostType, "HasFrame"),
                    "delayed frame survives beyond capture+300 ms freshness budget", "");
            }
            clear.Invoke(host, null);
            Thread.Sleep(60);

            // C — privacy drain: queued frames never present after a clear.
            delayProp.SetValue(null, 900, null);
            long now = Stopwatch.GetTimestamp();
            for (int i = 0; i < 3; i++)
                present.Invoke(host, new object[] {
                    NewFrame(frameType, (byte[])noise.Clone(), W, H, now + Ticks(300), 10 + i, null) });
            clear.Invoke(host, null);
            bool reopened = false;
            var watch = DateTime.UtcNow.AddMilliseconds(1400);
            while (DateTime.UtcNow < watch)
            {
                if (BoolProp(host, hostType, "HasFrame")) { reopened = true; break; }
                Thread.Sleep(10);
            }
            Check(!reopened, "ClearImmediate retires every queued pre-clear frame", "");

            // D — persistent (unbounded) deadline survives the delay queue.
            delayProp.SetValue(null, 400, null);
            present.Invoke(host, new object[] {
                NewFrame(frameType, (byte[])noise.Clone(), W, H, long.MaxValue, 99, null) });
            bool persistentPresented = false;
            var wait = DateTime.UtcNow.AddMilliseconds(900);
            while (DateTime.UtcNow < wait)
            {
                if (BoolProp(host, hostType, "HasFrame")) { persistentPresented = true; break; }
                Thread.Sleep(10);
            }
            Check(persistentPresented, "unbounded deadline frame presents through the queue", "");
            if (persistentPresented)
            {
                Thread.Sleep(250);
                Check(BoolProp(host, hostType, "HasFrame"), "unbounded deadline does not overflow into expiry", "");
            }
            clear.Invoke(host, null);

            // F — byte budget: oversized queues degrade to drops, not exhaustion.
            // 50 frames x 4K BGR (24.9 MB) = 1.24 GB > the 1 GiB budget, so the
            // oldest frames must be retired while the newest survive.
            delayProp.SetValue(null, 1500, null);
            var big = new byte[3840 * 2160 * 3];
            big[0] = 1;
            long stamp = Stopwatch.GetTimestamp();
            for (int i = 0; i < 50; i++)
                present.Invoke(host, new object[] {
                    NewFrame(frameType, big, 3840, 2160, stamp + Ticks(300), 300 + i, () => { }) });
            var queueField = hostType.GetField("delayQueuedBytes", BindingFlags.Instance | BindingFlags.NonPublic);
            long queued = queueField == null ? -1 : (long)queueField.GetValue(host);
            Check(queued > 0 && queued <= (1L << 30), "delay queue byte budget enforced",
                queued + " bytes queued of " + (50L * big.Length) + " offered");
            clear.Invoke(host, null);
            Thread.Sleep(40);
            long afterClear = queueField == null ? -1 : (long)queueField.GetValue(host);
            Check(afterClear == 0, "byte accounting resets on clear", afterClear + " bytes left");
            big = null;

            // E — zero-delay regression: presentation stays immediate.
            delayProp.SetValue(null, 0, null);
            present.Invoke(host, new object[] {
                NewFrame(frameType, (byte[])noise.Clone(), W, H,
                    Stopwatch.GetTimestamp() + Ticks(300), 200, null) });
            bool immediate = false;
            var soon = DateTime.UtcNow.AddMilliseconds(300);
            while (DateTime.UtcNow < soon)
            {
                if (BoolProp(host, hostType, "HasFrame")) { immediate = true; break; }
                Thread.Sleep(5);
            }
            Check(immediate, "zero delay presents immediately", "");
            clear.Invoke(host, null);
            delayProp.SetValue(null, 0, null);
        }
        finally
        {
            hostType.GetMethod("Dispose").Invoke(host, null);
        }
        Console.WriteLine(failures == 0 ? "RESULT passed" : "RESULT failed (" + failures + ")");
        return failures == 0 ? 0 : 1;
    }
}
