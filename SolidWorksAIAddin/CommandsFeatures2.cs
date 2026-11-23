using System;
using System.Collections;
using System.Collections.Generic;
using SolidWorks.Interop.sldworks;
using SolidWorks.Interop.swconst;

namespace SolidWorksAIAddin
{
    /// <summary>
    /// Batch-2A port of hjbaard/solidworks-mcp tools (MIT — see NOTICE.md):
    /// the sketch session (add_sketch / read_sketch / extrude_sketch /
    /// cut_sketch), profile tools with draft/merge/rotate/corner radii, the
    /// on-face family (face picked by direction token + a point lying on it,
    /// sketch coordinates via ISketch.ModelToSketchTransform — hjbaard's own
    /// mechanism), slots, a closed spline, and document listing/activation.
    ///
    /// Deliberate differences from hjbaard (documented in PORT_PLAN_FA.md):
    /// - add_sketch draws the chain at the exact given coordinates
    ///   (SketchManager.AddToDB) but does NOT run their constraint solver:
    ///   the sketch comes out under-defined (fully_defined=false). Geometry
    ///   is identical; dimensions/relations are not added.
    /// - corner_radii supports convex corners only (their solver also
    ///   rounds concave ones); a concave corner with a radius is refused
    ///   with a clear error instead of a wrong shape.
    /// - extrude_sketch's up_to supports 'next' (not '@x,y,z').
    /// - on-face tools do not dimension from edges (their from_edges).
    /// </summary>
    public partial class Commands
    {
        public object ExecutePorted2(string action, Dictionary<string, object> p)
        {
            switch (action)
            {
                // documents
                case "list_documents":    return ListDocuments();
                case "activate_document": return ActivateDocument(p);
                // sketch session
                case "add_sketch":        return AddSketch(p);
                case "read_sketch":       return ReadSketch(p);
                case "extrude_sketch":    return ExtrudeSketch(p);
                case "cut_sketch":        return CutSketch(p);
                // profiles
                case "add_extruded_profile": return AddExtrudedProfile(p);
                case "cut_profile":          return CutProfile(p);
                case "add_extruded_spline":  return AddExtrudedSpline(p);
                // on-face family
                case "add_hole_on_face":            return AddHoleOnFace(p);
                case "add_boss_on_face":            return AddBossOnFace(p);
                case "add_extruded_profile_on_face": return AddExtrudedProfileOnFace(p);
                case "cut_profile_on_face":          return CutProfileOnFace(p);
                case "cut_offset_pocket":            return CutOffsetPocket(p);
                // slots
                case "add_extruded_slot": return AddExtrudedSlot(p);
                case "cut_slot":          return CutSlot(p);
                default: return ExecutePorted3(action, p); // batch 2B (CommandsFeatures3.cs)
            }
        }

        // ---------- small param helpers ----------

        private static bool GetBool(Dictionary<string, object> p, string key, bool def)
            => p.ContainsKey(key) && p[key] != null ? Convert.ToBoolean(p[key]) : def;

        private static double[] GetPoint2(Dictionary<string, object> p, string key)
        {
            var v = new List<double>();
            if (p.ContainsKey(key) && p[key] is IEnumerable)
                foreach (object item in (IEnumerable)p[key]) v.Add(Convert.ToDouble(item, System.Globalization.CultureInfo.InvariantCulture));
            while (v.Count < 2) v.Add(0.0);
            return new[] { v[0], v[1] };
        }

        /// <summary>Points as [x, y, z] triples (a missing z becomes 0).</summary>
        private static List<double[]> GetPoints3(Dictionary<string, object> p, string key)
        {
            var pts = new List<double[]>();
            if (!p.ContainsKey(key) || !(p[key] is IEnumerable)) return pts;
            foreach (object item in (IEnumerable)p[key])
            {
                var c = new List<double>();
                foreach (object v in (IEnumerable)item) c.Add(Convert.ToDouble(v, System.Globalization.CultureInfo.InvariantCulture));
                if (c.Count >= 2)
                    pts.Add(new[] { c[0], c[1], c.Count >= 3 ? c[2] : 0.0 });
            }
            return pts;
        }

        /// <summary>corner_radii: one number for all corners, or a list with
        /// one radius per vertex (0 = sharp).</summary>
        private static double[] GetRadii(Dictionary<string, object> p, int count)
        {
            var r = new double[count];
            if (!p.ContainsKey("corner_radii") || p["corner_radii"] == null) return r;
            object v = p["corner_radii"];
            if (v is IEnumerable && !(v is string))
            {
                int i = 0;
                foreach (object o in (IEnumerable)v)
                    if (i < count) r[i++] = Convert.ToDouble(o, System.Globalization.CultureInfo.InvariantCulture);
            }
            else
            {
                double u = Convert.ToDouble(v, System.Globalization.CultureInfo.InvariantCulture);
                for (int i = 0; i < count; i++) r[i] = u;
            }
            return r;
        }

        private static List<double[]> RotatePoints(List<double[]> pts, double deg, double[] about)
        {
            if (Math.Abs(deg) < 1e-12) return pts;
            double rad = deg * Math.PI / 180.0, cos = Math.Cos(rad), sin = Math.Sin(rad);
            var outPts = new List<double[]>();
            foreach (var pt in pts)
            {
                double dx = pt[0] - about[0], dy = pt[1] - about[1];
                outPts.Add(new[] { about[0] + dx * cos - dy * sin, about[1] + dx * sin + dy * cos });
            }
            return outPts;
        }

        private static void RenameIfAsked(Feature feat, Dictionary<string, object> p)
        {
            string name = GetS(p, "name");
            if (feat != null && !string.IsNullOrEmpty(name))
            {
                try { feat.Name = name; } catch { }
            }
        }

        // ---------- extrude / cut cores (FeatureExtrusion2 arg layout as
        // proven by batch 1: Dchk1, Dchk2, Ddir1, Ddir2, Dang1, Dang2) ----

        private Feature ExtrudeCore(ModelDoc2 doc, int endCond, double depthMm,
                                    bool reverse, double draftDeg, bool merge)
        {
            var feat = doc.FeatureManager.FeatureExtrusion2(
                true, false, reverse,
                endCond, (int)swEndConditions_e.swEndCondBlind,
                Mm(depthMm), 0,
                draftDeg != 0, false,                 // Dchk1 (draft), Dchk2
                draftDeg < 0, false,                  // Ddir1 (outward), Ddir2
                Math.Abs(draftDeg) * Math.PI / 180.0, 0, // Dang1, Dang2
                false, false, false, false,
                merge, true, true,
                0, 0, false);
            if (feat == null)
                throw new Exception("Extrude failed - is the profile a single closed loop?");
            return (Feature)feat;
        }

        /// <summary>Cut the just-closed sketch (both directions tried, as in
        /// batch 1); on failure the orphan sketch is removed when asked.</summary>
        private Feature CutJustClosed(ModelDoc2 doc, int endCond, double depthMm, bool cleanupOrphan)
        {
            var sketchFeat = LastFeatureAny(doc);
            // Select OUR sketch explicitly before cutting: with several
            // sketches in the document, FeatureCut4 otherwise sometimes
            // consumes a different, older profile - observed live cutting
            // a whole strap rectangle instead of the just-drawn square.
            if (sketchFeat != null && sketchFeat.GetTypeName2() == "ProfileFeature")
            {
                try
                {
                    doc.ClearSelection2(true);
                    sketchFeat.Select2(false, 0);
                }
                catch { }
            }
            var feat = TryCutOpenSketch(doc, endCond, depthMm, false)
                       ?? TryCutOpenSketch(doc, endCond, depthMm, true);
            if (feat == null)
            {
                string diag = "";
                try { diag = SketchDiagnostics(sketchFeat); } catch { }
                if (cleanupOrphan && sketchFeat != null
                    && sketchFeat.GetTypeName2() == "ProfileFeature")
                {
                    try
                    {
                        doc.ClearSelection2(true);
                        sketchFeat.Select2(false, 0);
                        doc.Extension.DeleteSelection2(0);
                    }
                    catch { }
                }
                throw new Exception("Cut failed in both directions - does the profile overlap the solid?" + diag);
            }
            return feat;
        }

