using System;
using System.Collections.Generic;
using System.IO;
using SolidWorks.Interop.sldworks;
using SolidWorks.Interop.swconst;

namespace SolidWorksAIAddin
{
    /// <summary>
    /// Batch 3 of the hjbaard/solidworks-mcp port (MIT - see NOTICE.md):
    /// assemblies - components, mates, interference, joint motion and the
    /// swept region. Semantics follow hjbaard's session.py; the C# call
    /// shapes follow soheil-mp's live-verified AssemblyService (also MIT):
    /// AddComponent5 with the current config, AddMate5 with both entities
    /// on selection mark 1, FixComponent/UnfixComponent on the selection,
    /// ReplaceComponents2, IMeasure for component distances.
    ///
    /// Three facts hjbaard cracked empirically on SW2026 and this code
    /// depends on: (1) AddComponent5 returns null unless the file is loaded
    /// first, so each component is opened silently and the assembly
    /// re-activated; (2) AddComponent5's X/Y/Z place the bounding-box
    /// CENTRE, not the origin, so placement always goes through the
    /// component transform, written and read back; (3) a FIXED component
    /// may ignore a new transform, so it is floated while placed and fixed
    /// again afterwards (soheil-mp's verified finding).
    /// MathTransform.ArrayData holds the rotation COLUMN-major.
    ///
    /// Deliberate simplifications vs hjbaard (documented, not silent):
    /// - Components are addressed at the top level only: no 'Leg-1/Thigh-1'
    ///   paths into sub-assemblies, and mate faces can be picked on PART
    ///   components only (insert/list/move/delete work for sub-assemblies).
    /// - swept_region returns the section loops of every step separately
    ///   instead of one unioned outline, and applies no margin.
    /// </summary>
    public partial class Commands
    {
        private Dictionary<string, object> ExecutePorted6(string action, Dictionary<string, object> p)
        {
            switch (action)
            {
                case "insert_component":        return InsertComponent(p);
                case "delete_component":        return DeleteComponent(p);
                case "replace_component":       return ReplaceComponent(p);
                case "set_component_transform": return SetComponentTransform(p);
                case "list_components":         return ListComponents();
                case "get_assembly_bounding_box": return AssemblyBoundingBox();
                case "add_mate":                return AddMate(p);
                case "delete_mate":             return DeleteMate(p);
                case "suppress_mate":           return SuppressMate(p);
                case "check_interference":      return CheckInterferenceAction();
                case "check_motion":            return CheckMotion(p);
                case "swept_region":            return SweptRegion(p);
                default: return ExecutePorted7(action, p);
            }
        }

        // ---------- assembly scaffolding ----------

        private ModelDoc2 RequireAssemblyDoc(out IAssemblyDoc asm)
        {
            var doc = RequireDoc();
            if ((int)doc.GetType() != (int)swDocumentTypes_e.swDocASSEMBLY)
                throw new Exception("The active document is not an assembly. Open or create one first (new_assembly).");
            asm = (IAssemblyDoc)doc;
            return doc;
        }

        private static List<IComponent2> AsmComponents(IAssemblyDoc asm)
        {
            var list = new List<IComponent2>();
            var raw = asm.GetComponents(true) as object[];
            if (raw != null) foreach (var o in raw) { var c = o as IComponent2; if (c != null) list.Add(c); }
            return list;
        }

        private IComponent2 AsmComponentByName(IAssemblyDoc asm, string name)
        {
            var comps = AsmComponents(asm);
            string key = (name ?? "").Trim();
            if (key.Length == 0) throw new Exception("Give a component name (list_components shows them).");
            IComponent2 partial = null; int partialCount = 0;
            foreach (var c in comps)
            {
                if (string.Equals(c.Name2, key, StringComparison.OrdinalIgnoreCase)) return c;
                // short form: the part's own name, 'Block' for 'Block-1'
                string n2 = c.Name2 ?? "";
                int dash = n2.LastIndexOf('-');
                string stem = dash > 0 ? n2.Substring(0, dash) : n2;
                if (string.Equals(stem, key, StringComparison.OrdinalIgnoreCase)) { partial = c; partialCount++; }
            }
            if (partialCount == 1) return partial;
            var names = new List<string>(); foreach (var c in comps) names.Add(c.Name2);
            throw new Exception("No unique component '" + name + "' (there are: " +
                (names.Count > 0 ? string.Join(", ", names.ToArray()) : "none") + ").");
        }

        private static List<Feature> AsmMates(ModelDoc2 doc)
        {
            var mates = new List<Feature>();
            var feat = (Feature)doc.FirstFeature();
            while (feat != null)
            {
                if (feat.GetTypeName2() == "MateGroup")
                {
                    var sub = (Feature)feat.GetFirstSubFeature();
                    while (sub != null) { mates.Add(sub); sub = (Feature)sub.GetNextSubFeature(); }
                }
                feat = (Feature)feat.GetNextFeature();
            }
            return mates;
        }

        private Feature AsmMateByName(ModelDoc2 doc, string name)
        {
            var mates = AsmMates(doc);
            foreach (var m in mates)
                if (string.Equals(m.Name, name, StringComparison.OrdinalIgnoreCase)) return m;
            var names = new List<string>(); foreach (var m in mates) names.Add(m.Name);
            throw new Exception("No mate '" + name + "' (there are: " +
                (names.Count > 0 ? string.Join(", ", names.ToArray()) : "none") + ").");
        }

        private Dictionary<string, object> AsmMateEntry(Feature mate)
        {
            var entry = new Dictionary<string, object>();
            entry["name"] = mate.Name;
            entry["type"] = mate.GetTypeName2();
            var dims = new List<Dictionary<string, object>>();
            var dd = (DisplayDimension)mate.GetFirstDisplayDimension();
            while (dd != null)
            {
                var dim = (IDimension)dd.GetDimension2(0);
                if (dim != null)
                {
                    bool angular = false; try { angular = dim.GetType() == 1; } catch { }
                    var d = new Dictionary<string, object>();
                    d["name"] = ShortDimName(dim.FullName);
                    d["value"] = Math.Round(angular ? dim.SystemValue * 180.0 / Math.PI : dim.SystemValue * 1000.0, 4);
                    d["unit"] = angular ? "deg" : "mm";
                    dims.Add(d);
                }
                dd = (DisplayDimension)mate.GetNextDisplayDimension(dd);
            }
            if (dims.Count > 0) entry["dimensions"] = dims;
            bool warning; int code = mate.GetErrorCode2(out warning);
            if (code != 0) entry["error"] = "error code " + code + (warning ? " (warning)" : "");
            if (mate.IsSuppressed()) entry["suppressed"] = true;
            return entry;
        }

        // ---------- transforms ----------

        private static double[] CompTransformData(IComponent2 comp)
        {
            var t = comp.Transform2;
            if (t == null) return new double[] { 1, 0, 0, 0, 1, 0, 0, 0, 1, 0, 0, 0, 1, 0, 0, 0 };
            return (double[])t.ArrayData;
        }

        private MathTransform MakeTransform(double[] data)
        {
            var mu = (IMathUtility)_sw.GetMathUtility();
            return (MathTransform)mu.CreateTransform(data);
        }

