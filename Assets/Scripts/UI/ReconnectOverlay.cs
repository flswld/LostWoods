// Hk4eClient 在重连过程中显示的极简 IMGUI 横幅。
// 挂到 Hk4eClientRunner(DontDestroyOnLoad)下,所以场景切换不会丢,
// 不论身处 login 场景还是 BigWorld 场景都能看到。
using UnityEngine;
using LostWoods.Net.Client;

namespace LostWoods.UI
{
    public sealed class ReconnectOverlay : MonoBehaviour
    {
        private Hk4eClient _client;
        private int _attempt;
        private bool _visible;

        public static void AttachTo(Hk4eClientRunner runner)
        {
            var go = new GameObject("[ReconnectOverlay]");
            go.transform.SetParent(runner.transform, worldPositionStays: false);
            var overlay = go.AddComponent<ReconnectOverlay>();
            overlay._client = runner.Client;
            overlay._client.OnReconnecting += overlay.OnReconnecting;
            overlay._client.OnReconnected  += overlay.OnReconnected;
        }

        private void OnReconnecting(int attempt)
        {
            _attempt = attempt;
            _visible = true;
        }

        private void OnReconnected()
        {
            _visible = false;
        }

        private void OnDestroy()
        {
            if (_client == null) return;
            _client.OnReconnecting -= OnReconnecting;
            _client.OnReconnected  -= OnReconnected;
        }

        private void OnGUI()
        {
            if (!_visible) return;
            const int w = 320, h = 48;
            var rect = new Rect((Screen.width - w) / 2, 24, w, h);
            GUI.Box(rect, $"连接已断开，重连中 (第 {_attempt} 次) ...");
        }
    }
}
