using System;
using System.Collections.Generic;
using System.Text.RegularExpressions;
using SolidWorks.Interop.sldworks;
using SolidWorks.Interop.swconst;

namespace SolidWorksAIAddin
{
    /// <summary>
    /// Batch 2D of the hjbaard/solidworks-mcp port (MIT - see NOTICE.md):
    /// dimensions, equations, body combine/split and feature reorder.
    /// Semantics follow hjbaard's session.py; the C# call shapes follow
    /// soheil-mp's live-verified services (also MIT): IEquationMgr indexers
    /// (Equation[i] / Value[i] / GlobalVariable[i]), IDimension.GetType()
    /// for angular detection, IFeature.GetErrorCode2 for rebuild failures.
    ///
    /// Deliberate simplifications vs hjbaard (documented, not silent):
    /// - set_dimension has no sketch-point coordinate sign-flip handling and
    ///   no mate-angle wrap: a negative value for a linear dimension is
    ///   refused, as for any other size. The write-verify-restore cycle and
    ///   the "why was it not taken" diagnosis are kept.
    /// - combine_bodies: hjbaard's body-array recipe returns null from C#
    ///   for add/common (soheil-mp hit the same wall). Like soheil-mp, it
    ///   tries a sequence of variants - selection marks with a VT_DISPATCH
    ///   null tool argument (their verified subtract recipe) first, then
    ///   the array shapes - until one creates the feature.
    /// - split_body does NOT use hjbaard's PreSplitBody/PostSplitBody: that
    ///   pair creates nothing from C# on SW2026 (soheil-mp's live finding,
    ///   confirmed on the user's machine 2026-11-20). It uses soheil-mp's
    ///   verified Intersect recipe instead: bodies + plane selected,
    ///   PreIntersect2, PostIntersect(null, merge=false, consume=true).
    /// </summary>
    public partial class Commands
    {
        private Dictionary<string, object> ExecutePorted5(string action, Dictionary<string, object> p)
        {
            switch (action)
            {
                case "list_dimensions":  return ListDimensions(p);
                case "set_dimension":    return SetDimension(p);
                case "list_equations":   return ListEquations();
                case "set_equation":     return SetEquations(p, true);
                case "set_equations":    return SetEquations(p, false);
                case "delete_equation":  return DeleteEquation(p);
                case "combine_bodies":   return CombineBodies(p);
                case "split_body":       return SplitBody(p);
                case "reorder_feature":  return ReorderFeature(p);
                default: return ExecutePorted6(action, p);
            }
        }

        // ---------- shared helpers ----------

        /// <summary>Top-level features plus their sub-features, in tree order.</summary>
        private static List<Feature> AllFeatures(ModelDoc2 doc)
        {
            var list = new List<Feature>();
            var feat = (Feature)doc.FirstFeature();
            while (feat != null)
            {
                list.Add(feat);
                var sub = (Feature)feat.GetFirstSubFeature();
                while (sub != null)
                {
                    list.Add(sub);
                    sub = (Feature)sub.GetNextSubFeature();
                }
                feat = (Feature)feat.GetNextFeature();
            }
            return list;
        }

        /// <summary>Features failing to rebuild (errors, not warnings).</summary>
        private static List<object> FailingFeatures(ModelDoc2 doc)
        {
            var list = new List<object>();
            foreach (var feat in AllFeatures(doc))
            {
                bool warning;
                int code = feat.GetErrorCode2(out warning);
                if (code != 0 && !warning)
                    list.Add(new Dictionary<string, object>
                    {
                        { "name", feat.Name },
                        { "type", feat.GetTypeName2() ?? "" },
                        { "error_code", code }
                    });
            }
            return list;
        }

        private static HashSet<string> FailingNames(ModelDoc2 doc)
        {
            var set = new HashSet<string>();
            foreach (var item in FailingFeatures(doc))
                set.Add((string)((Dictionary<string, object>)item)["name"]);
            return set;
        }

        private static List<object> NewFailures(ModelDoc2 doc, HashSet<string> before)
        {
            var list = new List<object>();
            foreach (var item in FailingFeatures(doc))
                if (!before.Contains((string)((Dictionary<string, object>)item)["name"]))
                    list.Add(item);
            return list;
        }

