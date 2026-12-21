using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Web.Script.Serialization;

namespace Fluxform
{
    internal static class Profiles
    {
        // Control id lists are derived from the parameter registry — the
        // single source of truth shared with the Python engine.
        public static string[] Geometry { get { return Registry.Subsystem("neotrix_geometry"); } }
        public static string[] Look { get { return Registry.Subsystem("neotrix_complexion"); } }
        public static string[] Eyes
        {
            get { return Registry.Params.Where(p => p.Id.StartsWith("eye_fx_")).Select(p => p.Id).ToArray(); }
        }
        public static string[] Controls { get { return Registry.Params.Select(p => p.Id).ToArray(); } }

        public static Dictionary<string, object> Neutral()
        {
            return Registry.Params.ToDictionary(p => p.Id, p => p.Neutral, StringComparer.Ordinal);
        }

        public static int GetInt(Dictionary<string, object> values, string key)
        {
            return Convert.ToInt32(values[key], CultureInfo.InvariantCulture);
        }

        public static double GetDouble(Dictionary<string, object> values, string key)
        {
            return Convert.ToDouble(values[key], CultureInfo.InvariantCulture);
        }

        public static bool GetBool(Dictionary<string, object> values, string key)
        {
            return values[key] is bool && (bool)values[key];
        }

        public static string GetString(Dictionary<string, object> values, string key)
        {
            return Convert.ToString(values[key], CultureInfo.InvariantCulture);
        }

        public static object Get(Dictionary<string, object> values, string key)
        {
            object value;
            return values.TryGetValue(key, out value) ? value : Registry.Get(key).Neutral;
        }

        public static void Set(Dictionary<string, object> values, string key, object value)
        {
            values[key] = Registry.Get(key).Coerce(value);
        }

        public static Dictionary<string, object> Clone(Dictionary<string, object> values)
        {
            return new Dictionary<string, object>(values, StringComparer.Ordinal);
        }

        public static bool Equal(Dictionary<string, object> a, Dictionary<string, object> b)
        {
            foreach (var p in Registry.Params)
            {
                object av, bv;
                a.TryGetValue(p.Id, out av);
                b.TryGetValue(p.Id, out bv);
                if (!object.Equals(av ?? p.Neutral, bv ?? p.Neutral)) return false;
            }
            return true;
        }

        // ---------------- strict JSON ----------------

        // Minimal strict JSON reader: duplicate keys, trailing content,
        // malformed numbers and illegal escapes are hard errors.
        private sealed class JsonReader
        {
            private readonly string text;
            private int pos;

            private JsonReader(string text) { this.text = text; }

            public static object Read(string text)
            {
                var reader = new JsonReader(text);
                object value = reader.Value();
                reader.Space();
                if (reader.pos != text.Length)
                    reader.Fail("trailing content at character " + (reader.pos + 1));
                return value;
            }

            private void Fail(string message) { throw new FormatException("Invalid JSON: " + message + "."); }

            private void Space()
            {
                while (pos < text.Length && (text[pos] == ' ' || text[pos] == '\t' ||
                       text[pos] == '\r' || text[pos] == '\n')) pos++;
            }

            private char Next()
            {
                if (pos >= text.Length) Fail("unexpected end of input");
                return text[pos++];
            }

            private void Expect(char wanted)
            {
                char found = Next();
                if (found != wanted)
                    Fail("expected '" + wanted + "' at character " + pos);
            }

            private object Value()
            {
                Space();
                char c = Next();
                switch (c)
                {
                    case '{': return Object();
                    case '[': return Array();
                    case '"': pos--; return String();
                    case 't': Literal("rue"); return true;
                    case 'f': Literal("alse"); return false;
                    case 'n': Literal("ull"); return null;
                    default:
                        pos--;
                        return Number();
                }
            }

            private void Literal(string rest)
            {
                foreach (char c in rest)
                {
                    if (pos >= text.Length || text[pos] != c)
                        Fail("invalid literal at character " + (pos + 1));
                    pos++;
                }
            }