        /// <summary>Where the just-drawn profile actually sits in model
        /// space (mm), appended to cut-failure reports: the sketch name,
        /// its segment count and the model-space bounding box of its
        /// geometry - so a wrong-profile cut is visible at a glance.</summary>
        private string SketchDiagnostics(Feature sketchFeat)
        {
            if (sketchFeat == null) return "";
            var sketch = sketchFeat.GetSpecificFeature2() as Sketch;
            if (sketch == null) return "";
            var segs = (object[])sketch.GetSketchSegments();
            if (segs == null) segs = new object[0];
            var mu = (MathUtility)_sw.GetMathUtility();
            var inv = (MathTransform)((MathTransform)sketch.ModelToSketchTransform).Inverse();
            double mnx = 1e18, mny = 1e18, mnz = 1e18, mxx = -1e18, mxy = -1e18, mxz = -1e18;
            int pts = 0;
            foreach (object so in segs)
            {
                var line = so as SketchLine;
                var arc = so as SketchArc;
                SketchPoint[] cand = line != null
                    ? new[] { (SketchPoint)line.GetStartPoint2(), (SketchPoint)line.GetEndPoint2() }
                    : arc != null ? new[] { (SketchPoint)arc.GetCenterPoint2() } : new SketchPoint[0];
                foreach (var sp in cand)
                {
                    var m = TransformPoint(inv, mu, sp.X, sp.Y, 0);
                    mnx = Math.Min(mnx, m[0] * 1000); mxx = Math.Max(mxx, m[0] * 1000);
                    mny = Math.Min(mny, m[1] * 1000); mxy = Math.Max(mxy, m[1] * 1000);
                    mnz = Math.Min(mnz, m[2] * 1000); mxz = Math.Max(mxz, m[2] * 1000);
                    pts++;
                }
            }
            if (pts == 0)
                return string.Format(" [sketch '{0}': {1} segment(s), no measurable points]",
                    sketchFeat.Name, segs.Length);
            return string.Format(
                " [sketch '{0}': {1} segment(s); geometry bbox in model mm: x {2:0.#}..{3:0.#}, y {4:0.#}..{5:0.#}, z {6:0.#}..{7:0.#}]",
                sketchFeat.Name, segs.Length, mnx, mxx, mny, mxy, mnz, mxz);
        }

        // ---------- profile drawing in the OPEN sketch ----------
        // Draws a closed polygon (points in sketch coordinates, mm), with
        // optional per-corner fillet arcs (convex corners only). The caller
        // opens the sketch and closes it (ClearSelection2 BEFORE the close).

        private void DrawProfile(ModelDoc2 doc, List<double[]> ptsMm, double[] radii)
        {
            int n = ptsMm.Count;
            if (n < 3) throw new Exception("A profile needs at least 3 points.");
            var sk = doc.SketchManager;

            // polygon orientation (signed area)
            double area2 = 0;
            for (int i = 0; i < n; i++)
            {
                var a = ptsMm[i]; var b = ptsMm[(i + 1) % n];
                area2 += a[0] * b[1] - b[0] * a[1];
            }
            bool ccw = area2 > 0;

            // per-corner trim data
            var trimT = new double[n];
            var arcC = new double[n][];
            var arcP1 = new double[n][];
            var arcP2 = new double[n][];
            var arcDir = new int[n];
            for (int i = 0; i < n; i++)
            {
                double r = radii != null && i < radii.Length ? radii[i] : 0;
                if (r <= 0) continue;
                var prev = ptsMm[(i - 1 + n) % n];
                var v = ptsMm[i];
                var next = ptsMm[(i + 1) % n];
                double e1x = v[0] - prev[0], e1y = v[1] - prev[1];
                double e2x = next[0] - v[0], e2y = next[1] - v[1];
                double l1 = Math.Sqrt(e1x * e1x + e1y * e1y);
                double l2 = Math.Sqrt(e2x * e2x + e2y * e2y);
                if (l1 < 1e-9 || l2 < 1e-9) throw new Exception("Profile has a zero-length edge.");
                e1x /= l1; e1y /= l1; e2x /= l2; e2y /= l2;
                double turn = e1x * e2y - e1y * e2x;
                if ((turn > 0) != ccw)
                    throw new Exception("corner_radii: corner " + i + " is concave; " +
                        "this port rounds convex corners only.");
                double cosang = Math.Max(-1, Math.Min(1, e1x * e2x + e1y * e2y));
                double delta = Math.Acos(cosang); // direction change, 0..pi
                if (delta < 1e-6 || delta > Math.PI - 1e-6)
                    throw new Exception("corner_radii: corner " + i + " is (nearly) straight or folded back.");
                double t = r * Math.Tan(delta / 2);
                trimT[i] = t;
                double nx = turn > 0 ? -e1y : e1y;
                double ny = turn > 0 ? e1x : -e1x;
                var p1 = new[] { v[0] - e1x * t, v[1] - e1y * t };
                var p2 = new[] { v[0] + e2x * t, v[1] + e2y * t };
                var c = new[] { p1[0] + nx * r, p1[1] + ny * r };
                arcP1[i] = p1; arcP2[i] = p2; arcC[i] = c;
                double cross = (p1[0] - c[0]) * (p2[1] - c[1]) - (p1[1] - c[1]) * (p2[0] - c[0]);
                arcDir[i] = cross > 0 ? 1 : -1;
            }
            for (int i = 0; i < n; i++)
            {
                var a = ptsMm[i]; var b = ptsMm[(i + 1) % n];
                double len = Math.Sqrt((b[0] - a[0]) * (b[0] - a[0]) + (b[1] - a[1]) * (b[1] - a[1]));
                if (trimT[i] + trimT[(i + 1) % n] > len * 0.999)
                    throw new Exception("corner_radii too large for the edge after corner " + i + ".");
            }

            double[] start = arcP2[0] != null ? arcP2[0] : ptsMm[0];
            double[] cur = start;
            sk.AddToDB = true;
            try
            {
                for (int step = 1; step <= n; step++)
                {
                    int i = step % n;
                    double[] lineTo = arcP1[i] != null ? arcP1[i] : ptsMm[i];
                    if (Math.Abs(lineTo[0] - cur[0]) > 1e-9 || Math.Abs(lineTo[1] - cur[1]) > 1e-9)
                    {
                        if (sk.CreateLine(Mm(cur[0]), Mm(cur[1]), 0, Mm(lineTo[0]), Mm(lineTo[1]), 0) == null)
                            throw new Exception("SolidWorks could not draw a profile line.");
                        cur = lineTo;
                    }
                    if (arcP1[i] != null)
                    {
                        if (sk.CreateArc(Mm(arcC[i][0]), Mm(arcC[i][1]), 0,
                                         Mm(arcP1[i][0]), Mm(arcP1[i][1]), 0,
                                         Mm(arcP2[i][0]), Mm(arcP2[i][1]), 0, (short)arcDir[i]) == null)
                            throw new Exception("SolidWorks could not draw a corner arc.");
                        cur = arcP2[i];
                    }
                }
            }
            finally { sk.AddToDB = false; }
        }

        // ---------- documents ----------

