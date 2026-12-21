using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Imaging;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using System.Windows.Forms;

namespace Fluxform
{
    // PRISMATIX IV evidence harnesses.
    //
    // --studio-tour <python> <dot-source> <rc3> <replay-worker> <face> <camera-target> <out-dir>
    //   Drives one complete Studio session through the normal controls using
    //   the replay worker (real SimSwap/GPEN inference on procedural fixture
    //   input; no physical camera is opened): camera selection → face source →
    //   start → verified preview → edit look → clean output → identity switch
    //   accepted/rejected → face loss → reconnecting → recovery → explicit stop
    //   with output open → camera loss → anatomy/live transitions.  Every
    //   screenshot is the real window rendered with PrintWindow.
    //
    // --visual-audit <out-dir> <WxH>
    //   Offline compositions (no engine) for every destination and editor.
    internal sealed partial class Portal
    {
        [DllImport("user32.dll")]
        private static extern bool PrintWindow(IntPtr hwnd, IntPtr hdc, uint flags);
        [DllImport("user32.dll")]
        private static extern bool GetWindowRect(IntPtr hwnd, out NativeRect rect);

        private string tourDir;
        private readonly List<Dictionary<string, object>> tourLog = new List<Dictionary<string, object>>();
        private readonly List<string> tourCases = new List<string>();
        private Stopwatch tourClock;

        internal static void CaptureHandle(IntPtr hwnd, string path)
        {
            NativeRect rect;
            if (hwnd == IntPtr.Zero || !GetWindowRect(hwnd, out rect)) return;
            int w = Math.Max(1, rect.Right - rect.Left), h = Math.Max(1, rect.Bottom - rect.Top);
            using (var bitmap = new Bitmap(w, h, PixelFormat.Format32bppArgb))
            {
                using (var g = Graphics.FromImage(bitmap))
                {
                    IntPtr hdc = g.GetHdc();
                    try { PrintWindow(hwnd, hdc, 2); }
                    finally { g.ReleaseHdc(hdc); }
                }
                bitmap.Save(path, ImageFormat.Png);
            }
        }

        private async Task TourShot(string name, string note)
        {
            LayoutShell();
            Refresh();
            await Task.Delay(120);
            string file = Path.Combine(tourDir, name + ".png");
            CaptureHandle(Handle, file);
            var row = TourState(name);
            row["file"] = file;
            row["note"] = note;
            tourLog.Add(row);
        }

        private Dictionary<string, object> TourState(string step)
        {
            return new Dictionary<string, object> {
                { "step", step },
                { "t_ms", tourClock == null ? 0 : tourClock.ElapsedMilliseconds },
                { "destination", destination }, { "editor", editor }, { "page", page },
                { "chip", previewChip == null ? null : previewChip.Text },
                { "header_session", headerSession != null && headerSession.Visible ? headerSession.Text : null },
                { "standby_title", preview.StandbyTitle },
                { "engine", engine != null }, { "preview_frame", preview.Frame != null },
                { "preview_held", preview.IsHeldFrame }, { "preview_passthrough", preview.IsPassthroughFrame },
                { "output_open", output != null && output.IsOpen }, { "output_frame", output != null && output.HasFrame },
                { "identity", activeIdentity == null ? null : activeIdentity.Name },
                { "identity_pending", IdentityOperationInProgress() },
                { "status", status.Text }, { "caption", preview.Caption },
                { "client", ClientSize.Width + "x" + ClientSize.Height }, { "scale", Ui.Scale }, { "scale_simulated", Ui.ScaleSimulated }
            };
        }

        private void TourCase(string name) { tourCases.Add(name); }

        private static void TourAssert(bool condition, string message)
        {
            if (!condition) throw new InvalidOperationException("Tour assertion failed: " + message);
        }

        private void SelectCamera(CameraChoice choice)
        {
            camera = choice;
            lastCameraId = choice == null ? null : choice.Id;
            lastCameraBackend = choice == null ? null : choice.Backend;
            lastSessionFault = null;
            Remember();
            RefreshContextChips();
        }

