using System;
using System.Collections;
using System.Collections.Generic;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Threading.Tasks;
using System.Web.Script.Serialization;

namespace SolidWorksAIAddin
{
    /// <summary>
    /// OpenAI-compatible client for the in-SolidWorks chat pane - the
    /// alternative to GeminiChatClient for open-weight and relay models.
    /// Two wire protocols, chosen in the pane's API box:
    ///   - "chat":      Chat Completions, POST {baseUrl}/chat/completions.
    ///                  Ollama (http://localhost:11434/v1), LM Studio,
    ///                  OpenRouter, Groq, DeepSeek speak this one.
    ///   - "responses": the newer Responses API, POST {baseUrl}/responses.
    ///                  Some relays (e.g. api.xingchiapi.com, field report
    ///                  2026-11-20) have DISABLED chat/completions and only
    ///                  accept this one.
    /// Tool declarations are CONVERTED from GeminiChatClient's list, so all
    /// providers always expose the identical tool set - one source of truth.
    /// Tool calls run locally through Commands, exactly like the Gemini path.
    /// The API key is only ever read from the OPENAI_API_KEY environment
    /// variable or typed into the pane - never stored in code or files.
    /// </summary>
    public class OpenAiChatClient
    {
        private readonly string _apiKey;
        private readonly string _baseUrl;
        private readonly string _model;
        private readonly bool _responses;
        private readonly Func<string, Dictionary<string, object>, Dictionary<string, object>> _executor;
        private readonly Action<string> _onToolTrace;
        private readonly JavaScriptSerializer _json = new JavaScriptSerializer();
        private readonly List<object> _messages = new List<object>(); // chat mode history
        private readonly List<object> _items = new List<object>();    // responses mode history
        private List<object> _tools;
        private List<object> _responsesTools;
        private static volatile bool _tlsSet;

        public OpenAiChatClient(
            string apiKey,
            string baseUrl,
            string model,
            string apiType,
            Func<string, Dictionary<string, object>, Dictionary<string, object>> executor,
            Action<string> onToolTrace)
        {
            _apiKey = (apiKey ?? "").Trim();
            _baseUrl = string.IsNullOrWhiteSpace(baseUrl)
                ? "http://localhost:11434/v1"
                : baseUrl.Trim().TrimEnd('/');
            _model = (model ?? "").Trim();
            _responses = string.Equals(apiType, "responses", StringComparison.OrdinalIgnoreCase);
            _executor = executor;
            _onToolTrace = onToolTrace;
            if (!_tlsSet)
            {
                try { ServicePointManager.SecurityProtocol |= SecurityProtocolType.Tls12; } catch { }
                _tlsSet = true;
            }
        }

        public void ClearHistory()
        {
            _messages.Clear();
            _items.Clear();
        }

        /// <summary>The pane's work journal (PaneMemory) - same contract as
        /// GeminiChatClient.MemoryContext.</summary>
        public string MemoryContext { get; set; } = "";

        /// <summary>One stateless text completion: NO tools, NO shared
        /// history - the pane's planner uses it to draft an execution plan
        /// that the user reviews before the normal tool loop runs it.</summary>
        public async Task<string> CompleteTextAsync(string systemInstruction, string userText)
        {
            if (string.IsNullOrWhiteSpace(_model))
                throw new InvalidOperationException(
                    "Model name is empty. Type the model exactly as the server knows it.");
            if (_responses)
            {
                var body = Obj("model", _model,
                    "instructions", systemInstruction,
                    "input", new List<object> { Obj("role", "user", "content", userText) });
                var response = await PostJsonAsync(_baseUrl + "/responses", body).ConfigureAwait(true);
                var output = ExtractOutput(response);
                if (output == null) return "";
                var texts = new List<string>();
                foreach (var itemObj in output)
                {
                    var item = itemObj as Dictionary<string, object>;
                    if (item == null) continue;
                    if (!item.ContainsKey("type") || (item["type"] as string) != "message") continue;
                    var content = item.ContainsKey("content") ? item["content"] as ArrayList : null;
                    if (content == null) continue;
                    foreach (var cObj in content)
                    {
                        var c = cObj as Dictionary<string, object>;
                        if (c != null && c.ContainsKey("text") && c["text"] is string)
                            texts.Add((string)c["text"]);
                    }
                }
                return string.Join("\n", texts.ToArray());
            }
            var chatBody = Obj("model", _model, "messages", new List<object>
            {
                Obj("role", "system", "content", systemInstruction),
                Obj("role", "user", "content", userText),
            });
            var chatResponse = await PostJsonAsync(_baseUrl + "/chat/completions", chatBody).ConfigureAwait(true);
            var message = ExtractMessage(chatResponse);
            if (message == null || !message.ContainsKey("content")) return "";
            return (message["content"] as string) ?? "";
        }

