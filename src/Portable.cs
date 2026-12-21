using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using System.Windows.Forms;

namespace Fluxform
{
    internal sealed partial class Portal
    {
        private bool startupValidationStarted, validationHealthy;
        private string lastPortableReport = "Portable validation has not run yet.";

        private string DefaultPythonPath() { return Path.Combine(root, "runtime", "python.exe"); }
        private string DefaultSourcePath() { return Path.Combine(root, "vendor", "dot", "src", "dot"); }
        private string DefaultRc3Path() { return Path.Combine(root, "vendor", "fluxrefine", "rc3"); }

        private void ResetPortableDefaults()
        {
            python = DefaultPythonPath();
            source = DefaultSourcePath();
            rc3 = DefaultRc3Path();
            RuntimeChanged();
        }

        private async void RunStartupValidation()
        {
            if (startupValidationStarted) return;
            startupValidationStarted = true;
            ScheduleFirstTransformationOnboarding();
            BeginAutomaticUpdateCheck();
            bool healthy = await ValidatePortable(false, false);
            if (!healthy)
            {
                ScheduleFirstTransformationOnboarding();
                return;
            }
            string introductory = IntroductoryFacePath();
            if (avatar == null && File.Exists(introductory))
            {
                avatar = introductory;
                Remember();
            }
            if (automaticDiscovery || string.IsNullOrEmpty(lastCameraId)) Query(false);
            ScheduleFirstTransformationOnboarding();
        }

        private static string Field(Dictionary<string, object> row, string name)
        {
            object value;
            return row != null && row.TryGetValue(name, out value) && value != null ? Convert.ToString(value) : "";
        }

        private static bool BoolField(Dictionary<string, object> row, string name)
        {
            object value;
            if (row == null || !row.TryGetValue(name, out value) || value == null) return false;
            if (value is bool) return (bool)value;
            bool result;
            return bool.TryParse(Convert.ToString(value), out result) && result;
        }

        private static string SummaryStatus(Dictionary<string, object> report)
        {
            object summaryObj;
            if (report == null || !report.TryGetValue("summary", out summaryObj)) return "failed";
            var summary = summaryObj as Dictionary<string, object>;
            return summary == null ? "failed" : Field(summary, "status");
        }

        private static string FormatPortableReport(Dictionary<string, object> report, string probeSummary)
        {
            var text = new StringBuilder();
            if (report == null) return "The portable runtime did not return a diagnostic report.";
            text.AppendLine("FLUXFORM portable runtime report");
            text.AppendLine("Build: " + Field(report, "build_id"));
            text.AppendLine("Generated UTC: " + Field(report, "generated_utc"));
            text.AppendLine("Overall: " + SummaryStatus(report).Replace('_', ' ').ToUpperInvariant());
            if (!string.IsNullOrEmpty(probeSummary)) text.AppendLine("Inference probe: " + probeSummary);
            object reportPath;
            if (report.TryGetValue("report_text", out reportPath) && reportPath != null)
                text.AppendLine("Saved report: " + Convert.ToString(reportPath));
            object checkObj;
            if (report.TryGetValue("checks", out checkObj) && checkObj is IEnumerable)
            {
                text.AppendLine();
                foreach (object item in (IEnumerable)checkObj)
                {
                    var row = item as Dictionary<string, object>;
                    if (row == null) continue;
                    text.AppendLine("[" + Field(row, "status").ToUpperInvariant() + "] " + Field(row, "name"));
                    string detail = Field(row, "detail");
                    if (!string.IsNullOrEmpty(detail)) text.AppendLine("  " + detail.Replace("\n", "\r\n  "));
                    string action = Field(row, "remediation");
                    if (!string.IsNullOrEmpty(action)) text.AppendLine("  Action: " + action);
                }
            }
            object repairObj;
            var repair = report.TryGetValue("repair", out repairObj) ? repairObj as Dictionary<string, object> : null;
            if (repair != null && BoolField(repair, "attempted"))
            {
                text.AppendLine();
                text.AppendLine("Repair actions:");
                object actions;
                if (repair.TryGetValue("actions", out actions) && actions is IEnumerable)
                    foreach (object action in (IEnumerable)actions) text.AppendLine("  - " + Convert.ToString(action));
                object broken;
                if (repair.TryGetValue("irreparable", out broken) && broken is IEnumerable)
                {
                    text.AppendLine("Requires re-extraction:");
                    foreach (object item in (IEnumerable)broken) text.AppendLine("  - " + Convert.ToString(item));
                }
            }
            return text.ToString();
        }

