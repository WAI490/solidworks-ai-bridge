using System;
using System.Collections;
using System.Collections.Generic;
using SolidWorks.Interop.sldworks;
using SolidWorks.Interop.swconst;

namespace SolidWorksAIAddin
{
    /// <summary>
    /// Batch-1 port of hjbaard/solidworks-mcp tools (MIT — see NOTICE.md).
    /// The operations mirror hjbaard's semantics (rule-based edge/face
    /// selection, holes sketched on the +Z face, measured results) and are
    /// re-implemented here in C# using the same SolidWorks API calls their
    /// Python COM code uses (FeatureCut4, FeatureFillet3, FeatureRevolve2,
    /// InsertFeatureShell, InsertMirrorFeature2, FeatureLinearPattern,
    /// FeatureCircularPattern, InsertRefPlane, SetMaterialPropertyName2).
    /// No Python code was copied; the API call shapes were read from their
    /// session.py and re-derived for the add-in's C# dispatcher.
    ///
    /// Frame convention (ours): parts are built on the Front Plane, centred
    /// on the origin in X/Y, extruded towards +Z. So the "top face" is the
    /// outermost planar face with normal +Z, and a hole's (x, y) are global
    /// X/Y coordinates on that face.
    /// </summary>
    public partial class Commands
    {
        /// <summary>Dispatcher for the ported actions; null when the action is
        /// not one of them (the caller then reports "unknown action").</summary>
        public object ExecutePorted(string action, Dictionary<string, object> p)
        {
            switch (action)
            {
                // hjbaard-name aliases for actions that already existed
                case "get_status":    return GetInfo();
                case "add_box":       return CreateBox(p);
                case "add_cylinder":  return CreateCylinder(p);
                case "save_part":     return SaveAs(p);
                case "save_assembly": return SaveAs(p);
                case "open_part":     return Open(p);
                case "open_assembly": return Open(p);
                case "close_part":    return CloseActive();
                case "export":        return SaveAs(p);
                case "screenshot":    return SaveScreenshot(p);
                // batch 1: builders
                case "add_disc":      return AddDisc(p);
                case "add_cone":      return AddCone(p);
                case "add_extruded_profile_on_plane": return AddExtrudedProfileOnPlane(p);
                case "cut_profile_through_plane":     return CutProfileThroughPlane(p);
                case "add_revolved_profile":          return AddRevolvedProfile(p);
                // batch 1: holes and edge/surface features
                case "add_hole":             return AddHole(p);
                case "add_counterbore_hole": return AddCounterboreHole(p);
                case "add_fillet":           return AddFillet(p);
                case "add_chamfer":          return AddChamfer(p);
                case "add_shell":            return AddShell(p);
                case "add_mirror":           return AddMirror(p);
                case "add_linear_pattern":   return AddLinearPattern(p);
                case "add_circular_pattern": return AddCircularPattern(p);
                case "add_plane":            return AddPlane(p);
                // batch 1: material / appearance
                case "set_material":   return SetMaterial(p);
                case "set_appearance": return SetAppearance(p);
                // batch 1: queries
                case "list_faces":       return ListFaces();
                case "list_edges":       return ListEdges();
                case "list_bodies":      return ListBodies();
                case "get_bounding_box": return GetBoundingBox();
                case "measure_distance": return MeasureDistance(p);
                // batch 1: feature management
                case "delete_feature":      return DeleteFeature(p);
                case "suppress_feature":    return SetFeatureSuppression(p, true);
                case "unsuppress_feature":  return SetFeatureSuppression(p, false);
                default: return ExecutePorted2(action, p); // batch 2A (CommandsFeatures2.cs)
            }
        }

        // ---------- shared helpers ----------

        private ModelDoc2 RequireDoc()
        {
            var doc = (ModelDoc2)_sw.ActiveDoc;
            if (doc == null) throw new Exception("No document open. Create or open a part first.");
            return doc;
        }

        private Body2 SolidBody(ModelDoc2 doc)
        {
            var part = doc as PartDoc;
            if (part == null) throw new Exception("Active document is not a part.");
            var bodies = (object[])part.GetBodies2((int)swBodyType_e.swSolidBody, true);
            if (bodies == null || bodies.Length == 0)
                throw new Exception("No solid body in the active part yet - build something first.");
            return (Body2)bodies[0];
        }

        private static List<double[]> GetPoints(Dictionary<string, object> p, string key)
        {
            var pts = new List<double[]>();
            if (!p.ContainsKey(key) || !(p[key] is IEnumerable)) return pts;
            foreach (object item in (IEnumerable)p[key])
            {
                var xy = new List<double>();
                foreach (object v in (IEnumerable)item) xy.Add(Convert.ToDouble(v, System.Globalization.CultureInfo.InvariantCulture));
                if (xy.Count >= 2) pts.Add(new[] { xy[0], xy[1] });
            }
            return pts;
        }

        private static double[] GetVec3(Dictionary<string, object> p, string key)
        {
            var v = new List<double>();
            if (p.ContainsKey(key) && p[key] is IEnumerable)
                foreach (object item in (IEnumerable)p[key]) v.Add(Convert.ToDouble(item, System.Globalization.CultureInfo.InvariantCulture));
            while (v.Count < 3) v.Add(0.0);
            return v.ToArray();
        }

        private static List<string> GetStringList(Dictionary<string, object> p, string key)
        {
            var list = new List<string>();
            if (p.ContainsKey(key) && p[key] is IEnumerable)
                foreach (object item in (IEnumerable)p[key]) list.Add(Convert.ToString(item));
            return list;
        }

        private static string PlaneName(string plane)
        {
            switch ((plane ?? "front").Trim().ToLowerInvariant())
            {
                case "top": return "Top Plane";
                case "right": return "Right Plane";
                default: return "Front Plane";
            }
        }

        private Dictionary<string, object> FinishFeature(ModelDoc2 doc, Feature feat, string msg)
        {
            doc.ForceRebuild3(false);
            var data = new Dictionary<string, object>();
            if (feat != null) data["feature"] = feat.Name;
            data["measured"] = MassInfo(doc);
            return Ok(msg, data);
        }

