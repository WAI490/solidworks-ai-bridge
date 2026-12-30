using System;
using System.IO;
using System.Collections.Generic;
using SolidWorks.Interop.sldworks;
using SolidWorks.Interop.swconst;

namespace SolidWorksAIAddin
{
    /// <summary>
    /// Sheet-metal batch, tools (v1.7.0): create_sheet_metal, add_edge_flange,
    /// flatten_sheet_metal, add_sketch_bend, cut_sheet_metal,
    /// export_flat_pattern, add_hem, add_jog (96 modelling tools).
    ///
    /// Tool ideas follow chrisncm17/solidworks-mcp (MIT - see NOTICE.md);
    /// the implementation is our own C#, following the same conventions as
    /// the other batches: mm in, metres to the API, parts centred on the
    /// origin on the Front Plane, measured volume reported back, fail-loud
    /// errors (a refused call leaves the part untouched).
    ///
    /// API notes (base flange live-verified SW2026 2026-12-30; edge
    /// flange route from a working SW2026 open-source implementation,
    /// see AddEdgeFlange):
    /// - IFeatureManager.InsertSheetMetalBaseFlange2 takes 19 parameters;
    ///   for a closed profile ExtrudeDist1 is unused (0) and DirToUse must
    ///   be 1 (0 builds nothing, seen live on SW2026 by another project).
    /// - K-factor goes through a CustomBendAllowance created by
    ///   IFeatureManager.CreateCustomBendAllowance().
    /// - IFeatureManager.InsertSheetMetalEdgeFlange2 takes 13 parameters
    ///   and needs the auto-generated profile sketch from
    ///   InsertSketchForEdgeFlange, left exactly as generated.
    /// - Flattening = unsuppressing the Flat-Pattern feature
    ///   (EditUnsuppress2 / EditSuppress2, per the official API example).
    /// </summary>
    public partial class Commands
    {
        private Dictionary<string, object> ExecuteSheetMetal(string action, Dictionary<string, object> p)
        {
            switch (action)
            {
                case "create_sheet_metal":  return CreateSheetMetal(p);
                case "add_edge_flange":     return AddEdgeFlange(p);
                case "flatten_sheet_metal": return FlattenSheetMetal(p);
                case "add_sketch_bend":     return AddSketchBend(p);
                case "cut_sheet_metal":     return CutSheetMetal(p);
                case "export_flat_pattern": return ExportFlatPattern(p);
                case "add_hem":             return AddHem(p);
                case "add_jog":             return AddJog(p);
                default: return null;
            }
        }

        // ---------- create_sheet_metal ----------

        /// <summary>Rectangular base flange on the Front Plane, centred on
        /// the origin: width along X, height along Y, sheet thickness in Z.
        /// This must be the first solid feature of the part.</summary>
        private Dictionary<string, object> CreateSheetMetal(Dictionary<string, object> p)
        {
            double width = Get(p, "width", 100);
            double height = Get(p, "height", 60);
            double thickness = Get(p, "thickness", 2);
            double bendRadius = Get(p, "bend_radius", thickness);
            double kFactor = Get(p, "k_factor", 0.5);
            if (width <= 0 || height <= 0 || thickness <= 0)
                throw new Exception("width, height and thickness must be positive (mm).");
            if (bendRadius < 0)
                throw new Exception("bend_radius cannot be negative (mm).");
            if (kFactor <= 0 || kFactor >= 1)
                throw new Exception("k_factor must be between 0 and 1 (typical 0.3-0.5).");

            var doc = EnsurePart();
            return WithStill(doc, () =>
            {
                // Refuse to stack a second base flange on an existing body:
                // a base flange is the first feature of a sheet-metal part.
                var part = doc as PartDoc;
                if (part != null)
                {
                    var bodies = (object[])part.GetBodies2((int)swBodyType_e.swSolidBody, true);
                    if (bodies != null && bodies.Length > 0)
                        throw new Exception("The active part already has a solid body. " +
                            "create_sheet_metal starts a sheet-metal part; use new_part first.");
                }

                doc.Extension.SelectByID2("Front Plane", "PLANE", 0, 0, 0, false, 0, null, 0);
                doc.SketchManager.InsertSketch(true);
                doc.SketchManager.CreateCenterRectangle(0, 0, 0, Mm(width) / 2, Mm(height) / 2, 0);
                doc.SketchManager.InsertSketch(true);

                // Select the closed sketch so the base flange uses it.
                doc.ClearSelection2(true);
                var sketch = LastSketch(doc);
                if (sketch != null) ((IEntity)sketch).Select4(false, null);

                var allowance = (CustomBendAllowance)doc.FeatureManager.CreateCustomBendAllowance();
                if (allowance != null)
                {
                    allowance.Type = (int)swBendAllowanceTypes_e.swBendAllowanceKFactor;
                    allowance.KFactor = kFactor;
                }

                var feat = doc.FeatureManager.InsertSheetMetalBaseFlange2(
                    Mm(thickness),          // Thickness
                    false,                  // ThickenDir
                    Mm(bendRadius),         // Radius (inside bend radius)
                    0,                      // ExtrudeDist1 (closed profile: unused)
                    0,                      // ExtrudeDist2
                    false,                  // FlipExtruDir
                    (int)swEndConditions_e.swEndCondBlind, // EndCondition1
                    (int)swEndConditions_e.swEndCondBlind, // EndCondition2
                    1,                      // DirToUse (0 builds nothing on SW2026)
                    allowance,              // PCBA (K-factor)
                    false,                  // UseDefaultRelief
                    0,                      // ReliefType (rectangular)
                    0,                      // ReliefWidth
                    0,                      // ReliefDepth
                    0.5,                    // ReliefRatio
                    true,                   // UseReliefRatio
                    false,                  // Merge
                    true,                   // UseFeatScope
                    true);                  // UseAutoSelect
                if (feat == null)
                    throw new Exception("Base flange failed - SolidWorks made no sheet-metal " +
                        "feature from the rectangle sketch. Check thickness/bend radius values.");

                var res = Ok(string.Format(
                    "Sheet metal created: {0} x {1} mm, thickness {2} mm, bend radius {3} mm, K-factor {4}",
                    width, height, thickness, bendRadius, kFactor),
                    new Dictionary<string, object>
                    {
                        { "feature", ((Feature)feat).Name },
                        { "width_mm", width }, { "height_mm", height },
                        { "thickness_mm", thickness }, { "bend_radius_mm", bendRadius },
                        { "k_factor", kFactor }
                    });
                AttachVerification(res, doc, width * height * thickness);
                return res;
            });
        }

        private static Feature LastSketch(ModelDoc2 doc)
        {
            Feature found = null;
            var feat = (Feature)doc.FirstFeature();
            while (feat != null)
            {
                if (feat.GetTypeName2() == "ProfileFeature") found = feat;
                feat = (Feature)feat.GetNextFeature();
            }
            return found;
        }