        private static string Sha256File(string path)
        {
            using (var hash = SHA256.Create())
            using (var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
            {
                byte[] bytes = hash.ComputeHash(stream);
                return BitConverter.ToString(bytes).Replace("-", "").ToLowerInvariant();
            }
        }

        private void WriteInferenceStamp(Dictionary<string, object> report, Dictionary<string, object> probeData)
        {
            try
            {
                string folder = Path.Combine(root, "diagnostics");
                Directory.CreateDirectory(folder);
                var artifact = new Dictionary<string, object> { { "tree", root } };
                string inputManifest = Path.Combine(root, "engine", "build-input-manifest.json");
                string fileManifest = Path.Combine(root, "engine", "file-manifest.json");
                if (File.Exists(inputManifest)) artifact["build_input_manifest_sha256"] = Sha256File(inputManifest);
                if (File.Exists(fileManifest)) artifact["file_manifest_sha256"] = Sha256File(fileManifest);
                var values = new Dictionary<string, object> {
                    { "schema_version", 2 },
                    { "build_id", Field(report, "build_id") },
                    { "validated_utc", DateTime.UtcNow.ToString("o") },
                    { "device", Field(probeData, "device") },
                    { "restoration_provider", Field(probeData, "restoration_provider") },
                    { "restoration_degraded", Field(probeData, "restoration_degraded") },
                    { "gpen_route", Field(probeData, "gpen_route") },
                    { "verifier", new Dictionary<string, object> {
                        { "script", "FLUXFORM.exe portable probe" },
                        { "kind", "gui-startup-probe" }
                    } },
                    { "artifact", artifact }
                };
                File.WriteAllText(Path.Combine(folder, "inference-healthy.json"), new JavaScriptSerializer().Serialize(values));
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }

        private async Task<bool> ValidatePortable(bool interactive, bool forceProbe)
        {
            if (querying || engine != null) return false;
            querying = true;
            Clear(interactive ? "Validating portable runtime" : "Automatically validating portable runtime");
            Buttons();
            Navigate(page);
            bool healthy = false;
            string probeSummary = null;
            Dictionary<string, object> report = null;
            try
            {
                if (!File.Exists(python))
                    throw new FileNotFoundException("Private Python runtime is missing at " + python + ". Re-extract the complete ZIP or use a development override.");
                if (!Directory.Exists(source))
                    throw new DirectoryNotFoundException("Bundled DOT package is missing at " + source + ". Re-extract the complete ZIP.");
                if (!Directory.Exists(rc3))
                    throw new DirectoryNotFoundException("FLUXREFINE RC3 is missing at " + rc3 + ". Re-extract the complete ZIP.");

                var quick = OpenEngine("portable-check");
                probe = quick;
                var first = await Task.Run(() => WaitQuery(quick, 120000));
                if (first.Query == null) throw new InvalidOperationException(first.Error ?? "Portable validation returned no data.");
                report = first.Query;
                probe.Dispose();
                probe = null;

                bool failed = SummaryStatus(report) == "failed";
                if (!failed && (forceProbe || BoolField(report, "inference_probe_required")))
                {
                    Clear("Starting visual model validation");
                    var child = OpenEngine("engine-probe");
                    probe = child;
                    var snapshot = await Task.Run(() => WaitQuery(child, 90000));
                    if (snapshot.Query == null)
                        throw new InvalidOperationException(snapshot.Error ?? "Engine probe exited without confirming model initialization.");
                    var data = snapshot.Query;
                    probeSummary = Field(data, "state") + "; " + Field(data, "device") + "; restoration " +
                        Field(data, "restoration_provider") + (Field(data, "gpen_route") == "" ? "" : " (" + Field(data, "gpen_route") + ")");
                    WriteInferenceStamp(report, data);
                    probe.Dispose();
                    probe = null;
                }
                healthy = !failed;
                validationHealthy = healthy;
                lastPortableReport = FormatPortableReport(report, probeSummary);
                Clear(healthy ? "Portable runtime validated" : "Portable runtime validation failed", !healthy);
                if (interactive || !healthy) Details("Portable runtime diagnostics", lastPortableReport);
            }
            catch (Exception error)
            {
                validationHealthy = false;
                string detail = error.Message;
                if (probe != null && !string.IsNullOrEmpty(probe.DiagnosticTail()))
                    detail += "\r\n\r\nWorker diagnostics:\r\n" + probe.DiagnosticTail();
                lastPortableReport = detail;
                // Concise actionable presentation in the preview and status
                // bar; the full filesystem detail stays available through the
                // diagnostics dialog rather than truncating across the
                // persistent surfaces.
                string concise = error is FileNotFoundException || error is DirectoryNotFoundException
                    ? "Portable engine files are missing.  Re-extract the complete portable package."
                    : "Portable engine validation failed.";
                Clear(concise + "  Diagnostics are available in Settings.", true);
                if (interactive) Details("Portable runtime diagnostics", detail);
            }
            finally
            {
                if (probe != null) { probe.Dispose(); probe = null; }
                querying = false;
                if (!closing) { Buttons(); Navigate(page); }
            }
            return healthy;
        }

        private void ValidatePortableInteractive()
        {
            var ignored = ValidatePortable(true, true);
        }

        private async void RepairPortable()
        {
            if (querying || engine != null) return;
            querying = true;
            Clear("Repairing portable runtime");
            Buttons();
            Navigate(page);
            try
            {
                var child = OpenEngine("portable-repair");
                probe = child;
                var snapshot = await Task.Run(() => WaitQuery(child, 120000));
                if (snapshot.Query == null) throw new InvalidOperationException(snapshot.Error ?? "Portable repair returned no data.");
                var report = snapshot.Query;
                validationHealthy = SummaryStatus(report) != "failed";
                lastPortableReport = FormatPortableReport(report, null);
                Clear(validationHealthy ? "Portable repair completed" : "Portable repair incomplete", !validationHealthy);
                Details("Portable repair diagnostics", lastPortableReport);
            }
            catch (Exception error)
            {
                validationHealthy = false;
                Clear(error.Message, true);
                Details("Portable repair diagnostics", error.Message + (probe == null ? "" : "\r\n\r\n" + probe.DiagnosticTail()));
            }
            finally
            {
                if (probe != null) { probe.Dispose(); probe = null; }
                querying = false;
                if (!closing) { Buttons(); Navigate(page); }
            }
        }

        private void OpenDiagnostics()
        {
            string folder = Path.Combine(root, "diagnostics");
            Directory.CreateDirectory(folder);
            Process.Start(new ProcessStartInfo(folder) { UseShellExecute = true });
        }
    }
}