        private static string WriteNoFaceFixture(string folder)
        {
            string path = Path.Combine(folder, "fixture-no-face.png");
            using (var image = new Bitmap(512, 512))
            {
                using (var g = Graphics.FromImage(image)) g.Clear(Color.FromArgb(108, 116, 122));
                image.Save(path, ImageFormat.Png);
            }
            return path;
        }

        private IdentityRecord TourIdentity(string name, string face, Dictionary<string, object> values, out string path)
        {
            var record = IdentityStore.Create(name, values, IdentityStore.PortableReference(root, face), selectedCosmetrixLook, null);
            path = IdentityStore.Save(root, record);
            return record;
        }

        private async Task StudioTour(string[] args)
        {
            tourDir = args[7];
            var result = new Dictionary<string, object>();
            tourClock = Stopwatch.StartNew();
            try
            {
                Directory.CreateDirectory(tourDir);
                python = args[1]; source = args[2]; rc3 = args[3]; replayWorker = args[4];
                string face = args[5];
                replayTarget = args[6];
                var area = Screen.FromControl(this).WorkingArea;
                Bounds = new Rectangle(area.Left + 40, area.Top + 40, Math.Min(Ui.S(1600), area.Width - 80), Math.Min(Ui.S(940), area.Height - 80));
                await Task.Delay(400);
                // Isolated tour data inside the portable development tree.
                string faces = IdentityStore.FaceLibraryFolder(root);
                Directory.CreateDirectory(faces);
                string libraryFace = Path.Combine(faces, Path.GetFileName(face));
                if (!File.Exists(libraryFace)) File.Copy(face, libraryFace);
                string noFace = WriteNoFaceFixture(faces);
                avatar = null;
                cameras.Clear();
                camera = null;
                Navigate("Studio");
                await TourShot("01-standby-no-camera", "First run: no camera selected");
                TourAssert(preview.StandbyTitle == "Choose a camera", "standby names the missing camera");
                TourCase("standby names missing camera with Find/Choose action");

                var replay = new CameraChoice { Id = "cam-" + new string('0', 24), Backend = "msmf", Name = "Replay fixture camera", Class = "virtual" };
                cameras.Add(replay);
                SelectCamera(replay);
                await TourShot("02-standby-no-face", "Camera chosen; face source missing");
                TourAssert(preview.StandbyTitle == "Choose a face source", "standby names the missing face source");
                TourCase("camera selection through the selector path; face prerequisite named");

                faceRow.PerformActivate();
                TourAssert(editor == EditFace, "Face source row opens Edit look › Face source");
                ChooseGalleryAvatar(libraryFace);
                await TourShot("03-edit-face-source", "Face chosen in Edit look › Face source");
                TourAssert(string.Equals(avatar, libraryFace, StringComparison.OrdinalIgnoreCase), "face applied from library");
                editBack.PerformClick();
                TourAssert(destination == DestStudio && editor == null, "back returns to Studio");
                await TourShot("04-standby-ready", "Returning-user state: setup visible, Start camera available");
                TourAssert(preview.StandbyTitle == "Ready" && sessionButton.Text == "Start camera" && sessionButton.Enabled, "ready state");
                TourCase("ready standby with Start camera");

                Environment.SetEnvironmentVariable("FLUXFORM_REPLAY_PLAN",
                    "{\"windows\":[[95,101]],\"blank_end\":112,\"disconnect_end\":121,\"duration\":400}");
                long startAt = tourClock.ElapsedMilliseconds;
                sessionButton.PerformClick();
                TourAssert(engine != null, "Start camera starts the engine");
                // The starting presentation must never claim transformation
                // before a verified frame exists.  How long the Starting state
                // is visible depends on machine speed (warm CUDA caches can
                // produce the first frame in well under a second), so observe
                // continuously instead of asserting at a fixed delay.
                bool startingObserved = false;
                bool prematureTransforming = false;
                var startupWatch = Stopwatch.StartNew();
                while (preview.Frame == null && startupWatch.ElapsedMilliseconds < 90000)
                {
                    if (previewChip.Text.StartsWith("Starting", StringComparison.Ordinal)) startingObserved = true;
                    if (previewChip.Text.StartsWith("Transforming", StringComparison.Ordinal)) prematureTransforming = true;
                    await Task.Delay(25);
                }
                if (startingObserved)
                    await TourShot("05-starting", "Delayed first frame: models loading, output black");
                TourAssert(!prematureTransforming, "chip never claims Transforming before the first verified frame");
                TourCase(startingObserved ? "delayed first frame presented as Starting (not Transforming)" :
                    "fast startup: no premature Transforming claim (Starting state too brief to sample)");
                await Until(() => preview.Frame != null, 90000, "first verified transformed frame");
                long firstFrame = tourClock.ElapsedMilliseconds - startAt;
                long cameraOpenedAt = tourClock.ElapsedMilliseconds;
                result["time_to_first_frame_ms"] = firstFrame;
                await Until(() => metrics != null && metricsUpdates >= 2, 15000, "telemetry");
                await TourShot("06-live-transforming", "Verified transformed preview");
                TourAssert(previewChip.Text.StartsWith("Transforming", StringComparison.Ordinal), "live chip reads Transforming");
                TourCase("verified transformed preview labelled Transforming");

                splitCompareButton.PerformClick();
                await Until(() => preview.SplitCompareEnabled && preview.HasSplitReference, 15000, "split reference frames");
                await Task.Delay(350);
                await TourShot("06b-split-comparison", "Split comparison: raw replay input left, transformed output right");
                TourAssert(previewMeta.Text.Contains("split raw/transformed"), "preview meta names split comparison");
                TourCase("split comparison control streams paired raw reference frames in the preview only");
                splitCompareButton.PerformClick();
                TourAssert(!preview.SplitCompareEnabled, "split comparison toggle disarms the preview split");

                if (compactLayout && !sheetOpen) lookButton.PerformClick();
                editLookButton.PerformClick();
                TourAssert(editor != null, "Edit look opens");
                Navigate("Refinement");
                ParamChanged("jaw_width", -28);
                ParamChanged("eye_height", 18);
                await Task.Delay(400);
                TourAssert(!applying && preview.Frame != null, "soft refinement edit kept the preview live");
                await TourShot("07-edit-refinement-live", "Edit look › Refinement while live (anatomy suspended)");
                TourAssert(spectrixSurface.Suspended && !spectrixSurface.Visible, "SPECTRIX suspended during live session");
                TourCase("refinement edit while live: no blackout, SPECTRIX suspended");

                editTabs.Activate(2);
                TourAssert(editor == EditMakeup, "Makeup tab");
                ApplyCosmetrixLook("Natural");
                await Task.Delay(1500);
                await TourShot("08-edit-makeup-live", "Edit look › Makeup with Natural preset");
                TourCase("makeup preset applied from Edit look");

                editBack.PerformClick();
                outputButton.PerformClick();
                await Until(() => output != null && output.HasFrame, 15000, "clean output frame");
                await Task.Delay(800);
                await TourShot("09-studio-output-open", "Studio with clean output open");
                CaptureHandle(output.WindowHandle, Path.Combine(tourDir, "09b-clean-output-window.png"));
                TourAssert(studioMeta.Text.Contains("Output open"), "Studio meta reports the open output window");
                TourCase("clean output opened; Studio states Output open");

                splitCompareButton.PerformClick();
                await Until(() => preview.SplitCompareEnabled && preview.HasSplitReference && output.HasFrame, 15000,
                    "split output reference frames");
                float splitScale = Math.Min(preview.Width / (float)preview.Frame.Width, preview.Height / (float)preview.Frame.Height);
                int frameW = Math.Max(1, (int)(preview.Frame.Width * splitScale));
                int frameH = Math.Max(1, (int)(preview.Frame.Height * splitScale));
                int frameLeft = (preview.Width - frameW) / 2;
                int frameTop = (preview.Height - frameH) / 2;
                int dividerX = frameLeft + (int)Math.Round(frameW * preview.SplitPosition);
                int targetX = frameLeft + (int)Math.Round(frameW * .70);
                int dividerY = frameTop + frameH / 2;
                InvokeVideoMouse(preview, "OnMouseDown", new MouseEventArgs(MouseButtons.Left, 1, dividerX, dividerY, 0));
                InvokeVideoMouse(preview, "OnMouseMove", new MouseEventArgs(MouseButtons.Left, 1, targetX, dividerY, 0));
                await Until(() => output != null && Math.Abs(output.SplitPositionForValidation - .70) < .015, 3000,
                    "clean output split position before mouse release");
                CaptureHandle(output.WindowHandle, Path.Combine(tourDir, "09c-clean-output-split-live-drag.png"));
                InvokeVideoMouse(preview, "OnMouseUp", new MouseEventArgs(MouseButtons.Left, 1, targetX, dividerY, 0));
                TourAssert(Math.Abs(output.SplitPositionForValidation - .70) < .015,
                    "clean output split position remained accurate after release");
                TourCase("split divider drag updates clean output before mouse release");
                splitCompareButton.PerformClick();
                TourAssert(!preview.SplitCompareEnabled, "split comparison disabled after output drag validation");

                // Identity: save current look, then switch through the wardrobe.
                string pathA, pathB, pathC;
                var recordA = TourIdentity("Replay fixture A", libraryFace, Profiles.Clone(geometry), out pathA);
                MarkIdentitySaved(recordA, pathA);
                var valuesB = Profiles.Clone(geometry);
                valuesB["jaw_width"] = 12;
                valuesB["cosmetrix_enabled"] = false;
                string faceB = Path.Combine(faces, Path.GetFileName(replayTarget));
                if (!File.Exists(faceB)) File.Copy(replayTarget, faceB);
                var recordB = TourIdentity("Replay fixture B — Ünïcødé", faceB, valuesB, out pathB);
                var recordC = TourIdentity("Replay fixture C (no face — should be rejected)", noFace, Profiles.Clone(geometry), out pathC);
                destinationTabs.Activate(1);
                TourAssert(destination == DestIdentities, "Identities tab");
                SelectWardrobeEntry(pathB);
                await TourShot("10-identities-browse", "Browsing B while A stays active");
                TourAssert(activeIdentity != null && activeIdentity.Id == recordA.Id && wardrobePrimary.Text == "Use identity", "browsing does not apply");
                TourCase("wardrobe browsing keeps the active identity; Use identity offered");
                wardrobePrimary.PerformClick();
                await Task.Delay(250);
                await TourShot("11-identity-applying", "Switch in flight: Applying… marker, blurred hold");
                await Until(() => !IdentityOperationInProgress(), 45000, "identity B accepted");
                await Task.Delay(600);
                await TourShot("12-identity-accepted", "Identity B accepted and marked Active");
                TourAssert(activeIdentity != null && activeIdentity.Id == recordB.Id, "accepted identity active");
                TourCase("identity switch accepted; Active marker after acknowledgment");

                RefreshWardrobe();
                SelectWardrobeEntry(pathC);
                wardrobePrimary.PerformClick();
                await Until(() => !IdentityOperationInProgress(), 50000, "identity C resolved");
                await Task.Delay(1200);
                await TourShot("13-identity-rejected", "No-face identity rejected; B restored");
                result["rejected_identity_restored"] = activeIdentity != null && activeIdentity.Id == recordB.Id;
                TourAssert(activeIdentity != null && activeIdentity.Id == recordB.Id, "rejected switch restored the previous identity");
                TourCase("identity switch rejected; previous identity and marker restored");
                destinationTabs.Activate(0);
                await Until(() => preview.Frame != null && !preview.IsIdentityTransitionActive, 30000, "live after rejection recovery");

                // Face loss, reconnecting and recovery from the replay plan.
                // Adaptive Live is the product default and has a deliberately
                // different zero-face contract: the detector-proven empty frame
                // stays live as camera-only passthrough instead of entering a
                // held/black face-loss state.  The tour validates whichever
                // persisted policy it is running under, but the shipped portable
                // tree exercises the adaptive default.
                bool adaptiveZeroFace = outputPolicy == OutputPolicy.Adaptive;
                await UntilStable(() => adaptiveZeroFace
                        ? previewChip.Text.StartsWith("Camera only · no face found", StringComparison.Ordinal)
                        : previewChip.Text.StartsWith("No face", StringComparison.Ordinal) || previewChip.Text.StartsWith("Face lost", StringComparison.Ordinal),
                    2500, 150000, adaptiveZeroFace ? "adaptive zero-face passthrough state" : "face loss state");
                await TourShot("14-face-lost", adaptiveZeroFace
                    ? "Adaptive Live: detector-proven zero-face input stays camera-only live"
                    : "Face loss in replay input");
                if (adaptiveZeroFace)
                {
                    TourAssert(preview.IsPassthroughFrame && !preview.IsHeldFrame,
                        "adaptive zero-face frame is live passthrough, not a held transformation");
                    TourAssert(output != null && output.HasFrame,
                        "adaptive zero-face passthrough reaches the clean output");
                    int passthroughNonBlack;
                    if (output.IsEntirelyBlack(out passthroughNonBlack))
                        throw new InvalidOperationException("Adaptive zero-face passthrough output was black.");
                    TourCase("adaptive zero-face detector verdict presented honestly as camera-only live passthrough");
                }
                else TourCase("face loss presented (no face / hold per policy)");
                await UntilStable(() => previewChip.Text.StartsWith("Camera stalled", StringComparison.Ordinal), 1500, 60000, "capture-stall state");
                await TourShot("15-reconnecting", "Camera stopped sending frames: stalled, output holds");
                TourAssert(activeIdentity != null && activeIdentity.Id == recordB.Id, "identity preserved across capture gap");
                TourAssert(output != null && output.HasFrame, "clean output holds the last verified frame across the capture gap");
                TourCase("capture gap presented as Camera stalled; output holds last verified frame; identity preserved");
                await Until(() => previewChip.Text.StartsWith("Transforming", StringComparison.Ordinal), 40000, "recovery");
                await Task.Delay(600);
                await TourShot("16-recovered", "Frames resumed: Transforming");
                TourCase("recovery to Transforming without user action");

                sessionButton.PerformClick();
                // Frame clearing on the clean output propagates asynchronously from
                // the engine teardown; wait for the actual condition instead of a
                // flat delay so machine load cannot race the privacy assertion.
                await Until(() => engine == null && preview.Frame == null, 8000, "stop cleared the preview");
                TourAssert(engine == null && preview.Frame == null, "stop cleared the preview");
                await Until(() => output == null || !output.HasFrame, 8000, "clean output black after stop");
                AssertBlackOutput();
                await TourShot("17-stopped-output-black", "Explicit stop with clean output open");
                CaptureHandle(output.WindowHandle, Path.Combine(tourDir, "17b-clean-output-black.png"));
                TourCase("explicit stop with clean output open: preview and output black");

                // Camera disappears mid-session.
                Environment.SetEnvironmentVariable("FLUXFORM_REPLAY_PLAN", "{\"windows\":[],\"duration\":14}");
                sessionButton.PerformClick();
                await Until(() => preview.Frame != null, 90000, "second session first frame");
                await Until(() => engine == null || previewChip.Text.StartsWith("Camera stalled", StringComparison.Ordinal) ||
                    previewChip.Text.Contains("disconnected"), 60000, "camera loss");
                await Task.Delay(1500);
                await TourShot("18-camera-lost", "Replay camera ended mid-session: output holds");
                result["camera_loss_state"] = TourState("camera-loss");
                if (engine != null)
                {
                    // Persistent is the default policy: receiver-facing output must
                    // survive the camera loss with the last verified transformation
                    // rather than cutting to black.  The operator surface still
                    // names the stall honestly through the chip above.
                    int heldNonBlack;
                    TourAssert(output != null && output.HasFrame, "clean output retained the last verified frame after camera loss");
                    if (output.IsEntirelyBlack(out heldNonBlack))
                        throw new InvalidOperationException("Camera-loss held output was black.");
                    TourCase("camera loss: output holds last verified frame, stall presented, recovery actions offered");
                }
                else TourCase("camera loss: engine exited, output black");
                // A hidden Button ignores PerformClick. Re-establish the transport
                // destination before driving Stop, and verify the actual outcome
                // before attempting to focus the offline anatomy surface.
                result["post_loss_destination"] = destination;
                if (destination != DestStudio || editor != null) GoDestination(DestStudio);
                if (engine != null)
                {
                    TourAssert(sessionButton.Visible && sessionButton.Enabled, "Stop is available after camera loss");
                    sessionButton.PerformClick();
                }
                await Until(() => engine == null && preview.Frame == null && (output == null || !output.HasFrame),
                    8000, "camera loss stop clears preview and clean output");
                AssertBlackOutput();
                output.CloseWindow();
                await Until(() => output == null || !output.IsOpen, 4000, "output closed");

                // Anatomy → live → stopped → anatomy.
                // In compact layout the editor replaces its preview. The focus
                // assertion below needs both surfaces displayed together.
                if (compactLayout) { PlaceOnPrimary(Ui.S(1440), Ui.S(860)); await Task.Delay(400); }
                for (int cycle = 0; cycle < 2; cycle++)
                {
                    Navigate("Refinement");
                    refinementRegion = "Face shape";
                    Navigate("Refinement");
                    var jaw = DescendantControls<PrecisionControl>(right).FirstOrDefault(c => c.ParameterKey == "jaw_width");
                    TourAssert(jaw != null, "jaw width control present in Face shape region");
                    jaw.Focus();
                    await Task.Delay(300);
                    TourAssert(spectrixSurface.Visible && spectrixSurface.State == SpectrixPresentationState.ParameterInfluence, "keyboard focus identifies region");
                    if (cycle == 0) await TourShot("19-anatomy-focus-jaw", "Keyboard focus on Jaw width identifies the region");
                    Environment.SetEnvironmentVariable("FLUXFORM_REPLAY_PLAN", "{\"windows\":[],\"duration\":400}");
                    editSessionButton.PerformClick();
                    TourAssert(spectrixSurface.Suspended, "anatomy suspended at live request");
                    await Until(() => preview.Frame != null, 90000, "cycle frame");
                    editSessionButton.PerformClick();
                    await Task.Delay(400);
                    TourAssert(engine == null && preview.Frame == null, "cycle stop black");
                    Navigate("Refinement");
                    await Task.Delay(200);
                    TourAssert(spectrixSurface.Visible, "anatomy returns after stop");
                }
                TourCase("anatomy → live → stopped → anatomy ×2");
                refinementRegion = "Lips";
                Navigate("Refinement");
                var lips = DescendantControls<PrecisionControl>(right).FirstOrDefault(c => c.ParameterKey == "lip_upper_fullness");
                if (lips != null) { lips.Focus(); await Task.Delay(300); }
                await TourShot("20-anatomy-focus-lips", "Lips region, keyboard focus on Upper lip fullness");

                result["status"] = "passed";
            }
            catch (Exception error)
            {
                result["status"] = "failed";
                result["error"] = error.ToString();
                result["state"] = TourState("failure");
                if (engine != null) result["engine_tail"] = engine.DiagnosticTail();
                try { CaptureHandle(Handle, Path.Combine(tourDir, "failure.png")); } catch (Exception) { }
                Environment.ExitCode = 2;
            }
            finally
            {
                result["cases"] = tourCases;
                result["steps"] = tourLog;
                result["elapsed_ms"] = tourClock.ElapsedMilliseconds;
                result["metrics_last"] = metrics;
                File.WriteAllText(Path.Combine(tourDir, "studio-tour.json"), new JavaScriptSerializer { MaxJsonLength = int.MaxValue }.Serialize(result));
                Close();
            }
        }
    }
}
