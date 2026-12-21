using System;
using System.Collections;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Web.Script.Serialization;
using System.Windows.Forms;

namespace Fluxform
{
    internal enum SpectrixPresentationState
    {
        Ready,
        CategoryInfluence,
        ParameterInfluence,
        GlobalControl,
        NoLocalInfluence,
        ReferenceUnavailable,
        SuspendedLive
    }

    internal sealed class SpectrixInfluence
    {
        public string Id;
        public string Classification;
        public string Accuracy;
        public string[] Regions = new string[0];
        public bool Bilateral;
        public string Provider;
        public string Construction;
        public string Explanation;
        public string Subsystem;
        public string Tab;
        public string Group;

        public bool HasGeometry { get { return Regions.Length != 0; } }
        public bool IsGlobal { get { return Classification == "global geometry" || Regions.Contains("full_face"); } }
    }

    // Declarative SPECTRIX companion registry.  It deliberately contains no
    // ranges, defaults, persistence or command semantics: parameter truth stays
    // in Registry/parameter_registry.json and this file only classifies anatomy.
    internal static class SpectrixCatalog
    {
        private static readonly object Sync = new object();
        private static Dictionary<string, SpectrixInfluence> influences;
        private static HashSet<string> primitives;
        private static string loadError;

        public static string LoadError { get { EnsureLoaded(); return loadError; } }
        public static bool Available { get { EnsureLoaded(); return loadError == null; } }

        internal static string EngineFile(string name)
        {
            string baseDirectory = AppDomain.CurrentDomain.BaseDirectory;
            string direct = Path.Combine(baseDirectory, "engine");
            string candidate = Path.Combine(direct, name);
            if (File.Exists(candidate)) return candidate;
            var directory = new DirectoryInfo(baseDirectory);
            for (int depth = 0; directory != null && depth < 7; depth++, directory = directory.Parent)
            {
                candidate = Path.Combine(directory.FullName, "engine", name);
                if (File.Exists(candidate)) return candidate;
            }
            return Path.Combine(direct, name);
        }

        private static string Text(object value)
        {
            return value == null ? "" : Convert.ToString(value, CultureInfo.InvariantCulture);
        }

        private static string[] StringArray(object value)
        {
            var list = value as ArrayList;
            if (list == null) return new string[0];
            return list.Cast<object>().Select(x => Text(x)).ToArray();
        }

        private static void EnsureLoaded()
        {
            if (influences != null || loadError != null) return;
            lock (Sync)
            {
                if (influences != null || loadError != null) return;
                try
                {
                    string path = EngineFile("spectrix_influence.json");
                    if (!File.Exists(path)) throw new FileNotFoundException("Anatomy influence registry is missing.", path);
                    var serializer = new JavaScriptSerializer { MaxJsonLength = 8 * 1024 * 1024 };
                    var document = serializer.Deserialize<Dictionary<string, object>>(File.ReadAllText(path));
                    if (Convert.ToInt32(document["schema_version"], CultureInfo.InvariantCulture) != 1)
                        throw new InvalidOperationException("Unsupported Anatomy registry schema.");
                    var primitiveRows = (Dictionary<string, object>)document["region_primitives"];
                    var rows = (Dictionary<string, object>)document["influences"];
                    var parsed = new Dictionary<string, SpectrixInfluence>(StringComparer.Ordinal);
                    foreach (var pair in rows)
                    {
                        var row = (Dictionary<string, object>)pair.Value;
                        parsed[pair.Key] = new SpectrixInfluence {
                            Id = pair.Key,
                            Classification = Text(row["classification"]),
                            Accuracy = Text(row["accuracy"]),
                            Regions = StringArray(row["regions"]),
                            Bilateral = !row.ContainsKey("bilateral") || row["bilateral"] is bool && (bool)row["bilateral"],
                            Provider = Text(row["provider"]),
                            Construction = Text(row["construction"]),
                            Explanation = Text(row["explanation"]),
                            Subsystem = Text(row["subsystem"]),
                            Tab = Text(row["tab"]),
                            Group = Text(row["group"])
                        };
                    }
                    primitives = new HashSet<string>(primitiveRows.Keys, StringComparer.Ordinal);
                    influences = parsed;
                    Validate();
                }
                catch (Exception error)
                {
                    loadError = error.Message;
                    influences = null;
                    primitives = null;
                }
            }
        }

        public static void Validate()
        {
            EnsureLoaded();
            if (loadError != null) throw new InvalidOperationException("Anatomy registry failed to load: " + loadError);
            if (influences.Count != Registry.Params.Length)
                throw new InvalidOperationException("Anatomy covers " + influences.Count + " parameters, expected " + Registry.Params.Length + ".");
            var classifications = new HashSet<string>(new[] {
                "local geometry", "regional geometry", "global geometry", "optical", "photometric",
                "cosmetic mask", "local repair", "conditional or dependent", "non-spatial" }, StringComparer.Ordinal);
            var accuracies = new HashSet<string>(new[] { "derived", "approximation", "conditional", "non-spatial" }, StringComparer.Ordinal);
            foreach (var parameter in Registry.Params)
            {
                SpectrixInfluence influence;
                if (!influences.TryGetValue(parameter.Id, out influence))
                    throw new InvalidOperationException("Anatomy is unmapped for " + parameter.Id + ".");
                if (!classifications.Contains(influence.Classification))
                    throw new InvalidOperationException("Anatomy classification invalid for " + parameter.Id + ".");
                if (!accuracies.Contains(influence.Accuracy))
                    throw new InvalidOperationException("Anatomy accuracy invalid for " + parameter.Id + ".");
                if (influence.Tab != parameter.Tab || influence.Group != parameter.Group || influence.Subsystem != parameter.Subsystem)
                    throw new InvalidOperationException("Anatomy category metadata drifted for " + parameter.Id + ".");
                if ((influence.Accuracy == "non-spatial") != (influence.Regions.Length == 0 && influence.Classification == "non-spatial"))
                    throw new InvalidOperationException("Anatomy non-spatial contract invalid for " + parameter.Id + ".");
                foreach (string region in influence.Regions)
                    if (!primitives.Contains(region))
                        throw new InvalidOperationException("Anatomy region '" + region + "' does not resolve for " + parameter.Id + ".");
                if (influence.Regions.Length != influence.Regions.Distinct(StringComparer.Ordinal).Count())
                    throw new InvalidOperationException("Anatomy duplicate region for " + parameter.Id + ".");
                if (influence.Explanation.Length < 24)
                    throw new InvalidOperationException("Anatomy explanation missing for " + parameter.Id + ".");
            }
            foreach (string id in influences.Keys)
                if (!Registry.Params.Any(p => p.Id == id))
                    throw new InvalidOperationException("Anatomy references unknown parameter " + id + ".");
        }

        public static SpectrixInfluence For(string id)
        {
            EnsureLoaded();
            SpectrixInfluence influence;
            return influences != null && id != null && influences.TryGetValue(id, out influence) ? influence : null;
        }

        public static string[] UnionRegions(IEnumerable<string> parameterIds)
        {
            var result = new List<string>();
            var seen = new HashSet<string>(StringComparer.Ordinal);
            foreach (string id in parameterIds)
            {
                var influence = For(id);
                if (influence == null) continue;
                foreach (string region in influence.Regions)
                    if (seen.Add(region)) result.Add(region);
            }
            return result.ToArray();
        }

