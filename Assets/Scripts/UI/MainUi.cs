// BigWorld 主界面的 UI 入口脚本。
//
// 职责范围:
//   - 给场景中手工放置的按钮/Text 节点接线(退出、地图、角色、多人、跳跃、隐身、Ping/FPS/Time)。
//   - 在 Ui_BigWorld_Canvas 上自动挂载 BigWorld-only 的辅助 UI 组件(MpDialog/GmDialog/CursorLocker 等)。
//   - 驱动 Ping/FPS/UID/Time 这些轻量 HUD,并把时间点击/快捷键转发给 DayNightCycle + 服务端协议。
//
// 非职责:
//   - 实体生成/销毁交给 EntityManager。
//   - 本地移动交给 PlayerMover。
//   - 角色队伍切换协议细节交给 AvatarSwitcher。
using System;
using LostWoods.Core;
using System.Collections;
using Google.Protobuf;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.SceneManagement;
using UnityEngine.UI;
using Proto;
using LostWoods.Net;
using LostWoods.Game;

namespace LostWoods.UI
{
    public class MainUi : MonoBehaviour
    {
        // ---- Ping HUD ----
        // 每 5s 发一次 PingReq → 收到 PingRsp 时把 RTT(毫秒)写到 Ui_BigWorld_Canvas/PingText。
        // 如果连发 5 次以上还没收到对应的 Rsp,显示 "Ping: 999" 作为离线信号。
        private const float PingIntervalSec = 5.0f;
    
        // GM 对话框触发: 屏幕左上角 5 连击的窗口大小,以及"左上角"判定的边长(占屏比)
        private const float GmTapWindowSec = 3.0f;
        private const float GmCornerRatio  = 0.05f;
        private const int   GmTapTarget    = 5;
        private const string GameManagerObjectName = "GameManager";

        private bool _loggingOut;
        private MpDialog _mpDialog;
        private GmDialog _gmDialog;
        private AvatarSwitcher _avatarSwitcher;
        private int   _gmTapCount;
        private float _gmTapWindowEnd;
    
        private Hk4eClient _client;
        private Text       _pingText;
        private Text       _uidText;  // 右下角 UID 标签;MP 加入别人世界时显示 "UID: 自己 @ 房主"
        private float      _pingTimer;
        private DateTime   _pingSendTime;
        private uint       _pingSeqSend = 1;
        private uint       _pingSeqSendLast;
        private uint       _pingSeqRecv;

        // FPS HUD: 累计 FpsUpdateInterval 秒内的帧数算平均
        private const float FpsUpdateInterval = 0.5f;
        private Text  _fpsText;
        private int   _fpsFrameCount;
        private float _fpsTimer;
        private Text _timeText;
        private DayNightCycle _dayNightCycle;
        private int _lastDisplayedGameMinute = -1;
    