        /// <summary>Send one user message; run tool calls until the model answers in text.</summary>
        public async Task<string> SendAsync(string userText)
        {
            if (string.IsNullOrWhiteSpace(_model))
                throw new InvalidOperationException(
                    "Model name is empty. Type the model exactly as the server knows it " +
                    "(Ollama examples: llama3.1, qwen2.5-coder; OpenRouter: the model slug).");
            return _responses
                ? await SendResponsesAsync(userText).ConfigureAwait(true)
                : await SendChatAsync(userText).ConfigureAwait(true);
        }

        // ---------------- Chat Completions mode ----------------

        private async Task<string> SendChatAsync(string userText)
        {
            _messages.Add(Obj("role", "user", "content", userText));

            for (int round = 0; round < 20; round++)
            {
                var response = await ChatAsync().ConfigureAwait(true);
                var message = ExtractMessage(response);
                if (message == null)
                    return "(The model returned an empty response. Wait a few seconds and try again.)";
                _messages.Add(message); // echo back exactly what the server sent (incl. tool_calls)

                var toolCalls = message.ContainsKey("tool_calls") ? message["tool_calls"] as ArrayList : null;
                if (toolCalls == null || toolCalls.Count == 0)
                {
                    string content = message.ContainsKey("content") ? message["content"] as string : null;
                    return string.IsNullOrWhiteSpace(content)
                        ? "(The model returned an empty response. Wait a few seconds and try again.)"
                        : content;
                }

                string stopError = null; // stop-on-error: after the first
                // failed tool, the rest of the batch is not executed.
                foreach (var callObj in toolCalls)
                {
                    var call = (Dictionary<string, object>)callObj;
                    string id = call.ContainsKey("id") ? call["id"] as string : "";
                    var fn = call.ContainsKey("function") ? call["function"] as Dictionary<string, object> : null;
                    string name = fn != null && fn.ContainsKey("name") ? fn["name"] as string : "";
                    Dictionary<string, object> result;
                    if (stopError != null)
                    {
                        _onToolTrace?.Invoke("tool: " + name + " -> SKIPPED (stopped after an earlier failure)");
                        result = new Dictionary<string, object> { { "ok", false },
                            { "error", "Not executed: an earlier tool call in this batch failed and execution stopped." } };
                    }
                    else
                    {
                        result = ExecuteTraced(name, ParseArguments(fn));
                        bool okR = result.ContainsKey("ok") && result["ok"] is bool && (bool)result["ok"];
                        if (!okR)
                            stopError = "tool '" + name + "' failed: "
                                        + (result.ContainsKey("error") ? result["error"] : "unknown error");
                    }
                    _messages.Add(Obj("role", "tool", "tool_call_id", id,
                        "content", _json.Serialize(result)));
                }
                if (stopError != null)
                    return "(Stopped: " + stopError + " The remaining steps were not executed.)";
            }
            return "(Stopped after 20 tool rounds. Ask me to continue if the task is unfinished.)";
        }

