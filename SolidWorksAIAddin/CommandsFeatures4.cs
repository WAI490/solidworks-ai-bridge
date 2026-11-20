// CommandsFeatures4.cs - batch 2C of the hjbaard/solidworks-mcp port:
// Hole Wizard holes, modelled threads and text on a face.
//
// Semantics mirror hjbaard/solidworks-mcp (MIT, see NOTICE.md); the C#
// call shapes follow soheil-mp's live-verified C# recipes (also MIT):
// HoleWizard5 takes its EndType as a short and a through hole needs
// swEndCondThroughAllBoth (9) - plain ThroughAll (1) returns nothing;
// the thread feature is CreateDefinition(87) cast to IThreadFeatureData
// with Type "Metric Tap"/"Metric Die". ISO size tables (273 clearances,
// 4762 counterbores, 10642 countersinks, coarse pitches) are the standard
// values both projects verified against SolidWorks' own tables.
// No code was copied; the logic is re-implemented here.

using System;
using System.Collections.Generic;
using System.Text.RegularExpressions;
using SolidWorks.Interop.sldworks;
using SolidWorks.Interop.swconst;

namespace SolidWorksAIAddin
{
    public partial class Commands
    {
        private Dictionary<string, object> ExecutePorted4(string action, Dictionary<string, object> p)
        {
            switch (action)
            {
                case "add_hole_wizard":  return AddHoleWizard(p);
                case "add_thread":       return AddThread(p);
                case "add_text_on_face": return AddTextOnFace(p);
                default: return ExecutePorted5(action, p);
            }
        }

        // ---------- shared helpers ----------

        private static List<Edge> BodyEdges(Body2 body)
        {
            var list = new List<Edge>();
            object raw = body != null ? body.GetEdges() : null;
            if (raw == null) return list;
            var arr = raw as object[];
            if (arr != null) { foreach (var o in arr) if (o is Edge) list.Add((Edge)o); return list; }
            if (raw is Edge) list.Add((Edge)raw);
            return list;
        }

        /// <summary>Circular edges whose centre is at (x, y, z) mm
        /// (within 0.1 mm), each with its radius in mm.</summary>
        private List<KeyValuePair<Edge, double>> CircularEdgesAt(ModelDoc2 doc, double x, double y, double z)
        {
            var found = new List<KeyValuePair<Edge, double>>();
            var body = SolidBody(doc);
            if (body == null) return found;
            foreach (var edge in BodyEdges(body))
            {
                Curve curve;
                try { curve = (Curve)edge.GetCurve(); } catch { continue; }
                if (curve == null || !curve.IsCircle()) continue;
                var cp = (double[])curve.CircleParams; // centre xyz, axis xyz, radius (m)
                double cx = cp[0] * 1000.0, cy = cp[1] * 1000.0, cz = cp[2] * 1000.0;
                double dx = cx - x, dy = cy - y, dz = cz - z;
                if (Math.Sqrt(dx * dx + dy * dy + dz * dz) < 0.1)
                    found.Add(new KeyValuePair<Edge, double>(edge, cp[6] * 1000.0));
            }
            return found;
        }

        private static string FmtNum(double v)
        {
            return v.ToString("0.###", System.Globalization.CultureInfo.InvariantCulture);
        }

        /// <summary>Pitches keep at least one decimal: the thread profile
        /// library names its sizes "M6x1.0", never "M6x1".</summary>
        private static string FmtPitch(double v)
        {
            return v.ToString("0.0##", System.Globalization.CultureInfo.InvariantCulture);
        }

