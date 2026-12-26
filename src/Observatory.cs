using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Windows.Forms;
using Row = System.Collections.Generic.Dictionary<string, object>;

namespace Fluxform
{
    internal sealed partial class Portal
    {
        private Observatory monitor;
        private ObservatoryWindow observatoryWindow;
        private ReportWindow supportPreview;
        private Observatory.Work Workload()
        {
            return synthetic ? Observatory.Work.synthetic_demo :
                replayWorker != null ? Observatory.Work.generated_replay : Observatory.Work.live_camera;
        }
        // Explicit, local file-presence/descriptor check on open or refresh only.
        // Never invoke discovery, maintenance, model verification or a device probe.
        private void ComponentSnapshot(Observatory m)
        {
            var c = new Row();
            try {
                c["core_models"] = Dependencies.CoreVisualReady(root) ? "size checked" : "missing or incorrect size";
                c["restoration"] = !Dependencies.RestorationImplementationPresent(root) ? "implementation absent" :
                    Dependencies.RestorationReady(root) ? "size checked" : "missing or incorrect size";
                c["vcam"] = File.Exists(Path.Combine(root,"vcam","native","FluxformVcamSource.dll")) ? "files staged" : "local files absent";
            } catch (Exception) { m.Failed(); }
            try {
                string home = ComponentLayout.Managed(root);
                string issue = home == null ? null : ComponentLayout.SharingMetadataProblem(home);
                c["sharing"] = home == null ? "install unconfirmed" :
                    issue == null ? (SharingProblem()!=null ? "helper missing" : LoadSharingSettings().Enabled ? "enabled" : "uploads off") :
                    issue.StartsWith("This release is HTTP-only",StringComparison.Ordinal) ? "HTTP only" :
                    issue.StartsWith("Release metadata is missing",StringComparison.Ordinal) ? "metadata missing" :
                    issue.StartsWith("Access denied",StringComparison.Ordinal) ? "metadata unreadable" : "metadata invalid";
            } catch (Exception) { m.Failed(); }
            try {
                if (VoiceUsingDeveloperOverride) c["voice"] = "external";
                else if (!Directory.Exists(VoiceRoot)) c["voice"] = "absent";
                else {
                    string issue = VoiceAddonProblem();
                    c["voice"] = issue == null ? (VoiceRuntimeProblem()==null ? "files detected" : "incomplete") :
                        issue.Contains("incompatible") ? "incompatible" : "descriptor missing or invalid";
                }
            } catch (Exception) { m.Failed(); }
            try {
                if (!String.Equals(RenderRoot,Path.Combine(root,"chronotrix"),StringComparison.OrdinalIgnoreCase))
                    c["render"] = "external";
                else {
                    var file = new FileInfo(Path.Combine(RenderRoot,"managed.version"));
                    c["render"] = !file.Exists ? "absent" :
                        file.Length>128 || File.ReadAllText(file.FullName).Trim()!=RenderDelivery.Version ? "incompatible" :
                        File.Exists(RenderPython) && File.Exists(Path.Combine(RenderRoot,"worker.py")) ? "files detected" : "incomplete";
                }
            } catch (Exception) { m.Failed(); }
            m.Components = c; m.CheckedAt = Observatory.Now;
        }
        private Row SurfaceFacts()
        {
            bool open = output != null && output.IsOpen;
            return new Row {
                {"reason",Observatory.Refusal(engine == null ? null : holdReason)},
                {"studio_visible",preview.Visible && WindowState != FormWindowState.Minimized},
                {"studio_held",engine != null && preview.IsHeldFrame},
                {"studio_route",engine == null || preview.Frame == null ? "empty" : preview.IsHeldFrame ? "held" :
                    preview.IsManualCameraFrame ? "manual camera" : preview.IsPassthroughFrame ? "passthrough" :
                    preview.IsIdentityTransitionActive ? "transition" : "frame present"},
                {"comparison",splitCompareArmed || manualCameraBypass},
                {"transition",identityVisualTransitionActive || preview.IsIdentityTransitionActive ||
                    (output != null && output.IsIdentityTransitionActive)},
                {"clean_open",open},{"clean_held",open && output.IsHeldFrame},
                {"clean_route",!open ? "closed" : !output.HasFrame ? "empty" : output.IsHeldFrame ? "held" :
                    output.IsManualCameraFrame ? "manual camera" : output.IsPassthroughFrame ? "passthrough" :
                    output.IsIdentityTransitionActive ? "transition" : "frame present"},
                {"program_frame",output == null ? (object)null : output.HasProgramFrame},
                {"sink_attached",output != null && output.HasProgramOutputSinks},
                {"virtual_camera",virtualCameraSink == null ? "inactive" : "sink configured"}
            };
        }
        private Row CurrentFacts(Observatory m)
        {
            Row r = SurfaceFacts();
            r["product"] = Version;
            r["build"] = "observatory-2-ahead";
            r["stream_requested"] = 2; r["shm_layout_supported"] = 1;
            r["workload"] = m.Source.ToString(); r["status"] = m.Status;
            r["worker"] = m.Worker; r["fault"] = m.Fault;
            r["last_worker_refusal"] = m.LastRefusal;
            r["age_ms"] = m.Latest == null ? (object)null : Observatory.Now-m.Last;
            r["component_age_ms"] = m.CheckedAt==0 ? (object)null : Observatory.Now-m.CheckedAt;
            r["portable_check"] = validationHealthy ? "prior check passed" : "unconfirmed";
            r["cut"] = privacyCut; r["barrier"] = engine != null && applyBarrier;
            r["policy"] = outputPolicy.ToString(); r["delay_ms"] = CleanOutputHost.VideoDelayMs;
            r["selected_width"] = Observatory.Number(width,16384);
            r["selected_height"] = Observatory.Number(height,16384);
            r["selected_fps"] = Observatory.Number(fps,2000);
            r["compositor_requested"] = Observatory.Token(compositorMode,"auto","full","roi");
            r["program_voice_mute"] = VoiceProgramMutedEffective;
            var t = voiceTelemetry;
            double age = t==null ? -1 : (DateTime.UtcNow-t.ReceivedUtc).TotalSeconds;
            bool fresh = t!=null && age>=0 && age<=2;
            r["voice_host"] = t==null ? "unavailable" : !fresh ? "stale" : t.Running ? "running" : "idle";
            if (fresh) {
                r["neural"] = Observatory.Token(t.NeuralState,"inactive","starting","loading","ready","failed","stopped","restarting");
                r["prewarm"] = Observatory.Token(t.PrewarmState,"none","loading","ready","failed","stopped");
                r["monitor_muted"] = t.MonitorMuted; r["ambient_enabled"] = t.AmbientEnabled;
                r["ambient_open"] = t.AmbientOpen; r["voice_latency_ms"] = Observatory.Number(t.VoiceLatencyMs,60000);
            }
            r["render_state"] = renderInstalling ? "installing" : renderActiveId!=null ? "active" : renderBusy ? "busy" : "idle";
            Tuple<long,long> progress;
            if (renderActiveId!=null && renderLive.TryGetValue(renderActiveId,out progress)) {
                r["render_committed"] = Observatory.Number(progress.Item1,Int32.MaxValue);
                r["render_frames"] = Observatory.Number(progress.Item2,Int32.MaxValue);
            }
            return r;
        }
        private void ObserveMetrics(Row row, object workerSeconds, double wireSeconds, long now, string workerState)
        {
            try {
                var facts = SurfaceFacts();
                // Clear() can retire the preview reason before this merge. The packet still
                // identifies the worker's refusal, independently of what a surface held.
                facts["reason"] = Observatory.Refusal(workerState);
                monitor.Sample(row,workerSeconds,wireSeconds,facts,(long)(now*(1000.0/Stopwatch.Frequency)));
            }
            catch (Exception) { monitor.Failed(); }
        }
        private void DrawDeveloperMode()
        {
            TextBlock(monitor == null ? "Developer Mode  ·  Off" : "Developer Mode  ·  On for this session",Ui.Rupture);
            TextBlock("Inspect local performance, runtime and output protection. Save reports only by choice. Turning off clears the history.",Ui.Muted);
            Add(monitor == null ? "Enable Developer Mode" : "Open Observatory",OpenObservatory);
            if (monitor != null) Add("Turn off Developer Mode",DisableObservatory);
        }
        private void EnableMonitor()
        {
            if (monitor != null) return;
            CloseDraft();
            monitor = new Observatory();
            if (engine != null) monitor.Begin(Workload(),privacyCut,applyBarrier);
            else monitor.Gates(privacyCut,false);
            ComponentSnapshot(monitor);
        }
        private void OpenObservatory()
        {
            try {
                EnableMonitor();
                if (page=="Settings") Navigate("Settings");
                if (observatoryWindow == null || observatoryWindow.IsDisposed) {
                    observatoryWindow = new ObservatoryWindow(this);
                    observatoryWindow.FormClosed += delegate { observatoryWindow = null; };
                    observatoryWindow.Show(this);
                } else { observatoryWindow.Show(); observatoryWindow.Activate(); }
            } catch (Exception) { DisableObservatory(); SetStatus("Observatory unavailable. Developer Mode is off.",true); }
        }
        private void CloseDraft()
        {
            if (supportPreview!=null) supportPreview.Close();
            supportPreview = null;
        }
        private void DisableObservatory()
        {
            monitor = null;
            CloseDraft();
            if (observatoryWindow!=null) observatoryWindow.Close();
            observatoryWindow = null;
            if (!closing && page=="Settings") Navigate("Settings");
        }
        private void PreviewSupport()
        {
            if (supportPreview!=null) { supportPreview.Activate(); return; }
            try {
                var m = monitor;
                if (m==null) {
                    // Standard support is a single current observation. No pre-opt-in history.
                    m = new Observatory();
                    if (engine!=null) {
                        m.Begin(Workload(),privacyCut,applyBarrier);
                        long? qpc = Observatory.Get(metrics,"telemetry_qpc") as long?;
                        if (qpc.HasValue) {
                            long end = (long)(qpc.Value*(1000.0/Stopwatch.Frequency));
                            m.Origin = end;
                            m.Sample(metrics,null,null,SurfaceFacts(),end);
                        }
                    } else m.Gates(privacyCut,false);
                    ComponentSnapshot(m);
                }
                supportPreview = new ReportWindow(this,m);
                supportPreview.FormClosed += delegate { supportPreview = null; };
                supportPreview.Show(this);
            } catch (Exception) { SetStatus("Unable to prepare a safe report. Nothing was saved.",true); }
        }

