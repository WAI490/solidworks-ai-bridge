using System;
using System.Collections;
using System.Collections.Generic;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Threading.Tasks;
using System.Web.Script.Serialization;

namespace SolidWorksAIAddin
{
    /// <summary>
    /// Minimal Gemini API client with function calling, used by the in-SolidWorks
    /// chat pane. The model gets the same bridge actions the MCP server exposes;
    /// every function call is executed locally through Commands (on the SW main
    /// thread, via the executor delegate) and the result is sent back to the
    /// model, until the model answers with plain text.
    ///
    /// Model note (field lesson, 2026-11-19): pin gemini-2.5-flash. The Gemini 3
    /// preview models returned empty responses from this user's connection.
    /// The API key is only ever read from the GEMINI_API_KEY environment
    /// variable or typed into the pane - never stored in code or project files.
    /// </summary>
    public class GeminiChatClient
    {
        private readonly string _apiKey;
        private readonly string _model;
        private readonly Func<string, Dictionary<string, object>, Dictionary<string, object>> _executor;
        private readonly Action<string> _onToolTrace;
        private readonly JavaScriptSerializer _json = new JavaScriptSerializer();
        private readonly List<object> _contents = new List<object>();
        private static bool _tlsSet;

        // internal: shared with OpenAiChatClient so both providers brief the
        // model identically and declare the exact same tools.
        internal const string SystemInstruction =
            "You are an AI assistant embedded inside SolidWorks, in a chat pane of the " +
            "'SolidWorks AI Bridge' add-in. You control SolidWorks through the provided " +
            "tools. All dimensions are in millimetres. Build exactly what the user asks, " +
            "then verify with get_mass_properties when a volume can be checked, and report " +
            "the measured values. If a tool returns ok:false, read its error, try a sensible " +
            "fix once, otherwise explain the problem to the user. Keep final answers short " +
            "and concrete. Reply in the same language the user writes in (Persian or English).";

        public GeminiChatClient(
            string apiKey,
            string model,
            Func<string, Dictionary<string, object>, Dictionary<string, object>> executor,
            Action<string> onToolTrace)
        {
            _apiKey = apiKey;
            _model = string.IsNullOrWhiteSpace(model) ? "gemini-2.5-flash" : model.Trim();
            _executor = executor;
            _onToolTrace = onToolTrace;
            if (!_tlsSet)
            {
                try { ServicePointManager.SecurityProtocol |= SecurityProtocolType.Tls12; } catch { }
                _tlsSet = true;
            }
        }

        public void ClearHistory() => _contents.Clear();

        /// <summary>Send one user message; run tool calls until the model answers in text.</summary>
        public async Task<string> SendAsync(string userText)
        {
            _contents.Add(Obj("role", "user", "parts", new List<object> { Obj("text", userText) }));

            for (int round = 0; round < 20; round++)
            {
                var response = await GenerateContentAsync().ConfigureAwait(true);
                var content = ExtractModelContent(response);
                if (content == null)
                    return "(The model returned an empty response. Wait a few seconds and try again.)";
                _contents.Add(content);

                var calls = new List<Dictionary<string, object>>();
                var texts = new List<string>();
                // Some models (flash-lite especially) occasionally return a
                // content block with no "parts" key at all - treat it as an
                // empty response instead of dying with KeyNotFoundException.
                var partsList = content.ContainsKey("parts") ? content["parts"] as ArrayList : null;
                if (partsList == null)
                    return "(The model returned an empty response. Wait a few seconds and try again.)";
                foreach (var partObj in partsList)
                {
                    var part = (Dictionary<string, object>)partObj;
                    if (part.ContainsKey("text") && part["text"] is string)
                        texts.Add((string)part["text"]);
                    else if (part.ContainsKey("functionCall"))
                        calls.Add((Dictionary<string, object>)part["functionCall"]);
                }

                if (calls.Count == 0)
                    return string.Join("\n", texts.ToArray());

                var responseParts = new List<object>();
                foreach (var call in calls)
                {
                    string name = call.ContainsKey("name") ? (string)call["name"] : "";
                    var args = call.ContainsKey("args") && call["args"] is Dictionary<string, object>
                        ? (Dictionary<string, object>)call["args"]
                        : new Dictionary<string, object>();

                    _onToolTrace?.Invoke("tool: " + name);
                    Dictionary<string, object> result;
                    try
                    {
                        result = _executor(name, args)
                                 ?? new Dictionary<string, object> { { "ok", false }, { "error", "No result." } };
                    }
                    catch (Exception ex)
                    {
                        result = new Dictionary<string, object> { { "ok", false }, { "error", ex.Message } };
                    }
                    bool ok = result.ContainsKey("ok") && result["ok"] is bool && (bool)result["ok"];
                    string traceLine = "tool: " + name + (ok ? " -> ok" : " -> FAILED");
                    if (!ok && result.ContainsKey("error"))
                        traceLine += ": " + result["error"]; // show WHY in the pane - vital for debugging
                    _onToolTrace?.Invoke(traceLine);

                    responseParts.Add(Obj("functionResponse",
                        Obj("name", name, "response", result)));
                }
                _contents.Add(Obj("role", "user", "parts", responseParts));
            }
            return "(Stopped after 20 tool rounds. Ask me to continue if the task is unfinished.)";
        }