            private object Object()
            {
                var result = new Dictionary<string, object>(StringComparer.Ordinal);
                Space();
                if (pos < text.Length && text[pos] == '}') { pos++; return result; }
                while (true)
                {
                    Space();
                    string key = String();
                    Space();
                    Expect(':');
                    object value = Value();
                    if (result.ContainsKey(key))
                        Fail("duplicate member '" + key + "'");
                    result.Add(key, value);
                    Space();
                    char c = Next();
                    if (c == '}') return result;
                    if (c != ',') Fail("expected ',' or '}' at character " + pos);
                }
            }

            private object Array()
            {
                var result = new List<object>();
                Space();
                if (pos < text.Length && text[pos] == ']') { pos++; return result.ToArray(); }
                while (true)
                {
                    result.Add(Value());
                    Space();
                    char c = Next();
                    if (c == ']') return result.ToArray();
                    if (c != ',') Fail("expected ',' or ']' at character " + pos);
                }
            }

            private string String()
            {
                Expect('"');
                var value = new StringBuilder();
                while (true)
                {
                    char c = Next();
                    if (c == '"') return value.ToString();
                    if (c == '\\')
                    {
                        char esc = Next();
                        switch (esc)
                        {
                            case '"': case '\\': case '/': value.Append(esc); break;
                            case 'b': value.Append('\b'); break;
                            case 'f': value.Append('\f'); break;
                            case 'n': value.Append('\n'); break;
                            case 'r': value.Append('\r'); break;
                            case 't': value.Append('\t'); break;
                            case 'u':
                                if (pos + 4 > text.Length) Fail("truncated \\u escape");
                                value.Append((char)int.Parse(text.Substring(pos, 4),
                                    NumberStyles.HexNumber, CultureInfo.InvariantCulture));
                                pos += 4;
                                break;
                            default: Fail("invalid escape '\\" + esc + "'"); break;
                        }
                    }
                    else
                    {
                        if (c < ' ') Fail("control character in string");
                        value.Append(c);
                    }
                }
            }

            private object Number()
            {
                int start = pos;
                if (pos < text.Length && text[pos] == '-') pos++;
                if (pos >= text.Length || !char.IsDigit(text[pos]))
                    Fail("invalid number at character " + (start + 1));
                if (text[pos] == '0') pos++;
                else while (pos < text.Length && char.IsDigit(text[pos])) pos++;
                bool integer = true;
                if (pos < text.Length && text[pos] == '.')
                {
                    integer = false;
                    pos++;
                    if (pos >= text.Length || !char.IsDigit(text[pos]))
                        Fail("invalid fraction at character " + (pos + 1));
                    while (pos < text.Length && char.IsDigit(text[pos])) pos++;
                }
                if (pos < text.Length && (text[pos] == 'e' || text[pos] == 'E'))
                {
                    integer = false;
                    pos++;
                    if (pos < text.Length && (text[pos] == '+' || text[pos] == '-')) pos++;
                    if (pos >= text.Length || !char.IsDigit(text[pos]))
                        Fail("invalid exponent at character " + (pos + 1));
                    while (pos < text.Length && char.IsDigit(text[pos])) pos++;
                }
                string raw = text.Substring(start, pos - start);
                if (integer)
                {
                    int asInt;
                    if (int.TryParse(raw, NumberStyles.AllowLeadingSign,
                        CultureInfo.InvariantCulture, out asInt)) return asInt;
                }
                return double.Parse(raw, CultureInfo.InvariantCulture);
            }
        }

        // ---------------- constrained YAML ----------------

        // Deliberately tiny YAML subset for the audited DOT configs: flat
        // `key: scalar` maps, optional inline comments, quoted strings, and
        // empty `{}` maps. Tags, anchors, aliases, sequences, nested maps and
        // multi-line scalars are hard errors — never silently misparse.
        private static readonly Regex YamlMember = new Regex(@"^([^#:\s][^:]*?):[ \t]*(.*?)[ \t]*$",
            RegexOptions.CultureInvariant);

        private sealed class YamlMap
        {
            public readonly Dictionary<string, string> Scalars =
                new Dictionary<string, string>(StringComparer.Ordinal);
            public readonly HashSet<string> EmptyMaps = new HashSet<string>(StringComparer.Ordinal);
        }

