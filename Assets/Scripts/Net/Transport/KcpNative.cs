// mihoyonetkcp.dll 的 P/Invoke 绑定。
// API 对应 lost-woods-go/docs/mihoyonettcp/dll.h(KCP 和 TCP 两个构建版本导出的符号一致)。
// 所有导出都是 C 链接 cdecl;DLL 内部维护进程级全局状态(同时只能有一个 client)。
using System;
using System.Runtime.InteropServices;

namespace LostWoods.Net.Transport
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

    // MSVC 对 AllHostAddress 的布局: is_ipv6 @0,3 字节 padding,host_v4 @4,host_v6[16] @8,共 24 字节。
    // host_v6 通过 Size=24 隐式占位 — C# 这边结构体是 0 初始化(走 IPv4 路径),
    // 把它显式声明成 fixed buffer 会要求项目级开启 /unsafe,所以不写。
    [StructLayout(LayoutKind.Explicit, Size = 24)]
    internal struct AllHostAddress
    {
        [FieldOffset(0)] public byte is_ipv6;
        [FieldOffset(4)] public uint host_v4;   // 已经是网络字节序(对应 in_addr.S_addr)
    }

    // AllHostAddress @0 (24B),port @24 (2B),尾部 2 字节 padding → 共 28 字节。
    [StructLayout(LayoutKind.Explicit, Size = 28)]
    internal struct NativeKcpAddress
    {
        [FieldOffset(0)]  public AllHostAddress host;
        [FieldOffset(24)] public ushort port;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct KcpPacket
    {
        public IntPtr data;    // 头文件里写的是 int*,实际语义是 unsigned char*
        public uint   dataLen;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct KcpEvent
    {
        public int    type;    // KcpEventType
        public uint   token;
        public uint   data;
        public IntPtr packet;  // KcpPacket*;仅当 type == RecvMsg 时有效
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

        // 注意: send_packet 成功后会在内部销毁 packet — 调用方不能再 free。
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