        private async Task<Dictionary<string, object>> GenerateContentAsync()
        {
            var body = Obj(
                "systemInstruction", Obj("parts", new List<object> { Obj("text", SystemInstruction) }),
                "contents", _contents,
                "tools", new List<object> { Obj("functionDeclarations", BuildFunctionDeclarations()) });

            string url = "https://generativelanguage.googleapis.com/v1beta/models/"
                         + _model + ":generateContent";
            using (var http = new HttpClient { Timeout = TimeSpan.FromSeconds(120) })
            using (var req = new HttpRequestMessage(HttpMethod.Post, url))
            {
                req.Headers.Add("x-goog-api-key", _apiKey);
                req.Content = new StringContent(_json.Serialize(body), Encoding.UTF8, "application/json");
                using (var resp = await http.SendAsync(req).ConfigureAwait(true))
                {
                    string text = await resp.Content.ReadAsStringAsync().ConfigureAwait(true);
                    var parsed = _json.Deserialize<Dictionary<string, object>>(text);
                    if (!resp.IsSuccessStatusCode)
                    {
                        string msg = ExtractErrorMessage(parsed) ?? ("HTTP " + (int)resp.StatusCode);
                        if ((int)resp.StatusCode == 429 && msg.IndexOf("per day", StringComparison.OrdinalIgnoreCase) >= 0)
                            msg += "\n(Free-tier DAILY limit for this model is used up (resets ~11:30 Tehran). " +
                                   "Each model has its own daily bucket - try another model in the Model box, e.g. gemini-2.5-flash-lite.)";
                        else if ((int)resp.StatusCode == 429)
                            msg += "\n(Free-tier quota: wait about a minute, then resend. Nothing is lost.)";
                        throw new InvalidOperationException(msg);
                    }
                    return parsed;
                }
            }
        }

        private static Dictionary<string, object> ExtractModelContent(Dictionary<string, object> response)
        {
            try
            {
                var candidates = response["candidates"] as ArrayList;
                if (candidates == null || candidates.Count == 0) return null;
                var first = (Dictionary<string, object>)candidates[0];
                return first["content"] as Dictionary<string, object>;
            }
            catch { return null; }
        }

        private static string ExtractErrorMessage(Dictionary<string, object> parsed)
        {
            try
            {
                var err = parsed["error"] as Dictionary<string, object>;
                if (err != null && err.ContainsKey("message")) return (string)err["message"];
            }
            catch { }
            return null;
        }

        // ---------- Function declarations: the same actions as the bridge ----------

