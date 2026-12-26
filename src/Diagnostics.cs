using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Linq;
using System.Text;
using System.IO;
using System.Web.Script.Serialization;
using Row = System.Collections.Generic.Dictionary<string, object>;

namespace Fluxform
{
    // UI-thread only. No source object survives projection. The same closed records feed
    // the live instrument, report preview, and both encoders.
    internal sealed class Observatory
    {
        internal enum Work { unknown, live_camera, generated_replay, synthetic_demo }
        internal enum Code {
            session_started, session_stopped, worker_fault, worker_replaced, worker_reporting,
            output_cut_on, output_cut_off, apply_barrier_on, apply_barrier_off,
            studio_hold, studio_released, clean_hold, clean_released, identity_transition, identity_settled,
            comparison_on, comparison_off, camera_stall, face_unverified, multiple_faces, tracking_lost,
            refusal_cleared, transport_expired, transport_invalid, transport_fallback, telemetry_gap,
            observation_failed, apply_rejected
        }
        internal sealed class Entry
        {
            internal Code Id;
            internal int Worker, Count;
            internal long First, Last;
            internal string Group {
                get {
                    if (Id <= Code.worker_reporting) return "Worker";
                    if (Id <= Code.refusal_cleared) return "Integrity";
                    return Id <= Code.transport_fallback ? "Transport" : "Monitor";
                }
            }
            internal string Level {
                get {
                    return Id == Code.worker_fault || Id == Code.observation_failed ? "Error" :
                        Id == Code.transport_invalid || Id == Code.transport_expired || Id == Code.transport_fallback ||
                        Id == Code.telemetry_gap || Id == Code.apply_rejected || Id == Code.camera_stall ? "Warning" : "Info";
                }
            }
            internal string Label {
                get { return String.Format(CultureInfo.InvariantCulture, "{0,7:0.0}–{1,7:0.0}s    W{2}    {3,-10}  {4,-8}  {5}  ×{6}",
                    First/1000.0, Last/1000.0, Worker, Group, Level, Id.ToString().Replace('_',' '), Count); }
            }
        }

        internal static double? Number(object x, double limit)
        {
            if (!(x is double || x is int || x is long || x is decimal || x is float)) return null;
            double n = Convert.ToDouble(x, CultureInfo.InvariantCulture);
            return n >= 0 && n <= limit ? (double?)Math.Round(n, 4) : null;
        }
        internal static object Get(Row r, string key)
        {
            object v;
            return r != null && r.TryGetValue(key, out v) ? v : null;
        }
        internal static string Token(object value, params string[] allowed)
        {
            string s = value as string;
            if (s != null && s.Length <= 40)
                foreach (string a in allowed) if (String.Equals(s,a,StringComparison.OrdinalIgnoreCase)) return a;
            return "unknown";
        }
        internal static string F(object value)
        {
            return value == null ? "—" : value is double ? ((double)value).ToString("0.##",CultureInfo.InvariantCulture) :
                value is bool ? ((bool)value ? "yes" : "no") : value.ToString();
        }
        internal static long Now { get { return (long)(Stopwatch.GetTimestamp() * (1000.0 / Stopwatch.Frequency)); } }
        internal long Origin = Now, Last, StoppedAt;
        internal int Worker, Evictions, Gaps, Errors, Sequence, Epoch;
        internal bool Running, Stopped, Fault, Cut, Barrier;
        internal string LastRefusal = "none";
        internal Work Source;
        internal readonly List<Row> Windows = new List<Row>(120);
        internal readonly List<Entry> Events = new List<Entry>(256);
        internal Row Components = new Row();
        internal long CheckedAt;
        internal Row Latest { get { return Windows.Count == 0 || (int)Windows.Last()["worker"] != Worker ? null : Windows.Last(); } }
        internal bool Stale { get { return Running && Now - (Last == 0 ? Origin : Last) > 2750; } }
        internal string Status { get { return Stopped ? "Stopped · last observations" : !Running ? "Idle" :
            Stale ? "Telemetry stale" : Latest == null ? (Fault ? "Worker recovering" : "Waiting for telemetry") : "Receiving telemetry"; } }

