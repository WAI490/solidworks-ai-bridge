using System;
using System.Runtime.InteropServices;

namespace SolidWorksAIAddin
{
    /// <summary>
    /// OLE message filter: when SolidWorks is busy (rebuild, dialog, progress
    /// bar) it rejects incoming COM calls with RPC_E_CALL_REJECTED. Without a
    /// filter the call fails instantly; with one, it retries for a short window.
    /// Pattern credited to soheil-mp/solidworks-mcp (MIT); the interface itself
    /// is the standard Windows IOleMessageFilter (IID 00000016-...-0046).
    /// Must be registered on the main (STA) thread.
    /// </summary>
    [ComImport]
    [Guid("00000016-0000-0000-C000-000000000046")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    internal interface IOleMessageFilter
    {
        [PreserveSig]
        int HandleInComingCall(int dwCallType, IntPtr hTaskCaller, int dwTickCount, IntPtr lpInterfaceInfo);
        [PreserveSig]
        int RetryRejectedCall(IntPtr hTaskCallee, int dwTickCount, int dwRejectType);
        [PreserveSig]
        int MessagePending(IntPtr hTaskCallee, int dwTickCount, int dwPendingType);
    }

    internal class OleMessageFilter : IOleMessageFilter
    {
        private const int SERVERCALL_ISHANDLED = 0;
        private const int SERVERCALL_RETRYLATER = 2;
        private const int PENDINGMSG_WAITDEFPROCESS = 2;
        private const int RetryWindowMs = 30000;

        [DllImport("ole32.dll")]
        private static extern int CoRegisterMessageFilter(IOleMessageFilter newFilter, out IOleMessageFilter oldFilter);

        public static void Register()
        {
            try { CoRegisterMessageFilter(new OleMessageFilter(), out _); } catch { }
        }

        public static void Revoke()
        {
            try { CoRegisterMessageFilter(null, out _); } catch { }
        }

        public int HandleInComingCall(int dwCallType, IntPtr hTaskCaller, int dwTickCount, IntPtr lpInterfaceInfo)
            => SERVERCALL_ISHANDLED;

        public int RetryRejectedCall(IntPtr hTaskCallee, int dwTickCount, int dwRejectType)
        {
            // Return >= 100: wait that many ms and retry. -1: cancel the call.
            if (dwRejectType != SERVERCALL_RETRYLATER || dwTickCount >= RetryWindowMs)
                return -1;
            return 100;
        }

        public int MessagePending(IntPtr hTaskCallee, int dwTickCount, int dwPendingType)
            => PENDINGMSG_WAITDEFPROCESS;
    }
}