        internal static List<object> BuildFunctionDeclarations()
        {
            var list = new List<object>();
            list.Add(Fn("get_info", "Info about the active SolidWorks document (title, type, version).", null, null));
            list.Add(Fn("new_part", "Create a new empty Part document.", null, null));
            list.Add(Fn("new_assembly", "Create a new empty Assembly document.", null, null));
            list.Add(Fn("create_box", "Create a rectangular box in the active part (creates a part first if none is open).",
                new[] { "length", "width", "height" },
                new[] { Num("length", "Length in mm (X)"), Num("width", "Width in mm (Y)"), Num("height", "Height in mm (Z)") }));
            list.Add(Fn("create_cylinder", "Create a cylinder in the active part (creates a part first if none is open).",
                new[] { "radius", "height" },
                new[] { Num("radius", "Radius in mm"), Num("height", "Height in mm") }));
            list.Add(Fn("list_features", "List all features in the active document's feature tree.", null, null));
            list.Add(Fn("get_mass_properties", "Measured volume (mm3), mass (g), centre of mass and bounding box of the active part. Use it to verify a build.", null, null));
            list.Add(Fn("save_as", "Save the active document to a full file path, e.g. C:\\Users\\sys\\Part1.sldprt.",
                new[] { "path" }, new[] { Str("path", "Full file path") }));
            list.Add(Fn("export_file", "Export the active document; the extension decides the format (.STL, .STEP, .IGES...).",
                new[] { "path" }, new[] { Str("path", "Full file path incl. extension") }));
            list.Add(Fn("save_screenshot", "Save a BMP screenshot of the active document to a full file path.",
                new[] { "path" }, new[] { Str("path", "Full file path, .bmp") }));
            list.Add(Fn("open", "Open an existing SolidWorks file (.SLDPRT/.SLDASM/.SLDDRW) by full path.",
                new[] { "path" }, new[] { Str("path", "Full file path") }));
            list.Add(Fn("rebuild", "Force-rebuild the active document.", null, null));
            list.Add(Fn("close_active", "Close the active document without saving.", null, null));
            list.Add(Fn("selftest", "Health check: builds a 10 mm cube in a throwaway part, verifies its volume is 1000 mm3, closes it unsaved.", null, null));

            // Batch-1 tools ported from hjbaard/solidworks-mcp (MIT).
            // Frame: parts are centred on the origin in X/Y and grow towards
            // +Z; holes are drilled on the +Z (top) face at global (x, y).
            list.Add(FnFull("add_disc", "Create a disc (short cylinder) in the active part.",
                Obj("radius", Num("", "Radius in mm"), "thickness", Num("", "Thickness in mm")),
                new[] { "radius", "thickness" }));
            list.Add(FnFull("add_cone", "Create a cone (top_radius 0) or frustum by revolving a profile.",
                Obj("bottom_radius", Num("", "Bottom radius in mm"), "top_radius", Num("", "Top radius in mm (0 = sharp cone)"), "height", Num("", "Height in mm")),
                new[] { "bottom_radius", "height" }));
            list.Add(FnFull("add_extruded_profile_on_plane", "Extrude a closed polygon profile on a datum plane ('front', 'top' or 'right'). Points are [x, y] pairs in mm in the plane's sketch coordinates; the polygon is auto-closed. Use for brackets, polygons and other prismatic shapes.",
                Obj("points", Points("List of [x, y] points in mm"), "depth", Num("", "Extrude depth in mm"), "plane", Str("", "Datum plane: front, top or right"), "reverse", Bool("Extrude against the plane normal")),
                new[] { "points", "depth" }));
            list.Add(FnFull("cut_profile_through_plane", "Cut a closed polygon profile through the whole part, sketched on a datum plane ('front', 'top' or 'right').",
                Obj("points", Points("List of [x, y] points in mm"), "plane", Str("", "Datum plane: front, top or right"), "reverse", Bool("Cut in the opposite direction")),
                new[] { "points" }));
            list.Add(FnFull("add_revolved_profile", "Revolve a closed polygon profile around an axis. With axis 'y' (default) each point is [radial distance >= 0, height]; with axis 'x' the two swap.",
                Obj("points", Points("List of [x, y] points in mm"), "angle", Num("", "Revolve angle in degrees (default 360)"), "axis", Str("", "Axis: 'y' (default) or 'x'")),
                new[] { "points" }));
            list.Add(FnFull("add_hole", "Drill a hole on the top (+Z) face at global (x, y) in mm. Through-all unless depth is given.",
                Obj("diameter", Num("", "Hole diameter in mm"), "x", Num("", "X position in mm"), "y", Num("", "Y position in mm"), "depth", Num("", "Blind depth in mm (omit for through-all)")),
                new[] { "diameter", "x", "y" }));
            list.Add(FnFull("add_counterbore_hole", "Counterbore hole on the top (+Z) face at (x, y): flat-bottomed pocket of cbore_diameter x cbore_depth, then the clearance hole through.",
                Obj("clearance_diameter", Num("", "Clearance hole diameter in mm"), "cbore_diameter", Num("", "Counterbore diameter in mm"), "cbore_depth", Num("", "Counterbore depth in mm"), "x", Num("", "X position in mm"), "y", Num("", "Y position in mm")),
                new[] { "clearance_diameter", "cbore_diameter", "cbore_depth", "x", "y" }));
            list.Add(FnFull("add_fillet", "Round edges of the part. Edge selector: 'all', 'x'/'y'/'z' (straight edges parallel to that axis; 'z' = vertical edges of a plate), 'top'/'bottom', or indices like '2,5' from list_edges.",
                Obj("radius", Num("", "Fillet radius in mm"), "edges", Str("", "Edge selector (default 'all')")),
                new[] { "radius" }));
            list.Add(FnFull("add_chamfer", "Chamfer edges (distance back along the face at an angle; 45 deg = symmetric). Edge selectors are the same as add_fillet.",
                Obj("distance", Num("", "Chamfer distance in mm"), "edges", Str("", "Edge selector (default 'all')"), "angle", Num("", "Angle in degrees (default 45)")),
                new[] { "distance" }));
            list.Add(FnFull("add_shell", "Hollow the part to a uniform wall thickness, opening one face ('+z', '-z', '+x', '-x', '+y', '-y').",
                Obj("thickness", Num("", "Wall thickness in mm"), "open_face", Str("", "Face to open (default '+z')")),
                new[] { "thickness" }));
            list.Add(FnFull("add_mirror", "Mirror the whole body (features omitted) or named features about a datum plane ('front', 'top', 'right' or an existing plane name), moved offset mm along its normal.",
                Obj("plane", Str("", "Mirror plane (default 'front')"), "offset", Num("", "Plane offset in mm (default 0)"), "features", ArrStr("Feature names to mirror (omit to mirror the whole body)")),
                null));
            list.Add(FnFull("add_linear_pattern", "Repeat a feature count times, spacing mm apart, along '+x'/'-x'/'+y'/'-y'/'+z'/'-z'. feature_name defaults to the most recent feature.",
                Obj("count", Num("", "Total instance count (>= 2)"), "spacing", Num("", "Spacing in mm"), "direction", Str("", "Direction (default '+x')"), "feature_name", Str("", "Feature to repeat")),
                new[] { "count", "spacing" }));
            list.Add(FnFull("add_circular_pattern", "Repeat a feature count times evenly around 360 degrees. The axis is the cylindrical face nearest (center_x, center_y) - drill a centre hole there first. Bolt circle: centre hole + one bolt hole, then pattern the bolt hole.",
                Obj("count", Num("", "Total instance count (>= 2)"), "center_x", Num("", "Centre X in mm"), "center_y", Num("", "Centre Y in mm"), "feature_name", Str("", "Feature to repeat")),
                new[] { "count", "center_x", "center_y" }));
            list.Add(FnFull("add_plane", "Create a datum plane parallel to a base plane ('front', 'top', 'right') at an offset in mm.",
                Obj("offset", Num("", "Offset in mm"), "base", Str("", "Base plane (default 'front')"), "name", Str("", "Name for the new plane")),
                new[] { "offset" }));
            list.Add(FnFull("set_material", "Set the part material by name from a SolidWorks material database, e.g. 'AISI 304' or '1060 Alloy'.",
                Obj("name", Str("", "Material name"), "database", Str("", "Database path/name (optional)")),
                new[] { "name" }));
            list.Add(FnFull("set_appearance", "Set the document colour: a '#RRGGBB' hex colour or red/green/blue in 0..1, plus optional transparency 0..1.",
                Obj("color", Str("", "Hex colour like '#FF8800'"), "red", Num("", "Red 0..1"), "green", Num("", "Green 0..1"), "blue", Num("", "Blue 0..1"), "transparency", Num("", "Transparency 0..1")),
                null));
            list.Add(FnFull("list_bodies", "List the solid bodies in the active part with face/edge counts.", null, null));
            list.Add(FnFull("list_faces", "List faces of the first solid body: index, type, area, centre; planes include the normal, cylinders the radius and axis.", null, null));
            list.Add(FnFull("list_edges", "List edges of the first solid body: index, type, length, endpoints; lines include the direction, circles the radius and centre. Indices feed add_fillet's edge selector.", null, null));
            list.Add(FnFull("get_bounding_box", "Bounding box of the active part: min/max corners and size in mm.", null, null));
            list.Add(FnFull("measure_distance", "Distance between two [x, y, z] points in mm, with the delta vector.",
                Obj("point1", ArrNum("First point [x, y, z] in mm"), "point2", ArrNum("Second point [x, y, z] in mm")),
                new[] { "point1", "point2" }));
            list.Add(FnFull("delete_feature", "Delete a feature (and its absorbed sketch) by name.",
                Obj("name", Str("", "Feature name")), new[] { "name" }));
            list.Add(FnFull("suppress_feature", "Suppress a feature by name in the current configuration.",
                Obj("name", Str("", "Feature name")), new[] { "name" }));
            list.Add(FnFull("unsuppress_feature", "Unsuppress a feature by name in the current configuration.",
                Obj("name", Str("", "Feature name")), new[] { "name" }));
            return list;
        }

