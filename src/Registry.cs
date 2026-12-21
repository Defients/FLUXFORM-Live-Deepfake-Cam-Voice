using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Web.Script.Serialization;

namespace Fluxform
{
    // One parameter definition from engine\parameter_registry.json — the
    // single source shared with the Python worker; no key lists live in C#.
    internal sealed class ParamDef
    {
        public string Id, Label, Subsystem, Tab, Group, Description, Type, EngineField,
            ResetClass, Persist, Availability, Unit, Notes;
        public double Min, Max, Scale;
        public double EntryMin, EntryMax;
        public int Precision;
        public object Neutral, Default;
        public string[] Options = new string[0];
        public bool HotReload;

        public bool Signed { get { return Min < 0; } }
        public bool ReplaceOnly { get { return Availability == "replace_only"; } }

        // UI unit values: ints for precision 0, doubles otherwise.
        public object Coerce(object raw)
        {
            if (Type == "bool")
            {
                if (!(raw is bool)) throw new FormatException(Id + " expects a boolean.");
                return raw;
            }
            if (Type == "enum")
            {
                string text = raw as string;
                if (text == null || !Options.Contains(text))
                    throw new FormatException(Id + " expects one of " + string.Join(", ", Options) + ".");
                return text;
            }
            if (Type == "color")
            {
                string text = raw as string;
                if (text == null || !System.Text.RegularExpressions.Regex.IsMatch(text, "^#[0-9a-fA-F]{6}$"))
                    throw new FormatException(Id + " expects a #RRGGBB color.");
                return text.ToLowerInvariant();
            }
            double value;
            if (raw is int || raw is long || raw is double || raw is float || raw is decimal)
                value = Convert.ToDouble(raw, CultureInfo.InvariantCulture);
            else
                throw new FormatException(Id + " expects a number.");
            double entryMin = EntryMin == 0 && Min != 0 ? Min : EntryMin;
            double entryMax = EntryMax == 0 && Max != 0 ? Max : EntryMax;
            if (value < entryMin || value > entryMax)
                throw new FormatException(Id + " received " + value.ToString(CultureInfo.InvariantCulture) +
                    ". Expected " + entryMin.ToString(CultureInfo.InvariantCulture) + " to " +
                    entryMax.ToString(CultureInfo.InvariantCulture) + ".");
            if (Precision == 0)
            {
                if (value != Math.Floor(value))
                    throw new FormatException(Id + " expects an integer.");
                return (int)value;
            }
            return Math.Round(value, Precision, MidpointRounding.AwayFromZero);
        }
    }

    internal static class Registry
    {
        private static readonly object sync = new object();
        private static ParamDef[] all = new ParamDef[0];
        private static Dictionary<string, ParamDef> byId = new Dictionary<string, ParamDef>(StringComparer.Ordinal);
        private static Dictionary<string, Dictionary<string, object>> presets =
            new Dictionary<string, Dictionary<string, object>>(StringComparer.Ordinal);
        private static Dictionary<string, object> presetOrder =
            new Dictionary<string, object>(StringComparer.Ordinal);
        private static string loadedFrom;

        public static string Path { get { return loadedFrom; } }
        public static ParamDef[] Params { get { EnsureLoaded(); return all; } }

        public static void EnsureLoaded()
        {
            lock (sync)
                if (all.Length == 0)
                    Load(System.IO.Path.Combine(AppDomain.CurrentDomain.BaseDirectory,
                        "engine", "parameter_registry.json"));
        }

