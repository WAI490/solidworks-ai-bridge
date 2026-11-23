// CommandsFeatures3.cs - batch 2B of the hjbaard/solidworks-mcp port:
// loft, sweep, rib and full-round fillet.
//
// The operations and semantics mirror hjbaard/solidworks-mcp (MIT, see
// NOTICE.md): the same feature-manager calls with the same argument shapes
// (InsertProtrusionSwept4 with selection marks 1 = profile / 4 = path,
// InsertProtrusionBlend with each profile picked at its start point,
// InsertRib with the material side derived from the 'toward' point, and
// FeatureFillet3 full-round with face marks 2 / 512 / 4). No Python code
// was copied; the geometry (rounded open polyline paths, rib side rule,
// full-round side pairing) is re-implemented here in C#.
//
// swept_region from the same upstream batch is NOT here: it is an
// assembly/motion tool and belongs to batch 3.

using System;
using System.Collections.Generic;
using System.Web.Script.Serialization;
using SolidWorks.Interop.sldworks;
using SolidWorks.Interop.swconst;

namespace SolidWorksAIAddin
{
    public partial class Commands
    {
        private Dictionary<string, object> ExecutePorted3(string action, Dictionary<string, object> p)
        {
            switch (action)
            {
                case "add_swept_pipe":    return AddSweptPipe(p);
                case "add_swept_profile": return AddSweptProfile(p);
                case "add_lofted_solid":  return AddLoftedSolid(p);
                case "loft_sketches":     return LoftSketches(p);
                case "add_rib":           return AddRib(p);
                case "add_full_round":    return AddFullRound(p);
                default: return ExecutePorted4(action, p);
            }
        }

        // ---------- shared helpers ----------

        private static List<double> GetDoubleList(Dictionary<string, object> p, string key)
        {
            var list = new List<double>();
            object v;
            if (p == null || !p.TryGetValue(key, out v) || v == null) return list;
            if (v is string)
            {
                // models sometimes send the array as a JSON string: "[10, 30]"
                try { v = new JavaScriptSerializer().Deserialize<object>((string)v); }
                catch { return list; }
                if (v == null) return list;
            }
            v = UnwrapArray(v); // numeric-key dicts / ArrayList -> object[]
            var arr = v as object[];
            if (arr != null)
            {
                foreach (var item in arr)
                {
                    try { list.Add(Convert.ToDouble(item, System.Globalization.CultureInfo.InvariantCulture)); }
                    catch { }
                }
                return list;
            }
            var en = v as System.Collections.IEnumerable;
            if (en != null)
                foreach (var item in en)
                {
                    try { list.Add(Convert.ToDouble(item, System.Globalization.CultureInfo.InvariantCulture)); }
                    catch { }
                }
            return list;
        }

        private static List<double[]> PointsOf(object arrObj)
        {
            var list = new List<double[]>();
            var asStr = arrObj as string;
            if (asStr != null)
            {
                try { arrObj = new JavaScriptSerializer().Deserialize<object>(asStr); }
                catch { return list; }
            }
            arrObj = UnwrapArray(arrObj);
            var arr = arrObj as object[];
            if (arr == null) return list;
            bool allNumbers = arr.Length >= 4 && arr.Length % 2 == 0;
            if (allNumbers)
                foreach (var e in arr)
                    if (!(e is int || e is double || e is float || e is long || e is decimal)) { allNumbers = false; break; }
            if (allNumbers) // flat [x1, y1, x2, y2, ...] form
            {
                for (int i = 0; i + 1 < arr.Length; i += 2)
                    list.Add(new[] { Convert.ToDouble(arr[i], System.Globalization.CultureInfo.InvariantCulture), Convert.ToDouble(arr[i + 1], System.Globalization.CultureInfo.InvariantCulture) });
                return list;
            }
            foreach (var ptObj in arr)
            {
                var pt = UnwrapArray(ptObj) as object[];
                if (pt == null || pt.Length < 2) continue;
                list.Add(new[] { Convert.ToDouble(pt[0], System.Globalization.CultureInfo.InvariantCulture), Convert.ToDouble(pt[1], System.Globalization.CultureInfo.InvariantCulture) });
            }
            return list;
        }