        internal void Record(Code id)
        {
            // Emergency controls and failure paths must work even if observation fails.
            try {
                long t = Now - Origin;
                Entry e = Events.LastOrDefault();
                if (e != null && e.Id == id && e.Worker == Worker && t-e.Last <= 2750 && e.Count < 1000000) {
                    e.Last = t; e.Count++; return;
                }
                var next = new Entry { Id=id, Count=1, First=t, Last=t, Worker=Worker };
                if (Events.Count >= 224) {
                    int normal = Events.FindIndex(x => x.Group != "Integrity" && x.Id != Code.worker_fault);
                    if (Events.Count == 256 || (next.Group != "Integrity" && id != Code.worker_fault &&
                        Events.Count(x => x.Group != "Integrity" && x.Id != Code.worker_fault) >= 224)) {
                        Events.RemoveAt(normal < 0 ? 0 : normal);
                        Evictions++;
                    }
                }
                Events.Add(next);
            } catch (Exception) { Errors++; }
        }
        internal void Gates(bool cut, bool barrier)
        {
            if (cut != Cut) { Epoch++; Record(cut ? Code.output_cut_on : Code.output_cut_off); }
            if (barrier != Barrier) { Epoch++; Record(barrier ? Code.apply_barrier_on : Code.apply_barrier_off); }
            Cut = cut; Barrier = barrier;
        }
        internal void Begin(Work work, bool cut, bool barrier)
        {
            Windows.Clear(); Events.Clear();
            Source = work; Origin = Now; Worker = 1; Last = StoppedAt = 0;
            Evictions = Gaps = Errors = Sequence = Epoch = 0;
            Running = true; Stopped = Fault = Cut = Barrier = false;
            LastRefusal = "none";
            Record(Code.session_started);
            Gates(cut,barrier);
        }
        internal void End()
        {
            if (!Running) return;
            Running = false; Stopped = true; StoppedAt = Now;
            Gates(false,false); Record(Code.session_stopped);
        }
        internal void Death(bool replaced)
        {
            Fault = true; LastRefusal = "none"; Epoch++; Record(Code.worker_fault);
            if (replaced) { Worker++; Last = Now; Record(Code.worker_replaced); }
        }
        internal void Failed() { Errors++; Epoch++; Record(Code.observation_failed); }

