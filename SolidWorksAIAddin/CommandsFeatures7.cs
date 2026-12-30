using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using SolidWorks.Interop.sldworks;
using SolidWorks.Interop.swconst;

namespace SolidWorksAIAddin
{
    /// <summary>
    /// Batch 3 (second file) of the hjbaard/solidworks-mcp port (MIT - see
    /// NOTICE.md): drawings, 3D-printability, and the mesh section tools.
    /// The section engine (triangle soup -> plane -> stitched loops) is a
    /// direct port of hjbaard's geometry code and is shared with
    /// swept_region in CommandsFeatures6.cs.
    ///
    /// Deliberate simplifications vs hjbaard (documented, not silent):
    /// - slice_mesh / compare_with_mesh read STL only (no 3MF, no 'build'
    ///   frame); the part side of a comparison is measured through an STL
    ///   export at SolidWorks' default quality, not 'fine'.
    /// - check_printability ports overhangs and islands exactly; the
    ///   unsupported-edge scan and the min_wall_mm ray sampling are not
    ///   ported (min_wall_mm is refused loudly instead of ignored).
    /// - make_drawing uses the '*Isometric' standard view name (English
    ///   installs) instead of resolving the localized name.
    /// </summary>
    public partial class Commands
    {
        private Dictionary<string, object> ExecutePorted7(string action, Dictionary<string, object> p)
        {
            switch (action)
            {
                case "make_drawing":        return MakeDrawing(p);
                case "check_printability":  return CheckPrintability(p);
                case "slice_mesh":          return SliceMesh(p);
                case "compare_with_mesh":   return CompareWithMesh(p);
                default: return ExecuteSheetMetal(action, p);
            }
        }

        // ---------- shared save helper ----------

        private static void SaveDocAs(ModelDoc2 doc, string path)
        {
            string dir = Path.GetDirectoryName(Path.GetFullPath(path));
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
            int errors = 0, warnings = 0;
            bool ok = ((IModelDocExtension)doc.Extension).SaveAs(path,
                (int)swSaveAsVersion_e.swSaveAsCurrentVersion,
                (int)swSaveAsOptions_e.swSaveAsOptions_Silent,
                null, ref errors, ref warnings);
            if (!ok) throw new Exception("SaveAs failed for '" + path + "', error code: " + errors);
        }

        // ---------- make_drawing ----------