        /// <summary>An array however it arrived: object[], ArrayList, or an
        /// object whose keys are "0", "1", "2", ... (some model pipelines
        /// re-emit arrays as objects).</summary>
        private static object UnwrapArray(object v)
        {
            if (v == null || v is object[]) return v;
            var al = v as System.Collections.ArrayList;
            if (al != null) { var a = new object[al.Count]; al.CopyTo(a, 0); return a; }
            var dict = v as Dictionary<string, object>;
            if (dict != null && dict.Count > 0)
            {
                var keys = new List<string>(dict.Keys);
                foreach (var k in keys) { int tmp; if (!int.TryParse(k, out tmp)) return v; }
                keys.Sort((a, b) => int.Parse(a).CompareTo(int.Parse(b)));
                var a2 = new object[keys.Count];
                for (int i = 0; i < keys.Count; i++) a2[i] = dict[keys[i]];
                return a2;
            }
            return v;
        }

        private static string DescribeItem(object item)
        {
            if (item == null) return "null";
            var dict = item as Dictionary<string, object>;
            if (dict != null)
            {
                var keys = new List<string>();
                foreach (var k in dict.Keys) keys.Add(k);
                string pts = dict.ContainsKey("points") ? DescribeValue(dict["points"]) : "no 'points' key";
                return "an object with keys [" + string.Join(", ", keys.ToArray()) + "]; points = " + pts;
            }
            var arr = item as object[];
            if (arr != null)
                return "an array of " + arr.Length + (arr.Length > 0 ? "; first element = " + DescribeValue(arr[0]) : "");
            return DescribeValue(item);
        }

        private bool SelectSketch(ModelDoc2 doc, string name, double x, double y, double z, bool append, int mark)
        {
            return ((ModelDocExtension)doc.Extension).SelectByID2(
                name, "SKETCH", x, y, z, append, mark, null, 0);
        }

        /// <summary>The Front datum plane (height 0) or a new ref plane
        /// parallel to it at heightMm toward +Z (negative: flipped).</summary>
        private Feature PlaneFeatureAtZ(ModelDoc2 doc, double heightMm, out bool created)
        {
            created = false;
            if (Math.Abs(heightMm) < 1e-9)
            {
                var datum = FindFeature(doc, "Front Plane");
                if (datum == null) throw new Exception("Front Plane datum not found.");
                return datum;
            }
            doc.ClearSelection2(true);
            SelectDatumPlane(doc, "Front Plane");
            var made = doc.FeatureManager.InsertRefPlane(
                heightMm < 0 ? 264 : 8, Mm(Math.Abs(heightMm)), // Distance=8, +Flip=256
                0, 0.0, 0, 0.0);
            if (made == null)
                throw new Exception("Could not create a plane at z=" + heightMm + " mm.");
            created = true;
            var feat = LastFeatureAny(doc);
            if (feat == null) throw new Exception("Could not identify the plane at z=" + heightMm + " mm.");
            return feat;
        }

