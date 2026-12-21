using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Web.Script.Serialization;

namespace Fluxform
{
    internal enum SymmetrixRecipeKind
    {
        MakeupStrength,
        SkinUniformity,
        SkinFinishPaired,
        SkinFinishCoefficient,
        ShapeStrength
    }

    internal sealed class SymmetrixRecipeMember
    {
        public string Id;
        public string GateId;
        public bool Optional;
        public double Weight = 1.0;

        public SymmetrixRecipeMember(string id, string gateId = null, bool optional = false, double weight = 1.0)
        {
            Id = id;
            GateId = gateId;
            Optional = optional;
            Weight = weight;
        }
    }

    internal sealed class SymmetrixRecipeDefinition
    {
        public string Id;
        public int Version;
        public string Title;
        public SymmetrixRecipeKind Kind;
        public string Curve;
        public double MinOffset;
        public double MaxOffset;
        public string Unit;
        public string LowLabel;
        public string CenterLabel;
        public string HighLabel;
        public bool Experimental;
        public bool CommonHeadroom;
        public double EasedK;
        public double CoefficientScale;
        public double TextureWeight;
        public bool TargetsEffectiveCoefficient;
        public SymmetrixRecipeMember[] Members;
        public string[] DomainGateIds = new string[0];
        public string[] ContextIds = new string[0];
        public string[] FixtureIds = new string[0];

        public bool ContainsMember(string id)
        {
            return Members != null && Members.Any(m => m.Id == id);
        }
    }

    internal static class SymmetrixRecipes
    {
        public const string MakeupLinearId = "macro.makeup_strength.linear";
        public const string MakeupCommonHeadroomId = "macro.makeup_strength.common_headroom";
        public const string MakeupEasedId = "macro.makeup_strength.eased";
        public const string SkinUniformityId = "macro.skin_finish.uniformity_only";
        public const string SkinPairedId = "macro.skin_finish.paired";
        public const string SkinCoefficientId = "macro.skin_finish.coefficient";
        public const string SkinCoefficientV2Id = "macro.skin_finish.coefficient.effective_v2";
        public const string SkinCoefficientV3Id = "macro.skin_finish.coefficient.effective_v3_restricted";
        public const string SkinCoefficientV4Id = "macro.skin_finish.coefficient.effective_v4_conservative";
        public const string ShapeCoreId = "macro.shape_strength.geometry";
        public const string ShapeWithLipsId = "macro.shape_strength.geometry_lips";
        public const string ShapeEasedId = "macro.shape_strength.geometry_lips_eased";

        private static SymmetrixRecipeMember[] MakeupMembers()
        {
            return new[] {
                new SymmetrixRecipeMember("complexion_foundation_intensity", "complexion_foundation_enabled"),
                new SymmetrixRecipeMember("complexion_blush_intensity", "complexion_blush_enabled"),
                new SymmetrixRecipeMember("lip_color_opacity", "lip_color_enabled"),
                new SymmetrixRecipeMember("eyeshadow_intensity", "eyeshadow_enabled"),
                new SymmetrixRecipeMember("eyebrow_intensity", "eyebrow_enabled"),
                new SymmetrixRecipeMember("complexion_contour_intensity", "complexion_contour_enabled", true),
                new SymmetrixRecipeMember("complexion_highlight_intensity", "complexion_highlight_enabled", true),
                new SymmetrixRecipeMember("lip_gradient_intensity", "lip_gradient_enabled", true),
                new SymmetrixRecipeMember("creative_freckles_opacity", "creative_freckles_enabled", true)
            };
        }

        private static SymmetrixRecipeMember[] SkinMembers()
        {
            return new[] {
                new SymmetrixRecipeMember("look_uniformity"),
                new SymmetrixRecipeMember("look_texture_preservation")
            };
        }

        private static SymmetrixRecipeDefinition Makeup(string id, bool commonHeadroom, bool experimental, double easedK = 0.0)
        {
            return new SymmetrixRecipeDefinition {
                Id = id,
                Version = 1,
                Title = "Makeup Strength",
                Kind = SymmetrixRecipeKind.MakeupStrength,
                Curve = easedK != 0.0 ? "eased-relative-independent-bounds" :
                    commonHeadroom ? "linear-relative-common-headroom" : "linear-relative-independent-bounds",
                MinOffset = -100,
                MaxOffset = 50,
                Unit = "%",
                LowLabel = "Less",
                CenterLabel = "Starting look",
                HighLabel = "More",
                Experimental = experimental,
                CommonHeadroom = commonHeadroom,
                EasedK = easedK,
                Members = MakeupMembers(),
                DomainGateIds = new[] { "cosmetrix_enabled" },
                FixtureIds = new[] { "makeup.reference.linear", "makeup.disabled-member", "makeup.zero-roundtrip", "makeup.exclusions" }
            };
        }

        public static SymmetrixRecipeDefinition[] All()
        {
            return new[] {
                Makeup(MakeupLinearId, false, false),
                Makeup(MakeupCommonHeadroomId, true, true),
                Makeup(MakeupEasedId, false, true, 0.40),
                new SymmetrixRecipeDefinition {
                    Id = SkinUniformityId,
                    Version = 1,
                    Title = "Skin Finish",
                    Kind = SymmetrixRecipeKind.SkinUniformity,
                    Curve = "uniformity-additive-single-axis",
                    MinOffset = -100,
                    MaxOffset = 100,
                    Unit = "pt",
                    LowLabel = "Textured",
                    CenterLabel = "Starting look",
                    HighLabel = "Polished",
                    Experimental = true,
                    Members = SkinMembers(),
                    DomainGateIds = new[] { "neotrix_enabled", "refinement_enabled" },
                    ContextIds = new[] { "neotrix_strength" },
                    FixtureIds = new[] { "skin.u42-t67-crease28", "skin.master-0-50-100", "skin.zero-roundtrip" }
                },
                new SymmetrixRecipeDefinition {
                    Id = SkinPairedId,
                    Version = 1,
                    Title = "Skin Finish",
                    Kind = SymmetrixRecipeKind.SkinFinishPaired,
                    Curve = "paired-u-plus-t-half-negative",
                    MinOffset = -100,
                    MaxOffset = 100,
                    Unit = "pt",
                    LowLabel = "Textured",
                    CenterLabel = "Starting look",
                    HighLabel = "Polished",
                    Experimental = true,
                    Members = SkinMembers(),
                    DomainGateIds = new[] { "neotrix_enabled", "refinement_enabled" },
                    ContextIds = new[] { "neotrix_strength" },
                    FixtureIds = new[] { "skin.u42-t67-crease28", "skin.master-0-50-100", "skin.zero-roundtrip" }
                },
                new SymmetrixRecipeDefinition {
                    Id = SkinCoefficientId,
                    Version = 1,
                    Title = "Skin Finish",
                    Kind = SymmetrixRecipeKind.SkinFinishCoefficient,
                    Curve = "minimum-displacement-detail-coefficient",
                    MinOffset = -100,
                    MaxOffset = 100,
                    Unit = "pt",
                    LowLabel = "Textured",
                    CenterLabel = "Starting look",
                    HighLabel = "Polished",
                    Experimental = true,
                    CoefficientScale = 0.07,
                    TextureWeight = 4.0,
                    Members = SkinMembers(),
                    DomainGateIds = new[] { "neotrix_enabled", "refinement_enabled" },
                    ContextIds = new[] { "neotrix_strength" },
                    FixtureIds = new[] { "skin.u42-t67-crease28", "skin.master-0-50-100", "skin.zero-roundtrip", "skin.discriminating-vector" }
                },
                new SymmetrixRecipeDefinition {
                    Id = SkinCoefficientV2Id,
                    Version = 2,
                    Title = "Skin Finish",
                    Kind = SymmetrixRecipeKind.SkinFinishCoefficient,
                    Curve = "minimum-displacement-effective-detail-coefficient",
                    MinOffset = -100,
                    MaxOffset = 100,
                    Unit = "pt",
                    LowLabel = "Textured",
                    CenterLabel = "Starting look",
                    HighLabel = "Polished",
                    Experimental = true,
                    CoefficientScale = 0.007,
                    TextureWeight = 4.0,
                    TargetsEffectiveCoefficient = true,
                    Members = SkinMembers(),
                    DomainGateIds = new[] { "neotrix_enabled", "refinement_enabled" },
                    ContextIds = new[] { "neotrix_strength" },
                    FixtureIds = new[] { "skin.u42-t67-crease28", "skin.master-0-50-100", "skin.zero-roundtrip", "skin.discriminating-vector", "skin.effective-coefficient" }
                },
                new SymmetrixRecipeDefinition {
                    Id = SkinCoefficientV3Id,
                    Version = 3,
                    Title = "Skin Finish",
                    Kind = SymmetrixRecipeKind.SkinFinishCoefficient,
                    Curve = "minimum-displacement-effective-detail-coefficient-restricted",
                    MinOffset = -25,
                    MaxOffset = 25,
                    Unit = "pt",
                    LowLabel = "Textured",
                    CenterLabel = "Starting look",
                    HighLabel = "Polished",
                    Experimental = true,
                    CoefficientScale = 0.007,
                    TextureWeight = 4.0,
                    TargetsEffectiveCoefficient = true,
                    Members = SkinMembers(),
                    DomainGateIds = new[] { "neotrix_enabled", "refinement_enabled" },
                    ContextIds = new[] { "neotrix_strength" },
                    FixtureIds = new[] { "skin.u42-t67-crease28", "skin.master-0-50-100", "skin.zero-roundtrip", "skin.effective-coefficient", "skin.synthetic-motion" }
                },
                new SymmetrixRecipeDefinition {
                    Id = SkinCoefficientV4Id,
                    Version = 4,
                    Title = "Skin Finish",
                    Kind = SymmetrixRecipeKind.SkinFinishCoefficient,
                    Curve = "minimum-displacement-effective-detail-coefficient-conservative",
                    MinOffset = -25,
                    MaxOffset = 25,
                    Unit = "pt",
                    LowLabel = "Textured",
                    CenterLabel = "Starting look",
                    HighLabel = "Polished",
                    Experimental = true,
                    CoefficientScale = 0.004,
                    TextureWeight = 4.0,
                    TargetsEffectiveCoefficient = true,
                    Members = SkinMembers(),
                    DomainGateIds = new[] { "neotrix_enabled", "refinement_enabled" },
                    ContextIds = new[] { "neotrix_strength" },
                    FixtureIds = new[] { "skin.u42-t67-crease28", "skin.master-0-50-100", "skin.zero-roundtrip", "skin.effective-coefficient", "skin.edge-saturation", "skin.synthetic-motion" }
                },
                new SymmetrixRecipeDefinition {
                    Id = ShapeCoreId,
                    Version = 1,
                    Title = "Shape Strength",
                    Kind = SymmetrixRecipeKind.ShapeStrength,
                    Curve = "linear-relative-signed-geometry-core",
                    MinOffset = -100,
                    MaxOffset = 50,
                    Unit = "%",
                    LowLabel = "Softer",
                    CenterLabel = "Starting look",
                    HighLabel = "Stronger",
                    Experimental = true,
                    Members = new[] {
                        new SymmetrixRecipeMember("jaw_width"),
                        new SymmetrixRecipeMember("eye_width")
                    },
                    DomainGateIds = new[] { "neotrix_enabled", "refinement_enabled" },
                    ContextIds = new[] { "neotrix_strength" },
                    FixtureIds = new[] { "shape.reference-gain", "shape.zero-roundtrip", "shape.extended-sculpt" }
                },
                new SymmetrixRecipeDefinition {
                    Id = ShapeWithLipsId,
                    Version = 1,
                    Title = "Shape Strength",
                    Kind = SymmetrixRecipeKind.ShapeStrength,
                    Curve = "linear-relative-signed-geometry-with-liptrix",
                    MinOffset = -100,
                    MaxOffset = 50,
                    Unit = "%",
                    LowLabel = "Softer",
                    CenterLabel = "Starting look",
                    HighLabel = "Stronger",
                    Experimental = true,
                    Members = new[] {
                        new SymmetrixRecipeMember("jaw_width"),
                        new SymmetrixRecipeMember("eye_width"),
                        new SymmetrixRecipeMember("lip_upper_fullness", "liptrix_enabled"),
                        new SymmetrixRecipeMember("lip_lower_fullness", "liptrix_enabled")
                    },
                    DomainGateIds = new[] { "neotrix_enabled", "refinement_enabled" },
                    ContextIds = new[] { "neotrix_strength" },
                    FixtureIds = new[] { "shape.reference-gain", "shape.asymmetric-lips", "shape.master-disabled" }
                },
                new SymmetrixRecipeDefinition {
                    Id = ShapeEasedId,
                    Version = 1,
                    Title = "Shape Strength",
                    Kind = SymmetrixRecipeKind.ShapeStrength,
                    Curve = "eased-relative-signed-geometry-with-liptrix",
                    MinOffset = -100,
                    MaxOffset = 50,
                    Unit = "%",
                    LowLabel = "Softer",
                    CenterLabel = "Starting look",
                    HighLabel = "Stronger",
                    Experimental = true,
                    EasedK = 0.40,
                    Members = new[] {
                        new SymmetrixRecipeMember("jaw_width"),
                        new SymmetrixRecipeMember("eye_width"),
                        new SymmetrixRecipeMember("lip_upper_fullness", "liptrix_enabled"),
                        new SymmetrixRecipeMember("lip_lower_fullness", "liptrix_enabled")
                    },
                    DomainGateIds = new[] { "neotrix_enabled", "refinement_enabled" },
                    ContextIds = new[] { "neotrix_strength" },
                    FixtureIds = new[] { "shape.reference-gain", "shape.asymmetric-lips", "shape.master-disabled" }
                }
            };
        }