        private Dictionary<string, Body2> BodiesByName(ModelDoc2 doc)
        {
            var part = doc as PartDoc;
            if (part == null) throw new Exception("Active document is not a part.");
            var map = new Dictionary<string, Body2>();
            var bodies = (object[])part.GetBodies2((int)swBodyType_e.swSolidBody, true);
            if (bodies != null)
                foreach (object bo in bodies)
                {
                    var body = (Body2)bo;
                    map[body.Name] = body;
                }
            return map;
        }

        private static List<object> BodyNames(ModelDoc2 doc)
        {
            var part = doc as PartDoc;
            var list = new List<object>();
            if (part == null) return list;
            var bodies = (object[])part.GetBodies2((int)swBodyType_e.swSolidBody, true);
            if (bodies != null)
                foreach (object bo in bodies) list.Add(((Body2)bo).Name);
            return list;
        }

        // ---------- dimensions ----------

        /// <summary>'D1@Boss@Part1.Part' -> 'D1@Boss': FullName carries a
        /// document suffix that equation left-hand sides do not have, and
        /// hjbaard's names do not either. doc.Parameter accepts both.</summary>
        private static string ShortDimName(string full)
        {
            if (full == null) return null;
            int first = full.IndexOf('@');
            if (first < 0) return full;
            int second = full.IndexOf('@', first + 1);
            if (second < 0) return full;
            string tail = full.Substring(second + 1);
            return tail.Contains(".") ? full.Substring(0, second) : full;
        }

        private IDimension RequireDimension(ModelDoc2 doc, string name)
        {
            var dim = doc.Parameter(name) as IDimension;
            if (dim == null)
                throw new Exception("Dimension '" + name + "' not found. " +
                    "Use the 'D1@<feature>' notation (see list_dimensions).");
            return dim;
        }

        private Dictionary<string, object> ListDimensions(Dictionary<string, object> p)
        {
            var doc = EnsurePart();
            string needle = GetS(p, "contains", "").ToLowerInvariant();
            var list = new List<object>();
            var seen = new HashSet<string>();
            foreach (var feat in AllFeatures(doc))
            {
                var disp = feat.GetFirstDisplayDimension() as IDisplayDimension;
                while (disp != null)
                {
                    var dim = disp.GetDimension2(0) as IDimension;
                    if (dim != null)
                    {
                        bool angular = dim.GetType() == 1; // swDimensionParamTypeDoubleAngular
                        string full = ShortDimName(dim.FullName);
                        if (!seen.Contains(full)
                            && (needle.Length == 0
                                || full.ToLowerInvariant().Contains(needle)
                                || feat.Name.ToLowerInvariant().Contains(needle)))
                        {
                            seen.Add(full);
                            list.Add(new Dictionary<string, object>
                            {
                                { "name", full },
                                { "feature", feat.Name },
                                { "value", Math.Round(angular ? dim.SystemValue * 180.0 / Math.PI
                                                               : dim.SystemValue * 1000.0, 6) },
                                { "unit", angular ? "deg" : "mm" },
                                { "driving", dim.DrivenState == 2 } // swDimensionDriving
                            });
                        }
                    }
                    disp = feat.GetNextDisplayDimension(disp) as IDisplayDimension;
                }
            }
            var res = Ok(list.Count + " dimension(s)", list);
            res["dimensions"] = list;
            res["count"] = list.Count;
            return res;
        }

        /// <summary>Write a dimension's SystemValue and rebuild, retrying once
        /// (SolidWorks now and then ignores a write at random); returns
        /// rebuild_ok. Values are compared by magnitude, as in hjbaard.</summary>
        private static bool WriteDimension(ModelDoc2 doc, IDimension dim, double systemValue)
        {
            bool rebuiltOk = false;
            for (int i = 0; i < 2; i++)
            {
                dim.SystemValue = systemValue;
                rebuiltOk = doc.ForceRebuild3(false);
                if (Math.Abs(Math.Abs(dim.SystemValue) - Math.Abs(systemValue)) < 1e-9) break;
            }
            return rebuiltOk;
        }

