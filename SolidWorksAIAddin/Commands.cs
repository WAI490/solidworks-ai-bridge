using System;
using System.Collections.Generic;
using System.IO;
using SolidWorks.Interop.sldworks;
using SolidWorks.Interop.swconst;

namespace SolidWorksAIAddin
{
    /// <summary>
    /// The actual SolidWorks operations the AI can call.
    /// All incoming sizes are millimetres; the SW API works in metres.
    /// Add a new action here + a matching tool in McpServer/server.py to extend it.
    ///
    /// Borrowed techniques (see NOTICE.md / COMPARISON_FA.md):
    /// - measured verification after modelling calls (hjbaard, MIT)
    /// - view kept still during writes, anti-crash (hjbaard, MIT)
    /// - self-test action (hjbaard, MIT)
    /// </summary>
    public partial class Commands
    {
        private readonly ISldWorks _sw;
        public Commands(ISldWorks sw) { _sw = sw; }

        private static double Mm(object v) => Convert.ToDouble(v, System.Globalization.CultureInfo.InvariantCulture) / 1000.0;
        private static double Get(Dictionary<string, object> p, string key, double def)
            => p.ContainsKey(key) ? Convert.ToDouble(p[key], System.Globalization.CultureInfo.InvariantCulture) : def;
        private static string GetS(Dictionary<string, object> p, string key, string def = "")
            => p.ContainsKey(key) ? Convert.ToString(p[key]) : def;

        private static Dictionary<string, object> Ok(string msg, object extra = null)
        {
            var d = new Dictionary<string, object> { { "ok", true }, { "message", msg } };
            if (extra != null) d["data"] = extra;
            return d;
        }

        public object Execute(string action, Dictionary<string, object> p)
        {
            switch (action)
            {
                case "get_info":       return GetInfo();
                case "new_part":       return NewDocument(swDocumentTypes_e.swDocPART);
                case "new_assembly":   return NewDocument(swDocumentTypes_e.swDocASSEMBLY);
                case "create_box":     return CreateBox(p);
                case "create_cylinder":return CreateCylinder(p);
                case "list_features":  return ListFeatures();
                case "save_as":        return SaveAs(p);
                case "export_file":    return SaveAs(p); // same call; extension decides the format (.STEP/.STL/...)
                case "open":           return Open(p);
                case "close_active":   return CloseActive();
                case "rebuild":        return Rebuild();
                case "get_mass_properties": return GetMassProperties();
                case "save_screenshot":return SaveScreenshot(p);
                case "selftest":       return SelfTest();
                default:
                    // Batch-1 ported tools live in CommandsFeatures.cs
                    // (Commands is a partial class). null = not a ported action.
                    var ported = ExecutePorted(action, p);
                    if (ported != null) return ported;
                    return new Dictionary<string, object>
                    { { "ok", false }, { "error", "Unknown action: " + action } };
            }
        }

        // ---------- helpers borrowed / adapted ----------

        private string SwVersion()
        {
            try { return _sw.RevisionNumber(); } catch { return ""; }
        }

        /// <summary>Keep the view still while writing (anti-crash, faster).
        /// The freeze switch is IModelView.EnableGraphicsUpdate — there is no
        /// GraphicsRedrawEnabled on IModelDoc2 (checked against SW2026 interop).</summary>
        private Dictionary<string, object> WithStill(ModelDoc2 doc, Func<Dictionary<string, object>> work)
        {
            IModelView view = null;
            bool oldUpdate = true;
            try
            {
                view = doc.ActiveView as IModelView;
                if (view != null)
                {
                    oldUpdate = view.EnableGraphicsUpdate;
                    view.EnableGraphicsUpdate = false;
                }
                _sw.CommandInProgress = true;
            }
            catch { }
            try { return work(); }
            finally
            {
                try
                {
                    if (view != null) view.EnableGraphicsUpdate = oldUpdate;
                    _sw.CommandInProgress = false;
                    doc.GraphicsRedraw2();
                }
                catch { }
            }
        }

