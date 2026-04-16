// Minimal IMGUI dialog for first-login nickname entry.
// Attaches itself on demand when Hk4eClient raises OnBornDataRequired and auto-destroys
// after SubmitBornData is called. Deliberately no prefab/UI-Toolkit wiring — this is
// meant to be the smallest viable path to complete the login handshake end-to-end.
using UnityEngine;

namespace LostWoods.Net.Hk4e.Client
{
    public sealed class NicknameDialog : MonoBehaviour
    {
        private const uint DefaultAvatarId = 10000007;

        private Hk4eClient _client;
        private string _nickname = "Traveler";
        private bool _submitted;

        /// <summary>Attach a dialog as a child of Hk4eClientRunner and wire it up to the client.</summary>
        public static void AttachTo(Hk4eClientRunner runner)
        {
            var go = new GameObject("[NicknameDialog]");
            go.transform.SetParent(runner.transform, worldPositionStays: false);
            var dlg = go.AddComponent<NicknameDialog>();
            dlg._client = runner.Client;
        }

        private void OnGUI()
        {
            if (_submitted || _client == null) return;
            if (_client.State != Hk4eClientState.AwaitingBornData) return;

            const int w = 360, h = 150;
            var rect = new Rect((Screen.width - w) / 2, (Screen.height - h) / 2, w, h);
            GUI.ModalWindow(GetInstanceID(), rect, DrawWindow, "欢迎来到提瓦特");
        }

        private void DrawWindow(int id)
        {
            GUILayout.Space(12);
            GUILayout.Label("请输入你的昵称：");
            GUI.SetNextControlName("nick");
            _nickname = GUILayout.TextField(_nickname ?? "", 30);
            GUI.FocusControl("nick");
            GUILayout.Space(8);
            GUILayout.BeginHorizontal();
            GUILayout.FlexibleSpace();
            if (GUILayout.Button("确定", GUILayout.Width(100), GUILayout.Height(28)))
            {
                Submit();
            }
            GUILayout.FlexibleSpace();
            GUILayout.EndHorizontal();
        }

        private void Submit()
        {
            var name = (_nickname ?? "").Trim();
            if (string.IsNullOrEmpty(name)) name = "Traveler";
            _submitted = true;
            _client.SubmitBornData(name, DefaultAvatarId);
            Destroy(gameObject);
        }
    }
}