        // ---------- add_edge_flange ----------

        /// <summary>Edge flange on one straight boundary edge of the sheet.
        /// edge: "top" | "bottom" | "left" | "right" (the longest straight
        /// edge at that extreme of the part, Front-plane view), or an index
        /// / index list as reported by list_edges (same convention as
        /// add_fillet). position: material_inside (default) |
        /// material_outside | bend_outside | virtual_sharp.
        ///
        /// Length is measured from the inner face of the base sheet
        /// (live-measured 2026-12-30: 100x60x2 + 20 mm top flange,
        /// material_inside -> volume 15742.5 mm3, overall height 22 mm,
        /// flat flange leg 18 mm, blank 100x78.71).
        /// BendPosition is swFlangePositionTypes_e (material inside = 1).
        /// One edge per call; multi-edge selectors are refused clearly
        /// instead of silently using only the first edge.</summary>
        private Dictionary<string, object> AddEdgeFlange(Dictionary<string, object> p)
        {
            double length = Get(p, "length", 20);
            double angle = Get(p, "angle", 90);
            string edgeSel = GetS(p, "edge", "top");
            string position = GetS(p, "position", "material_inside").Trim().ToLowerInvariant();
            if (length <= 0) throw new Exception("length must be positive (mm).");
            if (angle <= 0 || angle >= 180)
                throw new Exception("angle must be between 1 and 179 degrees.");

            int bendPosition;
            switch (position)
            {
                case "material_inside":
                    bendPosition = (int)swFlangePositionTypes_e.swFlangePositionTypeMaterialInside; break;
                case "material_outside":
                    bendPosition = (int)swFlangePositionTypes_e.swFlangePositionTypeMaterialOutside; break;
                case "bend_outside":
                    bendPosition = (int)swFlangePositionTypes_e.swFlangePositionTypeBendOutside; break;
                case "virtual_sharp":
                    bendPosition = (int)swFlangePositionTypes_e.swFlangePositionTypeBendSharp; break;
                default:
                    throw new Exception("position must be material_inside, material_outside, " +
                        "bend_outside or virtual_sharp (got '" + position + "').");
            }

            var doc = RequireDoc();
            return WithStill(doc, () =>
            {
                var body = SolidBody(doc);
                var edges = PickFlangeEdges(doc, body, edgeSel);
                if (edges.Count == 0)
                    throw new Exception("No sheet edge matched selector '" + edgeSel +
                        "'. Use top/bottom/left/right or an index from list_edges.");
                if (edges.Count > 1)
                    throw new Exception("add_edge_flange takes one edge per call (selector '" +
                        edgeSel + "' matched " + edges.Count + "). Call it once per edge.");
                var edge = (Edge)edges[0];
                double thicknessMm = SheetThicknessMm(body);
                if (thicknessMm > 0 && length < 2 * thicknessMm)
                    throw new Exception(string.Format(
                        "length {0} mm is too small for a {1:0.###} mm sheet - " +
                        "use at least about 4x the thickness ({2:0.###} mm).",
                        length, thicknessMm, 4 * thicknessMm));
                double angleRad = angle * Math.PI / 180.0;
                string tree = TreeDiag(doc);
                var tried = new List<string>();

                // Route proven live on SW2026 by another open-source MCP
                // implementation: InsertSketchForEdgeFlange AUTO-GENERATES
                // the default profile sketch - do NOT draw into it (our
                // hand-drawn rectangle corrupted the profile and every
                // variant returned null, 2026-12-30). Exit the sketch,
                // re-select the edge, call InsertSheetMetalEdgeFlange2
                // with typed arrays and default radius/relief flags, then
                // force the requested length through the definition
                // (OffsetDistance is the flange-length group), because
                // the auto profile carries a small default length.
                // Length convention (live-measured): OffsetDistance is
                // measured from the inner face of the base sheet.
                for (int variant = 1; variant <= 3; variant++)
                {
                    Feature profile = null;
                    try
                    {
                        bool flip = variant == 3;
                        doc.ClearSelection2(true);
                        ((IEntity)edge).Select4(false, null);
                        profile = doc.InsertSketchForEdgeFlange(edge, angleRad, flip) as Feature;
                        if (profile == null)
                        {
                            tried.Add("variant " + variant + ": InsertSketchForEdgeFlange returned null");
                            continue;
                        }
                        if (doc.SketchManager.ActiveSketch != null)
                            doc.SketchManager.InsertSketch(true);
                        int segs = ProfileSegments(doc, profile);
                        int options = (int)(swInsertEdgeFlangeOptions_e.swInsertEdgeFlangeUseDefaultRadius
                            | swInsertEdgeFlangeOptions_e.swInsertEdgeFlangeUseReliefRatio
                            | swInsertEdgeFlangeOptions_e.swInsertEdgeFlangeUseDefaultRelief);
                        double offsetDist = variant == 2 ? 0 : Mm(length);
                        string label = string.Format(
                            "auto-profile flip={0} options={1} offsetMm={2} profile='{3}'({4}) segs={5}",
                            flip, options, offsetDist * 1000.0, profile.Name,
                            profile.GetTypeName2(), segs);
                        doc.ClearSelection2(true);
                        ((IEntity)edge).Select4(false, null);
                        var feat = doc.FeatureManager.InsertSheetMetalEdgeFlange2(
                            new Edge[] { edge },
                            new Feature[] { profile },
                            options, angleRad, 0.0, bendPosition, offsetDist,
                            (int)swSheetMetalReliefTypes_e.swSheetMetalReliefRectangular,
                            0.5, 0.001, 0.001, 0, null) as Feature;
                        if (feat == null)
                        {
                            tried.Add("variant " + variant + " (" + label + "): returned null");
                        }
                        else
                        {
                            // Force requested length via definition.
                            string lenNote = "offset as passed";
                            var def = feat.GetDefinition() as IEdgeFlangeFeatureData;
                            bool lengthSet = variant != 2;
                            if (def != null && def.AccessSelections(doc, null))
                            {
                                double before = def.OffsetDistance;
                                def.OffsetDistance = Mm(length);
                                bool mod = feat.ModifyDefinition(def, doc, null);
                                if (!mod) def.ReleaseSelectionAccess();
                                lengthSet = mod;
                                lenNote = string.Format(
                                    "OffsetDistance {0:0.###}->{1}mm modify={2}",
                                    before * 1000.0, length, mod);
                            }
                            if (!lengthSet)
                            {
                                // Flange exists but at the wrong length:
                                // remove it and try the next variant
                                // instead of reporting false success.
                                tried.Add("variant " + variant + " (" + label +
                                    "): flange built but length not set (" + lenNote + ")");
                                DeleteFeatureQuiet(doc, feat);
                                DeleteFeatureQuiet(doc, profile);
                                profile = null;
                                continue;
                            }
                            doc.EditRebuild3();
                            doc.ClearSelection2(true);
                            return FinishFeature(doc, feat, string.Format(
                                "Edge flange {0} mm at {1} deg on '{2}' edge ({3}, bendPosition={4}, via {5}; {6})",
                                length, angle, edgeSel, position, bendPosition, label, lenNote));
                        }
                    }
                    catch (Exception ex)
                    {
                        tried.Add("variant " + variant + ": " + ex.Message);
                    }
                    if (profile != null) DeleteFeatureQuiet(doc, profile);
                }

                throw new Exception(string.Format(
                    "Edge flange failed on all variants. edge='{0}' length={1}mm angle={2}deg " +
                    "position={3} bendPosition={4} tree=[{5}]. Tried: {6}",
                    edgeSel, length, angle, position, bendPosition, tree,
                    string.Join("; ", tried.ToArray())));
            });
        }