        private string WhyNotTaken(ModelDoc2 doc, string name, IDimension dim)
        {
            try
            {
                var em = doc.GetEquationMgr();
                if (em != null)
                    for (int i = 0; i < em.GetCount(); i++)
                    {
                        string lhs = EquationLhs(em.Equation[i]);
                        if (lhs != null && (lhs.Equals(name, StringComparison.OrdinalIgnoreCase)
                            || lhs.Equals(ShortDimName(name), StringComparison.OrdinalIgnoreCase)))
                            return "it follows the equation " + em.Equation[i] +
                                   ": change that with set_equation, or delete_equation";
                    }
            }
            catch { /* diagnosis only */ }
            if (dim.DrivenState != 2)
                return "it is a reference (driven) dimension, which follows the geometry";
            return "it refuses such a value (a size of 0, a negative angle)";
        }

        private Dictionary<string, object> SetDimension(Dictionary<string, object> p)
        {
            var doc = EnsurePart();
            string name = GetS(p, "name");
            if (name.Length == 0) name = GetS(p, "dimension");
            double value = Get(p, "value_mm", double.NaN);
            if (double.IsNaN(value)) value = Get(p, "value", double.NaN);
            if (name.Length == 0 || double.IsNaN(value))
                throw new Exception("set_dimension needs 'name' (e.g. 'D1@Boss-Extrude1') and 'value_mm'.");

            var dim = RequireDimension(doc, name);
            bool angular = dim.GetType() == 1;
            string unit = angular ? "deg" : "mm";
            if (!angular && value < 0)
                throw new Exception("'" + name + "' is a size and cannot be negative (got " +
                    value.ToString("G") + "); only a point's coordinate from the origin takes a sign. The part is as it was.");

            var failingBefore = FailingNames(doc);
            double original = dim.SystemValue;
            double old = angular ? original * 180.0 / Math.PI : original * 1000.0;
            double targetSystem = angular ? value * Math.PI / 180.0 : Mm(value);
            bool rebuiltOk = WriteDimension(doc, dim, targetSystem);
            double applied = angular ? dim.SystemValue * 180.0 / Math.PI : dim.SystemValue * 1000.0;

            if (Math.Abs(applied - value) >= 1e-6)
            {
                WriteDimension(doc, dim, original);
                double restored = angular ? dim.SystemValue * 180.0 / Math.PI : dim.SystemValue * 1000.0;
                if (Math.Abs(restored - old) >= 1e-6)
                    throw new Exception("'" + name + "' did not take " + value.ToString("G") + " " + unit +
                        ", and putting back " + old.ToString("G") + " failed: it reads " +
                        restored.ToString("G") + ". Check the part.");
                throw new Exception("'" + name + "' stays at " + old.ToString("G") + " " + unit +
                    ": SolidWorks did not take " + value.ToString("G") + ", as " +
                    WhyNotTaken(doc, name, dim) + ". The part is as it was.");
            }

            var res = Ok("Dimension " + name + " set to " + applied.ToString("G") + " " + unit, MassInfo(doc));
            res["dimension"] = name;
            res["old_value_" + unit] = Math.Round(old, 6);
            res["requested_value_" + unit] = value;
            res["new_value_" + unit] = Math.Round(applied, 6);
            res["applied"] = true;
            res["rebuild_ok"] = rebuiltOk;
            res["broken_features"] = NewFailures(doc, failingBefore);
            return res;
        }

        // ---------- equations ----------

        private static readonly Regex LhsRegex = new Regex(@"^\s*""([^""]+)""\s*=");
        private static readonly Regex QuotedRegex = new Regex(@"""([^""]+)""");

        /// <summary>The name an equation sets: '"L" = 85' -> 'L'; null if the
        /// text is not of the form '"name" = ...'.</summary>
        private static string EquationLhs(string text)
        {
            if (text == null) return null;
            var m = LhsRegex.Match(text);
            return m.Success ? m.Groups[1].Value : null;
        }

        private static List<string> EquationNames(string text)
        {
            var names = new List<string>();
            if (text == null) return names;
            foreach (Match m in QuotedRegex.Matches(text)) names.Add(m.Groups[1].Value);
            return names;
        }