        /// <summary>Draw an OPEN polyline path in the open sketch (mm),
        /// rounding interior corners with tangent arcs of radius bendMm
        /// (hjbaard's _round_polyline geometry). Returns the path length.</summary>
        private static double DrawOpenPath(SketchManager sk, List<double[]> ptsMm, double bendMm)
        {
            var clean = new List<double[]>();
            foreach (var q in ptsMm)
                if (clean.Count == 0 || Math.Abs(q[0] - clean[clean.Count - 1][0]) > 1e-9
                                     || Math.Abs(q[1] - clean[clean.Count - 1][1]) > 1e-9)
                    clean.Add(q);
            if (clean.Count < 2)
                throw new Exception("A sweep path needs at least 2 distinct points.");
            int n = clean.Count;
            var tIn = new double[n][]; var tOut = new double[n][];
            var centre = new double[n][]; var dir = new int[n];
            var theta = new double[n]; var has = new bool[n];
            var cornerIdx = new List<int>();
            for (int i = 1; i < n - 1; i++)
            {
                var a = clean[i - 1]; var v = clean[i]; var b = clean[i + 1];
                double ax = a[0] - v[0], ay = a[1] - v[1];
                double bx = b[0] - v[0], by = b[1] - v[1];
                double la = Math.Sqrt(ax * ax + ay * ay), lb = Math.Sqrt(bx * bx + by * by);
                ax /= la; ay /= la; bx /= lb; by /= lb;
                double cos = Math.Max(-1.0, Math.Min(1.0, ax * bx + ay * by));
                double th = Math.Acos(cos);
                if (Math.Abs(th - Math.PI) < 1e-6) continue; // straight through
                if (th < 1e-6)
                    throw new Exception("The path doubles back on itself at point " + i + "; a sweep path cannot fold back 180 degrees.");
                if (bendMm <= 0)
                    throw new Exception("bend_radius must be > 0 for a path with corners.");
                double setback = bendMm / Math.Tan(th / 2);
                if (setback > la - 1e-9 || setback > lb - 1e-9)
                    throw new Exception("bend_radius " + bendMm + " is too large for the segment at point " + i + ".");
                tIn[i] = new[] { v[0] + ax * setback, v[1] + ay * setback };
                tOut[i] = new[] { v[0] + bx * setback, v[1] + by * setback };
                double bisx = ax + bx, bisy = ay + by;
                double lbis = Math.Sqrt(bisx * bisx + bisy * bisy);
                double distC = bendMm / Math.Sin(th / 2);
                centre[i] = new[] { v[0] + bisx / lbis * distC, v[1] + bisy / lbis * distC };
                double cross = (tIn[i][0] - centre[i][0]) * (tOut[i][1] - centre[i][1])
                             - (tIn[i][1] - centre[i][1]) * (tOut[i][0] - centre[i][0]);
                dir[i] = cross > 0 ? 1 : -1;
                theta[i] = th; has[i] = true; cornerIdx.Add(i);
            }
            for (int k = 1; k < cornerIdx.Count; k++)
            {
                int prev = cornerIdx[k - 1], nxt = cornerIdx[k];
                double shared = Math.Sqrt(Math.Pow(clean[nxt][0] - clean[prev][0], 2)
                                        + Math.Pow(clean[nxt][1] - clean[prev][1], 2));
                double sPrev = Math.Sqrt(Math.Pow(tOut[prev][0] - clean[prev][0], 2)
                                       + Math.Pow(tOut[prev][1] - clean[prev][1], 2));
                double sNxt = Math.Sqrt(Math.Pow(tIn[nxt][0] - clean[nxt][0], 2)
                                      + Math.Pow(tIn[nxt][1] - clean[nxt][1], 2));
                if (sPrev + sNxt > shared - 1e-9)
                    throw new Exception("bend_radius " + bendMm + " is too large: the bends at points "
                        + prev + " and " + nxt + " overlap on the segment between them.");
            }
            double length = 0;
            sk.AddToDB = true;
            try
            {
                var cur = clean[0];
                foreach (int i in cornerIdx)
                {
                    double dl = Math.Sqrt(Math.Pow(tIn[i][0] - cur[0], 2) + Math.Pow(tIn[i][1] - cur[1], 2));
                    if (dl > 1e-9)
                    {
                        if (sk.CreateLine(Mm(cur[0]), Mm(cur[1]), 0, Mm(tIn[i][0]), Mm(tIn[i][1]), 0) == null)
                            throw new Exception("SolidWorks could not draw a path line.");
                        length += dl;
                    }
                    if (sk.CreateArc(Mm(centre[i][0]), Mm(centre[i][1]), 0,
                                     Mm(tIn[i][0]), Mm(tIn[i][1]), 0,
                                     Mm(tOut[i][0]), Mm(tOut[i][1]), 0, (short)dir[i]) == null)
                        throw new Exception("SolidWorks could not draw a path arc.");
                    length += bendMm * (Math.PI - theta[i]);
                    cur = tOut[i];
                }
                double dlEnd = Math.Sqrt(Math.Pow(clean[n - 1][0] - cur[0], 2) + Math.Pow(clean[n - 1][1] - cur[1], 2));
                if (sk.CreateLine(Mm(cur[0]), Mm(cur[1]), 0, Mm(clean[n - 1][0]), Mm(clean[n - 1][1]), 0) == null)
                    throw new Exception("SolidWorks could not draw a path line.");
                length += dlEnd;
            }
            finally { sk.AddToDB = false; }
            return length;
        }

        /// <summary>Draw the sweep path as a sketch on the Front plane and
        /// return its feature; pathLengthMm is the drawn length.</summary>
        private Feature DrawPathSketch(ModelDoc2 doc, List<double[]> ptsMm, double bendMm, bool smooth, out double pathLengthMm)
        {
            SelectDatumPlane(doc, "Front Plane");
            var sk = doc.SketchManager;
            sk.InsertSketch(true);
            try
            {
                if (smooth)
                {
                    var coords = new List<double>();
                    foreach (var q in ptsMm) { coords.Add(Mm(q[0])); coords.Add(Mm(q[1])); coords.Add(0.0); }
                    sk.AddToDB = true;
                    object seg;
                    try { seg = sk.CreateSpline2(coords.ToArray(), false); }
                    finally { sk.AddToDB = false; }
                    if (seg == null) throw new Exception("Spline path failed: CreateSpline2 returned nothing.");
                    pathLengthMm = ((SketchSegment)seg).GetLength() * 1000;
                }
                else
                {
                    pathLengthMm = DrawOpenPath(sk, ptsMm, bendMm);
                }
            }
            finally
            {
                doc.ClearSelection2(true); // before closing (batch-1 lesson)
                sk.InsertSketch(true);
            }
            var feat = LastFeatureAny(doc);
            if (feat == null) throw new Exception("Could not identify the path sketch just drawn.");
            return feat;
        }