        private void Start()
        {
            // MpButton 通过代码而不是 Inspector 接线,这样组件本身是自洽的 —
            // 场景里只要 GameObject 存在就够了,不需要额外手工挂引用。
            _mpDialog = GetComponent<MpDialog>();
            if (_mpDialog == null) _mpDialog = gameObject.AddComponent<MpDialog>();
    
            var mpBtnT = transform.Find("MpButton");
            if (mpBtnT != null)
            {
                var btn = mpBtnT.GetComponent<Button>();
                if (btn != null) btn.onClick.AddListener(MpButton);
            }

            _avatarSwitcher = GetComponent<AvatarSwitcher>();
            if (_avatarSwitcher == null) _avatarSwitcher = gameObject.AddComponent<AvatarSwitcher>();
            var avatarBtnT = transform.Find("AvatarButton");
            if (avatarBtnT != null)
            {
                var btn = avatarBtnT.GetComponent<Button>();
                if (btn != null) btn.onClick.AddListener(AvatarButton);
            }
    
            // Ping HUD 接线 — PingText 是 Ui_BigWorld_Canvas(本组件所在 GameObject)下的兄弟节点。
            var pingT = transform.Find("PingText");
            if (pingT != null) _pingText = pingT.GetComponent<Text>();
    
            _client = Hk4eClientRunner.Instance != null ? Hk4eClientRunner.Instance.Client : null;
            if (_client != null) _client.OnMessage += OnHk4eMessage;
            _pingTimer = PingIntervalSec; // 进入第一次 Update 时立即发一发

            // 鼠标 + 视角锁定(按住左 Alt 释放)。挂在 MainUi 同一 GameObject 上,跟 BigWorld 生命周期绑定,
            // 切回 Login 场景时会随 MainUi 一起销毁,在 OnDisable 里恢复光标可见。
            if (GetComponent<CursorLocker>() == null) gameObject.AddComponent<CursorLocker>();

            // GM 命令对话框 — PC 按 ` 键触发, Android 屏幕左上角 5 连击触发(详见 Update)
            _gmDialog = GetComponent<GmDialog>();
            if (_gmDialog == null) _gmDialog = gameObject.AddComponent<GmDialog>();

            // 移动端把 QualitySettings 覆盖不到的渲染距离(Camera Far / Terrain / Fog)调小
            if (GetComponent<PerformanceTuner>() == null) gameObject.AddComponent<PerformanceTuner>();

            // FPS HUD — FpsText 是场景里手工放的 Text 节点(跟 PingText 同级)
            var fpsT = transform.Find("FpsText");
            if (fpsT != null) _fpsText = fpsT.GetComponent<Text>();

            // 游戏内时间 HUD — Notify 可能早于 MainUi 订阅,所以先消费 Hk4eClient 缓存的一份服务端时间。
            var timeT = transform.Find("TimeText");
            if (timeT != null)
            {
                _timeText = timeT.GetComponent<Text>();
                BindTimeTextClick(timeT);
            }
            var gameManager = GameObject.Find(GameManagerObjectName);
            if (gameManager != null) _dayNightCycle = gameManager.GetComponent<DayNightCycle>();
            if (_dayNightCycle != null && _client != null && _client.HasGameTime)
                ApplyServerGameTime(_client.GameTime);
            UpdateGameTimeText();

            // 右下角 UID 标签 + 一次性设置"多人世界直接加入"。MainUi.Start 跑到这里时
            // _client.State 已经是 EnteredScene(BigWorld 是登录成功后才加载的场景),
            // 直接发包不需要订阅状态切换事件。
            CreateUidLabel();
            SendDirectJoinSetting();
        }

        // 在 Canvas 右下角放一个"UID: xxx"文本(代码构建,不依赖场景手工配置)。
        // 字体复用 PingText 的,避免新引入字体资源导致中文字形缺失。
        private void CreateUidLabel()
        {
            if (_client == null) return;
            var go = new GameObject("UidText");
            go.transform.SetParent(transform, worldPositionStays: false);
            var rt = go.AddComponent<RectTransform>();
            rt.anchorMin = new Vector2(1f, 0f);
            rt.anchorMax = new Vector2(1f, 0f);
            rt.pivot     = new Vector2(1f, 0f);
            rt.anchoredPosition = new Vector2(-20f, 20f);    // 离右下各 20px
            rt.sizeDelta = new Vector2(360f, 40f);
            var text = go.AddComponent<Text>();
            text.font = _pingText != null && _pingText.font != null
                ? _pingText.font
                : Resources.GetBuiltinResource<Font>("LegacyRuntime.ttf");
            text.fontSize = 24;
            text.alignment = TextAnchor.MiddleRight;
            text.color = Color.white;
            text.raycastTarget = false;     // 不阻挡 Canvas 上其他 UI 的点击
            _uidText = text;
            RefreshUidLabel();
        }

        // 多人世界(WorldDataNotify.WorldPropMap[2] = IS_IN_MP_MODE = 1)时在 UID 后追加 "@ NP",
        // 包括房主自己 (1P)。N 来自 EnterScenePeerNotify.peer_id(1=房主,2/3/4=客人按加入顺序)。
        // 单人世界 / 握手未完成(PeerId==0)时只显示 UID。
        // 这两个信号(IsMultiplayer / PeerId)由 Hk4eClient 监听对应 notify 自动维护。
        private void RefreshUidLabel()
        {
            if (_uidText == null || _client == null) return;
            _uidText.text = _client.IsMultiplayer && _client.PeerId > 0
                ? $"UID: {_client.Uid}  @ {_client.PeerId}P"
                : $"UID: {_client.Uid}";
        }