        private async Task<Dictionary<string, object>> ChatAsync()
        {
            var messages = new List<object> { Obj("role", "system", "content", GeminiChatClient.ComposeSystemInstruction(MemoryContext)) };
            messages.AddRange(_messages);
            var body = Obj("model", _model, "messages", messages, "tools", Tools());
            return await PostJsonAsync(_baseUrl + "/chat/completions", body).ConfigureAwait(true);
        }

        private static Dictionary<string, object> ExtractMessage(Dictionary<string, object> response)
        {
            try
            {
                var choices = response["choices"] as ArrayList;
                if (choices == null || choices.Count == 0) return null;
                var first = (Dictionary<string, object>)choices[0];
                return first["message"] as Dictionary<string, object>;
            }
            catch { return null; }
        }

        // ---------------- Responses API mode ----------------

        private async Task<string> SendResponsesAsync(string userText)
        {
            _items.Add(Obj("role", "user", "content", userText));

            for (int round = 0; round < 20; round++)
            {
                var response = await ResponsesAsync().ConfigureAwait(true);
                var output = ExtractOutput(response);
                if (output == null)
                    return "(The model returned an empty response. Wait a few seconds and try again.)";

                var calls = new List<Dictionary<string, object>>();
                var texts = new List<string>();
                foreach (var itemObj in output)
                {
                    var item = itemObj as Dictionary<string, object>;
                    if (item == null) continue;
                    string type = item.ContainsKey("type") ? item["type"] as string : null;
                    if (type == "function_call")
                    {
                        calls.Add(item);
                        _items.Add(item); // echo the call back, as the API expects
                    }
                    else if (type == "message")
                    {
                        _items.Add(item);
                        var content = item.ContainsKey("content") ? item["content"] as ArrayList : null;
                        if (content != null)
                            foreach (var cObj in content)
                            {
                                var c = cObj as Dictionary<string, object>;
                                if (c != null && c.ContainsKey("text") && c["text"] is string)
                                    texts.Add((string)c["text"]);
                            }
                    }
                    // "reasoning" and other item types are not echoed back.
                }

                if (calls.Count == 0)
                    return texts.Count == 0
                        ? "(The model returned an empty response. Wait a few seconds and try again.)"
                        : string.Join("\n", texts.ToArray());

                string stopError = null;
                foreach (var call in calls)
                {
                    string callId = call.ContainsKey("call_id") ? call["call_id"] as string : "";
                    string name = call.ContainsKey("name") ? call["name"] as string : "";
                    Dictionary<string, object> result;
                    if (stopError != null)
                    {
                        _onToolTrace?.Invoke("tool: " + name + " -> SKIPPED (stopped after an earlier failure)");
                        result = new Dictionary<string, object> { { "ok", false },
                            { "error", "Not executed: an earlier tool call in this batch failed and execution stopped." } };
                    }
                    else
                    {
                        var args = ParseArgumentsString(
                            call.ContainsKey("arguments") ? call["arguments"] as string : null);
                        result = ExecuteTraced(name, args);
                        bool okR = result.ContainsKey("ok") && result["ok"] is bool && (bool)result["ok"];
                        if (!okR)
                            stopError = "tool '" + name + "' failed: "
                                        + (result.ContainsKey("error") ? result["error"] : "unknown error");
                    }
                    _items.Add(Obj("type", "function_call_output", "call_id", callId,
                        "output", _json.Serialize(result)));
                }
                if (stopError != null)
                    return "(Stopped: " + stopError + " The remaining steps were not executed.)";
            }
            return "(Stopped after 20 tool rounds. Ask me to continue if the task is unfinished.)";
        }

        private async Task<Dictionary<string, object>> ResponsesAsync()
        {
            var body = Obj("model", _model,
                "instructions", GeminiChatClient.ComposeSystemInstruction(MemoryContext),
                "input", _items,
                "tools", ResponsesTools());
            return await PostJsonAsync(_baseUrl + "/responses", body).ConfigureAwait(true);
        }

        private static ArrayList ExtractOutput(Dictionary<string, object> response)
        {
            try { return response["output"] as ArrayList; }
            catch { return null; }
        }