        /// <summary>"M10x1.5" / "M6" -> (major, pitch or 0 when absent).</summary>
        private static void ParseMetric(string size, out double major, out double pitch)
        {
            major = 0; pitch = 0;
            var m = Regex.Match((size ?? "").Trim(),
                @"^M\s*(\d+(?:\.\d+)?)\s*(?:[xX]\s*(\d+(?:\.\d+)?))?$");
            if (!m.Success)
                throw new Exception("Unknown metric size '" + size + "'. Use ISO notation like 'M6' or 'M10x1.5'.");
            major = double.Parse(m.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture);
            if (m.Groups[2].Success)
                pitch = double.Parse(m.Groups[2].Value, System.Globalization.CultureInfo.InvariantCulture);
        }

        private static double CoarsePitch(double major)
        {
            var table = new Dictionary<double, double>
            {
                { 1.6, 0.35 }, { 2, 0.4 }, { 2.5, 0.45 }, { 3, 0.5 }, { 3.5, 0.6 },
                { 4, 0.7 }, { 5, 0.8 }, { 6, 1.0 }, { 8, 1.25 }, { 10, 1.5 },
                { 12, 1.75 }, { 14, 2.0 }, { 16, 2.0 }, { 18, 2.5 }, { 20, 2.5 },
                { 22, 2.5 }, { 24, 3.0 }, { 27, 3.0 }, { 30, 3.5 }, { 33, 3.5 }, { 36, 4.0 },
            };
            double p;
            if (!table.TryGetValue(major, out p))
                throw new Exception("No ISO coarse pitch known for M" + FmtNum(major) + "; give the pitch explicitly, e.g. 'M" + FmtNum(major) + "x1.5'.");
            return p;
        }

        /// <summary>ISO basic minor diameter D1 = D - 1.08253 * P (ISO 724).</summary>
        private static double ThreadMinor(double d, double p)
        {
            return d - 5.0 * Math.Sqrt(3.0) / 8.0 * p;
        }

        // ---------- add_thread ----------

        private Dictionary<string, object> AddThread(Dictionary<string, object> p)
        {
            string size = GetS(p, "size");
            double major, pitch;
            ParseMetric(size, out major, out pitch);
            if (pitch <= 0) pitch = CoarsePitch(major);
            string sizeStr = "M" + FmtNum(major) + "x" + FmtPitch(pitch);
            double length = Get(p, "length", 10);
            if (length <= 0) throw new Exception("length must be > 0.");
            bool internal_ = GetBool(p, "internal", false);
            double x = Get(p, "x", 0), y = Get(p, "y", 0), z = Get(p, "z", 0);
            var doc = RequireDoc();
            return WithStill(doc, () =>
            {
                var info = ThreadCore(doc, sizeStr, major, pitch, x, y, z, length, internal_,
                                      GetBool(p, "left_handed", false), p, out Feature feat);
                var res = FinishFeature(doc, feat, string.Format(
                    "{0} thread {1}, length {2} mm at ({3}, {4}, {5})",
                    internal_ ? "Internal" : "External", sizeStr, length, x, y, z));
                res["thread"] = info;
                return res;
            });
        }