        public static string AccuracySummary(IEnumerable<string> parameterIds)
        {
            var values = parameterIds.Select(id => For(id)).Where(x => x != null).Select(x => x.Accuracy).Distinct(StringComparer.Ordinal).ToArray();
            if (values.Length == 1) return values[0];
            if (values.Contains("derived")) return "mixed derived";
            return values.Length == 0 ? "unmapped" : string.Join("/", values);
        }
    }

    // Canonical 478-point landmark geometry.  Points are converted once into
    // the pixel coordinate system of the source reference image; the renderer
    // applies one uniform aspect-preserving transform to client space.
    internal static class SpectrixGeometry
    {
        private static readonly object Sync = new object();
        private static PointF[] points;
        private static int[][] tessellation;
        private static Dictionary<string, int[][]> contours;
        private static int sourceWidth = 512, sourceHeight = 512;
        private static string loadError;
        private static readonly Dictionary<string, List<GraphicsPath>> cache = new Dictionary<string, List<GraphicsPath>>(StringComparer.Ordinal);

        public static string LoadError { get { EnsureLoaded(); return loadError; } }
        public static bool Available { get { EnsureLoaded(); return loadError == null; } }
        public static int SourceWidth { get { EnsureLoaded(); return sourceWidth; } }
        public static int SourceHeight { get { EnsureLoaded(); return sourceHeight; } }

        private static void EnsureLoaded()
        {
            if (points != null || loadError != null) return;
            lock (Sync)
            {
                if (points != null || loadError != null) return;
                try
                {
                    string path = SpectrixCatalog.EngineFile("spectrix_landmarks.json");
                    if (!File.Exists(path)) throw new FileNotFoundException("Anatomy canonical landmarks are missing.", path);
                    var serializer = new JavaScriptSerializer { MaxJsonLength = 8 * 1024 * 1024 };
                    var document = serializer.Deserialize<Dictionary<string, object>>(File.ReadAllText(path));
                    sourceWidth = Convert.ToInt32(document["width"], CultureInfo.InvariantCulture);
                    sourceHeight = Convert.ToInt32(document["height"], CultureInfo.InvariantCulture);
                    var pointRows = (ArrayList)document["points"];
                    var loaded = new PointF[pointRows.Count];
                    for (int i = 0; i < pointRows.Count; i++)
                    {
                        var row = (Dictionary<string, object>)pointRows[i];
                        loaded[i] = new PointF(
                            Convert.ToSingle(row["x"], CultureInfo.InvariantCulture) * sourceWidth,
                            Convert.ToSingle(row["y"], CultureInfo.InvariantCulture) * sourceHeight);
                    }
                    if (loaded.Length != 478) throw new InvalidOperationException("Canonical anatomy must contain 478 landmarks.");
                    tessellation = Edges((ArrayList)document["tessellation"]);
                    var contourRows = (Dictionary<string, object>)document["contours"];
                    contours = new Dictionary<string, int[][]>(StringComparer.Ordinal);
                    foreach (var pair in contourRows) contours[pair.Key] = Edges((ArrayList)pair.Value);
                    points = loaded;
                }
                catch (Exception error)
                {
                    loadError = error.Message;
                    points = null;
                }
            }
        }

        private static int[][] Edges(ArrayList rows)
        {
            var result = new int[rows.Count][];
            for (int i = 0; i < rows.Count; i++)
            {
                var row = (ArrayList)rows[i];
                result[i] = new[] { Convert.ToInt32(row[0], CultureInfo.InvariantCulture), Convert.ToInt32(row[1], CultureInfo.InvariantCulture) };
            }
            return result;
        }

        public static PointF Point(int index)
        {
            EnsureLoaded();
            return points[index];
        }

        public static int[][] Tessellation { get { EnsureLoaded(); return tessellation; } }
        public static int[][] Contour(string name) { EnsureLoaded(); return contours[name]; }

        private static PointF Mid(int a, int b)
        {
            PointF pa = Point(a), pb = Point(b);
            return new PointF((pa.X + pb.X) * .5f, (pa.Y + pb.Y) * .5f);
        }

        private static PointF Mid(params int[] indices)
        {
            float x = 0, y = 0;
            foreach (int index in indices) { x += Point(index).X; y += Point(index).Y; }
            return new PointF(x / indices.Length, y / indices.Length);
        }

        private static PointF Offset(PointF p, float x, float y) { return new PointF(p.X + x, p.Y + y); }

        private static GraphicsPath Polygon(IEnumerable<PointF> vertices)
        {
            var path = new GraphicsPath();
            var array = vertices.ToArray();
            if (array.Length >= 3) path.AddPolygon(array);
            return path;
        }

        private static GraphicsPath Ellipse(PointF center, float rx, float ry)
        {
            var path = new GraphicsPath();
            path.AddEllipse(center.X - rx, center.Y - ry, rx * 2, ry * 2);
            return path;
        }

        private static GraphicsPath Ribbon(IEnumerable<PointF> forward, float thickness)
        {
            var first = forward.ToArray();
            var second = first.Select(p => Offset(p, 0, thickness)).Reverse().ToArray();
            return Polygon(first.Concat(second));
        }

        private static void Add(List<GraphicsPath> output, GraphicsPath path)
        {
            if (path != null && path.PointCount > 0) output.Add(path);
        }

        private static IEnumerable<PointF> LandmarkPath(IEnumerable<int> indices)
        {
            return indices.Select(Point);
        }

        private static readonly int[] Oval = { 10, 338, 297, 332, 284, 251, 389, 356, 454, 323, 361, 288, 397,
            365, 379, 378, 400, 377, 152, 148, 176, 149, 150, 136, 172, 58, 132, 93, 234, 127, 162, 21, 54, 103, 67, 109 };
        private static readonly int[] LipsOuter = { 61, 185, 40, 39, 37, 0, 267, 269, 270, 409, 291, 375,
            321, 405, 314, 17, 84, 181, 91, 146 };
        private static readonly int[] LipsInner = { 78, 191, 80, 81, 82, 13, 312, 311, 310, 415, 308,
            324, 318, 402, 317, 14, 87, 178, 88, 95 };
        private static readonly int[] RightUpperLid = { 33, 246, 161, 160, 159, 158, 157, 173, 133 };
        private static readonly int[] RightLowerLid = { 33, 7, 163, 144, 145, 153, 154, 155, 133 };
        private static readonly int[] LeftUpperLid = { 263, 466, 388, 387, 386, 385, 384, 398, 362 };
        private static readonly int[] LeftLowerLid = { 263, 249, 390, 373, 374, 380, 381, 382, 362 };
        private static readonly int[] RightBrow = { 70, 63, 105, 66, 107 };
        private static readonly int[] LeftBrow = { 300, 293, 334, 296, 336 };

        public static GraphicsPath FaceOvalPath()
        {
            EnsureLoaded();
            return Polygon(LandmarkPath(Oval));
        }

        private static GraphicsPath EyePath(int[] upper, int[] lower)
        {
            return Polygon(LandmarkPath(upper).Concat(LandmarkPath(lower.Reverse().Skip(1).Take(lower.Length - 2))));
        }

        private static void AddEyePair(List<GraphicsPath> output, Func<int[], int[], GraphicsPath> build)
        {
            Add(output, build(RightUpperLid, RightLowerLid));
            Add(output, build(LeftUpperLid, LeftLowerLid));
        }

        private static GraphicsPath Iris(bool left)
        {
            return Ellipse(Point(left ? 473 : 468), 10.5f, 11.5f);
        }

        private static GraphicsPath RingAtIris(bool left)
        {
            var path = new GraphicsPath { FillMode = FillMode.Alternate };
            PointF c = Point(left ? 473 : 468);
            path.AddEllipse(c.X - 12.5f, c.Y - 13.5f, 25, 27);
            path.AddEllipse(c.X - 8.4f, c.Y - 9.2f, 16.8f, 18.4f);
            return path;
        }