        /// <summary>Outermost planar face whose normal matches (nx, ny, nz).</summary>
        private static Face2 PlanarFace(Body2 body, double nx, double ny, double nz)
        {
            Face2 best = null;
            double bestScore = double.MinValue;
            foreach (object fo in (object[])body.GetFaces())
            {
                var face = (Face2)fo;
                var surf = (Surface)face.GetSurface();
                if (surf == null || !surf.IsPlane()) continue;
                // Facing test via IFace2.Normal (hjbaard's proven source).
                // PlaneParams turned out NOT to start with the normal in
                // this interop - reading it as [normal, root] made every
                // face fail the dot test ("No planar +Z face found").
                var nrm = (double[])face.Normal;
                double dot = nrm[0] * nx + nrm[1] * ny + nrm[2] * nz;
                if (dot < 0.999) continue;
                var box = (double[])face.GetBox();
                double score = (box[0] + box[3]) / 2 * nx
                             + (box[1] + box[4]) / 2 * ny
                             + (box[2] + box[5]) / 2 * nz;
                if (score > bestScore) { bestScore = score; best = face; }
            }
            return best;
        }

        private static bool SelectWithMark(ModelDoc2 doc, object entity, bool append, int mark)
        {
            SelectData sd = null;
            if (mark != 0)
            {
                sd = (SelectData)((SelectionMgr)doc.SelectionManager).CreateSelectData();
                sd.Mark = mark;
            }
            return ((IEntity)entity).Select4(append, sd);
        }

        private Feature FindFeature(ModelDoc2 doc, string name)
        {
            var feat = (Feature)doc.FirstFeature();
            while (feat != null)
            {
                if (feat.Name == name) return feat;
                feat = (Feature)feat.GetNextFeature();
            }
            return null;
        }

        private Feature LastFeatureAny(ModelDoc2 doc)
        {
            Feature last = null;
            var feat = (Feature)doc.FirstFeature();
            while (feat != null) { last = feat; feat = (Feature)feat.GetNextFeature(); }
            return last;
        }

        /// <summary>Name of the most recent patternable feature (hjbaard's
        /// default seed for patterns): skips folders, planes and sketches.</summary>
        private string LastFeatureName(ModelDoc2 doc)
        {
            string last = null;
            var feat = (Feature)doc.FirstFeature();
            while (feat != null)
            {
                string t = feat.GetTypeName2() ?? "";
                if (!t.EndsWith("Folder") && t != "RefPlane" && t != "RefAxis"
                    && t != "OriginProfileFeature" && t != "ProfileFeature")
                    last = feat.Name;
                feat = (Feature)feat.GetNextFeature();
            }
            return last;
        }

        private void SketchPolygon(ModelDoc2 doc, List<double[]> ptsMm)
        {
            var sk = doc.SketchManager;
            sk.InsertSketch(true);
            for (int i = 0; i < ptsMm.Count; i++)
            {
                var a = ptsMm[i];
                var b = ptsMm[(i + 1) % ptsMm.Count];
                sk.CreateLine(Mm(a[0]), Mm(a[1]), 0, Mm(b[0]), Mm(b[1]), 0);
            }
            doc.ClearSelection2(true); // clear BEFORE closing: clearing after the
            sk.InsertSketch(true);     // close drops the sketch as the feature's profile
        }

        private void SelectDatumPlane(ModelDoc2 doc, string planeName)
        {
            doc.ClearSelection2(true);
            if (!doc.Extension.SelectByID2(planeName, "PLANE", 0, 0, 0, false, 0, null, 0))
                throw new Exception("Datum plane not found: " + planeName);
        }

        private Feature ExtrudeOpenSketch(ModelDoc2 doc, double depthMm, bool reverse)
        {
            var feat = doc.FeatureManager.FeatureExtrusion2(
                true, false, reverse,
                (int)swEndConditions_e.swEndCondBlind, (int)swEndConditions_e.swEndCondBlind,
                Mm(depthMm), 0, false, false, false, false, 0, 0,
                false, false, false, false, true, true, true, 0, 0, false);
            if (feat == null)
                throw new Exception("Extrude failed - is the profile a single closed loop?");
            return (Feature)feat;
        }

        /// <summary>FeatureCut4 on the just-closed sketch; null when refused
        /// (callers retry with the opposite direction before giving up).</summary>
        private Feature TryCutOpenSketch(ModelDoc2 doc, int endCond, double depthMm, bool reverse)
        {
            var feat = doc.FeatureManager.FeatureCut4(
                true, false, reverse,                 // Sd, Flip, Dir
                endCond, (int)swEndConditions_e.swEndCondBlind, // T1, T2
                Mm(depthMm), 0,                       // D1, D2
                false, false,                         // Dchk1, Dchk2
                false, false,                         // Ddir1, Ddir2
                0, 0,                                 // Dang1, Dang2
                false, false,                         // OffsetReverse1/2
                false, false,                         // TranslateSurface1/2
                false,                                // NormalCut
                true,                                 // UseFeatScope
                true,                                 // UseAutoSelect
                false, false, false,                  // assembly-scope flags
                0,                                    // T0 = swStartSketchPlane
                0, false, false);                     // StartOffset, FlipStartOffset, OptimizeGeometry
            return (Feature)feat; // may be null - the caller decides
        }

        // ---------- builders ----------

        private Dictionary<string, object> AddDisc(Dictionary<string, object> p)
        {
            var q = new Dictionary<string, object>
            {
                { "radius", Get(p, "radius", 25) },
                { "height", Get(p, "thickness", Get(p, "height", 2)) }
            };
            return CreateCylinder(q);
        }