        /// <summary>Sheet thickness estimate: smallest bounding-box
        /// extent of the body (the sheet direction), in mm. 0 if unknown.</summary>
        private static double SheetThicknessMm(Body2 body)
        {
            try
            {
                var box = body.GetBodyBox() as double[];
                if (box == null || box.Length < 6) return 0;
                double dx = Math.Abs(box[3] - box[0]);
                double dy = Math.Abs(box[4] - box[1]);
                double dz = Math.Abs(box[5] - box[2]);
                return Math.Min(dx, Math.Min(dy, dz)) * 1000.0;
            }
            catch { return 0; }
        }

        private static string TreeDiag(ModelDoc2 doc)
        {
            var names = new List<string>();
            var feat = (Feature)doc.FirstFeature();
            while (feat != null)
            {
                names.Add(feat.Name + "(" + feat.GetTypeName2() +
                    (feat.IsSuppressed() ? ",suppressed" : "") + ")");
                feat = (Feature)feat.GetNextFeature();
            }
            return string.Join(", ", names.ToArray());
        }

        private static int ProfileSegments(ModelDoc2 doc, Feature profile)
        {
            try
            {
                var sketch = profile.GetSpecificFeature2() as Sketch;
                if (sketch == null) return -1;
                var segs = sketch.GetSketchSegments() as object[];
                return segs == null ? 0 : segs.Length;
            }
            catch { return -1; }
        }

        private static void DeleteFeatureQuiet(ModelDoc2 doc, Feature feat)
        {
            try
            {
                doc.ClearSelection2(true);
                if (((IEntity)feat).Select4(false, null))
                    doc.Extension.DeleteSelection2(0);
                doc.ClearSelection2(true);
            }
            catch { }
        }

        /// <summary>Resolve the edge selector to actual Edge objects.
        /// Named sides pick the longest straight edge lying at that extreme
        /// (top = max Y, bottom = min Y, left = min X, right = max X);
        /// anything else falls back to the list_edges index convention.</summary>
        private List<object> PickFlangeEdges(ModelDoc2 doc, Body2 body, string selector)
        {
            string rule = (selector ?? "top").Trim().ToLowerInvariant();
            var result = new List<object>();
            if (rule != "top" && rule != "bottom" && rule != "left" && rule != "right")
            {
                int n = SelectEdges(doc, body, rule);
                if (n == 0) return result;
                var selMgr = (SelectionMgr)doc.SelectionManager;
                for (int i = 1; i <= selMgr.GetSelectedObjectCount2(-1); i++)
                {
                    object o = selMgr.GetSelectedObject6(i, -1);
                    if (o is Edge) result.Add(o);
                }
                return result;
            }

            int axis = (rule == "left" || rule == "right") ? 0 : 1;
            bool wantMax = rule == "top" || rule == "right";
            double extreme = wantMax ? double.MinValue : double.MaxValue;
            var straight = new List<object[]>();
            foreach (object eo in (object[])body.GetEdges())
            {
                var edge = (Edge)eo;
                var curve = (Curve)edge.GetCurve();
                if (!curve.IsLine()) continue;
                object sv = edge.GetStartVertex(), ev = edge.GetEndVertex();
                if (sv == null || ev == null) continue;
                var s = (double[])((Vertex)sv).GetPoint();
                var e = (double[])((Vertex)ev).GetPoint();
                double dx = e[0] - s[0], dy = e[1] - s[1], dz = e[2] - s[2];
                double len = Math.Sqrt(dx * dx + dy * dy + dz * dz);
                double mid = (s[axis] + e[axis]) / 2;
                double midZ = (s[2] + e[2]) / 2;
                straight.Add(new object[] { edge, mid, len, midZ });
                extreme = wantMax ? Math.Max(extreme, mid) : Math.Min(extreme, mid);
            }

            // A sheet side has two equal-length boundary edges (one on each
            // face, z = 0 sketch side and z = +/-thickness outer side).
            // Break the tie deterministically toward the outer face
            // (largest |z|) instead of whichever GetEdges returns first,
            // so the flange direction does not depend on enumeration order.
            object best = null;
            double bestLen = -1, bestAbsZ = -1;
            foreach (var item in straight)
            {
                double len = (double)item[2], absZ = Math.Abs((double)item[3]);
                if (Math.Abs((double)item[1] - extreme) < 1e-6 &&
                    (len > bestLen + 1e-9 ||
                     (Math.Abs(len - bestLen) < 1e-9 && absZ > bestAbsZ)))
                {
                    best = item[0];
                    bestLen = len;
                    bestAbsZ = absZ;
                }
            }
            if (best != null)
            {
                doc.ClearSelection2(true);
                ((IEntity)best).Select4(false, null);
                result.Add(best);
            }
            return result;
        }



        // ---------- add_sketch_bend ----------