        /// <summary>Rotation matrix (rows) for Euler angles applied X, then Y, then Z: R = Rz*Ry*Rx.</summary>
        private static double[,] RotationMatrix(double rxDeg, double ryDeg, double rzDeg)
        {
            double rx = rxDeg * Math.PI / 180.0, ry = ryDeg * Math.PI / 180.0, rz = rzDeg * Math.PI / 180.0;
            double cx = Math.Cos(rx), sx = Math.Sin(rx), cy = Math.Cos(ry), sy = Math.Sin(ry), cz = Math.Cos(rz), sz = Math.Sin(rz);
            var R = new double[3, 3];
            R[0, 0] = cz * cy; R[0, 1] = cz * sy * sx - sz * cx; R[0, 2] = cz * sy * cx + sz * sx;
            R[1, 0] = sz * cy; R[1, 1] = sz * sy * sx + cz * cx; R[1, 2] = sz * sy * cx - cz * sx;
            R[2, 0] = -sy;     R[2, 1] = cy * sx;                R[2, 2] = cy * cx;
            return R;
        }

        private static double[] TransformToData(double[,] R, double xMm, double yMm, double zMm)
        {
            var d = new double[16];
            for (int col = 0; col < 3; col++) for (int row = 0; row < 3; row++) d[col * 3 + row] = R[row, col];
            d[9] = xMm / 1000.0; d[10] = yMm / 1000.0; d[11] = zMm / 1000.0;
            d[12] = 1.0;
            return d;
        }

        private static double[] XformPoint(double[] data, double[] pMetres)
        {
            var r = new double[3];
            for (int row = 0; row < 3; row++)
                r[row] = data[0 * 3 + row] * pMetres[0] + data[1 * 3 + row] * pMetres[1] + data[2 * 3 + row] * pMetres[2] + data[9 + row];
            return r;
        }

        private static double[] XformDir(double[] data, double[] v)
        {
            var r = new double[3];
            for (int row = 0; row < 3; row++)
                r[row] = data[0 * 3 + row] * v[0] + data[1 * 3 + row] * v[1] + data[2 * 3 + row] * v[2];
            double len = Math.Sqrt(r[0] * r[0] + r[1] * r[1] + r[2] * r[2]);
            if (len > 0) { r[0] /= len; r[1] /= len; r[2] /= len; }
            return r;
        }

        private void SetCompFixed(ModelDoc2 doc, IAssemblyDoc asm, IComponent2 comp, bool fix)
        {
            doc.ClearSelection2(true);
            var selData = ((SelectionMgr)doc.SelectionManager).CreateSelectData();
            if (!comp.Select4(false, selData, false))
                throw new Exception("Could not select component '" + comp.Name2 + "'.");
            if (fix) asm.FixComponent(); else asm.UnfixComponent();
            doc.ClearSelection2(true);
            if (comp.IsFixed() != fix)
                throw new Exception("Component '" + comp.Name2 + "' is still " + (fix ? "floating" : "fixed") +
                    " after " + (fix ? "FixComponent" : "UnfixComponent") + ".");
        }

        /// <summary>Write a placement, verify it by reading it back, keep the fixed state.</summary>
        private Dictionary<string, object> ApplyCompTransform(ModelDoc2 doc, IAssemblyDoc asm, IComponent2 comp,
            double xMm, double yMm, double zMm, double rxDeg, double ryDeg, double rzDeg)
        {
            bool wasFixed = comp.IsFixed();
            if (wasFixed) SetCompFixed(doc, asm, comp, false);
            var wanted = TransformToData(RotationMatrix(rxDeg, ryDeg, rzDeg), xMm, yMm, zMm);
            comp.Transform2 = MakeTransform(wanted);
            var got = CompTransformData(comp);
            for (int i = 0; i < 12; i++)
            {
                double tol = i < 9 ? 1e-4 : 1e-5; // rotation elements / translation in metres (0.01 mm)
                if (Math.Abs(wanted[i] - got[i]) > tol)
                {
                    if (wasFixed) { try { SetCompFixed(doc, asm, comp, true); } catch { } }
                    throw new Exception("The transform of '" + comp.Name2 + "' was not applied: requested position (" +
                        xMm + ", " + yMm + ", " + zMm + ") mm, read-back (" +
                        Math.Round(got[9] * 1000, 3) + ", " + Math.Round(got[10] * 1000, 3) + ", " + Math.Round(got[11] * 1000, 3) +
                        ") mm. Does an existing mate already constrain this component?");
                }
            }
            if (wasFixed) SetCompFixed(doc, asm, comp, true);
            return CompPlacement(comp);
        }

        private static Dictionary<string, object> CompPlacement(IComponent2 comp)
        {
            var d = CompTransformData(comp);
            double m20 = d[0 * 3 + 2], m21 = d[1 * 3 + 2], m22 = d[2 * 3 + 2];
            double m10 = d[0 * 3 + 1], m11 = d[1 * 3 + 1], m12 = d[2 * 3 + 1];
            double m00 = d[0], m01 = d[1];
            double ry = Math.Asin(Math.Max(-1.0, Math.Min(1.0, -m20)));
            double rx, rz;
            if (Math.Abs(Math.Cos(ry)) > 1e-9) { rx = Math.Atan2(m21, m22); rz = Math.Atan2(m10, m00); }
            else { rx = Math.Atan2(-m12, m11); rz = 0.0; }
            var pos = new List<double> { Math.Round(d[9] * 1000, 3), Math.Round(d[10] * 1000, 3), Math.Round(d[11] * 1000, 3) };
            var rot = new List<double> { Math.Round(rx * 180 / Math.PI, 3), Math.Round(ry * 180 / Math.PI, 3), Math.Round(rz * 180 / Math.PI, 3) };
            return new Dictionary<string, object> { { "position_mm", pos }, { "rotation_deg", rot } };
        }

        /// <summary>The component's bounding box in ASSEMBLY mm, from its part bodies' boxes (corners transformed).</summary>
        private static Dictionary<string, object> CompBox(IComponent2 comp)
        {
            var model = (ModelDoc2)comp.GetModelDoc2();
            if (model == null || (int)model.GetType() != (int)swDocumentTypes_e.swDocPART) return null;
            var bodiesRaw = ((IPartDoc)model).GetBodies2((int)swBodyType_e.swSolidBody, true) as object[];
            if (bodiesRaw == null || bodiesRaw.Length == 0) return null;
            var data = CompTransformData(comp);
            double[] lo = { double.MaxValue, double.MaxValue, double.MaxValue };
            double[] hi = { double.MinValue, double.MinValue, double.MinValue };
            foreach (var o in bodiesRaw)
            {
                var body = o as IBody2; if (body == null) continue;
                var bb = (double[])body.GetBodyBox();
                for (int cx = 0; cx < 2; cx++) for (int cy = 0; cy < 2; cy++) for (int cz = 0; cz < 2; cz++)
                {
                    var corner = new double[] { bb[cx == 0 ? 0 : 3], bb[cy == 0 ? 1 : 4], bb[cz == 0 ? 2 : 5] };
                    var w = XformPoint(data, corner);
                    for (int i = 0; i < 3; i++) { if (w[i] < lo[i]) lo[i] = w[i]; if (w[i] > hi[i]) hi[i] = w[i]; }
                }
            }
            if (lo[0] == double.MaxValue) return null;
            var res = new Dictionary<string, object>();
            res["min_mm"] = new List<double> { Math.Round(lo[0] * 1000, 3), Math.Round(lo[1] * 1000, 3), Math.Round(lo[2] * 1000, 3) };
            res["max_mm"] = new List<double> { Math.Round(hi[0] * 1000, 3), Math.Round(hi[1] * 1000, 3), Math.Round(hi[2] * 1000, 3) };
            res["size_mm"] = new List<double> { Math.Round((hi[0] - lo[0]) * 1000, 3), Math.Round((hi[1] - lo[1]) * 1000, 3), Math.Round((hi[2] - lo[2]) * 1000, 3) };
            return res;
        }