        private Dictionary<string, object> AddCone(Dictionary<string, object> p)
        {
            double rb = Get(p, "bottom_radius", Get(p, "bottom_diameter", 40) / 2);
            double rt = Get(p, "top_radius", Get(p, "top_diameter", 0) / 2);
            double h = Get(p, "height", 30);
            var doc = EnsurePart();
            return WithStill(doc, () =>
            {
                var pts = new List<double[]>
                {
                    new[] { 0.0, 0.0 }, new[] { rb, 0.0 }, new[] { rt, h }, new[] { 0.0, h }
                };
                if (rt < 0.001) pts.RemoveAt(2); // full cone: triangle
                var feat = RevolvePolygon(doc, pts, 360, true);
                doc.ForceRebuild3(false);
                var res = Ok(string.Format("Cone created: bottom r={0}, top r={1}, h={2} mm", rb, rt, h),
                    new Dictionary<string, object> { { "feature", feat.Name } });
                if (res["data"] is Dictionary<string, object> data)
                {
                    data["measured"] = MassInfo(doc);
                    data["expected_volume_mm3"] =
                        Math.Round(Math.PI * h * (rb * rb + rb * rt + rt * rt) / 3.0, 3);
                }
                return res;
            });
        }

        /// <summary>Revolve a closed polygon profile (drawn on the Front Plane)
        /// around a sketch centreline: the Y axis when axisY (profile points are
        /// [radial distance, height]), otherwise the X axis (points are
        /// [height, radial distance]).</summary>
        private Feature RevolvePolygon(ModelDoc2 doc, List<double[]> ptsMm, double angleDeg, bool axisY)
        {
            SelectDatumPlane(doc, "Front Plane");
            var sk = doc.SketchManager;
            sk.InsertSketch(true);
            for (int i = 0; i < ptsMm.Count; i++)
            {
                var a = ptsMm[i];
                var b = ptsMm[(i + 1) % ptsMm.Count];
                sk.CreateLine(Mm(a[0]), Mm(a[1]), 0, Mm(b[0]), Mm(b[1]), 0);
            }
            double maxC = 0;
            foreach (var pt in ptsMm) maxC = Math.Max(maxC, axisY ? pt[1] : pt[0]);
            if (axisY) sk.CreateCenterLine(0, Mm(-5), 0, 0, Mm(maxC + 5), 0);
            else sk.CreateCenterLine(Mm(-5), 0, 0, Mm(maxC + 5), 0, 0);
            doc.ClearSelection2(true); // before closing, as in SketchPolygon
            sk.InsertSketch(true);
            var feat = doc.FeatureManager.FeatureRevolve2(
                true, true, false, false,             // SingleDir, IsSolid, IsThin, IsCut
                false, false,                         // ReverseDir, BothDirectionUpToSameEntity
                (int)swEndConditions_e.swEndCondBlind, (int)swEndConditions_e.swEndCondBlind,
                angleDeg * Math.PI / 180.0, 0,        // Dir1Angle, Dir2Angle
                false, false, 0, 0,                   // OffsetReverse1/2, OffsetDistance1/2
                0, 0, 0,                              // ThinType, ThinThickness1/2
                true, true, true);                    // Merge, UseFeatScope, UseAutoSelect
            if (feat == null)
                throw new Exception("Revolve failed - the profile must be closed, on one side of the axis, and not cross it.");
            return (Feature)feat;
        }

        private Dictionary<string, object> AddRevolvedProfile(Dictionary<string, object> p)
        {
            var pts = GetPoints(p, "points");
            if (pts.Count < 3) throw new Exception("Parameter 'points' needs at least 3 [x, y] pairs (mm).");
            double angle = Get(p, "angle", 360);
            bool axisY = GetS(p, "axis", "y").Trim().ToLowerInvariant() != "x";
            var doc = EnsurePart();
            return WithStill(doc, () =>
            {
                var feat = RevolvePolygon(doc, pts, angle, axisY);
                return FinishFeature(doc, feat,
                    string.Format("Revolved profile created ({0} deg)", angle));
            });
        }

        private Dictionary<string, object> AddExtrudedProfileOnPlane(Dictionary<string, object> p)
        {
            var pts = GetPoints(p, "points");
            if (pts.Count < 3) throw new Exception("Parameter 'points' needs at least 3 [x, y] pairs (mm).");
            double depth = Get(p, "depth", 10);
            bool reverse = p.ContainsKey("reverse") && Convert.ToBoolean(p["reverse"]);
            string plane = PlaneName(GetS(p, "plane", "front"));
            var doc = EnsurePart();
            return WithStill(doc, () =>
            {
                SelectDatumPlane(doc, plane);
                SketchPolygon(doc, pts);
                var feat = ExtrudeOpenSketch(doc, depth, reverse);
                return FinishFeature(doc, feat,
                    string.Format("Profile extruded {0} mm on {1}", depth, plane));
            });
        }

        private Dictionary<string, object> CutProfileThroughPlane(Dictionary<string, object> p)
        {
            var pts = GetPoints(p, "points");
            if (pts.Count < 3) throw new Exception("Parameter 'points' needs at least 3 [x, y] pairs (mm).");
            bool reverse = p.ContainsKey("reverse") && Convert.ToBoolean(p["reverse"]);
            string plane = PlaneName(GetS(p, "plane", "front"));
            var doc = RequireDoc();
            return WithStill(doc, () =>
            {
                SelectDatumPlane(doc, plane);
                SketchPolygon(doc, pts);
                var feat = TryCutOpenSketch(doc, (int)swEndConditions_e.swEndCondThroughAll, 0, reverse)
                           ?? TryCutOpenSketch(doc, (int)swEndConditions_e.swEndCondThroughAll, 0, !reverse);
                if (feat == null)
                    throw new Exception("Cut failed in both directions - does the profile overlap the solid?");
                return FinishFeature(doc, feat, "Profile cut through all");
            });
        }

        // ---------- holes on the +Z (top) face ----------