        private Dictionary<string, object> ListDocuments()
        {
            var list = new List<object>();
            var active = (ModelDoc2)_sw.ActiveDoc;
            string activeTitle = active != null ? active.GetTitle() : "";
            var docs = (object[])_sw.GetDocuments();
            if (docs != null)
                foreach (object o in docs)
                {
                    var d = (ModelDoc2)o;
                    int t = d.GetType();
                    list.Add(new Dictionary<string, object>
                    {
                        { "title", d.GetTitle() },
                        { "path", d.GetPathName() ?? "" },
                        { "type", t == 1 ? "part" : t == 2 ? "assembly" : t == 3 ? "drawing" : "other" },
                        { "modified", d.GetSaveFlag() },
                        { "visible", d.Visible },
                        { "active", d.GetTitle() == activeTitle }
                    });
                }
            return Ok(list.Count + " open document(s)", list);
        }

        private Dictionary<string, object> ActivateDocument(Dictionary<string, object> p)
        {
            string title = GetS(p, "title");
            if (string.IsNullOrEmpty(title)) throw new Exception("Parameter 'title' is required.");
            string Strip(string s)
            {
                s = s.Trim();
                foreach (string ext in new[] { ".sldprt", ".sldasm", ".slddrw" })
                    if (s.EndsWith(ext, StringComparison.OrdinalIgnoreCase))
                        return s.Substring(0, s.Length - ext.Length);
                return s;
            }
            ModelDoc2 match = null;
            var docs = (object[])_sw.GetDocuments();
            if (docs != null)
            {
                foreach (object o in docs)
                {
                    var d = (ModelDoc2)o;
                    if (d.GetTitle() == title) { match = d; break; }
                }
                if (match == null)
                    foreach (object o in docs)
                    {
                        var d = (ModelDoc2)o;
                        if (string.Equals(Strip(d.GetTitle()), Strip(title), StringComparison.OrdinalIgnoreCase))
                        { match = d; break; }
                    }
            }
            if (match == null) throw new Exception("No open document titled '" + title + "'.");
            int errors = 0;
            var res = _sw.ActivateDoc2(match.GetTitle(), false, ref errors);
            if (res == null) throw new Exception("ActivateDoc2 failed, error code: " + errors);
            return Ok("Active document: " + match.GetTitle(), new Dictionary<string, object>
                { { "title", match.GetTitle() }, { "path", match.GetPathName() ?? "" } });
        }

        // ---------- sketch session ----------

        private class ChainEnt
        {
            public int Kind;            // 0 line, 1 arc, 2 spline
            public int I1, I2;          // point indices (line/arc)
            public List<int> Idx;       // point indices (spline)
            public double[] Center;     // arc centre (mm)
            public int Dir;             // arc direction (+1 CCW, -1 CW)
        }

        private static double Dist2D(double[] a, double[] b)
        {
            double dx = b[0] - a[0], dy = b[1] - a[1];
            return Math.Sqrt(dx * dx + dy * dy);
        }

        private static int AddChainPoint(List<double[]> pts, double[] pt, bool isLast, ref bool closed)
        {
            for (int i = 0; i < pts.Count; i++)
            {
                if (Dist2D(pts[i], pt) <= 1e-4)
                {
                    if (i == 0 && isLast) { closed = true; return 0; }
                    throw new Exception("The chain passes through the same point twice; a sketch outline may not cross itself.");
                }
            }
            pts.Add(pt);
            return pts.Count - 1;
        }

        private static double[] Circumcentre(double[] a, double[] b, double[] c)
        {
            double d = 2 * (a[0] * (b[1] - c[1]) + b[0] * (c[1] - a[1]) + c[0] * (a[1] - b[1]));
            if (Math.Abs(d) < 1e-12) throw new Exception("Arc points are collinear; no circle fits them.");
            double a2 = a[0] * a[0] + a[1] * a[1];
            double b2 = b[0] * b[0] + b[1] * b[1];
            double c2 = c[0] * c[0] + c[1] * c[1];
            return new[]
            {
                (a2 * (b[1] - c[1]) + b2 * (c[1] - a[1]) + c2 * (a[1] - b[1])) / d,
                (a2 * (c[0] - b[0]) + b2 * (a[0] - c[0]) + c2 * (b[0] - a[0])) / d
            };
        }

        private static double[] Pt2(object o)
        {
            var v = new List<double>();
            if (o is IEnumerable)
                foreach (object item in (IEnumerable)o) v.Add(Convert.ToDouble(item, System.Globalization.CultureInfo.InvariantCulture));
            if (v.Count < 2) throw new Exception("A point needs [x, y] in mm.");
            return new[] { v[0], v[1] };
        }

        /// <summary>Direction of travel at the END of the previous chain
        /// entity (unit vector), for "tangent": true segments.</summary>
        private static double[] IncomingDir(List<ChainEnt> ents, List<double[]> pts)
        {
            var e = ents[ents.Count - 1];
            if (e.Kind == 2) throw new Exception("A segment cannot be tangent to a spline; end the spline in a line or arc.");
            var end = pts[e.I2];
            if (e.Kind == 0)
            {
                var s = pts[e.I1];
                double dx = end[0] - s[0], dy = end[1] - s[1];
                double l = Math.Sqrt(dx * dx + dy * dy);
                return new[] { dx / l, dy / l };
            }
            double rx = end[0] - e.Center[0], ry = end[1] - e.Center[1];
            double rl = Math.Sqrt(rx * rx + ry * ry);
            rx /= rl; ry /= rl;
            return e.Dir > 0 ? new[] { -ry, rx } : new[] { ry, -rx };
        }