        public static void Load(string path)
        {
            Dictionary<string, object> doc;
            try
            {
                doc = new JavaScriptSerializer { MaxJsonLength = 4 * 1024 * 1024 }
                    .Deserialize<Dictionary<string, object>>(File.ReadAllText(path));
            }
            catch (Exception error)
            {
                if (!(error is IOException || error is UnauthorizedAccessException ||
                      error is ArgumentException || error is InvalidOperationException)) throw;
                throw new FormatException("The parameter registry could not be read: " + error.Message);
            }
            if (doc == null || Convert.ToInt32(doc["schema_version"]) != 1)
                throw new FormatException("parameter_registry.json schema_version must be 1.");
            var rows = new List<ParamDef>();
            var ids = new HashSet<string>(StringComparer.Ordinal);
            foreach (var row in (System.Collections.IEnumerable)doc["parameters"])
            {
                var map = (Dictionary<string, object>)row;
                var p = new ParamDef {
                    Id = (string)map["id"], Label = (string)map["label"],
                    Subsystem = (string)map["subsystem"], Tab = (string)map["tab"],
                    Group = (string)map["group"], Description = (string)map["description"],
                    Type = (string)map["type"],
                    Neutral = map["neutral"], Default = map["default"],
                    Precision = Convert.ToInt32(map["precision"]),
                    Scale = Convert.ToDouble(map["scale"], CultureInfo.InvariantCulture),
                    Unit = Convert.ToString(map["unit"]),
                    EngineField = (string)map["engine_field"],
                    HotReload = Convert.ToBoolean(map["hot_reload"]),
                    ResetClass = (string)map["reset_class"], Persist = (string)map["persist"],
                    Availability = (string)map["availability"], Notes = Convert.ToString(map["notes"])
                };
                if (map.ContainsKey("min") && map["min"] != null)
                    p.Min = Convert.ToDouble(map["min"], CultureInfo.InvariantCulture);
                if (map.ContainsKey("max") && map["max"] != null)
                    p.Max = Convert.ToDouble(map["max"], CultureInfo.InvariantCulture);
                p.EntryMin = p.Min;
                p.EntryMax = p.Max;
                if (map.ContainsKey("entry_min") && map["entry_min"] != null)
                    p.EntryMin = Convert.ToDouble(map["entry_min"], CultureInfo.InvariantCulture);
                if (map.ContainsKey("entry_max") && map["entry_max"] != null)
                    p.EntryMax = Convert.ToDouble(map["entry_max"], CultureInfo.InvariantCulture);
                if (p.EntryMin > p.Min || p.EntryMax < p.Max)
                    throw new FormatException("Registry parameter '" + p.Id + "' has invalid extended entry bounds.");
                if (map.ContainsKey("options") && map["options"] != null)
                    p.Options = ((System.Collections.IList)map["options"]).Cast<object>()
                        .Select(o => (string)o).ToArray();
                if (p.Type != "int" && p.Type != "decimal" && p.Type != "enum" &&
                    p.Type != "color" && p.Type != "bool")
                    throw new FormatException("Registry parameter '" + p.Id + "' has an unknown type.");
                if (!ids.Add(p.Id))
                    throw new FormatException("Duplicate registry parameter '" + p.Id + "'.");
                p.Neutral = p.Coerce(p.Neutral);
                rows.Add(p);
            }
            var presetDoc = (Dictionary<string, object>)doc["presets"];
            var groups = new Dictionary<string, Dictionary<string, object>>(StringComparer.Ordinal);
            var order = new Dictionary<string, object>(StringComparer.Ordinal);
            foreach (var pair in presetDoc)
            {
                var table = (Dictionary<string, object>)pair.Value;
                order[pair.Key] = ((System.Collections.IList)table["order"]).Cast<object>()
                    .Select(o => (string)o).ToArray();
                var named = new Dictionary<string, object>(StringComparer.Ordinal);
                foreach (var member in table)
                    if (member.Key != "order") named[member.Key] = member.Value;
                groups[pair.Key] = named;
            }
            lock (sync)
            {
                all = rows.ToArray();
                byId = rows.ToDictionary(p => p.Id, StringComparer.Ordinal);
                presets = groups;
                presetOrder = order;
                loadedFrom = path;
            }
        }

        public static ParamDef Get(string id) { EnsureLoaded(); return byId[id]; }

        public static bool TryGet(string id, out ParamDef def)
        {
            EnsureLoaded();
            return byId.TryGetValue(id, out def);
        }

        public static ParamDef[] ForTab(string tab)
        {
            EnsureLoaded();
            return all.Where(p => p.Tab == tab).ToArray();
        }

        public static string[] GroupNames(string tab)
        {
            return ForTab(tab).Select(p => p.Group).Distinct().ToArray();
        }

        public static ParamDef[] ForGroup(string tab, string group)
        {
            return ForTab(tab).Where(p => p.Group == group).ToArray();
        }

        public static string[] Subsystem(string name)
        {
            EnsureLoaded();
            return all.Where(p => p.Subsystem == name).Select(p => p.Id).ToArray();
        }

        public static string[] PresetNames(string group)
        {
            EnsureLoaded();
            object order;
            return presetOrder.TryGetValue(group, out order) ? (string[])order : new string[0];
        }

        // Preset value table in UI units, or a scalar (fluxshadow strength,
        // color_match mode) for single-parameter preset groups.
        public static Dictionary<string, object> PresetValues(string group, string name)
        {
            EnsureLoaded();
            Dictionary<string, object> table;
            object raw;
            if (!presets.TryGetValue(group, out table) || !table.TryGetValue(name, out raw))
                return null;
            var values = raw as Dictionary<string, object>;
            return values == null ? null : new Dictionary<string, object>(values, StringComparer.Ordinal);
        }

        public static object PresetScalar(string group, string name)
        {
            EnsureLoaded();
            Dictionary<string, object> table;
            object raw;
            return presets.TryGetValue(group, out table) && table.TryGetValue(name, out raw) ? raw : null;
        }
    }
}