        // Explicit wire keys, types, bounds and units. Counts are never combined across owners.
        static readonly string[] Rates = { "capture_interval","capture","capture_distinct","capture_requested",
            "capture_negotiated","transformed_fps","offered","sent","live_camera_fps","manual_camera_fps",
            "split_reference_fps","wire_received_fps","wire_accepted_fps","studio_accepted_fps","clean_accepted_fps",
            "studio_paint_unique_fps","studio_paint_held_fps","clean_paint_unique_fps","clean_paint_held_fps" };
        static readonly string[] Ages = { "processing_p95","input_age_p95","age95","display_age_p95_ms",
            "clean_present_age_p95_ms","clean_paint_age_p95_ms","studio_paint_cost_mean_ms","clean_paint_cost_mean_ms" };
        static readonly string[] Counts = { "wire_expired","wire_invalid","wire_overwritten","wire_pool_empty",
            "wire_revision_skips","display_expired","shm_drops","requested_revision","applied_revision",
            "applied_revision_csharp","expected_avatar_generation","applied_avatar_generation_csharp","avatar_generation" };
        static double? Whole(object x, int max)
        {
            var n = Number(x,max);
            return n.HasValue && Math.Floor(n.Value) == n.Value && Convert.ToDouble(x,CultureInfo.InvariantCulture) == n.Value ? n : null;
        }
        static double? Seconds(object v)
        {
            var n = Number(v,3600);
            return n > 0 ? n : null;
        }
        internal static string Refusal(string s)
        {
            if (!HoldableState.Is(s)) return "none";
            return HoldableState.IsCameraStall(s) ? "camera_stall" :
                s == "Multiple faces in frame" ? "multiple_faces" : s == "Tracking lost" ? "tracking_lost" : "face_unverified";
        }
        internal void Sample(Row raw, object workerSeconds, object wireSeconds, Row state, long receipt)
        {
            if (!Running) return;
            try {
                if (receipt < Origin || receipt <= Last || receipt > Now+1) { Failed(); return; }
                Row prev = Latest;
                bool gap = Last != 0 && receipt - Last > 2750;
                if (gap) { Gaps++; Epoch++; Record(Code.telemetry_gap); }
                Row w = new Row {
                    {"id",Sequence+1},{"end_ms",receipt-Origin},{"worker",Worker},{"epoch",Epoch},
                    {"worker_s",Seconds(workerSeconds)},{"wire_s",Seconds(wireSeconds)},{"ui_s",Seconds(Get(raw,"window_seconds"))},
                    {"cut",Cut},{"barrier",Barrier},{"partial",prev == null || gap},
                    {"backend",Token(Get(raw,"capture_backend"),"msmf","dshow","opencv","replay","auto","directshow")},
                    {"format",Token(Get(raw,"capture_format"),"NV12","YUY2","YUYV","MJPG","MJPEG","BGRA","BGR","RGB24","RGB32","I420")},
                    {"capture_state",Token(Get(raw,"capture_state"),"streaming","initializing","starting","stalled","disconnected","reconnecting","lost","failed")},
                    {"transport",Token(Get(raw,"transport_mode"),"shm","jpeg","jpeg_fallback","shm_v1")},
                    {"overlap",Token(Get(raw,"overlap_effective"),"off","ahead")},
                    {"composite",Token(Get(raw,"composite_effective"),"full","roi","auto")},
                    {"provider",Token(Get(raw,"restoration_provider"),"gpen","gpen_legacy","gpen-legacy","unavailable","none","disabled","gpen-bfr-256")},
                    {"capture_width",Whole(Get(raw,"capture_width"),16384)},{"capture_height",Whole(Get(raw,"capture_height"),16384)}
                };
                foreach (var k in Rates) w[k] = Number(Get(raw,k),2000);
                foreach (var k in Ages) w[k] = Number(Get(raw,k),600000);
                foreach (var k in Counts) w[k] = Whole(Get(raw,k),Int32.MaxValue);
                foreach (var k in new[]{"gpu_vram_used_mib","managed_mib","working_set_mib","worker_working_set_mib"})
                    w[k] = Number(Get(raw,k),16777216);
                foreach (var k in new[]{"gui_cpu_cores","worker_cpu_cores"}) w[k] = Number(Get(raw,k),4096);
                w["gpu_percent"] = Number(Get(raw,"gpu_percent"),100);
                if (!raw.ContainsKey("transformed_fps")) w["transformed_fps"] = Number(Get(raw,"processed"),2000);
                if (Source == Work.synthetic_demo) {
                    w["demo_sent_fps"] = w["sent"];
                    w["transformed_fps"] = w["sent"] = w["capture"] = w["age95"] = null;
                }
                foreach (var k in new[]{"identity_transition_active","held_active","manual_camera_bypass","split_compare","live_camera_active"})
                    w[k] = Get(raw,k) as bool?;
                foreach (var k in new[]{"clean_open","clean_held","comparison","studio_visible","program_frame","sink_attached"})
                    w[k] = Get(state,k) as bool?;
                w["reason"] = Token(Get(state,"reason"),"camera_stall","face_unverified","tracking_lost","multiple_faces","none");
                w["policy"] = Token(Get(raw,"output_policy"),"Strict","Balanced","Continuity","Persistent","Passthrough","Adaptive");
                foreach (string p in new[]{"studio","clean"}) {
                    double? repeat = Number(Get(raw,p+"_paint_total_fps"),2000) -
                        (double?)w[p+"_paint_unique_fps"] - (double?)w[p+"_paint_held_fps"];
                    w[p+"_repeat_fps"] = repeat >= -0.0002 ? (object)Math.Max(0,Math.Round(repeat.Value,3)) : null;
                    if (!true.Equals(w[p == "clean" ? "clean_open" : "studio_visible"])) {
                        w[p+"_paint_unique_fps"] = w[p+"_paint_held_fps"] = w[p+"_repeat_fps"] = w[p+"_paint_cost_mean_ms"] = null;
                        if (p == "clean") w["clean_accepted_fps"] = w["clean_present_age_p95_ms"] = w["clean_paint_age_p95_ms"] = null;
                    }
                }
                if (Equals(w["applied_revision_csharp"],0.0) && (double?)w["requested_revision"]>0) w["applied_revision_csharp"]=null;
                if (prev == null) Record(Code.worker_reporting);
                Transition(prev,w,"held_active",Code.studio_hold,Code.studio_released);
                Transition(prev,w,"clean_held",Code.clean_hold,Code.clean_released);
                Transition(prev,w,"identity_transition_active",Code.identity_transition,Code.identity_settled);
                Transition(prev,w,"comparison",Code.comparison_on,Code.comparison_off);
                if (!Equals(Get(prev,"reason"),w["reason"])) {
                    Code reason;
                    if (Enum.TryParse((string)w["reason"],out reason)) Record(reason);
                    else if (prev != null && Equals(w["reason"],"none")) Record(Code.refusal_cleared);
                }
                if ((double?)w["wire_expired"] > 0) Record(Code.transport_expired);
                if ((double?)w["wire_invalid"] > 0) Record(Code.transport_invalid);
                if (Equals(w["transport"],"jpeg_fallback") && !Equals(Get(prev,"transport"),w["transport"])) Record(Code.transport_fallback);
                if (Get(raw,"last_rejected_command") is string && !String.IsNullOrEmpty((string)raw["last_rejected_command"]) &&
                    !true.Equals(Get(prev,"rejection_latched"))) Record(Code.apply_rejected);
                w["rejection_latched"] = Get(raw,"last_rejected_command") is string && !String.IsNullOrEmpty((string)raw["last_rejected_command"]);
                if (Windows.Count == 120) { Windows.RemoveAt(0); Evictions++; }
                Windows.Add(w); Sequence++; Last = receipt; Fault = false; LastRefusal = (string)w["reason"];
            } catch (Exception) { Failed(); }
        }
        void Transition(Row prev, Row w, string key, Code on, Code off)
        {
            if (true.Equals(w[key]) && !true.Equals(Get(prev,key))) Record(on);
            if (false.Equals(w[key]) && true.Equals(Get(prev,key))) Record(off);
        }