        // ---------- swept pipe ----------

        private Dictionary<string, object> AddSweptPipe(Dictionary<string, object> p)
        {
            var path = GetPoints(p, "path");
            if (path.Count < 2) throw new Exception("Parameter 'path' needs at least 2 points [[x, y], ...].");
            double dia = Get(p, "diameter", 0);
            if (dia <= 0) throw new Exception("Parameter 'diameter' (mm) must be > 0.");
            double bend = Get(p, "bend_radius", 0);
            bool smooth = GetBool(p, "smooth", false);
            var doc = EnsurePart();
            return WithStill(doc, () =>
            {
                double len;
                var pathFeat = DrawPathSketch(doc, path, bend, smooth, out len);
                doc.ClearSelection2(true);
                if (!SelectSketch(doc, pathFeat.Name, 0, 0, 0, false, 4))
                    throw new Exception("Could not select the sweep path '" + pathFeat.Name + "'.");
                var feat = doc.FeatureManager.InsertProtrusionSwept4(
                    false, false, 0, false, false,   // Propagate, Alignment, TwistCtrl, KeepTangency, AdvSmoothing
                    0, 0,                            // Start/End matching
                    false, 0.0, 0.0, 0,              // thin body + thicknesses + type
                    0,                               // PathAlign
                    true, true, true,                // Merge, UseFeatScope, UseAutoSelect
                    0.0,                             // TwistAngle
                    true,                            // BMergeSmoothFaces
                    true, Mm(dia),                   // CircularProfile + diameter
                    0);                              // Direction
                if (feat == null)
                    throw new Exception("Sweep failed - is the path valid (corners need a bend_radius that fits)?");
                var f = (Feature)feat;
                RenameIfAsked(f, p);
                var res = FinishFeature(doc, f, string.Format(
                    "Swept pipe d={0} mm along a {1:0.##} mm path", dia, len));
                res["path_length_mm"] = Math.Round(len, 4);
                AttachVerification(res, doc, Math.PI * dia * dia / 4.0 * len); // Pappus: area x path length
                return res;
            });
        }

        // ---------- swept profile ----------

        private Dictionary<string, object> AddSweptProfile(Dictionary<string, object> p)
        {
            var prof = GetPoints(p, "profile");
            if (prof.Count < 3) throw new Exception("Parameter 'profile' needs at least 3 points [[u, v], ...].");
            var path = GetPoints(p, "path");
            if (path.Count < 2) throw new Exception("Parameter 'path' needs at least 2 points [[x, y], ...].");
            double bend = Get(p, "bend_radius", 0);
            var radii = GetRadii(p, prof.Count);
            // The profile sits on the Right plane (normal +X), so the path
            // must start at the origin heading +X (hjbaard's rule).
            var p0 = path[0];
            if (Math.Abs(p0[0]) > 1e-6 || Math.Abs(p0[1]) > 1e-6)
                throw new Exception("The sweep path must start at the origin (0, 0).");
            double[] p1 = null;
            for (int i = 1; i < path.Count; i++)
                if (Math.Abs(path[i][0] - p0[0]) > 1e-9 || Math.Abs(path[i][1] - p0[1]) > 1e-9) { p1 = path[i]; break; }
            if (p1 == null) throw new Exception("The sweep path needs at least 2 distinct points.");
            double dx = p1[0] - p0[0], dy = p1[1] - p0[1];
            if (dx / Math.Sqrt(dx * dx + dy * dy) < 1.0 - 1e-6)
                throw new Exception("The sweep path must start along +X (first segment pointing +X).");
            var doc = EnsurePart();
            return WithStill(doc, () =>
            {
                SelectDatumPlane(doc, "Right Plane");
                var sk = doc.SketchManager;
                sk.InsertSketch(true);
                try { DrawProfile(doc, prof, radii); }
                finally { doc.ClearSelection2(true); sk.InsertSketch(true); }
                var profFeat = LastFeatureAny(doc);
                if (profFeat == null) throw new Exception("Could not identify the profile sketch.");
                double len;
                var pathFeat = DrawPathSketch(doc, path, bend, false, out len);
                doc.ClearSelection2(true);
                if (!SelectSketch(doc, profFeat.Name, 0, 0, 0, false, 1))
                    throw new Exception("Could not select the profile '" + profFeat.Name + "'.");
                if (!SelectSketch(doc, pathFeat.Name, 0, 0, 0, true, 4))
                    throw new Exception("Could not select the path '" + pathFeat.Name + "'.");
                var feat = doc.FeatureManager.InsertProtrusionSwept4(
                    false, false, 0, false, false,
                    0, 0,
                    false, 0.0, 0.0, 0,
                    0,
                    true, true, true,
                    0.0,
                    true,
                    false, 0.0,                      // CircularProfile off: use the profile sketch
                    0);
                if (feat == null)
                    throw new Exception("Sweep failed - the profile must be on the Right plane and the path must start at the origin along +X.");
                var f = (Feature)feat;
                RenameIfAsked(f, p);
                var res = FinishFeature(doc, f, string.Format(
                    "Swept profile along a {0:0.##} mm path", len));
                res["path_length_mm"] = Math.Round(len, 4);
                bool plain = true;
                foreach (var r in radii) if (r > 0) { plain = false; break; }
                if (plain)
                {
                    double area = 0; // shoelace
                    for (int i = 0; i < prof.Count; i++)
                    {
                        var q = prof[(i + 1) % prof.Count];
                        area += prof[i][0] * q[1] - q[0] * prof[i][1];
                    }
                    AttachVerification(res, doc, Math.Abs(area) / 2.0 * len);
                }
                return res;
            });
        }