        public static SymmetrixRecipeDefinition Get(string id)
        {
            return All().FirstOrDefault(r => r.Id == id);
        }

        public static string[] ValidateAgainstRegistry()
        {
            var errors = new List<string>();
            foreach (var recipe in All())
            {
                if (string.IsNullOrEmpty(recipe.Id) || recipe.Version < 1)
                    errors.Add("A Quick adjustment recipe has a missing id or invalid version.");
                if (!IsFiniteNumber(recipe.MinOffset) || !IsFiniteNumber(recipe.MaxOffset) || recipe.MinOffset >= recipe.MaxOffset)
                    errors.Add(recipe.Id + " has invalid offset bounds.");
                var seen = new HashSet<string>(StringComparer.Ordinal);
                foreach (var member in recipe.Members)
                {
                    if (!seen.Add(member.Id))
                        errors.Add(recipe.Id + " repeats member " + member.Id + ".");
                    ParamDef def;
                    if (!Registry.TryGet(member.Id, out def))
                    {
                        errors.Add(recipe.Id + " references missing registry id " + member.Id + ".");
                        continue;
                    }
                    if (def.Type != "int" && def.Type != "decimal")
                        errors.Add(recipe.Id + " member " + member.Id + " is not numeric.");
                    if (!string.IsNullOrEmpty(member.GateId))
                    {
                        ParamDef gate;
                        if (!Registry.TryGet(member.GateId, out gate) || gate.Type != "bool")
                            errors.Add(recipe.Id + " member " + member.Id + " has invalid bool gate " + member.GateId + ".");
                    }
                }
                foreach (var gate in recipe.DomainGateIds)
                {
                    ParamDef def;
                    if (!Registry.TryGet(gate, out def) || def.Type != "bool")
                        errors.Add(recipe.Id + " has invalid domain gate " + gate + ".");
                }
                foreach (var context in recipe.ContextIds)
                {
                    ParamDef def;
                    if (!Registry.TryGet(context, out def) || (def.Type != "int" && def.Type != "decimal"))
                        errors.Add(recipe.Id + " has invalid numeric context " + context + ".");
                }
            }
            return errors.ToArray();
        }

        internal static bool IsFiniteNumber(double value)
        {
            return !double.IsNaN(value) && !double.IsInfinity(value);
        }
    }

    internal sealed class SymmetrixMemberBaseline
    {
        public string Id;
        public object Value;
        public bool Present;
        public bool Participating;
        public string InactiveReason;

        public SymmetrixMemberBaseline Clone()
        {
            return new SymmetrixMemberBaseline {
                Id = Id,
                Value = Value,
                Present = Present,
                Participating = Participating,
                InactiveReason = InactiveReason
            };
        }
    }

    internal sealed class SymmetrixMacroBaseline
    {
        public string RecipeId;
        public int RecipeVersion;
        public string TargetGeneration;
        public double Position;
        public readonly Dictionary<string, SymmetrixMemberBaseline> Members =
            new Dictionary<string, SymmetrixMemberBaseline>(StringComparer.Ordinal);
        public readonly Dictionary<string, bool> DomainGates =
            new Dictionary<string, bool>(StringComparer.Ordinal);
        public readonly Dictionary<string, object> ContextValues =
            new Dictionary<string, object>(StringComparer.Ordinal);
        public readonly HashSet<string> ExplicitlyIncluded =
            new HashSet<string>(StringComparer.Ordinal);
        public readonly HashSet<string> ExplicitlyExcluded =
            new HashSet<string>(StringComparer.Ordinal);

        public SymmetrixMacroBaseline Clone()
        {
            var copy = new SymmetrixMacroBaseline {
                RecipeId = RecipeId,
                RecipeVersion = RecipeVersion,
                TargetGeneration = TargetGeneration,
                Position = Position
            };
            foreach (var pair in Members) copy.Members[pair.Key] = pair.Value.Clone();
            foreach (var pair in DomainGates) copy.DomainGates[pair.Key] = pair.Value;
            foreach (var pair in ContextValues) copy.ContextValues[pair.Key] = pair.Value;
            foreach (var id in ExplicitlyIncluded) copy.ExplicitlyIncluded.Add(id);
            foreach (var id in ExplicitlyExcluded) copy.ExplicitlyExcluded.Add(id);
            return copy;
        }

        public static SymmetrixMacroBaseline Capture(SymmetrixRecipeDefinition recipe,
            Dictionary<string, object> draft, string targetGeneration, double position,
            ISet<string> explicitlyIncluded, ISet<string> explicitlyExcluded)
        {
            if (recipe == null) throw new ArgumentNullException("recipe");
            if (draft == null) throw new ArgumentNullException("draft");
            var baseline = new SymmetrixMacroBaseline {
                RecipeId = recipe.Id,
                RecipeVersion = recipe.Version,
                TargetGeneration = targetGeneration ?? "",
                Position = position
            };
            if (explicitlyIncluded != null)
                foreach (var id in explicitlyIncluded)
                    if (recipe.ContainsMember(id)) baseline.ExplicitlyIncluded.Add(id);
            if (explicitlyExcluded != null)
                foreach (var id in explicitlyExcluded)
                    if (recipe.ContainsMember(id)) baseline.ExplicitlyExcluded.Add(id);
            foreach (var member in recipe.Members)
            {
                ParamDef def = Registry.Get(member.Id);
                object value;
                bool present = draft.TryGetValue(member.Id, out value);
                object resolved = present ? def.Coerce(value) : def.Neutral;
                bool gateEnabled = true;
                if (!string.IsNullOrEmpty(member.GateId))
                    gateEnabled = Profiles.GetBool(draft, member.GateId);
                bool included = !member.Optional ||
                    (explicitlyIncluded != null && explicitlyIncluded.Contains(member.Id));
                bool excluded = explicitlyExcluded != null && explicitlyExcluded.Contains(member.Id);
                bool participating = included && !excluded && gateEnabled;
                string reason = participating ? "" :
                    excluded ? "excluded by the operator" :
                    !included ? "excluded pending visual qualification" :
                    "effect switch is off";
                baseline.Members[member.Id] = new SymmetrixMemberBaseline {
                    Id = member.Id,
                    Value = resolved,
                    Present = present,
                    Participating = participating,
                    InactiveReason = reason
                };
            }
            foreach (var gate in recipe.DomainGateIds)
                baseline.DomainGates[gate] = Profiles.GetBool(draft, gate);
            foreach (var context in recipe.ContextIds)
            {
                ParamDef def = Registry.Get(context);
                object value;
                baseline.ContextValues[context] = draft.TryGetValue(context, out value) ? def.Coerce(value) : def.Neutral;
            }
            return baseline;
        }
    }

    internal sealed class SymmetrixValueAssignment
    {
        public string Id;
        public object Value;
        public bool RestoreAbsent;
        public bool ChangedFromBaseline;
    }

    internal sealed class SymmetrixEvaluation
    {
        public bool Accepted;
        public string Refusal = "";
        public string Explanation = "";
        public double Position;
        public readonly List<SymmetrixValueAssignment> Assignments = new List<SymmetrixValueAssignment>();
        public readonly List<string> ActiveMembers = new List<string>();
        public readonly List<string> SaturatedMembers = new List<string>();
        public readonly List<string> QuantizationPlateaus = new List<string>();
        public double DetailCoefficientDelta;
        public bool PositiveExhausted;
        public bool NegativeExhausted;