        static bool Eligible(Row w)
        {
            return false.Equals(w["partial"]) && Equals(w["capture_state"],"streaming") &&
                (double?)w["worker_s"] > 0 && (double?)w["worker_s"] <= 2.75 &&
                (double?)w["capture_negotiated"] > 0 && w["capture_interval"] != null &&
                w["applied_revision"] != null && Equals(w["requested_revision"],w["applied_revision"]) &&
                Equals(w["applied_revision_csharp"],w["applied_revision"]) && w["avatar_generation"] != null &&
                Equals(w["expected_avatar_generation"],w["avatar_generation"]) &&
                Equals(w["applied_avatar_generation_csharp"],w["avatar_generation"]) &&
                Equals(w["reason"],"none") &&
                new[]{"cut","barrier","held_active","clean_held","live_camera_active","manual_camera_bypass",
                    "split_compare","comparison","identity_transition_active"}.All(k => false.Equals(w[k])) &&
                (double?)w["live_camera_fps"] == 0 && (double?)w["manual_camera_fps"] == 0 && (double?)w["split_reference_fps"] == 0;
        }
        static Row Finding(string rule, string confidence, string evidence, string detail, string action)
        {
            return new Row { {"rule",rule},{"confidence",confidence},{"evidence",evidence},{"detail",detail},{"action",action} };
        }
        internal IEnumerable<Row> Findings(Row live, List<Row> rows)
        {
            Row w = rows.LastOrDefault();
            if (Cut || Barrier)
                yield return Finding(Cut ? "output.cut" : "output.barrier","Confirmed","current",
                    Cut ? "Privacy cut engaged. Program video and voice are suppressed." : "Appearance update suppresses program output.",
                    Cut ? "Review the cut before resuming." : "Wait for the applied revision and fresh output.");
            else if (Fault)
                yield return Finding("worker.fault","Confirmed","current","The worker faulted. Previous frames are invalid.",
                    Running ? "Wait for recovery and fresh evidence." : "Check runtime readiness before restarting.");
            else if (true.Equals(live["comparison"]))
                yield return Finding("output.comparison","Confirmed","current","Comparison requested. Program output may include camera content.","Check the comparison controls in Studio.");
            else if (Running && Stale)
                yield return Finding("worker.silent","Unknown","current","Visual telemetry is stale. The cause is unknown.","Check worker and camera status separately.");
            else if (Running && w != null && w == Latest && (int)w["epoch"] == Epoch) {
                string id = "window " + w["id"];
                if (true.Equals(live["studio_held"]) || true.Equals(live["clean_held"]))
                    yield return Finding("surface.hold","Confirmed","current","A surface is holding a frame. Reason observed: "+live["reason"]+".",
                        "Check Studio and Clean individually. Keep protection enabled.");
                else if (true.Equals(live["transition"]))
                    yield return Finding("identity.transition","Confirmed","current","Appearance transition in progress.","Wait for fresh frames before evaluating pace.");
                else if (!Equals(live["reason"],"none"))
                    yield return Finding("output.refusal","Confirmed","current","Worker refusal observed: "+live["reason"]+".","Inspect the output states and wait for a fresh frame.");
                else {
                    if (Equals(w["provider"],"unavailable"))
                        yield return Finding("restoration.unavailable","Confirmed",id,"The worker reports restoration unavailable. No cause is established.","Review model files in Runtime before checking setup.");
                    double? request = (double?)w["capture_requested"], target = (double?)w["capture_negotiated"];
                    if (request > 0 && target > 0 && Math.Abs(request.Value-target.Value) > Math.Max(.1,request.Value*.005))
                        yield return Finding("camera.mode","Confirmed",id,"Requested "+F(request)+" FPS, negotiated "+F(target)+" FPS.","Review supported modes and the backend.");
                    var run = rows.AsEnumerable().Reverse().Take(4).TakeWhile(x => Eligible(x) &&
                        new[]{"worker","epoch","avatar_generation","applied_revision","capture_requested","capture_negotiated",
                            "capture_width","capture_height","backend","format","provider","overlap","transport","policy"}.All(k => Equals(w[k],x[k]))).ToList();
                    if (run.Count >= 3) {
                        string ids = "windows "+run.Last()["id"]+"–"+w["id"];
                        Func<Row,bool> low = x => (double)x["capture_interval"] < .90*target.Value;
                        Func<Row,bool> slow = x => !low(x) && (double?)x["transformed_fps"] < .90*target &&
                            (double?)x["processing_p95"] > 1000.0/target;
                        if (low(w) && run.Count(low)>=3)
                            yield return Finding("capture.low","Confirmed",ids,"Acquisition below 90% of negotiated pace. Driver and exposure causes unknown.","Check camera mode and exposure.");
                        else if (slow(w) && run.Count(slow)>=3)
                            yield return Finding("processing.pressure","Probable",ids,"Capture keeps pace. Unique transforms lag and host p95 exceeds the frame budget.",
                                "Compare matched workloads. Scheduling and GPU contention remain possible.");
                    }
                }
            }
            object peer = Get(Components,"sharing");
            if (Equals(peer,"helper missing") || Equals(peer,"metadata invalid") || Equals(peer,"metadata missing") || Equals(peer,"metadata unreadable"))
                yield return Finding("sharing.unavailable","Confirmed","components","Peer sharing · "+peer+".","Review Components and matching setup.");
            if (Equals(Get(Components,"render"),"incompatible"))
                yield return Finding("render.incompatible","Confirmed","components","Render Studio version mismatch.","Check the matching runtime in Components.");
            if (Equals(Get(Components,"voice"),"incompatible"))
                yield return Finding("voice.incompatible","Confirmed","components","Voice build is incompatible.","Check the matching Voice add-on in Components.");
        }