        // ---------------- shared plumbing ----------------

        /// <summary>Trace + execute one tool call; return its result dict.</summary>
        private Dictionary<string, object> ExecuteTraced(string name, Dictionary<string, object> args)
        {
            if (args == null)
            {
                // Malformed argument JSON: never degrade into an empty-args
                // execution (defaults could change the model unintendedly).
                _onToolTrace?.Invoke("tool: " + name);
                _onToolTrace?.Invoke("tool: " + name + " -> FAILED: arguments were not valid JSON; the call was not executed.");
                return new Dictionary<string, object> { { "ok", false },
                    { "error", "Tool arguments were not valid JSON; the call was not executed." } };
            }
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
                traceLine += ": " + result["error"];
            _onToolTrace?.Invoke(traceLine);
            return result;
        }

        /// <summary>Tool-call arguments arrive as a JSON string (some local
        /// servers send an object instead) - accept both, never crash.</summary>
        /// <summary>Returns null when the arguments are present but malformed
        /// (invalid JSON, a JSON array/scalar) - the caller must refuse the
        /// call rather than execute it with empty arguments. Absent or empty
        /// arguments legitimately mean "no parameters".</summary>
        private Dictionary<string, object> ParseArguments(Dictionary<string, object> fn)
        {
            if (fn == null || !fn.ContainsKey("arguments")) return new Dictionary<string, object>();
            var asDict = fn["arguments"] as Dictionary<string, object>;
            if (asDict != null) return asDict;
            var asText = fn["arguments"] as string;
            if (asText != null) return ParseArgumentsString(asText);
            return null; // an array/scalar where an object belongs
        }

        private Dictionary<string, object> ParseArgumentsString(string text)
        {
            if (string.IsNullOrWhiteSpace(text)) return new Dictionary<string, object>();
            try
            {
                return _json.Deserialize<Dictionary<string, object>>(text); // null on "null"/invalid shape
            }
            catch { return null; }
        }

        private async Task<Dictionary<string, object>> PostJsonAsync(string url, Dictionary<string, object> body)
        {
            // Never send the API key unencrypted to a remote host: plain
            // HTTP is fine for a local server (Ollama / LM Studio on
            // loopback) but would expose the key for any remote base URL.
            if (_apiKey.Length > 0 && url.StartsWith("http://", StringComparison.OrdinalIgnoreCase))
            {
                string host = "";
                try { host = new Uri(url).Host; } catch { }
                bool loopback = host.Equals("localhost", StringComparison.OrdinalIgnoreCase)
                                || host == "127.0.0.1" || host == "::1";
                if (!loopback)
                    throw new InvalidOperationException(
                        "Refusing to send the API key over plain HTTP to " + host +
                        " - use an https:// Base URL for remote providers " +
                        "(http:// is only allowed for localhost).");
            }
            try
            {
                using (var http = new HttpClient { Timeout = TimeSpan.FromSeconds(180) })
                using (var req = new HttpRequestMessage(HttpMethod.Post, url))
                {
                    if (_apiKey.Length > 0)
                        req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", _apiKey);
                    req.Content = new StringContent(_json.Serialize(body), Encoding.UTF8, "application/json");
                    using (var resp = await http.SendAsync(req).ConfigureAwait(true))
                    {
                        string text = await resp.Content.ReadAsStringAsync().ConfigureAwait(true);
                        Dictionary<string, object> parsed = null;
                        try { parsed = _json.Deserialize<Dictionary<string, object>>(text); } catch { }
                        if (!resp.IsSuccessStatusCode)
                        {
                            string msg = (parsed != null ? ExtractErrorMessage(parsed) : null)
                                         ?? ("HTTP " + (int)resp.StatusCode);
                            if ((int)resp.StatusCode == 401 || (int)resp.StatusCode == 403)
                                msg += "\n(Check the API key for this provider. Local Ollama/LM Studio need no key.)";
                            else if ((int)resp.StatusCode == 404)
                                msg += "\n(Not found - check the Base URL and that the Model name matches the server exactly.)";
                            if (!_responses && msg.IndexOf("responses", StringComparison.OrdinalIgnoreCase) >= 0)
                                msg += "\n(This server wants the Responses API - set the API box to 'Responses' and retry.)";
                            throw new InvalidOperationException(msg);
                        }
                        if (parsed == null)
                            throw new InvalidOperationException("The server returned a non-JSON response - is the Base URL right?");
                        return parsed;
                    }
                }
            }
            catch (HttpRequestException ex)
            {
                throw new InvalidOperationException(
                    "Cannot reach " + _baseUrl + " - is the server running? " +
                    "For local Ollama/LM Studio, start the app first, then retry. (" + ex.Message + ")");
            }
            catch (TaskCanceledException)
            {
                throw new InvalidOperationException(
                    "The request to " + _baseUrl + " timed out - a local model may still be loading; try again.");
            }
        }