        // ---------- loft ----------

        /// <summary>A list parameter as a plain list, however the model sent
        /// it: a real array, a JSON string holding the array (some models
        /// stringify nested arguments), or one bare value (wrapped).</summary>
        private static List<object> RawList(object v)
        {
            var list = new List<object>();
            if (v == null) return list;
            v = UnwrapArray(v);
            var arr = v as object[];
            if (arr != null) { list.AddRange(arr); return list; }
            var s = v as string;
            if (s != null)
            {
                try { return RawList(new JavaScriptSerializer().Deserialize<object>(s)); }
                catch { return list; }
            }
            list.Add(v);
            return list;
        }

        private static string DescribeValue(object v)
        {
            if (v == null) return "nothing (parameter missing)";
            var arr = v as object[];
            if (arr != null) return "an array of " + arr.Length;
            var s = v as string;
            if (s != null) return "a string of length " + s.Length;
            return "a " + v.GetType().Name;
        }

        private Dictionary<string, object> AddLoftedSolid(Dictionary<string, object> p)
        {
            object profObj;
            p.TryGetValue("profiles", out profObj);
            var profItems = RawList(profObj);
            if (profItems.Count < 2)
                throw new Exception("A loft needs at least 2 profiles; 'profiles' arrived as "
                    + DescribeValue(profObj) + ".");
            var heights = new List<double>();
            object hObj;
            foreach (var h in RawList(p.TryGetValue("heights", out hObj) ? hObj : null))
                heights.Add(Convert.ToDouble(h, System.Globalization.CultureInfo.InvariantCulture));
            if (heights.Count != profItems.Count)
                throw new Exception("'heights' must have the same length as 'profiles'.");
            if (Math.Abs(heights[0]) > 1e-9)
                throw new Exception("heights[0] must be 0 (the first profile sits on the Front plane).");
            for (int i = 1; i < heights.Count; i++)
                if (heights[i] <= heights[i - 1])
                    throw new Exception("heights must be strictly increasing.");
            // Each section: a polygon (List<double[]>) or a circle (double[] {cx, cy, diameter}).
            var sections = new List<object>();
            for (int pi = 0; pi < profItems.Count; pi++)
            {
                var rawItem = profItems[pi];
                object item = rawItem;
                var itemStr = item as string;
                if (itemStr != null)
                {
                    try { item = new JavaScriptSerializer().Deserialize<object>(itemStr); }
                    catch { /* fall through: PointsOf will reject it below */ }
                }
                var dict = item as Dictionary<string, object>;
                if (dict != null && dict.ContainsKey("points"))
                {
                    var pts = PointsOf(dict["points"]);
                    if (pts.Count < 3) throw new Exception("Each polygon profile needs at least 3 points. Profile " + pi + " arrived as " + DescribeItem(item) + ".");
                    sections.Add(pts);
                }
                else if (dict != null)
                {
                    var c = GetPoint2(dict, "center");
                    double d = Get(dict, "diameter", 0);
                    if (d <= 0) throw new Exception("A round profile needs 'diameter' > 0.");
                    sections.Add(new[] { c[0], c[1], d });
                }
                else
                {
                    var pts = PointsOf(item);
                    if (pts.Count < 3) throw new Exception("Each polygon profile needs at least 3 points. Profile " + pi + " arrived as " + DescribeItem(item) + ".");
                    sections.Add(pts);
                }
            }
            var doc = EnsurePart();
            return WithStill(doc, () =>
            {
                var names = new List<string>();
                var picks = new List<double[]>();
                var sk = doc.SketchManager;
                for (int k = 0; k < sections.Count; k++)
                {
                    bool created;
                    var plane = PlaneFeatureAtZ(doc, heights[k], out created);
                    doc.ClearSelection2(true);
                    if (!plane.Select2(false, 0))
                        throw new Exception("Could not select the plane at z=" + heights[k] + ".");
                    sk.InsertSketch(true);
                    try
                    {
                        var circ = sections[k] as double[];
                        if (circ != null)
                        {
                            if (sk.CreateCircleByRadius(Mm(circ[0]), Mm(circ[1]), 0, Mm(circ[2]) / 2) == null)
                                throw new Exception("Could not draw the round profile at z=" + heights[k] + ".");
                            picks.Add(new[] { circ[0] + circ[2] / 2, circ[1], heights[k] });
                        }
                        else
                        {
                            var poly = (List<double[]>)sections[k];
                            DrawProfile(doc, poly, null);
                            picks.Add(new[] { poly[0][0], poly[0][1], heights[k] });
                        }
                    }
                    finally { doc.ClearSelection2(true); sk.InsertSketch(true); }
                    var sf = LastFeatureAny(doc);
                    if (sf == null) throw new Exception("Could not identify the profile sketch at z=" + heights[k] + ".");
                    names.Add(sf.Name);
                }
                doc.ClearSelection2(true);
                for (int k = 0; k < names.Count; k++)
                    if (!SelectSketch(doc, names[k], Mm(picks[k][0]), Mm(picks[k][1]), Mm(picks[k][2]), true, 1))
                        throw new Exception("Could not select profile '" + names[k] + "'.");
                var feat = doc.FeatureManager.InsertProtrusionBlend(
                    false, false, false, 1.0,        // Closed, KeepTangency, ForceNonRational, TessTolerance
                    0, 0,                            // Start/End matching
                    0.0, 0.0, false, false,          // tangent lengths + dirs
                    false, 0.0, 0.0, 0,              // thin body + thicknesses + type
                    true, true, true);               // Merge, UseFeatScope, UseAutoSelect
                if (feat == null)
                    throw new Exception("Loft failed - are the profiles stacked validly (consistent vertex order/orientation)?");
                var f = (Feature)feat;
                RenameIfAsked(f, p);
                return FinishFeature(doc, f, "Lofted through " + names.Count + " profiles");
            });
        }