        private static Dictionary<string, object> Fn(string name, string description,
            string[] required, Dictionary<string, object>[] props)
        {
            var fn = Obj("name", name, "description", description);
            if (props != null)
            {
                var properties = new Dictionary<string, object>();
                // props are built in the same order as `required`
                for (int i = 0; i < props.Length; i++)
                    properties[required[i]] = props[i];
                fn["parameters"] = Obj("type", "OBJECT", "properties", properties,
                    "required", new List<object>(required));
            }
            return fn;
        }

        /// <summary>Declaration with an explicit property map and required
        /// list (the older Fn helper marks every property as required, which
        /// does not fit tools with optional parameters).</summary>
        private static Dictionary<string, object> FnFull(string name, string description,
            Dictionary<string, object> properties, string[] required)
        {
            var fn = Obj("name", name, "description", description);
            if (properties != null)
            {
                var pars = Obj("type", "OBJECT", "properties", properties);
                if (required != null && required.Length > 0)
                    pars["required"] = new List<object>(required);
                fn["parameters"] = pars;
            }
            return fn;
        }

        private static Dictionary<string, object> Num(string name, string desc)
            => Obj("type", "NUMBER", "description", desc);

        private static Dictionary<string, object> Str(string name, string desc)
            => Obj("type", "STRING", "description", desc);

        private static Dictionary<string, object> Bool(string desc)
            => Obj("type", "BOOLEAN", "description", desc);

        private static Dictionary<string, object> ArrNum(string desc)
            => Obj("type", "ARRAY", "items", Obj("type", "NUMBER"), "description", desc);

        private static Dictionary<string, object> ArrStr(string desc)
            => Obj("type", "ARRAY", "items", Obj("type", "STRING"), "description", desc);

        private static Dictionary<string, object> Points(string desc)
            => Obj("type", "ARRAY",
                   "items", Obj("type", "ARRAY", "items", Obj("type", "NUMBER")),
                   "description", desc);

        private static Dictionary<string, object> Obj(params object[] keyValues)
        {
            var d = new Dictionary<string, object>();
            for (int i = 0; i + 1 < keyValues.Length; i += 2)
                d[(string)keyValues[i]] = keyValues[i + 1];
            return d;
        }
    }
}