        public bool HasChangesFrom(Dictionary<string, object> draft)
        {
            foreach (var assignment in Assignments)
            {
                object current;
                bool present = draft.TryGetValue(assignment.Id, out current);
                if (assignment.RestoreAbsent)
                {
                    if (present) return true;
                }
                else if (!present || !object.Equals(current, assignment.Value)) return true;
            }
            return false;
        }

        public void ApplyTo(Dictionary<string, object> draft)
        {
            foreach (var assignment in Assignments)
            {
                if (assignment.RestoreAbsent) draft.Remove(assignment.Id);
                else draft[assignment.Id] = assignment.Value;
            }
        }
    }

    internal static class SymmetrixEvaluator
    {
        private static double Number(object value)
        {
            return Convert.ToDouble(value, CultureInfo.InvariantCulture);
        }

        private static bool IsFinite(double value)
        {
            return !double.IsNaN(value) && !double.IsInfinity(value);
        }

        private static double ContextNumber(SymmetrixMacroBaseline baseline, string id, double fallback)
        {
            object value;
            return baseline != null && baseline.ContextValues.TryGetValue(id, out value)
                ? Number(value) : fallback;
        }

        private static object CoerceDeterministic(ParamDef def, double raw)
        {
            if (!IsFinite(raw)) throw new FormatException(def.Id + " received a non-finite recipe value.");
            double rounded = def.Precision == 0
                ? Math.Round(raw, 0, MidpointRounding.AwayFromZero)
                : Math.Round(raw, def.Precision, MidpointRounding.AwayFromZero);
            if (rounded == 0.0) rounded = 0.0;
            if (def.Precision == 0) return def.Coerce((int)rounded);
            return def.Coerce((object)rounded);
        }

        private static void MovementBounds(ParamDef def, double baseline, out double minimum, out double maximum)
        {
            minimum = def.Min;
            maximum = def.Max;
            if (baseline > def.Max) maximum = Math.Min(def.EntryMax, baseline);
            if (baseline < def.Min) minimum = Math.Max(def.EntryMin, baseline);
            minimum = Math.Max(minimum, def.EntryMin);
            maximum = Math.Min(maximum, def.EntryMax);
        }

        private static double BoundProposed(ParamDef def, double baseline, double raw, out bool saturated)
        {
            double minimum, maximum;
            MovementBounds(def, baseline, out minimum, out maximum);
            double bounded = Math.Max(minimum, Math.Min(maximum, raw));
            saturated = Math.Abs(bounded - raw) > 0.0000000001;
            return bounded;
        }

        private static double ShapedOffset(SymmetrixRecipeDefinition recipe, double offset)
        {
            if (recipe.EasedK == 0.0 || offset == 0.0) return offset;
            double side = offset > 0 ? recipe.MaxOffset : Math.Abs(recipe.MinOffset);
            if (side <= 0.0) return offset;
            double t = Math.Min(1.0, Math.Abs(offset) / side);
            double k = Math.Max(0.0, Math.Min(1.0, recipe.EasedK));
            double shaped = ((1.0 - k) * t + k * t * t) * side;
            return offset < 0 ? -shaped : shaped;
        }

        public static SymmetrixEvaluation Evaluate(SymmetrixRecipeDefinition recipe,
            SymmetrixMacroBaseline baseline, double offset)
        {
            var result = new SymmetrixEvaluation { Position = offset };
            if (recipe == null || baseline == null)
            {
                result.Refusal = "The adjustment target is no longer valid.";
                return result;
            }
            if (!IsFinite(offset) || offset < recipe.MinOffset || offset > recipe.MaxOffset)
            {
                result.Refusal = recipe.Title + " accepts " + recipe.MinOffset.ToString(CultureInfo.InvariantCulture) +
                    " to " + recipe.MaxOffset.ToString(CultureInfo.InvariantCulture) + recipe.Unit + ".";
                return result;
            }
            if (recipe.Id != baseline.RecipeId || recipe.Version != baseline.RecipeVersion)
            {
                result.Refusal = "The adjustment baseline belongs to a different recipe version.";
                return result;
            }
            if (offset == 0.0)
            {
                foreach (var member in recipe.Members)
                {
                    var state = baseline.Members[member.Id];
                    result.Assignments.Add(new SymmetrixValueAssignment {
                        Id = member.Id,
                        Value = state.Value,
                        RestoreAbsent = !state.Present,
                        ChangedFromBaseline = false
                    });
                }
                result.Accepted = true;
                result.Explanation = "Starting look restored exactly.";
                return result;
            }

            double recipeOffset = ShapedOffset(recipe, offset);
            bool anyParticipant = false;
            var rawById = new Dictionary<string, double>(StringComparer.Ordinal);
            var saturated = new Dictionary<string, bool>(StringComparer.Ordinal);
            if (recipe.Kind == SymmetrixRecipeKind.MakeupStrength)
            {
                double gain = 1.0 + recipeOffset / 100.0;
                if (recipe.CommonHeadroom && recipeOffset > 0.0)
                {
                    double common = gain;
                    foreach (var member in recipe.Members)
                    {
                        var state = baseline.Members[member.Id];
                        if (!state.Participating) continue;
                        double b = Number(state.Value);
                        ParamDef def = Registry.Get(member.Id);
                        if (b > 0) common = Math.Min(common, def.Max / b);
                    }
                    gain = Math.Max(1.0, common);
                }
                foreach (var member in recipe.Members)
                {
                    var state = baseline.Members[member.Id];
                    if (!state.Participating) continue;
                    anyParticipant = true;
                    ParamDef def = Registry.Get(member.Id);
                    double b = Number(state.Value);
                    bool memberSaturated;
                    double bounded = BoundProposed(def, b, b * gain, out memberSaturated);
                    rawById[member.Id] = bounded;
                    saturated[member.Id] = memberSaturated;
                }
            }
            else if (recipe.Kind == SymmetrixRecipeKind.SkinUniformity)
            {
                var state = baseline.Members["look_uniformity"];
                anyParticipant = state.Participating;
                if (state.Participating)
                {
                    ParamDef def = Registry.Get("look_uniformity");
                    double b = Number(state.Value);
                    bool memberSaturated;
                    rawById["look_uniformity"] = BoundProposed(def, b, b + recipeOffset, out memberSaturated);
                    saturated["look_uniformity"] = memberSaturated;
                }
                CopyUnparticipatingSkinBaseline(baseline, rawById, saturated, "look_texture_preservation");
            }
            else if (recipe.Kind == SymmetrixRecipeKind.SkinFinishPaired)
            {
                foreach (var member in recipe.Members)
                {
                    var state = baseline.Members[member.Id];
                    if (!state.Participating) continue;
                    anyParticipant = true;
                    ParamDef def = Registry.Get(member.Id);
                    double b = Number(state.Value);
                    double delta = member.Id == "look_uniformity" ? recipeOffset : -recipeOffset * 0.5;
                    bool memberSaturated;
                    rawById[member.Id] = BoundProposed(def, b, b + delta, out memberSaturated);
                    saturated[member.Id] = memberSaturated;
                }
            }
            else if (recipe.Kind == SymmetrixRecipeKind.SkinFinishCoefficient)
            {
                var uState = baseline.Members["look_uniformity"];
                var tState = baseline.Members["look_texture_preservation"];
                anyParticipant = uState.Participating || tState.Participating;
                if (anyParticipant)
                {
                    ParamDef uDef = Registry.Get("look_uniformity");
                    ParamDef tDef = Registry.Get("look_texture_preservation");
                    double u0 = Number(uState.Value), t0 = Number(tState.Value);
                    double uMin, uMax, tMin, tMax;
                    MovementBounds(uDef, u0, out uMin, out uMax);
                    MovementBounds(tDef, t0, out tMin, out tMax);
                    double master = ContextNumber(baseline, "neotrix_strength", 100.0);
                    if (recipe.TargetsEffectiveCoefficient && master <= 0.0)
                    {
                        result.Refusal = "Face shape Strength is zero; the skin detail coefficient is inactive while authored values are retained.";
                        return result;
                    }
                    double target = recipeOffset * recipe.CoefficientScale;
                    if (recipe.TargetsEffectiveCoefficient) target *= 10000.0 / master;
                    double[] solved = SolveDetailCoefficient(u0, t0, target, uMin, uMax, tMin, tMax,
                        1.0, Math.Max(0.0001, recipe.TextureWeight));
                    if (!uState.Participating) solved[0] = u0;
                    if (!tState.Participating) solved[1] = t0;
                    bool usat = Math.Abs(solved[0] - Math.Max(uMin, Math.Min(uMax, solved[0]))) > 0.0000000001;
                    bool tsat = Math.Abs(solved[1] - Math.Max(tMin, Math.Min(tMax, solved[1]))) > 0.0000000001;
                    rawById["look_uniformity"] = solved[0];
                    rawById["look_texture_preservation"] = solved[1];
                    saturated["look_uniformity"] = usat;
                    saturated["look_texture_preservation"] = tsat;
                }
            }
            else if (recipe.Kind == SymmetrixRecipeKind.ShapeStrength)
            {
                double gain = 1.0 + recipeOffset / 100.0;
                foreach (var member in recipe.Members)
                {
                    var state = baseline.Members[member.Id];
                    if (!state.Participating) continue;
                    anyParticipant = true;
                    ParamDef def = Registry.Get(member.Id);
                    double b = Number(state.Value);
                    bool memberSaturated;
                    rawById[member.Id] = BoundProposed(def, b, b * gain, out memberSaturated);
                    saturated[member.Id] = memberSaturated;
                }
            }

            if (!anyParticipant)
            {
                result.Accepted = true;
                result.Explanation = "No enabled effect can move; authored values remain unchanged.";
            }
            else result.Accepted = true;

            foreach (var member in recipe.Members)
            {
                var state = baseline.Members[member.Id];
                double raw;
                if (!rawById.TryGetValue(member.Id, out raw)) raw = Number(state.Value);
                ParamDef def = Registry.Get(member.Id);
                object coerced = CoerceDeterministic(def, raw);
                bool changed = !object.Equals(coerced, state.Value);
                result.Assignments.Add(new SymmetrixValueAssignment {
                    Id = member.Id,
                    Value = coerced,
                    RestoreAbsent = !state.Present && !changed,
                    ChangedFromBaseline = changed
                });
                if (state.Participating && changed) result.ActiveMembers.Add(member.Id);
                bool isSaturated;
                if (saturated.TryGetValue(member.Id, out isSaturated) && isSaturated)
                    result.SaturatedMembers.Add(member.Id);
                double numeric = Number(coerced);
                if (state.Participating && Math.Abs(numeric - Number(state.Value)) < 0.0000000001)
                    result.QuantizationPlateaus.Add(member.Id);
            }

            if (recipe.Kind == SymmetrixRecipeKind.SkinUniformity ||
                recipe.Kind == SymmetrixRecipeKind.SkinFinishPaired ||
                recipe.Kind == SymmetrixRecipeKind.SkinFinishCoefficient)
            {
                double du = Number(result.Assignments.First(a => a.Id == "look_uniformity").Value) -
                    Number(baseline.Members["look_uniformity"].Value);
                double dt = Number(result.Assignments.First(a => a.Id == "look_texture_preservation").Value) -
                    Number(baseline.Members["look_texture_preservation"].Value);
                double master = ContextNumber(baseline, "neotrix_strength", 100.0);
                result.DetailCoefficientDelta = (0.40 * du - 0.30 * dt) * master / 10000.0;
            }
            result.PositiveExhausted = offset > 0 && result.ActiveMembers.Count == 0 && anyParticipant;
            result.NegativeExhausted = offset < 0 && result.ActiveMembers.Count == 0 && anyParticipant;
            if (result.SaturatedMembers.Count != 0)
                result.Explanation = "At the usable limit for " + string.Join(", ", result.SaturatedMembers.ToArray()) + ".";
            else if (result.ActiveMembers.Count != 0)
                result.Explanation = "Controls " + string.Join(", ", result.ActiveMembers.ToArray()) + ".";
            else if (result.PositiveExhausted || result.NegativeExhausted)
                result.Explanation = "No participating member can move in this direction from the starting look; the effective limit or neutral baseline has been reached.";
            return result;
        }