        /// <summary>Measured mass properties of the active part, in mm / grams.</summary>
        private Dictionary<string, object> MassInfo(ModelDoc2 doc)
        {
            var d = new Dictionary<string, object>();
            try
            {
                var mp = (MassProperty)doc.Extension.CreateMassProperty();
                if (mp != null)
                {
                    d["volume_mm3"] = Math.Round(mp.Volume * 1e9, 3);
                    d["mass_g"] = Math.Round(mp.Mass * 1000.0, 3);
                    var com = (double[])mp.CenterOfMass;
                    if (com != null && com.Length == 3)
                        d["center_of_mass_mm"] = new List<double>
                        {
                            Math.Round(com[0] * 1000, 3),
                            Math.Round(com[1] * 1000, 3),
                            Math.Round(com[2] * 1000, 3)
                        };
                }
            }
            catch (Exception ex) { d["mass_error"] = ex.Message; }

            try
            {
                var part = doc as PartDoc;
                if (part != null)
                {
                    var box = (double[])part.GetPartBox(true);
                    if (box != null && box.Length == 6)
                        d["bounding_box_mm"] = new Dictionary<string, object>
                        {
                            { "x", Math.Round((box[3] - box[0]) * 1000, 3) },
                            { "y", Math.Round((box[4] - box[1]) * 1000, 3) },
                            { "z", Math.Round((box[5] - box[2]) * 1000, 3) }
                        };
                }
            }
            catch { }
            return d;
        }

        /// <summary>Attach measured values + expected volume so the AI can verify its own work.</summary>
        private void AttachVerification(Dictionary<string, object> result, ModelDoc2 doc, double expectedVolumeMm3)
        {
            if (result["data"] is Dictionary<string, object> data)
            {
                var measured = MassInfo(doc);
                data["measured"] = measured;
                data["expected_volume_mm3"] = Math.Round(expectedVolumeMm3, 3);
                if (measured.ContainsKey("volume_mm3"))
                {
                    double actual = (double)measured["volume_mm3"];
                    data["volume_matches_expected"] =
                        Math.Abs(actual - expectedVolumeMm3) <= Math.Max(1.0, expectedVolumeMm3 * 0.01);
                }
            }
        }

        // ---------- actions ----------

        public Dictionary<string, object> GetInfo()
        {
            var doc = (ModelDoc2)_sw.ActiveDoc;
            if (doc == null)
                return Ok("No document open", new Dictionary<string, object>
                    { { "hasDocument", false }, { "solidworks_version", SwVersion() } });

            return Ok("Active document info", new Dictionary<string, object>
            {
                { "hasDocument", true },
                { "title", doc.GetTitle() },
                { "path", doc.GetPathName() ?? "" },
                { "type", doc.GetType().ToString() }, // 1=Part, 2=Assembly, 3=Drawing
                { "solidworks_version", SwVersion() }
            });
        }

        private Dictionary<string, object> NewDocument(swDocumentTypes_e type)
        {
            int pref = type == swDocumentTypes_e.swDocPART
                ? (int)swUserPreferenceStringValue_e.swDefaultTemplatePart
                : (int)swUserPreferenceStringValue_e.swDefaultTemplateAssembly;
            string template = _sw.GetUserPreferenceStringValue(pref);
            if (string.IsNullOrEmpty(template))
                throw new Exception("No default template set in SolidWorks (Tools > Options > Default Templates).");
            var doc = _sw.NewDocument(template, 0, 0, 0);
            if (doc == null) throw new Exception("SolidWorks could not create a new document.");
            return Ok("New document created", new Dictionary<string, object>
                { { "title", ((ModelDoc2)doc).GetTitle() } });
        }

        private ModelDoc2 EnsurePart()
        {
            var doc = (ModelDoc2)_sw.ActiveDoc;
            if (doc == null)
            {
                NewDocument(swDocumentTypes_e.swDocPART);
                doc = (ModelDoc2)_sw.ActiveDoc;
            }
            return doc;
        }

