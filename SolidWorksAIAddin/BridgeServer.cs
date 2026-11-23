using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using System.Windows.Forms;
using System.Web.Script.Serialization;
using SolidWorks.Interop.sldworks;

namespace SolidWorksAIAddin
{
    /// <summary>
    /// Tiny HTTP server on TcpListener (avoids HttpListener urlacl/admin issues).
    /// Endpoints:
    ///   GET  /ping    -> {"ok":true}
    ///   GET  /info    -> active document info
    ///   POST /command -> {"action":"create_box","params":{"length":50,"width":30,"height":20}}
    /// All sizes are in millimetres (converted to metres for the SW API internally).
    /// </summary>
    public class BridgeServer
    {
        private readonly ISldWorks _sw;
        private readonly int _port;
        private TcpListener _listener;
        private Thread _thread;
        private volatile bool _running;
        private int _inFlight;
        private const int MaxHeaderBytes = 16 * 1024;
        private const int MaxBodyBytes = 1024 * 1024;
        private readonly JavaScriptSerializer _json = new JavaScriptSerializer();
        private readonly Commands _commands;
        private readonly MainThreadDispatcher _dispatcher;

        public BridgeServer(ISldWorks sw, int port, MainThreadDispatcher dispatcher = null)
        {
            _sw = sw;
            _port = port;
            _commands = new Commands(sw);
            _dispatcher = dispatcher;
        }

        /// <summary>Run SolidWorks work on the main thread when possible.</summary>
        private object OnMainThread(Func<object> work)
            => _dispatcher != null ? _dispatcher.Invoke(work) : work();

        public void Start()
        {
            _running = true;
            _listener = new TcpListener(IPAddress.Loopback, _port);
            _listener.Start();
            _thread = new Thread(ListenLoop) { IsBackground = true, Name = "AI-Bridge" };
            _thread.Start();
        }

        public void Stop()
        {
            _running = false;
            try { _listener?.Stop(); } catch { }
            // Wait (bounded) for in-flight requests to finish: SwAddin
            // disposes the main-thread dispatcher right after Stop returns,
            // and a handler still marshalling COM work through it would
            // race the teardown.
            // Stop() runs on SolidWorks' main thread (DisconnectFromSW),
            // and the in-flight handlers marshal their COM work back to
            // THIS thread through Control.Invoke - a plain Thread.Sleep
            // would starve the very message loop they are waiting for and
            // the wait would always burn the full timeout. Pump messages
            // while waiting so pending Invokes complete and the counter
            // actually drops.
            int waited = 0;
            while (Volatile.Read(ref _inFlight) > 0 && waited < 15000)
            {
                try { Application.DoEvents(); } catch { }
                Thread.Sleep(10);
                waited += 10;
            }
        }

        private void ListenLoop()
        {
            while (_running)
            {
                TcpClient client;
                try { client = _listener.AcceptTcpClient(); }
                catch { break; }
                ThreadPool.QueueUserWorkItem(_ => Handle(client));
            }
        }