        /// <summary>Cut one circle sketched on the +Z face — hjbaard's
        /// _cut_circle_on_z: sketching on the face itself is what makes the
        /// cut direction unambiguous. (x, y) are global X/Y in mm.</summary>
        private Feature CutCircleOnTopFace(ModelDoc2 doc, double diameterMm, double xMm, double yMm,
                                           bool through, double depthMm)
        {
            var body = SolidBody(doc);
            var face = PlanarFace(body, 0, 0, 1);
            if (face == null) throw new Exception("No planar +Z (top) face found.");
            doc.ClearSelection2(true);
            if (!((IEntity)face).Select4(false, null))
                throw new Exception("Could not select the top face.");
            var sk = doc.SketchManager;
            sk.InsertSketch(true);
            sk.CreateCircleByRadius(Mm(xMm), Mm(yMm), 0, Mm(diameterMm) / 2);
            doc.ClearSelection2(true); // BEFORE closing (hjbaard's order): clearing
            sk.InsertSketch(true);     // after the close left the cut with no profile
            var sketchFeat = LastFeatureAny(doc);
            int cond = through ? (int)swEndConditions_e.swEndCondThroughAll
                               : (int)swEndConditions_e.swEndCondBlind;
            double depth = through ? 0 : depthMm;
            var feat = TryCutOpenSketch(doc, cond, depth, false)
                       ?? TryCutOpenSketch(doc, cond, depth, true); // retry the other way
            if (feat == null)
            {
                // Do not litter the tree with the orphan sketch (failed hole
                // attempts used to leave Sketch2..SketchN behind).
                try
                {
                    if (sketchFeat != null)
                    {
                        doc.ClearSelection2(true);
                        sketchFeat.Select2(false, 0);
                        doc.Extension.DeleteSelection2(0);
                    }
                }
                catch { }
                throw new Exception(string.Format(
                    "Cut failed in both directions - does the circle at ({0}, {1}) overlap the solid?", xMm, yMm));
            }
            return feat;
        }

        private Dictionary<string, object> AddHole(Dictionary<string, object> p)
        {
            double d = Get(p, "diameter", 5), x = Get(p, "x", 0), y = Get(p, "y", 0);
            bool through = !p.ContainsKey("depth");
            double depth = Get(p, "depth", 0);
            var doc = RequireDoc();
            return WithStill(doc, () =>
            {
                var feat = CutCircleOnTopFace(doc, d, x, y, through, depth);
                return FinishFeature(doc, feat, string.Format(
                    "Hole drilled: d={0} mm at ({1}, {2}){3}", d, x, y,
                    through ? ", through all" : ", depth " + depth + " mm"));
            });
        }

        private Dictionary<string, object> AddCounterboreHole(Dictionary<string, object> p)
        {
            double clearance = Get(p, "clearance_diameter", 5.5);
            double cboreD = Get(p, "cbore_diameter", 10);
            double cboreDepth = Get(p, "cbore_depth", 3);
            double x = Get(p, "x", 0), y = Get(p, "y", 0);
            var doc = RequireDoc();
            return WithStill(doc, () =>
            {
                CutCircleOnTopFace(doc, cboreD, x, y, false, cboreDepth);
                var feat = CutCircleOnTopFace(doc, clearance, x, y, true, 0);
                return FinishFeature(doc, feat, string.Format(
                    "Counterbore at ({0}, {1}): cbore d={2} x {3} mm deep, clearance d={4} through",
                    x, y, cboreD, cboreDepth, clearance));
            });
        }

        // ---------- fillet / chamfer (rule-based edge selection) ----------

        /// <summary>Select edges by rule (hjbaard's selector idea):
        /// "all" | "x"/"y"/"z" (straight edges parallel to that axis;
        /// "vertical" = z) | "top" / "bottom" (straight edges on the
        /// highest / lowest Z, plus circular rims lying in that plane) |
        /// "2,5" (indices, as reported by list_edges).
        /// Returns how many edges were selected.</summary>
        private int SelectEdges(ModelDoc2 doc, Body2 body, string rule)
        {
            doc.ClearSelection2(true);
            var edges = (object[])body.GetEdges();
            rule = (rule ?? "all").Trim().ToLowerInvariant();
            var chosen = new List<Edge>();

            if (rule == "all")
            {
                foreach (object eo in edges) chosen.Add((Edge)eo);
            }
            else if (rule == "x" || rule == "y" || rule == "z" || rule == "vertical")
            {
                int axis = rule == "x" ? 0 : rule == "y" ? 1 : 2;
                foreach (object eo in edges)
                {
                    var edge = (Edge)eo;
                    var curve = (Curve)edge.GetCurve();
                    if (!curve.IsLine()) continue;
                    var lp = (double[])curve.LineParams; // [root xyz, dir xyz]
                    if (Math.Abs(lp[3 + axis]) > 0.999) chosen.Add(edge);
                }
            }
            else if (rule == "top" || rule == "bottom")
            {
                // Derive the target height from the edges themselves: the
                // part box can differ from the exact B-rep heights by more
                // than the match tolerance, which silently matched nothing.
                double zTarget = rule == "top" ? double.MinValue : double.MaxValue;
                foreach (object eo in edges)
                {
                    var ec = (Curve)((Edge)eo).GetCurve();
                    if (ec.IsLine())
                    {
                        var sv = (double[])((Vertex)((Edge)eo).GetStartVertex()).GetPoint();
                        var ev = (double[])((Vertex)((Edge)eo).GetEndVertex()).GetPoint();
                        zTarget = rule == "top" ? Math.Max(zTarget, Math.Max(sv[2], ev[2]))
                                                : Math.Min(zTarget, Math.Min(sv[2], ev[2]));
                    }
                    else if (ec.IsCircle())
                    {
                        var cp0 = (double[])ec.CircleParams;
                        if (Math.Abs(Math.Abs(cp0[5]) - 1.0) < 1e-6)
                            zTarget = rule == "top" ? Math.Max(zTarget, cp0[2]) : Math.Min(zTarget, cp0[2]);
                    }
                }
                foreach (object eo in edges)
                {
                    var edge = (Edge)eo;
                    var curve = (Curve)edge.GetCurve();
                    if (curve.IsLine())
                    {
                        var s = (double[])((Vertex)edge.GetStartVertex()).GetPoint();
                        var e = (double[])((Vertex)edge.GetEndVertex()).GetPoint();
                        if (Math.Abs(s[2] - zTarget) < 1e-6 && Math.Abs(e[2] - zTarget) < 1e-6)
                            chosen.Add(edge);
                    }
                    else if (curve.IsCircle())
                    {
                        // Round rims (e.g. the top of a cylinder): the circle
                        // lies in the horizontal plane at the target height.
                        var cp = (double[])curve.CircleParams; // centre, axis, radius (m)
                        if (Math.Abs(cp[2] - zTarget) < 1e-6 && Math.Abs(Math.Abs(cp[5]) - 1.0) < 1e-6)
                            chosen.Add(edge);
                    }
                }
                if (chosen.Count == 0)
                {
                    // Fallback for parts whose rims are not Z-axis circles -
                    // e.g. a revolved shaft lying along X: "top" then means
                    // the rim at the far end along the rim's own axis (the
                    // end the part grows towards), "bottom" the near end.
                    double tTarget = rule == "top" ? double.MinValue : double.MaxValue;
                    var rimData = new List<object[]>();
                    foreach (object eo in edges)
                    {
                        var ec = (Curve)((Edge)eo).GetCurve();
                        if (!ec.IsCircle()) continue;
                        var cp = (double[])ec.CircleParams;
                        double ax = cp[3], ay = cp[4], az = cp[5];
                        double dom = Math.Max(Math.Abs(ax), Math.Max(Math.Abs(ay), Math.Abs(az)));
                        double domSigned = Math.Abs(ax) == dom ? ax : (Math.Abs(ay) == dom ? ay : az);
                        if (domSigned < 0) { ax = -ax; ay = -ay; az = -az; }
                        double t = cp[0] * ax + cp[1] * ay + cp[2] * az;
                        rimData.Add(new object[] { eo, t });
                        tTarget = rule == "top" ? Math.Max(tTarget, t) : Math.Min(tTarget, t);
                    }
                    if (rimData.Count > 0 && tTarget > double.MinValue && tTarget < double.MaxValue)
                        foreach (var rd in rimData)
                            if (Math.Abs((double)rd[1] - tTarget) < 1e-6)
                                chosen.Add((Edge)rd[0]);
                }
            }
            else
            {
                foreach (string partIdx in rule.Split(','))
                {
                    int idx;
                    if (int.TryParse(partIdx.Trim(), out idx) && idx >= 0 && idx < edges.Length)
                        chosen.Add((Edge)edges[idx]);
                }
            }

            foreach (var edge in chosen) ((IEntity)edge).Select4(true, null);
            return chosen.Count;
        }