        private Dictionary<string, object> AddSketch(Dictionary<string, object> p)
        {
            string plane = PlaneName(GetS(p, "plane", "front"));
            var start = GetPoint2(p, "start");
            if (!p.ContainsKey("segments") || !(p["segments"] is IEnumerable))
                throw new Exception("Parameter 'segments' is required: a list of {line|arc|spline} objects.");
            var segObjs = new List<Dictionary<string, object>>();
            foreach (object o in (IEnumerable)p["segments"])
            {
                var d = o as Dictionary<string, object>;
                if (d == null) throw new Exception("Each segment must be an object like {\"line\": [x, y]}.");
                segObjs.Add(d);
            }
            if (segObjs.Count == 0) throw new Exception("A sketch needs at least one segment.");

            // --- build the chain geometry (hjbaard's free_sketch contract) ---
            var pts = new List<double[]> { start };
            var ents = new List<ChainEnt>();
            bool closed = false;
            int current = 0;
            for (int k = 0; k < segObjs.Count; k++)
            {
                var seg = segObjs[k];
                bool last = k == segObjs.Count - 1;
                string kind = seg.ContainsKey("line") ? "line"
                            : seg.ContainsKey("arc") ? "arc"
                            : seg.ContainsKey("spline") ? "spline" : null;
                if (kind == null)
                    throw new Exception("Segment " + k + " must be one of line, arc or spline.");
                bool tangent = GetBool(seg, "tangent", false);
                double[] here = pts[current];
                double[] incoming = null;
                if (tangent)
                {
                    if (k == 0) throw new Exception("The first segment cannot be tangent: nothing comes before it.");
                    incoming = IncomingDir(ents, pts);
                }

                if (kind == "spline")
                {
                    if (tangent) throw new Exception("Segment " + k + ": a spline cannot be tangent.");
                    if (!(seg["spline"] is IEnumerable))
                        throw new Exception("Segment " + k + ": a spline runs through [[x, y], ...].");
                    var idx = new List<int> { current };
                    var route = new List<double[]>();
                    foreach (object rp in (IEnumerable)seg["spline"]) route.Add(Pt2(rp));
                    if (route.Count == 0) throw new Exception("Segment " + k + ": empty spline.");
                    for (int i = 0; i < route.Count; i++)
                        idx.Add(AddChainPoint(pts, route[i], last && i == route.Count - 1, ref closed));
                    ents.Add(new ChainEnt { Kind = 2, Idx = idx });
                    current = idx[idx.Count - 1];
                    continue;
                }

                var end = Pt2(seg[kind]);
                if (Dist2D(here, end) <= 1e-4)
                    throw new Exception("Segment " + k + " has zero length.");
                if (kind == "line")
                {
                    if (tangent)
                    {
                        double ox = end[0] - here[0], oy = end[1] - here[1];
                        double offset = incoming[0] * oy - incoming[1] * ox; // cross(incoming, d)
                        double along = incoming[0] * ox + incoming[1] * oy;
                        if (Math.Abs(offset) > 1e-3 || along <= 0)
                            throw new Exception("Segment " + k + "'s line does not continue the previous segment tangentially.");
                        end = new[] { here[0] + along * incoming[0], here[1] + along * incoming[1] };
                    }
                    int idx = AddChainPoint(pts, end, last, ref closed);
                    ents.Add(new ChainEnt { Kind = 0, I1 = current, I2 = idx });
                    current = idx;
                }
                else // arc
                {
                    double[] centre; int dir;
                    if (tangent && seg.ContainsKey("center"))
                        throw new Exception("Segment " + k + ": an arc takes a center or tangent: true, not both.");
                    if (tangent)
                    {
                        double lx = -incoming[1], ly = incoming[0];
                        double dx = end[0] - here[0], dy = end[1] - here[1];
                        double across = 2 * (lx * dx + ly * dy);
                        if (Math.Abs(across) <= 1e-9 * Math.Max(1.0, Dist2D(here, end)))
                            throw new Exception("Segment " + k + ": a tangent arc to that point would be straight; use a line.");
                        double s = (dx * dx + dy * dy) / across;
                        centre = new[] { here[0] + s * lx, here[1] + s * ly };
                        dir = s > 0 ? 1 : -1;
                    }
                    else if (seg.ContainsKey("center"))
                    {
                        centre = Pt2(seg["center"]);
                        double radius = Dist2D(here, centre);
                        double reach = Dist2D(end, centre);
                        if (radius <= 1e-4 || Math.Abs(reach - radius) > 0.05)
                            throw new Exception("Segment " + k + ": start and end are not on one circle round the given center.");
                        double ux = (end[0] - centre[0]) / reach, uy = (end[1] - centre[1]) / reach;
                        end = new[] { centre[0] + radius * ux, centre[1] + radius * uy };
                        double turn = (here[0] - centre[0]) * (end[1] - centre[1])
                                    - (here[1] - centre[1]) * (end[0] - centre[0]);
                        if (Math.Abs(turn) <= 1e-9 * radius * radius)
                            throw new Exception("Segment " + k + ": a half circle either way; give a \"through\" point instead.");
                        dir = turn > 0 ? 1 : -1;
                    }
                    else if (seg.ContainsKey("through"))
                    {
                        var mid = Pt2(seg["through"]);
                        double turn = (mid[0] - here[0]) * (end[1] - mid[1])
                                    - (mid[1] - here[1]) * (end[0] - mid[0]);
                        if (Math.Abs(turn) <= 1e-9 * Math.Pow(Math.Max(1.0, Dist2D(here, end)), 2))
                            throw new Exception("Segment " + k + ": start, through and end lie in one line; an arc needs a point off it.");
                        centre = Circumcentre(here, mid, end);
                        dir = turn > 0 ? 1 : -1;
                    }
                    else throw new Exception("Segment " + k + ": an arc needs a \"through\" point, a \"center\" or \"tangent\": true.");
                    int idx = AddChainPoint(pts, end, last, ref closed);
                    ents.Add(new ChainEnt { Kind = 1, I1 = current, I2 = idx, Center = centre, Dir = dir });
                    current = idx;
                }
            }

            // --- draw it ---
            var doc = EnsurePart();
            return WithStill(doc, () =>
            {
                SelectDatumPlane(doc, plane);
                var sk = doc.SketchManager;
                sk.InsertSketch(true);
                sk.AddToDB = true;
                try
                {
                    foreach (var e in ents)
                    {
                        if (e.Kind == 0)
                        {
                            var a = pts[e.I1]; var b = pts[e.I2];
                            if (sk.CreateLine(Mm(a[0]), Mm(a[1]), 0, Mm(b[0]), Mm(b[1]), 0) == null)
                                throw new Exception("SolidWorks could not draw a line segment.");
                        }
                        else if (e.Kind == 1)
                        {
                            var a = pts[e.I1]; var b = pts[e.I2];
                            if (sk.CreateArc(Mm(e.Center[0]), Mm(e.Center[1]), 0,
                                             Mm(a[0]), Mm(a[1]), 0, Mm(b[0]), Mm(b[1]), 0, (short)e.Dir) == null)
                                throw new Exception("SolidWorks could not draw an arc segment.");
                        }
                        else
                        {
                            var coords = new List<double>();
                            foreach (int ix in e.Idx) { coords.Add(Mm(pts[ix][0])); coords.Add(Mm(pts[ix][1])); coords.Add(0.0); }
                            if (sk.CreateSpline2(coords.ToArray(), false) == null)
                                throw new Exception("SolidWorks could not draw a spline segment.");
                        }
                    }
                }
                finally { sk.AddToDB = false; }
                doc.ClearSelection2(true); // before closing, as everywhere
                sk.InsertSketch(true);
                var feat = LastFeatureAny(doc);
                RenameIfAsked(feat, p);
                var outPts = new List<object>();
                foreach (var pt in pts) outPts.Add(new List<double> { Math.Round(pt[0], 4), Math.Round(pt[1], 4) });
                return Ok("Sketch drawn on " + plane, new Dictionary<string, object>
                {
                    { "sketch", feat != null ? feat.Name : "" },
                    { "closed", closed },
                    { "points_mm", outPts },
                    { "fully_defined", false },
                    { "note", "Drawn at the exact coordinates (AddToDB); this port adds no dimensions/relations, so the sketch is under-defined." }
                });
            });
        }

        private Feature FindSketchFeature(ModelDoc2 doc, string name)
        {
            var feat = (Feature)doc.FirstFeature();
            while (feat != null)
            {
                if (feat.GetTypeName2() == "ProfileFeature" && feat.Name == name) return feat;
                var sub = (Feature)feat.GetFirstSubFeature();
                while (sub != null)
                {
                    if (sub.GetTypeName2() == "ProfileFeature" && sub.Name == name) return sub;
                    sub = (Feature)sub.GetNextSubFeature();
                }
                feat = (Feature)feat.GetNextFeature();
            }
            return null;
        }

        private static string SketchNameParam(Dictionary<string, object> p)
        {
            string name = GetS(p, "name");
            if (string.IsNullOrEmpty(name)) name = GetS(p, "sketch");
            if (string.IsNullOrEmpty(name)) throw new Exception("Parameter 'name' (the sketch name) is required.");
            return name;
        }

        private List<object> SketchDimensions(Feature feat)
        {
            var dims = new List<object>();
            try
            {
                var dd = (DisplayDimension)feat.GetFirstDisplayDimension();
                while (dd != null)
                {
                    try
                    {
                        var dim = (Dimension)dd.GetDimension2(0);
                        if (dim != null)
                            dims.Add(new Dictionary<string, object>
                            {
                                { "name", dim.FullName },
                                { "value", Math.Round(dim.SystemValue, 6) }
                            });
                    }
                    catch { }
                    dd = (DisplayDimension)feat.GetNextDisplayDimension(dd);
                }
            }
            catch { }
            return dims;
        }