        private static bool SameEquation(string a, string b)
        {
            if (a == null || b == null) return false;
            string na = Regex.Replace(a, @"\s+", "");
            string nb = Regex.Replace(b, @"\s+", "");
            return na.Equals(nb, StringComparison.OrdinalIgnoreCase);
        }

        private static int EquationIndex(IEquationMgr em, string name)
        {
            for (int i = 0; i < em.GetCount(); i++)
            {
                string lhs = EquationLhs(em.Equation[i]);
                if (lhs != null && lhs.Equals(name, StringComparison.OrdinalIgnoreCase)) return i;
            }
            return -1;
        }

        private IEquationMgr RequireEquations(ModelDoc2 doc)
        {
            var em = doc.GetEquationMgr();
            if (em == null) throw new Exception("No EquationManager available.");
            return em;
        }

        private Dictionary<string, object> ListEquations()
        {
            var doc = RequireDoc();
            var em = RequireEquations(doc);
            // global variable names, for the broken check
            var globals = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var texts = new List<string>();
            for (int i = 0; i < em.GetCount(); i++)
            {
                texts.Add(em.Equation[i] ?? "");
                bool isGlobal = false;
                try { isGlobal = em.GlobalVariable[i]; } catch { }
                if (isGlobal)
                {
                    string lhs = EquationLhs(texts[i]);
                    if (lhs != null) globals.Add(lhs);
                }
            }
            var list = new List<object>();
            for (int i = 0; i < texts.Count; i++)
            {
                object value = null;
                try { value = Math.Round(em.Value[i], 6); } catch { }
                bool global = false;
                try { global = em.GlobalVariable[i]; } catch { }
                bool broken = false;
                foreach (string n in EquationNames(texts[i]))
                    if (!globals.Contains(n) && doc.Parameter(n) == null) { broken = true; break; }
                list.Add(new Dictionary<string, object>
                {
                    { "index", i },
                    { "equation", texts[i] },
                    { "name", EquationLhs(texts[i]) },
                    { "value", value },
                    { "global", global },
                    { "broken", broken }
                });
            }
            var res = Ok(list.Count + " equation(s)", list);
            res["equations"] = list;
            res["count"] = list.Count;
            res["automatic_solve_order"] = em.AutomaticSolveOrder;
            return res;
        }

        private Dictionary<string, object> SetEquations(Dictionary<string, object> p, bool single)
        {
            var doc = RequireDoc();
            List<string> texts;
            if (single)
            {
                string one = GetS(p, "equation");
                if (one.Length == 0) throw new Exception("set_equation needs 'equation', e.g. '\"L\" = 85'.");
                texts = new List<string> { one };
            }
            else
            {
                texts = GetStringList(p, "equations");
                if (texts.Count == 0)
                    throw new Exception("set_equations takes a list of equations, such as ['\"L\" = 85'].");
            }
            // every LHS checked before any change
            var names = new List<string>();
            foreach (string t in texts)
            {
                string lhs = EquationLhs(t);
                if (lhs == null)
                    throw new Exception("An equation is \"name\" = expression, the name in double quotes (got '" + t + "').");
                names.Add(lhs);
            }

            var em = RequireEquations(doc);
            em.AutomaticSolveOrder = true;
            var journal = new List<KeyValuePair<int, string>>(); // index -> previous text (null = added)
            var done = new List<object>();
            try
            {
                for (int k = 0; k < texts.Count; k++)
                {
                    string text = texts[k];
                    int index = EquationIndex(em, names[k]);
                    if (index < 0)
                    {
                        index = em.Add2(em.GetCount(), text, false); // solved by the rebuild below
                        if (index < 0)
                            throw new Exception("SolidWorks refused " + text + ": check the expression and the names in it.");
                        journal.Add(new KeyValuePair<int, string>(index, null));
                    }
                    else
                    {
                        string before = em.Equation[index];
                        em.Equation[index] = text;
                        if (!SameEquation(em.Equation[index], text)) // a refusal keeps the old text, silently
                            throw new Exception("SolidWorks refused " + text + ": check the expression and the names in it.");
                        journal.Add(new KeyValuePair<int, string>(index, before));
                    }
                    done.Add(new Dictionary<string, object>
                    {
                        { "equation", text },
                        { "index", index },
                        { "replaced", journal[journal.Count - 1].Value != null }
                    });
                }
            }
            catch
            {
                for (int j = journal.Count - 1; j >= 0; j--)
                {
                    try
                    {
                        if (journal[j].Value == null) em.Delete(journal[j].Key);
                        else em.Equation[journal[j].Key] = journal[j].Value;
                    }
                    catch { }
                }
                doc.ForceRebuild3(false);
                throw;
            }

            bool rebuiltOk = doc.ForceRebuild3(false);
            var res = Ok(done.Count + " equation(s) set", MassInfo(doc));
            res["equations"] = done;
            res["rebuild_ok"] = rebuiltOk;
            res["failing_features"] = FailingFeatures(doc);
            if (single && done.Count == 1)
            {
                var d0 = (Dictionary<string, object>)done[0];
                res["equation"] = d0["equation"];
                res["index"] = d0["index"];
                res["replaced"] = d0["replaced"];
            }
            return res;
        }