        private Dictionary<string, object> MakeDrawing(Dictionary<string, object> p)
        {
            string path = GetS(p, "path", "");
            string ext = Path.GetExtension(path ?? "").ToLowerInvariant();
            if (ext != ".pdf" && ext != ".slddrw")
                throw new Exception("A drawing is saved as .pdf or .slddrw (got '" + path + "').");
            var doc = RequireDoc();
            if ((int)doc.GetType() != (int)swDocumentTypes_e.swDocPART)
                throw new Exception("make_drawing works on the current PART.");
            string partPath = doc.GetPathName();
            if (string.IsNullOrEmpty(partPath))
                throw new Exception("Save the part first (save_as): the drawing refers to its file.");
            string template = _sw.GetUserPreferenceStringValue((int)swUserPreferenceStringValue_e.swDefaultTemplateDrawing);
            if (string.IsNullOrEmpty(template))
                throw new Exception("No default drawing template is set in SolidWorks (Tools > Options > Default Templates).");
            string abs = Path.GetFullPath(path);
            if (File.Exists(abs) && !GetBool(p, "overwrite", false))
                throw new Exception("'" + abs + "' already exists. Call again with overwrite=true if replacing it is intended.");
            var drawing = (ModelDoc2)_sw.NewDocument(template, 6, 0.0, 0.0); // 6 = A4 (hjbaard-verified)
            if (drawing == null)
                throw new Exception("SolidWorks could not start a drawing from the template '" + template + "'.");
            var views = new List<string>();
            int dimCount = 0;
            string scale = "";
            try
            {
                var dd = (IDrawingDoc)drawing;
                if (!dd.Create1stAngleViews2(partPath))
                    throw new Exception("SolidWorks could not place the front, top and right views.");
                var iso = dd.CreateDrawViewFromModelView3(partPath, "*Isometric", 0.24, 0.16, 0.0) as IView;
                if (iso == null) throw new Exception("SolidWorks could not place the isometric view.");
                iso.UseSheetScale = 1; // int in the SW2026 interop (0/1)
                // 0 = entire model; 32776 = dimensions (8 | 32768); duplicates off
                var ann = dd.InsertModelAnnotations3(0, 32776, true, true, false, false) as object[];
                dimCount = ann != null ? ann.Length : 0;
                var view = dd.GetFirstView() as IView; // the sheet itself comes first
                if (view != null) view = view.GetNextView() as IView;
                while (view != null) { views.Add(view.GetName2()); view = view.GetNextView() as IView; }
                var props = (double[])((ISheet)dd.GetCurrentSheet()).GetProperties2();
                scale = props[2].ToString("0.###", CultureInfo.InvariantCulture) + ":" + props[3].ToString("0.###", CultureInfo.InvariantCulture);
                SaveDocAs(drawing, abs);
            }
            finally
            {
                try { _sw.CloseDoc(drawing.GetTitle()); } catch { }
            }
            var res = new Dictionary<string, object>();
            res["ok"] = true;
            res["path"] = abs;
            res["bytes"] = new FileInfo(abs).Length;
            res["views"] = views;
            res["dimensions"] = dimCount;
            res["scale"] = scale;
            return res;
        }

        // ---------- check_printability ----------

        private sealed class PrintTri
        {
            public int Face; public double[] A, B, C, N;
        }

        // GetTessTriangles / GetTessNorms come back as VARIANT arrays in the
        // .NET interop (object[] of doubles, sometimes float[]), not double[]:
        // a plain 'as double[]' silently yields null and zero triangles.
        private static double[] TessDoubles(object o)
        {
            if (o == null) return null;
            var d = o as double[]; if (d != null) return d;
            var f = o as float[];
            if (f != null)
            {
                var r = new double[f.Length];
                for (int i = 0; i < f.Length; i++) r[i] = f[i];
                return r;
            }
            var arr = o as Array;
            if (arr != null)
            {
                var r = new double[arr.Length];
                int i = 0;
                foreach (object item in arr)
                {
                    try { r[i++] = Convert.ToDouble(item, System.Globalization.CultureInfo.InvariantCulture); }
                    catch { r[i++] = 0; }
                }
                return r;
            }
            return null;
        }

        private static List<PrintTri> FaceTriangles(Face2 face, int faceIndex)
        {
            var list = new List<PrintTri>();
            var corners = TessDoubles(face.GetTessTriangles(true));
            var norms = TessDoubles(face.GetTessNorms());
            if (corners == null || norms == null) return list;
            for (int t = 0; t + 8 < corners.Length && t + 8 < norms.Length; t += 9)
            {
                var tri = new PrintTri { Face = faceIndex };
                tri.A = new double[] { corners[t] * 1000, corners[t + 1] * 1000, corners[t + 2] * 1000 };
                tri.B = new double[] { corners[t + 3] * 1000, corners[t + 4] * 1000, corners[t + 5] * 1000 };
                tri.C = new double[] { corners[t + 6] * 1000, corners[t + 7] * 1000, corners[t + 8] * 1000 };
                var n = new double[3];
                for (int k = 0; k < 3; k++) for (int i = 0; i < 3; i++) n[i] += norms[t + 3 * k + i];
                double len = Math.Sqrt(n[0] * n[0] + n[1] * n[1] + n[2] * n[2]);
                if (len == 0) continue;
                tri.N = new double[] { n[0] / len, n[1] / len, n[2] / len };
                list.Add(tri);
            }
            return list;
        }