        private Dictionary<string, object> CompEntry(IComponent2 comp)
        {
            var e = new Dictionary<string, object>();
            e["name"] = comp.Name2;
            e["path"] = comp.GetPathName();
            e["fixed"] = comp.IsFixed();
            var pl = CompPlacement(comp);
            e["position_mm"] = pl["position_mm"];
            e["rotation_deg"] = pl["rotation_deg"];
            var box = CompBox(comp);
            e["bounding_box_mm"] = box;
            if (box == null)
                e["problem"] = "shows no geometry: its file may be missing or made anew under the same name; replace_component puts the file back in its place";
            return e;
        }

        // ---------- components ----------

        private Dictionary<string, object> InsertComponent(Dictionary<string, object> p)
        {
            string path = GetS(p, "path", "");
            if (path.Length == 0) throw new Exception("Give 'path': a saved .sldprt or .sldasm file.");
            string abs = Path.GetFullPath(path);
            string ext = Path.GetExtension(abs).ToLowerInvariant();
            int docType;
            if (ext == ".sldprt") docType = (int)swDocumentTypes_e.swDocPART;
            else if (ext == ".sldasm") docType = (int)swDocumentTypes_e.swDocASSEMBLY;
            else throw new Exception("insert_component takes a .sldprt or a .sldasm (got '" + path + "').");
            if (!File.Exists(abs)) throw new Exception("Part not found: " + abs);
            IAssemblyDoc asm; var doc = RequireAssemblyDoc(out asm);
            bool? fixedWanted = null;
            if (p.ContainsKey("fixed") && p["fixed"] != null) fixedWanted = GetBool(p, "fixed", false);
            if (fixedWanted == null) fixedWanted = AsmComponents(asm).Count == 0;

            // AddComponent5 gives null for a part that is not loaded: open it
            // silently first and switch back to the assembly.
            string title = doc.GetTitle();
            int err = 0, warn = 0;
            var opened = _sw.OpenDoc6(abs, docType, (int)swOpenDocOptions_e.swOpenDocOptions_Silent, "", ref err, ref warn);
            if (opened == null) throw new Exception("SolidWorks could not open '" + abs + "' (error " + err + ").");
            int aerr = 0;
            _sw.ActivateDoc3(title, true, 0, ref aerr);

            var comp = asm.AddComponent5(abs, (int)swAddComponentConfigOptions_e.swAddComponentConfigOptions_CurrentSelectedConfig,
                "", false, "", 0.0, 0.0, 0.0);
            if (comp == null) throw new Exception("AddComponent5 returned null for '" + abs + "'. Is it a valid SolidWorks file?");
            ApplyCompTransform(doc, asm, comp, Get(p, "x_mm", 0), Get(p, "y_mm", 0), Get(p, "z_mm", 0), 0, 0, 0);
            if (comp.IsFixed() != fixedWanted.Value) SetCompFixed(doc, asm, comp, fixedWanted.Value);
            var res = new Dictionary<string, object>();
            res["ok"] = true;
            res["component"] = CompEntry(comp);
            return res;
        }

        private Dictionary<string, object> ListComponents()
        {
            IAssemblyDoc asm; var doc = RequireAssemblyDoc(out asm);
            var comps = new List<Dictionary<string, object>>();
            foreach (var c in AsmComponents(asm)) comps.Add(CompEntry(c));
            var mates = new List<Dictionary<string, object>>();
            foreach (var m in AsmMates(doc)) mates.Add(AsmMateEntry(m));
            return new Dictionary<string, object> { { "ok", true }, { "count", comps.Count }, { "components", comps }, { "mates", mates } };
        }

        private Dictionary<string, object> DeleteComponent(Dictionary<string, object> p)
        {
            IAssemblyDoc asm; var doc = RequireAssemblyDoc(out asm);
            var comp = AsmComponentByName(asm, GetS(p, "component", GetS(p, "name", "")));
            string name = comp.Name2;
            var matesBefore = new List<string>(); foreach (var m in AsmMates(doc)) matesBefore.Add(m.Name);
            doc.ClearSelection2(true);
            var selData = ((SelectionMgr)doc.SelectionManager).CreateSelectData();
            if (!comp.Select4(false, selData, false)) throw new Exception("Could not select component '" + name + "'.");
            if (!((IModelDocExtension)doc.Extension).DeleteSelection2(2))
                throw new Exception("SolidWorks refused to delete component '" + name + "'.");
            doc.ClearSelection2(true);
            var matesAfter = new HashSet<string>(); foreach (var m in AsmMates(doc)) matesAfter.Add(m.Name);
            var gone = new List<string>(); foreach (var n in matesBefore) if (!matesAfter.Contains(n)) gone.Add(n);
            var left = new List<string>(); foreach (var c in AsmComponents(asm)) left.Add(c.Name2);
            var res = new Dictionary<string, object>();
            res["ok"] = true; res["deleted"] = name; res["mates_deleted"] = gone; res["components"] = left;
            try { res["mass_properties"] = MassInfo(doc); } catch { }
            return res;
        }

        private Dictionary<string, object> ReplaceComponent(Dictionary<string, object> p)
        {
            string path = GetS(p, "path", "");
            if (path.Length == 0 || !File.Exists(Path.GetFullPath(path)))
                throw new Exception("No such file: " + path);
            string abs = Path.GetFullPath(path);
            IAssemblyDoc asm; var doc = RequireAssemblyDoc(out asm);
            var comp = AsmComponentByName(asm, GetS(p, "name", GetS(p, "component", "")));
            string oldName = comp.Name2;
            var before = new HashSet<string>(); foreach (var c in AsmComponents(asm)) before.Add(c.Name2);
            doc.ClearSelection2(true);
            var selData = ((SelectionMgr)doc.SelectionManager).CreateSelectData();
            if (!comp.Select4(false, selData, false)) throw new Exception("Could not select component '" + oldName + "'.");
            bool done = asm.ReplaceComponents2(abs, "", false, 0, GetBool(p, "reattach_mates", true));
            doc.ClearSelection2(true);
            doc.ForceRebuild3(false);
            IComponent2 fresh = null;
            foreach (var c in AsmComponents(asm))
                if (string.Equals(Path.GetFullPath(c.GetPathName() ?? ""), abs, StringComparison.OrdinalIgnoreCase)
                    && (!before.Contains(c.Name2) || c.Name2 == oldName)) { fresh = c; break; }
            if (!done || fresh == null) throw new Exception("SolidWorks did not replace '" + oldName + "' with " + abs + ".");
            var mateErrors = new List<Dictionary<string, object>>();
            foreach (var m in AsmMates(doc)) { var e = AsmMateEntry(m); if (e.ContainsKey("error")) mateErrors.Add(e); }
            var res = new Dictionary<string, object>();
            res["ok"] = true; res["replaced"] = oldName; res["component"] = CompEntry(fresh); res["mate_errors"] = mateErrors;
            return res;
        }

        private Dictionary<string, object> SetComponentTransform(Dictionary<string, object> p)
        {
            IAssemblyDoc asm; var doc = RequireAssemblyDoc(out asm);
            var comp = AsmComponentByName(asm, GetS(p, "name", GetS(p, "component", "")));
            var placement = ApplyCompTransform(doc, asm, comp,
                Get(p, "x_mm", 0), Get(p, "y_mm", 0), Get(p, "z_mm", 0),
                Get(p, "rx_deg", 0), Get(p, "ry_deg", 0), Get(p, "rz_deg", 0));
            var res = new Dictionary<string, object>();
            res["ok"] = true; res["component"] = comp.Name2;
            res["position_mm"] = placement["position_mm"]; res["rotation_deg"] = placement["rotation_deg"];
            res["bounding_box_mm"] = CompBox(comp);
            return res;
        }

