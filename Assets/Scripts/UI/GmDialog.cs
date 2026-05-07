// GM 命令输入弹窗:
//   - 单行命令输入框 + OK/Cancel 按钮,代码构建,跟 MpDialog 一个风格。
//   - OK 把命令字符串包成 GmTalkReq 发到服务端,服务端解析执行。
//   - 触发方式由 MainUi 管: PC 按 `/~ 键, Android 屏幕左上角 5 连击。
//   - 默认隐藏。
using System;
using Google.Protobuf;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;
using Proto;
using LostWoods.Net.Client;

namespace LostWoods.UI
{
    public sealed class GmDialog : MonoBehaviour
    {
        private GameObject _root;
        private InputField _cmdInput;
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

        // 服务端执行结果回包,记日志即可。Retcode==0 是成功,非 0 是失败(retmsg 通常带说明)。
        private void OnClientMessage(ushort cmdId, IMessage message)
        {
            if (!(message is GmTalkRsp rsp)) return;
            if (rsp.Retcode == 0)
                Debug.Log($"[GmDialog] GmTalkRsp ok — msg='{rsp.Msg}', retmsg='{rsp.Retmsg}'");
            else
                Debug.LogWarning($"[GmDialog] GmTalkRsp failed — retcode={rsp.Retcode}, retmsg='{rsp.Retmsg}', msg='{rsp.Msg}'");
        }

        public bool IsVisible => _root != null && _root.activeSelf;

        private void Update()
        {
            if (!IsVisible) return;
            // Esc 关闭对话框 — 不论是否有 InputField 焦点都生效
            if (Input.GetKeyDown(KeyCode.Escape))
            {
                Hide();
                return;
            }
            // 输入框有焦点时回车 = 点确定
            if (_cmdInput == null) return;
            var es = EventSystem.current;
            if (es == null || es.currentSelectedGameObject != _cmdInput.gameObject) return;
            if (Input.GetKeyDown(KeyCode.Return) || Input.GetKeyDown(KeyCode.KeypadEnter))
                OnOk();
        }

        public void Show()
        {
            if (_cmdInput != null) _cmdInput.text = string.Empty;
            if (_hintText != null) _hintText.text = string.Empty;
            _root.SetActive(true);
            if (_cmdInput != null) _cmdInput.ActivateInputField();
        }

        public void Hide()
        {
            if (_root != null) _root.SetActive(false);
            // 清 selection,防止 dialog 关闭后 WASD 触发 StandaloneInputModule 的 UI 导航
            var es = EventSystem.current;
            if (es != null) es.SetSelectedGameObject(null);
        }

        private void OnOk()
        {
            var cmd = _cmdInput != null ? _cmdInput.text.Trim() : string.Empty;
            if (string.IsNullOrEmpty(cmd))                                           { Fail("请输入命令"); return; }
            if (_client == null || _client.State != Hk4eClientState.EnteredScene)    { Fail("当前未在场景中"); return; }
            try
            {
                _client.Send(new GmTalkReq { Msg = cmd });
                Debug.Log($"[GmDialog] GmTalkReq sent: {cmd}");
            }
            catch (Exception e)
            {
                Debug.LogException(e);
                Fail("发送失败，查看日志");
                return;
            }
            Hide();
        }

        // 验证/发送失败时:显示错误提示并把焦点拽回输入框,防止 InputField 失焦后 selection
        // 残留在按钮上,WASD 切选中 + Space 触发 onClick 的串台行为。
        private void Fail(string hint)
        {
            if (_hintText != null) _hintText.text = hint;
            if (_cmdInput != null) _cmdInput.ActivateInputField();
        }

        // ---------- UI 构建 ----------
        private void BuildUi()
        {
            var font = GrabProjectFont();
            int uiLayer = LayerMask.NameToLayer("UI");

            // 全屏半透明遮罩
            _root = CreateChild(transform, "GmDialog", uiLayer);
            var rootRt = _root.AddComponent<RectTransform>();
            Stretch(rootRt);
            var overlayImg = _root.AddComponent<Image>();
            overlayImg.color = new Color(0f, 0f, 0f, 0.55f);
            overlayImg.raycastTarget = true;

            // 居中面板
            var panel = CreateChild(_root.transform, "Panel", uiLayer);
            var panelRt = panel.AddComponent<RectTransform>();
            panelRt.sizeDelta = new Vector2(900, 400);
            panelRt.anchorMin = new Vector2(0.5f, 0.5f);
            panelRt.anchorMax = new Vector2(0.5f, 0.5f);
            panelRt.anchoredPosition = Vector2.zero;
            var panelImg = panel.AddComponent<Image>();
            panelImg.color = new Color(0.18f, 0.18f, 0.18f, 1f);

            // 标题
            var title = CreateChild(panel.transform, "Title", uiLayer);
            var titleRt = title.AddComponent<RectTransform>();
            titleRt.sizeDelta = new Vector2(860, 70);
            titleRt.anchorMin = new Vector2(0.5f, 1f);
            titleRt.anchorMax = new Vector2(0.5f, 1f);
            titleRt.anchoredPosition = new Vector2(0, -55);
            var titleText = title.AddComponent<Text>();
            titleText.text = "GM 命令";
            titleText.font = font;
            titleText.fontSize = 36;
            titleText.alignment = TextAnchor.MiddleCenter;
            titleText.color = Color.white;

            // 提示标签
            var label = CreateChild(panel.transform, "Label", uiLayer);
            var labelRt = label.AddComponent<RectTransform>();
            labelRt.sizeDelta = new Vector2(800, 40);
            labelRt.anchorMin = new Vector2(0.5f, 0.5f);
            labelRt.anchorMax = new Vector2(0.5f, 0.5f);
            labelRt.anchoredPosition = new Vector2(0, 60);
            var labelText = label.AddComponent<Text>();
            labelText.text = "命令：";
            labelText.font = font;
            labelText.fontSize = 26;
            labelText.alignment = TextAnchor.MiddleLeft;
            labelText.color = new Color(0.85f, 0.85f, 0.85f, 1f);

            // 命令输入框
            var input = CreateChild(panel.transform, "CmdInput", uiLayer);
            var inputRt = input.AddComponent<RectTransform>();
            inputRt.sizeDelta = new Vector2(800, 64);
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
            phText.text = "例如 goto 500 10 500";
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
            inputField.placeholder    = phText;
            inputField.contentType    = InputField.ContentType.Standard;
            inputField.lineType       = InputField.LineType.SingleLine;
            inputField.characterLimit = 256;
            _cmdInput = inputField;

            // 提示行(错误信息)
            var hint = CreateChild(panel.transform, "Hint", uiLayer);
            var hintRt = hint.AddComponent<RectTransform>();
            hintRt.sizeDelta = new Vector2(800, 30);
            hintRt.anchorMin = new Vector2(0.5f, 0.5f);
            hintRt.anchorMax = new Vector2(0.5f, 0.5f);
            hintRt.anchoredPosition = new Vector2(0, -50);
            _hintText = hint.AddComponent<Text>();
            _hintText.font = font;
            _hintText.fontSize = 22;
            _hintText.alignment = TextAnchor.MiddleCenter;
            _hintText.color = new Color(1f, 0.55f, 0.55f, 1f);

            // 确定 / 取消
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