        private static double[] TransformPoint(MathTransform xform, MathUtility mu, double x, double y, double z)
        {
            var mp = (MathPoint)mu.CreatePoint(new[] { x, y, z });
            mp = (MathPoint)mp.MultiplyTransform(xform);
            return (double[])mp.ArrayData;
        }

        private Dictionary<string, object> ReadSketch(Dictionary<string, object> p)
        {
            string name = SketchNameParam(p);
            var doc = RequireDoc();
            var feat = FindSketchFeature(doc, name);
            if (feat == null) throw new Exception("No sketch '" + name + "' in the active part.");
            var sketch = (Sketch)feat.GetSpecificFeature2();
            var mu = (MathUtility)_sw.GetMathUtility();
            var toModel = (MathTransform)((MathTransform)sketch.ModelToSketchTransform).Inverse();

            Func<SketchPoint, List<double>> pt = sp =>
            {
                var a = TransformPoint(toModel, mu, sp.X, sp.Y, sp.Z);
                return new List<double>
                    { Math.Round(a[0] * 1000, 4), Math.Round(a[1] * 1000, 4), Math.Round(a[2] * 1000, 4) };
            };

            var segs = new List<object>();
            var raw = (object[])sketch.GetSketchSegments();
            if (raw != null)
                foreach (object so in raw)
                {
                    var seg = (SketchSegment)so;
                    var entry = new Dictionary<string, object>
                        { { "construction", seg.ConstructionGeometry } };
                    if (seg is SketchLine)
                    {
                        var ln = (SketchLine)seg;
                        entry["type"] = "line";
                        entry["start_mm"] = pt((SketchPoint)ln.GetStartPoint2());
                        entry["end_mm"] = pt((SketchPoint)ln.GetEndPoint2());
                    }
                    else if (seg is SketchArc)
                    {
                        var ar = (SketchArc)seg;
                        bool circle = ar.IsCircle() != 0; // interop returns int here, not bool
                        entry["type"] = circle ? "circle" : "arc";
                        entry["centre_mm"] = pt((SketchPoint)ar.GetCenterPoint2());
                        entry["radius_mm"] = Math.Round(ar.GetRadius() * 1000, 4);
                        if (!circle)
                        {
                            entry["start_mm"] = pt((SketchPoint)ar.GetStartPoint2());
                            entry["end_mm"] = pt((SketchPoint)ar.GetEndPoint2());
                        }
                    }
                    else if (seg is SketchSpline)
                    {
                        var sp2 = (SketchSpline)seg;
                        entry["type"] = "spline";
                        var plist = new List<object>();
                        var praw = (object[])sp2.GetPoints2();
                        if (praw != null)
                            foreach (object po in praw) plist.Add(pt((SketchPoint)po));
                        entry["points_mm"] = plist;
                    }
                    else
                    {
                        entry["type"] = "other";
                        entry["length_mm"] = Math.Round(seg.GetLength() * 1000, 4);
                    }
                    segs.Add(entry);
                }
            int status = sketch.GetConstrainedStatus();
            return Ok("Sketch '" + name + "' read back in model coordinates", new Dictionary<string, object>
            {
                { "name", name },
                { "fully_defined", status == 3 },
                { "segments", segs },
                { "dimensions", SketchDimensions(feat) }
            });
        }

        private Dictionary<string, object> ExtrudeSketch(Dictionary<string, object> p)
        {
            string name = SketchNameParam(p);
            string upTo = GetS(p, "up_to");
            bool hasDepth = p.ContainsKey("depth") && p["depth"] != null;
            if (hasDepth && !string.IsNullOrEmpty(upTo))
                throw new Exception("Give depth or up_to, not both.");
            if (!hasDepth && string.IsNullOrEmpty(upTo))
                throw new Exception("extrude_sketch needs depth (mm) or up_to='next'.");
            if (!string.IsNullOrEmpty(upTo) && upTo != "next")
                throw new Exception("up_to supports 'next' in this port (not '@x,y,z').");
            double depth = Get(p, "depth", 0);
            if (hasDepth && depth <= 0) throw new Exception("depth must be > 0.");
            bool reverse = GetBool(p, "reverse", false);
            var doc = RequireDoc();
            return WithStill(doc, () =>
            {
                var feat0 = FindSketchFeature(doc, name);
                if (feat0 == null) throw new Exception("No sketch '" + name + "' in the active part.");
                doc.ClearSelection2(true);
                if (!feat0.Select2(false, 0)) throw new Exception("Could not select sketch '" + name + "'.");
                int cond = string.IsNullOrEmpty(upTo)
                    ? (int)swEndConditions_e.swEndCondBlind
                    : (int)swEndConditions_e.swEndCondUpToNext;
                var feat = ExtrudeCore(doc, cond, depth, reverse, 0, true);
                return FinishFeature(doc, feat, string.IsNullOrEmpty(upTo)
                    ? string.Format("Sketch '{0}' extruded {1} mm", name, depth)
                    : string.Format("Sketch '{0}' extruded up to the next face", name));
            });
        }

        private Dictionary<string, object> CutSketch(Dictionary<string, object> p)
        {
            string name = SketchNameParam(p);
            bool hasDepth = p.ContainsKey("depth") && p["depth"] != null;
            double depth = Get(p, "depth", 0);
            if (hasDepth && depth <= 0) throw new Exception("depth must be > 0.");
            bool reverse = GetBool(p, "reverse", false);
            var doc = RequireDoc();
            return WithStill(doc, () =>
            {
                var feat0 = FindSketchFeature(doc, name);
                if (feat0 == null) throw new Exception("No sketch '" + name + "' in the active part.");
                doc.ClearSelection2(true);
                if (!feat0.Select2(false, 0)) throw new Exception("Could not select sketch '" + name + "'.");
                int cond = hasDepth ? (int)swEndConditions_e.swEndCondBlind
                                    : (int)swEndConditions_e.swEndCondThroughAll;
                var feat = TryCutOpenSketch(doc, cond, depth, reverse)
                           ?? TryCutOpenSketch(doc, cond, depth, !reverse);
                if (feat == null)
                    throw new Exception("Cut failed in both directions - is '" + name + "' a closed profile that meets the part?");
                return FinishFeature(doc, feat, hasDepth
                    ? string.Format("Sketch '{0}' cut {1} mm deep", name, depth)
                    : string.Format("Sketch '{0}' cut through all", name));
            });
        }
        // ---------- profiles on a datum plane / the +Z face ----------

        private Dictionary<string, object> AddExtrudedProfile(Dictionary<string, object> p)
        {
            var pts = GetPoints(p, "points");
            if (pts.Count < 3) throw new Exception("Parameter 'points' needs at least 3 [x, y] pairs (mm).");
            double depth = Get(p, "depth", 10);
            if (depth <= 0) throw new Exception("depth must be > 0.");
            double rotate = Get(p, "rotate", 0);
            var about = p.ContainsKey("about") ? GetPoint2(p, "about") : new[] { 0.0, 0.0 };
            pts = RotatePoints(pts, rotate, about);
            double draft = Get(p, "draft", 0);
            bool merge = GetBool(p, "merge", true);
            var radii = GetRadii(p, pts.Count);
            var doc = EnsurePart();
            return WithStill(doc, () =>
            {
                SelectDatumPlane(doc, "Front Plane");
                var sk = doc.SketchManager;
                sk.InsertSketch(true);
                DrawProfile(doc, pts, radii);
                doc.ClearSelection2(true);
                sk.InsertSketch(true);
                var feat = ExtrudeCore(doc, (int)swEndConditions_e.swEndCondBlind, depth, false, draft, merge);
                RenameIfAsked(feat, p);
                return FinishFeature(doc, feat, string.Format("Profile extruded {0} mm", depth));
            });
        }