        private static YamlMap ParseYaml(string text, string source)
        {
            var map = new YamlMap();
            string[] lines = text.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n');
            for (int i = 0; i < lines.Length; i++)
            {
                string line = lines[i];
                string trimmed = line.Trim();
                if (trimmed.Length == 0 || trimmed.StartsWith("#")) continue;
                if (line[0] == ' ' || line[0] == '\t')
                    throw new FormatException(source + ": unsupported nested YAML at line " + (i + 1) + ".");
                if (trimmed.StartsWith("-"))
                    throw new FormatException(source + ": unsupported YAML sequence at line " + (i + 1) + ".");
                Match member = YamlMember.Match(line);
                if (!member.Success)
                    throw new FormatException(source + ": invalid YAML at line " + (i + 1) + ".");
                string key = member.Groups[1].Value.Trim();
                string raw = member.Groups[2].Value;
                if (raw.StartsWith("!!") || raw.StartsWith("&") || raw.StartsWith("*") ||
                    raw.StartsWith("[") || (raw.StartsWith("{") && raw != "{}") || raw.StartsWith("|") ||
                    raw.StartsWith(">"))
                    throw new FormatException(source + ": unsafe YAML construct at line " + (i + 1) +
                        " (" + key + ").");
                // Strip a trailing comment outside quotes.
                string value = "";
                bool single = false, dbl = false;
                int cut = raw.Length;
                for (int c = 0; c < raw.Length; c++)
                {
                    char ch = raw[c];
                    if (ch == '\'' && !dbl) single = !single;
                    else if (ch == '"' && !single) dbl = !dbl;
                    else if (ch == '#' && !single && !dbl && (c == 0 || raw[c - 1] == ' '))
                    { cut = c; break; }
                }
                value = raw.Substring(0, cut).Trim();
                if (value == "{}")
                {
                    map.EmptyMaps.Add(key);
                    continue;
                }
                if (value.Length >= 2 && value[0] == '\'' && value[value.Length - 1] == '\'')
                    value = value.Substring(1, value.Length - 2).Replace("''", "'");
                else if (value.Length >= 2 && value[0] == '"' && value[value.Length - 1] == '"')
                    value = value.Substring(1, value.Length - 2);
                if (map.Scalars.ContainsKey(key))
                    throw new FormatException(source + ": duplicate YAML key '" + key + "'.");
                map.Scalars[key] = value;
            }
            return map;
        }

        private static object YamlScalar(string raw)
        {
            if (raw == null || raw == "" || raw == "~" || raw == "null") return null;
            if (raw == "true" || raw == "True") return true;
            if (raw == "false" || raw == "False") return false;
            double number;
            if (double.TryParse(raw, NumberStyles.Float, CultureInfo.InvariantCulture, out number))
                return number;
            return raw;
        }

        // ---------------- profile schema ----------------

        internal static object ReadStrictJson(string text, string context)
        {
            text = text.Trim(' ', '\t', '\r', '\n', '\uFEFF');
            try { return JsonReader.Read(text); }
            catch (FormatException error)
            {
                throw new FormatException("Expected a JSON object in " + context + ". " + error.Message);
            }
        }

        internal static Dictionary<string, object> StrictJsonObject(string text, string context)
        {
            var members = ReadStrictJson(text, context) as Dictionary<string, object>;
            if (members == null)
                throw new FormatException("Expected a JSON object in " + context + ".");
            return members;
        }

        internal static Dictionary<string, object> CoerceValueTable(Dictionary<string, object> members, bool skipSchemaVersion)
        {
            var values = Neutral();
            foreach (var pair in members)
            {
                if (skipSchemaVersion && pair.Key == "schema_version") continue;
                ParamDef p;
                if (!Registry.TryGet(pair.Key, out p))
                    throw new FormatException("'" + pair.Key +
                        "' received an unsupported appearance parameter.");
                values[pair.Key] = p.Coerce(pair.Value);
            }
            return values;
        }

        public static Dictionary<string, object> Parse(string text)
        {
            var members = StrictJsonObject(text, "the FLUXFORM appearance profile");
            object version;
            if (!members.TryGetValue("schema_version", out version) || !(version is int) ||
                ((int)version != 1 && (int)version != 2))
                throw new FormatException("'schema_version' is missing or invalid. Expected integer 1 or 2.");
            return CoerceValueTable(members, true);
        }