        private static GraphicsPath LipPath()
        {
            var path = new GraphicsPath { FillMode = FillMode.Alternate };
            path.AddPolygon(LandmarkPath(LipsOuter).ToArray());
            path.AddPolygon(LandmarkPath(LipsInner).ToArray());
            return path;
        }

        private static GraphicsPath UpperLipPath()
        {
            var outer = LipsOuter.Take(11).Select(i => Point(i)).ToArray();
            var inner = LipsInner.Take(11).Select(i => Point(i)).Reverse().ToArray();
            return Polygon(outer.Concat(inner));
        }

        private static GraphicsPath LowerLipPath()
        {
            var outer = LipsOuter.Skip(10).Concat(LipsOuter.Take(1)).Select(i => Point(i)).ToArray();
            var inner = LipsInner.Skip(10).Concat(LipsInner.Take(1)).Select(i => Point(i)).Reverse().ToArray();
            return Polygon(outer.Concat(inner));
        }

        private static GraphicsPath ComplexionPath(bool protectedHoles)
        {
            var path = FaceOvalPath();
            path.FillMode = FillMode.Alternate;
            if (!protectedHoles) return path;
            foreach (var hole in ProtectedGroups())
                path.AddPolygon(LandmarkPath(hole).ToArray());
            return path;
        }

        private static IEnumerable<int[]> ProtectedGroups()
        {
            yield return new[] { 33, 133, 159, 145, 160, 144, 161, 163, 158, 153, 157, 154 };
            yield return new[] { 362, 263, 386, 374, 385, 380, 387, 373, 388, 390, 384, 381 };
            yield return new[] { 70, 63, 105, 66, 107, 46, 53, 52, 65, 55 };
            yield return new[] { 336, 296, 334, 293, 300, 285, 295, 282, 283, 276 };
            yield return new[] { 61, 0, 291, 17, 185, 409, 375, 146, 84, 314 };
            yield return new[] { 98, 97, 2, 326, 327, 164 };
        }

        private static GraphicsPath JawRibbon()
        {
            int[] lower = { 172, 136, 150, 149, 176, 148, 152, 377, 400, 378, 379, 365, 397 };
            var outer = LandmarkPath(lower).ToArray();
            var inner = outer.Select(p => Offset(p, 0, -17)).Reverse().ToArray();
            return Polygon(outer.Concat(inner));
        }

        private static GraphicsPath PhiltrumPath()
        {
            PointF nose = Point(2), upper = Point(0), leftPeak = Point(37), rightPeak = Point(267);
            float halfTop = 17;
            return Polygon(new[] {
                new PointF(nose.X - halfTop, nose.Y + 2), new PointF(nose.X + halfTop, nose.Y + 2),
                new PointF(rightPeak.X + 5, rightPeak.Y + 2), new PointF(upper.X, upper.Y + 3),
                new PointF(leftPeak.X - 5, leftPeak.Y + 2) });
        }

        private static GraphicsPath PhiltrumStrip(float centerOffset, float halfWidth)
        {
            PointF nose = Point(2), lip = Point(0);
            float cx = (nose.X + lip.X) * .5f + centerOffset;
            return Polygon(new[] {
                new PointF(cx - halfWidth, nose.Y + 2), new PointF(cx + halfWidth, nose.Y + 2),
                new PointF(cx + halfWidth * .8f, lip.Y + 1), new PointF(cx - halfWidth * .8f, lip.Y + 1) });
        }

        private static GraphicsPath BrowRibbon(int[] brow)
        {
            var forward = LandmarkPath(brow).ToArray();
            var lower = forward.Select(p => Offset(p, 0, 9)).Reverse();
            return Polygon(forward.Concat(lower));
        }

        private static void AddBothBrows(List<GraphicsPath> output)
        {
            Add(output, BrowRibbon(RightBrow));
            Add(output, BrowRibbon(LeftBrow));
        }

        private static void AddBrowEnds(List<GraphicsPath> output, bool tail)
        {
            // In the canonical face, array endpoints are medial-to-lateral for each brow.
            foreach (var brow in new[] { RightBrow, LeftBrow })
            {
                int index = tail ? brow[brow.Length - 1] : brow[0];
                Add(output, Ellipse(Point(index), 18, 9));
            }
        }

        private static float Distance(PointF a, PointF b)
        {
            float dx = a.X - b.X, dy = a.Y - b.Y;
            return (float)Math.Sqrt(dx * dx + dy * dy);
        }

        private static float EyeDistance()
        {
            return Distance(Mid(33, 133), Mid(263, 362));
        }

        private static float CanonicalFaceHeight()
        {
            return Math.Max(1f, Point(152).Y - Point(10).Y);
        }

        private static GraphicsPath OrientedEllipse(PointF center, float rx, float ry, float angleDegrees)
        {
            var path = Ellipse(center, rx, ry);
            using (var matrix = new Matrix())
            {
                matrix.RotateAt(angleDegrees, center);
                path.Transform(matrix);
            }
            return path;
        }

        private struct EyeFrame
        {
            public PointF Outer;
            public PointF Inner;
            public PointF Center;
            public PointF Axis;
            public float Width;
        }

        private static EyeFrame FrameFor(int outer, int inner)
        {
            var frame = new EyeFrame { Outer = Point(outer), Inner = Point(inner) };
            frame.Center = new PointF((frame.Outer.X + frame.Inner.X) * .5f, (frame.Outer.Y + frame.Inner.Y) * .5f);
            float dx = frame.Outer.X - frame.Inner.X, dy = frame.Outer.Y - frame.Inner.Y;
            frame.Width = Math.Max(1f, (float)Math.Sqrt(dx * dx + dy * dy));
            frame.Axis = new PointF(dx / frame.Width, dy / frame.Width);
            return frame;
        }

        private static void AddCanthi(List<GraphicsPath> output, bool outer)
        {
            // OCULATRIX tilt support in the audited inverse field is
            // bump((u∓.45)/widthfalloff) × bump((v-midlid)/.19w), with u positive
            // toward the anatomically lateral canthus.  The ellipse is the
            // localized visual footprint of that bump support.
            foreach (var frame in new[] { FrameFor(33, 133), FrameFor(263, 362) })
            {
                float sign = outer ? .45f : -.45f;
                float widthFalloff = outer ? .23f : .20f;
                var center = new PointF(
                    frame.Center.X + frame.Axis.X * frame.Width * sign,
                    frame.Center.Y + frame.Axis.Y * frame.Width * sign);
                float angle = (float)(Math.Atan2(frame.Axis.Y, frame.Axis.X) * 180 / Math.PI);
                Add(output, OrientedEllipse(center, frame.Width * widthFalloff, frame.Width * .19f, angle));
            }
        }

        private static void AddLidBands(List<GraphicsPath> output, bool upper)
        {
            foreach (var pair in new[] { Tuple.Create(RightUpperLid, RightLowerLid), Tuple.Create(LeftUpperLid, LeftLowerLid) })
            {
                int[] indices = upper ? pair.Item1 : pair.Item2;
                float shift = upper ? 9f : -8f;
                // Exclude the shared canthus endpoints: upper/lower supports meet
                // there anatomically, but their differentiable influence is the
                // central lid margin rather than the commissure itself.
                var forward = LandmarkPath(indices.Skip(1).Take(indices.Length - 2)).ToArray();
                var inner = forward.Select(p => Offset(p, 0, shift)).Reverse();
                Add(output, Polygon(forward.Concat(inner)));
            }
        }