        private Dictionary<string, object> LoftSketches(Dictionary<string, object> p)
        {
            var names = GetStringList(p, "sketches");
            if (names.Count < 2) throw new Exception("Parameter 'sketches' needs at least 2 sketch names.");
            var doc = EnsurePart();
            return WithStill(doc, () =>
            {
                doc.ClearSelection2(true);
                foreach (var nm in names)
                {
                    var pick = LoftPickPoint(doc, nm);
                    if (!SelectSketch(doc, nm, Mm(pick[0]), Mm(pick[1]), Mm(pick[2]), true, 1))
                        throw new Exception("Could not select the sketch '" + nm + "'.");
                }
                var feat = doc.FeatureManager.InsertProtrusionBlend(
                    false, false, false, 1.0, 0, 0, 0.0, 0.0, false, false,
                    false, 0.0, 0.0, 0, true, true, true);
                if (feat == null)
                    throw new Exception("Loft failed - is each sketch one closed outline, and do they lie apart from each other?");
                var f = (Feature)feat;
                RenameIfAsked(f, p);
                return FinishFeature(doc, f, "Lofted through " + names.Count + " sketches");
            });
        }

        /// <summary>Where a loft picks sketch `name`, in model mm: the start
        /// of its first segment, or a circle's point on the sketch x axis
        /// (hjbaard's _loft_pick_point).</summary>
        private double[] LoftPickPoint(ModelDoc2 doc, string name)
        {
            var feat = FindSketchFeature(doc, name);
            if (feat == null) throw new Exception("Sketch '" + name + "' not found in the active part.");
            var sketch = (Sketch)feat.GetSpecificFeature2();
            var segs = sketch.GetSketchSegments() as object[];
            if (segs != null)
            {
                foreach (object so in segs)
                {
                    var seg = (SketchSegment)so;
                    if (seg.ConstructionGeometry) continue;
                    var line = so as SketchLine;
                    if (line != null)
                    {
                        var sp = (SketchPoint)line.GetStartPoint2();
                        return SketchPointToModelMm(sketch, sp.X, sp.Y, sp.Z);
                    }
                    var arc = so as SketchArc;
                    if (arc != null)
                    {
                        if (arc.IsCircle() != 0)
                        {
                            var cp = (SketchPoint)arc.GetCenterPoint2();
                            return SketchPointToModelMm(sketch, cp.X + arc.GetRadius(), cp.Y, cp.Z);
                        }
                        var sp2 = (SketchPoint)arc.GetStartPoint2();
                        return SketchPointToModelMm(sketch, sp2.X, sp2.Y, sp2.Z);
                    }
                    break;
                }
            }
            throw new Exception("The sketch '" + name + "' starts with no line or arc to loft from.");
        }