        // 把多人世界权限设为"直接加入",免去申请/对方确认弹窗流程(开发期简化)。
        // PROP_PLAYER_MP_SETTING_TYPE = 10017: 0=禁止加入, 1=直接加入, 2=需要申请。
        // 这个 PlayerProp enum 没在 .proto 里暴露,只能写魔法数字。
        // PropValue 同时填 Val(field 4) 和 Ival(oneof field 2): lost-woods-go 服务端按
        // oneof 判断"用户是否设置了值",Val 是独立字段不影响 oneof case,只填 Val 不生效。
        private void SendDirectJoinSetting()
        {
            if (_client == null) return;
            try
            {
                var req = new SetPlayerPropReq();
                req.PropList.Add(new PropValue { Type = 10017, Val = 1, Ival = 1 });
                _client.Send(req);
            }
            catch (Exception e) { Debug.LogException(e); }
        }
    
        private void OnDestroy()
        {
            if (_client != null) _client.OnMessage -= OnHk4eMessage;
        }
    
        public void LogoutButton()
        {
            ClearUiSelection();
            Logout();
        }
        public void JumpButton()
        {
            ClearUiSelection();
            // FindGameObjectWithTag 只返回第一个匹配 — 隐身时真实角色仍带 Player tag 但
            // PlayerMover.enabled=false (HiddenToggle.SetRealAvatarVisible(false) 关的),
            // 它的 Update 不跑,JumpInput 设的标志永远没被读到 → Jump 按钮无效。
            // 遍历所有 PlayerMover,只对当前 active+enabled 的(玩家正在控制的那个)触发。
            foreach (var mover in GameObject.FindObjectsOfType<PlayerMover>())
            {
                if (mover.isActiveAndEnabled) mover.JumpInput();
            }
        }
        public void HideButton()
        {
            ClearUiSelection();
            var toggle = GameObject.Find(GameManagerObjectName).GetComponent<HiddenToggle>();
            toggle.HideInput();
        }
        public void MapButton()
        {
            ClearUiSelection();
            var map = GameObject.Find(GameManagerObjectName).GetComponent<BigWorldMap>();
            map.SwitchMap();
        }
        public void MpButton()
        {
            ClearUiSelection();    // MpDialog.Show 内部会再 ActivateInputField,顺序无碍
            if (_mpDialog != null) _mpDialog.Show();
        }
        public void AvatarButton()
        {
            ClearUiSelection();
            if (_avatarSwitcher != null) _avatarSwitcher.SwitchNextAvatar();
        }

        public void TimeButton()
        {
            ClearUiSelection();
            if (_dayNightCycle == null) return;

            uint nextGameTime = _dayNightCycle.CalculateNextHourGameTime();
            if (_client == null || _client.State != Hk4eClientState.EnteredScene)
            {
                Debug.LogWarning("[MainUi] ChangeGameTimeReq skipped: client is not in scene");
                _dayNightCycle.SkipToNextHour();
                _lastDisplayedGameMinute = -1;
                UpdateGameTimeText();
                return;
            }

            // 真正改时间以随后到达的 PlayerGameTimeNotify 为准；Rsp 只用来检查 retcode。
            _client.Send(new ChangeGameTimeReq
            {
                GameTime = nextGameTime,
                IsForceSet = true,
                ExtraDays = _dayNightCycle.CalculateExtraDaysForTarget(nextGameTime),
            });
        }

        private void BindTimeTextClick(Transform timeT)
        {
            if (_timeText != null) _timeText.raycastTarget = true;

            // TimeText 不是 Button prefab,这里用 EventTrigger 给 HUD 文本补一个轻量点击入口。
            var trigger = timeT.GetComponent<EventTrigger>();
            if (trigger == null) trigger = timeT.gameObject.AddComponent<EventTrigger>();

            var entry = new EventTrigger.Entry { eventID = UnityEngine.EventSystems.EventTriggerType.PointerClick };
            entry.callback.AddListener(_ => TimeButton());
            trigger.triggers.Add(entry);
        }

        // 按钮 onClick 触发后清掉 EventSystem 的 selection —— 否则按 Space/Enter 跳跃时,
        // StandaloneInputModule 会把 Submit 事件二次发给上次点的按钮,导致 onClick 重复执行
        // (表现为按 Space 后地图/隐身被反复切换)。
        // 注意只在按钮回调里清,不能放 Update 里每帧清,会破坏 MpDialog 的 InputField 输入焦点。
        private static void ClearUiSelection()
        {
            var es = EventSystem.current;
            if (es != null) es.SetSelectedGameObject(null);
        }