        private static void AddLashLines(List<GraphicsPath> output, string kind)
        {
            foreach (var pair in new[] { Tuple.Create(RightUpperLid, RightLowerLid), Tuple.Create(LeftUpperLid, LeftLowerLid) })
            {
                if (kind == "outer")
                {
                    int outerIndex = pair.Item1[0];
                    Add(output, Ellipse(Offset(Point(outerIndex), 0, -3), 13, 7));
                }
                else
                {
                    int[] indices = kind == "upper" ? pair.Item1 : pair.Item2;
                    float shift = kind == "upper" ? -3f : 3f;
                    var line = LandmarkPath(indices).Select(p => Offset(p, 0, shift)).ToArray();
                    var inner = line.Select(p => Offset(p, 0, kind == "upper" ? 5 : -5)).Reverse();
                    Add(output, Polygon(line.Concat(inner)));
                }
            }
        }

        private static void AddSclera(List<GraphicsPath> output)
        {
            foreach (var pair in new[] { Tuple.Create(RightUpperLid, RightLowerLid, false), Tuple.Create(LeftUpperLid, LeftLowerLid, true) })
            {
                var path = EyePath(pair.Item1, pair.Item2);
                path.FillMode = FillMode.Alternate;
                PointF iris = Point(pair.Item3 ? 473 : 468);
                path.AddEllipse(iris.X - 10.5f, iris.Y - 11.5f, 21, 23);
                Add(output, path);
            }
        }

        private static void AddFreckleZone(List<GraphicsPath> output)
        {
            PointF center = Mid(50, 280, 168, 4);
            Add(output, Ellipse(center, 74, 45));
        }

        private static void AddStubbleZone(List<GraphicsPath> output)
        {
            // Mirrors the COSMETRIX stubble region: the beard follows the jaw
            // oval from sideburn to sideburn and closes across the upper-lip
            // contour, while the mustache band spans the nose underside to the
            // upper lip.  The lip polygon sits entirely inside the beard
            // polygon, so alternate fill subtracts it cleanly there; the
            // mustache band already follows the lip contour as its lower
            // boundary and needs no hole.
            int[] chain = { 454, 323, 361, 288, 397, 365, 379, 378, 400, 377, 152,
                148, 176, 149, 150, 136, 172, 58, 132, 93, 234, 61, 37, 0, 267, 291 };
            var beard = new GraphicsPath { FillMode = FillMode.Alternate };
            beard.AddPolygon(LandmarkPath(chain).ToArray());
            beard.AddPolygon(LandmarkPath(LipsOuter).ToArray());
            Add(output, beard);
            int[] mustache = { 61, 98, 97, 2, 326, 327, 291, 409, 270, 269, 267, 0, 37, 39, 40, 185 };
            Add(output, Polygon(LandmarkPath(mustache)));
        }

        private static void AddEyeSystem(List<GraphicsPath> output, bool anatomicalLeft)
        {
            int[] upper = anatomicalLeft ? LeftUpperLid : RightUpperLid;
            int[] lower = anatomicalLeft ? LeftLowerLid : RightLowerLid;
            int[] brow = anatomicalLeft ? LeftBrow : RightBrow;
            Add(output, EyePath(upper, lower));
            var upperLine = LandmarkPath(upper).ToArray();
            Add(output, Polygon(upperLine.Concat(upperLine.Select(x => Offset(x, 0, 9)).Reverse())));
            var lowerLine = LandmarkPath(lower).ToArray();
            Add(output, Polygon(lowerLine.Concat(lowerLine.Select(x => Offset(x, 0, -8)).Reverse())));
            Add(output, BrowRibbon(brow));
        }

        private static void AddNeotrixEyeLobes(List<GraphicsPath> output)
        {
            foreach (var frame in new[] { FrameFor(33, 133), FrameFor(263, 362) })
                Add(output, Ellipse(frame.Center, frame.Width * 1.10f, frame.Width * .67f));
        }

        private static void AddNeotrixBrowLobes(List<GraphicsPath> output)
        {
            // RC3 build_field anchors brow geometry at landmarks 105/334 with
            // rx=w and ry=.55w for each eye width.
            Add(output, Ellipse(Point(105), FrameFor(33, 133).Width, FrameFor(33, 133).Width * .55f));
            Add(output, Ellipse(Point(334), FrameFor(263, 362).Width, FrameFor(263, 362).Width * .55f));
        }

        private static void AddScaledLobe(List<GraphicsPath> output, PointF center, float rxScale, float ryScale)
        {
            float breadth = EyeDistance(), depth = CanonicalFaceHeight();
            Add(output, Ellipse(center, breadth * rxScale, depth * ryScale));
        }

        public static GraphicsPath EyeAperturePath(bool anatomicalLeft)
        {
            return EyePath(anatomicalLeft ? LeftUpperLid : RightUpperLid,
                anatomicalLeft ? LeftLowerLid : RightLowerLid);
        }

        public static GraphicsPath CanonicalBrowPath(bool anatomicalLeft)
        {
            return BrowRibbon(anatomicalLeft ? LeftBrow : RightBrow);
        }

        public static GraphicsPath CanonicalLipPath() { return LipPath(); }
        public static GraphicsPath CanonicalUpperLipPath() { return UpperLipPath(); }
        public static GraphicsPath CanonicalLowerLipPath() { return LowerLipPath(); }
        public static GraphicsPath CanonicalIrisPath(bool anatomicalLeft) { return Iris(anatomicalLeft); }