        private static double TriArea(double[] a, double[] b, double[] c)
        {
            double ux = b[0] - a[0], uy = b[1] - a[1], uz = b[2] - a[2];
            double vx = c[0] - a[0], vy = c[1] - a[1], vz = c[2] - a[2];
            double cx = uy * vz - uz * vy, cy = uz * vx - ux * vz, cz = ux * vy - uy * vx;
            return Math.Sqrt(cx * cx + cy * cy + cz * cz) / 2.0;
        }

        private static double Dot3(double[] a, double[] b) { return a[0] * b[0] + a[1] * b[1] + a[2] * b[2]; }

        private Dictionary<string, object> CheckPrintability(Dictionary<string, object> p)
        {
            if (p.ContainsKey("min_wall_mm") && p["min_wall_mm"] != null)
                throw new Exception("min_wall_mm is not ported yet: this build checks overhangs and islands only.");
            double[] up; string side;
            ParseFaceSelector(GetS(p, "up", "+z"), out up, out side);
            double limit = Get(p, "overhang_deg", 45.0);
            if (!(limit > 0 && limit < 90)) throw new Exception("overhang_deg must be between 0 and 90 (got " + limit + ").");
            var doc = RequireDoc();
            var body = SolidBody(doc);
            if (body == null) throw new Exception("The current document has no solid body.");
            var tris = new List<PrintTri>();
            var facesRaw = body.GetFaces() as object[];
            if (facesRaw != null)
                for (int i = 0; i < facesRaw.Length; i++)
                {
                    var f = facesRaw[i] as Face2; if (f == null) continue;
                    tris.AddRange(FaceTriangles(f, i));
                }
            if (tris.Count == 0) throw new Exception("No tessellation triangles: nothing to check.");

            // overhangs (hjbaard's _overhangs, ported exactly)
            double bed = double.MaxValue, maxH = double.MinValue;
            foreach (var t in tris) foreach (var pt in new[] { t.A, t.B, t.C })
            {
                double h = Dot3(pt, up);
                if (h < bed) bed = h;
                if (h > maxH) maxH = h;
            }
            double bedArea = 0;
            var byFace = new Dictionary<int, Dictionary<string, object>>();
            var sums = new Dictionary<int, double[]>();
            foreach (var t in tris)
            {
                double area = TriArea(t.A, t.B, t.C);
                bool onBed = Math.Abs(Dot3(t.A, up) - bed) < 1e-4 && Math.Abs(Dot3(t.B, up) - bed) < 1e-4 && Math.Abs(Dot3(t.C, up) - bed) < 1e-4;
                if (onBed) { bedArea += area; continue; }
                double lean = Math.Asin(Math.Max(0.0, Math.Min(1.0, -Dot3(t.N, up)))) * 180.0 / Math.PI;
                if (lean <= limit + 1e-6) continue;
                Dictionary<string, object> e;
                if (!byFace.TryGetValue(t.Face, out e))
                {
                    e = new Dictionary<string, object> { { "index", t.Face }, { "area_mm2", 0.0 }, { "worst_deg", 0.0 } };
                    byFace[t.Face] = e; sums[t.Face] = new double[3];
                }
                e["area_mm2"] = (double)e["area_mm2"] + area;
                if (lean > (double)e["worst_deg"]) e["worst_deg"] = lean;
                var s = sums[t.Face];
                for (int i = 0; i < 3; i++) s[i] += area * (t.A[i] + t.B[i] + t.C[i]) / 3.0;
            }
            var found = new List<Dictionary<string, object>>(byFace.Values);
            found.Sort(delegate (Dictionary<string, object> a, Dictionary<string, object> b)
            { return ((double)b["area_mm2"]).CompareTo((double)a["area_mm2"]); });
            double overhangTotal = 0;
            foreach (var e in found)
            {
                int idx = (int)e["index"];
                var s = sums[idx]; double area = (double)e["area_mm2"];
                e["area_mm2"] = Math.Round(area, 3);
                e["worst_deg"] = Math.Round((double)e["worst_deg"], 2);
                e["center_mm"] = new List<double> { Math.Round(s[0] / area, 3), Math.Round(s[1] / area, 3), Math.Round(s[2] / area, 3) };
                overhangTotal += area;
            }
            var overhang = new Dictionary<string, object>();
            overhang["limit_deg"] = limit;
            overhang["area_mm2"] = Math.Round(overhangTotal, 3);
            overhang["faces"] = found;

            var res = new Dictionary<string, object>();
            res["ok"] = true;
            res["up"] = GetS(p, "up", "+z");
            res["height_mm"] = Math.Round(maxH - bed, 4);
            res["bed_contact_mm2"] = Math.Round(bedArea, 3);
            res["overhang"] = overhang;
            res["islands"] = PrintIslands(tris, up, bed);
            return res;
        }