        private Dictionary<string, object> CreateBox(Dictionary<string, object> p)
        {
            double l = Get(p, "length", 50), w = Get(p, "width", 30), h = Get(p, "height", 20);
            var doc = EnsurePart();
            return WithStill(doc, () =>
            {
                doc.Extension.SelectByID2("Front Plane", "PLANE", 0, 0, 0, false, 0, null, 0);
                doc.SketchManager.InsertSketch(true);
                // Center at origin, corner at half length / half width (metres)
                doc.SketchManager.CreateCenterRectangle(0, 0, 0, Mm(l) / 2, Mm(w) / 2, 0);
                doc.SketchManager.InsertSketch(true);
                var feat = doc.FeatureManager.FeatureExtrusion2(
                    true, false, false,
                    (int)swEndConditions_e.swEndCondBlind, (int)swEndConditions_e.swEndCondBlind,
                    Mm(h), 0, false, false, false, false, 0, 0,
                    false, false, false, false, true, true, true, 0, 0, false);
                if (feat == null) throw new Exception("Extrude failed - check the sketch was created correctly.");
                doc.ForceRebuild3(false);
                var res = Ok(string.Format("Box created: {0} x {1} x {2} mm", l, w, h),
                    new Dictionary<string, object> { { "feature", ((Feature)feat).Name } });
                AttachVerification(res, doc, l * w * h);
                return res;
            });
        }

        private Dictionary<string, object> CreateCylinder(Dictionary<string, object> p)
        {
            double r = Get(p, "radius", 15), h = Get(p, "height", 40);
            var doc = EnsurePart();
            return WithStill(doc, () =>
            {
                doc.Extension.SelectByID2("Front Plane", "PLANE", 0, 0, 0, false, 0, null, 0);
                doc.SketchManager.InsertSketch(true);
                doc.SketchManager.CreateCircleByRadius(0, 0, 0, Mm(r));
                doc.SketchManager.InsertSketch(true);
                var feat = doc.FeatureManager.FeatureExtrusion2(
                    true, false, false,
                    (int)swEndConditions_e.swEndCondBlind, (int)swEndConditions_e.swEndCondBlind,
                    Mm(h), 0, false, false, false, false, 0, 0,
                    false, false, false, false, true, true, true, 0, 0, false);
                if (feat == null) throw new Exception("Extrude failed - check the sketch was created correctly.");
                doc.ForceRebuild3(false);
                var res = Ok(string.Format("Cylinder created: r={0} mm, h={1} mm", r, h),
                    new Dictionary<string, object> { { "feature", ((Feature)feat).Name } });
                AttachVerification(res, doc, Math.PI * r * r * h);
                return res;
            });
        }

        private Dictionary<string, object> ListFeatures()
        {
            var doc = (ModelDoc2)_sw.ActiveDoc;
            if (doc == null) throw new Exception("No document open.");
            var names = new List<string>();
            var feat = (Feature)doc.FirstFeature();
            while (feat != null)
            {
                names.Add(feat.Name + " [" + feat.GetTypeName2() + "]");
                feat = (Feature)feat.GetNextFeature();
            }
            return Ok(names.Count + " features", names);
        }

        private Dictionary<string, object> GetMassProperties()
        {
            var doc = (ModelDoc2)_sw.ActiveDoc;
            if (doc == null) throw new Exception("No document open.");
            return Ok("Measured mass properties", MassInfo(doc));
        }

        private Dictionary<string, object> SaveScreenshot(Dictionary<string, object> p)
        {
            string path = GetS(p, "path");
            if (string.IsNullOrEmpty(path)) throw new Exception("Parameter 'path' is required.");
            var doc = (ModelDoc2)_sw.ActiveDoc;
            if (doc == null) throw new Exception("No document open.");
            try
            {
                doc.ShowNamedView2("*Isometric", (int)swStandardViews_e.swIsometricView);
                doc.ViewZoomtofit2();
            }
            catch { }
            if (!doc.SaveBMP(path, 1024, 768))
                throw new Exception("SaveBMP failed.");
            return Ok("Screenshot saved to " + path);
        }