        private static List<GraphicsPath> Build(IEnumerable<string> regions)
        {
            EnsureLoaded();
            if (loadError != null) return new List<GraphicsPath>();
            var output = new List<GraphicsPath>();
            foreach (string region in regions.Distinct(StringComparer.Ordinal))
            {
                switch (region)
                {
                    case "face_oval":
                    case "full_face": Add(output, FaceOvalPath()); break;
                    case "complexion":
                    case "repair_domain": Add(output, ComplexionPath(true)); break;
                    case "forehead": AddScaledLobe(output, Mid(10, 33, 133, 263, 362), .62f, .22f); break;
                    case "temples": AddScaledLobe(output, Point(127), .34f, .24f); AddScaledLobe(output, Point(356), .34f, .24f); break;
                    case "brows": AddBothBrows(output); break;
                    case "brow_tail": AddBrowEnds(output, true); break;
                    case "brow_inner": AddBrowEnds(output, false); break;
                    case "eye_aperture": AddEyePair(output, EyePath); break;
                    case "left_eye_system": AddEyeSystem(output, true); break;
                    case "right_eye_system": AddEyeSystem(output, false); break;
                    case "neotrix_eye_lobe": AddNeotrixEyeLobes(output); break;
                    case "neotrix_brow_lobe": AddNeotrixBrowLobes(output); break;
                    case "upper_eyelid": AddLidBands(output, true); break;
                    case "lower_eyelid": AddLidBands(output, false); break;
                    case "outer_canthus": AddCanthi(output, true); break;
                    case "inner_canthus": AddCanthi(output, false); break;
                    case "iris": Add(output, Iris(false)); Add(output, Iris(true)); break;
                    case "limbal_ring": Add(output, RingAtIris(false)); Add(output, RingAtIris(true)); break;
                    case "sclera": AddSclera(output); break;
                    case "under_eye":
                        Add(output, Ellipse(Offset(Mid(145, 374), -30, 17), 30, 12));
                        Add(output, Ellipse(Offset(Mid(145, 374), 30, 17), 30, 12)); break;
                    case "tear_trough":
                        Add(output, Ellipse(Offset(Mid(133, 145), 8, 17), 21, 9));
                        Add(output, Ellipse(Offset(Mid(362, 374), -8, 17), 21, 9)); break;
                    case "upper_orbit":
                        Add(output, Ellipse(Offset(Mid(159, 107), 0, 1), 36, 11));
                        Add(output, Ellipse(Offset(Mid(386, 336), 0, 1), 36, 11)); break;
                    case "upper_lash_line": AddLashLines(output, "upper"); break;
                    case "lower_lash_line": AddLashLines(output, "lower"); break;
                    case "outer_lash_line": AddLashLines(output, "outer"); break;
                    case "nose_bridge": AddScaledLobe(output, Mid(4, 168), .42f, .22f); break;
                    case "nose_contour": AddScaledLobe(output, Mid(98, 327), .54f, .14f); break;
                    case "midface": AddScaledLobe(output, Mid(4, 168), .42f, .22f); break;
                    case "cheeks": AddScaledLobe(output, Point(50), .42f, .22f); AddScaledLobe(output, Point(280), .42f, .22f); break;
                    case "cheek_hollows":
                        AddScaledLobe(output, Point(50), .42f, .22f);
                        AddScaledLobe(output, Point(280), .42f, .22f); break;
                    case "contour_zone":
                        Add(output, Ellipse(Offset(Point(50), -3, 26), 44, 21));
                        Add(output, Ellipse(Offset(Point(280), 3, 26), 44, 21)); break;
                    case "jawline": AddScaledLobe(output, Point(172), .61f, .25f); AddScaledLobe(output, Point(397), .61f, .25f); break;
                    case "chin": AddScaledLobe(output, Mid(152, 17), .55f, .25f); break;
                    case "chin_lateral": AddScaledLobe(output, Mid(149, 378), .73f, .17f); break;
                    case "lower_face": Add(output, JawRibbon()); Add(output, Ellipse(Mid(61, 291, 152), 65, 60)); break;
                    case "philtrum": Add(output, PhiltrumPath()); break;
                    case "philtrum_columns": Add(output, PhiltrumStrip(-8, 3.8f)); Add(output, PhiltrumStrip(8, 3.8f)); break;
                    case "philtrum_groove": Add(output, PhiltrumStrip(0, 5.2f)); break;
                    case "philtrum_upper_shadow": Add(output, Ellipse(Offset(Point(2), 0, 8), 21, 8)); break;
                    case "lips": Add(output, LipPath()); break;
                    case "upper_lip": Add(output, UpperLipPath()); break;
                    case "lower_lip": Add(output, LowerLipPath()); break;
                    case "lip_border": Add(output, LipPath()); break;
                    case "cupids_bow": Add(output, Ellipse(Mid(37, 0, 267), 20, 9)); break;
                    case "lip_corners": Add(output, Ellipse(Point(61), 12, 10)); Add(output, Ellipse(Point(291), 12, 10)); break;
                    case "perioral":
                        {
                            var path = Ellipse(Mid(61, 291, 17), 66, 42);
                            path.FillMode = FillMode.Alternate;
                            path.AddPolygon(LandmarkPath(LipsOuter).ToArray());
                            Add(output, path);
                            break;
                        }
                    case "concealer_zone":
                        Add(output, Ellipse(Offset(Mid(33, 133, 145), 0, 20), 34, 15));
                        Add(output, Ellipse(Offset(Mid(263, 362, 374), 0, 20), 34, 15)); break;
                    case "highlight_zone":
                        Add(output, Ellipse(Mid(168, 4), 12, 39));
                        Add(output, Ellipse(Offset(Point(50), -2, -11), 35, 12));
                        Add(output, Ellipse(Offset(Point(280), 2, -11), 35, 12)); break;
                    case "blush_zone":
                        Add(output, Ellipse(Offset(Point(50), -4, 7), 39, 27));
                        Add(output, Ellipse(Offset(Point(280), 4, 7), 39, 27)); break;
                    case "freckle_zone": AddFreckleZone(output); break;
                    case "stubble_zone": AddStubbleZone(output); break;
                    case "eyeshadow_zone":
                        Add(output, Ellipse(Offset(Mid(159), -1, -13), 35, 12));
                        Add(output, Ellipse(Offset(Mid(386), 1, -13), 35, 12)); break;
                    case "eyebrow_hair": AddBothBrows(output); break;
                }
            }
            return output;
        }

        public static List<GraphicsPath> PathsFor(IEnumerable<string> regions)
        {
            string key = string.Join("|", regions.OrderBy(x => x, StringComparer.Ordinal));
            lock (Sync)
            {
                List<GraphicsPath> cached;
                if (cache.TryGetValue(key, out cached))
                    return cached.Select(path => (GraphicsPath)path.Clone()).ToList();
                var built = Build(regions);
                cache[key] = built.Select(path => (GraphicsPath)path.Clone()).ToList();
                return built;
            }
        }

        public static void ValidateFixture()
        {
            EnsureLoaded();
            if (!Available) throw new InvalidOperationException("Anatomy anatomy unavailable: " + loadError);
            foreach (string region in new[] { "outer_canthus", "inner_canthus", "upper_eyelid", "lower_eyelid", "iris", "sclera", "upper_lip", "lower_lip", "philtrum", "perioral", "jawline", "chin", "cheeks", "stubble_zone" })
                if (Build(new[] { region }).Count == 0)
                    throw new InvalidOperationException("Anatomy fixture region produced no geometry: " + region);

            Func<string, RectangleF[]> boundsOf = region => {
                var built = Build(new[] { region });
                try { return built.Select(path => path.GetBounds()).ToArray(); }
                finally { foreach (var path in built) path.Dispose(); }
            };
            var outer = boundsOf("outer_canthus");
            var inner = boundsOf("inner_canthus");
            if (outer.Length != 2 || inner.Length != 2)
                throw new InvalidOperationException("Anatomy canthi must remain bilateral pairs.");
            // Canonical image x increases toward the viewer's right.  The first
            // eye is anatomically right (viewer-left), so outer is smaller x;
            // the second is anatomical left, where outer is larger x.
            if (!(outer[0].Left + outer[0].Width / 2 < inner[0].Left + inner[0].Width / 2 &&
                  outer[1].Left + outer[1].Width / 2 > inner[1].Left + inner[1].Width / 2))
                throw new InvalidOperationException("Anatomy outer/inner canthus orientation regressed.");
            var upper = boundsOf("upper_eyelid");
            var lower = boundsOf("lower_eyelid");
            if (upper.Zip(lower, (a, b) => a.Top < b.Top).Any(x => !x))
                throw new InvalidOperationException("Anatomy upper/lower eyelid ordering regressed: " + string.Join(";", upper.Zip(lower, (a, b) => a.Top.ToString("0.0", CultureInfo.InvariantCulture) + "/" + b.Top.ToString("0.0", CultureInfo.InvariantCulture))));
            var upperLip = boundsOf("upper_lip")[0];
            var lowerLip = boundsOf("lower_lip")[0];
            if (upperLip.Top + upperLip.Height / 2 >= lowerLip.Top + lowerLip.Height / 2)
                throw new InvalidOperationException("Anatomy upper/lower lip ordering regressed.");
            var rightFrame = FrameFor(33, 133);
            float expectedX = rightFrame.Center.X + rightFrame.Axis.X * rightFrame.Width * .45f;
            float actualX = outer[0].Left + outer[0].Width / 2;
            if (Math.Abs(actualX - expectedX) > 2.5f)
                throw new InvalidOperationException("Anatomy outer-tilt mathematical support center regressed.");
            var cheek = boundsOf("cheeks")[0];
            float expectedWidth = EyeDistance() * .42f * 2;
            if (Math.Abs(cheek.Width - expectedWidth) > 2.5f)
                throw new InvalidOperationException("Anatomy Face shape cheek lobe scale regressed.");
        }
    }

