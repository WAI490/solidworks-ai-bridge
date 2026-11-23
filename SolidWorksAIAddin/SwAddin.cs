using System;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using SolidWorks.Interop.sldworks;
using SolidWorks.Interop.swconst;
using SolidWorks.Interop.swpublished;

namespace SolidWorksAIAddin
{
    /// <summary>
    /// SolidWorks AI Bridge Add-in (v1)
    /// Loads inside SolidWorks, starts a local bridge on http://localhost:8765
    /// so an external MCP server (used by AI assistants) can control SolidWorks.
    /// Only listens on localhost - never exposed to the network / internet.
    /// </summary>
    [Guid("5A8B3C2D-1E4F-4A6B-9C7D-2E3F4A5B6C7D")]
    [ComVisible(true)]
    public class SwAddin : ISwAddin
    {
        public static ISldWorks SwApp { get; private set; }
        private int _cookie;
        private BridgeServer _server;
        private MainThreadDispatcher _dispatcher;
        private TaskpaneView _chatPane;
        private ChatPaneControl _chatControl;

        // The task pane tab icon: since SOLIDWORKS 2017 the documented way is
        // CreateTaskpaneView3 with an image list - the same icon as PNG files (transparent background)
        // in 6 sizes (20/32/40/64/96/128 px); SOLIDWORKS picks the size that
        // matches the current display scaling. The files ship next to the DLL.
        private static string[] PaneIconList()
        {
            try
            {
                string dir = Path.GetDirectoryName(Assembly.GetExecutingAssembly().Location);
                var list = new System.Collections.Generic.List<string>();
                foreach (int size in new[] { 20, 32, 40, 64, 96, 128 })
                {
                    string path = Path.Combine(dir, "icon" + size + ".png");
                    if (File.Exists(path)) list.Add(path);
                }
                return list.ToArray();
            }
            catch { return new string[0]; }
        }

        public bool ConnectToSW(object ThisSW, int Cookie)
        {
            // Self-heal the per-user "load at startup" flag: the installer
            // runs elevated (possibly under a different admin account), so
            // its HKCU write can land in the wrong user's hive. If OUR
            // value is absent for the current user, set it; an existing
            // value is left alone, so an explicit 0 (the user unticked
            // Start Up in Tools > Add-ins) is respected.
            try
            {
                using (var key = Microsoft.Win32.Registry.CurrentUser.CreateSubKey(
                           @"Software\SolidWorks\AddInsStartup"))
                {
                    if (key != null && key.GetValue("{5A8B3C2D-1E4F-4A6B-9C7D-2E3F4A5B6C7D}") == null)
                        key.SetValue("{5A8B3C2D-1E4F-4A6B-9C7D-2E3F4A5B6C7D}", 1,
                                     Microsoft.Win32.RegistryValueKind.DWord);
                }
            }
            catch { /* best effort; never block loading */ }
            SwApp = (ISldWorks)ThisSW;
            _cookie = Cookie;
            // Exact name is "SetAddinCallbackInfo2" — "Addin" is one word with a
            // lowercase "in"; C# is case-sensitive (v1 SetAddinCallbackInfo is obsolete).
            SwApp.SetAddinCallbackInfo2(0, this, _cookie);

            // We are on SolidWorks' main (STA) thread here:
            // - register the OLE filter so busy-time COM rejections retry
            // - create the dispatcher that later marshals bridge commands
            //   back onto this thread (techniques credited in NOTICE.md)
            OleMessageFilter.Register();
            _dispatcher = new MainThreadDispatcher();

            _server = new BridgeServer(SwApp, port: 8765, dispatcher: _dispatcher);
            _server.Start();

            // Phase 2: chat pane inside SolidWorks' Task Pane. Optional UI -
            // if anything here fails, the bridge above must keep working.
            try
            {
                _chatPane = SwApp.CreateTaskpaneView3(PaneIconList(), "SolidWorks AI Chat");
                _chatControl = new ChatPaneControl();
                _chatControl.Initialize(SwApp, _dispatcher);
                _chatPane.DisplayWindowFromHandlex64(_chatControl.Handle.ToInt64());
            }
            catch
            {
                _chatPane = null;
                _chatControl = null;
            }

            return true;
        }

        public bool DisconnectFromSW()
        {
            try { _chatPane?.DeleteView(); } catch { }
            _chatPane = null;
            try { _chatControl?.Dispose(); } catch { }
            _chatControl = null;
            try { _server?.Stop(); } catch { }
            _server = null;
            try { _dispatcher?.Dispose(); } catch { }
            _dispatcher = null;
            OleMessageFilter.Revoke();
            SwApp = null;
            return true;
        }

        #region COM Registration
        [ComRegisterFunction]
        public static void RegisterFunction(Type t)
        {
            string keyPath = string.Format(
                @"SOFTWARE\SolidWorks\Addins\{0:B}", t.GUID);
            using (var key = Microsoft.Win32.Registry.LocalMachine.CreateSubKey(keyPath))
            {
                key.SetValue(null, 0, Microsoft.Win32.RegistryValueKind.DWord); // 0 = not loaded at startup by default
                // Icon shown next to the add-in in Tools > Add-ins: the docs
                // read the "Icon Path" value from this key; a 16x16 PNG named
                // after the DLL sits next to it (path resolved at register time).
                string iconPath = Path.Combine(
                    Path.GetDirectoryName(t.Assembly.Location), "SolidWorksAIAddin.png");
                key.SetValue("Icon Path", iconPath);
                key.SetValue("Title", "SolidWorks AI Bridge");
                key.SetValue("Description", "Lets an AI assistant control SolidWorks via a local MCP bridge (localhost:8765).");
            }
        }

        [ComUnregisterFunction]
        public static void UnregisterFunction(Type t)
        {
            try
            {
                string keyPath = string.Format(
                    @"SOFTWARE\SolidWorks\Addins\{0:B}", t.GUID);
                Microsoft.Win32.Registry.LocalMachine.DeleteSubKeyTree(keyPath, false);
            }
            catch { }
        }
        #endregion
    }
}
