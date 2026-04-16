// P/Invoke bindings for mihoyonetkcp.dll.
// API mirrors hk4e-go/docs/mihoyonettcp/dll.h (the KCP and TCP builds ship with identical exports).
// All exports are C-linkage cdecl; the DLL holds process-global state (only one client at a time).
using System;
using System.Runtime.InteropServices;

namespace LostWoods.Net.Hk4e.Transport
{
    internal enum KcpEventType : int
    {
        NotSet = -1,
        Connect = 0,
        ConnectFailed = 1,
        Disconnect = 2,
        RecvMsg = 3,
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct KcpClientInitParams
    {
        public uint connection_timeout_time;
        public uint mtu;
        public uint snd_wnd;
        public uint rcv_wnd;
        public int  kcp_log_mask;
    }

    // MSVC lays out AllHostAddress as: is_ipv6 @0, 3-byte pad, host_v4 @4, host_v6[16] @8. Total 24 bytes.
    // host_v6 is left implicit via Size=24 — the struct is zero-initialised in C# (IPv4 path), and
    // declaring it as a fixed buffer would require enabling /unsafe project-wide.
    [StructLayout(LayoutKind.Explicit, Size = 24)]
    internal struct AllHostAddress
    {
        [FieldOffset(0)] public byte is_ipv6;
        [FieldOffset(4)] public uint host_v4;   // already in network byte order (matches in_addr.S_addr)
    }

    // AllHostAddress @0 (24B), port @24 (2B), 2-byte tail pad → 28 bytes total.
    [StructLayout(LayoutKind.Explicit, Size = 28)]
    internal struct NativeKcpAddress
    {
        [FieldOffset(0)]  public AllHostAddress host;
        [FieldOffset(24)] public ushort port;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct KcpPacket
    {
        public IntPtr data;    // header says int* but semantically unsigned char*
        public uint   dataLen;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct KcpEvent
    {
        public int    type;    // KcpEventType
        public uint   token;
        public uint   data;
        public IntPtr packet;  // KcpPacket*; valid only when type == RecvMsg
    }

    internal static class KcpNative
    {
        private const string Dll = "mihoyonetkcp";

        [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
        public static extern IntPtr kcp_client_create(ref KcpClientInitParams param);

        [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
        public static extern void kcp_client_destroy(IntPtr handle);

        [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
        public static extern int kcp_client_connect(IntPtr handle, ref NativeKcpAddress address, uint token, uint data);

        [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
        public static extern void kcp_client_disconnect(IntPtr handle, uint token, uint data);

        [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
        public static extern int kcp_client_reconnect(IntPtr handle, uint token, uint data);

        [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
        public static extern IntPtr kcp_packet_create([In] byte[] data, int len);

        [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
        public static extern void kcp_packet_destroy(IntPtr packet);

        // NOTE: send_packet destroys the packet internally on success — the caller must NOT free it.
        [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
        public static extern int kcp_client_send_packet(IntPtr handle, IntPtr packet);

        [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
        public static extern int kcp_client_try_deque_event(IntPtr handle, ref KcpEvent evt);

        [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
        public static extern void kcp_set_log_callback(IntPtr log_callback);

        [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
        public static extern void kcp_client_set_log_mask(IntPtr handle, int log_mask);

        [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
        public static extern int kcp_client_network_thread(IntPtr handle);

        [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
        public static extern int kcp_client_get_rtt(IntPtr handle);

        [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
        public static extern int kcp_client_get_packet_loss(IntPtr handle);

        [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
        public static extern int kcp_client_get_rx_bandwidth(IntPtr handle);

        [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
        public static extern int kcp_client_get_tx_bandwidth(IntPtr handle);
    }
}