    // Editor-only inspection control.  It never receives, copies or mutates a
    // camera/transformed bitmap.  Its only visual input is the procedural
    // canonical landmark set, so output isolation is architectural rather than
    // a paint-time convention.
    internal sealed class SpectrixSurface : Control
    {
        private readonly MotionChannel visibility;
        private Bitmap anatomy;
        private Size anatomySize;
        private SpectrixPresentationState state = SpectrixPresentationState.Ready;
        private string title = "Anatomical awareness ready";
        private string explanation = "Hover a refinement control to see its anatomical influence. Anatomy is available while offline and never appears in live output.";
        private string classification = "";
        private string accuracy = "";
        private string[] regions = new string[0];
        private string targetKey = "";
        private bool suspended;

        public SpectrixSurface()
        {
            SetStyle(ControlStyles.OptimizedDoubleBuffer | ControlStyles.AllPaintingInWmPaint |
                ControlStyles.UserPaint | ControlStyles.ResizeRedraw | ControlStyles.Selectable, true);
            BackColor = Ui.Obsidian;
            visibility = new MotionChannel(this);
            visibility.Snap(0);
            TabStop = false;
            AccessibleName = "Anatomy anatomical awareness reference";
        }

        public SpectrixPresentationState State { get { return state; } }
        public string TargetKey { get { return targetKey; } }
        public string[] Regions { get { return regions.ToArray(); } }
        public bool Suspended { get { return suspended; } }
        public double VisualAmount { get { return visibility.Value; } }

        public void SetSuspended(bool value)
        {
            if (suspended == value) return;
            suspended = value;
            if (value)
            {
                state = SpectrixPresentationState.SuspendedLive;
                title = "Anatomy suspended";
                explanation = "Live visual processing is active or starting. Anatomical influence graphics are editor-only and never enter live output.";
                regions = new string[0];
                targetKey = "";
                visibility.Snap(0);
            }
            else
            {
                state = SpectrixPresentationState.Ready;
                title = "Anatomical awareness ready";
                explanation = "Hover a refinement control to see its anatomical influence. Anatomy is available while offline and never appears in live output.";
                visibility.Snap(0);
            }
            Invalidate();
        }

        public void Show(bool category, string key, string label, string detail, string influenceClass,
            string accuracyClass, IEnumerable<string> regionIds)
        {
            if (suspended) return;
            string nextKey = (category ? "category:" : "parameter:") + key;
            var nextRegions = regionIds == null ? new string[0] : regionIds.Distinct(StringComparer.Ordinal).ToArray();
            bool nonSpatial = nextRegions.Length == 0;
            bool global = nextRegions.Contains("full_face") || influenceClass == "global geometry";
            state = nonSpatial ? SpectrixPresentationState.NoLocalInfluence :
                global ? SpectrixPresentationState.GlobalControl :
                category ? SpectrixPresentationState.CategoryInfluence : SpectrixPresentationState.ParameterInfluence;
            title = label;
            explanation = detail;
            classification = influenceClass;
            accuracy = accuracyClass;
            regions = nextRegions;
            if (targetKey != nextKey)
            {
                targetKey = nextKey;
                visibility.Snap(0);
                visibility.To(1, Motion.AnatomicalMs);
            }
            else visibility.To(1, Motion.ToggleMs);
            Invalidate();
        }

        public void ClearInfluence()
        {
            if (suspended) return;
            if (targetKey.Length == 0 && visibility.Value <= 0) return;
            targetKey = "";
            state = SpectrixPresentationState.Ready;
            title = "Anatomical awareness ready";
            explanation = "Hover a refinement control to see its anatomical influence. Anatomy is available while offline and never appears in live output.";
            classification = accuracy = "";
            visibility.To(0, Motion.AnatomicalMs);
            Invalidate();
        }

        public void SetPreferenceDisabled()
        {
            if (suspended) return;
            state = SpectrixPresentationState.Ready;
            title = "Anatomy disabled";
            explanation = "Enable Anatomy — Anatomical Awareness in the Refinement inspector to inspect anatomical influence. The canonical reference remains offline-only.";
            classification = accuracy = "";
            regions = new string[0];
            targetKey = "";
            visibility.Snap(0);
            Invalidate();
        }

        public void SetUnavailable(string reason)
        {
            state = SpectrixPresentationState.ReferenceUnavailable;
            title = "Reference unavailable";
            explanation = reason;
            regions = new string[0];
            targetKey = "";
            visibility.Snap(0);
            Invalidate();
        }

        private Rectangle AnatomyBounds()
        {
            int top = Width < 430 ? 58 : 36;
            // The footer band owns title + meta + the wrapped explanation —
            // ~118 px.  Reserving less let the text paint inside the viewport
            // and across its bottom border.
            int bottom = Width < 430 ? 124 : 118;
            return new Rectangle(14, top, Math.Max(40, Width - 28), Math.Max(40, Height - top - bottom));
        }

        // Canonical inspection viewport in source-reference pixels.  The
        // underlying coordinate system remains the full 512×512 landmark image;
        // this crop only selects the head-bearing aperture and uses one uniform
        // scale for both anatomy and overlay, with explicit letterboxing.
        private const float ReferenceCropX = 126f;
        private const float ReferenceCropY = 146f;
        private const float ReferenceCropWidth = 268f;
        private const float ReferenceCropHeight = 272f;

        private static void TransformFor(Rectangle bounds, out float scale, out float ox, out float oy)
        {
            scale = Math.Min(bounds.Width / ReferenceCropWidth, bounds.Height / ReferenceCropHeight);
            ox = bounds.Left + (bounds.Width - ReferenceCropWidth * scale) * .5f - ReferenceCropX * scale;
            oy = bounds.Top + (bounds.Height - ReferenceCropHeight * scale) * .5f - ReferenceCropY * scale;
        }