        /// <summary>hjbaard's _islands, ported exactly: local low patches of
        /// downward surface with nothing beneath, off the bed.</summary>
        private static List<Dictionary<string, object>> PrintIslands(List<PrintTri> tris, double[] up, double bed)
        {
            Func<double[], string> keyOf = delegate (double[] pt)
            {
                return ((long)Math.Round(pt[0] * 1000)) + "_" + ((long)Math.Round(pt[1] * 1000)) + "_" + ((long)Math.Round(pt[2] * 1000));
            };
            Func<string, double[]> pointOf = delegate (string k)
            {
                var parts = k.Split('_');
                return new double[] { long.Parse(parts[0]) / 1000.0, long.Parse(parts[1]) / 1000.0, long.Parse(parts[2]) / 1000.0 };
            };
            var heights = new Dictionary<string, double>();
            var neighbours = new Dictionary<string, HashSet<string>>();
            var below = new Dictionary<string, bool>();
            var facesAt = new Dictionary<string, HashSet<int>>();
            foreach (var t in tris)
            {
                bool downward = Dot3(t.N, up) < -1e-6;
                var corners = new[] { t.A, t.B, t.C };
                var keys = new string[3];
                for (int k = 0; k < 3; k++)
                {
                    keys[k] = keyOf(corners[k]);
                    heights[keys[k]] = Dot3(pointOf(keys[k]), up);
                    if (!neighbours.ContainsKey(keys[k])) neighbours[keys[k]] = new HashSet<string>();
                    bool b; below.TryGetValue(keys[k], out b); below[keys[k]] = b || downward;
                    if (!facesAt.ContainsKey(keys[k])) facesAt[keys[k]] = new HashSet<int>();
                    if (downward) facesAt[keys[k]].Add(t.Face);
                }
                for (int k = 0; k < 3; k++)
                    for (int j = 0; j < 3; j++)
                        if (j != k) neighbours[keys[k]].Add(keys[j]);
            }
            var order = new List<string>(heights.Keys);
            order.Sort(delegate (string a, string b) { return heights[a].CompareTo(heights[b]); });
            var seen = new HashSet<string>();
            var found = new List<Dictionary<string, object>>();
            foreach (var start in order)
            {
                double level = heights[start];
                if (seen.Contains(start) || level - bed < 1e-3) continue;
                var patch = new HashSet<string> { start };
                var todo = new Stack<string>(); todo.Push(start);
                while (todo.Count > 0)
                {
                    var cur = todo.Pop();
                    foreach (var n in neighbours[cur])
                        if (!patch.Contains(n) && Math.Abs(heights[n] - level) < 1e-3) { patch.Add(n); todo.Push(n); }
                }
                foreach (var m in patch) seen.Add(m);
                bool lower = false;
                foreach (var m in patch) foreach (var n in neighbours[m]) if (heights[n] < level - 1e-3) lower = true;
                bool anyBelow = false;
                foreach (var m in patch) if (below[m]) anyBelow = true;
                if (lower || !anyBelow) continue;
                var faceSet = new SortedSet<int>();
                foreach (var m in patch) foreach (var f in facesAt[m]) faceSet.Add(f);
                var at = new double[3];
                foreach (var m in patch) { var pt = pointOf(m); for (int i = 0; i < 3; i++) at[i] += pt[i]; }
                var entry = new Dictionary<string, object>();
                entry["height_mm"] = Math.Round(level - bed, 3);
                entry["at_mm"] = new List<double> { Math.Round(at[0] / patch.Count, 3), Math.Round(at[1] / patch.Count, 3), Math.Round(at[2] / patch.Count, 3) };
                entry["faces"] = new List<int>(faceSet);
                found.Add(entry);
            }
            return found;
        }

