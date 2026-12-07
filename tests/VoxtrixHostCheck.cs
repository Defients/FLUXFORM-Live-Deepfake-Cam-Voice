using System;
using System.IO;
using System.Threading;
using Fluxform;

// Standalone validation of the production VoxtrixHost client against the real
// voxtrix-host process: handshake, configure, synthetic realtime start, neural
// readiness, live retune, telemetry, clean shutdown.
internal static class VoxtrixHostCheck
{
    private static int passed = 0, total = 0;
    private static void Check(string name, bool ok, string detail)
    {
        total++;
        if (ok) passed++;
        Console.WriteLine((ok ? "PASS " : "FAIL ") + name + (detail.Length != 0 ? " - " + detail : ""));
    }

    private static int Main(string[] args)
    {
        // Repository root: first argument, else FLUXFORM_ROOT, else this file's grandparent.
        string root = args.Length > 0 ? args[0]
            : Environment.GetEnvironmentVariable("FLUXFORM_ROOT");
        if (string.IsNullOrEmpty(root))
        {
            string here = AppDomain.CurrentDomain.BaseDirectory;
            var info = new DirectoryInfo(here);
            root = info.Parent != null && info.Parent.Parent != null
                ? info.Parent.Parent.FullName : here;
        }
        // Authorized user-supplied RVC checkpoint: second argument or VOXTRIX_TEST_MODEL.
        string model = args.Length > 1 ? args[1]
            : Environment.GetEnvironmentVariable("VOXTRIX_TEST_MODEL");
        if (string.IsNullOrEmpty(model) || !File.Exists(model))
        {
            Console.WriteLine("error: authorized voice model required (arg 2 or VOXTRIX_TEST_MODEL)");
            return 1;
        }
        VoxtrixHost host = new VoxtrixHost();
        VoxtrixHost.Telemetry latest = null;
        host.TelemetryReceived += delegate(VoxtrixHost.Telemetry t) { latest = t; };
        try
        {
            host.Start(root + "/voxtrix/native/target/debug/voxtrix-host.exe");
            Check("host process starts", host.IsRunning, "");

            host.Handshake();
            Check("protocol handshake", true, "");

            VoxtrixHost.VoiceParams voice = new VoxtrixHost.VoiceParams();
            voice.Pitch = -2.0;
            host.Configure(
                root + "/voxtrix/runtime-dev/Scripts/python.exe",
                root + "/voxtrix/worker/rvc_worker.py",
                root + "/voxtrix/worker/rvc_core",
                model.Replace('\\', '/'),
                null, voice, 130.0, 80.0, 2000.0, 1337);
            Check("configure accepted", true, "");

            host.StartAudio(true, null, null);
            Check("synthetic realtime start accepted", true, "");

            // poll telemetry until neural ready (model load ~10 s)
            bool ready = false;
            DateTime deadline = DateTime.UtcNow.AddSeconds(120);
            while (DateTime.UtcNow < deadline && !ready)
            {
                host.RequestTelemetry();
                Thread.Sleep(1500);
                if (latest != null && latest.NeuralState == "ready") ready = true;
            }
            Check("neural worker ready through C# telemetry", ready,
                latest == null ? "no telemetry" : latest.NeuralState);

            Thread.Sleep(4000);
            host.RequestTelemetry();
            Thread.Sleep(800);
            long blocksBefore = latest == null ? 0 : latest.NeuralBlocks;
            Check("conversion blocks accumulating", blocksBefore >= 5, "blocks=" + blocksBefore);
            Check("inference within realtime budget", latest != null && latest.NeuralInferMs < 60.0,
                latest == null ? "none" : latest.NeuralInferMs + " ms");
            Check("fail-closed contract visible", latest != null && latest.FailClosed, "");

            voice.Pitch = 5.0;
            host.SetVoice(voice);
            Check("live voice retune accepted", true, "");
            Thread.Sleep(1500);
            host.RequestTelemetry();
            Thread.Sleep(800);
            long blocksAfter = latest == null ? 0 : latest.NeuralBlocks;
            Check("conversion survives live retune", blocksAfter > blocksBefore,
                "before=" + blocksBefore + " after=" + blocksAfter);

            host.StopAudio();
            Check("stop accepted", true, "");
        }
        catch (Exception ex)
        {
            Check("no unexpected exception", false, ex.GetType().Name + ": " + ex.Message);
        }
        finally
        {
            host.Dispose();
        }
        Check("host disposed cleanly", !host.IsRunning, "");
        Console.WriteLine();
        Console.WriteLine(passed + "/" + total + " C# client checks passed");
        return passed == total ? 0 : 1;
    }
}