        private static string FormatValue(ParamDef p, object value)
        {
            if (p.Type == "bool") return (bool)value ? "true" : "false";
            if (p.Type == "enum" || p.Type == "color")
                return "\"" + (string)value + "\"";
            if (p.Precision == 0)
                return Convert.ToInt32(value, CultureInfo.InvariantCulture).ToString(CultureInfo.InvariantCulture);
            return Convert.ToDouble(value, CultureInfo.InvariantCulture)
                .ToString("F" + p.Precision, CultureInfo.InvariantCulture);
        }

        public static string Format(Dictionary<string, object> values)
        {
            var lines = new List<string> { "  \"schema_version\": 2" };
            foreach (var p in Registry.Params)
            {
                object value;
                if (!values.TryGetValue(p.Id, out value) || value == null) value = p.Neutral;
                lines.Add("  \"" + p.Id + "\": " + FormatValue(p, value));
            }
            return "{\n" + string.Join(",\n", lines) + "\n}\n";
        }

        public static Dictionary<string, object> Load(string path)
        {
            using (var input = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read))
            {
                if (input.Length > 64 * 1024)
                    throw new FormatException("Appearance profiles must be 64 KiB or smaller.");
                using (var reader = new StreamReader(input, new UTF8Encoding(false, true)))
                    return Parse(reader.ReadToEnd());
            }
        }

