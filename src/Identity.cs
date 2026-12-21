using System;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace Fluxform
{
    internal sealed class IdentityVoice
    {
        public string ModelReference;
        public string IndexReference;
        public double Pitch;
        public double Formant;
        public double IndexRate;
        public double RmsMix = 0.5;
        public double BlockMs = 130.0;
        public double CrossfadeMs = 80.0;
        public double ExtraMs = 2000.0;
        public int LatencyBlocks = 2;
        public bool NoiseSuppress;
        public bool EchoCancel;
        public double OutputDelayMs;

        public IdentityVoice Clone()
        {
            return new IdentityVoice {
                ModelReference = ModelReference,
                IndexReference = IndexReference,
                Pitch = Pitch,
                Formant = Formant,
                IndexRate = IndexRate,
                RmsMix = RmsMix,
                BlockMs = BlockMs,
                CrossfadeMs = CrossfadeMs,
                ExtraMs = ExtraMs,
                LatencyBlocks = LatencyBlocks,
                NoiseSuppress = NoiseSuppress,
                EchoCancel = EchoCancel,
                OutputDelayMs = OutputDelayMs
            };
        }

        private static string Canon(string value)
        {
            return (value ?? "").Replace('/', '\\').TrimEnd('\\');
        }

        public bool ConfigurationEquals(IdentityVoice other)
        {
            return other != null &&
                string.Equals(Canon(ModelReference), Canon(other.ModelReference), StringComparison.OrdinalIgnoreCase) &&
                string.Equals(Canon(IndexReference), Canon(other.IndexReference), StringComparison.OrdinalIgnoreCase) &&
                Pitch == other.Pitch && Formant == other.Formant && IndexRate == other.IndexRate &&
                RmsMix == other.RmsMix && BlockMs == other.BlockMs && CrossfadeMs == other.CrossfadeMs &&
                ExtraMs == other.ExtraMs && LatencyBlocks == other.LatencyBlocks &&
                NoiseSuppress == other.NoiseSuppress && EchoCancel == other.EchoCancel &&
                OutputDelayMs == other.OutputDelayMs;
        }
    }

    // Optional acoustic snapshot. Absence means the identity does not manage
    // acoustics, so applying it leaves the current chain alone.
    internal sealed class IdentityAcoustics
    {
        public int Contract = 1;
        public string Mode = "legacy";
        public string Preset;
        public Dictionary<string, object> Chain;

        public IdentityAcoustics Clone()
        {
            return new IdentityAcoustics {
                Contract = Contract,
                Mode = Mode,
                Preset = Preset,
                Chain = Chain == null ? null : DeepCopy(Chain)
            };
        }

        public bool Same(IdentityAcoustics other)
        {
            if (other == null || Contract != other.Contract || Mode != other.Mode || Preset != other.Preset) return false;
            return string.Equals(Canonical(Chain), Canonical(other.Chain), StringComparison.Ordinal);
        }

        private static Dictionary<string, object> DeepCopy(Dictionary<string, object> value)
        {
            var wrapped = new Dictionary<string, object> { { "chain", value } };
            var parsed = Profiles.StrictJsonObject(IdentityStore.RenderJson(wrapped), "an acoustic chain");
            return (Dictionary<string, object>)parsed["chain"];
        }

        private static string Canonical(Dictionary<string, object> value)
        {
            if (value == null) return "";
            return IdentityStore.RenderJson(new Dictionary<string, object> { { "chain", value } });
        }
    }

    internal sealed class IdentityRecord
    {
        public string Id;
        public string Name;
        public string CreatedUtc;
        public string ModifiedUtc;
        public string AvatarReference;
        public string PreviewReference;
        public string MakeupPreset = "Bare";
        public int? PreferredWidth, PreferredHeight, PreferredFps;
        public Dictionary<string, object> Appearance = Profiles.Neutral();
        public IdentityVoice Voice;
        public IdentityAcoustics Acoustics;

        public IdentityRecord Clone()
        {
            return new IdentityRecord {
                Id = Id,
                Name = Name,
                CreatedUtc = CreatedUtc,
                ModifiedUtc = ModifiedUtc,
                AvatarReference = AvatarReference,
                PreviewReference = PreviewReference,
                MakeupPreset = MakeupPreset,
                PreferredWidth = PreferredWidth,
                PreferredHeight = PreferredHeight,
                PreferredFps = PreferredFps,
                Appearance = Profiles.Clone(Appearance),
                Voice = Voice == null ? null : Voice.Clone(),
                Acoustics = Acoustics == null ? null : Acoustics.Clone()
            };
        }
    }

    internal sealed class IdentityLibraryEntry
    {
        public string Path;
        public IdentityRecord Record;
        public string Error;
        public bool Valid { get { return Record != null && Error == null; } }
    }

    // FLUX//GENESIS — Generation I.  The four portraits are application-owned
    // original synthetic assets shipped beside the application.  Each becomes an
    // ordinary identity document with a stable UUIDv5 identifier, so seeding is
    // idempotent and user edits persist through the normal identity semantics.
    internal sealed class GenesisIdentityDefinition
    {
        public string Id, DisplayName, FileName, Sha256, Presentation;
        public string AssetReference { get { return "assets/identities/genesis/" + FileName; } }
    }

    internal static class GenesisCatalog
    {
        public const string CollectionLabel = "GENESIS";
        public const int CanonicalSize = 1254;
        private const string SeedMarkerName = "genesis-seeded.txt";
        public static readonly GenesisIdentityDefinition[] Definitions = {
            new GenesisIdentityDefinition { Id = "a69ca84f-d8e7-5617-ad42-9b339f0d0f3e", DisplayName = "ÆON", FileName = "GENESIS-AEON.png",
                Sha256 = "af243b1d6a01acfee27e469b601363a10fd02dc8227e5c9df5b6fb69d05ef347", Presentation = "Androgynous" },
            new GenesisIdentityDefinition { Id = "79c05ba0-5c9c-5982-a156-19b4dfac82e7", DisplayName = "LYRA", FileName = "GENESIS-LYRA.png",
                Sha256 = "430e9a528fc320e1d912c8b02b3b69bdbe790ecb76b568f6ad2acd9f3786b38a", Presentation = "Feminine" },
            new GenesisIdentityDefinition { Id = "8c895529-19d8-56ff-a56b-fccfb4089fce", DisplayName = "ORION", FileName = "GENESIS-ORION.png",
                Sha256 = "e85234fb51b660c42c58d1fcc709d7aac5915a463c97925e8ebf95fe2caf51d3", Presentation = "Masculine" },
            new GenesisIdentityDefinition { Id = "69472989-fc1f-5e74-89ea-eeb95031c826", DisplayName = "VESPER", FileName = "GENESIS-VESPER.png",
                Sha256 = "339cce25bb0dafc4a1663ae7c0297335c9beff2a8ec73d8a881ad6bf30315b38", Presentation = "Ethereal / androgynous" }
        };

        public static GenesisIdentityDefinition Find(string id)
        {
            return id == null ? null : Definitions.FirstOrDefault(d => string.Equals(d.Id, id, StringComparison.OrdinalIgnoreCase));
        }

        public static bool IsBundled(string id) { return Find(id) != null; }

        public static int Rank(string id)
        {
            var definition = Find(id);
            return definition == null ? int.MaxValue : Array.IndexOf(Definitions, definition);
        }

        // Verifies every shipped portrait by hash and canonical PNG dimensions
        // before any identity can reference it.  Returns null when all are valid.
        public static string VerifyAssets(string root)
        {
            foreach (var definition in Definitions)
            {
                string path = IdentityStore.ResolveReference(root, definition.AssetReference);
                if (!File.Exists(path)) return "Included identity portrait is missing: " + definition.AssetReference;
                byte[] header = new byte[24];
                using (var input = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read))
                    if (input.Read(header, 0, header.Length) != header.Length) return "Included identity portrait is truncated: " + definition.FileName;
                bool png = header[0] == 0x89 && header[1] == 0x50 && header[2] == 0x4e && header[3] == 0x47;
                int width = (header[16] << 24) | (header[17] << 16) | (header[18] << 8) | header[19];
                int height = (header[20] << 24) | (header[21] << 16) | (header[22] << 8) | header[23];
                if (!png || width != CanonicalSize || height != CanonicalSize)
                    return "Included identity portrait is not a canonical 1254×1254 PNG: " + definition.FileName;
                using (var sha = SHA256.Create())
                using (var input = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read))
                    if (!string.Equals(BitConverter.ToString(sha.ComputeHash(input)).Replace("-", ""), definition.Sha256, StringComparison.OrdinalIgnoreCase))
                        return "Included identity portrait failed its integrity check: " + definition.FileName;
            }
            return null;
        }

        private static string MarkerPath(string root) { return Path.Combine(IdentityStore.StateRoot(root), "settings", SeedMarkerName); }

        // Seeds each bundled identity at most once.  An identity that was seeded
        // previously but is now absent was deliberately deleted by the user and
        // is not resurrected unless restoreDeleted is requested explicitly.
        public static List<string> Seed(string root, bool restoreDeleted, out int created)
        {
            created = 0;
            var errors = new List<string>();
            string assetError = VerifyAssets(root);
            if (assetError != null) { errors.Add(assetError); return errors; }
            string marker = MarkerPath(root);
            var seeded = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            if (File.Exists(marker))
                foreach (string line in File.ReadAllLines(marker, Encoding.UTF8))
                    if (line.Trim().Length != 0) seeded.Add(line.Trim());
            int before = seeded.Count;
            foreach (var definition in Definitions)
            {
                string path = IdentityStore.PathFor(IdentityStore.StateRoot(root), definition.Id);
                if (File.Exists(path)) { seeded.Add(definition.Id); continue; }
                if (seeded.Contains(definition.Id) && !restoreDeleted) continue;
                try
                {
                    IdentityStore.Save(root, Create(definition));
                    seeded.Add(definition.Id);
                    created++;
                }
                catch (Exception error)
                {
                    if (!(error is IOException || error is UnauthorizedAccessException || error is FormatException || error is ArgumentException)) throw;
                    errors.Add(definition.DisplayName + ": " + error.Message);
                }
            }
            if (seeded.Count != before || created != 0 || !File.Exists(marker))
            {
                Directory.CreateDirectory(Path.GetDirectoryName(marker));
                IdentityStore.WriteAtomicBytes(marker, new UTF8Encoding(false).GetBytes(string.Join("\n", seeded.OrderBy(x => x, StringComparer.Ordinal).ToArray()) + "\n"));
            }
            return errors;
        }

        private static IdentityRecord Create(GenesisIdentityDefinition definition)
        {
            var record = IdentityStore.Create(definition.DisplayName, Profiles.Neutral(), definition.AssetReference, "Bare", null);
            record.Id = definition.Id;
            return record;
        }
    }

    // FLUX//IDENTITY is intentionally built on the same strict registry-backed
    // appearance validation as legacy profiles.  The identity document adds the
    // missing product-level context: source reference, preview metadata,
    // portability, compatibility and stable identity identifiers.
    internal static class IdentityStore
    {
        public const int SchemaVersion = 3;
        public const int MinimumReadableSchemaVersion = 1;
        public const string Kind = "fluxform-identity";
        public const long MaxDocumentBytes = 32L * 1024 * 1024;
        private const long MaxEmbeddedAssetBytes = 16L * 1024 * 1024;
        private static readonly Regex SafeNamePattern = new Regex("^[^<>\\x00-\\x1f]{1,80}$", RegexOptions.CultureInvariant);
        private static readonly HashSet<string> ImageExtensions = new HashSet<string>(StringComparer.OrdinalIgnoreCase) {
            ".png", ".jpg", ".jpeg", ".bmp", ".webp"
        };

        // User-controlled identity state (identities, previews, faces) lives under
        // the state root.  Regression harnesses redirect it into an isolated tree via
        // FLUXFORM_IDENTITY_STATE_ROOT so fixtures can never accumulate in the
        // consumer portable install.  Application assets (assets/identities/genesis)
        // always resolve against the application root.
        public static string StateRoot(string root)
        {
            string isolated = Environment.GetEnvironmentVariable("FLUXFORM_IDENTITY_STATE_ROOT");
            return Path.GetFullPath(string.IsNullOrWhiteSpace(isolated) ? root : isolated);
        }

        private static string DirectoryPrefix(string path)
        {
            return Path.GetFullPath(path).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) + Path.DirectorySeparatorChar;
        }

        private static bool StateReference(string reference)
        {
            string first = reference.Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)[0];
            return string.Equals(first, "identities", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(first, "faces", StringComparison.OrdinalIgnoreCase);
        }

        public static string Folder(string root) { return Path.Combine(StateRoot(root), "identities"); }
        public static string PreviewFolder(string root) { return Path.Combine(Folder(root), "previews"); }
        public static string FaceLibraryFolder(string root) { return Path.Combine(StateRoot(root), "faces"); }
        public static string ImportedFaceFolder(string root) { return Path.Combine(FaceLibraryFolder(root), "imported"); }

        public static string UtcNow()
        {
            return DateTime.UtcNow.ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture);
        }

        public static string PathFor(string root, string id)
        {
            return Path.Combine(Folder(root), "identity-" + id.ToLowerInvariant() + ".json");
        }

        public static IdentityRecord Create(string name, Dictionary<string, object> appearance, string avatarReference, string makeupPreset, IdentityVoice voice)
        {
            string now = UtcNow();
            return new IdentityRecord {
                Id = Guid.NewGuid().ToString("D"),
                Name = NormalizeName(name),
                CreatedUtc = now,
                ModifiedUtc = now,
                AvatarReference = avatarReference,
                MakeupPreset = string.IsNullOrWhiteSpace(makeupPreset) ? "Custom" : makeupPreset,
                Appearance = Profiles.Clone(appearance),
                Voice = voice == null ? null : voice.Clone()
            };
        }

        public static IdentityRecord Duplicate(IdentityRecord source, string name)
        {
            var copy = source.Clone();
            copy.Id = Guid.NewGuid().ToString("D");
            copy.Name = NormalizeName(name);
            copy.CreatedUtc = copy.ModifiedUtc = UtcNow();
            copy.PreviewReference = null;
            return copy;
        }

        public static string NormalizeName(string name)
        {
            string value = (name ?? "").Trim();
            if (!SafeNamePattern.IsMatch(value))
                throw new FormatException("Identity names must be 1-80 characters and must not contain control characters or '<' or '>'.");
            return value;
        }

        private static void ValidateReference(string value, string field)
        {
            if (value == null) return;
            if (value.Length == 0 || value.Length > 1024 || value.IndexOf('\0') >= 0)
                throw new FormatException(field + " is not a valid local asset reference.");
            if (!Path.IsPathRooted(value) && value.Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar).Any(part => part == ".."))
                throw new FormatException(field + " must not traverse outside the portable application directory.");
        }

        public static string PortableReference(string root, string path)
        {
            if (string.IsNullOrEmpty(path)) return null;
            string full = Path.GetFullPath(path);
            string stateRoot = DirectoryPrefix(StateRoot(root));
            if (full.StartsWith(stateRoot, StringComparison.OrdinalIgnoreCase))
            {
                string relative = full.Substring(stateRoot.Length);
                if (StateReference(relative)) return relative;
            }
            string applicationRoot = DirectoryPrefix(root);
            if (full.StartsWith(applicationRoot, StringComparison.OrdinalIgnoreCase))
                return full.Substring(applicationRoot.Length);
            return full;
        }

        public static string ResolveReference(string root, string reference)
        {
            if (string.IsNullOrEmpty(reference)) return null;
            if (Path.IsPathRooted(reference)) return Path.GetFullPath(reference);
            return Path.GetFullPath(Path.Combine(StateReference(reference) ? StateRoot(root) : root, reference));
        }

        public static string ResolveAvatar(string root, IdentityRecord record)
        {
            return record == null ? null : ResolveReference(root, record.AvatarReference);
        }

        public static string ResolvePreview(string root, IdentityRecord record)
        {
            return record == null ? null : ResolveReference(root, record.PreviewReference);
        }

        private static Dictionary<string, object> ObjectMember(Dictionary<string, object> doc, string key, bool required)
        {
            object value;
            if (!doc.TryGetValue(key, out value) || value == null)
            {
                if (required) throw new FormatException("Identity member '" + key + "' is missing.");
                return null;
            }
            var result = value as Dictionary<string, object>;
            if (result == null) throw new FormatException("Identity member '" + key + "' must be an object.");
            return result;
        }

        private static string StringMember(Dictionary<string, object> doc, string key, bool required, int maxLength)
        {
            object value;
            if (!doc.TryGetValue(key, out value) || value == null)
            {
                if (required) throw new FormatException("Identity member '" + key + "' is missing.");
                return null;
            }
            string text = value as string;
            if (text == null || text.Length > maxLength)
                throw new FormatException("Identity member '" + key + "' must be a string of at most " + maxLength + " characters.");
            return text;
        }

        private static int? OptionalInteger(Dictionary<string, object> doc, string key, int min, int max)
        {
            object value;
            if (doc == null || !doc.TryGetValue(key, out value) || value == null) return null;
            if (!(value is int) && !(value is double))
                throw new FormatException("Identity performance member '" + key + "' must be an integer.");
            double number = Convert.ToDouble(value, CultureInfo.InvariantCulture);
            if (number != Math.Floor(number) || number < min || number > max)
                throw new FormatException("Identity performance member '" + key + "' must be an integer from " + min + " to " + max + ".");
            return (int)number;
        }

        private static double RequiredNumber(Dictionary<string, object> doc, string key, double min, double max)
        {
            object value;
            if (!doc.TryGetValue(key, out value) || value == null || value is bool ||
                !(value is int || value is double || value is float || value is decimal))
                throw new FormatException("Identity voice member '" + key + "' must be a number.");
            double number = Convert.ToDouble(value, CultureInfo.InvariantCulture);
            if (double.IsNaN(number) || double.IsInfinity(number) || number < min || number > max)
                throw new FormatException("Identity voice member '" + key + "' must be from " +
                    min.ToString(CultureInfo.InvariantCulture) + " to " + max.ToString(CultureInfo.InvariantCulture) + ".");
            return number;
        }

        private static int RequiredInteger(Dictionary<string, object> doc, string key, int min, int max)
        {
            double number = RequiredNumber(doc, key, min, max);
            if (number != Math.Floor(number))
                throw new FormatException("Identity voice member '" + key + "' must be an integer.");
            return (int)number;
        }

        private static bool RequiredBoolean(Dictionary<string, object> doc, string key)
        {
            object value;
            if (!doc.TryGetValue(key, out value) || !(value is bool))
                throw new FormatException("Identity voice member '" + key + "' must be a boolean.");
            return (bool)value;
        }

        private static void ValidateVoice(IdentityVoice voice)
        {
            if (voice == null) return;
            ValidateReference(voice.ModelReference, "voice.model_path");
            ValidateReference(voice.IndexReference, "voice.index_path");
            if (string.IsNullOrEmpty(voice.ModelReference))
                throw new FormatException("voice.model_path is required when an identity manages voice.");
            if (!string.Equals(Path.GetExtension(voice.ModelReference), ".pth", StringComparison.OrdinalIgnoreCase))
                throw new FormatException("voice.model_path must reference an RVC .pth model file.");
            if (!string.IsNullOrEmpty(voice.IndexReference) &&
                !string.Equals(Path.GetExtension(voice.IndexReference), ".index", StringComparison.OrdinalIgnoreCase))
                throw new FormatException("voice.index_path must reference a .index retrieval file.");
            if (voice.Pitch < -24.0 || voice.Pitch > 24.0 || voice.Formant < -4.0 || voice.Formant > 4.0 ||
                voice.IndexRate < 0.0 || voice.IndexRate > 1.0 || voice.RmsMix < 0.0 || voice.RmsMix > 1.0 ||
                voice.BlockMs < 40.0 || voice.BlockMs > 250.0 || voice.CrossfadeMs < 20.0 || voice.CrossfadeMs > 120.0 ||
                voice.ExtraMs < 250.0 || voice.ExtraMs > 4000.0 || voice.LatencyBlocks < 1 || voice.LatencyBlocks > 4 ||
                voice.OutputDelayMs < 0.0 || voice.OutputDelayMs > 2000.0)
                throw new FormatException("Voice identity parameters are outside the supported schema v2 ranges.");
        }

        private static void RejectUnknown(Dictionary<string, object> doc, string context, params string[] allowed)
        {
            var valid = new HashSet<string>(allowed, StringComparer.Ordinal);
            foreach (string key in doc.Keys)
                if (!valid.Contains(key))
                    throw new FormatException(context + " contains unsupported member '" + key + "'.");
        }

        private static IdentityAcoustics ParseAcoustics(Dictionary<string, object> doc)
        {
            RejectUnknown(doc, "Identity acoustics", "contract", "mode", "preset", "chain");
            object contract;
            if (!doc.TryGetValue("contract", out contract) || !(contract is int) || (int)contract != 1)
                throw new FormatException("acoustics.contract must be 1.");
            string mode = StringMember(doc, "mode", true, 32);
            if (mode != "legacy" && mode != "acoustic" && mode != "conversion" && mode != "resonance")
                throw new FormatException("acoustics.mode must be legacy, acoustic, conversion, or resonance.");
            string preset = StringMember(doc, "preset", false, 80);
            if (preset != null && (preset.IndexOfAny(new[] { '/', '\\', ':' }) >= 0 || preset.IndexOf("..", StringComparison.Ordinal) >= 0))
                throw new FormatException("acoustics.preset must be a name, not a path.");
            var chain = ObjectMember(doc, "chain", true);
            ValidateAcousticChain(chain);
            return new IdentityAcoustics { Contract = 1, Mode = mode, Preset = preset, Chain = chain };
        }

        private static void ValidateAcousticChain(Dictionary<string, object> chain)
        {
            RejectUnknown(chain, "Acoustic chain", "input_gain_db", "output_gain_db", "master_amount", "realism", "bypass",
                "program_bypass", "noise_suppress", "echo_cancel", "output_delay_ms", "output_mute", "output_volume",
                "micprint", "humanize", "proximity", "roomspace", "ambience", "motion", "sonitrix");
            AcousticNumber(chain, "input_gain_db", -30, 30);
            AcousticNumber(chain, "output_gain_db", -30, 12);
            AcousticNumber(chain, "master_amount", 0, 1);
            AcousticNumber(chain, "realism", 0, 1);
            AcousticNumber(chain, "output_delay_ms", 0, 2000);
            AcousticNumber(chain, "output_volume", 0, 1);
            AcousticFlag(chain, "bypass");
            AcousticFlag(chain, "noise_suppress");
            AcousticFlag(chain, "echo_cancel");
            AcousticFlag(chain, "output_mute");
            object rawBypass;
            if (chain.TryGetValue("program_bypass", out rawBypass))
            {
                if (!(rawBypass is bool)) throw new FormatException("program_bypass must be a boolean.");
                if ((bool)rawBypass) throw new FormatException("program_bypass cannot be enabled in an identity.");
            }
            AcousticObject(chain, "micprint", ValidateMicprint);
            AcousticObject(chain, "humanize", ValidateHumanize);
            AcousticObject(chain, "proximity", ValidateProximity);
            AcousticObject(chain, "roomspace", ValidateRoomspace);
            AcousticObject(chain, "ambience", ValidateAmbience);
            AcousticObject(chain, "motion", ValidateMotion);
            AcousticObject(chain, "sonitrix", ValidateSonitrix);
        }

        private static void ValidateMicprint(Dictionary<string, object> doc)
        {
            RejectUnknown(doc, "micprint", "enabled", "profile", "hp_hz", "lp_hz", "presence_db", "proximity_db", "saturation", "compression", "color_amount", "trim_db");
            AcousticFlag(doc, "enabled");
            AcousticChoice(doc, "profile", "neutral", "clean-desk-mic", "casual-headset", "webcam-mic", "warm-broadcast");
            AcousticNumber(doc, "hp_hz", 20, 800);
            AcousticNumber(doc, "lp_hz", 2000, 20000);
            AcousticNumber(doc, "presence_db", -12, 12);
            AcousticNumber(doc, "proximity_db", -6, 9);
            AcousticNumber(doc, "saturation", 0, 1);
            AcousticNumber(doc, "compression", 0, 1);
            AcousticNumber(doc, "color_amount", 0, 1);
            AcousticNumber(doc, "trim_db", -18, 12);
        }

        private static void ValidateHumanize(Dictionary<string, object> doc)
        {
            RejectUnknown(doc, "humanize", "enabled", "compression", "attack_ms", "release_ms", "expander", "wander", "saturation");
            AcousticFlag(doc, "enabled");
            AcousticNumber(doc, "compression", 0, 1);
            AcousticNumber(doc, "attack_ms", 1, 200);
            AcousticNumber(doc, "release_ms", 20, 2000);
            AcousticNumber(doc, "expander", 0, 1);
            AcousticNumber(doc, "wander", 0, 1);
            AcousticNumber(doc, "saturation", 0, 1);
        }

        private static void ValidateProximity(Dictionary<string, object> doc)
        {
            RejectUnknown(doc, "proximity", "enabled", "mode", "manual_distance_m", "manual_angle_deg", "direct_trim_db", "room_coupling");
            AcousticFlag(doc, "enabled");
            AcousticChoice(doc, "mode", "auto", "manual");
            AcousticNumber(doc, "manual_distance_m", 0.1, 3);
            AcousticNumber(doc, "manual_angle_deg", -90, 90);
            AcousticNumber(doc, "direct_trim_db", -18, 12);
            AcousticNumber(doc, "room_coupling", 0, 1);
        }

        private static void ValidateRoomspace(Dictionary<string, object> doc)
        {
            RejectUnknown(doc, "roomspace", "enabled", "room", "level", "size", "decay_scale", "er_level", "tail_level", "damping_hz");
            AcousticFlag(doc, "enabled");
            AcousticChoice(doc, "room", "bedroom", "home-office", "treated-studio", "small-living-room");
            AcousticNumber(doc, "level", 0, 1);
            AcousticNumber(doc, "size", 0.5, 1.6);
            AcousticNumber(doc, "decay_scale", 0.5, 2);
            AcousticNumber(doc, "er_level", 0, 1);
            AcousticNumber(doc, "tail_level", 0, 1);
            AcousticNumber(doc, "damping_hz", 800, 16000);
        }

        private static void ValidateAmbience(Dictionary<string, object> doc)
        {
            RejectUnknown(doc, "ambience", "enabled", "texture", "level_db", "brightness", "seed");
            AcousticFlag(doc, "enabled");
            AcousticChoice(doc, "texture", "none", "room-tone", "computer-fan", "ventilation", "electric-hum");
            AcousticNumber(doc, "level_db", -80, -6);
            AcousticNumber(doc, "brightness", 0, 1);
            AcousticNumber(doc, "seed", 0, 9007199254740991);
        }

        private static void ValidateMotion(Dictionary<string, object> doc)
        {
            RejectUnknown(doc, "motion", "enabled", "activity", "range", "speed", "speech_aware", "seed");
            AcousticFlag(doc, "enabled");
            AcousticFlag(doc, "speech_aware");
            AcousticNumber(doc, "activity", 0, 1);
            AcousticNumber(doc, "range", 0, 1);
            AcousticNumber(doc, "speed", 0.5, 2);
            AcousticNumber(doc, "seed", 0, 9007199254740991);
        }

        private static void ValidateSonitrix(Dictionary<string, object> doc)
        {
            RejectUnknown(doc, "sonitrix", "enabled", "bypass", "intensity", "profile", "input_db", "output_db", "eq", "compressor", "deesser", "protection", "ceiling_db");
            AcousticFlag(doc, "enabled");
            AcousticFlag(doc, "bypass");
            AcousticFlag(doc, "protection");
            AcousticChoice(doc, "profile", "preserve", "balance", "resilient");
            AcousticNumber(doc, "intensity", 0, 1);
            AcousticNumber(doc, "input_db", -18, 9);
            AcousticNumber(doc, "output_db", -12, 6);
            AcousticNumber(doc, "ceiling_db", -12, -0.1);
            object eq;
            if (doc.TryGetValue("eq", out eq))
            {
                var bands = eq as System.Collections.IList;
                if (bands == null || bands.Count != 6) throw new FormatException("sonitrix.eq must contain six bands.");
                for (int i = 0; i < bands.Count; i++)
                {
                    var band = bands[i] as Dictionary<string, object>;
                    if (band == null) throw new FormatException("sonitrix.eq bands must be objects.");
                    RejectUnknown(band, "sonitrix.eq", "enabled", "hz", "q", "db");
                    AcousticFlag(band, "enabled");
                    AcousticNumber(band, "hz", 40, 20000);
                    AcousticNumber(band, "q", 0.3, 4);
                    AcousticNumber(band, "db", -6, 6);
                }
            }
            AcousticObject(doc, "compressor", delegate(Dictionary<string, object> c) {
                RejectUnknown(c, "sonitrix.compressor", "enabled", "threshold_db", "ratio", "knee_db", "attack_ms", "release_ms", "max_db");
                AcousticFlag(c, "enabled");
                AcousticNumber(c, "threshold_db", -48, -3);
                AcousticNumber(c, "ratio", 1, 3);
                AcousticNumber(c, "knee_db", 0, 12);
                AcousticNumber(c, "attack_ms", 1, 60);
                AcousticNumber(c, "release_ms", 30, 500);
                AcousticNumber(c, "max_db", 0, 6);
            });
            AcousticObject(doc, "deesser", delegate(Dictionary<string, object> d) {
                RejectUnknown(d, "sonitrix.deesser", "enabled", "hz", "sensitivity_db", "attack_ms", "release_ms", "max_db");
                AcousticFlag(d, "enabled");
                AcousticNumber(d, "hz", 4500, 9000);
                AcousticNumber(d, "sensitivity_db", -24, 0);
                AcousticNumber(d, "attack_ms", 0.5, 30);
                AcousticNumber(d, "release_ms", 20, 250);
                AcousticNumber(d, "max_db", 0, 5);
            });
        }

        private static void AcousticObject(Dictionary<string, object> doc, string key, Action<Dictionary<string, object>> validate)
        {
            object value;
            if (!doc.TryGetValue(key, out value)) return;
            var child = value as Dictionary<string, object>;
            if (child == null) throw new FormatException(key + " must be an object.");
            validate(child);
        }

        private static void AcousticFlag(Dictionary<string, object> doc, string key)
        {
            object value;
            if (!doc.TryGetValue(key, out value)) return;
            if (!(value is bool)) throw new FormatException(key + " must be a boolean.");
        }

        private static void AcousticChoice(Dictionary<string, object> doc, string key, params string[] choices)
        {
            object value;
            if (!doc.TryGetValue(key, out value)) return;
            string text = value as string;
            if (text == null || Array.IndexOf(choices, text) < 0)
                throw new FormatException(key + " has an unsupported value.");
        }

        private static void AcousticNumber(Dictionary<string, object> doc, string key, double min, double max)
        {
            object value;
            if (!doc.TryGetValue(key, out value) || value == null) return;
            double number;
            if (value is int) number = (int)value;
            else if (value is long) number = (long)value;
            else if (value is double) number = (double)value;
            else if (value is decimal) number = (double)(decimal)value;
            else throw new FormatException(key + " must be a number.");
            if (double.IsNaN(number) || double.IsInfinity(number) || number < min || number > max)
                throw new FormatException(key + " is outside " + min.ToString(CultureInfo.InvariantCulture) + ".." + max.ToString(CultureInfo.InvariantCulture) + ".");
        }

        private static IdentityRecord FromDocument(Dictionary<string, object> doc)
        {
            RejectUnknown(doc, "Identity document", "schema_version", "kind", "id", "name", "created_utc", "modified_utc",
                "compatibility", "face", "appearance", "makeup", "performance", "preview", "voice", "acoustics", "notes");
            object version;
            if (!doc.TryGetValue("schema_version", out version) || !(version is int) ||
                (int)version < MinimumReadableSchemaVersion || (int)version > SchemaVersion)
                throw new FormatException("Unsupported identity schema version. Expected an integer from 1 through " + SchemaVersion + ".");
            int documentVersion = (int)version;
            if (StringMember(doc, "kind", true, 64) != Kind)
                throw new FormatException("This file is not a FLUXFORM identity.");
            string id = StringMember(doc, "id", true, 80);
            Guid parsed;
            if (!Guid.TryParse(id, out parsed)) throw new FormatException("Identity id must be a GUID.");
            var record = new IdentityRecord { Id = parsed.ToString("D") };
            record.Name = NormalizeName(StringMember(doc, "name", true, 80));
            record.CreatedUtc = StringMember(doc, "created_utc", false, 40) ?? UtcNow();
            record.ModifiedUtc = StringMember(doc, "modified_utc", false, 40) ?? record.CreatedUtc;

            var compatibility = ObjectMember(doc, "compatibility", false);
            if (compatibility != null)
            {
                RejectUnknown(compatibility, "Identity compatibility", "application", "minimum_version", "parameter_registry_schema", "parameter_count");
                object registrySchema;
                if (compatibility.TryGetValue("parameter_registry_schema", out registrySchema) &&
                    (!(registrySchema is int) || (int)registrySchema != 1))
                    throw new FormatException("Identity compatibility requires an unsupported parameter registry schema.");
            }

            var face = ObjectMember(doc, "face", false);
            if (face != null)
            {
                RejectUnknown(face, "Identity face", "avatar_path", "source_kind", "embedded_avatar");
                record.AvatarReference = StringMember(face, "avatar_path", false, 1024);
                ValidateReference(record.AvatarReference, "face.avatar_path");
                string sourceKind = StringMember(face, "source_kind", false, 32);
                if (sourceKind != null && sourceKind != "image" && sourceKind != "camera-only")
                    throw new FormatException("face.source_kind must be image or camera-only.");
            }

            var appearance = ObjectMember(doc, "appearance", true);
            var values = ObjectMember(appearance, "values", true);
            foreach (string key in appearance.Keys)
                if (key != "values") throw new FormatException("Identity appearance contains unsupported member '" + key + "'.");
            record.Appearance = Profiles.CoerceValueTable(values, false);

            var makeup = ObjectMember(doc, "makeup", false);
            if (makeup != null)
            {
                RejectUnknown(makeup, "Identity makeup", "preset", "enabled", "identity_swap");
                record.MakeupPreset = StringMember(makeup, "preset", false, 80) ?? "Custom";
                object enabled;
                if (makeup.TryGetValue("enabled", out enabled) && !(enabled is bool))
                    throw new FormatException("makeup.enabled must be a boolean when present.");
                object swap;
                if (makeup.TryGetValue("identity_swap", out swap) && !(swap is bool))
                    throw new FormatException("makeup.identity_swap must be a boolean when present.");
            }
            else record.MakeupPreset = "Custom";

            var performance = ObjectMember(doc, "performance", false);
            if (performance != null)
            {
                RejectUnknown(performance, "Identity performance", "capture_width", "capture_height", "capture_fps");
                record.PreferredWidth = OptionalInteger(performance, "capture_width", 320, 1920);
                record.PreferredHeight = OptionalInteger(performance, "capture_height", 240, 1080);
                record.PreferredFps = OptionalInteger(performance, "capture_fps", 1, 60);
            }

            var preview = ObjectMember(doc, "preview", false);
            if (preview != null)
            {
                RejectUnknown(preview, "Identity preview", "file", "sha256", "width", "height", "embedded_preview");
                record.PreviewReference = StringMember(preview, "file", false, 1024);
                ValidateReference(record.PreviewReference, "preview.file");
            }

            var voice = ObjectMember(doc, "voice", false);
            if (voice != null)
            {
                if (documentVersion < 2)
                    throw new FormatException("Identity schema v1 does not support voice state.");
                RejectUnknown(voice, "Identity voice", "model_path", "index_path", "pitch", "formant",
                    "index_rate", "rms_mix", "block_ms", "crossfade_ms", "extra_ms", "latency_blocks",
                    "noise_suppress", "echo_cancel", "output_delay_ms");
                record.Voice = new IdentityVoice {
                    ModelReference = StringMember(voice, "model_path", true, 1024),
                    IndexReference = StringMember(voice, "index_path", false, 1024),
                    Pitch = RequiredNumber(voice, "pitch", -24.0, 24.0),
                    Formant = RequiredNumber(voice, "formant", -4.0, 4.0),
                    IndexRate = RequiredNumber(voice, "index_rate", 0.0, 1.0),
                    RmsMix = RequiredNumber(voice, "rms_mix", 0.0, 1.0),
                    BlockMs = RequiredNumber(voice, "block_ms", 40.0, 250.0),
                    CrossfadeMs = RequiredNumber(voice, "crossfade_ms", 20.0, 120.0),
                    ExtraMs = RequiredNumber(voice, "extra_ms", 250.0, 4000.0),
                    LatencyBlocks = RequiredInteger(voice, "latency_blocks", 1, 4),
                    NoiseSuppress = RequiredBoolean(voice, "noise_suppress"),
                    EchoCancel = RequiredBoolean(voice, "echo_cancel"),
                    OutputDelayMs = RequiredNumber(voice, "output_delay_ms", 0.0, 2000.0)
                };
                ValidateVoice(record.Voice);
            }

            var acoustics = ObjectMember(doc, "acoustics", false);
            if (acoustics != null)
            {
                if (documentVersion < 3)
                    throw new FormatException("Acoustic identity state requires schema version 3.");
                record.Acoustics = ParseAcoustics(acoustics);
            }
            return record;
        }

        public static IdentityRecord Load(string path, string root)
        {
            var info = new FileInfo(path);
            if (!info.Exists) throw new FileNotFoundException("Identity file not found.", path);
            if (info.Length > MaxDocumentBytes)
                throw new FormatException("Identity files must be 32 MiB or smaller.");
            string text;
            using (var input = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read))
            using (var reader = new StreamReader(input, new UTF8Encoding(false, true)))
                text = reader.ReadToEnd();
            return FromDocument(Profiles.StrictJsonObject(text, "the FLUXFORM identity"));
        }

        public static List<IdentityLibraryEntry> List(string root)
        {
            var result = new List<IdentityLibraryEntry>();
            string folder = Folder(root);
            if (!Directory.Exists(folder)) return result;
            string[] files;
            try { files = Directory.GetFiles(folder, "*.json", SearchOption.TopDirectoryOnly); }
            catch (Exception) { return result; }
            Array.Sort(files, StringComparer.OrdinalIgnoreCase);
            foreach (string file in files)
            {
                var entry = new IdentityLibraryEntry { Path = file };
                try { entry.Record = Load(file, root); }
                catch (Exception error) { entry.Error = error.Message; }
                result.Add(entry);
            }
            return result;
        }

        private static string Escape(string value)
        {
            var text = new StringBuilder(value.Length + 2);
            text.Append('"');
            foreach (char c in value)
            {
                switch (c)
                {
                    case '"': text.Append("\\\""); break;
                    case '\\': text.Append("\\\\"); break;
                    case '\b': text.Append("\\b"); break;
                    case '\f': text.Append("\\f"); break;
                    case '\n': text.Append("\\n"); break;
                    case '\r': text.Append("\\r"); break;
                    case '\t': text.Append("\\t"); break;
                    default:
                        if (c < ' ') text.Append("\\u").Append(((int)c).ToString("x4", CultureInfo.InvariantCulture));
                        else text.Append(c);
                        break;
                }
            }
            text.Append('"');
            return text.ToString();
        }

        private static void WriteJson(object value, StringBuilder output, int indent)
        {
            if (value == null) { output.Append("null"); return; }
            if (value is bool) { output.Append((bool)value ? "true" : "false"); return; }
            if (value is string) { output.Append(Escape((string)value)); return; }
            if (value is int || value is long)
            {
                output.Append(Convert.ToString(value, CultureInfo.InvariantCulture));
                return;
            }
            if (value is double || value is float || value is decimal)
            {
                double number = Convert.ToDouble(value, CultureInfo.InvariantCulture);
                output.Append(number.ToString("R", CultureInfo.InvariantCulture));
                return;
            }
            var table = value as Dictionary<string, object>;
            if (table != null)
            {
                if (table.Count == 0) { output.Append("{}"); return; }
                output.Append("{\n");
                var keys = table.Keys.OrderBy(k => k, StringComparer.Ordinal).ToList();
                for (int i = 0; i < keys.Count; i++)
                {
                    output.Append(' ', indent + 2).Append(Escape(keys[i])).Append(": ");
                    WriteJson(table[keys[i]], output, indent + 2);
                    if (i + 1 < keys.Count) output.Append(',');
                    output.Append('\n');
                }
                output.Append(' ', indent).Append('}');
                return;
            }
            var list = value as System.Collections.IList;
            if (list != null)
            {
                output.Append('[');
                for (int i = 0; i < list.Count; i++)
                {
                    if (i != 0) output.Append(", ");
                    WriteJson(list[i], output, indent);
                }
                output.Append(']');
                return;
            }
            throw new InvalidOperationException("Unsupported identity JSON value type " + value.GetType().FullName);
        }

        public static string RenderJson(Dictionary<string, object> document)
        {
            var output = new StringBuilder(8192);
            WriteJson(document, output, 0);
            output.Append('\n');
            return output.ToString();
        }

        private static Dictionary<string, object> BaseDocument(IdentityRecord record)
        {
            var document = new Dictionary<string, object>(StringComparer.Ordinal);
            int schema = record.Voice == null ? MinimumReadableSchemaVersion : 2;
            if (record.Acoustics != null) schema = SchemaVersion;
            document["schema_version"] = schema;
            document["kind"] = Kind;
            document["id"] = record.Id;
            document["name"] = record.Name;
            document["created_utc"] = record.CreatedUtc;
            document["modified_utc"] = record.ModifiedUtc;
            document["compatibility"] = new Dictionary<string, object> {
                { "application", "FLUXFORM PORTAL" },
                { "minimum_version", "1.0.0" },
                { "parameter_registry_schema", 1 },
                { "parameter_count", Registry.Params.Length }
            };
            document["face"] = new Dictionary<string, object> {
                { "avatar_path", record.AvatarReference },
                { "source_kind", string.IsNullOrEmpty(record.AvatarReference) ? "camera-only" : "image" }
            };
            document["appearance"] = new Dictionary<string, object> {
                { "values", Profiles.Clone(record.Appearance) }
            };
            document["makeup"] = new Dictionary<string, object> {
                { "preset", record.MakeupPreset },
                { "enabled", Profiles.GetBool(record.Appearance, "cosmetrix_enabled") },
                { "identity_swap", Profiles.GetBool(record.Appearance, "cosmetrix_identity_swap") }
            };
            if (record.PreferredWidth != null || record.PreferredHeight != null || record.PreferredFps != null)
            {
                var performance = new Dictionary<string, object>();
                if (record.PreferredWidth != null) performance["capture_width"] = record.PreferredWidth.Value;
                if (record.PreferredHeight != null) performance["capture_height"] = record.PreferredHeight.Value;
                if (record.PreferredFps != null) performance["capture_fps"] = record.PreferredFps.Value;
                document["performance"] = performance;
            }
            if (!string.IsNullOrEmpty(record.PreviewReference))
                document["preview"] = new Dictionary<string, object> { { "file", record.PreviewReference } };
            if (record.Voice != null)
            {
                var voice = new Dictionary<string, object> {
                    { "model_path", record.Voice.ModelReference },
                    { "pitch", record.Voice.Pitch },
                    { "formant", record.Voice.Formant },
                    { "index_rate", record.Voice.IndexRate },
                    { "rms_mix", record.Voice.RmsMix },
                    { "block_ms", record.Voice.BlockMs },
                    { "crossfade_ms", record.Voice.CrossfadeMs },
                    { "extra_ms", record.Voice.ExtraMs },
                    { "latency_blocks", record.Voice.LatencyBlocks },
                    { "noise_suppress", record.Voice.NoiseSuppress },
                    { "echo_cancel", record.Voice.EchoCancel },
                    { "output_delay_ms", record.Voice.OutputDelayMs }
                };
                if (!string.IsNullOrEmpty(record.Voice.IndexReference)) voice["index_path"] = record.Voice.IndexReference;
                document["voice"] = voice;
            }
            if (record.Acoustics != null)
            {
                var acoustics = new Dictionary<string, object> {
                    { "contract", record.Acoustics.Contract },
                    { "mode", record.Acoustics.Mode },
                    { "chain", record.Acoustics.Chain }
                };
                if (!string.IsNullOrEmpty(record.Acoustics.Preset)) acoustics["preset"] = record.Acoustics.Preset;
                document["acoustics"] = acoustics;
            }
            return document;
        }

        internal static void WriteAtomicBytes(string path, byte[] bytes)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path));
            string temp = Path.Combine(Path.GetDirectoryName(path), ".identity-" + Guid.NewGuid().ToString("N") + ".tmp");
            try
            {
                using (var output = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                {
                    output.Write(bytes, 0, bytes.Length);
                    output.Flush(true);
                }
                if (File.Exists(path)) File.Replace(temp, path, path + ".bak");
                else File.Move(temp, path);
            }
            finally
            {
                if (File.Exists(temp)) File.Delete(temp);
            }
        }

        private static void WriteAtomicText(string path, string text)
        {
            WriteAtomicBytes(path, new UTF8Encoding(false).GetBytes(text));
        }

        public static string Save(string root, IdentityRecord record)
        {
            ValidateReference(record.AvatarReference, "face.avatar_path");
            ValidateReference(record.PreviewReference, "preview.file");
            ValidateVoice(record.Voice);
            if (record.Acoustics != null)
            {
                if (record.Acoustics.Contract != 1)
                    throw new FormatException("acoustics.contract must be 1.");
                if (record.Acoustics.Chain == null)
                    throw new FormatException("acoustics.chain is required.");
                ValidateAcousticChain(record.Acoustics.Chain);
            }
            record.Appearance = Profiles.CoerceValueTable(record.Appearance, false);
            record.ModifiedUtc = UtcNow();
            string path = PathFor(root, record.Id);
            WriteAtomicText(path, RenderJson(BaseDocument(record)));
            return path;
        }

        private static string Sha256(byte[] bytes)
        {
            using (var sha = SHA256.Create())
                return BitConverter.ToString(sha.ComputeHash(bytes)).Replace("-", "").ToLowerInvariant();
        }

        private static Dictionary<string, object> EmbeddedDocument(string path, string field)
        {
            var info = new FileInfo(path);
            if (!info.Exists) throw new FileNotFoundException("Cannot embed missing " + field + ": " + path);
            if (info.Length > MaxEmbeddedAssetBytes)
                throw new FormatException(Path.GetFileName(path) + " is larger than the 16 MiB embedded asset limit.");
            byte[] bytes = File.ReadAllBytes(path);
            return new Dictionary<string, object> {
                { "file_name", Path.GetFileName(path) },
                { "byte_count", bytes.Length },
                { "sha256", Sha256(bytes) },
                { "data_base64", Convert.ToBase64String(bytes) }
            };
        }

        public static void Export(string root, IdentityRecord record, string target, bool embedAvatar, bool embedPreview)
        {
            var document = BaseDocument(record);
            if (embedAvatar && !string.IsNullOrEmpty(record.AvatarReference))
            {
                string avatar = ResolveAvatar(root, record);
                if (avatar != null && File.Exists(avatar))
                    ((Dictionary<string, object>)document["face"])["embedded_avatar"] = EmbeddedDocument(avatar, "avatar");
            }
            if (embedPreview && !string.IsNullOrEmpty(record.PreviewReference))
            {
                string preview = ResolvePreview(root, record);
                if (preview != null && File.Exists(preview))
                    ((Dictionary<string, object>)document["preview"])["embedded_preview"] = EmbeddedDocument(preview, "preview");
            }
            string rendered = RenderJson(document);
            if (new UTF8Encoding(false).GetByteCount(rendered) > MaxDocumentBytes)
                throw new FormatException("The portable identity export exceeds the 32 MiB import limit. Use configuration-only export or reduce embedded image sizes.");
            WriteAtomicText(target, rendered);
        }

        private static string ValidateImageExtension(string fileName, string field)
        {
            string name = Path.GetFileName(fileName ?? "");
            if (name != fileName || string.IsNullOrEmpty(name))
                throw new FormatException(field + ".file_name must not contain path separators.");
            string extension = Path.GetExtension(name);
            if (!ImageExtensions.Contains(extension))
                throw new FormatException(field + " uses unsupported image extension '" + extension + "'.");
            return extension.ToLowerInvariant();
        }

        private static byte[] DecodeEmbedded(Dictionary<string, object> embedded, string field)
        {
            if (embedded == null) return null;
            RejectUnknown(embedded, field, "file_name", "byte_count", "sha256", "data_base64");
            string fileName = StringMember(embedded, "file_name", true, 260);
            ValidateImageExtension(fileName, field);
            string encoded = StringMember(embedded, "data_base64", true, 24 * 1024 * 1024);
            string expectedHash = StringMember(embedded, "sha256", true, 64);
            byte[] bytes;
            try { bytes = Convert.FromBase64String(encoded); }
            catch (FormatException) { throw new FormatException(field + ".data_base64 is malformed."); }
            if (bytes.Length == 0 || bytes.Length > MaxEmbeddedAssetBytes)
                throw new FormatException(field + " exceeds the 16 MiB embedded asset limit.");
            object count;
            if (!embedded.TryGetValue("byte_count", out count) || Convert.ToInt32(count, CultureInfo.InvariantCulture) != bytes.Length)
                throw new FormatException(field + ".byte_count does not match the embedded data.");
            if (!string.Equals(expectedHash, Sha256(bytes), StringComparison.OrdinalIgnoreCase))
                throw new FormatException(field + ".sha256 does not match the embedded data.");
            try
            {
                using (var memory = new MemoryStream(bytes, false))
                using (var image = Image.FromStream(memory, false, false))
                {
                    if (image.Width <= 0 || image.Height <= 0 || image.Width > 16384 || image.Height > 16384 ||
                        (long)image.Width * image.Height > 80000000L)
                        throw new FormatException(field + " does not contain a readable image within the 16384×16384 / 80 MP safety limit.");
                }
            }
            catch (ArgumentException) { throw new FormatException(field + " does not contain a readable image."); }
            catch (System.Runtime.InteropServices.ExternalException) { throw new FormatException(field + " does not contain a readable image."); }
            return bytes;
        }

        private static Dictionary<string, object> EmbeddedIn(Dictionary<string, object> document, string section, string key)
        {
            var parent = ObjectMember(document, section, false);
            object raw;
            if (parent == null || !parent.TryGetValue(key, out raw) || raw == null) return null;
            var embedded = raw as Dictionary<string, object>;
            if (embedded == null) throw new FormatException(section + "." + key + " must be an object.");
            return embedded;
        }

        private static string WriteEmbeddedAsset(string root, IdentityRecord record, Dictionary<string, object> embedded,
            string field, string folder, bool preview)
        {
            if (embedded == null) return null;
            byte[] bytes = DecodeEmbedded(embedded, field);
            string extension = ValidateImageExtension(StringMember(embedded, "file_name", true, 260), field);
            Directory.CreateDirectory(folder);
            string target = Path.Combine(folder, (preview ? "preview-" : "identity-") + record.Id + extension);
            WriteAtomicBytes(target, bytes);
            return PortableReference(root, target);
        }

        public static IdentityRecord Import(string root, string importPath, out string savedPath)
        {
            var info = new FileInfo(importPath);
            if (!info.Exists) throw new FileNotFoundException("Identity import not found.", importPath);
            if (info.Length > MaxDocumentBytes)
                throw new FormatException("Identity imports must be 32 MiB or smaller.");
            string text = File.ReadAllText(importPath, Encoding.UTF8);
            var document = Profiles.StrictJsonObject(text, "the imported FLUXFORM identity");
            var embeddedAvatar = EmbeddedIn(document, "face", "embedded_avatar");
            var embeddedPreview = EmbeddedIn(document, "preview", "embedded_preview");
            var record = FromDocument(document);

            // Imports never overwrite a local identity.  A fresh identifier also
            // prevents an imported document from targeting an existing preview or
            // asset through identifier collision.
            record.Id = Guid.NewGuid().ToString("D");
            string importedAvatar = WriteEmbeddedAsset(root, record, embeddedAvatar, "face.embedded_avatar",
                ImportedFaceFolder(root), false);
            if (importedAvatar != null) record.AvatarReference = importedAvatar;
            string importedPreview = WriteEmbeddedAsset(root, record, embeddedPreview, "preview.embedded_preview",
                PreviewFolder(root), true);
            if (importedPreview != null) record.PreviewReference = importedPreview;
            record.CreatedUtc = record.CreatedUtc ?? UtcNow();
            record.ModifiedUtc = UtcNow();
            savedPath = Save(root, record);
            return record;
        }

        public static List<string> MissingAssets(string root, IdentityRecord record)
        {
            var missing = new List<string>();
            string avatar = ResolveAvatar(root, record);
            if (!string.IsNullOrEmpty(avatar) && !File.Exists(avatar)) missing.Add("source image: " + avatar);
            string preview = ResolvePreview(root, record);
            if (!string.IsNullOrEmpty(preview) && !File.Exists(preview)) missing.Add("preview: " + preview);
            return missing;
        }

        public static List<string> MissingVoiceAssets(string root, IdentityRecord record)
        {
            var missing = new List<string>();
            if (record == null || record.Voice == null) return missing;
            string model = ResolveReference(root, record.Voice.ModelReference);
            if (string.IsNullOrEmpty(model) || !File.Exists(model)) missing.Add("voice model: " + (model ?? record.Voice.ModelReference));
            string index = ResolveReference(root, record.Voice.IndexReference);
            if (!string.IsNullOrEmpty(record.Voice.IndexReference) &&
                (string.IsNullOrEmpty(index) || !File.Exists(index))) missing.Add("voice index: " + (index ?? record.Voice.IndexReference));
            return missing;
        }

        public static bool SameConfiguration(string root, IdentityRecord record, Dictionary<string, object> appearance, string avatarPath)
        {
            if (record == null) return false;
            string stored = ResolveAvatar(root, record);
            return Profiles.Equal(record.Appearance, appearance) &&
                string.Equals(stored ?? "", avatarPath ?? "", StringComparison.OrdinalIgnoreCase);
        }
    }
}