        private Dictionary<string, object> AssemblyBoundingBox()
        {
            IAssemblyDoc asm; RequireAssemblyDoc(out asm);
            var comps = AsmComponents(asm);
            if (comps.Count == 0) throw new Exception("The assembly has no components.");
            double[] lo = { double.MaxValue, double.MaxValue, double.MaxValue };
            double[] hi = { double.MinValue, double.MinValue, double.MinValue };
            bool any = false;
            foreach (var c in comps)
            {
                var box = CompBox(c); if (box == null) continue;
                var mn = (List<double>)box["min_mm"]; var mx = (List<double>)box["max_mm"];
                for (int i = 0; i < 3; i++) { if (mn[i] < lo[i]) lo[i] = mn[i]; if (mx[i] > hi[i]) hi[i] = mx[i]; }
                any = true;
            }
            if (!any) throw new Exception("No component shows any geometry.");
            var bb = new Dictionary<string, object>();
            bb["min_mm"] = new List<double> { Math.Round(lo[0], 3), Math.Round(lo[1], 3), Math.Round(lo[2], 3) };
            bb["max_mm"] = new List<double> { Math.Round(hi[0], 3), Math.Round(hi[1], 3), Math.Round(hi[2], 3) };
            bb["size_mm"] = new List<double> { Math.Round(hi[0] - lo[0], 3), Math.Round(hi[1] - lo[1], 3), Math.Round(hi[2] - lo[2], 3) };
            return new Dictionary<string, object> { { "ok", true }, { "bounding_box_mm", bb } };
        }

        // ---------- component faces (for mates) ----------

        /// <summary>All faces of a part component, in hjbaard's stable order
        /// (planar first, then centre, then area), in the part's own coordinates.</summary>
        private static List<Face2> CompFaces(IComponent2 comp)
        {
            var model = (ModelDoc2)comp.GetModelDoc2();
            if (model == null) throw new Exception("Component '" + comp.Name2 + "' is not loaded.");
            if ((int)model.GetType() != (int)swDocumentTypes_e.swDocPART)
                throw new Exception("Faces can be picked on part components only; '" + comp.Name2 + "' is a sub-assembly.");
            var faces = new List<Face2>();
            var bodiesRaw = ((IPartDoc)model).GetBodies2((int)swBodyType_e.swSolidBody, true) as object[];
            if (bodiesRaw != null)
                foreach (var o in bodiesRaw)
                {
                    var body = o as IBody2; if (body == null) continue;
                    var fs = body.GetFaces() as object[];
                    if (fs != null) foreach (var f in fs) { var face = f as Face2; if (face != null) faces.Add(face); }
                }
            if (faces.Count == 0) throw new Exception("Component '" + comp.Name2 + "' has no solid body to pick a face on.");
            faces.Sort(delegate (Face2 a, Face2 b)
            {
                int pa = FaceIsPlanar(a) ? 0 : 1, pb = FaceIsPlanar(b) ? 0 : 1;
                if (pa != pb) return pa - pb;
                var ca = FaceCentreMm(a); var cb = FaceCentreMm(b);
                for (int i = 0; i < 3; i++) { int cmp = ca[i].CompareTo(cb[i]); if (cmp != 0) return cmp; }
                return a.GetArea().CompareTo(b.GetArea());
            });
            return faces;
        }

        private static bool FaceIsPlanar(Face2 face)
        {
            try { var s = (ISurface)face.GetSurface(); return s != null && s.IsPlane(); } catch { return false; }
        }

        private static double[] FaceCentreMm(Face2 face)
        {
            var bb = (double[])face.GetBox();
            return new double[] { (bb[0] + bb[3]) * 500.0, (bb[1] + bb[4]) * 500.0, (bb[2] + bb[5]) * 500.0 };
        }

        /// <summary>Face of a component by selector: '+x'/'-z' (optionally
        /// ':inner'), '#5' by the CompFaces order, or '@x,y,z' through a point
        /// - all in the component's OWN coordinates.</summary>
        private Face2 CompFace(IComponent2 comp, string selector)
        {
            var faces = CompFaces(comp);
            string sel = (selector ?? "").Trim();
            if (sel.StartsWith("@"))
            {
                var parts = sel.Substring(1).Split(',');
                if (parts.Length != 3) throw new Exception("A point selector looks like '@x,y,z' (got '" + selector + "').");
                double[] pt = new double[3];
                for (int i = 0; i < 3; i++) if (!double.TryParse(parts[i].Trim(), out pt[i])) throw new Exception("Bad point selector '" + selector + "'.");
                Face2 best = null; double bestVol = double.MaxValue;
                foreach (var f in faces)
                {
                    var bb = (double[])f.GetBox();
                    bool inside = true;
                    for (int i = 0; i < 3; i++)
                        if (pt[i] < bb[i] * 1000 - 0.05 || pt[i] > bb[i + 3] * 1000 + 0.05) { inside = false; break; }
                    if (!inside) continue;
                    double vol = (bb[3] - bb[0]) * (bb[4] - bb[1]) * (bb[5] - bb[2]);
                    if (vol < bestVol) { bestVol = vol; best = f; }
                }
                if (best == null) throw new Exception("No face of '" + comp.Name2 + "' passes through (" + sel.Substring(1) + ") mm.");
                return best;
            }
            if (sel.StartsWith("#"))
            {
                int idx; if (!int.TryParse(sel.Substring(1), out idx) || idx < 0 || idx >= faces.Count)
                    throw new Exception("Component '" + comp.Name2 + "' has faces #0 to #" + (faces.Count - 1) + " (got '" + selector + "').");
                return faces[idx];
            }
            double[] n; string side;
            ParseFaceSelector(sel, out n, out side);
            Face2 chosen = null; double chosenAlong = 0;
            foreach (var f in faces)
            {
                if (!FaceIsPlanar(f)) continue;
                var fn = (double[])f.Normal;
                double dot = fn[0] * n[0] + fn[1] * n[1] + fn[2] * n[2];
                if (dot < 0.999) continue;
                var c = FaceCentreMm(f);
                double along = c[0] * n[0] + c[1] * n[1] + c[2] * n[2];
                if (chosen == null || (side == "inner" ? along < chosenAlong : along > chosenAlong)) { chosen = f; chosenAlong = along; }
            }
            if (chosen == null)
                throw new Exception("Component '" + comp.Name2 + "' has no planar face facing '" + selector + "'.");
            return chosen;
        }

        // ---------- mates ----------

        private static readonly Dictionary<string, int> MateTypes = new Dictionary<string, int>
        {
            { "coincident", 0 }, { "concentric", 1 }, { "perpendicular", 2 },
            { "parallel", 3 }, { "distance", 5 }, { "angle", 6 },
        };

        private void UndoMate(ModelDoc2 doc, IAssemblyDoc asm, HashSet<string> matesBefore,
            IComponent2 a, double[] dataA, IComponent2 b, double[] dataB)
        {
            var ext = (IModelDocExtension)doc.Extension;
            foreach (var m in AsmMates(doc))
            {
                if (matesBefore.Contains(m.Name)) continue;
                doc.ClearSelection2(true);
                if (m.Select2(false, 0)) ext.DeleteSelection2(0);
            }
            doc.ClearSelection2(true);
            try { a.Transform2 = MakeTransform(dataA); } catch { }
            try { b.Transform2 = MakeTransform(dataB); } catch { }
            asm.EditRebuild();
        }

