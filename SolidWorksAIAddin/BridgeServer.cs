using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;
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
            => _dispatcher != null && _dispatcher.Available ? _dispatcher.Invoke(work) : work();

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
            try
            {
                using (client)
                using (var stream = client.GetStream())
                {
                    var reader = new StreamReader(stream, Encoding.UTF8);
                    string requestLine = reader.ReadLine();
                    if (string.IsNullOrEmpty(requestLine)) return;

                    int contentLength = 0;
                    string line;
                    while (!string.IsNullOrEmpty(line = reader.ReadLine()))
                    {
                        if (line.StartsWith("Content-Length:", StringComparison.OrdinalIgnoreCase))
                            int.TryParse(line.Substring(15).Trim(), out contentLength);
                    }

                    string body = "";
                    if (contentLength > 0)
                    {
                        var buf = new char[contentLength];
                        int read = 0;
                        while (read < contentLength)
                        {
                            int n = reader.Read(buf, read, contentLength - read);
                            if (n <= 0) break;
                            read += n;
                        }
                        body = new string(buf, 0, read);
                    }

                    string[] parts = requestLine.Split(' ');
                    string method = parts[0];
                    string path = parts.Length > 1 ? parts[1] : "/";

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

                    string json = _json.Serialize(result);
                    byte[] payload = Encoding.UTF8.GetBytes(json);
                    string header =
                        "HTTP/1.1 200 OK\r\n" +
                        "Content-Type: application/json; charset=utf-8\r\n" +
                        "Content-Length: " + payload.Length + "\r\n" +
                        "Connection: close\r\n\r\n";
                    byte[] head = Encoding.ASCII.GetBytes(header);
                    stream.Write(head, 0, head.Length);
                    stream.Write(payload, 0, payload.Length);
                    stream.Flush();
                }
            }
            catch { /* client went away - ignore */ }
        }

        private object Route(string method, string path, string body)
        {
            if (path == "/ping")
                return new Dictionary<string, object>
                {
                    { "ok", true }, { "service", "solidworks-ai-bridge" }, { "version", "1.4.2" }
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