        private double[] SketchPointToModelMm(Sketch sketch, double sx, double sy, double sz)
        {
            var mu = (MathUtility)_sw.GetMathUtility();
            var inv = (MathTransform)((MathTransform)sketch.ModelToSketchTransform).Inverse();
            var a = TransformPoint(inv, mu, sx, sy, sz);
            return new[] { a[0] * 1000, a[1] * 1000, a[2] * 1000 };
        }

        // ---------- rib ----------

        private Dictionary<string, object> AddRib(Dictionary<string, object> p)
        {
            var start = GetPoint2(p, "start");
            var end = GetPoint2(p, "end");
            var toward = GetPoint2(p, "toward");
            double thick = Get(p, "thickness", 0);
            if (thick <= 0) throw new Exception("Parameter 'thickness' (mm) must be > 0.");
            double z = Get(p, "z", 0);
            if (z < 0) throw new Exception("Parameter 'z' must be >= 0 (planes are offset from the Front plane toward +Z).");
            double dx = end[0] - start[0], dy = end[1] - start[1];
            double len = Math.Sqrt(dx * dx + dy * dy);
            if (len < 1e-9) throw new Exception("The rib line has zero length: start and end coincide.");
            // SW grows a rib to the RIGHT of start->end (viewed from +Z);
            // a 'toward' point on the left needs ReverseMaterialDir.
            double side = dx * (toward[1] - start[1]) - dy * (toward[0] - start[0]);
            if (Math.Abs(side) / len < 1e-6)
                throw new Exception("'toward' lies on the rib line; pick a point on the side to fill.");
            bool reverse = side > 0;
            var doc = EnsurePart();
            return WithStill(doc, () =>
            {
                bool created;
                var plane = PlaneFeatureAtZ(doc, z, out created);
                doc.ClearSelection2(true);
                if (!plane.Select2(false, 0))
                    throw new Exception("Could not select the plane at z=" + z + ".");
                var sk = doc.SketchManager;
                sk.InsertSketch(true);
                try
                {
                    sk.AddToDB = true;
                    try
                    {
                        if (sk.CreateLine(Mm(start[0]), Mm(start[1]), 0, Mm(end[0]), Mm(end[1]), 0) == null)
                            throw new Exception("Could not draw the rib line.");
                    }
                    finally { sk.AddToDB = false; }
                }
                finally { doc.ClearSelection2(true); sk.InsertSketch(true); }
                var sketchFeat = LastFeatureAny(doc);
                if (sketchFeat == null) throw new Exception("Could not identify the rib sketch.");
                var before = new HashSet<string>();
                var f0 = (Feature)doc.FirstFeature();
                while (f0 != null) { before.Add(f0.Name); f0 = (Feature)f0.GetNextFeature(); }
                doc.ClearSelection2(true);
                if (!sketchFeat.Select2(false, 0))
                    throw new Exception("Could not select the rib sketch.");
                // InsertRib returns nothing; the feature is found in the tree.
                doc.FeatureManager.InsertRib(true, false, Mm(thick), 0, reverse,
                                             false, false, 0.0, false, false);
                Feature rib = null;
                var f1 = (Feature)doc.FirstFeature();
                while (f1 != null)
                {
                    if (!before.Contains(f1.Name) && f1.GetTypeName2() == "Rib") { rib = f1; break; }
                    f1 = (Feature)f1.GetNextFeature();
                }
                if (rib == null)
                    throw new Exception("Rib not created: on the 'toward' side the rib meets no material. Pick 'toward' on the side where the part is (e.g. the inner corner).");
                RenameIfAsked(rib, p);
                return FinishFeature(doc, rib, string.Format("Rib {0} mm thick at z={1}", thick, z));
            });
        }

        // ---------- full-round fillet ----------