        private Dictionary<string, object> AddFillet(Dictionary<string, object> p)
        {
            double r = Get(p, "radius", 2);
            string edges = GetS(p, "edges", "all");
            var doc = RequireDoc();
            return WithStill(doc, () =>
            {
                var body = SolidBody(doc);
                int n = SelectEdges(doc, body, edges);
                if (n == 0) throw new Exception("No edges matched selector '" + edges + "'.");
                var feat = doc.FeatureManager.FeatureFillet3(
                    2,                       // Options: uniform radius (hjbaard's constant)
                    Mm(r), 0, 0,             // R1, R2, Rho
                    0,                       // Ftyp: simple
                    0, 0,                    // OverflowType, ConicRhoType
                    null, null, null, null,  // Radii, Dist2Arr, RhoArr, SetBackDistances
                    null, null, null);       // point arrays
                if (feat == null)
                    throw new Exception("Fillet failed - is the radius too large for the selected edges?");
                var res = FinishFeature(doc, (Feature)feat,
                    string.Format("Fillet R{0} mm on {1} edge(s)", r, n));
                return res;
            });
        }

        private Dictionary<string, object> AddChamfer(Dictionary<string, object> p)
        {
            double d = Get(p, "distance", 1);
            double angle = Get(p, "angle", 45);
            string edges = GetS(p, "edges", "all");
            var doc = RequireDoc();
            return WithStill(doc, () =>
            {
                var body = SolidBody(doc);
                int n = SelectEdges(doc, body, edges);
                if (n == 0) throw new Exception("No edges matched selector '" + edges + "'.");
                var feat = doc.FeatureManager.InsertFeatureChamfer(
                    0,                       // Options (no flip)
                    1,                       // ChamferType: angle + distance
                    Mm(d), angle * Math.PI / 180.0,
                    0, 0, 0, 0);
                if (feat == null)
                    throw new Exception("Chamfer failed - is the distance too large for the geometry?");
                return FinishFeature(doc, (Feature)feat,
                    string.Format("Chamfer {0} mm x {1} deg on {2} edge(s)", d, angle, n));
            });
        }

        // ---------- shell / mirror / patterns / planes ----------

        private Dictionary<string, object> AddShell(Dictionary<string, object> p)
        {
            double t = Get(p, "thickness", 1);
            string open = GetS(p, "open_face", "+z").Trim().ToLowerInvariant();
            double nx = 0, ny = 0, nz = 1;
            if (open.Length >= 2)
            {
                double sign = open[0] == '-' ? -1 : 1;
                if (open[1] == 'x') { nx = sign; ny = 0; nz = 0; }
                else if (open[1] == 'y') { nx = 0; ny = sign; nz = 0; }
                else { nx = 0; ny = 0; nz = sign; }
            }
            var doc = RequireDoc();
            return WithStill(doc, () =>
            {
                var body = SolidBody(doc);
                var face = PlanarFace(body, nx, ny, nz);
                if (face == null) throw new Exception("No planar face found for open_face '" + open + "'.");
                doc.ClearSelection2(true);
                if (!((IEntity)face).Select4(false, null))
                    throw new Exception("Could not select the shell opening face.");
                doc.InsertFeatureShell(Mm(t), false);
                doc.ForceRebuild3(false);
                var last = LastFeatureAny(doc);
                return FinishFeature(doc, last,
                    string.Format("Shell: wall {0} mm, open face {1}", t, open));
            });
        }