        /// <summary>Sketched bend along a straight line sketched on the
        /// outermost +Z face of the folded sheet. Line endpoints
        /// (x1,y1)-(x2,y2) in Front-plane mm; it should cross the flat
        /// region edge to edge. (fixed_x, fixed_y) is a point on the side
        /// that stays put. position: centerline (default; line = middle
        /// of bend) | material_inside | material_outside | bend_outside
        /// (BendPos 0/1/2/3 per official docs; only centerline is agreed
        /// by every implementation - verify others by flattening).
        /// reverse bends the other way (enforced via the feature
        /// definition, because InsertSheetMetal3dBend ignores FlipDir
        /// on SW2025/2026). Part must be folded, not flattened.</summary>
        private Dictionary<string, object> AddSketchBend(Dictionary<string, object> p)
        {
            double x1 = Get(p, "x1", -50), y1 = Get(p, "y1", 0);
            double x2 = Get(p, "x2", 50), y2 = Get(p, "y2", 0);
            double angle = Get(p, "angle", 90);
            double radius = Get(p, "bend_radius", 0);
            double fixedX = Get(p, "fixed_x", 0), fixedY = Get(p, "fixed_y", -20);
            bool reverse = GetBool(p, "reverse", false);
            string position = GetS(p, "position", "centerline").Trim().ToLowerInvariant();
            if (angle <= 0 || angle >= 180)
                throw new Exception("angle must be between 1 and 179 degrees.");
            if (Math.Abs(x2 - x1) < 1e-9 && Math.Abs(y2 - y1) < 1e-9)
                throw new Exception("Bend line endpoints must differ.");
            short bendPos;
            switch (position)
            {
                case "centerline": bendPos = 0; break;
                case "bend_outside": bendPos = 1; break;
                case "material_inside": bendPos = 2; break;
                case "material_outside": bendPos = 3; break;
                default: throw new Exception("position must be centerline, material_inside, " +
                    "material_outside or bend_outside (got '" + position + "').");
            }

            var doc = RequireDoc();
            return WithStill(doc, () =>
            {
                var flatPattern = FindFlatPattern(doc);
                if (flatPattern == null)
                    throw new Exception("No Flat-Pattern feature found - the active part " +
                        "is not a sheet-metal part (start with create_sheet_metal).");
                if (!flatPattern.IsSuppressed())
                    throw new Exception("Part is flattened - fold it back first " +
                        "(flatten_sheet_metal with flat=false), then add the bend.");
                var body = SolidBody(doc);
                var face = PlanarFace(body, 0, 0, 1);
                if (face == null) throw new Exception("No planar +Z face found to sketch the bend line on.");
                double volBefore = VolumeMm3(doc);

                doc.ClearSelection2(true);
                if (!((IEntity)face).Select4(false, null))
                    throw new Exception("Could not select the sheet face for the bend-line sketch.");
                var sk = doc.SketchManager;
                sk.InsertSketch(true);
                sk.CreateLine(Mm(x1), Mm(y1), 0, Mm(x2), Mm(y2), 0);
                doc.ClearSelection2(true);
                sk.InsertSketch(true);
                var sketch = LastSketch(doc);
                if (sketch == null)
                    throw new Exception("Bend-line sketch was not created.");

                // Bend allowance: null = parent sheet allowance (proven
                // SW2025/2026); non-null K=0.5 only as last fallback,
                // since null returned null on SW2018 (ajisaacs). Passing
                // K=0.5 first could override a sheet made with another K.
                var allowance = (CustomBendAllowance)doc.FeatureManager.CreateCustomBendAllowance();
                if (allowance != null)
                {
                    allowance.Type = (int)swBendAllowanceTypes_e.swBendAllowanceKFactor;
                    allowance.KFactor = 0.5;
                }
                double thicknessMm = SheetThicknessMm(body);
                bool useDefaultRadius = radius <= 0;
                double radiusM = useDefaultRadius ? 0 : Mm(radius);

                Feature feat = null;
                var tried = new List<string>();
                // Fixed-face pick point decides which side stays; try the
                // sheet-face heights, then plain entity append as fallback.
                double[] zCandidates = { Mm(thicknessMm), 0, -Mm(thicknessMm) };
                for (int attempt = 0; attempt <= zCandidates.Length && feat == null; attempt++)
                {
                    doc.ClearSelection2(true);
                    sketch.Select2(false, 0);
                    bool picked;
                    if (attempt < zCandidates.Length)
                        picked = doc.Extension.SelectByID2("", "FACE",
                            Mm(fixedX), Mm(fixedY), zCandidates[attempt],
                            true, 0, null, 0);
                    else
                        picked = ((IEntity)face).Select4(true, null);
                    if (!picked)
                    {
                        tried.Add("attempt " + attempt + ": fixed face not picked");
                        continue;
                    }
                    feat = doc.FeatureManager.InsertSheetMetal3dBend(
                        angle * Math.PI / 180.0, useDefaultRadius, radiusM,
                        reverse, bendPos,
                        attempt == zCandidates.Length ? allowance : null) as Feature;
                    if (feat == null)
                        tried.Add("attempt " + attempt + ": InsertSheetMetal3dBend returned null");
                }
                if (feat == null)
                {
                    DeleteFeatureQuiet(doc, sketch);
                    throw new Exception("Sketched bend failed on all attempts (" +
                        string.Join("; ", tried.ToArray()) + "). Check the line crosses " +
                        "a flat region and the fixed point is on the sheet. Part unchanged.");
                }
                // FlipDir is ignored on SW2025/2026: enforce direction.
                string dirNote = "direction as inserted";
                var def = feat.GetDefinition() as ISketchedBendFeatureData;
                if (def != null && def.AccessSelections(doc, null))
                {
                    bool was = def.ReverseDirection;
                    if (was != reverse)
                    {
                        def.ReverseDirection = reverse;
                        bool mod = feat.ModifyDefinition(def, doc, null);
                        if (!mod) def.ReleaseSelectionAccess();
                        dirNote = string.Format("ReverseDirection {0}->{1} modify={2}", was, reverse, mod);
                    }
                    else { def.ReleaseSelectionAccess(); dirNote = "ReverseDirection already " + was; }
                }
                doc.EditRebuild3();
                doc.ClearSelection2(true);
                var res = FinishFeature(doc, feat, string.Format(
                    "Sketched bend {0} deg along ({1},{2})-({3},{4}), position={5}, reverse={6} ({7})",
                    angle, x1, y1, x2, y2, position, reverse, dirNote));
                var data = res["data"] as Dictionary<string, object>;
                if (data != null && volBefore > 0)
                    data["volume_before_mm3"] = Math.Round(volBefore, 3);
                return res;
            });
        }

        // ---------- cut_sheet_metal ----------

