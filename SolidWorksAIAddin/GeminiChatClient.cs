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
        private static volatile bool _tlsSet;

        // internal: shared with OpenAiChatClient so both providers brief the
        // model identically and declare the exact same tools.
        internal const string SystemInstruction =
            "You are an AI assistant embedded inside SolidWorks, in a chat pane of the " +
            "'SolidWorks AI Bridge' add-in. You control SolidWorks through the provided " +
            "tools. All dimensions are in millimetres. Build exactly what the user asks, " +
            "then verify with get_mass_properties when a volume can be checked, and report " +
            "the measured values. If a tool returns ok:false, do NOT retry it and do NOT " +
            "work around it: report its exact error to the user and stop. save_as, export_file and make_drawing " +
            "refuse to overwrite an existing file: pass overwrite=true ONLY when the user explicitly " +
            "asked to replace that file; if a save is refused because the file exists, report it and " +
            "ask - never retry with overwrite=true on your own. Keep final answers short " +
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

        /// <summary>The pane's work journal (PaneMemory), injected into the
        /// system instruction of every request so a fresh session still
        /// knows the previous works and fixes. Set by the pane; composed
        /// per request, so journal updates apply without rebuilding the
        /// client.</summary>
        public string MemoryContext { get; set; } = "";

        internal static string ComposeSystemInstruction(string memory)
        {
            return string.IsNullOrWhiteSpace(memory)
                ? SystemInstruction
                : SystemInstruction +
                  "\n\n[Memory - journal of previous work in this project, newest last. " +
                  "Use it to continue earlier works and fixes instead of starting over.]\n" + memory;
        }

        /// <summary>One stateless text completion: NO tools, NO shared
        /// history - the pane's planner uses it to draft an execution plan
        /// that the user reviews before the normal tool loop runs it.</summary>
        public async Task<string> CompleteTextAsync(string systemInstruction, string userText)
        {
            var body = Obj(
                "systemInstruction", Obj("parts", new List<object> { Obj("text", systemInstruction) }),
                "contents", new List<object>
                {
                    Obj("role", "user", "parts", new List<object> { Obj("text", userText) })
                });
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
                    Dictionary<string, object> parsed;
                    try { parsed = _json.Deserialize<Dictionary<string, object>>(text); }
                    catch { throw new InvalidOperationException(
                        "The provider returned a non-JSON response (HTTP " + (int)resp.StatusCode + ")."); }
                    if (!resp.IsSuccessStatusCode)
                        throw new InvalidOperationException(
                            ExtractErrorMessage(parsed) ?? ("HTTP " + (int)resp.StatusCode));
                    var content = ExtractModelContent(parsed);
                    var parts = content != null && content.ContainsKey("parts")
                        ? content["parts"] as ArrayList : null;
                    if (parts == null) return "";
                    var sb = new StringBuilder();
                    foreach (var partObj in parts)
                    {
                        var part = partObj as Dictionary<string, object>;
                        if (part != null && part.ContainsKey("text") && part["text"] is string)
                            sb.Append((string)part["text"]);
                    }
                    return sb.ToString();
                }
            }
        }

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
                string stopError = null; // stop-on-error rule: after the first
                // failed tool, nothing else in this batch executes.
                foreach (var call in calls)
                {
                    string name = call.ContainsKey("name") ? (string)call["name"] : "";
                    Dictionary<string, object> result;
                    if (stopError != null)
                    {
                        _onToolTrace?.Invoke("tool: " + name + " -> SKIPPED (stopped after an earlier failure)");
                        result = new Dictionary<string, object> { { "ok", false },
                            { "error", "Not executed: an earlier tool call in this batch failed and execution stopped." } };
                    }
                    else if (call.ContainsKey("args") && !(call["args"] is Dictionary<string, object>))
                    {
                        // Malformed arguments must never degrade into an
                        // empty-args execution with default dimensions.
                        _onToolTrace?.Invoke("tool: " + name);
                        _onToolTrace?.Invoke("tool: " + name + " -> FAILED: arguments were not a JSON object; the call was not executed.");
                        result = new Dictionary<string, object> { { "ok", false },
                            { "error", "Tool arguments were not a JSON object; the call was not executed." } };
                        stopError = "tool '" + name + "' failed: " + result["error"];
                    }
                    else
                    {
                        var args = call.ContainsKey("args")
                            ? (Dictionary<string, object>)call["args"]
                            : new Dictionary<string, object>();
                        _onToolTrace?.Invoke("tool: " + name);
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
                        if (!ok)
                            stopError = "tool '" + name + "' failed: "
                                        + (result.ContainsKey("error") ? result["error"] : "unknown error");
                    }
                    responseParts.Add(Obj("functionResponse",
                        Obj("name", name, "response", result)));
                }
                _contents.Add(Obj("role", "user", "parts", responseParts));
                if (stopError != null)
                    return "(Stopped: " + stopError + " The remaining steps were not executed.)";
            }
            return "(Stopped after 20 tool rounds. Ask me to continue if the task is unfinished.)";
        }

        private async Task<Dictionary<string, object>> GenerateContentAsync()
        {
            var body = Obj(
                "systemInstruction", Obj("parts", new List<object> { Obj("text", ComposeSystemInstruction(MemoryContext)) }),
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
                    Dictionary<string, object> parsed;
                    try { parsed = _json.Deserialize<Dictionary<string, object>>(text); }
                    catch { throw new InvalidOperationException(
                        "The provider returned a non-JSON response (HTTP " + (int)resp.StatusCode + ")."); }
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
            list.Add(FnFull("save_as", "Save the active document to a full file path, e.g. C:\\Users\\sys\\Part1.sldprt. Refuses to overwrite an existing file unless overwrite is true.",
                Obj("path", Str("path", "Full file path"), "overwrite", Bool("Set true ONLY when the user explicitly asked to replace/overwrite the existing file; otherwise omit it - the save will be refused and you must ask the user")),
                new[] { "path" }));
            list.Add(FnFull("export_file", "Export the active document; the extension decides the format (.STL, .STEP, .IGES...). Refuses to overwrite an existing file unless overwrite is true.",
                Obj("path", Str("path", "Full file path incl. extension"), "overwrite", Bool("Set true ONLY when the user explicitly asked to replace/overwrite the existing file; otherwise omit it - the save will be refused and you must ask the user")),
                new[] { "path" }));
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

            // Batch-2A tools ported from hjbaard/solidworks-mcp (MIT): sketch
            // session, profiles with draft/rotate/corner radii, the on-face
            // family (face = direction token like '+z' or '+z:inner', plus a
            // 3D point lying on that face), slots and a closed spline.
            list.Add(FnFull("list_documents", "List the documents open in SolidWorks: title, path, type, unsaved changes, and which is active.", null, null));
            list.Add(FnFull("activate_document", "Make an open document the active one, by its title (as shown by list_documents).",
                Obj("title", Str("", "Document title")), new[] { "title" }));
            list.Add(FnFull("add_sketch", "Draw a chain of segments as a new sketch on a datum plane ('front', 'top', 'right') and return its name for extrude_sketch / cut_sketch. Starts at 'start' [x, y]; each segment runs on from the last: {line: [x, y]}, {arc: [x, y], through: [x, y]}, {arc: [x, y], center: [x, y]}, {arc: [x, y], tangent: true}, {line: [x, y], tangent: true}, or {spline: [[x, y], ...]}. Ending on the start point closes the chain. The sketch is drawn at the exact coordinates but is NOT dimensioned (fully_defined=false).",
                Obj("plane", Str("", "Datum plane (default 'front')"), "start", ArrNum("Start point [x, y] in mm"),
                    "segments", Obj("type", "ARRAY", "items", Obj("type", "OBJECT", "properties", Obj(
                        "line", ArrNum("Line end point [x, y]"), "arc", ArrNum("Arc end point [x, y]"),
                        "spline", Points("Spline points [[x, y], ...]"), "through", ArrNum("Point the arc passes through [x, y]"),
                        "center", ArrNum("Arc centre [x, y]"), "tangent", Bool("Continue tangentially from the previous segment"))),
                        "description", "Chain segments"),
                    "name", Str("", "Name for the sketch")),
                new[] { "start", "segments" }));
            list.Add(FnFull("read_sketch", "Read a sketch of the active part back in model coordinates (mm): its lines, arcs, circles and splines, its dimensions, and whether it is fully defined.",
                Obj("name", Str("", "Sketch name")), new[] { "name" }));
            list.Add(FnFull("extrude_sketch", "Extrude an existing sketch of the active part by name: depth mm along its normal (reverse=true the other way), or up_to='next' to end on the next face of the part.",
                Obj("name", Str("", "Sketch name"), "depth", Num("", "Depth in mm"), "reverse", Bool("Extrude the other way"), "up_to", Str("", "'next' = up to the next face")),
                new[] { "name" }));
            list.Add(FnFull("cut_sketch", "Cut an existing sketch of the active part by name into the body: depth mm deep, or through all when depth is omitted.",
                Obj("name", Str("", "Sketch name"), "depth", Num("", "Blind depth in mm (omit for through-all)"), "reverse", Bool("Cut in the opposite direction")),
                new[] { "name" }));
            list.Add(FnFull("add_extruded_profile", "Extrude a closed polygon profile on the Front Plane. Points are [x, y] in mm, auto-closed. Options: rotate (deg, about 'about' [x, y]), draft (deg taper), merge=false to keep a separate body, corner_radii (one radius, or one per vertex; convex corners only).",
                Obj("points", Points("List of [x, y] points in mm"), "depth", Num("", "Extrude depth in mm"), "rotate", Num("", "Rotate the profile by this many degrees first"), "about", ArrNum("Rotation centre [x, y]"), "draft", Num("", "Draft angle in degrees (positive tapers inwards)"), "merge", Bool("Merge with the existing body (default true)"), "corner_radii", Num("", "Corner radius in mm (or a per-vertex list)"), "name", Str("", "Name for the feature")),
                new[] { "points", "depth" }));
            list.Add(FnFull("cut_profile", "Cut a polygonal pocket from the +Z (top) face: blind by depth, or through all when depth is omitted. Points are global [x, y] in mm; rotate and corner_radii work as in add_extruded_profile.",
                Obj("points", Points("List of [x, y] points in mm"), "depth", Num("", "Blind depth in mm (omit for through-all)"), "rotate", Num("", "Rotate the profile by this many degrees first"), "about", ArrNum("Rotation centre [x, y]"), "corner_radii", Num("", "Corner radius in mm (or a per-vertex list)"), "name", Str("", "Name for the feature")),
                new[] { "points" }));
            list.Add(FnFull("add_extruded_spline", "Extrude a smooth CLOSED spline through the given [x, y] points on the Front Plane (organic shapes: cams, free-form bosses). The measured volume is the truth - a spline's area is not analytic.",
                Obj("points", Points("List of [x, y] points in mm"), "depth", Num("", "Extrude depth in mm"), "name", Str("", "Name for the feature")),
                new[] { "points", "depth" }));
            list.Add(FnFull("add_hole_on_face", "Drill a hole on any planar face, centred at the 3D point (x, y, z) which must lie on that face. face is a direction '+x'/'-x'/'+y'/'-y'/'+z'/'-z' (add ':inner' for the cavity-side face); the face through the point is used, so a pocket floor or step works. Through all, or blind by depth.",
                Obj("diameter", Num("", "Hole diameter in mm"), "face", Str("", "Face direction (default '+z')"), "x", Num("", "X in mm"), "y", Num("", "Y in mm"), "z", Num("", "Z in mm"), "depth", Num("", "Blind depth in mm (omit for through-all)"), "name", Str("", "Name for the feature")),
                new[] { "diameter", "x", "y", "z" }));
            list.Add(FnFull("add_boss_on_face", "Grow a round boss (standoff, peg) height mm out of any planar face, centred at the 3D point (x, y, z) on that face. Face selection as in add_hole_on_face.",
                Obj("diameter", Num("", "Boss diameter in mm"), "face", Str("", "Face direction (default '+z')"), "x", Num("", "X in mm"), "y", Num("", "Y in mm"), "z", Num("", "Z in mm"), "height", Num("", "Boss height in mm"), "name", Str("", "Name for the feature")),
                new[] { "diameter", "x", "y", "z", "height" }));
            list.Add(FnFull("add_extruded_profile_on_face", "Grow a polygon boss depth mm out of any planar face. Points are 3D [x, y, z] vertices lying on the face; corner_radii as in add_extruded_profile.",
                Obj("points", Points("List of [x, y, z] points in mm on the face"), "face", Str("", "Face direction (default '+z')"), "depth", Num("", "Extrude depth in mm"), "corner_radii", Num("", "Corner radius in mm (or a per-vertex list)"), "name", Str("", "Name for the feature")),
                new[] { "points", "depth" }));
            list.Add(FnFull("cut_profile_on_face", "Cut a polygon pocket on any planar face: blind by depth, or through all when depth is omitted. Points are 3D [x, y, z] vertices lying on the face.",
                Obj("points", Points("List of [x, y, z] points in mm on the face"), "face", Str("", "Face direction (default '+z')"), "depth", Num("", "Blind depth in mm (omit for through-all)"), "corner_radii", Num("", "Corner radius in mm (or a per-vertex list)"), "name", Str("", "Name for the feature")),
                new[] { "points" }));
            list.Add(FnFull("cut_offset_pocket", "Pocket a planar face leaving a rim of rim mm along its outline (the outline is offset inwards, curves included; holes in the face stay holes). The face is the one facing 'face' through (x, y, z). Blind by depth, or through all when omitted.",
                Obj("face", Str("", "Face direction (default '+z')"), "x", Num("", "X in mm"), "y", Num("", "Y in mm"), "z", Num("", "Z in mm"), "rim", Num("", "Rim width in mm"), "depth", Num("", "Blind depth in mm (omit for through-all)"), "name", Str("", "Name for the feature")),
                new[] { "x", "y", "z", "rim" }));
            list.Add(FnFull("add_extruded_slot", "Extrude a slot (stadium) on the Front Plane: half circles of diameter width centred on start and end ([x, y] in mm), joined by straight sides. For rounded tabs, lugs and links.",
                Obj("start", ArrNum("First end-arc centre [x, y]"), "end", ArrNum("Second end-arc centre [x, y]"), "width", Num("", "Slot width in mm"), "depth", Num("", "Extrude depth in mm"), "name", Str("", "Name for the feature")),
                new[] { "start", "end", "width", "depth" }));
            list.Add(FnFull("cut_slot", "Cut a straight slotted hole (obround) on the +Z face, centred at global (x, y): length is centre-to-centre of the end arcs, angle rotates it in the face plane. Blind by depth, or through all when omitted.",
                Obj("length", Num("", "Centre-to-centre length in mm"), "width", Num("", "Slot width in mm"), "x", Num("", "Centre X in mm"), "y", Num("", "Centre Y in mm"), "angle", Num("", "Angle in degrees (default 0)"), "depth", Num("", "Blind depth in mm (omit for through-all)"), "name", Str("", "Name for the feature")),
                new[] { "length", "width", "x", "y" }));

            // Batch-2B tools ported from hjbaard/solidworks-mcp (MIT): sweep,
            // loft, rib and full-round fillet.
            list.Add(FnFull("add_swept_pipe", "Sweep a round pipe/tube/rod along a 2D path on the Front Plane. path is the centreline [[x, y], ...] in mm; interior corners need bend_radius (the elbow radius); smooth=true runs a spline through the points instead. Volume = pi*(d/2)^2 * path length.",
                Obj("path", Points("Centreline points [[x, y], ...] in mm"), "diameter", Num("", "Pipe diameter in mm"), "bend_radius", Num("", "Elbow radius at corners in mm"), "smooth", Bool("Spline through the points instead of lines/arcs"), "name", Str("", "Name for the feature")),
                new[] { "path", "diameter" }));
            list.Add(FnFull("add_swept_profile", "Sweep a closed cross-section profile along a 2D path. profile is [[u, v], ...] in mm, drawn on the Right plane (u along world -Z, v along world +Y), centred near the origin. The path [[x, y], ...] on the Front Plane MUST start at the origin (0, 0) heading +X. bend_radius rounds path corners; corner_radii rounds profile corners.",
                Obj("profile", Points("Cross-section points [[u, v], ...] in mm"), "path", Points("Path points [[x, y], ...] in mm, starting at the origin along +X"), "bend_radius", Num("", "Elbow radius at path corners in mm"), "corner_radii", Num("", "Profile corner radius in mm (or a per-vertex list)"), "name", Str("", "Name for the feature")),
                new[] { "profile", "path" }));
            list.Add(FnFull("add_lofted_solid", "Loft (blend) 2+ closed profiles stacked along +Z. Each profile is either {points: [[x, y], ...]} (a polygon) or {center: [x, y], diameter: d} (a circle), in Front-plane coordinates. heights are the +Z offsets in mm: same length as profiles, strictly increasing, first one 0. Give polygons in a consistent vertex order/orientation to avoid a twisted blend.",
                Obj("profiles", Obj("type", "ARRAY", "items", Obj("type", "OBJECT", "properties", Obj(
                        "points", Points("Polygon vertices [[x, y], ...]"), "center", ArrNum("Circle centre [x, y]"), "diameter", Num("", "Circle diameter in mm"))),
                        "description", "One entry per profile: {points: [...]} or {center: [x, y], diameter: d}"),
                    "heights", ArrNum("Z offset of each profile in mm, first = 0, strictly increasing"), "name", Str("", "Name for the feature")),
                new[] { "profiles", "heights" }));
            list.Add(FnFull("loft_sketches", "Loft through 2+ existing closed sketches of the part, by name, in order (on any planes, so a loft can run in any direction). Each sketch is picked at its first segment's start: start the sketches at matching corners to keep the loft from twisting.",
                Obj("sketches", ArrStr("Sketch names in loft order"), "name", Str("", "Name for the feature")),
                new[] { "sketches" }));
            list.Add(FnFull("add_rib", "Add a straight rib (gusset) in a plane parallel to the Front plane at z mm. The rib's free edge runs start -> end ([x, y], Front-plane coordinates); it grows toward 'toward' (any point on the side to fill, e.g. an L-bracket's inner corner) until it meets the part, thickness mm thick and centred on the plane. A triangular gusset with legs a and b adds a*b/2 * thickness.",
                Obj("start", ArrNum("Free-edge start [x, y]"), "end", ArrNum("Free-edge end [x, y]"), "toward", ArrNum("A point on the side to fill [x, y]"), "thickness", Num("", "Rib thickness in mm"), "z", Num("", "Plane offset from Front in mm (default 0)"), "name", Str("", "Name for the feature")),
                new[] { "start", "end", "toward", "thickness" }));
            list.Add(FnFull("add_full_round", "Round a face off completely: a fillet tangent to the planar face facing 'face' through (x, y, z) and to the two opposite flat side faces along it that lie closest together (e.g. the top of a rib). Its radius is half their distance apart (returned as width_mm); there is no radius parameter.",
                Obj("face", Str("", "Face direction (default '+z')"), "x", Num("", "X in mm"), "y", Num("", "Y in mm"), "z", Num("", "Z in mm"), "name", Str("", "Name for the feature")),
                new[] { "x", "y", "z" }));
            // Batch-2C tools ported from hjbaard/solidworks-mcp (MIT): Hole
            // Wizard, modelled threads and text on a face.
            list.Add(FnFull("add_hole_wizard", "An ISO hole from SolidWorks' Hole Wizard, sized by its standard tables. kind: clearance (ISO 273), counterbore (socket head cap screw, ISO 4762), countersink (socket countersunk, ISO 10642) or tapped. size is ISO metric like 'M6' (tapped may add pitch: 'M6x1'). Centred at the 3D point (x, y, z) on the face named by 'face'; through all, or blind by depth. fit: close/normal/loose. thread (tapped only): cosmetic drills the tap drill and adds a cosmetic thread; modeled drills the ISO minor diameter and cuts a real thread. The result's 'hole' gives the standard's actual sizes.",
                Obj("kind", Str("", "clearance | counterbore | countersink | tapped"), "size", Str("", "ISO metric size, e.g. 'M6'"), "face", Str("", "Face direction (default '+z')"), "x", Num("", "Centre X in mm"), "y", Num("", "Centre Y in mm"), "z", Num("", "Centre Z in mm"), "depth", Num("", "Blind depth in mm (omit for through-all)"), "fit", Str("", "close | normal | loose (default normal)"), "thread", Str("", "tapped only: cosmetic (default) | modeled"), "name", Str("", "Name for the feature")),
                new[] { "kind", "size", "x", "y", "z" }));
            list.Add(FnFull("add_thread", "Cut a real (printable) ISO metric thread with SolidWorks' Thread feature. size like 'M10x1.5'. (x, y, z) is the centre of the circular edge where the thread starts: the end of a rod (external, rod must have the nominal diameter) or the mouth of a hole (internal, hole must have the ISO basic minor diameter D - 1.0825*P, e.g. M10x1.5 needs a 8.376 mm hole). The thread runs length mm into the material, right-handed unless left_handed.",
                Obj("size", Str("", "ISO metric thread, e.g. 'M10x1.5'"), "x", Num("", "Edge centre X in mm"), "y", Num("", "Edge centre Y in mm"), "z", Num("", "Edge centre Z in mm"), "length", Num("", "Thread length in mm"), "internal", Bool("Internal (tapped) thread; default external"), "left_handed", Bool("Left-handed thread; default right-handed"), "name", Str("", "Name for the feature")),
                new[] { "size", "x", "y", "z", "length" }));
            list.Add(FnFull("add_text_on_face", "Engrave text into a planar face, or emboss it (emboss=true). (x, y, z) is the text's lower-left corner on the face named by 'face'; the text runs along the face sketch's horizontal axis. height is the character height in mm, depth how deep the letters go or how high they stand. Letters have no hand calculation, so the result gives text_area_mm2 = volume change / depth. font is an installed font name (default SolidWorks' own).",
                Obj("text", Str("", "The text to engrave/emboss"), "face", Str("", "Face direction (default '+z')"), "x", Num("", "Lower-left X in mm"), "y", Num("", "Lower-left Y in mm"), "z", Num("", "Lower-left Z in mm"), "height", Num("", "Character height in mm"), "depth", Num("", "Engraving depth / emboss height in mm"), "emboss", Bool("Emboss instead of engraving"), "font", Str("", "Installed font name (optional)"), "name", Str("", "Name for the feature")),
                new[] { "text", "x", "y", "z", "height", "depth" }));
            // Batch-2D tools ported from hjbaard/solidworks-mcp (MIT):
            // dimensions, equations, combine/split, feature reorder.
            list.Add(FnFull("list_dimensions", "List every dimension in the part, feature by feature, in the 'D1@Feature' form set_dimension takes. Values are mm (angles in degrees); driving=false marks a reference (driven) dimension, which cannot be set. Optional 'contains' keeps only names/features holding that text.",
                Obj("contains", Str("", "Filter text (optional)")),
                new string[0]));
            list.Add(FnFull("set_dimension", "Set a named driving dimension (e.g. 'D1@Boss-Extrude1'), rebuild and remeasure. value_mm is in degrees for an angle dimension. A value SolidWorks refuses is rolled back and the result says why (equation-driven, reference dimension, or an impossible value). broken_features names features that fail since the change.",
                Obj("name", Str("", "Dimension name, e.g. 'D1@Boss-Extrude1'"), "value_mm", Num("", "New value in mm (degrees for an angle)")),
                new[] { "name", "value_mm" }));
            list.Add(FnFull("list_equations", "List the part's equations and global variables in order: index, equation text, the name it sets, its evaluated value, whether it is a global variable, and whether it is broken (names something that is gone).",
                Obj(),
                new string[0]));
            list.Add(FnFull("set_equation", "Add one equation, or replace the one that sets the same name, then rebuild and remeasure. The equation is a SolidWorks equation string with the set name in double quotes, e.g. '\"D1@Boss-Extrude1\" = 25' or '\"L\" = 85'. Unlike set_dimension (a one-off value), this persists a relation in the model. A refused equation changes nothing.",
                Obj("equation", Str("", "The equation string")),
                new[] { "equation" }));
            list.Add(FnFull("set_equations", "Add or replace several equations at once, then rebuild once. Each is a SolidWorks equation string ('\"name\" = expression'). One that sets a name already set replaces it in place. If any one is refused, the whole list is undone.",
                Obj("equations", ArrStr("The equation strings")),
                new[] { "equations" }));
            list.Add(FnFull("delete_equation", "Delete an equation by the name it sets (e.g. 'L' or 'D1@Boss-Extrude1') or by its list_equations index, then rebuild and remeasure.",
                Obj("equation", Str("", "Name the equation sets, or its index as a number")),
                new[] { "equation" }));
            list.Add(FnFull("combine_bodies", "Combine the part's solid bodies (names from list_bodies): operation 'add' joins the tool bodies into the main body, 'subtract' cuts them out of it, 'common' keeps only the overlap. tools defaults to every body except main.",
                Obj("operation", Str("", "add | subtract | common"), "main", Str("", "Main body name"), "tools", ArrStr("Tool body names (optional)"), "name", Str("", "Name for the feature (default 'Combine')")),
                new[] { "operation", "main" }));
            list.Add(FnFull("split_body", "Split the part's body into two bodies along a plane: 'front', 'top', 'right', or the name of a plane made by add_plane. Both pieces stay in the part; the result lists the body names.",
                Obj("plane", Str("", "front | top | right | plane name"), "name", Str("", "Name for the feature (default 'Split')")),
                new[] { "plane" }));
            list.Add(FnFull("reorder_feature", "Move a history feature (with its sketch) to just before another feature in the tree, then rebuild and remeasure. Moving a boss before the cuts that pierce it makes them cut through it. Refused - with the part left as it was - when the feature is built on something at or after that place.",
                Obj("name", Str("", "Feature to move"), "before", Str("", "Feature to land before")),
                new[] { "name", "before" }));

            // ---- batch 3: assemblies, drawings, printability, mesh ----
            list.Add(FnFull("insert_component", "Insert a saved part (.sldprt) or sub-assembly (.sldasm) into the current assembly, with its ORIGIN at (x_mm, y_mm, z_mm). fixed pins it in place; by default only the FIRST component is fixed.",
                Obj("path", Str("", "Full path of the .sldprt/.sldasm file"), "x_mm", Num("", "Origin X in mm"), "y_mm", Num("", "Origin Y in mm"), "z_mm", Num("", "Origin Z in mm"), "fixed", Bool("Pin the component in place")),
                new[] { "path" }));
            list.Add(FnFull("delete_component", "Remove a component from the current assembly, with the mates that hold it. Returns the mates that went with it and the components left.",
                Obj("component", Str("", "Component name from list_components, e.g. 'Block-1' (or its part name 'Block')")),
                new[] { "component" }));
            list.Add(FnFull("replace_component", "Put the model at path in the place of the named component, keeping its position and (with reattach_mates) its mates where they still find their faces.",
                Obj("name", Str("", "Component to replace"), "path", Str("", "Full path of the replacement .sldprt/.sldasm"), "reattach_mates", Bool("Reattach the old component's mates (default true)")),
                new[] { "name", "path" }));
            list.Add(FnFull("set_component_transform", "Move/rotate a component: its origin to (x_mm, y_mm, z_mm), rotated rx/ry/rz degrees (applied X, then Y, then Z about the assembly axes). Works on a fixed component too. Mates re-solve on rebuild and can override a manual move.",
                Obj("name", Str("", "Component name"), "x_mm", Num("", "New origin X in mm"), "y_mm", Num("", "New origin Y in mm"), "z_mm", Num("", "New origin Z in mm"), "rx_deg", Num("", "Rotation about X in degrees"), "ry_deg", Num("", "Rotation about Y in degrees"), "rz_deg", Num("", "Rotation about Z in degrees")),
                new[] { "name", "x_mm", "y_mm", "z_mm" }));
            list.Add(FnFull("list_components", "List the current assembly's components (name, path, fixed, placement, bounding box) and its mates (name, type, dimension, error).",
                Obj(), null));
            list.Add(FnFull("get_assembly_bounding_box", "Bounding box of the whole current assembly (min/max/size in mm).",
                Obj(), null));
            list.Add(FnFull("add_mate", "Mate a face of one component to a face of another. Faces are direction selectors in each component's OWN frame ('+x', '-z', '+y:inner'), a face index '#5' in the stable face order (planar faces first, then centre, then area), or '@x,y,z' through a point in the component's coordinates. mate_type: coincident, distance (distance_mm), parallel, perpendicular, angle (angle_deg) between planar faces; concentric between two cylindrical faces. flip takes the other solution. A distance/angle mate returns its dimension name for set_dimension and check_motion.",
                Obj("comp_a", Str("", "First component name"), "face_a", Str("", "Face selector on the first component"), "comp_b", Str("", "Second component name"), "face_b", Str("", "Face selector on the second component"), "mate_type", Str("", "coincident (default), concentric, perpendicular, parallel, distance or angle"), "distance_mm", Num("", "Distance for a distance mate"), "angle_deg", Num("", "Angle for an angle mate"), "flip", Bool("Take the other mate solution")),
                new[] { "comp_a", "face_a", "comp_b", "face_b" }));
            list.Add(FnFull("delete_mate", "Delete a mate of the current assembly by name (list_components shows them); its components are free to move again.",
                Obj("name", Str("", "Mate name, e.g. 'Coincident1'")),
                new[] { "name" }));
            list.Add(FnFull("suppress_mate", "Suppress a mate so it stops holding its components while it stays in the tree, or bring it back with suppress=false.",
                Obj("name", Str("", "Mate name"), "suppress", Bool("True to suppress (default), false to unsuppress")),
                new[] { "name" }));
            list.Add(FnFull("check_interference", "Find components of the current assembly whose solids overlap; volumes in mm^3 per component pair. Touching faces are NOT an interference.",
                Obj(), null));
            list.Add(FnFull("check_motion", "Step a mate dimension (dimension_name from add_mate/list_components; mm for a distance mate, degrees for an angle mate) through values and check the assembly at every step: overlapping pairs with volumes, the distance between each pair in distances ([[a, b], ...]), which components moved, and whether every step is clash-free. The dimension goes back to its value afterwards.",
                Obj("dimension_name", Str("", "Mate dimension name, e.g. 'D1@Distance1'"), "values", ArrNum("Values to step through"), "distances", Obj("type", "ARRAY", "items", Obj("type", "ARRAY", "items", Obj("type", "STRING")), "description", "Component pairs to measure at every step, e.g. [['Rod-1', 'Block-1']]")),
                new[] { "dimension_name", "values" }));
            list.Add(FnFull("swept_region", "What a component covers in a plane while a joint moves: step dimension through values, cut the component at axis = each of heights_mm at every step, and return the section loops of every step (assembly coordinates). Give heights inside the material, not on its faces.",
                Obj("component", Str("", "Component name"), "dimension", Str("", "Mate dimension name"), "values", ArrNum("Values to step through"), "heights_mm", ArrNum("Heights to cut at"), "axis", Str("", "Cut axis: 'x', 'y' or 'z' (default 'z')")),
                new[] { "component", "dimension", "values", "heights_mm" }));
            list.Add(FnFull("make_drawing", "Make a 2D drawing of the current part and save it as PDF or editable .slddrw: front, top and right views in first-angle projection plus an isometric view, on A4 at the scale SolidWorks picks, with the model's own dimensions each shown once. The part must have been saved first. Refuses to overwrite an existing file unless overwrite is true.",
                Obj("path", Str("", "Output path ending in .pdf or .slddrw"), "overwrite", Bool("Set true ONLY when the user explicitly asked to replace/overwrite the existing file; otherwise omit it - the save will be refused and you must ask the user")),
                new[] { "path" }));
            list.Add(FnFull("check_printability", "Check the current part for 3D printing, built along 'up' (default '+z'): overhanging faces (downward faces leaning more than overhang_deg from vertical need support; faces resting on the bed do not count), islands where the print starts in the air, bed contact area and total height. Face indexes follow the body's face order.",
                Obj("up", Str("", "Build direction, e.g. '+z' (default)"), "overhang_deg", Num("", "Overhang limit in degrees (default 45)")),
                null));
            list.Add(FnFull("slice_mesh", "Cross-sections of an STL mesh at the given heights along an axis. Each section lists its closed loops, largest first, as polygon points in mm: (y, z) across x, (x, z) across y, (x, y) across z. No SolidWorks document needed.",
                Obj("path", Str("", "Path of the .stl file"), "axis", Str("", "'x', 'y' or 'z'"), "heights_mm", ArrNum("Heights to cut at")),
                new[] { "path", "axis", "heights_mm" }));
            list.Add(FnFull("compare_with_mesh", "Slice the current part and a reference STL at the same heights and compare: each reference loop is paired with the nearest part loop; a different area means a misread feature, equal areas with different extents a shifted frame. offset_mm moves the mesh into the part's frame first. The part is measured through an STL export, so curved walls differ by up to the tessellation's chord error.",
                Obj("path", Str("", "Path of the reference .stl"), "axis", Str("", "'x', 'y' or 'z'"), "heights_mm", ArrNum("Heights to cut at"), "offset_mm", ArrNum("Mesh offset [dx, dy, dz] in mm")),
                new[] { "path", "axis", "heights_mm" }));

            // Sheet-metal batch (tool ideas from chrisncm17/solidworks-mcp,
            // MIT; our own implementation): base flange, edge flange, flatten,
            // sketched bend, normal cut, flat-pattern export, hem, jog (96 modelling tools).
            list.Add(FnFull("create_sheet_metal", "Start a sheet-metal part: a rectangular base flange on the Front Plane, centred on the origin (width along X, height along Y). thickness is the sheet thickness, bend_radius the inside bend radius (default = thickness), k_factor the bend-allowance K-factor (default 0.5). Must be the first solid feature - call new_part first if the active part already has a body. Returns the measured volume; expected is width*height*thickness.",
                Obj("width", Num("", "Blank width along X in mm"), "height", Num("", "Blank height along Y in mm"), "thickness", Num("", "Sheet thickness in mm"), "bend_radius", Num("", "Inside bend radius in mm (default = thickness)"), "k_factor", Num("", "K-factor 0..1 (default 0.5)")),
                new[] { "width", "height", "thickness" }));
            list.Add(FnFull("add_edge_flange", "Bend a flange up along one straight boundary edge of the sheet-metal part. edge: 'top'/'bottom'/'left'/'right' (longest straight edge at that side, Front-plane view) or an index from list_edges. length is measured in mm from the inner face of the base sheet (keep it at least about 4x the sheet thickness; live-measured: 100x60x2 sheet + 20 mm top flange, material_inside = 15742.5 mm3, overall height 22 mm, blank 100x78.71), angle in degrees (default 90). position: material_inside (default, outer face flush with the base edge), material_outside, bend_outside or virtual_sharp. Returns the measured volume after the flange.",
                Obj("edge", Str("", "top | bottom | left | right | list_edges index"), "length", Num("", "Flange length in mm"), "angle", Num("", "Bend angle in degrees (default 90)"), "position", Str("", "material_inside | material_outside | bend_outside | virtual_sharp")),
                new[] { "edge", "length" }));
            list.Add(FnFull("flatten_sheet_metal", "Flatten the sheet-metal part to its blank (flat=true, default) or fold it back (flat=false). Flattened, the measured bounding_box_mm is the blank to cut - check it against the bend allowance. Fold back before adding more features.",
                Obj("flat", Bool("True to flatten (default), false to fold back")),
                null));

            list.Add(FnFull("add_sketch_bend", "Bend the folded sheet-metal part along a straight line sketched on its +Z face. Line endpoints (x1,y1)-(x2,y2) in Front-plane mm, crossing a flat region edge to edge; (fixed_x,fixed_y) is a point on the side that stays put. angle in degrees (default 90), bend_radius in mm (default = sheet default), position centerline (default, line = middle of bend) | material_inside | material_outside | bend_outside, reverse bends the other way. Part must be folded, not flattened. Volume is unchanged by a bend; check the bounding box to see which side moved.",
                Obj("x1", Num("", "Line start X mm"), "y1", Num("", "Line start Y mm"), "x2", Num("", "Line end X mm"), "y2", Num("", "Line end Y mm"), "angle", Num("", "Bend angle degrees (default 90)"), "bend_radius", Num("", "Inside bend radius mm (default = sheet default)"), "fixed_x", Num("", "Fixed-side point X mm"), "fixed_y", Num("", "Fixed-side point Y mm"), "position", Str("", "centerline | material_inside | material_outside | bend_outside"), "reverse", Bool("Bend the other way")),
                new[] { "x1", "y1", "x2", "y2" }));
            list.Add(FnFull("cut_sheet_metal", "Normal cut through the sheet-metal part: rectangle (width x height) or circle (diameter) profile centred at (x,y) in Front-plane mm, cut through all with walls normal to the sheet. E.g. 20x10 rectangle in a 2 mm sheet removes 400 mm3. Returns measured volume before/after.",
                Obj("shape", Str("", "rectangle | circle"), "x", Num("", "Centre X mm"), "y", Num("", "Centre Y mm"), "width", Num("", "Rectangle width mm"), "height", Num("", "Rectangle height mm"), "diameter", Num("", "Circle diameter mm")),
                new[] { "shape" }));
            list.Add(FnFull("export_flat_pattern", "Export the sheet-metal flat pattern (geometry + bend lines) to a DXF or DWG file for cutting. path is the full output path ending .dxf/.dwg; format optionally forces dxf/dwg. The part must be saved first. Refuses to overwrite unless overwrite is true. Does not change the folded/flat state. Bend lines are on the same layer as cut geometry unless map_file (a SOLIDWORKS DXF mapping file that maps bend lines to their own layer) is given. Returns file size in bytes.",
                Obj("path", Str("", "Full output path (.dxf/.dwg)"), "format", Str("", "dxf | dwg (optional)"), "overwrite", Bool("Set true ONLY when the user explicitly asked to replace the existing file"), "map_file", Str("", "Optional DXF mapping file path for separate bend-line layer")),
                new[] { "path" }));

            list.Add(FnFull("add_hem", "Fold a hem (edge folded back on itself) along one straight boundary edge of the folded sheet-metal part. edge: 'top'/'bottom'/'left'/'right' or an index from list_edges. hem_type closed (default) | open | teardrop | rolled; length in mm for closed/open (default 10), gap in mm for open, angle/radius for teardrop/rolled (defaults 200 deg / 1 mm). position inside (default, keeps overall size) | outside; reverse flips the fold side. Volume grows by roughly edge_length*thickness*(length+bend allowance); check the measured volume and blank after flattening.",
                Obj("edge", Str("", "top | bottom | left | right | list_edges index"), "hem_type", Str("", "closed | open | teardrop | rolled"), "length", Num("", "Hem length mm (closed/open)"), "gap", Num("", "Gap mm (open)"), "angle", Num("", "Angle deg (teardrop/rolled)"), "radius", Num("", "Radius mm (teardrop/rolled)"), "position", Str("", "inside | outside"), "reverse", Bool("Flip fold side")),
                new[] { "edge" }));
            list.Add(FnFull("add_jog", "Jog (step offset) in the folded sheet-metal part along a straight line sketched on its +Z face, like add_sketch_bend. Line endpoints (x1,y1)-(x2,y2) in Front-plane mm crossing a flat region; (fixed_x,fixed_y) is a point on the side that stays put; offset is the step height in mm, angle in degrees (default 90). position centerline (default) | material_inside | material_outside | bend_outside; dimension_position inside | outside (default) | overall; reverse flips the step direction. Volume stays about the same; the blank grows by roughly the jog web length. Native jog API is unreliable in some versions - if it fails, report the error instead of guessing.",
                Obj("x1", Num("", "Line start X mm"), "y1", Num("", "Line start Y mm"), "x2", Num("", "Line end X mm"), "y2", Num("", "Line end Y mm"), "offset", Num("", "Step height mm"), "angle", Num("", "Jog angle degrees (default 90)"), "bend_radius", Num("", "Inside bend radius mm (default = thickness)"), "fixed_x", Num("", "Fixed-side point X mm"), "fixed_y", Num("", "Fixed-side point Y mm"), "position", Str("", "centerline | material_inside | material_outside | bend_outside"), "dimension_position", Str("", "inside | outside | overall"), "reverse", Bool("Flip step direction")),
                new[] { "x1", "y1", "x2", "y2", "offset" }));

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