        // ---------- mesh sections: slice_mesh / compare_with_mesh ----------

        private static int ParseAxisLetter(string axis)
        {
            string k = (axis ?? "z").Trim().ToLowerInvariant();
            if (k == "x") return 0;
            if (k == "y") return 1;
            if (k == "z") return 2;
            throw new Exception("Unknown axis '" + axis + "'. Use 'x', 'y' or 'z'.");
        }

        /// <summary>Load an STL (binary or ASCII) as triangles in mm.</summary>
        private static List<double[]> LoadStl(string path)
        {
            var tris = new List<double[]>();
            var bytes = File.ReadAllBytes(path);
            bool binary = false;
            if (bytes.Length >= 84)
            {
                uint count = BitConverter.ToUInt32(bytes, 80);
                if (84L + (long)count * 50L == bytes.Length) binary = true;
            }
            if (binary)
            {
                uint count = BitConverter.ToUInt32(bytes, 80);
                for (uint i = 0; i < count; i++)
                {
                    int rec = 84 + (int)i * 50 + 12;
                    var tri = new double[9];
                    for (int k = 0; k < 9; k++) tri[k] = BitConverter.ToSingle(bytes, rec + 4 * k);
                    tris.Add(tri);
                }
                return tris;
            }
            using (var reader = new StreamReader(path))
            {
                string line; var verts = new List<double>();
                while ((line = reader.ReadLine()) != null)
                {
                    line = line.Trim();
                    if (!line.StartsWith("vertex")) continue;
                    var parts = line.Split(new[] { ' ', '\t' }, StringSplitOptions.RemoveEmptyEntries);
                    if (parts.Length != 4) continue;
                    double x, y, z;
                    if (!double.TryParse(parts[1], NumberStyles.Float, CultureInfo.InvariantCulture, out x)) continue;
                    if (!double.TryParse(parts[2], NumberStyles.Float, CultureInfo.InvariantCulture, out y)) continue;
                    if (!double.TryParse(parts[3], NumberStyles.Float, CultureInfo.InvariantCulture, out z)) continue;
                    verts.Add(x); verts.Add(y); verts.Add(z);
                    if (verts.Count == 9) { tris.Add(verts.ToArray()); verts.Clear(); }
                }
            }
            if (tris.Count == 0) throw new Exception("No triangles read from '" + path + "': not an STL file?");
            return tris;
        }

        private static List<double[]> RequireStl(string path)
        {
            if (string.IsNullOrEmpty(path) || !File.Exists(path)) throw new Exception("No such file: " + path);
            string ext = Path.GetExtension(path).ToLowerInvariant();
            if (ext == ".3mf") throw new Exception("This port reads STL files; export the 3MF as an STL first.");
            if (ext != ".stl") throw new Exception("Expected an .stl file (got '" + path + "').");
            return LoadStl(Path.GetFullPath(path));
        }