        /// <summary>Normal cut through the sheet: rectangle or circle
        /// profile sketched on the Front Plane (the base-sheet plane),
        /// centre at (x, y) mm, cut through all with the sheet-metal
        /// NormalCut option so walls stay normal to the sheet.
        /// shape: "rectangle" (width x height) | "circle" (diameter).</summary>
        private Dictionary<string, object> CutSheetMetal(Dictionary<string, object> p)
        {
            string shape = GetS(p, "shape", "rectangle").Trim().ToLowerInvariant();
            double x = Get(p, "x", 0), y = Get(p, "y", 0);
            double width = Get(p, "width", 20), height = Get(p, "height", 10);
            double diameter = Get(p, "diameter", 10);
            if (shape != "rectangle" && shape != "circle")
                throw new Exception("shape must be rectangle or circle (got '" + shape + "').");
            if (shape == "rectangle" && (width <= 0 || height <= 0))
                throw new Exception("width and height must be positive (mm).");
            if (shape == "circle" && diameter <= 0)
                throw new Exception("diameter must be positive (mm).");

            var doc = RequireDoc();
            return WithStill(doc, () =>
            {
                if (FindFlatPattern(doc) == null)
                    throw new Exception("No Flat-Pattern feature found - the active part " +
                        "is not a sheet-metal part (start with create_sheet_metal).");
                double volBefore = VolumeMm3(doc);
                SelectDatumPlane(doc, "Front Plane");
                var sk = doc.SketchManager;
                sk.InsertSketch(true);
                if (shape == "rectangle")
                    sk.CreateCenterRectangle(Mm(x), Mm(y), 0, Mm(x + width / 2), Mm(y + height / 2), 0);
                else
                    sk.CreateCircleByRadius(Mm(x), Mm(y), 0, Mm(diameter / 2));
                doc.ClearSelection2(true);
                sk.InsertSketch(true);
                var profile = LastSketch(doc);

                Feature feat = null;
                foreach (bool reverse in new[] { false, true })
                {
                    feat = TrySheetCut(doc, reverse);
                    if (feat != null) break;
                    // Re-select the profile before retrying the other way.
                    doc.ClearSelection2(true);
                    if (profile != null) ((IEntity)profile).Select4(false, null);
                }
                if (feat == null)
                {
                    if (profile != null) DeleteFeatureQuiet(doc, profile);
                    throw new Exception("Sheet-metal cut failed - is the profile inside " +
                        "the sheet (Front-plane coordinates, mm)? Part left unchanged.");
                }
                doc.EditRebuild3();
                doc.ClearSelection2(true);
                double area = shape == "rectangle" ? width * height
                    : Math.PI * diameter * diameter / 4.0;
                var res = FinishFeature(doc, feat, string.Format(
                    "Sheet-metal normal cut: {0} at ({1},{2}) through the sheet",
                    shape == "rectangle"
                        ? string.Format("rectangle {0}x{1} mm", width, height)
                        : string.Format("circle d={0} mm", diameter), x, y));
                var data = res["data"] as Dictionary<string, object>;
                if (data != null)
                {
                    data["profile_area_mm2"] = Math.Round(area, 3);
                    if (volBefore > 0) data["volume_before_mm3"] = Math.Round(volBefore, 3);
                }
                return res;
            });
        }

        /// <summary>FeatureCut4 through-all with NormalCut=true (same call
        /// shape as TryCutOpenSketch, which compiled and runs live).</summary>
        private Feature TrySheetCut(ModelDoc2 doc, bool reverse)
        {
            var feat = doc.FeatureManager.FeatureCut4(
                true, false, reverse,
                (int)swEndConditions_e.swEndCondThroughAll,
                (int)swEndConditions_e.swEndCondBlind,
                0, 0, false, false, false, false, 0, 0,
                false, false, false, false,
                true,               // NormalCut (sheet metal)
                true, true,         // UseFeatScope, UseAutoSelect
                false, false, false,
                0, 0, false, false);
            return (Feature)feat;
        }

        private double VolumeMm3(ModelDoc2 doc)
        {
            var m = MassInfo(doc);
            return m.ContainsKey("volume_mm3") ? (double)m["volume_mm3"] : 0;
        }

        private static Feature FindFlatPattern(ModelDoc2 doc)
        {
            var feat = (Feature)doc.FirstFeature();
            while (feat != null)
            {
                if (feat.GetTypeName2() == "FlatPattern" ||
                    feat.Name.StartsWith("Flat-Pattern")) return feat;
                feat = (Feature)feat.GetNextFeature();
            }
            return null;
        }

        // ---------- export_flat_pattern ----------

        /// <summary>Export the flat pattern (geometry + bend lines) to
        /// DXF/DWG via IPartDoc.ExportToDWG2 with the sheet-metal action
        /// (call shape from the CodeStack flat-pattern macro: select the
        /// Flat-Pattern feature, options 1=geometry | 4=bend lines).
        /// The part must be saved first (ExportToDWG2 needs its path).
        /// Refuses to overwrite unless overwrite=true. The folded/flat
        /// state is not changed. Bend lines land on the same layer as
        /// cut geometry unless map_file (a SOLIDWORKS DXF mapping file
        /// mapping bend lines to their own layer) is given; then the
        /// Custom Map preferences are set for this export only and the
        /// user's previous values are restored afterwards.</summary>
        private Dictionary<string, object> ExportFlatPattern(Dictionary<string, object> p)
        {
            string path = GetS(p, "path", "").Trim();
            string format = GetS(p, "format", "").Trim().ToLowerInvariant();
            string mapFile = GetS(p, "map_file", "").Trim();
            if (path.Length == 0)
                throw new Exception("path is required (full output path, .dxf or .dwg).");
            string ext = Path.GetExtension(path).ToLowerInvariant();
            if (format.Length > 0)
            {
                if (format != "dxf" && format != "dwg")
                    throw new Exception("format must be dxf or dwg (got '" + format + "').");
                if (ext != "." + format)
                    path = Path.ChangeExtension(path, format);
                ext = "." + format;
            }
            if (ext != ".dxf" && ext != ".dwg")
                throw new Exception("path must end in .dxf or .dwg (got '" + path + "').");
            if (File.Exists(path) && !GetBool(p, "overwrite", false))
                throw new Exception("'" + path + "' already exists. Call again with " +
                    "overwrite=true if replacing it is intended.");

            var doc = RequireDoc();
            return WithStill(doc, () =>
            {
                var part = doc as PartDoc;
                if (part == null)
                    throw new Exception("export_flat_pattern needs an active part document.");
                var flatPattern = FindFlatPattern(doc);
                if (flatPattern == null)
                    throw new Exception("No Flat-Pattern feature found - the active part " +
                        "is not a sheet-metal part (start with create_sheet_metal).");
                string modelPath = doc.GetPathName();
                if (string.IsNullOrEmpty(modelPath))
                    throw new Exception("Save the part first (save_as) - flat-pattern " +
                        "export needs the part's file path.");
                string dir = Path.GetDirectoryName(Path.GetFullPath(path));
                if (!Directory.Exists(dir)) Directory.CreateDirectory(dir);

                if (mapFile.Length > 0 && !File.Exists(mapFile))
                    throw new Exception("map_file not found: '" + mapFile + "'.");
                doc.ClearSelection2(true);
                if (!flatPattern.Select2(false, -1))
                    throw new Exception("Could not select the Flat-Pattern feature for export.");
                int opts = 1 | 4; // geometry | bend lines (CodeStack macro values)
                bool ok;
                if (mapFile.Length == 0)
                {
                    ok = part.ExportToDWG2(path, modelPath,
                        (int)swExportToDWG_e.swExportToDWG_ExportSheetMetal,
                        true, null, false, false, opts, null);
                }
                else
                {
                    // Proven pattern (CADmunity PDM add-in + official DXF
                    // example enums): set Custom Map preferences, export,
                    // restore the user's previous values in finally.
                    bool oldMap = _sw.GetUserPreferenceToggle(
                        (int)swUserPreferenceToggle_e.swDxfMapping);
                    bool oldDontShow = _sw.GetUserPreferenceToggle(
                        (int)swUserPreferenceToggle_e.swDXFDontShowMap);
                    string oldFiles = _sw.GetUserPreferenceStringListValue(
                        (int)swUserPreferenceStringListValue_e.swDxfMappingFiles);
                    int oldIndex = _sw.GetUserPreferenceIntegerValue(
                        (int)swUserPreferenceIntegerValue_e.swDxfMappingFileIndex);
                    try
                    {
                        _sw.SetUserPreferenceToggle(
                            (int)swUserPreferenceToggle_e.swDxfMapping, true);
                        _sw.SetUserPreferenceToggle(
                            (int)swUserPreferenceToggle_e.swDXFDontShowMap, true);
                        _sw.SetUserPreferenceStringListValue(
                            (int)swUserPreferenceStringListValue_e.swDxfMappingFiles, mapFile);
                        _sw.SetUserPreferenceIntegerValue(
                            (int)swUserPreferenceIntegerValue_e.swDxfMappingFileIndex, 0);
                        ok = part.ExportToDWG2(path, modelPath,
                            (int)swExportToDWG_e.swExportToDWG_ExportSheetMetal,
                            true, null, false, false, opts, null);
                    }
                    finally
                    {
                        _sw.SetUserPreferenceToggle(
                            (int)swUserPreferenceToggle_e.swDxfMapping, oldMap);
                        _sw.SetUserPreferenceToggle(
                            (int)swUserPreferenceToggle_e.swDXFDontShowMap, oldDontShow);
                        _sw.SetUserPreferenceStringListValue(
                            (int)swUserPreferenceStringListValue_e.swDxfMappingFiles,
                            oldFiles ?? "");
                        _sw.SetUserPreferenceIntegerValue(
                            (int)swUserPreferenceIntegerValue_e.swDxfMappingFileIndex, oldIndex);
                    }
                }
                doc.ClearSelection2(true);
                if (!ok || !File.Exists(path))
                    throw new Exception("Flat-pattern export failed for '" + path + "'.");
                long size = new FileInfo(path).Length;
                if (size == 0)
                    throw new Exception("Flat-pattern export produced an empty file: '" + path + "'.");
                return Ok("Flat pattern exported to " + path,
                    new Dictionary<string, object>
                    {
                        { "path", path }, { "format", ext.Substring(1) },
                        { "size_bytes", size },
                        { "feature", flatPattern.Name },
                        { "measured", MassInfo(doc) }
                    });
            });
        }