        private Dictionary<string, object> CutProfile(Dictionary<string, object> p)
        {
            var pts = GetPoints(p, "points");
            if (pts.Count < 3) throw new Exception("Parameter 'points' needs at least 3 [x, y] pairs (mm).");
            bool hasDepth = p.ContainsKey("depth") && p["depth"] != null;
            double depth = Get(p, "depth", 0);
            if (hasDepth && depth <= 0) throw new Exception("depth must be > 0.");
            double rotate = Get(p, "rotate", 0);
            var about = p.ContainsKey("about") ? GetPoint2(p, "about") : new[] { 0.0, 0.0 };
            pts = RotatePoints(pts, rotate, about);
            var radii = GetRadii(p, pts.Count);
            var doc = RequireDoc();
            return WithStill(doc, () =>
            {
                var body = SolidBody(doc);
                var face = PlanarFace(body, 0, 0, 1);
                if (face == null) throw new Exception("No planar +Z (top) face found.");
                doc.ClearSelection2(true);
                if (!((IEntity)face).Select4(false, null))
                    throw new Exception("Could not select the top face.");
                var sk = doc.SketchManager;
                sk.InsertSketch(true);
                DrawProfile(doc, pts, radii);
                doc.ClearSelection2(true);
                sk.InsertSketch(true);
                int cond = hasDepth ? (int)swEndConditions_e.swEndCondBlind
                                    : (int)swEndConditions_e.swEndCondThroughAll;
                var feat = CutJustClosed(doc, cond, depth, true);
                RenameIfAsked(feat, p);
                return FinishFeature(doc, feat, hasDepth
                    ? string.Format("Profile cut {0} mm deep from the +Z face", depth)
                    : "Profile cut through all from the +Z face");
            });
        }

        private Dictionary<string, object> AddExtrudedSpline(Dictionary<string, object> p)
        {
            var pts = GetPoints(p, "points");
            if (pts.Count < 3) throw new Exception("Parameter 'points' needs at least 3 [x, y] pairs (mm).");
            double depth = Get(p, "depth", 10);
            if (depth <= 0) throw new Exception("depth must be > 0.");
            var doc = EnsurePart();
            return WithStill(doc, () =>
            {
                SelectDatumPlane(doc, "Front Plane");
                var sk = doc.SketchManager;
                sk.InsertSketch(true);
                var coords = new List<double>();
                foreach (var pt in pts) { coords.Add(Mm(pt[0])); coords.Add(Mm(pt[1])); coords.Add(0.0); }
                coords.Add(Mm(pts[0][0])); coords.Add(Mm(pts[0][1])); coords.Add(0.0); // close the spline
                if (sk.CreateSpline2(coords.ToArray(), false) == null)
                    throw new Exception("Spline sketch failed: CreateSpline2 returned nothing.");
                doc.ClearSelection2(true);
                sk.InsertSketch(true);
                var feat = ExtrudeCore(doc, (int)swEndConditions_e.swEndCondBlind, depth, false, 0, true);
                RenameIfAsked(feat, p);
                return FinishFeature(doc, feat, string.Format("Closed spline profile extruded {0} mm", depth));
            });
        }

        // ---------- face selection by direction token + a point on it ----------

        private static void ParseFaceSelector(string token, out double[] normal, out string side)
        {
            string text = (token ?? "+z").Trim().ToLowerInvariant();
            string dir = text, sd = null;
            int colon = text.IndexOf(':');
            if (colon >= 0) { dir = text.Substring(0, colon); sd = text.Substring(colon + 1); }
            switch (dir)
            {
                case "+x": normal = new[] { 1.0, 0.0, 0.0 }; break;
                case "-x": normal = new[] { -1.0, 0.0, 0.0 }; break;
                case "+y": normal = new[] { 0.0, 1.0, 0.0 }; break;
                case "-y": normal = new[] { 0.0, -1.0, 0.0 }; break;
                case "-z": normal = new[] { 0.0, 0.0, -1.0 }; break;
                default: normal = new[] { 0.0, 0.0, 1.0 }; break;
            }
            if (sd != null && sd != "outer" && sd != "inner")
                throw new Exception("Unknown face side ':" + sd + "'. Use ':outer' or ':inner'.");
            side = sd;
        }

        /// <summary>The planar face facing (nx, ny, nz): the extreme one when
        /// a side (':outer'/':inner') is given, otherwise the one whose plane
        /// the point lies on — so a pocket floor or a step works too — picked
        /// closest to the point (hjbaard's _select_face_through).</summary>
        private Face2 FaceThroughPoint(Body2 body, double[] n, string side, double[] pointMm)
        {
            var facing = new List<Face2>();
            var positions = new List<double>();
            foreach (object fo in (object[])body.GetFaces())
            {
                var face = (Face2)fo;
                var surf = (Surface)face.GetSurface();
                if (surf == null || !surf.IsPlane()) continue;
                var nrm = (double[])face.Normal;
                if (nrm[0] * n[0] + nrm[1] * n[1] + nrm[2] * n[2] < 0.999) continue;
                var box = (double[])face.GetBox();
                double pos = ((box[0] + box[3]) / 2 * n[0]
                            + (box[1] + box[4]) / 2 * n[1]
                            + (box[2] + box[5]) / 2 * n[2]) * 1000;
                facing.Add(face);
                positions.Add(pos);
            }
            if (facing.Count == 0) return null;
            if (side == "outer" || side == "inner")
            {
                int best = 0;
                for (int i = 1; i < facing.Count; i++)
                    if (side == "outer" ? positions[i] > positions[best]
                                        : positions[i] < positions[best]) best = i;
                return facing[best];
            }
            double target = pointMm[0] * n[0] + pointMm[1] * n[1] + pointMm[2] * n[2];
            Face2 bestFace = null;
            double bestScore = double.MaxValue;
            for (int i = 0; i < facing.Count; i++)
            {
                if (Math.Abs(positions[i] - target) > 0.1) continue;
                var cp = (double[])facing[i].GetClosestPointOn(
                    Mm(pointMm[0]), Mm(pointMm[1]), Mm(pointMm[2]));
                double d = double.MaxValue;
                if (cp != null && cp.Length >= 3)
                {
                    double dx = cp[0] * 1000 - pointMm[0];
                    double dy = cp[1] * 1000 - pointMm[1];
                    double dz = cp[2] * 1000 - pointMm[2];
                    d = Math.Sqrt(dx * dx + dy * dy + dz * dz);
                }
                // A face whose box actually contains the point (in the two
                // axes across the normal) beats any same-plane neighbour:
                // several faces can share one plane (a strap top and a
                // pocket floor at the same height), and a closest-point tie
                // otherwise picks whichever the body happens to list first,
                // landing the sketch on the wrong face.
                var fb = (double[])facing[i].GetBox();
                bool contains = true;
                for (int a = 0; a < 3; a++)
                {
                    if (Math.Abs(n[a]) > 0.5) continue;
                    if (pointMm[a] < fb[a] * 1000 - 0.05 || pointMm[a] > fb[a + 3] * 1000 + 0.05)
                        contains = false;
                }
                double score = (contains ? 0 : 1e9) + d;
                if (score < bestScore) { bestScore = score; bestFace = facing[i]; }
            }
            return bestFace;
        }

        private Sketch OpenSketchOnFace(ModelDoc2 doc, Face2 face)
        {
            doc.ClearSelection2(true);
            if (!((IEntity)face).Select4(false, null))
                throw new Exception("Could not select the face to sketch on.");
            var sk = doc.SketchManager;
            sk.InsertSketch(true);
            return (Sketch)sk.ActiveSketch;
        }

