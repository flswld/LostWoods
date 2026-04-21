// Popup dialog for "join another player's multiplayer world":
//   - UID input + OK/Cancel buttons, built entirely in code (no prefab / scene deps).
//   - OK parses the UID and sends PlayerApplyEnterMpReq via the active Hk4eClient.
//   - Listens on Hk4eClient.OnMessage for PlayerApplyEnterMpResultNotify:
//       IsAgreed==true  → send JoinPlayerSceneReq, server will then push a fresh
//                         PlayerEnterSceneNotify which triggers the re-entry handshake.
//       IsAgreed==false → log rejection (with Reason / TargetNickname).
//   - Subscription lives for the whole component lifetime (not tied to Show/Hide) because the
//     Notify can arrive after the dialog has closed.
//   - Hidden by default; MainUiController.MpButton() calls Show().
using System;
using Google.Protobuf;
using UnityEngine;
using UnityEngine.UI;
using Proto;
using LostWoods.Net.Hk4e.Client;

namespace LostWoods.UI
{
    public sealed class MpDialogController : MonoBehaviour
    {
        private GameObject _root;
        private InputField _uidInput;
        private Text _hintText;
        private Hk4eClient _client;

        private void Awake()
        {
            BuildUi();
            _root.SetActive(false);

            var runner = Hk4eClientRunner.Instance;
            _client = runner != null ? runner.Client : null;
            if (_client != null) _client.OnMessage += OnClientMessage;
        }

        private void OnDestroy()
        {
            if (_client != null) _client.OnMessage -= OnClientMessage;
            _client = null;
        }

        public void Show()
        {
            if (_uidInput != null) _uidInput.text = string.Empty;
            if (_hintText != null) _hintText.text = string.Empty;
            _root.SetActive(true);
            if (_uidInput != null) _uidInput.ActivateInputField();
        }

        public void Hide()
        {
            if (_root != null) _root.SetActive(false);
        }

        private void OnOk()
        {
            var raw = _uidInput != null ? _uidInput.text.Trim() : string.Empty;
            if (!uint.TryParse(raw, out uint targetUid) || targetUid == 0)
            {
                if (_hintText != null) _hintText.text = "请输入合法的 UID";
                return;
            }
            if (_client == null || _client.State != Hk4eClientState.EnteredScene)
            {
                if (_hintText != null) _hintText.text = "当前未在场景中";
                return;
            }
            try
            {
                _client.Send(new PlayerApplyEnterMpReq { TargetUid = targetUid });
                Debug.Log($"[MpDialog] PlayerApplyEnterMpReq sent, target_uid={targetUid}");
            }
            catch (Exception e)
            {
                Debug.LogException(e);
                if (_hintText != null) _hintText.text = "发送失败，查看日志";
                return;
            }
            Hide();
        }

        private void OnClientMessage(ushort cmdId, IMessage message)
        {
            if (!(message is PlayerApplyEnterMpResultNotify notify)) return;

            if (!notify.IsAgreed)
            {
                Debug.LogWarning($"[MpDialog] PlayerApplyEnterMpResultNotify refused — targetUid={notify.TargetUid}, nickname='{notify.TargetNickname}', reason={notify.Reason}");
                return;
            }

            Debug.Log($"[MpDialog] PlayerApplyEnterMpResultNotify agreed (targetUid={notify.TargetUid}, nickname='{notify.TargetNickname}') — sending JoinPlayerSceneReq");
            if (_client == null || _client.State != Hk4eClientState.EnteredScene)
            {
                Debug.LogWarning($"[MpDialog] cannot send JoinPlayerSceneReq — client state={_client?.State.ToString() ?? "null"}");
                return;
            }
            try
            {
                _client.Send(new JoinPlayerSceneReq { TargetUid = notify.TargetUid });
            }
            catch (Exception e)
            {
                Debug.LogException(e);
            }
        }