        private class Instrument : FluxWindow
        {
            protected readonly Portal owner;
            protected readonly Panel body = new Panel { Dock=DockStyle.Fill, BackColor=Ui.Void };
            protected Instrument(Portal p, string title)
            {
                owner = p; Text = title; Font = Ui.Body;
                var area = Screen.FromControl(p).WorkingArea;
                MinimumSize = new Size(Math.Min(Ui.S(690),area.Width), Math.Min(Ui.S(520),area.Height));
                Size = new Size(Math.Min(Ui.S(940),area.Width), Math.Min(Ui.S(750),area.Height));
                StartPosition = FormStartPosition.Manual;
                Location = new Point(area.Left+(area.Width-Width)/2,area.Top+(area.Height-Height)/2);
                Controls.Add(body);
            }
            protected override bool ProcessCmdKey(ref Message msg, Keys key)
            {
                if (key == (Keys.Control|Keys.M)) { owner.TogglePrivacyCut(); return true; }
                if (key == Keys.Escape) { Close(); return true; }
                return base.ProcessCmdKey(ref msg,key);
            }
            protected static Label Caption(string name, Font font, Color color)
            {
                return new Label { Font=font, ForeColor=color, Text=name, UseMnemonic=false, Dock=DockStyle.Fill,
                    TextAlign=ContentAlignment.MiddleLeft, Margin=new Padding(Ui.S(10),0,Ui.S(6),0), AutoEllipsis=true };
            }
            protected static FluxButton Button(string name, int size, Action a)
            {
                var b = ActionButton(name,a,Ui.S(size));
                b.Height=Ui.S(34); b.Margin=new Padding(0,0,Ui.S(5),0); b.AccessibleName=name;
                return b;
            }
            protected static FluxDropdown Choices(string name,int size, params string[] choices)
            {
                var d = new FluxDropdown { AccessibleName=name, Width=Ui.S(size), Height=Ui.S(34) };
                d.Items.AddRange(choices); d.SelectedIndex=0; return d;
            }
            protected static FlowLayoutPanel Bar(params Control[] items)
            {
                var bar = new FlowLayoutPanel { Dock=DockStyle.Top, AutoSize=true, AutoSizeMode=AutoSizeMode.GrowAndShrink,
                    Padding=new Padding(Ui.S(8),Ui.S(6),Ui.S(6),Ui.S(6)),BackColor=Ui.Alloy };
                bar.Controls.AddRange(items); return bar;
            }
            protected static FluxTextBox Document(string name)
            {
                return new FluxTextBox { Dock=DockStyle.Fill, ReadOnly=true, Multiline=true, ScrollBars=ScrollBars.None,
                    MaxLength=300000, BorderStyle=BorderStyle.None, BackColor=Ui.Void, ForeColor=Ui.Spectral, Font=Ui.Mono,
                    AccessibleName=name, HideSelection=false };
            }
        }

