// First-login nickname entry dialog, matched in style to MpDialogController.
// Attaches itself on demand when Hk4eClient raises OnBornDataRequired, builds its own
// Canvas (the Login scene Canvas isn't guaranteed to still be alive once we transition),
// and auto-destroys after SubmitBornData is called.
using System;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;
using LostWoods.Net.Hk4e.Client;

namespace LostWoods.UI
{
    public sealed class NicknameDialog : MonoBehaviour
    {
        private const uint DefaultAvatarId = 10000007;

        private Hk4eClient _client;
        private GameObject _root;
        private InputField _nameInput;
        private Text _hintText;
        private bool _submitted;

        /// <summary>Attach a dialog as a child of Hk4eClientRunner and wire it up to the client.</summary>
        public static void AttachTo(Hk4eClientRunner runner)
        {
            var go = new GameObject("[NicknameDialog]");
            go.transform.SetParent(runner.transform, worldPositionStays: false);
            var dlg = go.AddComponent<NicknameDialog>();
            dlg._client = runner.Client;
        }

        private void Awake()
        {
            EnsureEventSystem();
            BuildUi();
            if (_nameInput != null) _nameInput.ActivateInputField();
        }

        private void Update()
        {
            if (_submitted || _client == null) return;
            bool shouldShow = _client.State == Hk4eClientState.AwaitingBornData;
            if (_root != null && _root.activeSelf != shouldShow) _root.SetActive(shouldShow);
        }

        private void OnOk()
        {
            if (_submitted) return;
            var name = (_nameInput != null ? _nameInput.text : "").Trim();
            if (string.IsNullOrEmpty(name)) name = "Traveler";
            if (_client == null || _client.State != Hk4eClientState.AwaitingBornData)
            {
                if (_hintText != null) _hintText.text = "当前状态无法提交";
                return;
            }
            try
            {
                _submitted = true;
                _client.SubmitBornData(name, DefaultAvatarId);
            }
            catch (Exception e)
            {
                Debug.LogException(e);
                _submitted = false;
                if (_hintText != null) _hintText.text = "提交失败，查看日志";
                return;
            }
            Destroy(gameObject);
        }

        // ---------- UI construction ----------
        private void BuildUi()
        {
            var font = GrabProjectFont();
            int uiLayer = LayerMask.NameToLayer("UI");

            // Dedicated Canvas — NicknameDialog runs before/around the Login→BigWorld scene swap,
            // so we can't count on an existing Canvas being alive for the whole lifetime.
            var canvasGo = CreateChild(transform, "NicknameDialogCanvas", uiLayer);
            var canvas = canvasGo.AddComponent<Canvas>();
            canvas.renderMode = RenderMode.ScreenSpaceOverlay;
            canvas.sortingOrder = 5000; // above the Login UI
            var scaler = canvasGo.AddComponent<CanvasScaler>();
            scaler.uiScaleMode = CanvasScaler.ScaleMode.ScaleWithScreenSize;
            scaler.referenceResolution = new Vector2(1920, 1080);
            scaler.screenMatchMode = CanvasScaler.ScreenMatchMode.MatchWidthOrHeight;
            scaler.matchWidthOrHeight = 0.5f;
            canvasGo.AddComponent<GraphicRaycaster>();

            // Full-screen translucent overlay
            _root = CreateChild(canvasGo.transform, "NicknameDialog", uiLayer);
            var rootRt = _root.AddComponent<RectTransform>();
            Stretch(rootRt);
            var overlayImg = _root.AddComponent<Image>();
            overlayImg.color = new Color(0f, 0f, 0f, 0.55f);
            overlayImg.raycastTarget = true;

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
            titleText.text = "欢迎来到提瓦特";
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
            labelText.text = "请输入你的昵称：";
            labelText.font = font;
            labelText.fontSize = 26;
            labelText.alignment = TextAnchor.MiddleLeft;
            labelText.color = new Color(0.85f, 0.85f, 0.85f, 1f);

            // Nickname input
            var input = CreateChild(panel.transform, "NameInput", uiLayer);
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
            phText.text = "Traveler";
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
            inputField.contentType = InputField.ContentType.Standard;
            inputField.lineType = InputField.LineType.SingleLine;
            inputField.characterLimit = 30;
            inputField.text = "Traveler";
            _nameInput = inputField;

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

            // OK button (centered)
            var okBtn = BuildButton(panel.transform, "OkButton", "确定", font,
                new Vector2(0, 70), new Color(0.22f, 0.55f, 0.24f, 1f), uiLayer);
            okBtn.onClick.AddListener(OnOk);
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

        // Mirror MpDialog's font-pick trick: steal the font from an existing Text in the scene so
        // Chinese glyphs render correctly, falling back to the legacy built-in if nothing's there.
        private static Font GrabProjectFont()
        {
            var sample = GameObject.Find("Ui_BigWorld_Canvas/LogoutButton/Text");
            if (sample != null)
            {
                var t = sample.GetComponent<Text>();
                if (t != null && t.font != null) return t.font;
            }
            // Login scene fallback — any Text in the active scene will do.
            foreach (var t in Resources.FindObjectsOfTypeAll<Text>())
            {
                if (t != null && t.font != null) return t.font;
            }
            Font f = Resources.GetBuiltinResource<Font>("LegacyRuntime.ttf");
            if (f == null) f = Resources.GetBuiltinResource<Font>("Arial.ttf");
            return f;
        }

        // UI clicks need an EventSystem to dispatch. The Login scene has one, but the dialog may
        // outlive the scene transition — so guarantee it ourselves.
        private static void EnsureEventSystem()
        {
            if (EventSystem.current != null) return;
            var go = new GameObject("[EventSystem]");
            go.AddComponent<EventSystem>();
            go.AddComponent<StandaloneInputModule>();
        }
    }
}