        // ---------- UI construction ----------
        private void BuildUi()
        {
            var font = GrabProjectFont();
            int uiLayer = LayerMask.NameToLayer("UI");

            // Full-screen translucent overlay
            _root = CreateChild(transform, "MpDialog", uiLayer);
            var rootRt = _root.AddComponent<RectTransform>();
            Stretch(rootRt);
            var overlayImg = _root.AddComponent<Image>();
            overlayImg.color = new Color(0f, 0f, 0f, 0.55f);
            overlayImg.raycastTarget = true; // block clicks behind

            // Center panel
            var panel = CreateChild(_root.transform, "Panel", uiLayer);
            var panelRt = panel.AddComponent<RectTransform>();
            panelRt.sizeDelta = new Vector2(720, 400);
            panelRt.anchorMin = new Vector2(0.5f, 0.5f);
            panelRt.anchorMax = new Vector2(0.5f, 0.5f);
            panelRt.anchoredPosition = Vector2.zero;
            var panelImg = panel.AddComponent<Image>();
            panelImg.color = new Color(0.18f, 0.18f, 0.18f, 1f);

            // Title
            var title = CreateChild(panel.transform, "Title", uiLayer);
            var titleRt = title.AddComponent<RectTransform>();
            titleRt.sizeDelta = new Vector2(680, 70);
            titleRt.anchorMin = new Vector2(0.5f, 1f);
            titleRt.anchorMax = new Vector2(0.5f, 1f);
            titleRt.anchoredPosition = new Vector2(0, -55);
            var titleText = title.AddComponent<Text>();
            titleText.text = "加入别人的世界";
            titleText.font = font;
            titleText.fontSize = 36;
            titleText.alignment = TextAnchor.MiddleCenter;
            titleText.color = Color.white;

            // Label
            var label = CreateChild(panel.transform, "Label", uiLayer);
            var labelRt = label.AddComponent<RectTransform>();
            labelRt.sizeDelta = new Vector2(600, 40);
            labelRt.anchorMin = new Vector2(0.5f, 0.5f);
            labelRt.anchorMax = new Vector2(0.5f, 0.5f);
            labelRt.anchoredPosition = new Vector2(0, 60);
            var labelText = label.AddComponent<Text>();
            labelText.text = "目标玩家 UID：";
            labelText.font = font;
            labelText.fontSize = 26;
            labelText.alignment = TextAnchor.MiddleLeft;
            labelText.color = new Color(0.85f, 0.85f, 0.85f, 1f);

            // UID input
            var input = CreateChild(panel.transform, "UidInput", uiLayer);
            var inputRt = input.AddComponent<RectTransform>();
            inputRt.sizeDelta = new Vector2(600, 64);
            inputRt.anchorMin = new Vector2(0.5f, 0.5f);
            inputRt.anchorMax = new Vector2(0.5f, 0.5f);
            inputRt.anchoredPosition = new Vector2(0, 0);
            var inputImg = input.AddComponent<Image>();
            inputImg.color = Color.white;
            var inputField = input.AddComponent<InputField>();

            var ph = CreateChild(input.transform, "Placeholder", uiLayer);
            var phRt = ph.AddComponent<RectTransform>();
            Stretch(phRt, new Vector2(14, 8), new Vector2(-14, -8));
            var phText = ph.AddComponent<Text>();
            phText.text = "例如 10001";
            phText.font = font;
            phText.fontSize = 28;
            phText.fontStyle = FontStyle.Italic;
            phText.color = new Color(0.5f, 0.5f, 0.5f, 0.85f);
            phText.alignment = TextAnchor.MiddleLeft;

            var txt = CreateChild(input.transform, "Text", uiLayer);
            var txtRt = txt.AddComponent<RectTransform>();
            Stretch(txtRt, new Vector2(14, 8), new Vector2(-14, -8));
            var txtText = txt.AddComponent<Text>();
            txtText.font = font;
            txtText.fontSize = 28;
            txtText.color = Color.black;
            txtText.supportRichText = false;
            txtText.alignment = TextAnchor.MiddleLeft;

            inputField.textComponent = txtText;
            inputField.placeholder = phText;
            inputField.contentType = InputField.ContentType.IntegerNumber;
            inputField.lineType = InputField.LineType.SingleLine;
            inputField.characterLimit = 12;
            _uidInput = inputField;

            // Hint line (error messages)
            var hint = CreateChild(panel.transform, "Hint", uiLayer);
            var hintRt = hint.AddComponent<RectTransform>();
            hintRt.sizeDelta = new Vector2(600, 30);
            hintRt.anchorMin = new Vector2(0.5f, 0.5f);
            hintRt.anchorMax = new Vector2(0.5f, 0.5f);
            hintRt.anchoredPosition = new Vector2(0, -50);
            _hintText = hint.AddComponent<Text>();
            _hintText.font = font;
            _hintText.fontSize = 22;
            _hintText.alignment = TextAnchor.MiddleCenter;
            _hintText.color = new Color(1f, 0.55f, 0.55f, 1f);

            // OK / Cancel
            var okBtn = BuildButton(panel.transform, "OkButton", "确定", font,
                new Vector2(-140, 70), new Color(0.22f, 0.55f, 0.24f, 1f), uiLayer);
            okBtn.onClick.AddListener(OnOk);

            var cancelBtn = BuildButton(panel.transform, "CancelButton", "取消", font,
                new Vector2(140, 70), new Color(0.55f, 0.22f, 0.22f, 1f), uiLayer);
            cancelBtn.onClick.AddListener(Hide);
        }