        private void EnsureAnatomy(Rectangle bounds)
        {
            if (anatomy != null && anatomySize == bounds.Size) return;
            if (anatomy != null) anatomy.Dispose();
            anatomySize = bounds.Size;
            anatomy = new Bitmap(Math.Max(1, bounds.Width), Math.Max(1, bounds.Height));
            using (var g = Graphics.FromImage(anatomy))
            {
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                using (var backing = new LinearGradientBrush(new Rectangle(0, 0, Math.Max(1, bounds.Width), Math.Max(1, bounds.Height)),
                    Color.FromArgb(24, 22, 33), Color.FromArgb(13, 13, 20), 90f))
                    g.FillRectangle(backing, 0, 0, bounds.Width, bounds.Height);

                float scale, ox, oy;
                TransformFor(new Rectangle(0, 0, bounds.Width, bounds.Height), out scale, out ox, out oy);
                Func<PointF, PointF> map = p => new PointF(ox + p.X * scale, oy + p.Y * scale);
                Func<int, PointF> lm = i => map(SpectrixGeometry.Point(i));
                var matrix = new Matrix(scale, 0, 0, scale, ox, oy);
                GraphicsPath face = null;
                try
                {
                    face = SpectrixGeometry.FaceOvalPath();
                    face.Transform(matrix);
                    PointF center = lm(168);
                    using (var halo = new SolidBrush(Color.FromArgb(22, 168, 130, 248)))
                        g.FillEllipse(halo, center.X - bounds.Height * .42f, center.Y - bounds.Height * .42f,
                            bounds.Height * .84f, bounds.Height * .84f);
                    using (var fill = new PathGradientBrush(face))
                    {
                        fill.CenterPoint = new PointF(center.X - bounds.Width * .06f, center.Y - bounds.Height * .08f);
                        fill.CenterColor = Color.FromArgb(112, 109, 150);
                        fill.SurroundColors = new[] { Color.FromArgb(29, 26, 52) };
                        g.FillPath(fill, face);
                    }

                    var faceClipState = g.Save();
                    g.SetClip(face);
                    try
                    {
                        // Model the planes of the face around the overlay landmarks.
                        Action<int, float, float, Color> plane = (index, rx, ry, color) => {
                            PointF pt = lm(index);
                            using (var path = new GraphicsPath())
                            {
                                path.AddEllipse(pt.X - rx * scale, pt.Y - ry * scale, 2 * rx * scale, 2 * ry * scale);
                                using (var glow = new PathGradientBrush(path))
                                {
                                    glow.CenterColor = color;
                                    glow.SurroundColors = new[] { Color.FromArgb(0, color) };
                                    g.FillPath(glow, path);
                                }
                            }
                        };
                        Color shadow = Color.FromArgb(116, 13, 14, 40);
                        Color light = Color.FromArgb(94, 212, 220, 255);
                        plane(151, 78, 45, light);
                        foreach (int i in new[] { 468, 473 }) plane(i, 41, 21, shadow);
                        foreach (int i in new[] { 50, 280 }) plane(i, 39, 30, light);
                        foreach (int i in new[] { 129, 358 }) plane(i, 14, 28, shadow);
                        plane(2, 23, 8, shadow);
                        plane(6, 10, 31, light);
                        plane(4, 13, 10, light);
                        plane(18, 32, 9, shadow);
                        plane(175, 31, 17, light);
                    }
                    finally { g.Restore(faceClipState); }

                    using (var meshPen = new Pen(Color.FromArgb(61, 177, 177, 233), .62f))
                        foreach (var edge in SpectrixGeometry.Tessellation)
                            g.DrawLine(meshPen, map(SpectrixGeometry.Point(edge[0])), map(SpectrixGeometry.Point(edge[1])));

                    foreach (bool anatomicalLeft in new[] { false, true })
                    {
                        using (var brow = SpectrixGeometry.CanonicalBrowPath(anatomicalLeft))
                        {
                            brow.Transform(matrix);
                            using (var brush = new SolidBrush(Color.FromArgb(85, 21, 19, 44)))
                                g.FillPath(brush, brow);
                            using (var pen = new Pen(Color.FromArgb(75, 122, 113, 145), .75f))
                                g.DrawPath(pen, brow);
                        }
                        using (var eye = SpectrixGeometry.EyeAperturePath(anatomicalLeft))
                        {
                            eye.Transform(matrix);
                            using (var brush = new SolidBrush(Color.FromArgb(106, 177, 181, 211)))
                                g.FillPath(brush, eye);
                            using (var pen = new Pen(Color.FromArgb(108, 207, 201, 213), .9f))
                                g.DrawPath(pen, eye);
                        }
                        using (var iris = SpectrixGeometry.CanonicalIrisPath(anatomicalLeft))
                        using (var apertureClip = SpectrixGeometry.EyeAperturePath(anatomicalLeft))
                        {
                            iris.Transform(matrix);
                            RectangleF unscaledIris = iris.GetBounds();
                            float icx = unscaledIris.Left + unscaledIris.Width * .5f;
                            float icy = unscaledIris.Top + unscaledIris.Height * .5f;
                            using (var shrink = new Matrix(.94f, 0, 0, .94f, icx * .06f, icy * .06f))
                                iris.Transform(shrink);
                            apertureClip.Transform(matrix);
                            var eyeClipState = g.Save();
                            g.SetClip(apertureClip);
                            try
                            {
                                RectangleF ib = iris.GetBounds();
                                using (var brush = new SolidBrush(Color.FromArgb(245, 16, 25, 52)))
                                    g.FillEllipse(brush, ib.Left, ib.Top, ib.Width, ib.Height);
                                using (var brush = new LinearGradientBrush(ib, Color.FromArgb(31, 42, 78), Color.FromArgb(102, 183, 201), 90f))
                                    g.FillEllipse(brush, ib.Left + ib.Width * .18f, ib.Top + ib.Height * .16f, ib.Width * .64f, ib.Height * .64f);
                                using (var pupil = new SolidBrush(Color.FromArgb(230, 6, 6, 10)))
                                    g.FillEllipse(pupil, ib.Left + ib.Width * .29f, ib.Top + ib.Height * .29f, ib.Width * .42f, ib.Height * .42f);
                                using (var glint = new SolidBrush(Color.FromArgb(150, 237, 234, 230)))
                                    g.FillEllipse(glint, ib.Left + ib.Width * .58f, ib.Top + ib.Height * .24f,
                                        Math.Max(1.2f, ib.Width * .09f), Math.Max(1.2f, ib.Height * .09f));
                            }
                            finally { g.Restore(eyeClipState); }
                        }
                    }

                    using (var lips = SpectrixGeometry.CanonicalLipPath())
                    {
                        lips.Transform(matrix);
                        using (var brush = new SolidBrush(Color.FromArgb(141, 58, 36, 76)))
                            g.FillPath(brush, lips);
                        using (var pen = new Pen(Color.FromArgb(75, 192, 148, 197), .95f))
                            g.DrawPath(pen, lips);
                    }
                    using (var upper = SpectrixGeometry.CanonicalUpperLipPath())
                    using (var lower = SpectrixGeometry.CanonicalLowerLipPath())
                    {
                        upper.Transform(matrix); lower.Transform(matrix);
                        using (var brush = new SolidBrush(Color.FromArgb(42, 244, 184, 220)))
                            g.FillPath(brush, lower);
                        using (var pen = new Pen(Color.FromArgb(65, 12, 10, 18), .8f))
                        {
                            g.DrawPath(pen, upper); g.DrawPath(pen, lower);
                        }
                    }

                    using (var outline = new Pen(Color.FromArgb(150, 237, 234, 230), 1.35f))
                        g.DrawPath(outline, face);
                    int tick = Math.Max(8, (int)(10 * Math.Min(scale, 2f)));
                    using (var pen = new Pen(Color.FromArgb(90, 176, 146, 102), 1f))
                    {
                        g.DrawLine(pen, 8, 8, 8 + tick, 8);
                        g.DrawLine(pen, 8, 8, 8, 8 + tick);
                        g.DrawLine(pen, bounds.Width - 9, 8, bounds.Width - 9 - tick, 8);
                        g.DrawLine(pen, bounds.Width - 9, 8, bounds.Width - 9, 8 + tick);
                        g.DrawLine(pen, 8, bounds.Height - 9, 8 + tick, bounds.Height - 9);
                        g.DrawLine(pen, 8, bounds.Height - 9, 8, bounds.Height - 9 - tick);
                        g.DrawLine(pen, bounds.Width - 9, bounds.Height - 9, bounds.Width - 9 - tick, bounds.Height - 9);
                        g.DrawLine(pen, bounds.Width - 9, bounds.Height - 9, bounds.Width - 9, bounds.Height - 9 - tick);
                    }
                    foreach (string name in new[] { "left_eye", "right_eye", "lips" })
                    using (var pen = new Pen(Color.FromArgb(name == "lips" ? 55 : 48, 237, 234, 230), name == "lips" ? .95f : .82f))
                        foreach (var edge in SpectrixGeometry.Contour(name))
                            g.DrawLine(pen, map(SpectrixGeometry.Point(edge[0])), map(SpectrixGeometry.Point(edge[1])));
                    using (var dots = new SolidBrush(Color.FromArgb(25, 237, 234, 230)))
                        for (int i = 0; i < 468; i += 11)
                        {
                            PointF c = lm(i);
                            g.FillEllipse(dots, c.X - .75f, c.Y - .75f, 1.5f, 1.5f);
                        }
                }
                finally
                {
                    if (face != null) face.Dispose();
                    matrix.Dispose();
                }
            }
        }