        // ---------- add_hem ----------

        /// <summary>Hem (folded-back edge) on one straight boundary edge.
        /// edge: top/bottom/left/right or list_edges index (one per call).
        /// hem_type: closed (default) | open | teardrop | rolled.
        /// length mm (closed/open), gap mm (open), angle deg +
        /// radius mm (teardrop/rolled; defaults 200 deg / 1 mm - 270 deg
        /// teardrop is known to fail). position: inside (default, keeps
        /// overall size) | outside. reverse flips the fold side.
        /// Creation = InsertSheetMetalHem2 on the pre-selected edge, no
        /// profile sketch (official example; chrisncm17 SW2026 shape).
        /// Silent null on failure is checked and reported.</summary>
        private Dictionary<string, object> AddHem(Dictionary<string, object> p)
        {
            string edgeSel = GetS(p, "edge", "top");
            string hemType = GetS(p, "hem_type", "closed").Trim().ToLowerInvariant();
            double length = Get(p, "length", 10);
            double gap = Get(p, "gap", 0);
            double angle = Get(p, "angle", 200);
            double radius = Get(p, "radius", 1);
            string position = GetS(p, "position", "inside").Trim().ToLowerInvariant();
            bool reverse = GetBool(p, "reverse", false);
            int type;
            switch (hemType)
            {
                case "closed": type = (int)swHemTypes_e.swHemTypeClosed; break;
                case "open": type = (int)swHemTypes_e.swHemTypeOpen; break;
                case "teardrop": type = (int)swHemTypes_e.swHemTypeTearDrop; break;
                case "rolled": type = (int)swHemTypes_e.swHemTypeRolled; break;
                default: throw new Exception("hem_type must be closed, open, teardrop " +
                    "or rolled (got '" + hemType + "').");
            }
            int pos;
            if (position == "inside") pos = (int)swHemPositionTypes_e.swHemPositionTypeInside;
            else if (position == "outside") pos = (int)swHemPositionTypes_e.swHemPositionTypeOutside;
            else throw new Exception("position must be inside or outside (got '" + position + "').");
            if ((hemType == "closed" || hemType == "open") && length <= 0)
                throw new Exception("length must be positive (mm) for closed/open hem.");
            if (gap < 0) throw new Exception("gap cannot be negative (mm).");
            if ((hemType == "teardrop" || hemType == "rolled") &&
                (angle <= 0 || angle >= 360 || radius <= 0))
                throw new Exception("teardrop/rolled need angle 1..359 deg and radius > 0 mm.");

            var doc = RequireDoc();
            return WithStill(doc, () =>
            {
                var flatPattern = FindFlatPattern(doc);
                if (flatPattern == null)
                    throw new Exception("No Flat-Pattern feature found - the active part " +
                        "is not a sheet-metal part (start with create_sheet_metal).");
                if (!flatPattern.IsSuppressed())
                    throw new Exception("Part is flattened - fold it back first " +
                        "(flatten_sheet_metal with flat=false), then add the hem.");
                var body = SolidBody(doc);
                var edges = PickFlangeEdges(doc, body, edgeSel);
                if (edges.Count == 0)
                    throw new Exception("No sheet edge matched selector '" + edgeSel +
                        "'. Use top/bottom/left/right or an index from list_edges.");
                if (edges.Count > 1)
                    throw new Exception("add_hem takes one edge per call (selector '" +
                        edgeSel + "' matched " + edges.Count + "). Call it once per edge.");
                double volBefore = VolumeMm3(doc);
                string tree = TreeDiag(doc);
                var tried = new List<string>();

                // Variant 1: default relief, parent bend allowance (null).
                // Variant 2: chrisncm17 SW2026 tail (relief ratio on,
                // 0.001 width/depth). Variant 3: obsolete InsertSheetMetalHem.
                for (int variant = 1; variant <= 3; variant++)
                {
                    Feature feat = null;
                    try
                    {
                        // Re-pick: a failed variant may invalidate the
                        // edge entity captured before the loop.
                        var fresh = PickFlangeEdges(doc, SolidBody(doc), edgeSel);
                        if (fresh.Count != 1)
                        {
                            tried.Add("variant " + variant + ": edge re-pick failed");
                            continue;
                        }
                        doc.ClearSelection2(true);
                        if (!((IEntity)fresh[0]).Select4(false, null))
                        {
                            tried.Add("variant " + variant + ": edge select failed");
                            continue;
                        }
                        double dLen = Mm(length), dGap = Mm(gap);
                        double dAng = angle * Math.PI / 180.0, dRad = Mm(radius);
                        if (variant == 1)
                            feat = doc.FeatureManager.InsertSheetMetalHem2(
                                type, pos, reverse, dLen, dGap, dAng, dRad, 0,
                                null, true, 0, 0, false, 0.5, 0, 0) as Feature;
                        else if (variant == 2)
                            feat = doc.FeatureManager.InsertSheetMetalHem2(
                                type, pos, reverse, dLen, dGap, dAng, dRad, 0,
                                null, true, 0, 0, true, 0.5, 0.001, 0.001) as Feature;
                        else
                            feat = doc.FeatureManager.InsertSheetMetalHem(
                                type, pos, reverse, dLen, dGap, dAng, dRad, 0,
                                null) as Feature;
                    }
                    catch (Exception ex)
                    {
                        tried.Add("variant " + variant + ": " + ex.Message);
                    }
                    if (feat == null)
                    {
                        if (tried.Count < variant)
                            tried.Add("variant " + variant + ": returned null");
                        continue;
                    }
                    doc.EditRebuild3();
                    doc.ClearSelection2(true);
                    double volAfter = VolumeMm3(doc);
                    if (volBefore > 0 && volAfter <= volBefore + 0.001)
                    {
                        // Feature object exists but added no material:
                        // broken hem, not a success. Remove and retry.
                        DeleteFeatureQuiet(doc, feat);
                        tried.Add("variant " + variant +
                            ": feature created but volume unchanged (" +
                            Math.Round(volAfter, 3) + " mm3), removed");
                        continue;
                    }
                    var res = FinishFeature(doc, feat, string.Format(
                        "Hem ({0}) on '{1}' edge, length {2} mm, position={3}, reverse={4} (variant {5})",
                        hemType, edgeSel, length, position, reverse, variant));
                    var data = res["data"] as Dictionary<string, object>;
                    if (data != null && volBefore > 0)
                        data["volume_before_mm3"] = Math.Round(volBefore, 3);
                    return res;
                }
                doc.ClearSelection2(true);
                throw new Exception(string.Format(
                    "Hem failed on all variants. edge='{0}' type={1} length={2}mm " +
                    "position={3} reverse={4} tree=[{5}]. Tried: {6}. Part unchanged.",
                    edgeSel, hemType, length, position, reverse, tree,
                    string.Join("; ", tried.ToArray())));
            });
        }

