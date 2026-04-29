// Minimal IMGUI banner shown while Hk4eClient is cycling through reconnect attempts.
// Attaches as a child of Hk4eClientRunner (DontDestroyOnLoad) so it survives scene changes
// and is visible regardless of whether we're in the login or BigWorld scene.
using UnityEngine;
using LostWoods.Net.Hk4e.Client;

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