        private static string ExtractErrorMessage(Dictionary<string, object> parsed)
        {
            try
            {
                var err = parsed["error"] as Dictionary<string, object>;
                if (err != null && err.ContainsKey("message")) return err["message"] as string;
            }
            catch { }
            return null;
        }

        // ---------- Tool declarations: converted from the Gemini list ----------

        /// <summary>Chat Completions shape: {type:"function", function:{...}}.</summary>
        private List<object> Tools()
        {
            if (_tools != null) return _tools;
            _tools = new List<object>();
            foreach (var decl in Declarations())
                _tools.Add(Obj("type", "function", "function", decl));
            return _tools;
        }

        /// <summary>Responses shape: flat {type:"function", name, ...}.</summary>
        private List<object> ResponsesTools()
        {
            if (_responsesTools != null) return _responsesTools;
            _responsesTools = new List<object>();
            foreach (var decl in Declarations())
            {
                var flat = new Dictionary<string, object> { { "type", "function" } };
                foreach (var kv in decl) flat[kv.Key] = kv.Value;
                _responsesTools.Add(flat);
            }
            return _responsesTools;
        }

        private static List<Dictionary<string, object>> Declarations()
        {
            var list = new List<Dictionary<string, object>>();
            foreach (var declObj in GeminiChatClient.BuildFunctionDeclarations())
            {
                var decl = (Dictionary<string, object>)declObj;
                list.Add(new Dictionary<string, object>
                {
                    { "name", decl["name"] },
                    { "description", decl["description"] },
                    { "parameters", decl.ContainsKey("parameters")
                        ? ConvertSchema(decl["parameters"])
                        : Obj("type", "object", "properties", new Dictionary<string, object>()) },
                });
            }
            return list;
        }

        /// <summary>Gemini schema -> OpenAI schema: same tree, type names in
        /// lowercase (OBJECT -> object, NUMBER -> number, ...).</summary>
        private static object ConvertSchema(object node)
        {
            var dict = node as Dictionary<string, object>;
            if (dict != null)
            {
                var copy = new Dictionary<string, object>();
                foreach (var kv in dict)
                {
                    var typeText = kv.Value as string;
                    copy[kv.Key] = kv.Key == "type" && typeText != null
                        ? (object)typeText.ToLowerInvariant()
                        : ConvertSchema(kv.Value);
                }
                return copy;
            }
            var list = node as List<object>;
            if (list != null)
            {
                var copyList = new List<object>();
                foreach (var item in list) copyList.Add(ConvertSchema(item));
                return copyList;
            }
            var arr = node as ArrayList;
            if (arr != null)
            {
                var copyList = new List<object>();
                foreach (var item in arr) copyList.Add(ConvertSchema(item));
                return copyList;
            }
            return node;
        }

        private static Dictionary<string, object> Obj(params object[] keyValues)
        {
            var d = new Dictionary<string, object>();
            for (int i = 0; i + 1 < keyValues.Length; i += 2)
                d[(string)keyValues[i]] = keyValues[i + 1];
            return d;
        }
    }
}