        private Dictionary<string, object> AddMirror(Dictionary<string, object> p)
        {
            string planeArg = GetS(p, "plane", "front");
            double offset = Get(p, "offset", 0);
            var features = GetStringList(p, "features");
            var doc = RequireDoc();
            return WithStill(doc, () =>
            {
                Feature planeFeat = FindFeature(doc, planeArg) ?? FindFeature(doc, PlaneName(planeArg));
                if (planeFeat == null) throw new Exception("Mirror plane not found: " + planeArg);
                if (offset != 0)
                {
                    SelectDatumPlane(doc, planeFeat.Name);
                    var created = doc.FeatureManager.InsertRefPlane(
                        offset < 0 ? 264 : 8, Mm(Math.Abs(offset)), // swRefPlaneReferenceConstraints_e: Distance=8, +Flip=256 for negative
                        0, 0.0, 0, 0.0);
                    if (created == null) throw new Exception("Could not create the offset mirror plane.");
                    planeFeat = LastFeatureAny(doc);
                }

                doc.ClearSelection2(true);
                bool bodyMode = features.Count == 0;
                if (bodyMode)
                {
                    var body = SolidBody(doc);
                    var sd = (SelectData)((SelectionMgr)doc.SelectionManager).CreateSelectData();
                    sd.Mark = 256; // mirror body (hjbaard's constant)
                    if (!body.Select2(false, sd))
                        throw new Exception("Could not select the body to mirror.");
                }
                else
                {
                    foreach (string fname in features)
                    {
                        var f = FindFeature(doc, fname);
                        if (f == null) throw new Exception("Feature not found: " + fname);
                        if (!f.Select2(true, 1)) // mirror-feature mark
                            throw new Exception("Could not select feature: " + fname);
                    }
                }
                if (!planeFeat.Select2(true, 2)) // mirror-plane mark
                    throw new Exception("Could not select the mirror plane.");
                var feat = doc.FeatureManager.InsertMirrorFeature2(
                    bodyMode, false, bodyMode, false, 0); // scope: all bodies
                if (feat == null) throw new Exception("Mirror failed.");
                return FinishFeature(doc, (Feature)feat,
                    bodyMode ? "Body mirrored" : "Features mirrored: " + string.Join(", ", features.ToArray()));
            });
        }

        private string SeedFeature(ModelDoc2 doc, Dictionary<string, object> p)
        {
            string seed = GetS(p, "feature_name");
            if (string.IsNullOrEmpty(seed)) seed = LastFeatureName(doc);
            if (string.IsNullOrEmpty(seed))
                throw new Exception("No patternable feature found; pass feature_name explicitly.");
            return seed;
        }

        private void SelectSeed(ModelDoc2 doc, string seed)
        {
            if (!doc.Extension.SelectByID2(seed, "BODYFEATURE", 0, 0, 0, true, 4, null, 0))
                throw new Exception("Could not select the seed feature '" + seed + "'.");
        }

        private Dictionary<string, object> AddLinearPattern(Dictionary<string, object> p)
        {
            int count = (int)Get(p, "count", 3);
            double spacing = Get(p, "spacing", 20);
            string direction = GetS(p, "direction", "+x").Trim().ToLowerInvariant();
            var doc = RequireDoc();
            return WithStill(doc, () =>
            {
                int axis = direction.Contains("y") ? 1 : direction.Contains("z") ? 2 : 0;
                double sign = direction.StartsWith("-") ? -1 : 1;
                var body = SolidBody(doc);
                Edge dirEdge = null; bool flip = false;
                foreach (object eo in (object[])body.GetEdges())
                {
                    var edge = (Edge)eo;
                    var curve = (Curve)edge.GetCurve();
                    if (!curve.IsLine()) continue;
                    var lp = (double[])curve.LineParams;
                    if (Math.Abs(lp[3 + axis]) < 0.999) continue;
                    var s = (double[])((Vertex)edge.GetStartVertex()).GetPoint();
                    var e = (double[])((Vertex)edge.GetEndVertex()).GetPoint();
                    double along = (e[axis] - s[axis]) * sign;
                    flip = along < 0;
                    dirEdge = edge;
                    break;
                }
                if (dirEdge == null)
                    throw new Exception("No straight edge parallel to " + direction + " found for the pattern direction.");
                string seed = SeedFeature(doc, p);
                doc.ClearSelection2(true);
                if (!SelectWithMark(doc, dirEdge, false, 1))
                    throw new Exception("Could not select the direction edge.");
                SelectSeed(doc, seed);
                var feat = doc.FeatureManager.FeatureLinearPattern(
                    count, Mm(spacing), 1, 0.0, flip, false, "", "");
                if (feat == null)
                    throw new Exception("Linear pattern failed - do all instances fit on the part?");
                return FinishFeature(doc, (Feature)feat, string.Format(
                    "Linear pattern: '{0}' x{1}, spacing {2} mm, direction {3}", seed, count, spacing, direction));
            });
        }

        private Dictionary<string, object> AddCircularPattern(Dictionary<string, object> p)
        {
            int count = (int)Get(p, "count", 4);
            double cx = Get(p, "center_x", 0), cy = Get(p, "center_y", 0);
            var doc = RequireDoc();
            return WithStill(doc, () =>
            {
                var body = SolidBody(doc);
                Face2 axisFace = null; double bestD = double.MaxValue;
                foreach (object fo in (object[])body.GetFaces())
                {
                    var face = (Face2)fo;
                    var surf = (Surface)face.GetSurface();
                    if (surf == null || !surf.IsCylinder()) continue;
                    var box = (double[])face.GetBox();
                    double fcx = (box[0] + box[3]) / 2 * 1000, fcy = (box[1] + box[4]) / 2 * 1000;
                    double d = (fcx - cx) * (fcx - cx) + (fcy - cy) * (fcy - cy);
                    if (d < bestD) { bestD = d; axisFace = face; }
                }
                if (axisFace == null || bestD > 4.0)
                    throw new Exception(string.Format(
                        "No cylindrical face found at ({0}, {1}) to use as the axis - drill a centre hole there first.", cx, cy));
                string seed = SeedFeature(doc, p);
                doc.ClearSelection2(true);
                if (!SelectWithMark(doc, axisFace, true, 1))
                    throw new Exception("Could not select the pattern axis face.");
                SelectSeed(doc, seed);
                var feat = doc.FeatureManager.FeatureCircularPattern(
                    count, 2 * Math.PI / count, false, "");
                if (feat == null) throw new Exception("Circular pattern failed.");
                return FinishFeature(doc, (Feature)feat, string.Format(
                    "Circular pattern: '{0}' x{1} around ({2}, {3})", seed, count, cx, cy));
            });
        }