        private static void CopyUnparticipatingSkinBaseline(SymmetrixMacroBaseline baseline,
            Dictionary<string, double> rawById, Dictionary<string, bool> saturated, string id)
        {
            var state = baseline.Members[id];
            rawById[id] = Number(state.Value);
            saturated[id] = false;
        }

        private static double[] SolveDetailCoefficient(double u0, double t0, double target,
            double uMin, double uMax, double tMin, double tMax, double uWeight, double tWeight)
        {
            const double au = 0.40;
            const double at = -0.30;
            double denominator = au * au / uWeight + at * at / tWeight;
            double du = denominator == 0 ? 0 : (au / uWeight) * target / denominator;
            double dt = denominator == 0 ? 0 : (at / tWeight) * target / denominator;
            double u = Clamp(u0 + du, uMin, uMax);
            double t = Clamp(t0 + dt, tMin, tMax);

            bool uFixed = Math.Abs(u - (u0 + du)) > 0.0000000001;
            bool tFixed = Math.Abs(t - (t0 + dt)) > 0.0000000001;
            if (uFixed && !tFixed)
            {
                double requiredDt = at == 0 ? 0 : (target - au * (u - u0)) / at;
                t = Clamp(t0 + requiredDt, tMin, tMax);
            }
            else if (tFixed && !uFixed)
            {
                double requiredDu = au == 0 ? 0 : (target - at * (t - t0)) / au;
                u = Clamp(u0 + requiredDu, uMin, uMax);
            }
            if (Math.Abs(au * (u - u0) + at * (t - t0) - target) > 0.0000000001)
            {
                double bestScore = double.MaxValue;
                double bestU = u, bestT = t;
                for (int ui = -2; ui <= 2; ui++)
                    for (int ti = -2; ti <= 2; ti++)
                    {
                        double cu = Clamp(Math.Round(u, MidpointRounding.AwayFromZero) + ui, uMin, uMax);
                        double ct = Clamp(Math.Round(t, MidpointRounding.AwayFromZero) + ti, tMin, tMax);
                        double coefficientError = Math.Abs(au * (cu - u0) + at * (ct - t0) - target);
                        double disruption = uWeight * (cu - u0) * (cu - u0) + tWeight * (ct - t0) * (ct - t0);
                        double score = coefficientError * 1000.0 + disruption;
                        if (score < bestScore)
                        {
                            bestScore = score;
                            bestU = cu;
                            bestT = ct;
                        }
                    }
                u = bestU;
                t = bestT;
            }
            return new[] { u, t };
        }

        private static double Clamp(double value, double minimum, double maximum)
        {
            return Math.Max(minimum, Math.Min(maximum, value));
        }

        public static double DetailCoefficient(double uniformity, double texturePreservation, double masterStrength)
        {
            return (0.40 * uniformity - 0.30 * texturePreservation) * masterStrength / 10000.0;
        }
    }

    internal sealed class SymmetrixAvailability
    {
        public bool Available;
        public bool Degraded;
        public string Reason = "";
        public readonly List<string> Participants = new List<string>();
        public readonly List<string> Inactive = new List<string>();
    }

    internal static class SymmetrixAvailabilityEvaluator
    {
        public static SymmetrixAvailability Evaluate(SymmetrixRecipeDefinition recipe,
            SymmetrixMacroBaseline baseline, Dictionary<string, object> draft, bool replacementOnlyUnavailable)
        {
            var result = new SymmetrixAvailability();
            foreach (var member in recipe.Members)
            {
                var state = baseline.Members[member.Id];
                if (state.Participating) result.Participants.Add(member.Id);
                else result.Inactive.Add(member.Id + ": " + state.InactiveReason);
            }
            foreach (var gate in recipe.DomainGateIds)
                if (!Profiles.GetBool(draft, gate))
                {
                    result.Available = false;
                    result.Reason = Registry.Get(gate).Label + " is off; authored values are retained.";
                    return result;
                }
            bool masterContext = recipe.ContextIds.Contains("neotrix_strength");
            double masterStrength = 100.0;
            if (masterContext)
            {
                masterStrength = Convert.ToDouble(Profiles.Get(draft, "neotrix_strength"), CultureInfo.InvariantCulture);
                if (masterStrength <= 0.0)
                {
                    result.Available = false;
                    result.Reason = "Face shape Strength is zero; " + recipe.Title + " has no rendered effect while authored values are retained.";
                    return result;
                }
            }
            if (result.Participants.Count == 0)
            {
                result.Available = false;
                result.Reason = "No enabled effect participates in " + recipe.Title + ".";
                return result;
            }
            if (replacementOnlyUnavailable)
            {
                var replacement = result.Participants.Where(id => Registry.Get(id).ReplaceOnly).ToArray();
                if (replacement.Length != 0)
                {
                    result.Available = false;
                    result.Degraded = true;
                    result.Reason = "Available after replacing the synthetic demo with a real transformation session.";
                    return result;
                }
            }
            result.Available = true;
            result.Reason = result.Participants.Count == 1
                ? "Controls " + Registry.Get(result.Participants[0]).Label + "."
                : "Controls " + result.Participants.Count.ToString(CultureInfo.InvariantCulture) + " enabled effects.";
            if (masterContext && masterStrength < 100.0)
                result.Reason += " Rendered response is scaled by Face shape Strength " +
                    masterStrength.ToString("0", CultureInfo.InvariantCulture) + "%.";
            if (recipe.Kind == SymmetrixRecipeKind.ShapeStrength)
            {
                bool anyNonzero = result.Participants.Any(id =>
                    Math.Abs(Convert.ToDouble(baseline.Members[id].Value, CultureInfo.InvariantCulture)) > 0.0000000001);
                if (!anyNonzero)
                    result.Reason += " All shape members are neutral, so this relative control is inert until shape is authored.";
            }
            return result;
        }
    }

    internal sealed class SymmetrixGesture
    {
        private readonly SymmetrixRecipeDefinition recipe;
        private readonly SymmetrixMacroBaseline baseline;
        private readonly Dictionary<string, object> originValues = new Dictionary<string, object>(StringComparer.Ordinal);
        private readonly HashSet<string> originAbsent = new HashSet<string>(StringComparer.Ordinal);
        private readonly double originPosition;
        private bool active = true;

        public string TargetGeneration { get; private set; }
        public double LastPosition { get; private set; }

        public SymmetrixGesture(SymmetrixRecipeDefinition recipe, SymmetrixMacroBaseline baseline,
            Dictionary<string, object> draft, string targetGeneration)
        {
            this.recipe = recipe;
            this.baseline = baseline.Clone();
            TargetGeneration = targetGeneration ?? "";
            originPosition = baseline.Position;
            LastPosition = originPosition;
            foreach (var member in recipe.Members)
            {
                object value;
                if (draft.TryGetValue(member.Id, out value)) originValues[member.Id] = value;
                else originAbsent.Add(member.Id);
            }
        }

        public SymmetrixEvaluation Evaluate(double offset)
        {
            if (!active) return Refused("This adjustment gesture is no longer active.");
            LastPosition = offset;
            return SymmetrixEvaluator.Evaluate(recipe, baseline, offset);
        }

        public void Invalidate()
        {
            active = false;
        }

        public SymmetrixEvaluation Cancel()
        {
            if (!active) return Refused("This adjustment gesture is no longer active.");
            active = false;
            var result = new SymmetrixEvaluation {
                Accepted = true,
                Position = originPosition,
                Explanation = "Adjustment cancelled; gesture origin restored."
            };
            foreach (var member in recipe.Members)
            {
                bool absent = originAbsent.Contains(member.Id);
                object value = null;
                if (!absent && !originValues.TryGetValue(member.Id, out value)) value = baseline.Members[member.Id].Value;
                result.Assignments.Add(new SymmetrixValueAssignment {
                    Id = member.Id,
                    Value = value,
                    RestoreAbsent = absent,
                    ChangedFromBaseline = false
                });
            }
            return result;
        }

        public SymmetrixEvaluation Commit(double offset)
        {
            if (!active) return Refused("This adjustment gesture is no longer active.");
            var result = SymmetrixEvaluator.Evaluate(recipe, baseline, offset);
            if (result.Accepted)
            {
                active = false;
                LastPosition = offset;
                result.Position = offset;
            }
            return result;
        }

        private static SymmetrixEvaluation Refused(string reason)
        {
            return new SymmetrixEvaluation { Accepted = false, Refusal = reason };
        }
    }