        /// <summary>Section a triangle soup by the plane axis=h; returns
        /// closed loops as plane-coordinate point lists ((y,z) across x,
        /// (x,z) across y, (x,y) across z). Port of hjbaard's section().</summary>
        private static List<List<double[]>> SectionLoops(List<double[]> tris, int axis, double h)
        {
            var segments = new List<double[]>();
            foreach (var tri in tris)
            {
                var d = new double[3];
                var plane = new double[3][];
                for (int k = 0; k < 3; k++)
                {
                    var pt = new double[] { tri[3 * k], tri[3 * k + 1], tri[3 * k + 2] };
                    d[k] = pt[axis] - h;
                    plane[k] = axis == 0 ? new double[] { pt[1], pt[2] }
                             : axis == 1 ? new double[] { pt[0], pt[2] }
                             : new double[] { pt[0], pt[1] };
                }
                var pts = new List<double[]>();
                var seenKeys = new HashSet<string>();
                for (int e = 0; e < 3; e++)
                {
                    int a = e, b = (e + 1) % 3;
                    double[] cand = null;
                    if (d[a] * d[b] < 0)
                    {
                        double t = d[a] / (d[a] - d[b]);
                        cand = new double[] { plane[a][0] + t * (plane[b][0] - plane[a][0]), plane[a][1] + t * (plane[b][1] - plane[a][1]) };
                    }
                    else if (Math.Abs(d[a]) <= 1e-7) cand = plane[a];
                    if (cand == null) continue;
                    string kk = ((long)Math.Round(cand[0] * 10000)) + "_" + ((long)Math.Round(cand[1] * 10000));
                    if (seenKeys.Add(kk)) pts.Add(cand);
                }
                if (pts.Count == 2) segments.Add(new double[] { pts[0][0], pts[0][1], pts[1][0], pts[1][1] });
            }
            // stitch segments into loops by shared endpoints
            Func<double, double, string> keyOf = delegate (double u, double v)
            { return ((long)Math.Round(u * 10000)) + "_" + ((long)Math.Round(v * 10000)); };
            var byEnd = new Dictionary<string, List<int>>();
            for (int i = 0; i < segments.Count; i++)
            {
                foreach (var endKey in new[] { keyOf(segments[i][0], segments[i][1]), keyOf(segments[i][2], segments[i][3]) })
                {
                    List<int> lst;
                    if (!byEnd.TryGetValue(endKey, out lst)) { lst = new List<int>(); byEnd[endKey] = lst; }
                    lst.Add(i);
                }
            }
            var used = new bool[segments.Count];
            var loops = new List<List<double[]>>();
            for (int i = 0; i < segments.Count; i++)
            {
                if (used[i]) continue;
                used[i] = true;
                var loop = new List<double[]> { new double[] { segments[i][0], segments[i][1] }, new double[] { segments[i][2], segments[i][3] } };
                string startKey = keyOf(loop[0][0], loop[0][1]);
                while (true)
                {
                    var tail = loop[loop.Count - 1];
                    string tailKey = keyOf(tail[0], tail[1]);
                    if (tailKey == startKey && loop.Count >= 3) break;
                    int next = -1; bool flip = false;
                    List<int> cand;
                    if (byEnd.TryGetValue(tailKey, out cand))
                        foreach (var ci in cand)
                        {
                            if (used[ci]) continue;
                            var s = segments[ci];
                            if (keyOf(s[0], s[1]) == tailKey) { next = ci; flip = false; break; }
                            if (keyOf(s[2], s[3]) == tailKey) { next = ci; flip = true; break; }
                        }
                    if (next < 0) break;
                    used[next] = true;
                    var ns = segments[next];
                    loop.Add(flip ? new double[] { ns[0], ns[1] } : new double[] { ns[2], ns[3] });
                }
                if (loop.Count >= 3 && keyOf(loop[loop.Count - 1][0], loop[loop.Count - 1][1]) == startKey)
                {
                    loop.RemoveAt(loop.Count - 1);
                    if (Math.Abs(LoopArea(loop)) > 1e-9) loops.Add(loop);
                }
            }
            return loops;
        }