        private sealed class ObservatoryWindow : Instrument
        {
            readonly Observatory m;
            readonly Timer pulse = new Timer { Interval=1000 };
            readonly Label state = Caption("",Ui.BodyStrong,Ui.Cyan);
            readonly Label headline = Caption("",Ui.BodyStrong,Ui.Spectral);
            readonly Label action = Caption("",Ui.Small,Ui.Muted);
            readonly FluxScrollView list = new FluxScrollView { Dock=DockStyle.Fill, AccessibleName="Measurements" };
            readonly Sparkline trend = new Sparkline(30) { Minimum=0, Height=Ui.S(34), AccessibleName="Recent unique Clean paint rate", EmptyText="Waiting for two consecutive Clean paint windows" };
            readonly Panel trendBand = new Panel { Dock=DockStyle.Top, Height=Ui.S(38), BackColor=Ui.Alloy };
            int trendId;
            long trendOrigin;
            readonly List<Label[]> lines = new List<Label[]>();
            readonly FluxButton[] tabs = new FluxButton[4];
            readonly FluxTextBox log = Document("Filtered events in relative seconds");
            readonly FluxTextBox search = new FluxTextBox { Width=Ui.S(150), Font=Ui.Body, BackColor=Ui.Carbon, ForeColor=Ui.Spectral,
                BorderStyle=BorderStyle.FixedSingle, AccessibleName="Find event", CueBanner="Find event" };
            readonly FluxDropdown group=Choices("Subsystem",130,"All sources","Integrity","Worker","Transport","Monitor");
            readonly FluxDropdown severity=Choices("Severity",120,"All levels","Info","Warning","Error");
            readonly FlowLayoutPanel filters;
            readonly FluxButton refresh;
            int pageIndex, line;
            internal ObservatoryWindow(Portal p) : base(p,"FLUXFORM   /   Observatory")
            {
                m=p.monitor;
                string[] labels={"Overview","Runtime","Events","Integrity"};
                for (int i=0;i<tabs.Length;i++) { int index=i; tabs[i]=Button(labels[i],105,()=>SelectPage(index)); }
                var report=Button("Review report",148,p.PreviewSupport);
                report.Kind=FluxButtonKind.Primary;
                refresh=Button("Refresh files",132,()=> { p.ComponentSnapshot(m); UpdateView(); });
                var footer=Bar(report,Button("Turn off Developer Mode",224,p.DisableObservatory),refresh);
                footer.Dock=DockStyle.Bottom;
                filters=Bar(group,severity,new FluxInputWell(search),Button("Copy selection",148,delegate {
                    if (log.SelectionLength>0) try { Clipboard.SetText(log.SelectedText); } catch (Exception) { action.Text="Clipboard unavailable."; }
                }));
                search.TextChanged += delegate { log.DeselectAll(); UpdateLog(); };
                group.SelectedIndexChanged += delegate { log.DeselectAll(); UpdateLog(); };
                severity.SelectedIndexChanged += delegate { log.DeselectAll(); UpdateLog(); };
                var banner = new TableLayoutPanel { Dock=DockStyle.Top,Height=Ui.S(114),BackColor=Ui.Carbon,RowCount=3,ColumnCount=1,
                    Padding=new Padding(Ui.S(6),Ui.S(4),Ui.S(6),Ui.S(5)) };
                banner.RowStyles.Add(new RowStyle(SizeType.Absolute,Ui.S(27)));
                banner.RowStyles.Add(new RowStyle(SizeType.Absolute,Ui.S(44)));
                banner.RowStyles.Add(new RowStyle(SizeType.Percent,100));
                banner.Controls.Add(state,0,0); banner.Controls.Add(headline,0,1); banner.Controls.Add(action,0,2);
                list.SizeChanged += delegate { FitRows(); };
                trend.Dock=DockStyle.Fill;
                var legend=Caption("Clean paints  /  FPS",Ui.SmallStrong,Ui.Cyan);
                legend.Dock=DockStyle.Left; legend.Width=Ui.S(156); legend.Padding=new Padding(Ui.S(16),0,0,0);
                trendBand.Controls.Add(trend); trendBand.Controls.Add(legend);
                body.Controls.Add(list); body.Controls.Add(new FluxInputWell(log) { Dock=DockStyle.Fill });
                body.Controls.Add(trendBand); body.Controls.Add(filters);
                body.Controls.Add(banner); body.Controls.Add(Bar(tabs)); body.Controls.Add(footer);
                pulse.Tick += delegate { if (Visible && WindowState!=FormWindowState.Minimized) UpdateView(); };
                VisibleChanged += delegate { pulse.Enabled=Visible && !IsDisposed; };
                SelectPage(0);
            }
            protected override void Dispose(bool disposing)
            {
                if (disposing) { pulse.Stop(); pulse.Dispose(); }
                base.Dispose(disposing);
            }
            internal void SelectPage(int n)
            {
                log.DeselectAll();
                pageIndex=n;
                for (int i=0;i<tabs.Length;i++) tabs[i].Kind=i==n ? FluxButtonKind.Primary : FluxButtonKind.Secondary;
                filters.Visible=log.Parent.Visible=n>=2; group.Visible=n==2;
                list.Visible=n<2; refresh.Visible=n==1;
                list.ResetScroll();
                UpdateView();
            }
            protected override bool ProcessCmdKey(ref Message msg, Keys key)
            {
                if (pageIndex<2 && (key==Keys.PageDown || key==Keys.PageUp)) {
                    list.ScrollBy((key==Keys.PageDown ? 1 : -1)*list.Height*4/5); return true;
                }
                return base.ProcessCmdKey(ref msg,key);
            }
            void FitRows()
            {
                bool compact=list.ContentWidth<Ui.S(805);
                foreach (var cells in lines) {
                    var row=(TableLayoutPanel)cells[0].Parent;
                    row.Width=list.ContentWidth;
                    row.Height=Ui.S(compact ? 84 : 49);
                    if (row.RowCount==(compact ? 3 : 2)) continue;
                    row.SuspendLayout();
                    row.Controls.Clear();
                    row.RowStyles.Clear(); row.RowCount=compact ? 3 : 2;
                    row.RowStyles.Add(new RowStyle(SizeType.Absolute,Ui.S(22)));
                    if (compact) row.RowStyles.Add(new RowStyle(SizeType.Absolute,Ui.S(24)));
                    row.RowStyles.Add(new RowStyle(SizeType.Percent,100));
                    row.Controls.Add(cells[0],0,0);
                    row.Controls.Add(cells[1],compact ? 0 : 1,compact ? 1 : 0);
                    row.Controls.Add(cells[2],0,compact ? 2 : 1);
                    row.SetColumnSpan(cells[0],compact ? 2 : 1);
                    row.SetColumnSpan(cells[1],compact ? 2 : 1);
                    row.SetColumnSpan(cells[2],2);
                    row.ResumeLayout();
                }
                list.FitContent();
            }
            void ShowLine(string title,string value,string note)
            {
                if (line>=lines.Count) {
                    var panel=new TableLayoutPanel { Width=list.ContentWidth, Margin=Padding.Empty, Height=Ui.S(49), ColumnCount=2, RowCount=2,
                        BackColor=line%2==0 ? Ui.Void : Ui.Obsidian, Padding=new Padding(Ui.S(6),Ui.S(3),Ui.S(6),Ui.S(3)) };
                    panel.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,42)); panel.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,58));
                    panel.RowStyles.Add(new RowStyle(SizeType.Percent,55)); panel.RowStyles.Add(new RowStyle(SizeType.Percent,45));
                    var cells=new[]{Caption("",Ui.BodyStrong,Ui.Spectral),Caption("",Ui.BodyStrong,Ui.Rupture),Caption("",Ui.Small,Ui.Muted)};
                    panel.Controls.Add(cells[0],0,0); panel.Controls.Add(cells[1],1,0); panel.Controls.Add(cells[2],0,1);
                    panel.SetColumnSpan(cells[2],2); list.Content.Controls.Add(panel); lines.Add(cells); FitRows();
                }
                Label[] row=lines[line++];
                row[0].Text=title; row[1].Text=value; row[2].Text=note; row[0].Parent.Visible=true;
            }
            void UpdateLog()
            {
                if (pageIndex<2) return;
                string filter=search.Text.Trim();
                var entries=m.Events.AsEnumerable().Reverse().Where(e=>
                    (pageIndex==3 ? e.Group=="Integrity" || e.Group=="Worker" || e.Group=="Transport" :
                        group.SelectedIndex==0 || Equals(group.SelectedItem,e.Group)) &&
                    (severity.SelectedIndex==0 || Equals(severity.SelectedItem,e.Level)) &&
                    e.Label.IndexOf(filter,StringComparison.OrdinalIgnoreCase)>=0);
                string text=String.Join("\r\n",entries.Select(e=>e.Label));
                if (text.Length==0) text="  No matching events in this session.";
                if (log.Text!=text && log.SelectionLength==0) log.Text=text;
            }
            internal void UpdateView()
            {
                try {
                    Row live=owner.CurrentFacts(m), w=m.Latest;
                    Func<string,string> v=k=>Observatory.F(Observatory.Get(w,k));
                    Func<string,string> l=k=>Observatory.F(Observatory.Get(live,k));
                    Func<string,string> c=k=>Observatory.F(Observatory.Get(m.Components,k));
                    var issue=m.Findings(live,m.Windows).FirstOrDefault();
                    state.Text=m.Status+"    /    "+m.Source.ToString().Replace('_',' ')+"    /    W"+m.Worker+
                        (w==null ? "" : "    /    "+((Observatory.Now-m.Last)/1000.0).ToString("0.0")+" s ago")+
                        "    /    "+(m.Cut ? "CUT" : m.Barrier ? "APPLY BARRIER" : "Clean "+l("clean_route"));
                    state.ForeColor=m.Cut || m.Fault || m.Stale ? Ui.Warning : Ui.Cyan;
                    headline.Text=issue!=null ? issue["confidence"]+"   /   "+issue["detail"] :
                        !m.Running ? "Local observation only. Start a session in Studio to collect new windows." :
                        w==null ? "Waiting for the first worker summary." :
                        m.Source==Observatory.Work.synthetic_demo ? "Synthetic demo · model and camera rates are unavailable." :
                        w["capture_negotiated"]==null ? "Negotiated FPS unavailable. Capture shortfall cannot be assessed." :
                        "No sustained problem identified from eligible windows.";
                    action.Text=issue==null ? "— means unavailable or inactive. Receiver display and verified program FPS are unmeasured." :
                        issue["action"]+"   ·   "+issue["evidence"];
                    trendBand.Visible = pageIndex==0 && w!=null && w["clean_paint_unique_fps"]!=null;
                    if (trendOrigin!=m.Origin || trendId!=m.Sequence) {
                        if (trendOrigin!=m.Origin) log.Clear();
                        if (trendOrigin!=m.Origin || trendId+1!=m.Sequence || w==null || true.Equals(w["partial"]) ||
                            w["clean_paint_unique_fps"]==null) trend.ClearSamples();
                        if (w!=null) trend.Add((double?)w["clean_paint_unique_fps"]);
                        trendId=m.Sequence; trendOrigin=m.Origin;
                    }
                    if (pageIndex>=2) {
                        if (pageIndex==3) action.Text="Studio "+l("studio_route")+"   /   Clean "+l("clean_route")+"   /   Last sample "+l("last_worker_refusal")+"   /   "+l("policy")+"   /   Delay "+l("delay_ms")+" ms";
                        UpdateLog(); return;
                    }
                    line=0; list.Content.SuspendLayout();
                    if (pageIndex==0) {
                        ShowLine("Camera  ·  FPS",v("capture_requested")+" requested   /   "+v("capture_negotiated")+" negotiated   /   "+v("capture_interval")+" observed",
                            "Observed arrivals use the worker interval. Session average "+v("capture")+" FPS.");
                        ShowLine("Unique transforms",v("transformed_fps")+" FPS     /     "+v("sent")+" primary sends/s",
                            m.Source==Observatory.Work.synthetic_demo ? "Demo publishes "+v("demo_sent_fps")+"/s. No model throughput." :
                            "Unique source sequences before final checks. Model executions are unavailable.");
                        ShowLine("Studio  ·  FPS",v("studio_accepted_fps")+" accepted   /   "+v("studio_paint_unique_fps")+" unique paints   /   "+v("studio_paint_held_fps")+" held",
                            l("studio_route")+"   ·   "+v("studio_repeat_fps")+" repeated paints/s. Metadata alone can be accepted.");
                        ShowLine("Clean window  ·  FPS",v("clean_accepted_fps")+" accepted   /   "+v("clean_paint_unique_fps")+" unique paints   /   "+v("clean_paint_held_fps")+" held",
                            l("clean_route")+"   ·   "+v("clean_repeat_fps")+" repeated paints/s. Configured delay "+l("delay_ms")+" ms.");
                        ShowLine("Program output",l("policy")+"   /   Frame present "+l("program_frame")+"   /   Virtual camera "+l("virtual_camera"),
                            "Voice mute "+l("program_voice_mute")+"   ·   Comparison "+l("comparison")+"   ·   Receiver status unknown.");
                        ShowLine("Software age  ·  p95",v("display_age_p95_ms")+" ms Studio acceptance   /   "+v("clean_paint_age_p95_ms")+" ms Clean paint",
                            "Clean application "+v("clean_present_age_p95_ms")+" ms. Studio paint age unavailable.");
                        ShowLine("Transport  ·  packets/s",v("wire_received_fps")+" received   /   "+v("wire_accepted_fps")+" accepted",
                            "Includes references. Worker sent "+v("split_reference_fps")+" references/s and "+v("live_camera_fps")+" passthrough/s.");
                        ShowLine("Transport exceptions",v("wire_invalid")+" invalid   /   "+v("wire_expired")+" expired   /   "+v("wire_overwritten")+" overwritten",
                            "Wire window. Overwrites include preview replacement. SHM indicator "+v("shm_drops")+" may double count.");
                        ShowLine("Host processing  ·  p95",v("processing_p95")+" ms   /   Input age "+v("input_age_p95")+" ms",
                            "Windowed host time overlaps GPU work. Input age rolls independently.");
                        ShowLine("Native intervals",v("worker_s")+" s worker   /   "+v("wire_s")+" s wire   /   "+v("ui_s")+" s UI",
                            "Latest observed window. Partial after start, gaps or worker changes. Never add spans.");
                    } else {
                        ShowLine("FLUXFORM "+Version,"Launch-ahead build   /   Worker "+m.Worker,"Stream v2 requested. SHM v1 supported. Portable runtime "+l("portable_check")+".");
                        ShowLine("Camera selection",l("selected_width")+" × "+l("selected_height")+" at "+l("selected_fps")+" FPS",
                            "Reported "+v("capture_width")+" × "+v("capture_height")+"   ·   "+v("backend")+"   ·   "+v("format")+"   ·   "+v("capture_state"));
                        ShowLine("Transport and scheduling",v("transport")+"   /   Overlap "+v("overlap"),"Compositor "+l("compositor_requested")+" requested   ·   "+v("composite")+" effective.");
                        ShowLine("Revision",v("requested_revision")+" requested   /   "+v("applied_revision_csharp")+" ACK   /   "+v("applied_revision")+" worker",
                            "Avatar generation "+v("expected_avatar_generation")+" expected   ·   "+v("avatar_generation")+" observed. An ACK does not prove paint.");
                        ShowLine("Model files",c("core_models")+"   /   "+c("restoration"),"Restoration provider "+v("provider")+"   ·   Presence checks cannot prove loading.");
                        ShowLine("GPU  ·  device-wide",v("gpu_percent")+" %   /   "+v("gpu_vram_used_mib")+" MiB used","Driver and CUDA readiness unavailable here. Utilization includes other processes.");
                        ShowLine("CPU  ·  busy cores",v("gui_cpu_cores")+" shell   /   "+v("worker_cpu_cores")+" worker","Working sets "+v("working_set_mib")+" and "+v("worker_working_set_mib")+" MiB respectively.");
                        ShowLine("Peer sharing",c("sharing"),"Review setup and release metadata in Components. Uploads off is a preference.");
                        ShowLine("Virtual camera",c("vcam"),"Sink "+l("virtual_camera")+"   ·   Registration and receiver display require separate checks.");
                        ShowLine("Voice conversion",c("voice")+"   /   "+l("voice_host")+"   /   Neural "+l("neural"),
                            "Prewarm "+l("prewarm")+"   ·   Program mute "+l("program_voice_mute")+"   ·   Ambient open "+l("ambient_open")+"   ·   "+l("voice_latency_ms")+" ms");
                        ShowLine("Render Studio",c("render")+"   /   "+l("render_state"),"Committed frames "+l("render_committed")+" of "+l("render_frames")+".");
                        ShowLine("Observation history",m.Windows.Count+" windows   /   "+m.Events.Count+" events   /   "+m.Evictions+" evicted",
                            "File check "+l("component_age_ms")+" ms ago. "+m.Gaps+" gaps, "+m.Errors+" adapter errors. Refresh after repairs.");
                    }
                    for (int i=line;i<lines.Count;i++) lines[i][0].Parent.Visible=false;
                } catch (Exception) { m.Failed(); headline.Text="Observation unavailable. Studio continues independently."; }
                finally { list.Content.ResumeLayout(); list.FitContent(); }
            }
        }

        private sealed class ReportWindow : Instrument
        {
            readonly Observatory source;
            readonly FluxTextBox text=Document("Frozen support report");
            readonly FluxDropdown range=Choices("Interval",142,"Last 15 s","Last 60 s","Last 120 s");
            readonly FluxToggleRow events=new FluxToggleRow { Text="Events",Width=Ui.S(118),Checked=true };
            readonly FluxToggleRow resources=new FluxToggleRow { Text="Resources",Width=Ui.S(144) };
            readonly Label note=Caption("",Ui.Small,Ui.Cyan);
            readonly FluxButton json,markdown,copy,save;
            Observatory.Draft draft;
            bool asJson;
            internal ReportWindow(Portal p, Observatory m) : base(p,"FLUXFORM   /   Review local support report")
            {
                source=m;
                json=Button("JSON",84,()=>ShowFormat(true));
                markdown=Button("Markdown",120,()=>ShowFormat(false));
                save=Button("Save file",124,Save);
                save.Kind=FluxButtonKind.Primary;
                copy=Button("Copy",88,delegate {
                    if (draft==null) return;
                    try { Clipboard.SetText(asJson ? draft.Json : draft.Markdown); note.Text="Copied the reviewed text."; }
                    catch (Exception) { note.Text="Clipboard unavailable."; }
                });
                var bottom=Bar(markdown,json,copy,save,Button("Close",90,Close));
                bottom.Dock=DockStyle.Bottom;
                note.Dock=DockStyle.Top; note.Height=Ui.S(44);
                var privacy=Caption("Excludes personal data, paths, media and raw logs. Clipboard history and synced folders may share copies.",Ui.Small,Ui.Muted);
                privacy.Dock=DockStyle.Bottom; privacy.Height=Ui.S(44);
                body.Controls.Add(new FluxInputWell(text) { Dock=DockStyle.Fill }); body.Controls.Add(note);
                body.Controls.Add(Bar(range,events,resources,Button("Refresh preview",158,Freeze)));
                body.Controls.Add(privacy); body.Controls.Add(bottom);
                range.SelectedIndexChanged+=delegate { Freeze(); };
                events.Switch.CheckedChanged+=delegate { Freeze(); };
                resources.Switch.CheckedChanged+=delegate { Freeze(); };
                Freeze();
            }
            void Freeze()
            {
                draft=null;
                try {
                    draft=source.Freeze(owner.CurrentFacts(source),new[]{15,60,120}[range.SelectedIndex],events.Checked,resources.Checked);
                } catch (Exception) { source.Failed(); }
                ShowFormat(asJson);
            }
            internal bool MatchesDraft(bool chooseJson)
            {
                ShowFormat(chooseJson);
                return draft!=null && text.Text==(chooseJson ? draft.Json : draft.Markdown);
            }
            void ShowFormat(bool chooseJson)
            {
                asJson=chooseJson; json.Kind=chooseJson ? FluxButtonKind.Primary : FluxButtonKind.Secondary;
                markdown.Kind=chooseJson ? FluxButtonKind.Secondary : FluxButtonKind.Primary;
                save.Enabled=copy.Enabled=draft!=null;
                string preview=draft==null ? "" : chooseJson ? draft.Json : draft.Markdown;
                text.Text=preview;
                if (!String.Equals(text.Text,preview,StringComparison.Ordinal)) {
                    text.Clear(); draft=null; save.Enabled=copy.Enabled=false;
                }
                note.Text=draft==null ? "Report unavailable. Nothing saved." :
                    "Frozen · "+draft.Bytes+" bytes across both formats. "+(owner.monitor==null ? "Developer Mode off. One observation only." :
                    "Only the displayed format will be saved. Check Coverage for gaps and omissions.");
            }
            void Save()
            {
                if (draft==null) return;
                string extension=asJson ? ".json" : ".md";
                using (var dialog=new FluxPathDialog(FluxPathDialog.Purpose.Save) {
                    InitialDirectory=Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                    Title="Save a new local report", Filter=asJson ? "JSON|*.json" : "Markdown|*.md",
                    FileName="fluxform-support"+extension, DefaultExt=extension.Substring(1) }) {
                    if (dialog.ShowDialog(this)!=DialogResult.OK || IsDisposed || draft==null) return;
                    try {
                        string path=Path.GetFullPath(dialog.FileName);
                        if (!path.EndsWith(extension,StringComparison.OrdinalIgnoreCase) || File.Exists(path) ||
                            path.StartsWith(@"\\") || path.Substring(2).Contains(":") ||
                            path.StartsWith(Path.GetFullPath(owner.root).TrimEnd('\\')+"\\",StringComparison.OrdinalIgnoreCase)) {
                            note.Text="Choose a new local "+extension+" file outside the app folder."; return;
                        }
                        draft.Save(path,asJson); note.Text="Saved the reviewed file locally.";
                    } catch (Exception) { note.Text="Save failed. Choose a writable folder and a new filename."; }
                }
            }
        }
    }
}