        private void Handle(TcpClient client)
        {
            Interlocked.Increment(ref _inFlight);
            try
            {
                using (client)
                {
                    client.ReceiveTimeout = 30000;
                    client.SendTimeout = 30000;
                    var stream = client.GetStream();

                    // The whole request is read at the BYTE level and the
                    // body decoded only at the end: Content-Length counts
                    // bytes, and the old code read that many CHARS through
                    // a UTF-8 StreamReader - any multibyte text (Persian
                    // included) made it wait for bytes that would never
                    // come, hanging the request. Header and body are also
                    // size-capped and the socket has timeouts, so a stalled
                    // or oversized request cannot pin a worker forever.
                    byte[] headerBlock = ReadHeaderBlock(stream);
                    if (headerBlock == null) return;
                    string[] lines = Encoding.ASCII.GetString(headerBlock)
                        .Split(new[] { "\r\n" }, StringSplitOptions.None);
                    string requestLine = lines.Length > 0 ? lines[0] : "";
                    if (requestLine.Length == 0) return;

                    int contentLength = 0;
                    string bridgeHeader = null;
                    for (int i = 1; i < lines.Length; i++)
                    {
                        if (lines[i].StartsWith("Content-Length:", StringComparison.OrdinalIgnoreCase))
                            int.TryParse(lines[i].Substring(15).Trim(), out contentLength);
                        else if (lines[i].StartsWith("X-SWAI-Bridge:", StringComparison.OrdinalIgnoreCase))
                            bridgeHeader = lines[i].Substring(14).Trim();
                    }
                    if (contentLength < 0) contentLength = 0;
                    if (contentLength > MaxBodyBytes)
                    {
                        WriteJson(stream, new Dictionary<string, object>
                        {
                            { "ok", false },
                            { "error", "Request body too large (max " + MaxBodyBytes + " bytes)." }
                        }, 413);
                        return;
                    }

                    string body = "";
                    if (contentLength > 0)
                    {
                        var buf = new byte[contentLength];
                        int read = 0;
                        while (read < contentLength)
                        {
                            int n = stream.Read(buf, read, contentLength - read);
                            if (n <= 0) break;
                            read += n;
                        }
                        body = Encoding.UTF8.GetString(buf, 0, read);
                    }

                    string[] parts = requestLine.Split(' ');
                    string method = parts[0];
                    string path = parts.Length > 1 ? parts[1] : "/";

                    // /command and /info require a custom header. A web page
                    // cannot set one without a CORS preflight (never granted
                    // here), which closes the drive-by localhost-command
                    // vector; local programs are trusted by definition -
                    // they could drive the COM API directly anyway. /ping
                    // stays open as a harmless health check.
                    if ((path == "/command" || path == "/info") && bridgeHeader != "1")
                    {
                        WriteJson(stream, new Dictionary<string, object>
                        {
                            { "ok", false },
                            { "error", "Forbidden: missing X-SWAI-Bridge header." }
                        }, 403);
                        return;
                    }

                    object result;
                    try
                    {
                        result = Route(method, path, body);
                    }
                    catch (Exception ex)
                    {
                        result = new Dictionary<string, object>
                        {
                            { "ok", false }, { "error", ex.Message }
                        };
                    }
                    int status = 200;
                    var asDict = result as Dictionary<string, object>;
                    if (asDict != null && asDict.ContainsKey("ok") && asDict["ok"] is bool && !(bool)asDict["ok"])
                    {
                        string err = asDict.ContainsKey("error") ? asDict["error"] as string : null;
                        status = err != null && err.StartsWith("Unknown route") ? 404 : 500;
                    }
                    WriteJson(stream, result, status);
                }
            }
            catch { /* client went away - ignore */ }
            finally { Interlocked.Decrement(ref _inFlight); }
        }

        /// <summary>Read the header block byte by byte up to the blank line
        /// (CRLF CRLF), capped at MaxHeaderBytes. Null when the client sent
        /// nothing at all.</summary>
        private static byte[] ReadHeaderBlock(NetworkStream stream)
        {
            var ms = new MemoryStream();
            int matched = 0; // progress through the "\r\n\r\n" terminator
            while (ms.Length <= MaxHeaderBytes)
            {
                int b = stream.ReadByte();
                if (b < 0) break;
                ms.WriteByte((byte)b);
                if (b == "\r\n\r\n"[matched])
                {
                    matched++;
                    if (matched == 4) return ms.ToArray();
                }
                else matched = b == '\r' ? 1 : 0;
            }
            return ms.Length == 0 ? null : ms.ToArray();
        }

        private void WriteJson(NetworkStream stream, object result, int status = 200)
        {
            string json = _json.Serialize(result);
            byte[] payload = Encoding.UTF8.GetBytes(json);
            string reason = status == 200 ? "OK" : status == 403 ? "Forbidden"
                : status == 404 ? "Not Found" : status == 413 ? "Payload Too Large" : "Internal Server Error";
            string header =
                "HTTP/1.1 " + status + " " + reason + "\r\n" +
                "Content-Type: application/json; charset=utf-8\r\n" +
                "Content-Length: " + payload.Length + "\r\n" +
                "Connection: close\r\n\r\n";
            byte[] head = Encoding.ASCII.GetBytes(header);
            stream.Write(head, 0, head.Length);
            stream.Write(payload, 0, payload.Length);
            stream.Flush();
        }

        private object Route(string method, string path, string body)
        {
            if (path == "/ping")
                return new Dictionary<string, object>
                {
                    { "ok", true }, { "service", "solidworks-ai-bridge" }, { "version", typeof(BridgeServer).Assembly.GetName().Version.ToString(3) }
                };

            if (path == "/info" && method == "GET")
                return OnMainThread(() => _commands.GetInfo());

            if (path == "/command" && method == "POST")
            {
                var req = _json.Deserialize<Dictionary<string, object>>(body);
                string action = req.ContainsKey("action") ? (string)req["action"] : "";
                var prm = req.ContainsKey("params") && req["params"] is Dictionary<string, object>
                    ? (Dictionary<string, object>)req["params"]
                    : new Dictionary<string, object>();
                return OnMainThread(() => _commands.Execute(action, prm));
            }

            return new Dictionary<string, object> { { "ok", false }, { "error", "Unknown route: " + method + " " + path } };
        }
    }
}