    internal sealed class SymmetrixMacroBook
    {
        private readonly Dictionary<string, SymmetrixMacroBaseline> baselines =
            new Dictionary<string, SymmetrixMacroBaseline>(StringComparer.Ordinal);
        private string generation = "";

        public string Generation { get { return generation; } }

        public void Invalidate(string newGeneration)
        {
            baselines.Clear();
            generation = newGeneration ?? "";
        }

        public SymmetrixMacroBaseline BaselineFor(SymmetrixRecipeDefinition recipe,
            Dictionary<string, object> draft, string targetGeneration,
            ISet<string> explicitlyIncluded, ISet<string> explicitlyExcluded)
        {
            targetGeneration = targetGeneration ?? "";
            if (generation != targetGeneration) Invalidate(targetGeneration);
            SymmetrixMacroBaseline baseline;
            if (baselines.TryGetValue(recipe.Id, out baseline)) return baseline.Clone();
            baseline = SymmetrixMacroBaseline.Capture(recipe, draft, targetGeneration, 0.0,
                explicitlyIncluded, explicitlyExcluded);
            baselines[recipe.Id] = baseline.Clone();
            return baseline;
        }

        public void CommitPosition(string recipeId, double position)
        {
            SymmetrixMacroBaseline baseline;
            if (baselines.TryGetValue(recipeId, out baseline)) baseline.Position = position;
        }

        public string[] RebaseForDirectEdit(Dictionary<string, object> draft, string editedId)
        {
            var affected = new List<string>();
            foreach (var recipe in SymmetrixRecipes.All())
            {
                bool affectsBaseline = recipe.ContainsMember(editedId) ||
                    recipe.ContextIds.Contains(editedId) ||
                    recipe.Members.Any(m => string.Equals(m.GateId, editedId, StringComparison.Ordinal));
                if (!affectsBaseline || !baselines.ContainsKey(recipe.Id)) continue;
                var prior = baselines[recipe.Id];
                baselines[recipe.Id] = SymmetrixMacroBaseline.Capture(recipe, draft, generation, 0.0,
                    prior.ExplicitlyIncluded, prior.ExplicitlyExcluded);
                affected.Add(recipe.Id);
            }
            return affected.ToArray();
        }

        public Dictionary<string, SymmetrixMacroBaseline> Snapshot()
        {
            return baselines.ToDictionary(pair => pair.Key, pair => pair.Value.Clone(), StringComparer.Ordinal);
        }

        public void Restore(Dictionary<string, SymmetrixMacroBaseline> snapshot, string targetGeneration)
        {
            baselines.Clear();
            generation = targetGeneration ?? "";
            if (snapshot == null) return;
            foreach (var pair in snapshot) baselines[pair.Key] = pair.Value.Clone();
        }
    }

    internal enum SymmetrixMutationKind
    {
        DirectParameterEdit,
        MacroPreview,
        MacroCommit,
        MacroCancel,
        DraftReplacement
    }

    internal sealed class SymmetrixMutation
    {
        public bool Accepted;
        public string Refusal = "";
        public SymmetrixMutationKind Kind;
        public string ParameterId = "";
        public string RecipeId = "";
        public string TargetGeneration = "";
        public bool RecordHistory;
        public bool RequiresApply;
        public Dictionary<string, object> BeforeDraft;
        public Dictionary<string, object> AfterDraft;
        public Dictionary<string, object> HistoryBeforeDraft;
        public SymmetrixEvaluation Evaluation;
        public string[] ChangedIds = new string[0];
        public string[] RebasedRecipeIds = new string[0];
        public bool RequiresPreferencePersist
        {
            get
            {
                if (!Accepted || !RecordHistory) return false;
                foreach (var id in ChangedIds)
                {
                    ParamDef def;
                    if (Registry.TryGet(id, out def) && def.Persist == "pref") return true;
                }
                return false;
            }
        }
        public string GenerationBefore = "";
        public string GenerationAfter = "";
        public Dictionary<string, SymmetrixMacroBaseline> BaselinesBefore;
        public Dictionary<string, SymmetrixMacroBaseline> BaselinesAfter;

        public static SymmetrixMutation Refused(SymmetrixMutationKind kind, string reason)
        {
            return new SymmetrixMutation { Kind = kind, Accepted = false, Refusal = reason ?? "" };
        }
    }

    internal sealed class SymmetrixGestureSession
    {
        public SymmetrixRecipeDefinition Recipe;
        public SymmetrixMacroBaseline Baseline;
        public SymmetrixGesture Gesture;
        public Dictionary<string, object> OriginDraft;
        public string TargetGeneration = "";
        public bool Active = true;
        public double OriginPosition;
    }

    internal sealed class SymmetrixDirectGestureSession
    {
        public string ParameterId = "";
        public object OriginValue;
        public bool OriginPresent;
        public Dictionary<string, object> OriginDraft;
        public string TargetGeneration = "";
        public bool Active = true;
    }

    internal sealed class SymmetrixMutationCoordinator
    {
        private readonly Func<Dictionary<string, object>> draftGetter;
        private readonly Action<Dictionary<string, object>> draftReplacer;
        private readonly SymmetrixMacroBook book = new SymmetrixMacroBook();
        private readonly Dictionary<string, SymmetrixGestureSession> activeGestures =
            new Dictionary<string, SymmetrixGestureSession>(StringComparer.Ordinal);
        private readonly Dictionary<string, SymmetrixDirectGestureSession> activeDirectGestures =
            new Dictionary<string, SymmetrixDirectGestureSession>(StringComparer.Ordinal);

        public SymmetrixMutationCoordinator(Func<Dictionary<string, object>> draftGetter,
            Action<Dictionary<string, object>> draftReplacer)
        {
            if (draftGetter == null) throw new ArgumentNullException("draftGetter");
            this.draftGetter = draftGetter;
            this.draftReplacer = draftReplacer;
        }

        public string Generation { get { return book.Generation; } }

        private Dictionary<string, object> Draft()
        {
            var draft = draftGetter();
            if (draft == null) throw new InvalidOperationException("The canonical appearance draft is missing.");
            return draft;
        }

        private static Dictionary<string, object> Clone(Dictionary<string, object> draft)
        {
            return Profiles.Clone(draft);
        }

        private void InstallDraft(Dictionary<string, object> replacement)
        {
            var copy = Clone(replacement);
            if (draftReplacer != null)
            {
                draftReplacer(copy);
                return;
            }
            var current = Draft();
            current.Clear();
            foreach (var pair in copy) current[pair.Key] = pair.Value;
        }

        private static Dictionary<string, SymmetrixMacroBaseline> CloneBaselines(
            Dictionary<string, SymmetrixMacroBaseline> snapshot)
        {
            var copy = new Dictionary<string, SymmetrixMacroBaseline>(StringComparer.Ordinal);
            if (snapshot == null) return copy;
            foreach (var pair in snapshot) copy[pair.Key] = pair.Value.Clone();
            return copy;
        }

        private SymmetrixMutation FinishMutation(SymmetrixMutation mutation,
            Dictionary<string, SymmetrixMacroBaseline> baselinesBefore, string generationBefore)
        {
            mutation.BaselinesBefore = CloneBaselines(baselinesBefore);
            mutation.BaselinesAfter = book.Snapshot();
            mutation.GenerationBefore = generationBefore ?? "";
            mutation.GenerationAfter = book.Generation;
            return mutation;
        }

        public SymmetrixMacroBaseline BaselineFor(SymmetrixRecipeDefinition recipe,
            string targetGeneration, ISet<string> explicitlyIncluded, ISet<string> explicitlyExcluded)
        {
            return book.BaselineFor(recipe, Draft(), targetGeneration, explicitlyIncluded, explicitlyExcluded);
        }

        public SymmetrixAvailability Availability(SymmetrixRecipeDefinition recipe,
            string targetGeneration, bool replacementOnlyUnavailable,
            ISet<string> explicitlyIncluded, ISet<string> explicitlyExcluded)
        {
            var baseline = BaselineFor(recipe, targetGeneration, explicitlyIncluded, explicitlyExcluded);
            return SymmetrixAvailabilityEvaluator.Evaluate(recipe, baseline, Draft(), replacementOnlyUnavailable);
        }

        public SymmetrixGestureSession BeginMacroGesture(SymmetrixRecipeDefinition recipe,
            string targetGeneration, ISet<string> explicitlyIncluded, ISet<string> explicitlyExcluded)
        {
            if (recipe == null) return null;
            SymmetrixGestureSession existing;
            if (activeGestures.TryGetValue(recipe.Id, out existing) && existing.Active) return existing;
            var draft = Draft();
            var baseline = book.BaselineFor(recipe, draft, targetGeneration, explicitlyIncluded, explicitlyExcluded);
            var session = new SymmetrixGestureSession {
                Recipe = recipe,
                Baseline = baseline.Clone(),
                Gesture = new SymmetrixGesture(recipe, baseline, draft, targetGeneration),
                OriginDraft = Clone(draft),
                TargetGeneration = targetGeneration ?? "",
                OriginPosition = baseline.Position,
                Active = true
            };
            activeGestures[recipe.Id] = session;
            return session;
        }

        private bool SessionActive(SymmetrixGestureSession session)
        {
            if (session == null || !session.Active) return false;
            SymmetrixGestureSession current;
            return activeGestures.TryGetValue(session.Recipe.Id, out current) && ReferenceEquals(current, session);
        }

        private void CloseSession(SymmetrixGestureSession session)
        {
            session.Active = false;
            SymmetrixGestureSession current;
            if (activeGestures.TryGetValue(session.Recipe.Id, out current) && ReferenceEquals(current, session))
                activeGestures.Remove(session.Recipe.Id);
        }

        private SymmetrixMutation RefusedGesture(SymmetrixMutationKind kind,
            SymmetrixGestureSession session, string reason)
        {
            return new SymmetrixMutation {
                Kind = kind,
                Accepted = false,
                Refusal = reason,
                RecipeId = session == null || session.Recipe == null ? "" : session.Recipe.Id,
                TargetGeneration = session == null ? "" : session.TargetGeneration
            };
        }