        private Dictionary<string, object> DeleteEquation(Dictionary<string, object> p)
        {
            var doc = RequireDoc();
            var em = RequireEquations(doc);
            int count = em.GetCount();
            int index;
            if (p.ContainsKey("index"))
            {
                index = (int)Math.Round(Get(p, "index", -1));
                if (index < 0 || index >= count)
                    throw new Exception("No equation " + index + ": there are " + count + " (0.." + (count - 1) + ").");
            }
            else
            {
                string key = GetS(p, "equation").Trim();
                if (key.Length == 0) key = GetS(p, "name").Trim();
                int parsed;
                if (int.TryParse(key, out parsed))
                {
                    index = parsed;
                    if (index < 0 || index >= count)
                        throw new Exception("No equation " + index + ": there are " + count + " (0.." + (count - 1) + ").");
                }
                else
                {
                    index = EquationIndex(em, ShortDimName(key.Trim('"')));
                    if (index < 0)
                    {
                        var listed = new List<string>();
                        for (int i = 0; i < count; i++) listed.Add(em.Equation[i]);
                        throw new Exception("No equation sets '" + key + "' (there are: " +
                            (listed.Count > 0 ? string.Join(", ", listed) : "none") + ").");
                    }
                }
            }
            string text = em.Equation[index];
            if (em.Delete(index) < 0)
                throw new Exception("SolidWorks refused to delete " + text + ".");
            bool rebuiltOk = doc.ForceRebuild3(false);
            var res = Ok("Deleted equation " + text, MassInfo(doc));
            res["deleted"] = text;
            res["count"] = em.GetCount();
            res["rebuild_ok"] = rebuiltOk;
            res["failing_features"] = FailingFeatures(doc);
            return res;
        }

        // ---------- combine / split ----------

        private static void SelectBodiesWithMarks(ModelDoc2 doc, string main,
            List<string> toolNames, int mainMark, int toolMark)
        {
            doc.ClearSelection2(true);
            if (!doc.Extension.SelectByID2(main, "SOLIDBODY", 0, 0, 0, false, mainMark, null, 0))
                throw new Exception("Could not select body '" + main + "'.");
            foreach (string n in toolNames)
                if (!doc.Extension.SelectByID2(n, "SOLIDBODY", 0, 0, 0, true, toolMark, null, 0))
                    throw new Exception("Could not select body '" + n + "'.");
        }