        private Dictionary<string, object> AddPlane(Dictionary<string, object> p)
        {
            string basePlane = PlaneName(GetS(p, "base", "front"));
            double offset = Get(p, "offset", 10);
            string name = GetS(p, "name");
            var doc = RequireDoc();
            return WithStill(doc, () =>
            {
                SelectDatumPlane(doc, basePlane);
                var created = doc.FeatureManager.InsertRefPlane(
                    offset < 0 ? 264 : 8, Mm(Math.Abs(offset)), // swRefPlaneReferenceConstraints_e: Distance=8, +Flip=256 for negative
                    0, 0.0, 0, 0.0);
                if (created == null) throw new Exception("InsertRefPlane failed.");
                var feat = LastFeatureAny(doc);
                if (feat != null && !string.IsNullOrEmpty(name))
                {
                    try { feat.Name = name; } catch { }
                }
                return Ok("Datum plane created", new Dictionary<string, object>
                {
                    { "feature", feat != null ? feat.Name : "" },
                    { "base", basePlane },
                    { "offset_mm", offset }
                });
            });
        }

        // ---------- material / appearance ----------

        private Dictionary<string, object> SetMaterial(Dictionary<string, object> p)
        {
            string name = GetS(p, "name");
            if (string.IsNullOrEmpty(name)) throw new Exception("Parameter 'name' is required (e.g. 'AISI 304').");
            string database = GetS(p, "database", "");
            var doc = RequireDoc();
            var part = doc as PartDoc;
            if (part == null) throw new Exception("Active document is not a part.");
            part.SetMaterialPropertyName2("", database, name);
            string applied = "";
            try
            {
                string dbOut;
                string matName = part.GetMaterialPropertyName2("", out dbOut);
                applied = (matName ?? "") + (string.IsNullOrEmpty(dbOut) ? "" : " / " + dbOut);
            }
            catch { }
            return Ok("Material set: " + name, new Dictionary<string, object>
                { { "material", name }, { "readback", applied } });
        }

        private Dictionary<string, object> SetAppearance(Dictionary<string, object> p)
        {
            double r = Get(p, "red", 0.8), g = Get(p, "green", 0.8), b = Get(p, "blue", 0.8);
            string hex = GetS(p, "color");
            if (!string.IsNullOrEmpty(hex))
            {
                hex = hex.TrimStart('#');
                if (hex.Length == 6)
                {
                    r = Convert.ToInt32(hex.Substring(0, 2), 16) / 255.0;
                    g = Convert.ToInt32(hex.Substring(2, 2), 16) / 255.0;
                    b = Convert.ToInt32(hex.Substring(4, 2), 16) / 255.0;
                }
            }
            double transparency = Get(p, "transparency", 0);
            var doc = RequireDoc();
            // [R, G, B, ambient, diffuse, specular, shininess, transparency, emission]
            doc.MaterialPropertyValues = new[] { r, g, b, 0.5, 1.0, 0.4, 0.3, transparency, 0.0 };
            return Ok("Appearance set", new Dictionary<string, object>
                { { "rgb", new List<double> { r, g, b } }, { "transparency", transparency } });
        }

        // ---------- queries ----------

        private Dictionary<string, object> ListBodies()
        {
            var doc = RequireDoc();
            var part = doc as PartDoc;
            if (part == null) throw new Exception("Active document is not a part.");
            var list = new List<object>();
            var bodies = (object[])part.GetBodies2((int)swBodyType_e.swSolidBody, true);
            if (bodies != null)
                foreach (object bo in bodies)
                {
                    var body = (Body2)bo;
                    var faces = (object[])body.GetFaces();
                    var edges = (object[])body.GetEdges();
                    list.Add(new Dictionary<string, object>
                    {
                        { "name", body.Name },
                        { "faces", faces != null ? faces.Length : 0 },
                        { "edges", edges != null ? edges.Length : 0 }
                    });
                }
            return Ok(list.Count + " solid body(ies)", list);
        }

        private Dictionary<string, object> ListFaces()
        {
            var doc = RequireDoc();
            var body = SolidBody(doc);
            var list = new List<object>();
            var faces = (object[])body.GetFaces();
            for (int i = 0; i < faces.Length; i++)
            {
                var face = (Face2)faces[i];
                var surf = (Surface)face.GetSurface();
                string type = "other";
                if (surf != null)
                {
                    if (surf.IsPlane()) type = "plane";
                    else if (surf.IsCylinder()) type = "cylinder";
                    else if (surf.IsCone()) type = "cone";
                    else if (surf.IsSphere()) type = "sphere";
                    else if (surf.IsTorus()) type = "torus";
                }
                var box = (double[])face.GetBox();
                var d = new Dictionary<string, object>
                {
                    { "index", i },
                    { "type", type },
                    { "area_mm2", Math.Round(face.GetArea() * 1e6, 3) },
                    { "center_mm", new List<double>
                        {
                            Math.Round((box[0] + box[3]) / 2 * 1000, 3),
                            Math.Round((box[1] + box[4]) / 2 * 1000, 3),
                            Math.Round((box[2] + box[5]) / 2 * 1000, 3)
                        } }
                };
                if (type == "plane")
                {
                    var nrm = (double[])face.Normal;
                    d["normal"] = new List<double>
                        { Math.Round(nrm[0], 4), Math.Round(nrm[1], 4), Math.Round(nrm[2], 4) };
                }
                else if (type == "cylinder")
                {
                    var cp = (double[])surf.CylinderParams; // [center xyz, axis xyz, radius]
                    d["radius_mm"] = Math.Round(cp[6] * 1000, 3);
                    d["axis"] = new List<double>
                        { Math.Round(cp[3], 4), Math.Round(cp[4], 4), Math.Round(cp[5], 4) };
                }
                list.Add(d);
            }
            return Ok(list.Count + " faces", list);
        }