        /// <summary>Cut a real ISO metric thread with the Thread feature,
        /// starting at the circular edge centred on (x, y, z).</summary>
        private Dictionary<string, object> ThreadCore(ModelDoc2 doc, string sizeStr, double major, double pitch,
            double x, double y, double z, double length, bool internal_, bool leftHanded,
            Dictionary<string, object> p, out Feature feat)
        {
            feat = null;
            double minor = ThreadMinor(major, pitch);
            double needed = internal_ ? minor : major;
            string what = internal_ ? "hole" : "rod";
            var edges = CircularEdgesAt(doc, x, y, z);
            if (edges.Count == 0)
                throw new Exception(string.Format(
                    "No circular edge centred on ({0}, {1}, {2}) mm. Give the centre of the {3}'s edge on the face where the thread starts.",
                    x, y, z, what));
            Edge best = null; double bestErr = double.MaxValue, bestDia = 0;
            foreach (var kv in edges)
            {
                double err = Math.Abs(2 * kv.Value - needed);
                if (err < bestErr) { bestErr = err; best = kv.Key; bestDia = 2 * kv.Value; }
            }
            if (bestErr > 0.01)
                throw new Exception(string.Format(
                    "An {0} {1} thread needs a Ø{2} mm {3}, but the closest edge at ({4}, {5}, {6}) is Ø{7}.{8}",
                    internal_ ? "internal" : "external", sizeStr, Math.Round(needed, 3), what, x, y, z,
                    Math.Round(bestDia, 3),
                    internal_ ? " Drill that ISO basic minor diameter first." : ""));
            var data = doc.FeatureManager.CreateDefinition(87) as IThreadFeatureData; // swFmSweepThread
            if (data == null)
                throw new Exception("CreateDefinition gave no thread definition (needs SOLIDWORKS 2016 or later).");
            data.InitializeThreadData();
            string profile = internal_ ? "Metric Tap" : "Metric Die";
            data.Type = profile;
            // SolidWorks accepts ANY size string and silently cuts garbage
            // for an unknown one, so check it against the profile library's
            // configurations when the library path can be resolved.
            try
            {
                string lib = data.Type;
                if (!string.IsNullOrEmpty(lib) && lib.IndexOf(".sldlfp", StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    var names = new List<string>();
                    object raw = _sw.GetConfigurationNames(lib);
                    var sa = raw as string[];
                    if (sa != null) names.AddRange(sa);
                    else
                    {
                        var oa = raw as object[];
                        if (oa != null) foreach (var o in oa) if (o != null) names.Add(o.ToString());
                    }
                    if (names.Count > 0 && !names.Contains(sizeStr))
                    {
                        var same = new List<string>();
                        foreach (var n in names) if (n.StartsWith("M" + FmtNum(major) + "x")) same.Add(n);
                        throw new Exception("'" + sizeStr + "' is not a " + profile + " size. " +
                            (same.Count > 0 ? "Valid M" + FmtNum(major) + " sizes: " + string.Join(", ", same.ToArray()) + "."
                                            : "Valid sizes: " + string.Join(", ", names.ToArray()) + "."));
                    }
                }
            }
            catch (Exception ex)
            {
                if (ex.Message.Contains("is not a")) throw;
                // library check is best-effort; the feature call decides
            }
            data.Size = sizeStr;
            data.ThreadMethod = 0;   // swThreadMethod_Cut
            data.EndCondition = 0;   // swThreadEndCondition_Blind
            data.BlindDepth = Mm(length);
            data.RightHanded = !leftHanded;
            data.Edge = best;
            doc.ClearSelection2(true);
            feat = doc.FeatureManager.CreateFeature(data) as Feature;
            doc.ClearSelection2(true);
            if (feat == null)
                throw new Exception(string.Format(
                    "The thread feature failed. Is there {0} mm of material behind the edge?", length));
            RenameIfAsked(feat, p);
            return new Dictionary<string, object>
            {
                { "size", sizeStr },
                { "pitch_mm", pitch },
                { "major_diameter_mm", major },
                { "minor_diameter_mm", Math.Round(minor, 4) },
                { "length_mm", length },
                { "internal", internal_ },
                { "right_handed", !leftHanded },
            };
        }

        // ---------- add_hole_wizard ----------

        // ISO 273 screw clearances: major -> (close, normal, loose) diameters
        private static readonly Dictionary<double, double[]> WizardClearance = new Dictionary<double, double[]>
        {
            { 1.6, new[] { 1.7, 1.8, 2.0 } }, { 2, new[] { 2.2, 2.4, 2.6 } },
            { 2.5, new[] { 2.7, 2.9, 3.1 } }, { 3, new[] { 3.2, 3.4, 3.6 } },
            { 3.5, new[] { 3.7, 3.9, 4.2 } }, { 4, new[] { 4.3, 4.5, 4.8 } },
            { 5, new[] { 5.3, 5.5, 5.8 } }, { 6, new[] { 6.4, 6.6, 7.0 } },
            { 8, new[] { 8.4, 9.0, 10.0 } }, { 10, new[] { 10.5, 11.0, 12.0 } },
            { 12, new[] { 13.0, 13.5, 14.5 } }, { 14, new[] { 15.0, 15.5, 16.5 } },
            { 16, new[] { 17.0, 17.5, 18.5 } }, { 18, new[] { 19.0, 20.0, 21.0 } },
            { 20, new[] { 21.0, 22.0, 24.0 } }, { 22, new[] { 23.0, 24.0, 26.0 } },
            { 24, new[] { 25.0, 26.0, 28.0 } }, { 27, new[] { 28.0, 30.0, 32.0 } },
            { 30, new[] { 31.0, 33.0, 35.0 } }, { 33, new[] { 34.0, 36.0, 38.0 } },
            { 36, new[] { 37.0, 39.0, 42.0 } },
        };

        // Counterbores for ISO 4762 socket head cap screws: major -> (diameter, depth)
        private static readonly Dictionary<double, double[]> WizardCounterbore = new Dictionary<double, double[]>
        {
            { 1.6, new[] { 3.5, 1.8 } }, { 2, new[] { 4.4, 2.3 } }, { 2.5, new[] { 5.5, 2.9 } },
            { 3, new[] { 6.5, 3.4 } }, { 4, new[] { 8.0, 4.4 } }, { 5, new[] { 10.0, 5.4 } },
            { 6, new[] { 11.0, 6.4 } }, { 8, new[] { 15.0, 8.6 } }, { 10, new[] { 18.0, 10.6 } },
            { 12, new[] { 20.0, 12.6 } }, { 14, new[] { 24.0, 14.6 } }, { 16, new[] { 26.0, 16.6 } },
            { 18, new[] { 30.0, 18.6 } }, { 20, new[] { 33.0, 20.6 } }, { 22, new[] { 36.0, 22.8 } },
            { 24, new[] { 40.0, 24.8 } }, { 27, new[] { 46.0, 27.8 } }, { 30, new[] { 50.0, 30.8 } },
            { 33, new[] { 54.0, 33.8 } }, { 36, new[] { 58.0, 36.8 } },
        };

        // 90-degree countersink top diameters for ISO 10642: major -> diameter
        private static readonly Dictionary<double, double> WizardCountersink = new Dictionary<double, double>
        {
            { 3, 6.9 }, { 4, 9.2 }, { 5, 11.4 }, { 6, 13.7 }, { 8, 18.1 },
            { 10, 22.6 }, { 12, 27.1 }, { 14, 31.0 }, { 16, 33.8 }, { 20, 40.5 },
        };

        private double ThroughDepthM(ModelDoc2 doc)
        {
            try
            {
                var body = SolidBody(doc);
                var box = (double[])body.GetBodyBox(); // metres
                double dx = box[3] - box[0], dy = box[4] - box[1], dz = box[5] - box[2];
                return Math.Sqrt(dx * dx + dy * dy + dz * dz);
            }
            catch { return 1.0; }
        }

        private Dictionary<string, object> AddHoleWizard(Dictionary<string, object> p)
        {
            string kind = GetS(p, "kind", "clearance").ToLowerInvariant();
            if (kind != "clearance" && kind != "counterbore" && kind != "countersink" && kind != "tapped")
                throw new Exception("Unknown hole kind '" + kind + "'. Use clearance, counterbore, countersink or tapped.");
            string size = GetS(p, "size");
            double major, pitch;
            ParseMetric(size, out major, out pitch);
            string fitName = GetS(p, "fit", "normal").ToLowerInvariant();
            int fitIdx = fitName == "close" ? 0 : fitName == "loose" ? 2 : fitName == "normal" ? 1 : -1;
            if (fitIdx < 0) throw new Exception("Unknown fit '" + fitName + "'. Use close, normal or loose.");
            string threadMode = GetS(p, "thread", "cosmetic").ToLowerInvariant();
            if (threadMode != "cosmetic" && threadMode != "modeled")
                throw new Exception("Unknown thread '" + threadMode + "'. Use cosmetic or modeled.");
            if (threadMode == "modeled" && kind != "tapped")
                throw new Exception("A modeled thread needs kind='tapped'.");
            string faceTok = GetS(p, "face", "+z");
            double x = Get(p, "x", 0), y = Get(p, "y", 0), z = Get(p, "z", 0);
            bool hasDepth = p.ContainsKey("depth") && p["depth"] != null;
            double depth = Get(p, "depth", 0);
            if (hasDepth && depth <= 0) throw new Exception("depth must be > 0.");
            var doc = RequireDoc();
            return WithStill(doc, () =>
            {
                RequireFace(doc, faceTok, x, y, z); // validates the point lies on that face
                doc.ClearSelection2(true);
                if (!((ModelDocExtension)doc.Extension).SelectByID2("", "FACE", Mm(x), Mm(y), Mm(z), false, 0, null, 0))
                    throw new Exception(string.Format("Could not pick the {0} face at ({1}, {2}, {3}) mm.", faceTok, x, y, z));

                int genericType, fastener;
                var v = new double[12];
                for (int i = 0; i < 12; i++) v[i] = -1.0;
                double diaArg, depthArg;
                short endType = hasDepth ? (short)0 : (short)9; // Blind / ThroughAllBoth (ThroughAll=1 returns nothing via this API)
                string sizeStr = "M" + FmtNum(major);
                string wizardSize = sizeStr; // HoleWizard5 size: the nominal table key
                switch (kind)
                {
                    case "counterbore":
                    {
                        double[] cb;
                        if (!WizardCounterbore.TryGetValue(major, out cb))
                            throw new Exception("No ISO counterbore size for M" + FmtNum(major) + ".");
                        genericType = 0; fastener = 139; // swWzdCounterBore / ISO socket head cap (ISO 4762)
                        diaArg = Mm(WizardClearanceDia(major, fitIdx));
                        v[0] = Mm(cb[0]); v[1] = Mm(cb[1]);
                        depthArg = hasDepth ? Mm(depth) : ThroughDepthM(doc);
                        break;
                    }
                    case "countersink":
                    {
                        double cs;
                        if (!WizardCountersink.TryGetValue(major, out cs))
                            throw new Exception("No ISO countersink size for M" + FmtNum(major) + " (M3 to M20).");
                        genericType = 1; fastener = 140; // swWzdCounterSink / ISO socket countersunk (ISO 10642)
                        diaArg = Mm(WizardClearanceDia(major, fitIdx));
                        v[0] = Mm(cs); v[1] = Math.PI / 2.0; // 90 degrees in radians
                        depthArg = hasDepth ? Mm(depth) : ThroughDepthM(doc);
                        break;
                    }
                    case "tapped":
                    {
                        genericType = 4; fastener = 147; // swWzdTap / ISO tapped hole
                        if (pitch <= 0) pitch = CoarsePitch(major);
                        sizeStr = "M" + FmtNum(major) + "x" + FmtPitch(pitch);
                        v[6] = 1.0;                       // cosmetic thread with callout
                        v[7] = hasDepth ? 0.0 : 1.0;      // thread end condition: blind / through
                        if (threadMode == "modeled")
                        {
                            diaArg = Mm(ThreadMinor(major, pitch)); // drill the ISO basic minor diameter
                            depthArg = hasDepth ? Mm(depth) : -1.0;
                        }
                        else
                        {
                            diaArg = -1.0;                // diameter from the standard (tap drill)
                            depthArg = hasDepth ? Mm(depth) : -1.0;
                        }
                        break;
                    }
                    default: // clearance
                    {
                        genericType = 2; fastener = 144; // swWzdHole / ISO screw clearances (ISO 273)
                        diaArg = Mm(WizardClearanceDia(major, fitIdx));
                        depthArg = hasDepth ? Mm(depth) : ThroughDepthM(doc);
                        break;
                    }
                }

                // The TAP type follows hjbaard's verified recipe instead:
                // nominal size ("M6", not "M6x1") and plain ThroughAll (1).
                short endTypeCall = kind == "tapped" ? (hasDepth ? (short)0 : (short)1) : endType;
                var feat = doc.FeatureManager.HoleWizard5(
                    genericType, 8, fastener, wizardSize, endTypeCall,
                    diaArg, depthArg, -1.0,
                    v[0], v[1], v[2], v[3], v[4], v[5], v[6], v[7], v[8], v[9], v[10], v[11],
                    "", false, true, true, true, true, false) as Feature;
                doc.ClearSelection2(true);
                if (feat == null)
                    throw new Exception(string.Format(
                        "The Hole Wizard made no {0} hole of size '{1}'. Is it an ISO metric size in SolidWorks' table (e.g. 'M3', 'M4', 'M10'), with material at the point?",
                        kind, size));

                Feature mainFeat = feat;
                Dictionary<string, object> threadInfo = null;
                if (kind == "tapped" && threadMode == "modeled")
                {
                    double tLen = hasDepth ? depth : NormalSpanMm(doc, faceTok);
                    threadInfo = ThreadCore(doc, sizeStr, major, pitch, x, y, z, tLen, true, false, p, out Feature tFeat);
                    mainFeat = tFeat;
                }
                else
                {
                    RenameIfAsked(feat, p);
                }

                var res = FinishFeature(doc, mainFeat, string.Format(
                    "Hole Wizard {0} {1} on face {2} at ({3}, {4}, {5}){6}",
                    kind, sizeStr, faceTok, x, y, z, hasDepth ? ", depth " + depth + " mm" : ", through all"));
                res["hole"] = WizardInfo(feat, kind, sizeStr, fitName);
                if (threadInfo != null) res["thread"] = threadInfo;
                return res;
            });
        }

        private static double WizardClearanceDia(double major, int fitIdx)
        {
            double[] row;
            if (!WizardClearance.TryGetValue(major, out row))
                throw new Exception("Size M" + FmtNum(major) + " is not in the ISO 273 table (M1.6 to M36).");
            return row[fitIdx];
        }

        /// <summary>Part extent along the wizard face's axis (mm) - the
        /// thread length for a modeled through tapped hole.</summary>
        private double NormalSpanMm(ModelDoc2 doc, string faceTok)
        {
            double[] n; string side;
            ParseFaceSelector(faceTok, out n, out side);
            var body = SolidBody(doc);
            var box = (double[])body.GetBodyBox();
            int axis = Math.Abs(n[0]) > 0.5 ? 0 : Math.Abs(n[1]) > 0.5 ? 1 : 2;
            return (box[axis + 3] - box[axis]) * 1000.0;
        }

        /// <summary>The sizes SolidWorks took from its standard table,
        /// read back from the feature definition (mm, degrees).</summary>
        private Dictionary<string, object> WizardInfo(Feature feat, string kind, string sizeStr, string fitName)
        {
            var info = new Dictionary<string, object>
            {
                { "standard", "ISO" }, { "kind", kind }, { "size", sizeStr },
            };
            try
            {
                var data = feat.GetDefinition() as IWizardHoleFeatureData2;
                if (data == null) return info;
                if (kind == "tapped")
                {
                    double tapDrill = data.TapDrillDiameter;
                    if (tapDrill == 0) tapDrill = data.ThruTapDrillDiameter;
                    info["tap_drill_diameter_mm"] = Math.Round(tapDrill * 1000.0, 4);
                    info["thread_diameter_mm"] = Math.Round(data.ThreadDiameter * 1000.0, 4);
                    info["thread_depth_mm"] = Math.Round(data.ThreadDepth * 1000.0, 4);
                    info["cosmetic_thread"] = data.CosmeticThreadType > 0;
                }
                else
                {
                    info["fit"] = fitName;
                    double d = data.ThruHoleDiameter != 0 ? data.ThruHoleDiameter : data.HoleDiameter;
                    info["diameter_mm"] = Math.Round(d * 1000.0, 4);
                }
                if (kind == "counterbore")
                {
                    info["cbore_diameter_mm"] = Math.Round(data.CounterBoreDiameter * 1000.0, 4);
                    info["cbore_depth_mm"] = Math.Round(data.CounterBoreDepth * 1000.0, 4);
                }
                if (kind == "countersink")
                {
                    info["csink_diameter_mm"] = Math.Round(data.CounterSinkDiameter * 1000.0, 4);
                    info["csink_angle_deg"] = Math.Round(data.CounterSinkAngle * 180.0 / Math.PI, 3);
                }
            }
            catch { /* readback is best-effort */ }
            return info;
        }

        // ---------- add_text_on_face ----------

        private Dictionary<string, object> AddTextOnFace(Dictionary<string, object> p)
        {
            string text = GetS(p, "text");
            if (string.IsNullOrWhiteSpace(text)) throw new Exception("No text given.");
            double height = Get(p, "height", 5), depth = Get(p, "depth", 1);
            if (height <= 0 || depth <= 0) throw new Exception("height and depth must be > 0.");
            bool emboss = GetBool(p, "emboss", false);
            string font = GetS(p, "font", "");
            string faceTok = GetS(p, "face", "+z");
            double x = Get(p, "x", 0), y = Get(p, "y", 0), z = Get(p, "z", 0);
            var doc = RequireDoc();
            double before = (double)MassInfo(doc)["volume_mm3"];
            return WithStill(doc, () =>
            {
                var face = RequireFace(doc, faceTok, x, y, z);
                var faceN = (double[])face.Normal;
                var sketch = OpenSketchOnFace(doc, face);
                var skN = SketchNormalModel(sketch);
                var uv = SketchUV(sketch, x, y, z);
                Feature feat;
                try
                {
                    var st = doc.InsertSketchText(uv[0], uv[1], 0, text, 1, 0, 0, 100, 100) as ISketchText;
                    if (st == null) throw new Exception("InsertSketchText failed.");
                    var tf = st.GetTextFormat() as ITextFormat;
                    if (tf != null)
                    {
                        tf.CharHeight = Mm(height);
                        if (!string.IsNullOrEmpty(font)) tf.TypeFaceName = font;
                        st.SetTextFormat(false, tf);
                    }
                }
                finally
                {
                    doc.ClearSelection2(true);
                    doc.SketchManager.InsertSketch(true); // close the text sketch either way
                }
                if (emboss)
                {
                    bool reverse = skN[0] * faceN[0] + skN[1] * faceN[1] + skN[2] * faceN[2] < 0;
                    feat = ExtrudeCore(doc, (int)swEndConditions_e.swEndCondBlind, depth, reverse, 0, true);
                }
                else
                {
                    feat = CutJustClosed(doc, (int)swEndConditions_e.swEndCondBlind, depth, true);
                }
                RenameIfAsked(feat, p);
                double after = (double)MassInfo(doc)["volume_mm3"];
                double change = Math.Abs(after - before);
                if (change < 1e-6)
                {
                    try
                    {
                        doc.ClearSelection2(true);
                        feat.Select2(false, 0);
                        doc.Extension.DeleteSelection2(0);
                    }
                    catch { }
                    throw new Exception("The text changed nothing; is its point inside the face?");
                }
                var res = FinishFeature(doc, feat, string.Format(
                    "Text '{0}' {1} {2} mm on face {3} at ({4}, {5}, {6})",
                    text, emboss ? "embossed" : "engraved", depth, faceTok, x, y, z));
                res["text_area_mm2"] = Math.Round(change / depth, 4);
                return res;
            });
        }
    }
}