        /// <summary>Model point (mm) -> the open sketch's (u, v) in metres,
        /// via ISketch.ModelToSketchTransform (hjbaard's mechanism). Throws
        /// when the point is not on the sketch plane.</summary>
        private double[] SketchUV(Sketch sketch, double xMm, double yMm, double zMm)
        {
            var mu = (MathUtility)_sw.GetMathUtility();
            var xform = (MathTransform)sketch.ModelToSketchTransform;
            var a = TransformPoint(xform, mu, Mm(xMm), Mm(yMm), Mm(zMm));
            double offMm = a[2] * 1000;
            if (Math.Abs(offMm) > 1.0)
                throw new Exception(string.Format(
                    "Point ({0}, {1}, {2}) mm is not on the face: it is {3:0.###} mm off it. Give a point on the face.",
                    xMm, yMm, zMm, offMm));
            return new[] { a[0], a[1] };
        }

        /// <summary>The sketch's +Z axis in model coordinates (unit vector).</summary>
        private double[] SketchNormalModel(Sketch sketch)
        {
            var mu = (MathUtility)_sw.GetMathUtility();
            var inv = (MathTransform)((MathTransform)sketch.ModelToSketchTransform).Inverse();
            var o = TransformPoint(inv, mu, 0, 0, 0);
            var q = TransformPoint(inv, mu, 0, 0, 1);
            return new[] { q[0] - o[0], q[1] - o[1], q[2] - o[2] };
        }

        private Face2 RequireFace(ModelDoc2 doc, string faceTok, double x, double y, double z)
        {
            double[] n; string side;
            ParseFaceSelector(faceTok, out n, out side);
            var face = FaceThroughPoint(SolidBody(doc), n, side, new[] { x, y, z });
            if (face == null)
                throw new Exception(string.Format(
                    "No planar {0} face through ({1}, {2}, {3}).", faceTok, x, y, z));
            return face;
        }

        // ---------- on-face tools ----------

        private Dictionary<string, object> AddHoleOnFace(Dictionary<string, object> p)
        {
            double d = Get(p, "diameter", 5);
            if (d <= 0) throw new Exception("diameter must be > 0.");
            string faceTok = GetS(p, "face", "+z");
            double x = Get(p, "x", 0), y = Get(p, "y", 0), z = Get(p, "z", 0);
            bool hasDepth = p.ContainsKey("depth") && p["depth"] != null;
            double depth = Get(p, "depth", 0);
            if (hasDepth && depth <= 0) throw new Exception("depth must be > 0.");
            var doc = RequireDoc();
            return WithStill(doc, () =>
            {
                var face = RequireFace(doc, faceTok, x, y, z);
                var sketch = OpenSketchOnFace(doc, face);
                var uv = SketchUV(sketch, x, y, z);
                var sk = doc.SketchManager;
                sk.AddToDB = true;
                object circleSeg;
                try { circleSeg = sk.CreateCircleByRadius(uv[0], uv[1], 0, Mm(d) / 2); }
                finally { sk.AddToDB = false; }
                if (circleSeg == null)
                    throw new Exception("SolidWorks could not draw the hole circle in the face sketch.");
                doc.ClearSelection2(true);
                sk.InsertSketch(true);
                int cond = hasDepth ? (int)swEndConditions_e.swEndCondBlind
                                    : (int)swEndConditions_e.swEndCondThroughAll;
                var feat = CutJustClosed(doc, cond, depth, true);
                RenameIfAsked(feat, p);
                return FinishFeature(doc, feat, string.Format(
                    "Hole d={0} mm on face {1} at ({2}, {3}, {4}){5}", d, faceTok, x, y, z,
                    hasDepth ? ", depth " + depth + " mm" : ", through all"));
            });
        }

        private Dictionary<string, object> AddBossOnFace(Dictionary<string, object> p)
        {
            double d = Get(p, "diameter", 10), h = Get(p, "height", 5);
            if (d <= 0 || h <= 0) throw new Exception("diameter and height must be > 0.");
            string faceTok = GetS(p, "face", "+z");
            double x = Get(p, "x", 0), y = Get(p, "y", 0), z = Get(p, "z", 0);
            var doc = RequireDoc();
            return WithStill(doc, () =>
            {
                var face = RequireFace(doc, faceTok, x, y, z);
                var faceN = (double[])face.Normal;
                var sketch = OpenSketchOnFace(doc, face);
                var uv = SketchUV(sketch, x, y, z);
                var skN = SketchNormalModel(sketch);
                var sk = doc.SketchManager;
                sk.CreateCircleByRadius(uv[0], uv[1], 0, Mm(d) / 2);
                doc.ClearSelection2(true);
                sk.InsertSketch(true);
                bool reverse = skN[0] * faceN[0] + skN[1] * faceN[1] + skN[2] * faceN[2] < 0;
                var feat = ExtrudeCore(doc, (int)swEndConditions_e.swEndCondBlind, h, reverse, 0, true);
                RenameIfAsked(feat, p);
                var res = FinishFeature(doc, feat, string.Format(
                    "Boss d={0} mm, height {1} mm on face {2}", d, h, faceTok));
                if (res["data"] is Dictionary<string, object> data)
                    data["expected_volume_mm3"] = Math.Round(Math.PI * d * d / 4 * h, 3);
                return res;
            });
        }

        /// <summary>Sketch the polygon of an on-face profile tool: points are
        /// 3D model points on the face, mapped into the face sketch.</summary>
        private void SketchProfileOnFace(ModelDoc2 doc, Dictionary<string, object> p,
                                         out Face2 face, out Sketch sketch)
        {
            var pts3 = GetPoints3(p, "points");
            if (pts3.Count < 3)
                throw new Exception("Parameter 'points' needs at least 3 [x, y, z] points (mm) lying on the face.");
            face = RequireFace(doc, GetS(p, "face", "+z"), pts3[0][0], pts3[0][1], pts3[0][2]);
            sketch = OpenSketchOnFace(doc, face);
            var uvPts = new List<double[]>();
            foreach (var pt in pts3)
            {
                var uv = SketchUV(sketch, pt[0], pt[1], pt[2]);
                uvPts.Add(new[] { uv[0] * 1000, uv[1] * 1000 });
            }
            DrawProfile(doc, uvPts, GetRadii(p, uvPts.Count));
            doc.ClearSelection2(true);
            doc.SketchManager.InsertSketch(true);
        }

        private Dictionary<string, object> AddExtrudedProfileOnFace(Dictionary<string, object> p)
        {
            double depth = Get(p, "depth", 10);
            if (depth <= 0) throw new Exception("depth must be > 0.");
            var doc = RequireDoc();
            return WithStill(doc, () =>
            {
                Face2 face; Sketch sketch;
                SketchProfileOnFace(doc, p, out face, out sketch);
                var faceN = (double[])face.Normal;
                var skN = SketchNormalModel(sketch);
                bool reverse = skN[0] * faceN[0] + skN[1] * faceN[1] + skN[2] * faceN[2] < 0;
                var feat = ExtrudeCore(doc, (int)swEndConditions_e.swEndCondBlind, depth, reverse, 0, true);
                RenameIfAsked(feat, p);
                return FinishFeature(doc, feat, string.Format("Profile extruded {0} mm out of the face", depth));
            });
        }