        /// <summary>
        /// Builds a 10 mm cube in a throwaway part, checks its measured volume
        /// against 1000 mm3 (1% tolerance), closes it unsaved and reports.
        /// The fastest way to prove the bridge works on an untested SW version.
        /// </summary>
        private Dictionary<string, object> SelfTest()
        {
            string version = SwVersion();
            NewDocument(swDocumentTypes_e.swDocPART);
            var doc = (ModelDoc2)_sw.ActiveDoc;
            string title = doc.GetTitle();
            try
            {
                CreateBox(new Dictionary<string, object>
                    { { "length", 10.0 }, { "width", 10.0 }, { "height", 10.0 } });
                var measured = MassInfo(doc);
                double vol = measured.ContainsKey("volume_mm3") ? (double)measured["volume_mm3"] : 0;
                bool pass = Math.Abs(vol - 1000.0) <= 10.0;
                return Ok(pass ? "Selftest PASSED" : "Selftest FAILED",
                    new Dictionary<string, object>
                    {
                        { "pass", pass },
                        { "expected_volume_mm3", 1000.0 },
                        { "measured_volume_mm3", vol },
                        { "solidworks_version", version }
                    });
            }
            finally
            {
                try { _sw.CloseDoc(title); } catch { }
            }
        }

        private Dictionary<string, object> SaveAs(Dictionary<string, object> p)
        {
            string path = GetS(p, "path");
            if (string.IsNullOrEmpty(path)) throw new Exception("Parameter 'path' is required.");
            var doc = (ModelDoc2)_sw.ActiveDoc;
            if (doc == null) throw new Exception("No document open.");
            string fullPath = Path.GetFullPath(path);
            var openDocs = (object[])_sw.GetDocuments();
            if (openDocs != null)
                foreach (object o in openDocs)
                {
                    var other = (ModelDoc2)o;
                    if (!object.ReferenceEquals(other, doc) &&
                        string.Equals(other.GetPathName(), fullPath, StringComparison.OrdinalIgnoreCase))
                        throw new Exception("'" + path + "' is already open in SolidWorks as another document; close that document first, then save.");
                }
            // Same overwrite protection the MCP wrappers enforce: never
            // silently replace an existing file (this also covers
            // export_file, which routes through SaveAs).
            if (File.Exists(fullPath) && !GetBool(p, "overwrite", false))
                throw new Exception("'" + path + "' already exists. Call again with overwrite=true if replacing it is intended.");
            string dir = Path.GetDirectoryName(fullPath);
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
            int errors = 0, warnings = 0;
            bool ok = doc.Extension.SaveAs(path,
                (int)swSaveAsVersion_e.swSaveAsCurrentVersion,
                (int)swSaveAsOptions_e.swSaveAsOptions_Silent,
                null, ref errors, ref warnings);
            if (!ok) throw new Exception("SaveAs failed, error code: " + errors);
            return Ok("Saved to " + path);
        }

        private Dictionary<string, object> Open(Dictionary<string, object> p)
        {
            string path = GetS(p, "path");
            if (string.IsNullOrEmpty(path)) throw new Exception("Parameter 'path' is required.");
            int type = path.EndsWith(".sldasm", StringComparison.OrdinalIgnoreCase)
                ? (int)swDocumentTypes_e.swDocASSEMBLY
                : path.EndsWith(".slddrw", StringComparison.OrdinalIgnoreCase)
                ? (int)swDocumentTypes_e.swDocDRAWING
                : (int)swDocumentTypes_e.swDocPART;
            int errors = 0, warnings = 0;
            var doc = _sw.OpenDoc6(path, type,
                (int)swOpenDocOptions_e.swOpenDocOptions_Silent,
                "", ref errors, ref warnings);
            if (doc == null) throw new Exception("Open failed, error code: " + errors);
            return Ok("Opened " + path, new Dictionary<string, object>
                { { "title", ((ModelDoc2)doc).GetTitle() } });
        }

        private Dictionary<string, object> CloseActive()
        {
            var doc = (ModelDoc2)_sw.ActiveDoc;
            if (doc == null) throw new Exception("No document open.");
            string title = doc.GetTitle();
            _sw.CloseDoc(title);
            return Ok("Closed " + title);
        }

        private Dictionary<string, object> Rebuild()
        {
            var doc = (ModelDoc2)_sw.ActiveDoc;
            if (doc == null) throw new Exception("No document open.");
            doc.ForceRebuild3(false);
            return Ok("Rebuilt");
        }
    }
}