        private static double LoopArea(List<double[]> loop)
        {
            double a = 0;
            for (int i = 0; i < loop.Count; i++)
            {
                var p = loop[i]; var q = loop[(i + 1) % loop.Count];
                a += p[0] * q[1] - q[0] * p[1];
            }
            return a / 2.0;
        }

        private static void LoopBox(List<double[]> loop, out double[] mn, out double[] mx)
        {
            mn = new double[] { double.MaxValue, double.MaxValue };
            mx = new double[] { double.MinValue, double.MinValue };
            foreach (var p in loop) for (int i = 0; i < 2; i++) { if (p[i] < mn[i]) mn[i] = p[i]; if (p[i] > mx[i]) mx[i] = p[i]; }
        }

        private static List<Dictionary<string, object>> LoopEntries(List<List<double[]>> loops)
        {
            var entries = new List<Dictionary<string, object>>();
            foreach (var loop in loops)
            {
                var pts = new List<List<double>>();
                foreach (var p in loop) pts.Add(new List<double> { Math.Round(p[0], 3), Math.Round(p[1], 3) });
                double[] mn, mx; LoopBox(loop, out mn, out mx);
                var e = new Dictionary<string, object>();
                e["points"] = pts;
                e["area_mm2"] = Math.Round(Math.Abs(LoopArea(loop)), 3);
                e["min"] = new List<double> { Math.Round(mn[0], 3), Math.Round(mn[1], 3) };
                e["max"] = new List<double> { Math.Round(mx[0], 3), Math.Round(mx[1], 3) };
                entries.Add(e);
            }
            entries.Sort(delegate (Dictionary<string, object> a, Dictionary<string, object> b)
            { return ((double)b["area_mm2"]).CompareTo((double)a["area_mm2"]); });
            return entries;
        }

        private Dictionary<string, object> SliceMesh(Dictionary<string, object> p)
        {
            var tris = RequireStl(GetS(p, "path", ""));
            int axis = ParseAxisLetter(GetS(p, "axis", "z"));
            var heights = GetDoubleList(p, "heights_mm");
            if (heights == null || heights.Count == 0) throw new Exception("Give 'heights_mm': the heights to cut at.");
            var sections = new List<Dictionary<string, object>>();
            foreach (double h in heights)
            {
                var s = new Dictionary<string, object>();
                s["height_mm"] = h;
                s["loops"] = LoopEntries(SectionLoops(tris, axis, h));
                sections.Add(s);
            }
            return new Dictionary<string, object>
            {
                { "ok", true }, { "axis", GetS(p, "axis", "z").Trim().ToLowerInvariant() }, { "sections", sections },
            };
        }