        public SymmetrixMutation PreviewMacroGesture(SymmetrixGestureSession session, double offset)
        {
            if (!SessionActive(session))
                return RefusedGesture(SymmetrixMutationKind.MacroPreview, session,
                    "This adjustment gesture is no longer active because its target was rebased.");
            var before = Clone(Draft());
            var evaluation = session.Gesture.Evaluate(offset);
            if (!evaluation.Accepted)
                return new SymmetrixMutation {
                    Kind = SymmetrixMutationKind.MacroPreview,
                    Accepted = false,
                    Refusal = evaluation.Refusal,
                    RecipeId = session.Recipe.Id,
                    TargetGeneration = session.TargetGeneration,
                    Evaluation = evaluation,
                    BeforeDraft = before,
                    AfterDraft = Clone(Draft())
                };
            var draft = Draft();
            evaluation.ApplyTo(draft);
            return new SymmetrixMutation {
                Kind = SymmetrixMutationKind.MacroPreview,
                Accepted = true,
                RecipeId = session.Recipe.Id,
                TargetGeneration = session.TargetGeneration,
                Evaluation = evaluation,
                BeforeDraft = before,
                AfterDraft = Clone(draft),
                RequiresApply = true,
                ChangedIds = evaluation.Assignments.Where(a => a.ChangedFromBaseline).Select(a => a.Id).ToArray()
            };
        }

        public SymmetrixMutation CommitMacroGesture(SymmetrixGestureSession session, double offset)
        {
            if (!SessionActive(session))
                return RefusedGesture(SymmetrixMutationKind.MacroCommit, session,
                    "This adjustment gesture is no longer active because its target was rebased.");
            var before = Clone(Draft());
            var baselinesBefore = book.Snapshot();
            string generationBefore = book.Generation;
            var evaluation = session.Gesture.Commit(offset);
            if (!evaluation.Accepted)
                return new SymmetrixMutation {
                    Kind = SymmetrixMutationKind.MacroCommit,
                    Accepted = false,
                    Refusal = evaluation.Refusal,
                    RecipeId = session.Recipe.Id,
                    TargetGeneration = session.TargetGeneration,
                    Evaluation = evaluation,
                    BeforeDraft = before,
                    AfterDraft = Clone(Draft())
                };
            var draft = Draft();
            evaluation.ApplyTo(draft);
            CloseSession(session);
            book.CommitPosition(session.Recipe.Id, offset);
            var after = Clone(draft);
            bool changed = !Profiles.Equal(session.OriginDraft, after);
            var mutation = new SymmetrixMutation {
                Kind = SymmetrixMutationKind.MacroCommit,
                Accepted = true,
                RecipeId = session.Recipe.Id,
                TargetGeneration = session.TargetGeneration,
                Evaluation = evaluation,
                BeforeDraft = before,
                AfterDraft = after,
                HistoryBeforeDraft = Clone(session.OriginDraft),
                RecordHistory = changed,
                RequiresApply = true,
                ChangedIds = evaluation.Assignments.Where(a => a.ChangedFromBaseline).Select(a => a.Id).ToArray()
            };
            return FinishMutation(mutation, baselinesBefore, generationBefore);
        }

        public SymmetrixMutation CancelMacroGesture(SymmetrixGestureSession session)
        {
            if (!SessionActive(session))
                return RefusedGesture(SymmetrixMutationKind.MacroCancel, session,
                    "This adjustment gesture is no longer active because its target was rebased.");
            var before = Clone(Draft());
            var evaluation = session.Gesture.Cancel();
            if (!evaluation.Accepted)
                return new SymmetrixMutation {
                    Kind = SymmetrixMutationKind.MacroCancel,
                    Accepted = false,
                    Refusal = evaluation.Refusal,
                    RecipeId = session.Recipe.Id,
                    TargetGeneration = session.TargetGeneration,
                    Evaluation = evaluation,
                    BeforeDraft = before,
                    AfterDraft = Clone(Draft())
                };
            var draft = Draft();
            evaluation.ApplyTo(draft);
            CloseSession(session);
            var after = Clone(draft);
            return new SymmetrixMutation {
                Kind = SymmetrixMutationKind.MacroCancel,
                Accepted = true,
                RecipeId = session.Recipe.Id,
                TargetGeneration = session.TargetGeneration,
                Evaluation = evaluation,
                BeforeDraft = before,
                AfterDraft = after,
                HistoryBeforeDraft = Clone(session.OriginDraft),
                RecordHistory = false,
                RequiresApply = !Profiles.Equal(before, after),
                ChangedIds = evaluation.Assignments.Select(a => a.Id).ToArray()
            };
        }

        private static bool RecipeAffectedByDirectEdit(SymmetrixRecipeDefinition recipe, string parameterId)
        {
            return recipe != null && (recipe.ContainsMember(parameterId) ||
                recipe.ContextIds.Contains(parameterId) ||
                recipe.Members.Any(member => string.Equals(member.GateId, parameterId, StringComparison.Ordinal)));
        }

        // A preview is not committed truth.  When another completed edit
        // supersedes an active macro gesture, first fold that gesture back to
        // its exact origin; otherwise the later edit's undo snapshot would
        // accidentally make uncommitted preview values permanent history.
        private string[] CancelMacroGesturesAffectedBy(string parameterId)
        {
            var changed = new List<string>();
            foreach (var recipeId in activeGestures.Keys.ToArray())
            {
                SymmetrixGestureSession session;
                if (!activeGestures.TryGetValue(recipeId, out session) ||
                    !RecipeAffectedByDirectEdit(session.Recipe, parameterId)) continue;
                var before = Clone(Draft());
                var evaluation = session.Gesture.Cancel();
                if (evaluation.Accepted)
                {
                    var draft = Draft();
                    evaluation.ApplyTo(draft);
                    if (!Profiles.Equal(before, draft))
                        foreach (var assignment in evaluation.Assignments)
                            if (!changed.Contains(assignment.Id)) changed.Add(assignment.Id);
                }
                CloseSession(session);
            }
            return changed.ToArray();
        }

        private string[] CancelActiveDirectGestureForEdit(string parameterId)
        {
            SymmetrixDirectGestureSession session;
            if (!activeDirectGestures.TryGetValue(parameterId, out session)) return new string[0];
            var cancel = CancelDirectGesture(session);
            return cancel.Accepted && cancel.RequiresApply ? new[] { parameterId } : new string[0];
        }

        private bool DirectSessionActive(SymmetrixDirectGestureSession session)
        {
            if (session == null || !session.Active) return false;
            SymmetrixDirectGestureSession current;
            return activeDirectGestures.TryGetValue(session.ParameterId, out current) && ReferenceEquals(current, session);
        }

        private void CloseDirectSession(SymmetrixDirectGestureSession session)
        {
            session.Active = false;
            SymmetrixDirectGestureSession current;
            if (activeDirectGestures.TryGetValue(session.ParameterId, out current) && ReferenceEquals(current, session))
                activeDirectGestures.Remove(session.ParameterId);
        }

        private bool TryCoerceDirect(string parameterId, object value, out object coerced, out string error)
        {
            coerced = null;
            error = "";
            ParamDef def;
            if (!Registry.TryGet(parameterId, out def))
            {
                error = "Unknown registry parameter " + parameterId + ".";
                return false;
            }
            try { coerced = def.Coerce(value); return true; }
            catch (FormatException exception) { error = exception.Message; return false; }
        }

        private SymmetrixMutation RefusedDirectGesture(SymmetrixMutationKind kind,
            SymmetrixDirectGestureSession session, string reason)
        {
            return new SymmetrixMutation {
                Kind = kind,
                Accepted = false,
                Refusal = reason,
                ParameterId = session == null ? "" : session.ParameterId,
                TargetGeneration = session == null ? "" : session.TargetGeneration
            };
        }

        public SymmetrixDirectGestureSession BeginDirectGesture(string parameterId, string targetGeneration)
        {
            ParamDef def;
            if (!Registry.TryGet(parameterId, out def)) return null;
            SymmetrixDirectGestureSession existing;
            if (activeDirectGestures.TryGetValue(parameterId, out existing) && existing.Active) return existing;
            var draft = Draft();
            object value;
            bool present = draft.TryGetValue(parameterId, out value);
            var session = new SymmetrixDirectGestureSession {
                ParameterId = parameterId,
                OriginValue = value,
                OriginPresent = present,
                OriginDraft = Clone(draft),
                TargetGeneration = targetGeneration ?? "",
                Active = true
            };
            activeDirectGestures[parameterId] = session;
            return session;
        }

        public SymmetrixMutation PreviewDirectGesture(SymmetrixDirectGestureSession session, object value)
        {
            if (!DirectSessionActive(session))
                return RefusedDirectGesture(SymmetrixMutationKind.DirectParameterEdit, session,
                    "This adjustment gesture is no longer active because its target changed.");
            object coerced;
            string error;
            var before = Clone(Draft());
            if (!TryCoerceDirect(session.ParameterId, value, out coerced, out error))
                return new SymmetrixMutation {
                    Kind = SymmetrixMutationKind.DirectParameterEdit,
                    Accepted = false,
                    Refusal = error,
                    ParameterId = session.ParameterId,
                    TargetGeneration = session.TargetGeneration,
                    BeforeDraft = before,
                    AfterDraft = Clone(Draft())
                };
            Profiles.Set(Draft(), session.ParameterId, coerced);
            var after = Clone(Draft());
            bool changed = !Profiles.Equal(before, after);
            return new SymmetrixMutation {
                Kind = SymmetrixMutationKind.DirectParameterEdit,
                Accepted = true,
                ParameterId = session.ParameterId,
                TargetGeneration = session.TargetGeneration,
                BeforeDraft = before,
                AfterDraft = after,
                RecordHistory = false,
                RequiresApply = changed,
                ChangedIds = changed ? new[] { session.ParameterId } : new string[0]
            };
        }