        private static Button BuildButton(Transform parent, string name, string label, Font font,
                                          Vector2 anchoredPos, Color color, int uiLayer)
        {
            var go = CreateChild(parent, name, uiLayer);
            var rt = go.AddComponent<RectTransform>();
            rt.sizeDelta = new Vector2(220, 76);
            rt.anchorMin = new Vector2(0.5f, 0f);
            rt.anchorMax = new Vector2(0.5f, 0f);
            rt.anchoredPosition = anchoredPos;
            var img = go.AddComponent<Image>();
            img.color = color;
            var btn = go.AddComponent<Button>();
            btn.targetGraphic = img;

            var textGo = CreateChild(go.transform, "Text", uiLayer);
            var trt = textGo.AddComponent<RectTransform>();
            Stretch(trt);
            var txt = textGo.AddComponent<Text>();
            txt.text = label;
            txt.font = font;
            txt.fontSize = 30;
            txt.alignment = TextAnchor.MiddleCenter;
            txt.color = Color.white;
            return btn;
        }

        private static GameObject CreateChild(Transform parent, string name, int layer)
        {
            var go = new GameObject(name);
            if (layer >= 0) go.layer = layer;
            go.transform.SetParent(parent, false);
            return go;
        }

        private static void Stretch(RectTransform rt)
        {
            rt.anchorMin = Vector2.zero;
            rt.anchorMax = Vector2.one;
            rt.offsetMin = Vector2.zero;
            rt.offsetMax = Vector2.zero;
        }

        private static void Stretch(RectTransform rt, Vector2 offsetMin, Vector2 offsetMax)
        {
            rt.anchorMin = Vector2.zero;
            rt.anchorMax = Vector2.one;
            rt.offsetMin = offsetMin;
            rt.offsetMax = offsetMax;
        }

        // The project's Canvas already renders Chinese correctly in other buttons; reuse the
        // same Font so our dialog inherits that support. Fall back to the legacy built-in.
        private static Font GrabProjectFont()
        {
            var sample = GameObject.Find("Ui_BigWorld_Canvas/LogoutButton/Text");
            if (sample != null)
            {
                var t = sample.GetComponent<Text>();
                if (t != null && t.font != null) return t.font;
            }
            Font f = Resources.GetBuiltinResource<Font>("LegacyRuntime.ttf");
            if (f == null) f = Resources.GetBuiltinResource<Font>("Arial.ttf");
            return f;
        }
    }
}