        private void ToggleGmDialog()
        {
            if (_gmDialog == null) return;
            if (_gmDialog.IsVisible) _gmDialog.Hide();
            else                     _gmDialog.Show();
        }

        // 屏幕左上角连击触发 GM 对话框(主要给 Android 用,PC 上鼠标点也能触发)。
        // 在 GmTapWindowSec 秒内累计 GmTapTarget 次点击算成功;超出窗口或点别处直接重置。
        private void UpdateGmCornerTaps()
        {
            if (_gmDialog == null) return;
            if (!Input.GetMouseButtonDown(0)) return;

            Vector2 pos = Input.mousePosition;
            bool inCorner = pos.x < Screen.width * GmCornerRatio
                         && pos.y > Screen.height * (1f - GmCornerRatio);
            if (!inCorner)
            {
                _gmTapCount = 0;
                return;
            }

            // 第一次点 / 上次窗口已过期: 重新开始计数
            if (_gmTapCount == 0 || Time.unscaledTime > _gmTapWindowEnd)
            {
                _gmTapCount     = 1;
                _gmTapWindowEnd = Time.unscaledTime + GmTapWindowSec;
                return;
            }
            _gmTapCount++;
            if (_gmTapCount >= GmTapTarget)
            {
                _gmTapCount = 0;
                ToggleGmDialog();
            }
        }
        void Logout()
        {
            if (_loggingOut) return;
            _loggingOut = true;
            StartCoroutine(LogoutSequence(sendForceExit: true));
        }

        // 服务端要求登出(ClientReconnectNotify / PlayerLogoutNotify)时调,跳过 PlayerForceExitReq —
        // 服务端已经决定踢人/重连,再主动发包没意义。
        private void ForceLogout(string reason)
        {
            if (_loggingOut) return;
            _loggingOut = true;
            Debug.LogWarning($"[MainUi] forced logout: {reason}");
            StartCoroutine(LogoutSequence(sendForceExit: false));
        }

        private IEnumerator LogoutSequence(bool sendForceExit)
        {
            var runner = Hk4eClientRunner.Instance;
            if (runner != null && runner.Client != null)
            {
                // 在 Send 之前先标记登出 — 服务端响应 PlayerForceExitReq 时会主动断 KCP,
                // 这个 disconnect 回到主线程时必须看到 _logoutInitiated=true,否则会被误判
                // 为"意外掉线"触发 ScheduleReconnect,留下一堆遗弃状态。
                runner.Client.MarkLogoutInitiated();
                if (sendForceExit && runner.Client.State == Hk4eClientState.EnteredScene)
                {
                    runner.Client.Send(new PlayerForceExitReq());
                    // 给后台 KCP 线程一点时间把包冲出去。
                    yield return new WaitForSeconds(0.1f);
                }
            }
            if (runner != null)
            {
                runner.Client?.Shutdown();   // 真正断 KCP + 释放
                Destroy(runner.gameObject);
            }
            SceneManager.LoadScene(0);
        }
    
        void Update()
        {
            // 玩家在 GmDialog/MpDialog 等输入框打字时,所有功能快捷键都不响应
            bool textInput = InputGuard.IsTextInputActive;

            // F2 toggle 多人对话框,跟 M/H 的 toggle 风格一致
            if (!textInput && Input.GetKeyDown(KeyCode.F2) && _mpDialog != null)
            {
                if (_mpDialog.IsVisible) _mpDialog.Hide();
                else                      _mpDialog.Show();
            }

            // 用 C 快捷切换角色;按钮点击和键盘入口统一走 AvatarButton()。
            if (!textInput && Input.GetKeyDown(KeyCode.C))
            {
                AvatarButton();
            }

            // T 键和点击 Time HUD 共用同一入口,向服务端请求跳到下一小时整点。
            if (!textInput && Input.GetKeyDown(KeyCode.T))
            {
                TimeButton();
            }

            // GM 对话框: PC 按 ` 键 / Android 左上角 5 连击。InputField 焦点期间不触发,
            // 让 ` 字符正常进入输入框。
            if (!textInput && Input.GetKeyDown(KeyCode.BackQuote) && _gmDialog != null)
            {
                ToggleGmDialog();
            }
            UpdateGmCornerTaps();
    
            // 用 Update 驱动 ping 节奏,不用 coroutine — 频率一致,且没有 GC 分配。
            if (_client != null)
            {
                _pingTimer += Time.deltaTime;
                if (_pingTimer >= PingIntervalSec)
                {
                    _pingTimer = 0f;
                    SendPing();
                }
            }

            UpdateFps();
            UpdateGameTimeText();
        }