        /// <summary>Measure what a mate actually holds: plane distance and
        /// normal angle, or cylinder axis offset and tilt, in assembly coords.</summary>
        private static void MeasureMateFaces(IComponent2 ca, Face2 fa, IComponent2 cb, Face2 fb,
            out double distMm, out double angleDeg, out double axisOffsetMm, out double tiltDeg)
        {
            distMm = 0; angleDeg = 0; axisOffsetMm = 0; tiltDeg = 0;
            var ta = CompTransformData(ca); var tb = CompTransformData(cb);
            var sa = (ISurface)fa.GetSurface(); var sb = (ISurface)fb.GetSurface();
            if (sa.IsPlane() && sb.IsPlane())
            {
                var na = XformDir(ta, (double[])fa.Normal);
                var nb = XformDir(tb, (double[])fb.Normal);
                var pa = XformPoint(ta, BoxCentreM(fa));
                var pb = XformPoint(tb, BoxCentreM(fb));
                distMm = Math.Abs((pb[0] - pa[0]) * na[0] + (pb[1] - pa[1]) * na[1] + (pb[2] - pa[2]) * na[2]) * 1000.0;
                double dot = Math.Max(-1.0, Math.Min(1.0, na[0] * nb[0] + na[1] * nb[1] + na[2] * nb[2]));
                angleDeg = Math.Acos(dot) * 180.0 / Math.PI;
            }
            else if (sa.IsCylinder() && sb.IsCylinder())
            {
                var cpa = (double[])sa.CylinderParams; var cpb = (double[])sb.CylinderParams;
                var p1 = XformPoint(ta, new double[] { cpa[0], cpa[1], cpa[2] });
                var d1 = XformDir(ta, new double[] { cpa[3], cpa[4], cpa[5] });
                var p2 = XformPoint(tb, new double[] { cpb[0], cpb[1], cpb[2] });
                var d2 = XformDir(tb, new double[] { cpb[3], cpb[4], cpb[5] });
                double dot = Math.Max(-1.0, Math.Min(1.0, Math.Abs(d1[0] * d2[0] + d1[1] * d2[1] + d1[2] * d2[2])));
                tiltDeg = Math.Acos(dot) * 180.0 / Math.PI;
                // distance between the two lines: |(p2-p1) - ((p2-p1).d1) d1| when near-parallel
                var w = new double[] { p2[0] - p1[0], p2[1] - p1[1], p2[2] - p1[2] };
                double along = w[0] * d1[0] + w[1] * d1[1] + w[2] * d1[2];
                var perp = new double[] { w[0] - along * d1[0], w[1] - along * d1[1], w[2] - along * d1[2] };
                axisOffsetMm = Math.Sqrt(perp[0] * perp[0] + perp[1] * perp[1] + perp[2] * perp[2]) * 1000.0;
            }
        }

        private static double[] BoxCentreM(Face2 face)
        {
            var bb = (double[])face.GetBox();
            return new double[] { (bb[0] + bb[3]) / 2, (bb[1] + bb[4]) / 2, (bb[2] + bb[5]) / 2 };
        }

        private Dictionary<string, object> AddMate(Dictionary<string, object> p)
        {
            string key = GetS(p, "mate_type", "coincident").Trim().ToLowerInvariant();
            int mateType;
            if (!MateTypes.TryGetValue(key, out mateType))
                throw new Exception("Unknown mate type '" + key + "'. Use one of: coincident, concentric, perpendicular, parallel, distance, angle.");
            double distanceMm = Get(p, "distance_mm", 0);
            double angleDegIn = Get(p, "angle_deg", 0);
            bool flip = GetBool(p, "flip", false);
            if (key == "distance" && distanceMm < 0) throw new Exception("distance must be >= 0 (got " + distanceMm + ").");
            if (key == "angle" && !(angleDegIn > 0 && angleDegIn < 180))
                throw new Exception("angle must be between 0 and 180 degrees (got " + angleDegIn + "); 0 and 180 are a parallel mate.");
            string nameA = GetS(p, "comp_a", ""), nameB = GetS(p, "comp_b", "");
            if (string.Equals(nameA.Trim(), nameB.Trim(), StringComparison.OrdinalIgnoreCase))
                throw new Exception("A mate constrains two DIFFERENT components.");
            IAssemblyDoc asm; var doc = RequireAssemblyDoc(out asm);
            var compA = AsmComponentByName(asm, nameA);
            var compB = AsmComponentByName(asm, nameB);
            string selA = GetS(p, "face_a", ""), selB = GetS(p, "face_b", "");
            var faceA = CompFace(compA, selA);
            var faceB = CompFace(compB, selB);
            var surfA = (ISurface)faceA.GetSurface(); var surfB = (ISurface)faceB.GetSurface();
            if (key == "concentric")
            {
                if (!surfA.IsCylinder() || !surfB.IsCylinder())
                    throw new Exception("A concentric mate needs two CYLINDRICAL faces (a pin and a hole); pick them by '#index' or '@point'.");
            }
            else if (!surfA.IsPlane() || !surfB.IsPlane())
                throw new Exception("A '" + key + "' mate needs two PLANAR faces.");
            var dataA = CompTransformData(compA); var dataB = CompTransformData(compB);
            var matesBefore = new HashSet<string>(); foreach (var m in AsmMates(doc)) matesBefore.Add(m.Name);

            doc.ClearSelection2(true);
            var selMgr = (SelectionMgr)doc.SelectionManager;
            var selData = selMgr.CreateSelectData();
            selData.Mark = 1;
            var entA = compA.GetCorrespondingEntity(faceA) as IEntity;
            var entB = compB.GetCorrespondingEntity(faceB) as IEntity;
            if (entA == null || entB == null)
                throw new Exception("Could not map a face into the assembly context.");
            if (!entA.Select4(false, selData) || !entB.Select4(true, selData))
            {
                doc.ClearSelection2(true);
                throw new Exception("Could not select face " + selA + " of '" + compA.Name2 + "' or face " + selB + " of '" + compB.Name2 + "'.");
            }
            int status;
            double distM = key == "distance" ? distanceMm / 1000.0 : 0.0;
            double angR = key == "angle" ? angleDegIn * Math.PI / 180.0 : 0.0;
            object mateObj = asm.AddMate5(mateType, (int)swMateAlign_e.swMateAlignCLOSEST, flip,
                distM, distM, distM, 1.0, 1.0, angR, angR, angR, false, false, 0, out status);
            doc.ClearSelection2(true);
            Feature newMate = null;
            foreach (var m in AsmMates(doc)) if (!matesBefore.Contains(m.Name)) { newMate = m; break; }
            if (mateObj == null || newMate == null || status != (int)swAddMateError_e.swAddMateError_NoError)
            {
                var fought = new List<string>();
                foreach (var m in AsmMates(doc))
                {
                    if (!matesBefore.Contains(m.Name)) continue;
                    bool w; if (m.GetErrorCode2(out w) != 0) fought.Add(m.Name);
                }
                UndoMate(doc, asm, matesBefore, compA, dataA, compB, dataB);
                throw new Exception("Mate '" + key + "' between " + compA.Name2 + ":" + selA + " and " + compB.Name2 + ":" + selB +
                    " failed (AddMate5 status " + status + ")." +
                    (fought.Count > 0 ? " It contradicts " + string.Join(", ", fought.ToArray()) + "." :
                    " Are the faces in a position that allows this mate, without contradicting existing mates?"));
            }
            asm.EditRebuild();
            bool warn; int ecode = newMate.GetErrorCode2(out warn);
            if (ecode != 0 && !warn)
            {
                UndoMate(doc, asm, matesBefore, compA, dataA, compB, dataB);
                throw new Exception("Mate '" + key + "' was created but SolidWorks flags it with error code " + ecode + "; it was removed again.");
            }
            double distMm, angDeg, axisOff, tilt;
            MeasureMateFaces(compA, faceA, compB, faceB, out distMm, out angDeg, out axisOff, out tilt);
            string problem = null;
            if (key == "concentric")
            {
                if (axisOff > 0.05 || tilt > 0.1)
                    problem = "the axes are " + Math.Round(axisOff, 4) + " mm and " + Math.Round(tilt, 4) + " degrees apart";
            }
            else
            {
                double? expected = key == "distance" ? (double?)distanceMm : key == "coincident" ? (double?)0.0 : null;
                if (expected.HasValue && Math.Abs(distMm - expected.Value) > 0.05)
                    problem = "it gives " + Math.Round(distMm, 4) + " mm instead of " + expected.Value + " mm between the faces";
                double folded = Math.Min(angDeg, 180.0 - angDeg);
                if (key == "parallel" && folded > 0.1) problem = "the faces are " + Math.Round(folded, 4) + " degrees apart instead of parallel";
                if (key == "perpendicular" && Math.Abs(folded - 90.0) > 0.1) problem = "the faces are " + Math.Round(folded, 4) + " degrees apart instead of perpendicular";
                if (key == "angle" && Math.Abs(angDeg - angleDegIn) > 0.1) problem = "the faces are " + Math.Round(angDeg, 4) + " degrees apart instead of " + angleDegIn;
            }
            if (problem != null)
            {
                UndoMate(doc, asm, matesBefore, compA, dataA, compB, dataB);
                throw new Exception("Mate '" + key + "' was built but " + problem + ". It was removed again; try flip=true, or check whether another mate works against it.");
            }
            var res = new Dictionary<string, object>();
            res["ok"] = true;
            res["mate"] = newMate.Name;
            res["mate_type"] = key;
            res["components"] = new List<string> { compA.Name2, compB.Name2 };
            res["faces"] = new List<string> { selA, selB };
            var placements = new Dictionary<string, object>();
            placements[compA.Name2] = CompPlacement(compA);
            placements[compB.Name2] = CompPlacement(compB);
            res["placements"] = placements;
            if (key == "concentric") res["axis_offset_mm"] = Math.Round(axisOff, 6);
            else { res["distance_mm"] = Math.Round(distMm, 6); res["angle_deg"] = Math.Round(angDeg, 6); }
            if (key == "distance" || key == "angle")
            {
                var dd = (DisplayDimension)newMate.GetFirstDisplayDimension();
                if (dd != null)
                {
                    var dim = (IDimension)dd.GetDimension2(0);
                    if (dim != null) res["dimension"] = ShortDimName(dim.FullName);
                }
            }
            return res;
        }