        private static double[] FacePointMm(Face2 face)
        {
            var edges = (object[])face.GetEdges();
            var v = (Vertex)((Edge)edges[0]).GetStartVertex();
            var pt = (double[])v.GetPoint();
            return new[] { pt[0] * 1000, pt[1] * 1000, pt[2] * 1000 };
        }

        private static string FacePlaneKey(Face2 face)
        {
            var fn = (double[])face.Normal;
            var pt = FacePointMm(face);
            double off = fn[0] * pt[0] + fn[1] * pt[1] + fn[2] * pt[2];
            return string.Format("{0:0.######},{1:0.######},{2:0.######}|{3:0.###}", fn[0], fn[1], fn[2], off);
        }

        private Dictionary<string, object> AddFullRound(Dictionary<string, object> p)
        {
            string faceTok = GetS(p, "face", "+z");
            double x = Get(p, "x", 0), y = Get(p, "y", 0), z = Get(p, "z", 0);
            double[] n; string sideIgnored;
            ParseFaceSelector(faceTok, out n, out sideIgnored);
            var doc = EnsurePart();
            return WithStill(doc, () =>
            {
                var centre = RequireFace(doc, faceTok, x, y, z);
                // Flat faces along the centre face's edges, standing square
                // to it (hjbaard's _side_faces), each once.
                var sides = new List<object[]>(); // {Face2, normal, pointMm}
                var seen = new HashSet<string>();
                seen.Add(FacePlaneKey(centre));
                foreach (object eo in (object[])centre.GetEdges())
                {
                    var adj = ((Edge)eo).GetTwoAdjacentFaces2() as object[];
                    if (adj == null) continue;
                    foreach (object fo in adj)
                    {
                        var face = (Face2)fo;
                        var surf = (Surface)face.GetSurface();
                        if (surf == null || !surf.IsPlane()) continue;
                        var fn = (double[])face.Normal;
                        if (Math.Abs(fn[0] * n[0] + fn[1] * n[1] + fn[2] * n[2]) > 1e-6) continue;
                        string key = FacePlaneKey(face);
                        if (seen.Contains(key)) continue;
                        seen.Add(key);
                        sides.Add(new object[] { face, fn, FacePointMm(face) });
                    }
                }
                // The opposite pair lying closest together (hjbaard's rule).
                int bi = -1, bj = -1;
                double best = double.MaxValue;
                bool tie = false;
                for (int i = 0; i < sides.Count; i++)
                {
                    var ni = (double[])sides[i][1]; var pi = (double[])sides[i][2];
                    for (int j = i + 1; j < sides.Count; j++)
                    {
                        var nj = (double[])sides[j][1]; var pj = (double[])sides[j][2];
                        if (ni[0] * nj[0] + ni[1] * nj[1] + ni[2] * nj[2] >= -0.999999) continue;
                        double dist = Math.Abs((pj[0] - pi[0]) * ni[0] + (pj[1] - pi[1]) * ni[1] + (pj[2] - pi[2]) * ni[2]);
                        if (dist < best - 1e-6) { best = dist; bi = i; bj = j; tie = false; }
                        else if (Math.Abs(dist - best) <= 1e-6) tie = true;
                    }
                }
                if (bi < 0)
                    throw new Exception("A full round needs two opposite flat side faces along the face, such as a rib's sides.");
                if (tie)
                    throw new Exception("Two pairs of side faces are equally far apart (" + Math.Round(best, 3) + " mm): the full round cannot tell which way to run.");
                doc.ClearSelection2(true);
                if (!SelectWithMark(doc, sides[bi][0], true, 2))
                    throw new Exception("Could not select the first side face for the full round.");
                if (!SelectWithMark(doc, centre, true, 512))
                    throw new Exception("Could not select the centre face for the full round.");
                if (!SelectWithMark(doc, sides[bj][0], true, 4))
                    throw new Exception("Could not select the second side face for the full round.");
                var feat = doc.FeatureManager.FeatureFillet3(
                    0, 0.0, 0.0, 0.0,                // Options, R1, R2, Rho (radius follows the width)
                    3,                               // Ftyp: full round
                    0, 0,                            // OverflowType, ConicRhoType
                    null, null, null, null,
                    null, null, null);
                if (feat == null)
                    throw new Exception("SolidWorks could not round the " + faceTok + " face off between its sides.");
                var f = (Feature)feat;
                RenameIfAsked(f, p);
                var res = FinishFeature(doc, f, string.Format(
                    "Full round across a {0:0.##} mm width", best));
                res["width_mm"] = Math.Round(best, 4);
                return res;
            });
        }
    }
}
