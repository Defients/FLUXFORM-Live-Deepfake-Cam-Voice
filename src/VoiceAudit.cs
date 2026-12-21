using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using System.Web.Script.Serialization;

namespace Fluxform
{
    // Voice privacy audit log — a session-scoped, append-only JSON-lines
    // record of the events that decide what sound leaves the machine.
    //
    // What is recorded: lifecycle and routing decisions (conversion start,
    // stop, model selection), protection-state transitions (output mute,
    // privacy cut, ambient passthrough armed/released), and telemetry-observed
    // facts (the ambient gate opening or closing, worker restarts, conversion
    // failure). What is NEVER recorded: audio, PCM, transcriptions, levels of
    // speech content, or anything said into the microphone. This is an event
    // log, not a recording — it exists so the operator can reconstruct after
    // a stream exactly when raw room sound could have been on the wire.
    //
    // Files live under diagnostics/voice-audit/ beside the other session
    // diagnostics, one file per application session. The log is bounded two
    // ways: a per-file byte cap beyond which the session simply stops writing
    // (never throws into the product), and a retention cap that keeps only
    // the newest sessions — both mirroring the bounded diagnostic tails used
    // everywhere else in the shell. All write failures are swallowed by
    // design: auditing must never break the voice path it observes.
    internal static class VoiceAudit
    {
        private static readonly object sync = new object();
        private static readonly JavaScriptSerializer json = new JavaScriptSerializer();
        private static string directory;
        private static StreamWriter writer;
        private static long written;
        private static bool exhausted;
        private const long MaxBytes = 4L * 1024 * 1024;
        private const int KeepSessions = 40;
        private const int MaxFieldText = 240;

        // Configured once from the shell entry path. Until this runs the log
        // is inert — harnesses that redirect state roots still write into the
        // application tree's diagnostics folder, which is disposable build
        // output for them and real user data for consumers.
        private static string appVersion = "";
        public static void Configure(string root, string version)
        {
            lock (sync)
            {
                if (writer != null) return;
                directory = Path.Combine(root, "diagnostics", "voice-audit");
                appVersion = version ?? "";
            }
        }

        public static string DirectoryPath
        {
            get { lock (sync) return directory; }
        }

        private static string Clean(object value)
        {
            string text = value == null ? "" : Convert.ToString(value, CultureInfo.InvariantCulture);
            if (text.Length > MaxFieldText) text = text.Substring(0, MaxFieldText) + "…";
            return text.Replace("\r", " ").Replace("\n", " ");
        }

        // Alternating key/value pairs; keys must be stable lowercase snake_case
        // so the log stays machine-readable across versions.
        public static void Log(string eventName, params object[] fields)
        {
            try
            {
                lock (sync)
                {
                    if (directory == null || exhausted) return;
                    if (writer == null) Open();
                    if (writer == null) return;
                    var row = new Dictionary<string, object>();
                    row["t"] = DateTime.UtcNow.ToString("yyyy-MM-dd'T'HH:mm:ss.fff'Z'", CultureInfo.InvariantCulture);
                    row["ev"] = eventName;
                    if (fields != null)
                        for (int i = 0; i + 1 < fields.Length; i += 2)
                        {
                            string key = Clean(fields[i]);
                            if (key.Length == 0 || key.Length > 40) continue;
                            object value = fields[i + 1];
                            if (value is string) row[key] = Clean(value);
                            else row[key] = value;
                        }
                    string line = json.Serialize(row);
                    writer.WriteLine(line);
                    writer.Flush();
                    written += line.Length + 2;
                    if (written >= MaxBytes)
                    {
                        try
                        {
                            writer.WriteLine(json.Serialize(new Dictionary<string, object> {
                                { "t", DateTime.UtcNow.ToString("yyyy-MM-dd'T'HH:mm:ss.fff'Z'", CultureInfo.InvariantCulture) },
                                { "ev", "log_cap_reached" } }));
                            writer.Flush();
                        }
                        catch (Exception) { }
                        Close();
                        exhausted = true;
                    }
                }
            }
            catch (Exception) { /* audit never breaks the product it observes */ }
        }

        private static void Open()
        {
            try
            {
                Directory.CreateDirectory(directory);
                PruneSessions();
                string name = "voice-audit-" + DateTime.UtcNow.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture) +
                    "-" + System.Diagnostics.Process.GetCurrentProcess().Id.ToString(CultureInfo.InvariantCulture) + ".jsonl";
                // FileShare.Read: the operator (and validation) can inspect the
                // live session's log while it is still being written. Lines are
                // flushed individually, so readers never see partial rows.
                writer = new StreamWriter(new FileStream(Path.Combine(directory, name),
                    FileMode.Create, FileAccess.Write, FileShare.Read), Encoding.UTF8);
                written = 0;
                var header = new Dictionary<string, object> {
                    { "t", DateTime.UtcNow.ToString("yyyy-MM-dd'T'HH:mm:ss.fff'Z'", CultureInfo.InvariantCulture) },
                    { "ev", "log_opened" },
                    { "app", "FLUXFORM " + appVersion },
                    { "schema", 1 } };
                string line = json.Serialize(header);
                writer.WriteLine(line);
                writer.Flush();
                written += line.Length + 2;
            }
            catch (Exception)
            {
                try { if (writer != null) writer.Dispose(); } catch (Exception) { }
                writer = null;
            }
        }