        private Dictionary<string, object> DeleteMate(Dictionary<string, object> p)
        {
            IAssemblyDoc asm; var doc = RequireAssemblyDoc(out asm);
            var mate = AsmMateByName(doc, GetS(p, "name", ""));
            string title = mate.Name;
            doc.ClearSelection2(true);
            if (!mate.Select2(false, 0)) throw new Exception("Could not select mate '" + title + "'.");
            if (!((IModelDocExtension)doc.Extension).DeleteSelection2(2))
                throw new Exception("SolidWorks refused to delete mate '" + title + "'.");
            doc.ClearSelection2(true);
            asm.EditRebuild();
            var left = new List<string>(); foreach (var m in AsmMates(doc)) left.Add(m.Name);
            return new Dictionary<string, object> { { "ok", true }, { "deleted", title }, { "mates", left } };
        }

        private Dictionary<string, object> SuppressMate(Dictionary<string, object> p)
        {
            IAssemblyDoc asm; var doc = RequireAssemblyDoc(out asm);
            bool suppress = GetBool(p, "suppress", true);
            var mate = AsmMateByName(doc, GetS(p, "name", ""));
            int action = suppress ? 0 : 2; // swSuppress / swUnsuppress-with-dependents
            if (!mate.SetSuppression2(action, (int)swInConfigurationOpts_e.swThisConfiguration, null))
                throw new Exception("SolidWorks refused to " + (suppress ? "suppress" : "unsuppress") + " mate '" + mate.Name + "'.");
            asm.EditRebuild();
            var fresh = AsmMateByName(doc, mate.Name);
            return new Dictionary<string, object> { { "ok", true }, { "mate", fresh.Name }, { "suppressed", fresh.IsSuppressed() } };
        }

        // ---------- interference & motion ----------

        private List<Dictionary<string, object>> InterferencePairs(IAssemblyDoc asm)
        {
            var mgr = (IInterferenceDetectionMgr)asm.InterferenceDetectionManager;
            if (mgr == null) throw new Exception("Could not open the InterferenceDetectionManager.");
            mgr.TreatCoincidenceAsInterference = false;
            mgr.TreatSubAssembliesAsComponents = true;
            mgr.IncludeMultibodyPartInterferences = false;
            var pairs = new Dictionary<string, Dictionary<string, object>>();
            try
            {
                var found = mgr.GetInterferences() as object[];
                if (found != null)
                    foreach (var o in found)
                    {
                        var inter = o as IInterference; if (inter == null) continue;
                        var names = new List<string>();
                        var comps = inter.Components as object[];
                        if (comps != null) foreach (var co in comps) { var c = co as IComponent2; if (c != null) names.Add(c.Name2); }
                        names.Sort();
                        string k = string.Join("|", names.ToArray());
                        Dictionary<string, object> entry;
                        if (!pairs.TryGetValue(k, out entry))
                        {
                            entry = new Dictionary<string, object>();
                            entry["components"] = names;
                            entry["volume_mm3"] = 0.0;
                            entry["regions"] = 0;
                            pairs[k] = entry;
                        }
                        entry["volume_mm3"] = (double)entry["volume_mm3"] + inter.Volume * 1e9;
                        entry["regions"] = (int)entry["regions"] + 1;
                    }
            }
            finally { mgr.Done(); }
            var result = new List<Dictionary<string, object>>(pairs.Values);
            result.Sort(delegate (Dictionary<string, object> a, Dictionary<string, object> b)
            { return ((double)b["volume_mm3"]).CompareTo((double)a["volume_mm3"]); });
            foreach (var e in result) e["volume_mm3"] = Math.Round((double)e["volume_mm3"], 4);
            return result;
        }

        private Dictionary<string, object> CheckInterferenceAction()
        {
            IAssemblyDoc asm; RequireAssemblyDoc(out asm);
            var pairs = InterferencePairs(asm);
            return new Dictionary<string, object> { { "ok", true }, { "count", pairs.Count }, { "interferences", pairs } };
        }

        private double CompDistanceMm(ModelDoc2 doc, IComponent2 a, IComponent2 b)
        {
            doc.ClearSelection2(true);
            try
            {
                var selData = ((SelectionMgr)doc.SelectionManager).CreateSelectData();
                if (!a.Select4(false, selData, false) || !b.Select4(true, selData, false))
                    throw new Exception("Could not select '" + a.Name2 + "' and '" + b.Name2 + "'.");
                var measure = (IMeasure)((IModelDocExtension)doc.Extension).CreateMeasure();
                if (measure == null || !measure.Calculate(null))
                    throw new Exception("SolidWorks could not measure between '" + a.Name2 + "' and '" + b.Name2 + "'.");
                return measure.IsIntersect ? 0.0 : Math.Round(measure.Distance * 1000.0, 4);
            }
            finally { doc.ClearSelection2(true); }
        }

