using System;
using System.Windows.Forms;

namespace SolidWorksAIAddin
{
    /// <summary>
    /// Runs bridge commands on SolidWorks' MAIN thread instead of the HTTP
    /// listener thread. Technique credited to soheil-mp/solidworks-mcp (MIT),
    /// whose StaDispatcher exists for the same reason: the SolidWorks COM API
    /// is STA and misbehaves or crashes when called from worker threads.
    ///
    /// Implementation for an in-process add-in: create a hidden WinForms
    /// control ON the main thread (inside ConnectToSW) and marshal calls
    /// through its Invoke, which posts to SolidWorks' own message loop.
    /// </summary>
    public class MainThreadDispatcher : IDisposable
    {
        private readonly Control _control;

        public MainThreadDispatcher()
        {
            _control = new Control();
            // Force the window handle to be created on THIS (main) thread,
            // so InvokeRequired/Invoke marshal to this thread's message loop.
            var _ = _control.Handle;
        }

        public bool Available => _control != null && _control.IsHandleCreated;

        /// <summary>Run work on the main thread and return its result.</summary>
        public object Invoke(Func<object> work)
        {
            if (!Available || !_control.InvokeRequired)
                return work();
            return _control.Invoke(work);
        }

        public void Dispose()
        {
            try { _control?.Dispose(); } catch { }
        }
    }
}