        // Bounded retention: only files this feature itself wrote, recognized
        // by the exact naming pattern, are eligible — nothing user-authored in
        // the same folder is ever touched.
        private static void PruneSessions()
        {
            try
            {
                var files = new List<FileInfo>(new DirectoryInfo(directory).GetFiles("voice-audit-*.jsonl"));
                if (files.Count < KeepSessions) return;
                files.Sort(delegate(FileInfo a, FileInfo b) { return a.CreationTimeUtc.CompareTo(b.CreationTimeUtc); });
                int remove = files.Count - KeepSessions + 1;
                for (int i = 0; i < remove; i++)
                {
                    try { files[i].Delete(); }
                    catch (Exception) { }
                }
            }
            catch (Exception) { }
        }


        // Validation-only stress proof for retention and the per-file byte cap.
        // Runs in a caller-supplied disposable directory; the harness process
        // exits immediately afterwards, so replacing the session directory here
        // is intentional rather than a product-state mutation.
        public static Dictionary<string, object> StressTest(string root)
        {
            var result = new Dictionary<string, object>();
            lock (sync)
            {
                try { if (writer != null) writer.Dispose(); } catch (Exception) { }
                writer = null;
                exhausted = false;
                written = 0;
                directory = Path.Combine(root, "voice-audit-stress");
                Directory.CreateDirectory(directory);
                foreach (string old in Directory.GetFiles(directory)) File.Delete(old);
                for (int i = 0; i < 45; i++)
                {
                    string name = Path.Combine(directory, "voice-audit-20000101-0000" + i.ToString("00", CultureInfo.InvariantCulture) + "-" + i + ".jsonl");
                    File.WriteAllText(name, "{\"ev\":\"seeded\"}\n");
                    File.SetCreationTimeUtc(name, new DateTime(2000, 1, 1, 0, 0, i, DateTimeKind.Utc));
                }
                Log("retention_probe");
                var afterRetention = new DirectoryInfo(directory).GetFiles("voice-audit-*.jsonl");
                result["files_after_retention"] = afterRetention.Length;
                result["retention_expected_max"] = KeepSessions;
                long bytes = 0;
                foreach (var f in afterRetention) bytes += f.Length;
                result["bytes_after_retention"] = bytes;

                int writes = 0;
                while (!exhausted && writes < 40000)
                {
                    Log("cap_probe", "payload", new string('x', 160));
                    writes++;
                }
                Log("post_cap_probe", "payload", new string('x', 160));
                var files = new DirectoryInfo(directory).GetFiles("voice-audit-*.jsonl");
                FileInfo newest = null;
                foreach (var f in files) if (newest == null || f.CreationTimeUtc > newest.CreationTimeUtc) newest = f;
                long finalBytes = newest == null ? 0 : newest.Length;
                int lines = 0, badLines = 0;
                bool sawCap = false;
                if (newest != null)
                {
                    // Readers must use FileShare.ReadWrite because the writer holds FileShare.Read.
                    using (var fs = new FileStream(newest.FullName, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
                    using (var reader = new StreamReader(fs, Encoding.UTF8))
                    {
                        string line;
                        while ((line = reader.ReadLine()) != null)
                        {
                            lines++;
                            try
                            {
                                object row = json.DeserializeObject(line);
                                if (!(row is Dictionary<string, object>)) badLines++;
                                if (line.Contains("\"ev\":\"log_cap_reached\"") || line.Contains("log_cap_reached")) sawCap = true;
                            }
                            catch (Exception) { badLines++; }
                        }
                    }
                }
                result["cap_writes_attempted"] = writes;
                result["newest_file_bytes"] = finalBytes;
                result["cap_bytes"] = MaxBytes;
                result["lines_parsed"] = lines;
                result["bad_lines"] = badLines;
                result["saw_cap_marker"] = sawCap;
                result["exhausted"] = exhausted;
                result["files_final"] = files.Length;
                bool pass = afterRetention.Length <= KeepSessions && finalBytes <= MaxBytes + 512 && badLines == 0 && sawCap && exhausted;
                result["status"] = pass ? "passed" : "failed";
                return result;
            }
        }

        public static void Close()
        {
            lock (sync)
            {
                try { if (writer != null) writer.Dispose(); }
                catch (Exception) { }
                writer = null;
            }
        }
    }
}