        private void RefuseBrokenMates(ModelDoc2 doc)
        {
            doc.ForceRebuild3(false);
            var broken = new List<string>();
            foreach (var m in AsmMates(doc))
            {
                bool w; int code = m.GetErrorCode2(out w);
                if (code != 0 && !w) broken.Add(m.Name);
            }
            if (broken.Count > 0)
                throw new Exception("Mate(s) " + string.Join(", ", broken.ToArray()) +
                    " are broken: the parts they should hold can drift, so stepping the joint means nothing. Repair them, or delete_mate and add them again.");
        }

        private IDimension JointDimension(ModelDoc2 doc, Dictionary<string, object> p)
        {
            string name = GetS(p, "dimension_name", GetS(p, "dimension", ""));
            if (name.Length == 0) throw new Exception("Give 'dimension_name': a mate dimension from add_mate / list_components.");
            var dim = doc.Parameter(name) as IDimension;
            if (dim == null) throw new Exception("No dimension '" + name + "' in this assembly.");
            return dim;
        }

        /// <summary>Write a joint dimension in user units (mm or degrees); returns the value read back.</summary>
        private static double WriteJointDimension(ModelDoc2 doc, IDimension dim, double userValue)
        {
            bool angular = false; try { angular = dim.GetType() == 1; } catch { }
            dim.SystemValue = angular ? userValue * Math.PI / 180.0 : userValue / 1000.0;
            doc.EditRebuild3();
            return angular ? dim.SystemValue * 180.0 / Math.PI : dim.SystemValue * 1000.0;
        }

        private static bool DimIsAngular(IDimension dim)
        {
            try { return dim.GetType() == 1; } catch { return false; }
        }

        private static List<string[]> ParsePairs(Dictionary<string, object> p, string key)
        {
            var pairs = new List<string[]>();
            if (!p.ContainsKey(key) || p[key] == null) return pairs;
            var outer = UnwrapArray(p[key]) as object[];
            if (outer == null) return pairs;
            foreach (var item in outer)
            {
                var inner = UnwrapArray(item) as object[];
                if (inner == null || inner.Length != 2)
                    throw new Exception("'" + key + "' takes component pairs [[a, b], ...].");
                pairs.Add(new string[] { Convert.ToString(inner[0]), Convert.ToString(inner[1]) });
            }
            return pairs;
        }

        private Dictionary<string, object> CheckMotion(Dictionary<string, object> p)
        {
            var values = GetDoubleList(p, "values");
            if (values == null || values.Count == 0)
                throw new Exception("Give the values to step through, e.g. [30, 60, 90].");
            var pairs = ParsePairs(p, "distances");
            IAssemblyDoc asm; var doc = RequireAssemblyDoc(out asm);
            var pairComps = new List<IComponent2[]>();
            foreach (var pr in pairs)
                pairComps.Add(new IComponent2[] { AsmComponentByName(asm, pr[0]), AsmComponentByName(asm, pr[1]) });
            RefuseBrokenMates(doc);
            var dim = JointDimension(doc, p);
            bool angular = DimIsAngular(dim);
            double original = angular ? dim.SystemValue * 180.0 / Math.PI : dim.SystemValue * 1000.0;
            var comps = AsmComponents(asm);
            var start = new Dictionary<string, double[]>();
            foreach (var c in comps) start[c.Name2] = CompTransformData(c);
            var moving = new HashSet<string>();
            var steps = new List<Dictionary<string, object>>();
            try
            {
                foreach (double v in values)
                {
                    double applied = WriteJointDimension(doc, dim, v);
                    if (Math.Abs(applied - v) > 1e-6)
                        throw new Exception("The dimension did not take " + v + " (it reads " + Math.Round(applied, 4) +
                            "): is it a driven dimension?");
                    foreach (var c in comps)
                    {
                        var now = CompTransformData(c);
                        var before = start[c.Name2];
                        bool moved = false;
                        for (int i = 0; i < 9 && !moved; i++) if (Math.Abs(now[i] - before[i]) > 1e-6) moved = true;
                        for (int i = 9; i < 12 && !moved; i++) if (Math.Abs(now[i] - before[i]) > 1e-6) moved = true;
                        if (moved) moving.Add(c.Name2);
                    }
                    var step = new Dictionary<string, object>();
                    step["value"] = v;
                    step["rebuild_ok"] = true;
                    step["interferences"] = InterferencePairs(asm);
                    if (pairComps.Count > 0)
                    {
                        var ds = new List<Dictionary<string, object>>();
                        for (int i = 0; i < pairComps.Count; i++)
                        {
                            var d = new Dictionary<string, object>();
                            d["between"] = new List<string> { pairComps[i][0].Name2, pairComps[i][1].Name2 };
                            d["distance_mm"] = CompDistanceMm(doc, pairComps[i][0], pairComps[i][1]);
                            ds.Add(d);
                        }
                        step["distances"] = ds;
                    }
                    steps.Add(step);
                }
            }
            finally { try { WriteJointDimension(doc, dim, original); } catch { } }
            bool anyDifferent = false;
            foreach (double v in values) if (Math.Abs(v - original) > 1e-9) anyDifferent = true;
            if (moving.Count == 0 && anyDifferent)
                throw new Exception("Stepping the dimension through the values moved no component: its mate holds nothing any more (suppressed, or a face it used is gone); list_components shows it.");
            bool clashFree = true;
            foreach (var s in steps) if (((List<Dictionary<string, object>>)s["interferences"]).Count > 0) clashFree = false;
            var smallest = new List<Dictionary<string, object>>();
            for (int i = 0; i < pairs.Count; i++)
            {
                double best = double.MaxValue; double atValue = 0;
                foreach (var s in steps)
                {
                    var ds = (List<Dictionary<string, object>>)s["distances"];
                    double d = (double)ds[i]["distance_mm"];
                    if (d < best) { best = d; atValue = (double)s["value"]; }
                }
                var e = new Dictionary<string, object>();
                e["between"] = new List<string> { pairComps[i][0].Name2, pairComps[i][1].Name2 };
                e["distance_mm"] = best;
                e["at_value"] = atValue;
                smallest.Add(e);
            }
            var res = new Dictionary<string, object>();
            res["ok"] = true;
            res["dimension"] = ShortDimName(dim.FullName);
            res["unit"] = angular ? "deg" : "mm";
            res["steps"] = steps;
            var movingList = new List<string>(moving); movingList.Sort();
            res["moving"] = movingList;
            res["clash_free"] = clashFree;
            res["smallest_distances"] = smallest;
            return res;
        }

        // ---------- swept region (simplified: per-step sections) ----------

