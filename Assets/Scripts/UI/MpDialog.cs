// "加入其他玩家的多人世界"弹窗:
//   - UID 输入框 + OK/Cancel 按钮,完全代码构建(不依赖 prefab / 场景)。
//   - OK 解析 UID,通过当前 Hk4eClient 发 PlayerApplyEnterMpReq。
//   - 在 Hk4eClient.OnMessage 上监听 PlayerApplyEnterMpResultNotify:
//       IsAgreed==true  → 发 JoinPlayerSceneReq,服务端会推一份新的
//                         PlayerEnterSceneNotify,触发"重新进场"握手。
//       IsAgreed==false → 打日志记录拒绝原因(Reason / TargetNickname)。
//   - 订阅生命周期跟组件一致(不绑 Show/Hide),因为 Notify 可能在弹窗关闭后才到。
//   - 默认隐藏;MainUi.MpButton() 调用 Show() 时显示。
using System;
using Google.Protobuf;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;
using Proto;
using LostWoods.Net.Client;

namespace LostWoods.UI
{
    public sealed class MpDialog : MonoBehaviour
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
            if (_uidInput == null) return;
            var es = EventSystem.current;
            if (es == null || es.currentSelectedGameObject != _uidInput.gameObject) return;
            if (Input.GetKeyDown(KeyCode.Return) || Input.GetKeyDown(KeyCode.KeypadEnter))
                OnOk();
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
            // 清 selection,防止 dialog 关闭后 WASD 触发 StandaloneInputModule 的 UI 导航
            var es = EventSystem.current;
            if (es != null) es.SetSelectedGameObject(null);
        }

        private void OnOk()
        {
            var raw = _uidInput != null ? _uidInput.text.Trim() : string.Empty;
            if (!uint.TryParse(raw, out uint targetUid) || targetUid == 0)                { Fail("请输入合法的 UID"); return; }
            if (_client == null || _client.State != Hk4eClientState.EnteredScene)         { Fail("当前未在场景中"); return; }
            try
            {
                _client.Send(new PlayerApplyEnterMpReq { TargetUid = targetUid });
                Debug.Log($"[MpDialog] PlayerApplyEnterMpReq sent, target_uid={targetUid}");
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
            if (_uidInput != null) _uidInput.ActivateInputField();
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

        // ---------- UI 构建 ----------
        private void BuildUi()
        {
            var font = GrabProjectFont();
            int uiLayer = LayerMask.NameToLayer("UI");

            // 全屏半透明遮罩
            _root = CreateChild(transform, "MpDialog", uiLayer);
            var rootRt = _root.AddComponent<RectTransform>();
            Stretch(rootRt);
            var overlayImg = _root.AddComponent<Image>();
            overlayImg.color = new Color(0f, 0f, 0f, 0.55f);
            overlayImg.raycastTarget = true; // 拦截背后的点击

            // 居中面板
            var panel = CreateChild(_root.transform, "Panel", uiLayer);
            var panelRt = panel.AddComponent<RectTransform>();
            panelRt.sizeDelta = new Vector2(720, 400);
            panelRt.anchorMin = new Vector2(0.5f, 0.5f);
            panelRt.anchorMax = new Vector2(0.5f, 0.5f);
            panelRt.anchoredPosition = Vector2.zero;
            var panelImg = panel.AddComponent<Image>();
            panelImg.color = new Color(0.18f, 0.18f, 0.18f, 1f);

            // 标题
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

            // 提示标签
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

            // UID 输入框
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

            // 提示行(错误信息)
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

        // 项目里的 Canvas 在其他按钮上已经正确渲染中文,我们这里复用同一个 Font 让对话框
        // 也支持中文。如果找不到就退回 Unity 内置字体。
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