        // ---------- add_jog ----------

        /// <summary>Jog (step offset) along a straight line sketched on
        /// the outermost +Z face, like add_sketch_bend: line
        /// (x1,y1)-(x2,y2) Front-plane mm, (fixed_x,fixed_y) on the side
        /// that stays put, offset = step height mm, angle deg (default
        /// 90), bend_radius mm (default = sheet thickness estimate).
        /// Native route: IModelDoc2.InsertSheetMetalJog (Angle in
        /// DEGREES per official help; returns void, so success is
        /// verified by feature-tree diff + measured volume). Selection
        /// preconditions are undocumented and some projects report the
        /// native jog failing via API, so several selection variants
        /// are tried and every outcome is reported - no false success.
        /// position: centerline (default) | material_inside |
        /// material_outside | bend_outside. dimension_position:
        /// inside | outside (default) | overall.</summary>
        private Dictionary<string, object> AddJog(Dictionary<string, object> p)
        {
            double x1 = Get(p, "x1", -50), y1 = Get(p, "y1", 0);
            double x2 = Get(p, "x2", 50), y2 = Get(p, "y2", 0);
            double offset = Get(p, "offset", 10);
            double angle = Get(p, "angle", 90);
            double radius = Get(p, "bend_radius", 0);
            double fixedX = Get(p, "fixed_x", 0), fixedY = Get(p, "fixed_y", -20);
            bool reverse = GetBool(p, "reverse", false);
            string position = GetS(p, "position", "centerline").Trim().ToLowerInvariant();
            string dimPos = GetS(p, "dimension_position", "outside").Trim().ToLowerInvariant();
            if (offset <= 0) throw new Exception("offset must be positive (mm).");
            if (angle <= 0 || angle >= 180)
                throw new Exception("angle must be between 1 and 179 degrees.");
            if (Math.Abs(x2 - x1) < 1e-9 && Math.Abs(y2 - y1) < 1e-9)
                throw new Exception("Jog line endpoints must differ.");
            short bendPos;
            switch (position)
            {
                case "centerline":
                    bendPos = (short)swJogPositionType_e.swJogPositionBendCenterline; break;
                case "material_inside":
                    bendPos = (short)swJogPositionType_e.swJogPositionMaterialInside; break;
                case "material_outside":
                    bendPos = (short)swJogPositionType_e.swJogPositionMaterialOutside; break;
                case "bend_outside":
                    bendPos = (short)swJogPositionType_e.swJogPositionBendOutside; break;
                default: throw new Exception("position must be centerline, material_inside, " +
                    "material_outside or bend_outside (got '" + position + "').");
            }
            short dim;
            switch (dimPos)
            {
                case "inside":
                    dim = (short)swJogDimensionPositionType_e.swJogDimensionPositionInsideOffset; break;
                case "outside":
                    dim = (short)swJogDimensionPositionType_e.swJogDimensionPositionOutsideOffset; break;
                case "overall":
                    dim = (short)swJogDimensionPositionType_e.swJogDimensionPositionOverallPosition; break;
                default: throw new Exception("dimension_position must be inside, outside " +
                    "or overall (got '" + dimPos + "').");
            }

            var doc = RequireDoc();
            return WithStill(doc, () =>
            {
                var flatPattern = FindFlatPattern(doc);
                if (flatPattern == null)
                    throw new Exception("No Flat-Pattern feature found - the active part " +
                        "is not a sheet-metal part (start with create_sheet_metal).");
                if (!flatPattern.IsSuppressed())
                    throw new Exception("Part is flattened - fold it back first " +
                        "(flatten_sheet_metal with flat=false), then add the jog.");
                var body = SolidBody(doc);
                var face = PlanarFace(body, 0, 0, 1);
                if (face == null) throw new Exception("No planar +Z face found to sketch the jog line on.");
                double thicknessMm = SheetThicknessMm(body);
                double radiusMm = radius > 0 ? radius
                    : (thicknessMm > 0 ? thicknessMm : 2);
                double volBefore = VolumeMm3(doc);

                doc.ClearSelection2(true);
                if (!((IEntity)face).Select4(false, null))
                    throw new Exception("Could not select the sheet face for the jog-line sketch.");
                var namesBeforeSketch = FeatureNames(doc);
                var sk = doc.SketchManager;
                sk.InsertSketch(true);
                var line = sk.CreateLine(Mm(x1), Mm(y1), 0, Mm(x2), Mm(y2), 0);
                doc.ClearSelection2(true);
                sk.InsertSketch(true);
                var sketch = LastSketch(doc);
                if (line == null || sketch == null ||
                    namesBeforeSketch.Contains(sketch.Name))
                    throw new Exception("Jog-line sketch was not created.");

                var tried = new List<string>();
                // Selection variants (undocumented preconditions):
                // 1 sketch + fixed face pick z=+thickness; 2 sketch +
                // face entity; 3 fixed face pick only; 4 sketch only;
                // 5/6 sketch + fixed face pick z=0 / z=-thickness
                // (sheet-face height depends on thicken direction, as
                // in add_sketch_bend's proven z candidates).
                for (int variant = 1; variant <= 6; variant++)
                {
                    var before = FeatureNames(doc);
                    try
                    {
                        doc.ClearSelection2(true);
                        if (variant != 3)
                            sketch.Select2(false, 0);
                        bool picked = true;
                        if (variant == 1 || variant == 3 || variant >= 5)
                        {
                            double pickZ = variant == 5 ? 0
                                : variant == 6 ? -Mm(thicknessMm)
                                : Mm(thicknessMm);
                            picked = doc.Extension.SelectByID2("", "FACE",
                                Mm(fixedX), Mm(fixedY), pickZ,
                                variant != 3, 0, null, 0);
                        }
                        else if (variant == 2)
                            picked = ((IEntity)face).Select4(true, null);
                        if (!picked)
                        {
                            tried.Add("variant " + variant + ": fixed face not picked");
                            continue;
                        }
                        doc.InsertSheetMetalJog(angle, Mm(radiusMm), Mm(offset),
                            reverse, false, dim, bendPos);
                        doc.EditRebuild3();
                        var added = NewFeatures(doc, before);
                        Feature jog = null;
                        foreach (var f in added)
                            if (f.GetTypeName2().IndexOf("Jog",
                                StringComparison.OrdinalIgnoreCase) >= 0) jog = f;
                        if (jog == null && added.Count > 0)
                        {
                            // Something else appeared - not a jog.
                            // Remove it so the next variant starts
                            // clean; never report it as success.
                            foreach (var f in added) DeleteFeatureQuiet(doc, f);
                            tried.Add("variant " + variant +
                                ": non-jog feature appeared and was removed");
                            continue;
                        }
                        if (jog != null)
                        {
                            doc.ClearSelection2(true);
                            var res = FinishFeature(doc, jog, string.Format(
                                "Jog offset {0} mm at {1} deg along ({2},{3})-({4},{5}), " +
                                "position={6}, dimension_position={7}, reverse={8} (variant {9})",
                                offset, angle, x1, y1, x2, y2, position, dimPos,
                                reverse, variant));
                            var data = res["data"] as Dictionary<string, object>;
                            if (data != null && volBefore > 0)
                                data["volume_before_mm3"] = Math.Round(volBefore, 3);
                            return res;
                        }
                        tried.Add("variant " + variant + ": no new feature appeared");
                    }
                    catch (Exception ex)
                    {
                        tried.Add("variant " + variant + ": " + ex.Message);
                    }
                }
                DeleteFeatureQuiet(doc, sketch);
                doc.ClearSelection2(true);
                throw new Exception("Jog failed on all selection variants (" +
                    string.Join("; ", tried.ToArray()) + "). The native jog API " +
                    "is undocumented and reported unreliable; check the line crosses " +
                    "a flat region and the fixed point is on the sheet. Part unchanged.");
            });
        }