        private Dictionary<string, object> SweptRegion(Dictionary<string, object> p)
        {
            var values = GetDoubleList(p, "values");
            if (values == null || values.Count == 0)
                throw new Exception("Give the values to step through, e.g. [30, 60, 90].");
            var heights = GetDoubleList(p, "heights_mm");
            if (heights == null || heights.Count == 0)
                throw new Exception("Give the heights to cut at, e.g. [-19.2] or a few inside a layer.");
            string axisKey = GetS(p, "axis", "z").Trim().ToLowerInvariant();
            int axis = axisKey == "x" ? 0 : axisKey == "y" ? 1 : axisKey == "z" ? 2 : -1;
            if (axis < 0) throw new Exception("Unknown axis '" + axisKey + "'. Use 'x', 'y' or 'z'.");
            IAssemblyDoc asm; var doc = RequireAssemblyDoc(out asm);
            var comp = AsmComponentByName(asm, GetS(p, "component", ""));
            RefuseBrokenMates(doc);
            var dim = JointDimension(doc, p);
            bool angular = DimIsAngular(dim);
            double original = angular ? dim.SystemValue * 180.0 / Math.PI : dim.SystemValue * 1000.0;
            var startData = CompTransformData(comp);
            bool moved = false;
            bool sawTriangles = false;
            var stepSections = new List<Dictionary<string, object>>();
            int totalLoops = 0;
            try
            {
                foreach (double v in values)
                {
                    double applied = WriteJointDimension(doc, dim, v);
                    if (Math.Abs(applied - v) > 1e-6)
                        throw new Exception("The dimension did not take " + v + " (it reads " + Math.Round(applied, 4) + "): is it a driven dimension?");
                    var now = CompTransformData(comp);
                    for (int i = 0; i < 12; i++) if (Math.Abs(now[i] - startData[i]) > 1e-6) moved = true;
                    var tris = CompTrianglesMm(comp);
                    if (tris.Count > 0) sawTriangles = true;
                    var perHeight = new List<Dictionary<string, object>>();
                    foreach (double h in heights)
                    {
                        var loops = SectionLoops(tris, axis, h);
                        totalLoops += loops.Count;
                        var entry = new Dictionary<string, object>();
                        entry["height_mm"] = h;
                        entry["loops"] = LoopEntries(loops);
                        perHeight.Add(entry);
                    }
                    var step = new Dictionary<string, object>();
                    step["value"] = v;
                    step["sections"] = perHeight;
                    stepSections.Add(step);
                }
            }
            finally { try { WriteJointDimension(doc, dim, original); } catch { } }
            bool anyDifferent = false;
            foreach (double v in values) if (Math.Abs(v - original) > 1e-9) anyDifferent = true;
            if (!moved && anyDifferent)
                throw new Exception("Stepping the dimension moved no part of '" + comp.Name2 + "': its mate holds nothing (suppressed, or a face it used is gone), or it moves something else.");
            if (totalLoops == 0)
                throw new Exception(sawTriangles
                    ? "'" + comp.Name2 + "' does not reach " + axisKey + " = the given heights at any step."
                    : "'" + comp.Name2 + "' produced no tessellation triangles even after a rebuild, so it cannot be sectioned.");
            var res = new Dictionary<string, object>();
            res["ok"] = true;
            res["component"] = comp.Name2;
            res["frame"] = "assembly";
            res["dimension"] = ShortDimName(dim.FullName);
            res["axis"] = axisKey;
            res["heights_mm"] = heights;
            res["note"] = "Simplified port: the section loops of every step are returned separately (not unioned into one outline), in assembly coordinates, without margin.";
            res["steps"] = stepSections;
            return res;
        }

        /// <summary>The component's tessellation triangles in ASSEMBLY mm
        /// (face tessellation in part coords, vertices transformed).</summary>
        // The triangles of a component in assembly coordinates (mm). A part that
        // was only ever opened in the background can carry no tessellation; then
        // show its document once, rebuild, and read again.
        private List<double[]> CompTrianglesMm(IComponent2 comp)
        {
            var tris = CollectCompTriangles(comp);
            if (tris.Count > 0) return tris;
            var model = (ModelDoc2)comp.GetModelDoc2();
            if (model == null) return tris;
            var asmDoc = (ModelDoc2)_sw.ActiveDoc;
            int actErr = 0;
            try
            {
                _sw.ActivateDoc3(model.GetTitle(), false, 0, ref actErr);
                model.EditRebuild3();
                try { model.GraphicsRedraw2(); } catch { }
                tris = CollectCompTriangles(comp);
            }
            catch { }
            finally
            {
                if (asmDoc != null && !object.ReferenceEquals((ModelDoc2)_sw.ActiveDoc, asmDoc))
                {
                    int e2 = 0;
                    try { _sw.ActivateDoc3(asmDoc.GetTitle(), false, 0, ref e2); } catch { }
                }
            }
            return tris;
        }

        private static List<double[]> CollectCompTriangles(IComponent2 comp)
        {
            var tris = new List<double[]>();
            var model = (ModelDoc2)comp.GetModelDoc2();
            if (model == null || (int)model.GetType() != (int)swDocumentTypes_e.swDocPART) return tris;
            var data = CompTransformData(comp);
            var bodiesRaw = ((IPartDoc)model).GetBodies2((int)swBodyType_e.swSolidBody, true) as object[];
            if (bodiesRaw != null)
                foreach (var o in bodiesRaw)
                {
                    var body = o as IBody2; if (body == null) continue;
                    AddFaceTriangles(body, data, true, tris);
                }
            if (tris.Count > 0) return tris;

            // Fallback 1: the component body in the assembly's display context
            // (its faces are the ones being drawn, so they carry tessellation).
            // Its frame is decided from its own box: equal to the assembly box
            // means the points are already in assembly coordinates.
            try
            {
                var cbody = comp.GetBody() as IBody2;
                if (cbody != null)
                {
                    bool apply = true;
                    var cb = cbody.GetBodyBox() as double[];
                    var box = CompBox(comp);
                    if (cb != null && box != null)
                    {
                        var mn = (List<double>)box["min_mm"];
                        var mx = (List<double>)box["max_mm"];
                        double dAsm = Math.Abs(cb[0] * 1000 - mn[0]) + Math.Abs(cb[1] * 1000 - mn[1]) + Math.Abs(cb[2] * 1000 - mn[2])
                                    + Math.Abs(cb[3] * 1000 - mx[0]) + Math.Abs(cb[4] * 1000 - mx[1]) + Math.Abs(cb[5] * 1000 - mx[2]);
                        if (dAsm < 0.01) apply = false;
                    }
                    AddFaceTriangles(cbody, data, apply, tris);
                }
            }
            catch { }
            if (tris.Count > 0) return tris;

            // Fallback 2: an STL round-trip of the part; exporting forces
            // SolidWorks to tessellate, so this always yields triangles.
            string temp = null;
            try
            {
                temp = Path.Combine(Path.GetTempPath(), "swai_comp_" + Guid.NewGuid().ToString("N") + ".stl");
                SaveDocAs(model, temp);
                foreach (var tri in LoadStl(temp))
                {
                    var w = new double[9];
                    for (int k = 0; k < 3; k++)
                    {
                        var p = XformPoint(data, new double[] { tri[3 * k] / 1000.0, tri[3 * k + 1] / 1000.0, tri[3 * k + 2] / 1000.0 });
                        w[3 * k] = p[0] * 1000.0; w[3 * k + 1] = p[1] * 1000.0; w[3 * k + 2] = p[2] * 1000.0;
                    }
                    tris.Add(w);
                }
            }
            catch { }
            finally { if (temp != null) try { File.Delete(temp); } catch { } }
            return tris;
        }

        private static void AddFaceTriangles(IBody2 body, double[] data, bool apply, List<double[]> tris)
        {
            var fs = body.GetFaces() as object[];
            if (fs == null) return;
            foreach (var fo in fs)
            {
                var face = fo as Face2; if (face == null) continue;
                var corners = TessDoubles(face.GetTessTriangles(true));
                if (corners == null) continue;
                for (int t = 0; t + 8 < corners.Length; t += 9)
                {
                    var tri = new double[9];
                    for (int k = 0; k < 3; k++)
                    {
                        var src = new double[] { corners[t + 3 * k], corners[t + 3 * k + 1], corners[t + 3 * k + 2] };
                        var w = apply ? XformPoint(data, src) : src;
                        tri[3 * k] = w[0] * 1000.0; tri[3 * k + 1] = w[1] * 1000.0; tri[3 * k + 2] = w[2] * 1000.0;
                    }
                    tris.Add(tri);
                }
            }
        }
    }
}