        private Dictionary<string, object> CombineBodies(Dictionary<string, object> p)
        {
            var doc = EnsurePart();
            string opKey = GetS(p, "operation").ToLowerInvariant();
            int op; // swBodyOperationType_e
            if (opKey == "add") op = 15903;
            else if (opKey == "subtract") op = 15902;
            else if (opKey == "common") op = 15901;
            else throw new Exception("operation must be one of add, subtract, common (got '" + opKey + "').");

            string main = GetS(p, "main");
            var bodies = BodiesByName(doc);
            if (!bodies.ContainsKey(main))
                throw new Exception("No body '" + main + "' (there are: " +
                    (bodies.Count > 0 ? string.Join(", ", new List<string>(bodies.Keys)) : "none") + ").");
            var toolNames = GetStringList(p, "tools");
            if (toolNames.Count == 0)
                foreach (string n in bodies.Keys) if (n != main) toolNames.Add(n);
            var unknown = new List<string>();
            foreach (string n in toolNames)
                if (!bodies.ContainsKey(n) || n == main) unknown.Add(n);
            if (unknown.Count > 0 || toolNames.Count == 0)
                throw new Exception("Give other bodies of the part to combine with '" + main +
                    "' (there are: " + string.Join(", ", new List<string>(bodies.Keys)) +
                    "; got " + string.Join(", ", toolNames) + ").");

            var toolBodies = new List<object>();
            foreach (string n in toolNames) toolBodies.Add(bodies[n]);
            var allBodies = new List<object> { bodies[main] };
            allBodies.AddRange(toolBodies);
            var fm = doc.FeatureManager;
            Feature feat = null;
            // Variant sequence (soheil-mp's strategy): the marks recipe with a
            // VT_DISPATCH null is their live-verified subtract; the array
            // shapes follow. A refused variant returns null, no side effects.
            var attempts = new List<Func<Feature>>
            {
                () => { SelectBodiesWithMarks(doc, main, toolNames, 1, 2);
                        return fm.InsertCombineFeature(op, null, new System.Runtime.InteropServices.DispatchWrapper(null)) as Feature; },
                () => { doc.ClearSelection2(true);
                        return fm.InsertCombineFeature(op, bodies[main], allBodies.ToArray()) as Feature; },
                () => { doc.ClearSelection2(true);
                        return fm.InsertCombineFeature(op, null, allBodies.ToArray()) as Feature; },
                () => { doc.ClearSelection2(true);
                        return fm.InsertCombineFeature(op, bodies[main], toolBodies.ToArray()) as Feature; },
                () => { SelectBodiesWithMarks(doc, main, toolNames, 2, 2);
                        return fm.InsertCombineFeature(op, null, new System.Runtime.InteropServices.DispatchWrapper(null)) as Feature; },
                () => { SelectBodiesWithMarks(doc, main, toolNames, 0, 0);
                        return fm.InsertCombineFeature(op, null, new System.Runtime.InteropServices.DispatchWrapper(null)) as Feature; },
            };
            foreach (var attempt in attempts)
            {
                try { feat = attempt(); } catch { feat = null; }
                doc.ClearSelection2(true);
                if (feat != null) break;
            }
            if (feat == null)
                throw new Exception("SolidWorks could not " + opKey + " " +
                    string.Join(", ", toolNames) + " and '" + main + "': do they overlap?");
            string featName = GetS(p, "name", "Combine");
            try { feat.Name = featName; } catch { }
            var res = FinishFeature(doc, feat, featName + " created");
            var combined = new List<object> { main };
            foreach (string n in toolNames) combined.Add(n);
            res["combined"] = combined;
            res["bodies"] = BodyNames(doc);
            return res;
        }

        private Dictionary<string, object> SplitBody(Dictionary<string, object> p)
        {
            var doc = EnsurePart();
            string token = GetS(p, "plane");
            if (token.Length == 0) throw new Exception("split_body needs 'plane' (front/top/right or a plane name).");
            string planeName;
            string low = token.ToLowerInvariant();
            if (low == "front" || low == "top" || low == "right") planeName = PlaneName(token);
            else planeName = token;

            var bodies = BodiesByName(doc);
            if (bodies.Count == 0) throw new Exception("The part has no solid body to split.");
            doc.ClearSelection2(true);
            bool first = true;
            foreach (string bodyName in bodies.Keys)
            {
                if (!doc.Extension.SelectByID2(bodyName, "SOLIDBODY", 0, 0, 0, !first, 0, null, 0))
                    throw new Exception("Could not select body '" + bodyName + "'.");
                first = false;
            }
            if (!doc.Extension.SelectByID2(planeName, "PLANE", 0, 0, 0, true, 0, null, 0))
            {
                doc.ClearSelection2(true);
                throw new Exception("Could not select the plane '" + planeName + "'.");
            }
            var regions = doc.FeatureManager.PreIntersect2(false, 0) as object[];
            if (regions == null || regions.Length < 2)
            {
                doc.ClearSelection2(true);
                throw new Exception("The plane '" + planeName + "' does not cut through the part.");
            }
            var feat = doc.FeatureManager.PostIntersect(null, false, true) as Feature;
            doc.ClearSelection2(true);
            if (feat == null)
                throw new Exception("SolidWorks could not split the part along the plane '" + planeName + "'.");
            string featName = GetS(p, "name", "Split");
            try { feat.Name = featName; } catch { }
            var res = FinishFeature(doc, feat, featName + " created");
            res["bodies"] = BodyNames(doc);
            return res;
        }

