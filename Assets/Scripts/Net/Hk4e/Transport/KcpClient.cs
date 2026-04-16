// Managed wrapper around mihoyonetkcp.dll.
// Runs two background threads — one ticks kcp_client_network_thread, the other drains events
// via kcp_client_try_deque_event — and marshals results onto a thread-safe queue so that
// DispatchEvents() (called from Unity's main thread every frame) can deliver callbacks safely.
//
// The DLL keeps process-global state, so only a single instance of KcpClient may exist.
using System;
using System.Collections.Concurrent;
using System.Net;
using System.Runtime.InteropServices;
using System.Threading;
using UnityEngine;

namespace LostWoods.Net.Hk4e.Transport
{
    public sealed class KcpClient : IDisposable
    {
        private static KcpClient s_instance;

        private IntPtr _handle;
        private Thread _networkThread;
        private Thread _eventThread;
        private volatile bool _running;
        private readonly ConcurrentQueue<QueuedEvent> _events = new ConcurrentQueue<QueuedEvent>();

        public event Action OnConnected;
        public event Action OnConnectFailed;
        public event Action OnDisconnected;
        public event Action<byte[]> OnReceived;

        public bool IsConnected { get; private set; }
        public int Rtt => _handle == IntPtr.Zero ? 0 : KcpNative.kcp_client_get_rtt(_handle);

        public KcpClient(uint connectionTimeoutTime = 30,
                         uint mtu = 1200,
                         uint sndWnd = 256,
                         uint rcvWnd = 256,
                         int kcpLogMask = 0)
        {
            if (s_instance != null)
            {
                throw new InvalidOperationException(
                    "mihoyonetkcp.dll uses process-global state; only one KcpClient may exist at a time.");
            }
            s_instance = this;

            var p = new KcpClientInitParams
            {
                connection_timeout_time = connectionTimeoutTime,
                mtu = mtu,
                snd_wnd = sndWnd,
                rcv_wnd = rcvWnd,
                kcp_log_mask = kcpLogMask,
            };
            _handle = KcpNative.kcp_client_create(ref p);
            if (_handle == IntPtr.Zero)
            {
                s_instance = null;
                throw new InvalidOperationException("kcp_client_create returned NULL");
            }

            _running = true;
            _networkThread = new Thread(NetworkLoop) { IsBackground = true, Name = "KcpNetwork" };
            _eventThread   = new Thread(EventLoop)   { IsBackground = true, Name = "KcpEvent"   };
            _networkThread.Start();
            _eventThread.Start();
        }

        /// <summary>Initiates a connect. Returns true if the DLL accepted the request.</summary>
        public bool Connect(string ip, ushort port, uint token = 0, uint data = 0)
        {
            if (_handle == IntPtr.Zero) return false;

            var bytes = IPAddress.Parse(ip).GetAddressBytes();
            if (bytes.Length != 4) throw new NotSupportedException("IPv6 is not supported by mihoyonetkcp.dll");
            // host_v4 mirrors Winsock's in_addr.S_addr: the 4 bytes laid out in memory as [b0, b1, b2, b3],
            // which on little-endian x86/x64 reads back as (b0 | b1<<8 | b2<<16 | b3<<24).
            uint hostV4 = (uint)(bytes[0]
                                 | (bytes[1] << 8)
                                 | (bytes[2] << 16)
                                 | (bytes[3] << 24));

            var addr = default(NativeKcpAddress);
            addr.host.is_ipv6 = 0;
            addr.host.host_v4 = hostV4;
            addr.port = port;

            int r = KcpNative.kcp_client_connect(_handle, ref addr, token, data);
            return r == 0;
        }

        public void Disconnect(uint token = 0, uint data = 0)
        {
            if (_handle == IntPtr.Zero) return;
            KcpNative.kcp_client_disconnect(_handle, token, data);
            IsConnected = false;
        }

        /// <summary>Send a single transport payload (the DLL prepends its own framing).</summary>
        public bool Send(byte[] payload)
        {
            return payload != null && Send(payload, 0, payload.Length);
        }