        public static void Save(string path, Dictionary<string, object> values, bool replace)
        {
            string data = Format(values);
            Parse(data);
            string temp = Path.Combine(Path.GetDirectoryName(path), ".portal-" + Guid.NewGuid().ToString("N"));
            try
            {
                using (var writer = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                {
                    byte[] bytes = Encoding.UTF8.GetBytes(data);
                    writer.Write(bytes, 0, bytes.Length);
                    writer.Flush(true);
                }
                if (replace && File.Exists(path))
                    File.Replace(temp, path, path + ".bak");
                else
                    File.Move(temp, path);
            }
            finally
            {
                if (File.Exists(temp))
                    File.Delete(temp);
            }
        }

        // ---------------- UNLEASHED semantic import ----------------

        internal sealed class ImportSummary
        {
            public readonly List<string> Sources = new List<string>();
            public readonly List<string> Applied = new List<string>();
            public readonly List<string> Unsupported = new List<string>();
            public readonly List<string> Missing = new List<string>();

            public string Render()
            {
                var lines = new List<string>();
                lines.Add("Sources:");
                foreach (var item in Sources) lines.Add("  " + item);
                foreach (var item in Missing) lines.Add("  (missing) " + item);
                lines.Add("");
                lines.Add("Applied " + Applied.Count + " parameter(s):");
                foreach (var item in Applied) lines.Add("  " + item);
                if (Unsupported.Count != 0)
                {
                    lines.Add("");
                    lines.Add("Unsupported in FLUXFORM (recorded, not applied):");
                    foreach (var item in Unsupported) lines.Add("  " + item);
                }
                return string.Join("\r\n", lines);
            }
        }

        internal sealed class ImportResult
        {
            public Dictionary<string, object> Values;
            public ImportSummary Summary = new ImportSummary();
        }

        private static string Display(object value)
        {
            if (value is bool) return (bool)value ? "true" : "false";
            if (value is double)
                return ((double)value).ToString("0.00", CultureInfo.InvariantCulture);
            return Convert.ToString(value, CultureInfo.InvariantCulture);
        }

        // UI units for a value expressed in engine units: ui = engine / scale.
        private static void SetEngine(Dictionary<string, object> values, ImportSummary summary,
                                      string source, string key, object engineValue)
        {
            var p = Registry.Get(key);
            double engine = Convert.ToDouble(engineValue, CultureInfo.InvariantCulture);
            object ui = p.Precision == 0
                ? (object)(int)Math.Round(engine / p.Scale, MidpointRounding.AwayFromZero)
                : (object)Math.Round(engine / p.Scale, p.Precision, MidpointRounding.AwayFromZero);
            values[key] = p.Coerce(ui);
            summary.Applied.Add("[" + source + "] " + key + " = " + Display(values[key]));
        }

        private static void SetDirect(Dictionary<string, object> values, ImportSummary summary,
                                      string source, string key, object uiValue)
        {
            var p = Registry.Get(key);
            values[key] = p.Coerce(uiValue);
            summary.Applied.Add("[" + source + "] " + key + " = " + Display(values[key]));
        }

        private static readonly HashSet<string> UnsupportedPrefixes = new HashSet<string>(
            StringComparer.Ordinal) { "derma_", "trachea_", "limb_", "voidplate_" };
        private static readonly HashSet<string> UnsupportedScalars = new HashSet<string>(
            StringComparer.Ordinal) { "jaw_narrow", "neck_thin", "chin_lift", "face_compress", "face_scale" };

        private static bool Truthy(object value)
        {
            if (value == null) return false;
            if (value is bool) return (bool)value;
            if (value is double) return Math.Abs((double)value) > 1e-9;
            if (value is int) return (int)value != 0;
            string text = value as string;
            return text != null && text != "" && text != "off" && text != "none" && text != "natural";
        }

        public static ImportResult ImportUnleashed(string dotRoot)
        {
            var result = new ImportResult { Values = Neutral() };
            var values = result.Values;
            var summary = result.Summary;
            const string neotrixSource = "personalized-start.json";
            const string ocularSource = "simswap.aesthetrix.ocular.yaml";
            const string aesthetrixSource = "simswap.aesthetrix.yaml";
            const string batSource = "run_unleashed.bat";

            // 1 — NEOTRIX personalized start (JSON, already UI-scale ints).
            string start = Path.Combine(dotRoot, "configs", "neotrix-user", "personalized-start.json");
            if (!File.Exists(start))
                start = Path.Combine(dotRoot, "configs", "neotrix", "personalized-start.json");
            if (!File.Exists(start))
            {
                summary.Missing.Add(neotrixSource);
            }
            else
            {
                var doc = JsonReader.Read(File.ReadAllText(start)) as Dictionary<string, object>;
                if (doc == null)
                    throw new FormatException(neotrixSource + " must contain a JSON object.");
                summary.Sources.Add(neotrixSource);
                object member;
                if (doc.TryGetValue("strength", out member))
                    SetDirect(values, summary, neotrixSource, "neotrix_strength", member);
                if (doc.TryGetValue("geometry_stage", out member))
                    SetDirect(values, summary, neotrixSource, "neotrix_geometry_stage", member);
                if (doc.TryGetValue("pose_adaptation", out member))
                    SetDirect(values, summary, neotrixSource, "neotrix_pose_adaptation", member);
                var geometry = doc.ContainsKey("geometry") ? doc["geometry"] as Dictionary<string, object> : null;
                if (geometry != null)
                    foreach (var pair in geometry)
                        if (Geometry.Contains(pair.Key))
                            SetDirect(values, summary, neotrixSource, pair.Key, pair.Value);
                        else
                            summary.Unsupported.Add(neotrixSource + " geometry." + pair.Key +
                                " = " + Display(pair.Value));
                var appearance = doc.ContainsKey("appearance") ? doc["appearance"] as Dictionary<string, object> : null;
                if (appearance != null)
                    foreach (var pair in appearance)
                    {
                        string key = "look_" + pair.Key;
                        ParamDef def;
                        if (Registry.TryGet(key, out def))
                            SetDirect(values, summary, neotrixSource, key, pair.Value);
                        else
                            summary.Unsupported.Add(neotrixSource + " appearance." + pair.Key +
                                " = " + Display(pair.Value));
                    }
            }

            // 2 — OCULATRIX profile (constrained YAML, engine-scale -> UI ints).
            string ocularPath = Path.Combine(dotRoot, "configs", "simswap.aesthetrix.ocular.yaml");
            if (!File.Exists(ocularPath))
            {
                summary.Missing.Add(ocularSource);
            }
            else
            {
                var map = ParseYaml(File.ReadAllText(ocularPath), ocularSource);
                summary.Sources.Add(ocularSource);
                bool enabled = true;
                foreach (var pair in map.Scalars)
                {
                    string key = pair.Key;
                    object scalar = YamlScalar(pair.Value);
                    if (key == "enabled") { enabled = scalar is bool && (bool)scalar; continue; }
                    if (key == "strength") { SetEngine(values, summary, ocularSource, "eye_fx_strength", scalar); continue; }
                    if (key == "color")
                    {
                        string color = Convert.ToString(scalar, CultureInfo.InvariantCulture);
                        if (!color.StartsWith("#")) color = "#" + color;
                        SetDirect(values, summary, ocularSource, "eye_fx_iris_color", color);
                        continue;
                    }
                    if (key == "preset" || key == "linked" || key == "debug") continue;
                    ParamDef def;
                    if (Registry.TryGet("eye_fx_" + key, out def))
                        SetEngine(values, summary, ocularSource, "eye_fx_" + key, scalar);
                    else if (Truthy(scalar) || map.EmptyMaps.Contains(key))
                        summary.Unsupported.Add(ocularSource + " " + key + " = " + pair.Value);
                }
                foreach (string empty in map.EmptyMaps)
                    if (empty != "left" && empty != "right")
                        summary.Unsupported.Add(ocularSource + " " + empty + " (empty map)");
                if (!enabled)
                {
                    SetDirect(values, summary, ocularSource, "eye_fx_strength", 0);
                    summary.Applied.Add("[" + ocularSource + "] ocular disabled in source profile");
                }
            }

            // 3 — AESTHETRIX engine config: philtrum/lip scalars -> UI decimals.
            string enginePath = Path.Combine(dotRoot, "configs", "simswap.aesthetrix.yaml");
            if (!File.Exists(enginePath))
            {
                summary.Missing.Add(aesthetrixSource);
            }
            else
            {
                var map = ParseYaml(File.ReadAllText(enginePath), aesthetrixSource);
                summary.Sources.Add(aesthetrixSource);
                foreach (var pair in map.Scalars)
                {
                    string key = pair.Key;
                    ParamDef def;
                    if ((key.StartsWith("philtrum_") || key.StartsWith("lip_")) &&
                        Registry.TryGet(key, out def))
                    {
                        SetEngine(values, summary, aesthetrixSource, key, YamlScalar(pair.Value));
                        continue;
                    }
                    bool unsupportedPrefix = UnsupportedPrefixes.Any(key.StartsWith);
                    if (unsupportedPrefix || UnsupportedScalars.Contains(key))
                    {
                        object scalar = YamlScalar(pair.Value);
                        if (Truthy(scalar))
                            summary.Unsupported.Add(aesthetrixSource + " " + key + " = " + pair.Value);
                    }
                }
            }

            // 4 — run_unleashed.bat launch tokens (provenance recorded).
            string bat = Path.Combine(dotRoot, "run_unleashed.bat");
            if (!File.Exists(bat))
            {
                summary.Missing.Add(batSource);
            }
            else
            {
                string launch = File.ReadAllText(bat);
                summary.Sources.Add(batSource);
                var tokens = Regex.Matches(launch, "\"--(gpen|crease|midline|shadow|pose)\"\\s*,\\s*\"([^\"]*)\"",
                    RegexOptions.CultureInvariant);
                foreach (Match token in tokens)
                {
                    string flag = token.Groups[1].Value;
                    string raw = token.Groups[2].Value;
                    switch (flag)
                    {
                        case "gpen":
                            SetEngine(values, summary, batSource + " --gpen", "gpen_strength",
                                double.Parse(raw, CultureInfo.InvariantCulture));
                            break;
                        case "crease":
                            SetEngine(values, summary, batSource + " --crease", "crease_smooth",
                                double.Parse(raw, CultureInfo.InvariantCulture));
                            break;
                        case "midline":
                            SetEngine(values, summary, batSource + " --midline", "midline_align",
                                double.Parse(raw, CultureInfo.InvariantCulture));
                            break;
                        case "shadow":
                            int strength = raw == "soft" ? 60 : raw == "strong" ? 100 : 0;
                            if (raw != "soft" && raw != "strong" && raw != "off" && raw != "none")
                                summary.Unsupported.Add(batSource + " --shadow " + raw);
                            SetDirect(values, summary, batSource + " --shadow", "fluxshadow_strength", strength);
                            break;
                        case "pose":
                            SetDirect(values, summary, batSource + " --pose", "neotrix_pose_adaptation",
                                raw != "off" && raw != "none");
                            break;
                    }
                }
            }
            return result;
        }
    }
}