        private Dictionary<string, object> CompareWithMesh(Dictionary<string, object> p)
        {
            var doc = RequireDoc();
            if ((int)doc.GetType() != (int)swDocumentTypes_e.swDocPART)
                throw new Exception("compare_with_mesh works on the current PART.");
            var reference = RequireStl(GetS(p, "path", ""));
            int axis = ParseAxisLetter(GetS(p, "axis", "z"));
            var heights = GetDoubleList(p, "heights_mm");
            if (heights == null || heights.Count == 0) throw new Exception("Give 'heights_mm': the heights to cut at.");
            var offset = new double[3];
            if (p.ContainsKey("offset_mm") && p["offset_mm"] != null)
            {
                var o = GetPoint2(p, "offset_mm");
                if (o != null && o.Length == 3) offset = o;
            }
            if (offset[0] != 0 || offset[1] != 0 || offset[2] != 0)
            {
                var shifted = new List<double[]>();
                foreach (var t in reference)
                {
                    var nt = new double[9];
                    for (int k = 0; k < 3; k++) { nt[3 * k] = t[3 * k] + offset[0]; nt[3 * k + 1] = t[3 * k + 1] + offset[1]; nt[3 * k + 2] = t[3 * k + 2] + offset[2]; }
                    shifted.Add(nt);
                }
                reference = shifted;
            }
            // the part as triangles, through a temp STL export (default quality)
            string temp = Path.Combine(Path.GetTempPath(), "swai_compare_" + Guid.NewGuid().ToString("N") + ".stl");
            List<double[]> part;
            try { SaveDocAs(doc, temp); part = LoadStl(temp); }
            finally { try { if (File.Exists(temp)) File.Delete(temp); } catch { } }

            var sections = new List<Dictionary<string, object>>();
            double worstExtent = 0, worstArea = 0;
            foreach (double h in heights)
            {
                var refLoops = SectionLoops(reference, axis, h);
                var partLoops = SectionLoops(part, axis, h);
                var usedPart = new bool[partLoops.Count];
                var pairs = new List<Dictionary<string, object>>();
                foreach (var rl in refLoops)
                {
                    double[] rmn, rmx; LoopBox(rl, out rmn, out rmx);
                    double rcx = (rmn[0] + rmx[0]) / 2, rcy = (rmn[1] + rmx[1]) / 2;
                    int bestIdx = -1; double bestDist = double.MaxValue;
                    for (int i = 0; i < partLoops.Count; i++)
                    {
                        if (usedPart[i]) continue;
                        double[] pmn, pmx; LoopBox(partLoops[i], out pmn, out pmx);
                        double dx = (pmn[0] + pmx[0]) / 2 - rcx, dy = (pmn[1] + pmx[1]) / 2 - rcy;
                        double dist = dx * dx + dy * dy;
                        if (dist < bestDist) { bestDist = dist; bestIdx = i; }
                    }
                    if (bestIdx < 0) continue;
                    usedPart[bestIdx] = true;
                    var pl = partLoops[bestIdx];
                    double[] pmn2, pmx2; LoopBox(pl, out pmn2, out pmx2);
                    double areaRef = Math.Abs(LoopArea(rl)), areaPart = Math.Abs(LoopArea(pl));
                    double extent = Math.Max(
                        Math.Max(Math.Abs(rmn[0] - pmn2[0]), Math.Abs(rmx[0] - pmx2[0])),
                        Math.Max(Math.Abs(rmn[1] - pmn2[1]), Math.Abs(rmx[1] - pmx2[1])));
                    var pair = new Dictionary<string, object>();
                    pair["area_ref_mm2"] = Math.Round(areaRef, 3);
                    pair["area_part_mm2"] = Math.Round(areaPart, 3);
                    pair["area_diff_mm2"] = Math.Round(Math.Abs(areaRef - areaPart), 3);
                    pair["max_extent_diff_mm"] = Math.Round(extent, 4);
                    pair["centroid_shift_mm"] = Math.Round(Math.Sqrt(bestDist), 4);
                    pairs.Add(pair);
                    if (extent > worstExtent) worstExtent = extent;
                    if (Math.Abs(areaRef - areaPart) > worstArea) worstArea = Math.Abs(areaRef - areaPart);
                }
                int onlyRef = refLoops.Count - pairs.Count;
                int onlyPart = 0; foreach (var u in usedPart) if (!u) onlyPart++;
                var s = new Dictionary<string, object>();
                s["height_mm"] = h;
                s["pairs"] = pairs;
                s["loops_only_in_reference"] = onlyRef;
                s["loops_only_in_part"] = onlyPart;
                sections.Add(s);
            }
            var res = new Dictionary<string, object>();
            res["ok"] = true;
            res["axis"] = GetS(p, "axis", "z").Trim().ToLowerInvariant();
            res["sections"] = sections;
            res["worst_extent_diff_mm"] = Math.Round(worstExtent, 4);
            res["worst_area_diff_mm2"] = Math.Round(worstArea, 4);
            res["note"] = "The part is measured through an STL export at SolidWorks' default quality, so curved walls differ by up to the tessellation's chord error.";
            return res;
        }
    }
}