        internal sealed class Draft
        {
            internal readonly string Json, Markdown;
            internal readonly int Bytes;
            internal Draft(string json, string md)
            {
                Json = json; Markdown = md;
                Bytes = Encoding.UTF8.GetByteCount(json) + Encoding.UTF8.GetByteCount(md);
            }
            internal void Save(string path, bool json)
            {
                string temp = Path.Combine(Path.GetDirectoryName(path),".flux-"+Guid.NewGuid().ToString("N")+".tmp");
                bool owned = false;
                try {
                    using (var stream = new FileStream(temp,FileMode.CreateNew,FileAccess.Write,FileShare.None)) {
                        owned = true;
                        byte[] data = Encoding.UTF8.GetBytes(json ? Json : Markdown);
                        stream.Write(data,0,data.Length); stream.Flush(true);
                    }
                    File.Move(temp,path);
                } finally { if (owned && File.Exists(temp)) File.Delete(temp); }
            }
        }
        static void Fields(StringBuilder b, Row row)
        {
            foreach (var kv in row) b.AppendLine("- " + kv.Key.Replace('_',' ') + " · " + F(kv.Value));
            b.AppendLine();
        }
        internal Draft Freeze(Row live, int seconds, bool includeEvents, bool resources)
        {
            long now = (Stopped ? StoppedAt : Now)-Origin, start = Math.Max(0,now-Math.Min(120,Math.Max(1,seconds))*1000L);
            var selected = Windows.Where(x => (long)x["end_ms"] >= start).ToList();
            var events = includeEvents ? Events.Where(x => x.First >= start).Select(x => new Row {
                {"first_ms",x.First},{"last_ms",x.Last},{"worker",x.Worker},{"subsystem",x.Group},
                {"severity",x.Level},{"code",x.Id.ToString()},{"count",x.Count},
                {"origin",x.Id <= Code.apply_barrier_off ? "owner" : "observed"} }).ToList() : new List<Row>();
            bool clipped = includeEvents && Events.Any(x=>x.First<start && x.Last>=start);
            for (;;) {
                var windows = selected.Select(x=>new Row(x)).ToList();
                if (!resources) foreach (Row r in windows)
                    foreach (string key in r.Keys.Where(k=>k.EndsWith("_cores") || k.EndsWith("_mib") || k=="gpu_percent").ToArray()) r.Remove(key);
                var findings = Findings(live,selected).Take(16).ToArray();
                var coverage = new Row { {"windows",windows.Count},{"session_gaps",Gaps},{"session_evictions",Evictions},
                    {"adapter_errors",Errors},{"truncated",clipped},{"events_included",includeEvents},{"resources_included",resources},
                    {"complete",!clipped && Gaps+Errors+Evictions == 0 && !Stale && windows.Count>0 && !windows.Any(x=>true.Equals(x["partial"]))} };
                var report = new Row { {"schema","fluxform.support/1.0"},{"rules",1},{"level","D1"},{"origin","shell"},
                    {"workload",Source.ToString()},{"start_ms",start},{"duration_ms",now-start},{"coverage",coverage},
                    {"current",live},{"components",Components},{"windows",windows},{"findings",findings} };
                if (includeEvents) report.Add("events",events);
                var md = new StringBuilder();
                md.AppendLine("# FLUXFORM · Local support report").AppendLine();
                md.AppendLine("D1 · fluxform.support/1.0 · rules 1 · "+Source+" · "+start+"–"+now+" ms since observation began").AppendLine();
                foreach (Row f in findings)
                    md.AppendLine("**"+f["confidence"]+" · "+f["rule"]+"** ("+f["evidence"]+")  ").AppendLine(f["detail"]+" "+f["action"]).AppendLine();
                md.AppendLine("## Current state").AppendLine(); Fields(md,live);
                md.AppendLine("## Component snapshot").AppendLine(); Fields(md,Components);
                md.AppendLine("## Coverage").AppendLine(); Fields(md,coverage);
                md.AppendLine("## Windows").AppendLine();
                md.AppendLine("All times are relative. Rows are selected by receipt. The JSON includes additional fields for each row. Worker, wire and UI durations are seconds. Ages and processing are in milliseconds.").AppendLine();
                md.AppendLine("Dash means unavailable or inactive. Intervals belong to separate clocks. Worker processing is host time. Studio age ends at acceptance. Paint means unique software paint. Packet counts include references. No proof of verified FPS, model dispatch count or receiver display.").AppendLine();
                string[] columns = {"id","worker","end_ms","worker_s","wire_s","ui_s","capture_requested","capture_negotiated","capture_interval","transformed_fps","sent","split_reference_fps","wire_accepted_fps","studio_accepted_fps","studio_paint_unique_fps","clean_paint_unique_fps","processing_p95","display_age_p95_ms","clean_paint_age_p95_ms","reason","held_active","clean_held"};
                md.AppendLine("| "+String.Join(" | ",columns)+" |").AppendLine("|"+String.Concat(columns.Select(k=>"---|")) );
                foreach (Row r in windows) md.AppendLine("| "+String.Join(" | ",columns.Select(k=>F(r[k])))+" |");
                if (includeEvents) {
                    md.AppendLine().AppendLine("## Events").AppendLine();
                    foreach (Row e in events) md.AppendLine("- "+e["first_ms"]+"–"+e["last_ms"]+" ms · W"+e["worker"]+" · "+e["severity"]+" · "+e["code"]+" ×"+e["count"]);
                }
                var draft = new Draft(new JavaScriptSerializer().Serialize(report),md.ToString());
                if (draft.Bytes <= 256*1024) return draft;
                clipped = true;
                if (selected.Count > 1) selected.RemoveRange(0,Math.Max(1,selected.Count/4));
                else if (events.Count > 0) events.RemoveRange(0,Math.Max(1,events.Count/4));
                else throw new InvalidDataException();
            }
        }
    }
}