        private static List<string> FeatureNames(ModelDoc2 doc)
        {
            var names = new List<string>();
            var feat = (Feature)doc.FirstFeature();
            while (feat != null)
            {
                names.Add(feat.Name);
                feat = (Feature)feat.GetNextFeature();
            }
            return names;
        }

        private static List<Feature> NewFeatures(ModelDoc2 doc, List<string> before)
        {
            var added = new List<Feature>();
            var feat = (Feature)doc.FirstFeature();
            while (feat != null)
            {
                if (!before.Contains(feat.Name)) added.Add(feat);
                feat = (Feature)feat.GetNextFeature();
            }
            return added;
        }

        // ---------- flatten_sheet_metal ----------

        /// <summary>Flatten the sheet-metal part (unsuppress Flat-Pattern)
        /// or fold it back (flat=false), then report the measured blank
        /// size. Fold back before adding more features.</summary>
        private Dictionary<string, object> FlattenSheetMetal(Dictionary<string, object> p)
        {
            bool flat = GetBool(p, "flat", true);
            var doc = RequireDoc();
            return WithStill(doc, () =>
            {
                Feature flatPattern = null;
                var feat = (Feature)doc.FirstFeature();
                while (feat != null)
                {
                    if (feat.GetTypeName2() == "FlatPattern" ||
                        feat.Name.StartsWith("Flat-Pattern")) { flatPattern = feat; break; }
                    feat = (Feature)feat.GetNextFeature();
                }
                if (flatPattern == null)
                    throw new Exception("No Flat-Pattern feature found - the active part " +
                        "is not a sheet-metal part (start with create_sheet_metal).");

                // Same suppression call as suppress_feature/unsuppress_feature:
                // swFeatureSuppressionAction_e 0 = suppress,
                // 2 = unsuppress with dependents.
                bool already = flat ? !flatPattern.IsSuppressed()
                                    : flatPattern.IsSuppressed();
                bool ok = already || flatPattern.SetSuppression2(flat ? 2 : 0,
                    (int)swInConfigurationOpts_e.swThisConfiguration, null);
                if (!ok)
                    throw new Exception((flat ? "Flatten" : "Fold back") +
                        " failed - SolidWorks refused to " +
                        (flat ? "unsuppress" : "suppress") + " '" + flatPattern.Name + "'.");
                doc.ForceRebuild3(false);

                var data = new Dictionary<string, object>
                {
                    { "feature", flatPattern.Name },
                    { "flat", flat },
                    { "measured", MassInfo(doc) }
                };
                return Ok(flat
                    ? "Sheet metal flattened - bounding_box_mm is the blank to cut"
                    : "Sheet metal folded back", data);
            });
        }
    }
}