        // ---------- reorder ----------

        private static List<string> HistoryNames(ModelDoc2 doc)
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

        private Dictionary<string, object> ReorderFeature(Dictionary<string, object> p)
        {
            var doc = RequireDoc();
            string name = GetS(p, "name");
            string before = GetS(p, "before");
            var feature = FindFeature(doc, name);
            if (feature == null) throw new Exception("No feature '" + name + "' in the active document.");
            var target = FindFeature(doc, before);
            if (target == null) throw new Exception("No feature '" + before + "' in the active document.");
            if (feature.Name == target.Name)
                throw new Exception("'" + name + "' cannot move before itself.");

            var names = HistoryNames(doc);
            // land before the target's own sketch, so the two stay together
            string place = target.Name;
            var sub = (Feature)target.GetFirstSubFeature();
            while (sub != null)
            {
                if (names.Contains(sub.Name) && names.IndexOf(sub.Name) < names.IndexOf(place))
                    place = sub.Name;
                sub = (Feature)sub.GetNextSubFeature();
            }

            var ext = doc.Extension;
            var movedAlong = new List<object>();
            if (!ext.ReorderFeature(feature.Name, place, 2)) // swMoveBefore
            {
                // what the feature stands on that sits at/after the place
                var moving = new HashSet<string> { feature.Name };
                var subF = (Feature)feature.GetFirstSubFeature();
                while (subF != null) { moving.Add(subF.Name); subF = (Feature)subF.GetNextSubFeature(); }
                var parents = new HashSet<string>();
                foreach (string m in moving)
                {
                    var mf = FindFeature(doc, m);
                    if (mf == null) continue;
                    var ps = mf.GetParents() as object[];
                    if (ps != null)
                        foreach (object po in ps) parents.Add(((Feature)po).Name);
                }
                int placeIdx = names.IndexOf(place);
                var later = new List<string>();
                foreach (string n in names)
                    if (names.IndexOf(n) >= placeIdx && parents.Contains(n) && !moving.Contains(n))
                        later.Add(n);
                bool allReference = later.Count > 0;
                foreach (string n in later)
                {
                    var lf = FindFeature(doc, n);
                    string t = lf != null ? lf.GetTypeName2() : "";
                    if (t != "RefPlane" && t != "RefAxis" && t != "RefPoint") allReference = false;
                }
                bool moved = false;
                if (allReference)
                {
                    moved = true;
                    foreach (string n in later)
                    {
                        if (!ext.ReorderFeature(n, place, 2)) { moved = false; break; }
                        movedAlong.Add(n);
                    }
                    if (moved && !ext.ReorderFeature(feature.Name, place, 2)) moved = false;
                }
                if (!moved)
                {
                    // restore the original order: each feature before its successor
                    for (int i = 0; i + 1 < names.Count; i++)
                        try { ext.ReorderFeature(names[i], names[i + 1], 2); } catch { }
                    doc.ForceRebuild3(false);
                    throw new Exception("SolidWorks did not move '" + name + "' before '" + before + "'" +
                        (later.Count > 0 ? ": it is built on " + string.Join(", ", later) +
                            ", which would come after it" : "") + ". The part is as it was.");
                }
            }

            bool rebuiltOk = doc.ForceRebuild3(false);
            var res = Ok("Moved " + name + " before " + before, MassInfo(doc));
            var order = new List<object>();
            foreach (string n in HistoryNames(doc)) order.Add(n);
            res["features"] = order;
            res["moved_along"] = movedAlong;
            res["rebuild_ok"] = rebuiltOk;
            res["failing_features"] = FailingFeatures(doc);
            return res;
        }
    }
}