        private Dictionary<string, object> CutProfileOnFace(Dictionary<string, object> p)
        {
            bool hasDepth = p.ContainsKey("depth") && p["depth"] != null;
            double depth = Get(p, "depth", 0);
            if (hasDepth && depth <= 0) throw new Exception("depth must be > 0.");
            var doc = RequireDoc();
            return WithStill(doc, () =>
            {
                Face2 face; Sketch sketch;
                SketchProfileOnFace(doc, p, out face, out sketch);
                int cond = hasDepth ? (int)swEndConditions_e.swEndCondBlind
                                    : (int)swEndConditions_e.swEndCondThroughAll;
                var feat = CutJustClosed(doc, cond, depth, true);
                RenameIfAsked(feat, p);
                return FinishFeature(doc, feat, hasDepth
                    ? string.Format("Profile cut {0} mm deep into the face", depth)
                    : "Profile cut through all from the face");
            });
        }

        private Dictionary<string, object> CutOffsetPocket(Dictionary<string, object> p)
        {
            string faceTok = GetS(p, "face", "+z");
            double x = Get(p, "x", 0), y = Get(p, "y", 0), z = Get(p, "z", 0);
            double rim = Get(p, "rim", 2);
            if (rim <= 0) throw new Exception("rim must be > 0.");
            bool hasDepth = p.ContainsKey("depth") && p["depth"] != null;
            double depth = Get(p, "depth", 0);
            if (hasDepth && depth <= 0) throw new Exception("depth must be > 0.");
            var doc = RequireDoc();
            return WithStill(doc, () =>
            {
                var face = RequireFace(doc, faceTok, x, y, z);
                OpenSketchOnFace(doc, face);
                Loop2 outer = null;
                var loops = (object[])face.GetLoops();
                if (loops != null)
                    foreach (object lo in loops)
                    {
                        var lp = (Loop2)lo;
                        if (lp.IsOuter()) { outer = lp; break; }
                    }
                if (outer == null) throw new Exception("The face has no outer loop.");
                doc.ClearSelection2(true);
                var edges = (object[])outer.GetEdges();
                if (edges != null)
                    foreach (object eo in edges) ((IEntity)eo).Select4(true, null);
                // a negative offset runs inwards from a face's outer loop (hjbaard, verified upstream)
                if (!doc.SketchOffsetEntities2(-Mm(rim), false, true))
                    throw new Exception("SolidWorks could not offset the face outline by " + rim +
                        " mm - is the rim wider than half the face?");
                doc.ClearSelection2(true);
                doc.SketchManager.InsertSketch(true);
                var sketchFeat = LastFeatureAny(doc);
                doc.ClearSelection2(true);
                if (sketchFeat != null) sketchFeat.Select2(false, 0);
                int cond = hasDepth ? (int)swEndConditions_e.swEndCondBlind
                                    : (int)swEndConditions_e.swEndCondThroughAll;
                var feat = TryCutOpenSketch(doc, cond, depth, false)
                           ?? TryCutOpenSketch(doc, cond, depth, true);
                if (feat == null) throw new Exception("Pocket cut failed in both directions.");
                RenameIfAsked(feat, p);
                return FinishFeature(doc, feat, string.Format(
                    "Offset pocket in face {0}: rim {1} mm{2}", faceTok, rim,
                    hasDepth ? ", depth " + depth + " mm" : ", through all"));
            });
        }

        // ---------- slots ----------

        /// <summary>Draw a straight slot in the OPEN sketch between end-arc
        /// centres c1/c2 (sketch coordinates, mm). CreateSketchSlot takes a
        /// third point on one straight side; ours is the midpoint offset by
        /// half the width (hjbaard's construction).</summary>
        private void DrawSlot(ModelDoc2 doc, double[] c1Mm, double[] c2Mm, double widthMm)
        {
            double dx = c2Mm[0] - c1Mm[0], dy = c2Mm[1] - c1Mm[1];
            double len = Math.Sqrt(dx * dx + dy * dy);
            if (len < 1e-9) throw new Exception("The slot's two ends coincide; give two different points.");
            double px = -dy / len, py = dx / len;
            double ex = (c1Mm[0] + c2Mm[0]) / 2 + widthMm / 2 * px;
            double ey = (c1Mm[1] + c2Mm[1]) / 2 + widthMm / 2 * py;
            var seg = doc.SketchManager.CreateSketchSlot(
                0, 0, Mm(widthMm),              // creation: by centreline; length: centre-to-centre
                Mm(c1Mm[0]), Mm(c1Mm[1]), 0,
                Mm(c2Mm[0]), Mm(c2Mm[1]), 0,
                Mm(ex), Mm(ey), 0,
                1, false);
            if (seg == null) throw new Exception("Slot sketch failed: CreateSketchSlot returned nothing.");
        }

        private Dictionary<string, object> AddExtrudedSlot(Dictionary<string, object> p)
        {
            var c1 = GetPoint2(p, "start");
            var c2 = GetPoint2(p, "end");
            double width = Get(p, "width", 10), depth = Get(p, "depth", 5);
            if (width <= 0 || depth <= 0) throw new Exception("width and depth must be > 0.");
            var doc = EnsurePart();
            return WithStill(doc, () =>
            {
                SelectDatumPlane(doc, "Front Plane");
                var sk = doc.SketchManager;
                sk.InsertSketch(true);
                DrawSlot(doc, c1, c2, width);
                doc.ClearSelection2(true);
                sk.InsertSketch(true);
                var feat = ExtrudeCore(doc, (int)swEndConditions_e.swEndCondBlind, depth, false, 0, true);
                RenameIfAsked(feat, p);
                double len = Dist2D(c1, c2);
                var res = FinishFeature(doc, feat, string.Format(
                    "Slot extruded: width {0} mm, centres {1} mm apart, depth {2} mm",
                    width, Math.Round(len, 3), depth));
                if (res["data"] is Dictionary<string, object> data)
                    data["expected_volume_mm3"] = Math.Round((width * len + Math.PI * width * width / 4) * depth, 3);
                return res;
            });
        }

        private Dictionary<string, object> CutSlot(Dictionary<string, object> p)
        {
            double length = Get(p, "length", 20), width = Get(p, "width", 6);
            double x = Get(p, "x", 0), y = Get(p, "y", 0), angle = Get(p, "angle", 0);
            if (length <= 0 || width <= 0) throw new Exception("length and width must be > 0.");
            bool hasDepth = p.ContainsKey("depth") && p["depth"] != null;
            double depth = Get(p, "depth", 0);
            if (hasDepth && depth <= 0) throw new Exception("depth must be > 0.");
            double rad = angle * Math.PI / 180.0;
            double ax = Math.Cos(rad), ay = Math.Sin(rad), half = length / 2;
            var c1 = new[] { x - half * ax, y - half * ay };
            var c2 = new[] { x + half * ax, y + half * ay };
            var doc = RequireDoc();
            return WithStill(doc, () =>
            {
                var body = SolidBody(doc);
                var face = PlanarFace(body, 0, 0, 1);
                if (face == null) throw new Exception("No planar +Z (top) face found.");
                doc.ClearSelection2(true);
                if (!((IEntity)face).Select4(false, null))
                    throw new Exception("Could not select the top face.");
                var sk = doc.SketchManager;
                sk.InsertSketch(true);
                DrawSlot(doc, c1, c2, width);
                doc.ClearSelection2(true);
                sk.InsertSketch(true);
                int cond = hasDepth ? (int)swEndConditions_e.swEndCondBlind
                                    : (int)swEndConditions_e.swEndCondThroughAll;
                var feat = CutJustClosed(doc, cond, depth, true);
                RenameIfAsked(feat, p);
                return FinishFeature(doc, feat, string.Format(
                    "Slot cut: length {0} mm, width {1} mm at ({2}, {3}), angle {4} deg{5}",
                    length, width, x, y, angle,
                    hasDepth ? ", depth " + depth + " mm" : ", through all"));
            });
        }
    }
}