        public SymmetrixMutation CommitDirectGesture(SymmetrixDirectGestureSession session, object value)
        {
            if (!DirectSessionActive(session))
                return RefusedDirectGesture(SymmetrixMutationKind.DirectParameterEdit, session,
                    "This adjustment gesture is no longer active because its target changed.");
            object coerced;
            string error;
            var refusedBefore = Clone(Draft());
            if (!TryCoerceDirect(session.ParameterId, value, out coerced, out error))
                return new SymmetrixMutation {
                    Kind = SymmetrixMutationKind.DirectParameterEdit,
                    Accepted = false,
                    Refusal = error,
                    ParameterId = session.ParameterId,
                    TargetGeneration = session.TargetGeneration,
                    BeforeDraft = refusedBefore,
                    AfterDraft = Clone(Draft())
                };
            var canceledIds = CancelMacroGesturesAffectedBy(session.ParameterId);
            var before = Clone(Draft());
            var historyOrigin = canceledIds.Length == 0 ? Clone(session.OriginDraft) : Clone(before);
            var baselinesBefore = book.Snapshot();
            string generationBefore = book.Generation;
            Profiles.Set(Draft(), session.ParameterId, coerced);
            var rebased = book.RebaseForDirectEdit(Draft(), session.ParameterId);
            foreach (var recipeId in rebased)
            {
                SymmetrixGestureSession macroSession;
                if (activeGestures.TryGetValue(recipeId, out macroSession))
                {
                    macroSession.Gesture.Invalidate();
                    macroSession.Active = false;
                    activeGestures.Remove(recipeId);
                }
            }
            CloseDirectSession(session);
            var after = Clone(Draft());
            bool changed = !Profiles.Equal(historyOrigin, after);
            var changedIds = canceledIds.Concat(new[] { session.ParameterId }).Distinct(StringComparer.Ordinal).ToArray();
            var mutation = new SymmetrixMutation {
                Kind = SymmetrixMutationKind.DirectParameterEdit,
                Accepted = true,
                ParameterId = session.ParameterId,
                TargetGeneration = session.TargetGeneration,
                BeforeDraft = before,
                AfterDraft = after,
                HistoryBeforeDraft = historyOrigin,
                RecordHistory = changed,
                RequiresApply = canceledIds.Length != 0 || !Profiles.Equal(before, after),
                ChangedIds = changed ? changedIds : canceledIds,
                RebasedRecipeIds = rebased
            };
            return FinishMutation(mutation, baselinesBefore, generationBefore);
        }

        public SymmetrixMutation CancelDirectGesture(SymmetrixDirectGestureSession session)
        {
            if (!DirectSessionActive(session))
                return RefusedDirectGesture(SymmetrixMutationKind.DirectParameterEdit, session,
                    "This adjustment gesture is no longer active because its target changed.");
            var before = Clone(Draft());
            if (session.OriginPresent) Draft()[session.ParameterId] = session.OriginValue;
            else Draft().Remove(session.ParameterId);
            CloseDirectSession(session);
            var after = Clone(Draft());
            bool changed = !Profiles.Equal(before, after);
            return new SymmetrixMutation {
                Kind = SymmetrixMutationKind.DirectParameterEdit,
                Accepted = true,
                ParameterId = session.ParameterId,
                TargetGeneration = session.TargetGeneration,
                BeforeDraft = before,
                AfterDraft = after,
                HistoryBeforeDraft = Clone(session.OriginDraft),
                RecordHistory = false,
                RequiresApply = changed,
                ChangedIds = changed ? new[] { session.ParameterId } : new string[0]
            };
        }

        public SymmetrixMutation DirectEdit(string parameterId, object value)
        {
            ParamDef def;
            if (!Registry.TryGet(parameterId, out def))
                return SymmetrixMutation.Refused(SymmetrixMutationKind.DirectParameterEdit,
                    "Unknown registry parameter " + parameterId + ".");
            object coerced;
            try { coerced = def.Coerce(value); }
            catch (FormatException error)
            {
                return SymmetrixMutation.Refused(SymmetrixMutationKind.DirectParameterEdit, error.Message);
            }
            var canceledIds = CancelActiveDirectGestureForEdit(parameterId)
                .Concat(CancelMacroGesturesAffectedBy(parameterId))
                .Distinct(StringComparer.Ordinal).ToArray();
            var before = Clone(Draft());
            var baselinesBefore = book.Snapshot();
            string generationBefore = book.Generation;
            object oldValue;
            bool oldPresent = Draft().TryGetValue(parameterId, out oldValue);
            if (oldPresent && object.Equals(oldValue, coerced))
            {
                var unchanged = new SymmetrixMutation {
                    Kind = SymmetrixMutationKind.DirectParameterEdit,
                    Accepted = true,
                    ParameterId = parameterId,
                    TargetGeneration = book.Generation,
                    BeforeDraft = before,
                    AfterDraft = Clone(Draft()),
                    HistoryBeforeDraft = Clone(before),
                    RecordHistory = false,
                    RequiresApply = canceledIds.Length != 0,
                    ChangedIds = canceledIds
                };
                return FinishMutation(unchanged, baselinesBefore, generationBefore);
            }
            SymmetrixDirectGestureSession directSession;
            if (activeDirectGestures.TryGetValue(parameterId, out directSession))
            {
                directSession.Active = false;
                activeDirectGestures.Remove(parameterId);
            }
            Profiles.Set(Draft(), parameterId, coerced);
            var rebased = book.RebaseForDirectEdit(Draft(), parameterId);
            foreach (var recipeId in rebased)
            {
                SymmetrixGestureSession session;
                if (activeGestures.TryGetValue(recipeId, out session))
                {
                    session.Gesture.Invalidate();
                    session.Active = false;
                    activeGestures.Remove(recipeId);
                }
            }
            var after = Clone(Draft());
            var mutation = new SymmetrixMutation {
                Kind = SymmetrixMutationKind.DirectParameterEdit,
                Accepted = true,
                ParameterId = parameterId,
                TargetGeneration = book.Generation,
                BeforeDraft = before,
                AfterDraft = after,
                HistoryBeforeDraft = Clone(before),
                RecordHistory = true,
                RequiresApply = true,
                ChangedIds = canceledIds.Concat(new[] { parameterId }).Distinct(StringComparer.Ordinal).ToArray(),
                RebasedRecipeIds = rebased
            };
            return FinishMutation(mutation, baselinesBefore, generationBefore);
        }

        public SymmetrixMutation ReplaceDraft(Dictionary<string, object> replacement, string targetGeneration)
        {
            var before = Clone(Draft());
            var baselinesBefore = book.Snapshot();
            string generationBefore = book.Generation;
            foreach (var pair in activeGestures)
            {
                pair.Value.Gesture.Invalidate();
                pair.Value.Active = false;
            }
            activeGestures.Clear();
            foreach (var pair in activeDirectGestures) pair.Value.Active = false;
            activeDirectGestures.Clear();
            book.Invalidate(targetGeneration);
            InstallDraft(replacement);
            var after = Clone(Draft());
            bool changed = !Profiles.Equal(before, after);
            var mutation = new SymmetrixMutation {
                Kind = SymmetrixMutationKind.DraftReplacement,
                Accepted = true,
                TargetGeneration = targetGeneration ?? "",
                BeforeDraft = before,
                AfterDraft = after,
                HistoryBeforeDraft = Clone(before),
                RecordHistory = changed,
                RequiresApply = changed,
                ChangedIds = Registry.Params.Where(p => {
                    object a, b;
                    before.TryGetValue(p.Id, out a);
                    after.TryGetValue(p.Id, out b);
                    return !object.Equals(a ?? p.Neutral, b ?? p.Neutral);
                }).Select(p => p.Id).ToArray()
            };
            return FinishMutation(mutation, baselinesBefore, generationBefore);
        }

        public string[] Invalidate(string targetGeneration)
        {
            var ids = activeGestures.Keys.ToArray();
            foreach (var pair in activeGestures)
            {
                pair.Value.Gesture.Invalidate();
                pair.Value.Active = false;
            }
            activeGestures.Clear();
            foreach (var pair in activeDirectGestures) pair.Value.Active = false;
            activeDirectGestures.Clear();
            book.Invalidate(targetGeneration);
            return ids;
        }

        public Dictionary<string, SymmetrixMacroBaseline> SnapshotBaselines()
        {
            return book.Snapshot();
        }

        public void RestoreBaselines(Dictionary<string, SymmetrixMacroBaseline> snapshot, string targetGeneration)
        {
            foreach (var pair in activeGestures)
            {
                pair.Value.Gesture.Invalidate();
                pair.Value.Active = false;
            }
            activeGestures.Clear();
            foreach (var pair in activeDirectGestures) pair.Value.Active = false;
            activeDirectGestures.Clear();
            book.Restore(snapshot, targetGeneration);
        }

        // Rebases any captured macro whose member/gate/context was edited
        // outside the coordinator (for example from a contextual editor).
        public string[] NotifyDirectEdit(string parameterId)
        {
            if (string.IsNullOrEmpty(parameterId)) return new string[0];
            if (activeGestures.Count != 0) return new string[0];
            return book.RebaseForDirectEdit(Draft(), parameterId);
        }
    }

    internal sealed class SymmetrixAppliedEvidence
    {
        private readonly object sync = new object();
        private Dictionary<string, object> effectiveValues = new Dictionary<string, object>(StringComparer.Ordinal);

        public string SessionId { get; private set; }
        public int Generation { get; private set; }
        public uint AvatarGeneration { get; private set; }
        public int Revision { get; private set; }
        public bool HasEvidence { get; private set; }

        public SymmetrixAppliedEvidence()
        {
            SessionId = "";
            Generation = -1;
            AvatarGeneration = 0;
            Revision = -1;
        }

        public bool Observe(string sessionId, int generation, uint avatarGeneration, int revision,
            Dictionary<string, object> values)
        {
            lock (sync)
            {
                sessionId = sessionId ?? "";
                bool newSession = !string.Equals(sessionId, SessionId, StringComparison.Ordinal) ||
                    generation != Generation;
                if (!newSession && HasEvidence)
                {
                    if (avatarGeneration < AvatarGeneration) return false;
                    if (avatarGeneration == AvatarGeneration && revision <= Revision) return false;
                }
                SessionId = sessionId;
                Generation = generation;
                AvatarGeneration = avatarGeneration;
                Revision = revision;
                effectiveValues = values == null
                    ? new Dictionary<string, object>(StringComparer.Ordinal)
                    : new Dictionary<string, object>(values, StringComparer.Ordinal);
                HasEvidence = true;
                return true;
            }
        }

        public bool TryGetValue(string id, out object value)
        {
            lock (sync)
            {
                value = null;
                return HasEvidence && effectiveValues.TryGetValue(id, out value);
            }
        }

        public Dictionary<string, object> SnapshotValues()
        {
            lock (sync) return new Dictionary<string, object>(effectiveValues, StringComparer.Ordinal);
        }
    }

    internal static class SymmetrixPinCatalog
    {
        public const int MaxPins = 6;
        public const string RegistryPrefix = "registry:";
        public const string MacroPrefix = "macro:";

        public static string RegistryPin(string parameterId) { return RegistryPrefix + parameterId; }
        public static string MacroPin(string recipeId) { return MacroPrefix + recipeId; }