        public bool Send(byte[] payload, int offset, int length)
        {
            if (_handle == IntPtr.Zero || payload == null || length <= 0) return false;

            byte[] toSend;
            if (offset == 0 && length == payload.Length)
            {
                toSend = payload;
            }
            else
            {
                toSend = new byte[length];
                Buffer.BlockCopy(payload, offset, toSend, 0, length);
            }

            IntPtr pkt = KcpNative.kcp_packet_create(toSend, length);
            if (pkt == IntPtr.Zero) return false;
            // DLL frees `pkt` inside kcp_client_send_packet — do NOT destroy it from C#.
            return KcpNative.kcp_client_send_packet(_handle, pkt) == 0;
        }

        /// <summary>Drains queued events and invokes callbacks on the calling thread. Call every Unity frame.</summary>
        public void DispatchEvents(int maxEvents = 256)
        {
            for (int i = 0; i < maxEvents; i++)
            {
                if (!_events.TryDequeue(out var ev)) return;
                switch (ev.Type)
                {
                    case KcpEventType.Connect:
                        IsConnected = true;
                        SafeInvoke(OnConnected);
                        break;
                    case KcpEventType.ConnectFailed:
                        IsConnected = false;
                        SafeInvoke(OnConnectFailed);
                        break;
                    case KcpEventType.Disconnect:
                        IsConnected = false;
                        SafeInvoke(OnDisconnected);
                        break;
                    case KcpEventType.RecvMsg:
                        SafeInvoke(OnReceived, ev.Payload);
                        break;
                }
            }
        }

        private void NetworkLoop()
        {
            while (_running)
            {
                try
                {
                    KcpNative.kcp_client_network_thread(_handle);
                }
                catch (Exception e)
                {
                    Debug.LogException(e);
                }
                Thread.Sleep(1);
            }
        }

        private void EventLoop()
        {
            KcpEvent evt = default;
            while (_running)
            {
                int r;
                try
                {
                    r = KcpNative.kcp_client_try_deque_event(_handle, ref evt);
                }
                catch (Exception e)
                {
                    Debug.LogException(e);
                    Thread.Sleep(1);
                    continue;
                }

                if (r != 0)
                {
                    Thread.Sleep(1);
                    continue;
                }

                var type = (KcpEventType)evt.type;
                byte[] payload = null;
                if (type == KcpEventType.RecvMsg && evt.packet != IntPtr.Zero)
                {
                    try
                    {
                        var pkt = Marshal.PtrToStructure<KcpPacket>(evt.packet);
                        if (pkt.dataLen > 0 && pkt.data != IntPtr.Zero)
                        {
                            payload = new byte[pkt.dataLen];
                            Marshal.Copy(pkt.data, payload, 0, (int)pkt.dataLen);
                        }
                        else
                        {
                            payload = Array.Empty<byte>();
                        }
                    }
                    finally
                    {
                        // The event packet is owned by us after deque; always free.
                        KcpNative.kcp_packet_destroy(evt.packet);
                    }
                }
                _events.Enqueue(new QueuedEvent { Type = type, Payload = payload });
            }
        }

        private static void SafeInvoke(Action cb)
        {
            if (cb == null) return;
            try { cb.Invoke(); } catch (Exception e) { Debug.LogException(e); }
        }

        private static void SafeInvoke(Action<byte[]> cb, byte[] data)
        {
            if (cb == null) return;
            try { cb.Invoke(data); } catch (Exception e) { Debug.LogException(e); }
        }

        public void Dispose()
        {
            if (s_instance != this) return;

            _running = false;
            try { _networkThread?.Join(200); } catch { /* best-effort */ }
            try { _eventThread?.Join(200);   } catch { /* best-effort */ }

            if (_handle != IntPtr.Zero)
            {
                try { KcpNative.kcp_client_disconnect(_handle, 0, 0); } catch { /* best-effort */ }
                try { KcpNative.kcp_client_destroy(_handle); }          catch { /* best-effort */ }
                _handle = IntPtr.Zero;
            }

            _events.Clear();
            s_instance = null;
        }

        private struct QueuedEvent
        {
            public KcpEventType Type;
            public byte[] Payload;
        }
    }

    internal static class ConcurrentQueueExtensions
    {
        public static void Clear<T>(this ConcurrentQueue<T> q)
        {
            while (q.TryDequeue(out _)) { }
        }
    }
}