        private void UpdateFps()
        {
            if (_fpsText == null) return;
            _fpsFrameCount++;
            _fpsTimer += Time.unscaledDeltaTime;       // unscaled 不受 Time.timeScale 影响
            if (_fpsTimer >= FpsUpdateInterval)
            {
                int fps = Mathf.RoundToInt(_fpsFrameCount / _fpsTimer);
                _fpsText.text = "FPS: " + fps;
                _fpsFrameCount = 0;
                _fpsTimer = 0f;
            }
        }

        private void UpdateGameTimeText()
        {
            if (_timeText == null || _dayNightCycle == null) return;

            int totalMinutes = Mathf.FloorToInt(_dayNightCycle.TimeOfDayHours * 60f) % (24 * 60);
            if (totalMinutes == _lastDisplayedGameMinute) return;

            _lastDisplayedGameMinute = totalMinutes;
            int hour = totalMinutes / 60;
            int minute = totalMinutes % 60;
            _timeText.text = $"Time: {hour:00}:{minute:00}";
        }

    
        private void SendPing()
        {
            // ClientTime: Unix 秒(uint32 会在 2106 年溢出,对 hk4e 来说够用)。
            var req = new PingReq
            {
                Seq        = _pingSeqSend,
                ClientTime = (uint)DateTimeOffset.UtcNow.ToUnixTimeSeconds(),
            };
            _client.Send(req);
            _pingSendTime    = DateTime.Now;
            _pingSeqSendLast = _pingSeqSend;
            _pingSeqSend++;
    
            // 已经超过 5 个未回应的 ping → 显示离线标记。
            if (_pingSeqSend > _pingSeqRecv + 5 && _pingText != null)
            {
                _pingText.text = "Ping: 999";
            }
        }
    
        private void OnHk4eMessage(ushort cmdId, IMessage message)
        {
            switch (message)
            {
                case PingRsp rsp:                 HandlePingRsp(rsp); break;
                case ClientReconnectNotify rec:   ForceLogout($"server requested reconnect (reason={rec.Reason})"); break;
                case PlayerLogoutNotify logout:   ForceLogout($"server-side logout (retcode={logout.Retcode})"); break;
                case PlayerGameTimeNotify gameTime: HandlePlayerGameTime(gameTime); break;
                case ChangeGameTimeRsp timeRsp:    HandleChangeGameTimeRsp(timeRsp); break;
                // 任一信号变化都重刷 UID 标签:
                //   EnterScenePeerNotify → Hk4eClient.PeerId 更新(我在世界里几号位)
                //   WorldDataNotify      → Hk4eClient.IsMultiplayer 更新(是否多人世界)
                // 两条 notify 各自 timing 不同,都触发刷新,最终状态会收敛到正确显示。
                case EnterScenePeerNotify _:      RefreshUidLabel(); break;
                case WorldDataNotify _:           RefreshUidLabel(); break;
            }
        }
    
        private void HandlePingRsp(PingRsp rsp)
        {
            if (rsp.Seq != _pingSeqSendLast) return;
            long rttMs = (long)(DateTime.Now - _pingSendTime).TotalMilliseconds;
            if (_pingText != null) _pingText.text = "Ping: " + rttMs;
            _pingSeqRecv = rsp.Seq;
        }

        private void HandlePlayerGameTime(PlayerGameTimeNotify notify)
        {
            ApplyServerGameTime(notify.GameTime);
            UpdateGameTimeText();
        }

        private void ApplyServerGameTime(uint gameTime)
        {
            if (_dayNightCycle == null) return;

            _dayNightCycle.SyncFromServerGameTime(gameTime);
            _lastDisplayedGameMinute = -1;
        }

        private static void HandleChangeGameTimeRsp(ChangeGameTimeRsp rsp)
        {
            if (rsp.Retcode != 0)
                Debug.LogWarning($"[MainUi] ChangeGameTimeRsp retcode={rsp.Retcode}");
        }
    }
}