        public static bool EligibleParameter(ParamDef p, out string reason)
        {
            reason = "";
            if (p == null) { reason = "Unknown registry parameter."; return false; }
            if (p.Type != "int" && p.Type != "decimal")
            {
                reason = "Only live numeric appearance controls can be pinned.";
                return false;
            }
            if (!p.HotReload)
            {
                reason = p.Label + " is not hot-reloadable.";
                return false;
            }
            if (p.Persist != "profile" && p.Persist != "pref")
            {
                reason = p.Label + " is machine or session state rather than appearance state.";
                return false;
            }
            return true;
        }

        public static string DescribePin(string pinId)
        {
            string parameterId, recipeId;
            if (TryParseRegistryPin(pinId, out parameterId))
            {
                ParamDef def;
                return Registry.TryGet(parameterId, out def) ? def.Label : parameterId;
            }
            if (TryParseMacroPin(pinId, out recipeId))
            {
                var recipe = SymmetrixRecipes.Get(recipeId);
                return recipe == null ? recipeId : recipe.Title;
            }
            return pinId;
        }

        public static bool TryParseRegistryPin(string pinId, out string parameterId)
        {
            parameterId = null;
            if (string.IsNullOrEmpty(pinId) || !pinId.StartsWith(RegistryPrefix, StringComparison.Ordinal)) return false;
            parameterId = pinId.Substring(RegistryPrefix.Length);
            return parameterId.Length != 0;
        }

        public static bool TryParseMacroPin(string pinId, out string recipeId)
        {
            recipeId = null;
            if (string.IsNullOrEmpty(pinId) || !pinId.StartsWith(MacroPrefix, StringComparison.Ordinal)) return false;
            recipeId = pinId.Substring(MacroPrefix.Length);
            return recipeId.Length != 0;
        }

        public static bool ValidateLayout(IList<string> pins, out string error)
        {
            error = "";
            if (pins == null)
            {
                error = "The pin layout is missing.";
                return false;
            }
            if (pins.Count > MaxPins)
            {
                error = "Studio supports at most " + MaxPins.ToString(CultureInfo.InvariantCulture) + " quick adjustments.";
                return false;
            }
            var seen = new HashSet<string>(StringComparer.Ordinal);
            foreach (var pin in pins)
            {
                if (!seen.Add(pin))
                {
                    error = "Duplicate quick adjustment " + DescribePin(pin) + ".";
                    return false;
                }
                string parameterId, recipeId;
                if (TryParseRegistryPin(pin, out parameterId))
                {
                    ParamDef def;
                    if (!Registry.TryGet(parameterId, out def))
                    {
                        error = "Unknown pinned parameter " + parameterId + ".";
                        return false;
                    }
                    string reason;
                    if (!EligibleParameter(def, out reason))
                    {
                        error = reason;
                        return false;
                    }
                }
                else if (TryParseMacroPin(pin, out recipeId))
                {
                    if (SymmetrixRecipes.Get(recipeId) == null)
                    {
                        error = "Unknown pinned adjustment " + recipeId + ".";
                        return false;
                    }
                }
                else
                {
                    error = "Malformed quick adjustment id.";
                    return false;
                }
            }
            return true;
        }

        public static string[] DefaultLayout()
        {
            return new[] {
                RegistryPin("gpen_strength"),
                RegistryPin("look_uniformity"),
                RegistryPin("hybratrix_face_harmony"),
                RegistryPin("hybratrix_natural_detail")
            };
        }

        public static string FormatLayout(IList<string> pins)
        {
            var doc = new Dictionary<string, object> {
                { "schema_version", 1 },
                { "layout_revision", 2 },
                { "pins", pins == null ? new object[0] : pins.Cast<object>().ToArray() }
            };
            return new JavaScriptSerializer().Serialize(doc);
        }

        public static bool TryParseLayout(string text, out string[] pins, out string error)
        {
            pins = new string[0];
            error = "";
            if (string.IsNullOrWhiteSpace(text))
            {
                error = "The pin layout preference is empty.";
                return false;
            }
            object parsed;
            try { parsed = Profiles.ReadStrictJson(text, "the Studio quick adjustment layout"); }
            catch (FormatException exception)
            {
                error = exception.Message;
                return false;
            }
            var doc = parsed as Dictionary<string, object>;
            object version, rawPins;
            if (doc == null || !doc.TryGetValue("schema_version", out version) || !(version is int) || (int)version != 1 ||
                !doc.TryGetValue("pins", out rawPins))
            {
                error = "The pin layout preference has an unsupported schema.";
                return false;
            }
            var list = rawPins as List<object>;
            if (list == null && rawPins is object[]) list = ((object[])rawPins).ToList();
            if (list == null || list.Any(item => !(item is string)))
            {
                error = "The pin layout preference is malformed.";
                return false;
            }
            pins = list.Cast<string>().ToArray();
            return ValidateLayout(pins, out error);
        }

        internal sealed class LayoutState
        {
            public string[] Pins = new string[0];
            public string[] UnknownPins = new string[0];
            public string[] InvalidPins = new string[0];
            public bool Malformed;
            public bool UnsupportedSchema;
            public bool UsedDefaultFallback;
            public bool PreservedRaw;
            public bool Dirty;
            public string RawText = "";
            public string RecoveryReason = "";

            public bool HasRecoveryIssue
            {
                get { return Malformed || UnsupportedSchema || UnknownPins.Length != 0 || InvalidPins.Length != 0; }
            }

            public string Serialize()
            {
                if (PreservedRaw && !Dirty) return RawText;
                return FormatLayout(Pins);
            }

            public bool ReplacePins(IList<string> replacement, out string error)
            {
                if (!ValidateLayout(replacement, out error)) return false;
                Pins = replacement == null ? new string[0] : replacement.ToArray();
                UnknownPins = new string[0];
                InvalidPins = new string[0];
                Malformed = false;
                UnsupportedSchema = false;
                UsedDefaultFallback = false;
                PreservedRaw = false;
                Dirty = true;
                RecoveryReason = "";
                return true;
            }
        }

        private static bool PinKnownAndEligible(string pin, out bool unknown, out string error)
        {
            unknown = false;
            error = "";
            string parameterId, recipeId;
            if (TryParseRegistryPin(pin, out parameterId))
            {
                ParamDef def;
                if (!Registry.TryGet(parameterId, out def))
                {
                    unknown = true;
                    error = "Unknown pinned parameter " + parameterId + ".";
                    return false;
                }
                return EligibleParameter(def, out error);
            }
            if (TryParseMacroPin(pin, out recipeId))
            {
                if (SymmetrixRecipes.Get(recipeId) != null) return true;
                unknown = true;
                error = "Unknown pinned adjustment " + recipeId + ".";
                return false;
            }
            error = "Malformed quick adjustment id.";
            return false;
        }

        // Preference recovery is deliberately non-destructive.  A malformed or
        // newer-schema payload never gets rewritten merely because Remember()
        // saves unrelated preferences; only an explicit successful layout edit
        // replaces it.  Unknown future ids are retained in the raw payload the
        // same way, while the current build uses the entries it can validate.
        public static LayoutState LoadLayout(string text, bool preferencePresent)
        {
            var state = new LayoutState { RawText = text ?? "" };
            if (!preferencePresent)
            {
                state.Pins = DefaultLayout();
                return state;
            }
            if (string.IsNullOrWhiteSpace(text))
            {
                state.Pins = DefaultLayout();
                state.Malformed = true;
                state.UsedDefaultFallback = true;
                state.PreservedRaw = true;
                state.RecoveryReason = "The quick adjustment layout was empty; defaults are shown until you change the layout.";
                return state;
            }
            object parsed;
            try { parsed = Profiles.ReadStrictJson(text, "the Studio quick adjustment layout"); }
            catch (FormatException exception)
            {
                state.Pins = DefaultLayout();
                state.Malformed = true;
                state.UsedDefaultFallback = true;
                state.PreservedRaw = true;
                state.RecoveryReason = exception.Message;
                return state;
            }
            var doc = parsed as Dictionary<string, object>;
            object versionValue, rawPins;
            if (doc == null || !doc.TryGetValue("schema_version", out versionValue) || !(versionValue is int) ||
                !doc.TryGetValue("pins", out rawPins))
            {
                state.Pins = DefaultLayout();
                state.Malformed = true;
                state.UsedDefaultFallback = true;
                state.PreservedRaw = true;
                state.RecoveryReason = "The quick adjustment layout has an unsupported shape; defaults are shown until you change the layout.";
                return state;
            }
            int version = (int)versionValue;
            if (version != 1)
            {
                state.Pins = DefaultLayout();
                state.UnsupportedSchema = true;
                state.UsedDefaultFallback = true;
                state.PreservedRaw = true;
                state.RecoveryReason = "The quick adjustment layout belongs to a newer or unsupported schema; it was left untouched.";
                return state;
            }
            var list = rawPins as List<object>;
            if (list == null && rawPins is object[]) list = ((object[])rawPins).ToList();
            if (list == null || list.Any(item => !(item is string)))
            {
                state.Pins = DefaultLayout();
                state.Malformed = true;
                state.UsedDefaultFallback = true;
                state.PreservedRaw = true;
                state.RecoveryReason = "The quick adjustment layout is malformed; defaults are shown until you change the layout.";
                return state;
            }
            // Migrate only the exact legacy factory layout. Subsequent explicit re-pins win.
            if (!doc.ContainsKey("layout_revision") && list.Cast<string>().SequenceEqual(new[] {
                RegistryPin("gpen_strength"), RegistryPin("look_uniformity"),
                RegistryPin("hybratrix_brightness"), RegistryPin("hybratrix_warmth") }))
                list = DefaultLayout().Cast<object>().ToList();
            var usable = new List<string>();
            var unknown = new List<string>();
            var invalid = new List<string>();
            var seen = new HashSet<string>(StringComparer.Ordinal);
            foreach (var pin in list.Cast<string>())
            {
                if (usable.Count >= MaxPins)
                {
                    invalid.Add(pin);
                    continue;
                }
                if (!seen.Add(pin))
                {
                    invalid.Add(pin);
                    continue;
                }
                bool unknownPin;
                string error;
                if (!PinKnownAndEligible(pin, out unknownPin, out error))
                {
                    if (unknownPin) unknown.Add(pin); else invalid.Add(pin);
                    continue;
                }
                usable.Add(pin);
            }
            state.Pins = usable.ToArray();
            state.UnknownPins = unknown.ToArray();
            state.InvalidPins = invalid.ToArray();
            state.PreservedRaw = unknown.Count != 0 || invalid.Count != 0;
            if (state.PreservedRaw)
                state.RecoveryReason = "Some quick adjustments are unavailable in this build; the saved layout was left untouched.";
            return state;
        }
    }
}