        private Dictionary<string, object> ListEdges()
        {
            var doc = RequireDoc();
            var body = SolidBody(doc);
            var list = new List<object>();
            var edges = (object[])body.GetEdges();
            for (int i = 0; i < edges.Length; i++)
            {
                var edge = (Edge)edges[i];
                var curve = (Curve)edge.GetCurve();
                var d = new Dictionary<string, object> { { "index", i } };
                object sv = edge.GetStartVertex(), ev = edge.GetEndVertex();
                double[] s = sv != null ? (double[])((Vertex)sv).GetPoint() : null;
                double[] e = ev != null ? (double[])((Vertex)ev).GetPoint() : null;
                if (curve.IsLine())
                {
                    d["type"] = "line";
                    if (s != null && e != null)
                    {
                        double dx = e[0] - s[0], dy = e[1] - s[1], dz = e[2] - s[2];
                        d["length_mm"] = Math.Round(Math.Sqrt(dx * dx + dy * dy + dz * dz) * 1000, 3);
                        var lp = (double[])curve.LineParams;
                        d["direction"] = new List<double>
                            { Math.Round(lp[3], 4), Math.Round(lp[4], 4), Math.Round(lp[5], 4) };
                    }
                }
                else if (curve.IsCircle())
                {
                    var cp = (double[])curve.CircleParams; // [center xyz, axis xyz, radius]
                    d["type"] = "circle";
                    d["radius_mm"] = Math.Round(cp[6] * 1000, 3);
                    d["center_mm"] = new List<double>
                        { Math.Round(cp[0] * 1000, 3), Math.Round(cp[1] * 1000, 3), Math.Round(cp[2] * 1000, 3) };
                    d["length_mm"] = Math.Round(2 * Math.PI * cp[6] * 1000, 3);
                }
                else d["type"] = "other";
                if (s != null) d["start_mm"] = new List<double>
                    { Math.Round(s[0] * 1000, 3), Math.Round(s[1] * 1000, 3), Math.Round(s[2] * 1000, 3) };
                if (e != null) d["end_mm"] = new List<double>
                    { Math.Round(e[0] * 1000, 3), Math.Round(e[1] * 1000, 3), Math.Round(e[2] * 1000, 3) };
                list.Add(d);
            }
            return Ok(list.Count + " edges", list);
        }

        private Dictionary<string, object> GetBoundingBox()
        {
            var doc = RequireDoc();
            var part = doc as PartDoc;
            if (part == null) throw new Exception("Active document is not a part.");
            var box = (double[])part.GetPartBox(true);
            if (box == null || box.Length < 6) throw new Exception("No solid body to measure.");
            return Ok("Bounding box", new Dictionary<string, object>
            {
                { "min_mm", new List<double>
                    { Math.Round(box[0] * 1000, 3), Math.Round(box[1] * 1000, 3), Math.Round(box[2] * 1000, 3) } },
                { "max_mm", new List<double>
                    { Math.Round(box[3] * 1000, 3), Math.Round(box[4] * 1000, 3), Math.Round(box[5] * 1000, 3) } },
                { "size_mm", new Dictionary<string, object>
                    {
                        { "x", Math.Round((box[3] - box[0]) * 1000, 3) },
                        { "y", Math.Round((box[4] - box[1]) * 1000, 3) },
                        { "z", Math.Round((box[5] - box[2]) * 1000, 3) }
                    } }
            });
        }

        private Dictionary<string, object> MeasureDistance(Dictionary<string, object> p)
        {
            var a = GetVec3(p, "point1");
            var b = GetVec3(p, "point2");
            double dx = b[0] - a[0], dy = b[1] - a[1], dz = b[2] - a[2];
            return Ok("Distance measured", new Dictionary<string, object>
            {
                { "distance_mm", Math.Round(Math.Sqrt(dx * dx + dy * dy + dz * dz), 3) },
                { "delta_mm", new List<double>
                    { Math.Round(dx, 3), Math.Round(dy, 3), Math.Round(dz, 3) } }
            });
        }

        // ---------- feature management ----------

        private Dictionary<string, object> DeleteFeature(Dictionary<string, object> p)
        {
            string name = GetS(p, "name");
            if (string.IsNullOrEmpty(name)) throw new Exception("Parameter 'name' is required.");
            var doc = RequireDoc();
            return WithStill(doc, () =>
            {
                if (FindFeature(doc, name) == null)
                    throw new Exception("Feature not found: " + name);
                doc.ClearSelection2(true);
                if (!doc.Extension.SelectByID2(name, "BODYFEATURE", 0, 0, 0, false, 0, null, 0))
                    throw new Exception("Could not select feature: " + name);
                if (!doc.Extension.DeleteSelection2((int)swDeleteSelectionOptions_e.swDelete_Absorbed))
                    throw new Exception("Delete failed for feature: " + name);
                doc.ForceRebuild3(false);
                return Ok("Feature deleted: " + name);
            });
        }

        private Dictionary<string, object> SetFeatureSuppression(Dictionary<string, object> p, bool suppress)
        {
            string name = GetS(p, "name");
            if (string.IsNullOrEmpty(name)) throw new Exception("Parameter 'name' is required.");
            var doc = RequireDoc();
            var feat = FindFeature(doc, name);
            if (feat == null) throw new Exception("Feature not found: " + name);
            // swFeatureSuppressionAction_e: 0 = suppress, 2 = unsuppress with dependents
            int state = suppress ? 0 : 2;
            if (!feat.SetSuppression2(state, (int)swInConfigurationOpts_e.swThisConfiguration, null))
                throw new Exception("Could not change suppression of: " + name);
            doc.ForceRebuild3(false);
            return Ok((suppress ? "Suppressed: " : "Unsuppressed: ") + name);
        }
    }
}