        private static void PaintInfluence(Graphics g, Rectangle bounds, string[] regionIds, string accuracyClass, double amount)
        {
            float scale, ox, oy;
            TransformFor(bounds, out scale, out ox, out oy);
            List<GraphicsPath> paths = SpectrixGeometry.PathsFor(regionIds);
            var influenceClipState = g.Save();
            try
            {
                using (var matrix = new Matrix(scale, 0, 0, scale, ox, oy))
                {
                    foreach (var path in paths) path.Transform(matrix);
                    // Influence never escapes the anatomy: clip to the intersection of
                    // the viewport and the canonical face silhouette, so crimson cannot
                    // bleed into surrounding graphite no matter how the region geometry
                    // is authored.
                    using (var silhouette = SpectrixGeometry.FaceOvalPath())
                    {
                        silhouette.Transform(matrix);
                        g.SetClip(bounds);
                        using (var faceRegion = new Region(silhouette))
                            g.IntersectClip(faceRegion);
                    }
                    bool conditional = accuracyClass == "conditional";
                    int fillAlpha = (int)(38 * amount);
                    int edgeAlpha = (int)(178 * amount);
                    using (var union = new Region())
                    {
                        union.MakeEmpty();
                        foreach (var path in paths) union.Union(path);
                        // Directional heat focus: the fill blooms from the centre of
                        // the affected anatomy and falls off toward its perimeter,
                        // instead of a flat mechanical wash.  Conditional accuracy
                        // keeps its diagnostic hatch overlay.
                        RectangleF focus = union.GetBounds(g);
                        using (var focusPath = new GraphicsPath())
                        {
                            focusPath.AddEllipse(focus);
                            using (var heat = new PathGradientBrush(focusPath))
                            {
                                heat.CenterColor = Color.FromArgb(Math.Min(255, fillAlpha * 2), Ui.SpectrixCrimson);
                                heat.SurroundColors = new[] { Color.FromArgb(fillAlpha / 3, Ui.SpectrixCrimson) };
                                if (!conditional) g.FillRegion(heat, union);
                            }
                        }
                        if (conditional)
                            using (var hatch = new HatchBrush(HatchStyle.ForwardDiagonal, Color.FromArgb(fillAlpha, Ui.SpectrixCrimson), Color.FromArgb(Math.Max(1, fillAlpha / 4), Ui.SpectrixCrimson)))
                                g.FillRegion(hatch, union);
                    }
                    foreach (var path in paths)
                    {
                        using (var pen = new Pen(Color.FromArgb(edgeAlpha, Ui.SpectrixCrimson), 1.15f))
                        {
                            if (accuracyClass != "derived") pen.DashStyle = DashStyle.Dash;
                            g.DrawPath(pen, path);
                        }
                    }
                }
            }
            finally
            {
                g.Restore(influenceClipState);
                foreach (var path in paths) path.Dispose();
            }
        }

        protected override void OnResize(EventArgs e)
        {
            base.OnResize(e);
            if (anatomy != null) { anatomy.Dispose(); anatomy = null; }
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing && anatomy != null) anatomy.Dispose();
            anatomy = null;
            base.Dispose(disposing);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            using (var brush = new SolidBrush(BackColor))
                g.FillRectangle(brush, ClientRectangle);
            Rectangle card = new Rectangle(0, 0, Width - 1, Height - 1);
            using (var path = Ui.CutPanel(card, 12))
            using (var brush = new SolidBrush(Ui.Blend(Ui.ScarDeep, Ui.Void, .32)))
                g.FillPath(brush, path);
            using (var pen = new Pen(Ui.StructureSoft, 1))
                g.DrawRectangle(pen, 0, 0, Width - 1, Height - 1);

            string stateText = suspended ? "Paused while live" :
                state == SpectrixPresentationState.CategoryInfluence ? "Region influence" :
                state == SpectrixPresentationState.ParameterInfluence ? "Control influence" :
                state == SpectrixPresentationState.GlobalControl ? "Whole-face control" :
                state == SpectrixPresentationState.NoLocalInfluence ? "No local influence" :
                state == SpectrixPresentationState.ReferenceUnavailable ? "Reference unavailable" :
                "Ready";
            TextRenderer.DrawText(g, "Anatomy", Ui.BrandSub, new Rectangle(14, 8, 120, 16),
                Ui.Rupture, TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix);
            if (Width < 330)
                TextRenderer.DrawText(g, stateText, Ui.SmallStrong, new Rectangle(14, 26, Width - 28, 16),
                    suspended ? Ui.Error : Ui.Gold, TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix | TextFormatFlags.EndEllipsis);
            else
                TextRenderer.DrawText(g, stateText, Ui.SmallStrong, new Rectangle(Width - 240, 8, 224, 16),
                    suspended ? Ui.Error : Ui.Gold, TextFormatFlags.Right | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix | TextFormatFlags.EndEllipsis);

            Rectangle bounds = AnatomyBounds();
            if (!SpectrixGeometry.Available)
            {
                if (state != SpectrixPresentationState.ReferenceUnavailable) SetUnavailable("Canonical landmark reference failed to load: " + SpectrixGeometry.LoadError);
            }
            else
            {
                EnsureAnatomy(bounds);
                if (anatomy != null) g.DrawImageUnscaled(anatomy, bounds.Left, bounds.Top);
                using (var pen = new Pen(Ui.StructureSoft, 1))
                    g.DrawRectangle(pen, bounds.Left, bounds.Top, bounds.Width - 1, bounds.Height - 1);
            }

            double amount = suspended ? 0 : visibility.Value;
            if (amount > .005 && regions.Length != 0 && SpectrixGeometry.Available)
                PaintInfluence(g, bounds, regions, accuracy, amount);

            // Footer anchors to the viewport frame, not the control edge, so
            // the text band can never drift back inside the anatomy rect.
            int footerY = bounds.Bottom + 6;
            Color titleColor = state == SpectrixPresentationState.NoLocalInfluence ? Ui.Muted : Ui.Spectral;
            TextRenderer.DrawText(g, title, Ui.Subhead, new Rectangle(14, footerY, Width - 28, 20),
                titleColor, TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix | TextFormatFlags.EndEllipsis);
            string meta = classification.Length == 0 ? "" : classification.ToUpperInvariant() + "  ·  " + accuracy.ToUpperInvariant();
            if (meta.Length != 0)
                TextRenderer.DrawText(g, meta, Ui.BrandSub, new Rectangle(14, footerY + 20, Width - 28, 13),
                    accuracy == "derived" ? Ui.Cyan : accuracy == "conditional" ? Ui.Warning : Ui.Faint,
                    TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix);
            TextRenderer.DrawText(g, explanation, Ui.Small, new Rectangle(14, footerY + 36, Width - 28, 72),
                Ui.Muted, TextFormatFlags.Left | TextFormatFlags.Top | TextFormatFlags.WordBreak | TextFormatFlags.NoPrefix | TextFormatFlags.EndEllipsis);
        }
    }
}
