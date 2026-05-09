// 登录 UI — 驱动 lost-woods-go 的完整登录握手,分三步:
//   1) HTTP dispatch: DispatchHttp.Fetch 打 {regionListUrl}(一级 dispatch),从响应里读出
//      服务端下发的 DispatchUrl,再打它(二级 dispatch)拿回 gate 的 KCP ip/port + ec2b xor key。
//   2) HTTP 账号登录: AccountLoginHttp.Login 打 {loginSdkUrl} 两次 — apiLogin 用 RSA 加密的密码
//      换一个 account token,v2Login 再用 account token 换 combo token。combo token 才是 gate 要的;
//      中间那个 account token 不离开本类。
//   3) Hk4eClient.Connect 用 accountUid(作为 openId)+ comboToken 连到 dispatch 出来的 gate 地址。
using System;
using System.Collections;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.Serialization;
using UnityEngine.UI;
using UnityEngine.SceneManagement;
using LostWoods.Net.Client;
using LostWoods.Game;

namespace LostWoods.UI
{
    public class LoginUi : MonoBehaviour
    {
        [Header("HK4E Dispatch / Login (Inspector defaults)")]
        // 一级 dispatch 端点的完整 URL — 不带 query 参数,客户端这边也不会再追加。
        // 二级 URL 从响应里的 RegionSimpleInfo.DispatchUrl 字段取。
        [FormerlySerializedAs("serverHost")]
        [FormerlySerializedAs("dispatchHttpUrl")]
        [SerializeField] private string regionListUrl = "http://192.168.111.222:8080/query_region_list";
        // lost-woods-go dispatch 二进制的 sdk 路由基址(单二进制部署时跟 regionListUrl 同 host;
        // 拆分部署时不同)。不带尾斜杠 — 客户端会自己追加
        // "/hk4e_global/mdk/shield/api/login" 和 "/hk4e_global/combo/granter/login/v2/login"。
        [SerializeField] private string loginSdkUrl   = "http://192.168.111.222:8080";
        [SerializeField] private string clientVersion = "LostWoodsDev3.2.0";
        [SerializeField] private string keyId         = "5"; // 对应 StreamingAssets/Keys/region_enc_key_{keyId}.txt
        [SerializeField] private int    bigWorldSceneIndex = 1;
    
        [Header("UI")]
        // 账号 + 密码输入框。账号 6-20 位字母数字,密码 8-20 字符 — 服务端会校验。
        [FormerlySerializedAs("uidInput")]
        [FormerlySerializedAs("accountUidInput")]
        [SerializeField] private InputField accountInput;
        [SerializeField] private InputField passwordInput;
        [SerializeField] private Button     loginButton;
        [SerializeField] private Text       statusLabel;
    
        private Hk4eClient _client;
        private string    _comboTokenCache; // AccountLoginHttp 拿到后缓存 → 连 gate 时传过去 → 登录成功后写入 GlobalValue。
    
        private void Update()
        {
            // Tab 在账号框焦点时跳到密码框 / Enter 在两个框任意一个有焦点时直接登录
            // (前提是登录按钮当前可交互 — 避免登录中重复触发)
            var es = EventSystem.current;
            if (es == null) return;
            var sel = es.currentSelectedGameObject;
            bool inAccount  = accountInput  != null && sel == accountInput.gameObject;
            bool inPassword = passwordInput != null && sel == passwordInput.gameObject;

            if (Input.GetKeyDown(KeyCode.Tab) && inAccount && passwordInput != null)
            {
                es.SetSelectedGameObject(passwordInput.gameObject);
                passwordInput.ActivateInputField();
                return;
            }

            if ((Input.GetKeyDown(KeyCode.Return) || Input.GetKeyDown(KeyCode.KeypadEnter))
                && (inAccount || inPassword)
                && loginButton != null && loginButton.interactable)
            {
                LoginButtonClick();
            }
        }

        public void LoginButtonClick()
        {
            if (accountInput == null || passwordInput == null)
            {
                Debug.LogError("[Login] accountInput/passwordInput not bound in Inspector");
                return;
            }
            var account  = (accountInput.text  ?? "").Trim();
            var password = (passwordInput.text ?? ""); // 密码不要 Trim — 服务端按精确 8-20 字符校验长度
            if (string.IsNullOrEmpty(account))
            {
                SetStatus("请输入账号");
                return;
            }
            if (string.IsNullOrEmpty(password))
            {
                SetStatus("请输入密码");
                return;
            }
    
            if (loginButton != null) loginButton.interactable = false;
            StartCoroutine(RunLoginFlow(account, password));
        }
    
        private IEnumerator RunLoginFlow(string account, string password)
        {
            // ---- 第 1 步: dispatch (HTTP) → gate 地址 + ec2b xor key ----
            SetStatus($"查询调度 {regionListUrl} ...");
            DispatchResult dispatch = null;
            yield return DispatchHttp.Fetch(regionListUrl, clientVersion, keyId, r => dispatch = r);
            if (dispatch == null || !dispatch.Ok)
            {
                OnLoginFailed(dispatch?.Error ?? "dispatch returned no result");
                yield break;
            }
    
            // ---- 第 2 步: 账号登录 (HTTP) → combo token ----
            SetStatus($"账号登录 {loginSdkUrl} ...");
            AccountLoginResult accountResult = null;
            yield return AccountLoginHttp.Login(loginSdkUrl, account, password, r => accountResult = r);
            if (accountResult == null || !accountResult.Ok)
            {
                OnLoginFailed(accountResult?.Error ?? "account login returned no result");
                yield break;
            }
            _comboTokenCache = accountResult.ComboToken;
    
            // ---- 第 3 步: 连 gate (KCP) ----
            var runner = Hk4eClientRunner.Instance;
            DetachClient();
            _client = runner.InitializeClient(dispatch.DispatchKey);
            _client.OnStateChanged     += OnStateChanged;
            _client.OnBornDataRequired += OnBornDataRequired;
            _client.OnLoginSucceeded   += OnLoginSucceeded;
            _client.OnLoginFailed      += OnLoginFailed;
    
            SetStatus($"连接中 {dispatch.GateIp}:{dispatch.GatePort} ...");
            try
            {
                // openId = apiLogin 响应里的 account uid(sdk 账户 id 的字符串形式)。
                // token  = v2Login 拿到的 combo token — 这才是 gate 用来跟 sdk 账户校验的字段。
                _client.Connect(dispatch.GateIp, dispatch.GatePort, accountResult.AccountUid, accountResult.ComboToken);
            }
            catch (Exception e)
            {
                Debug.LogException(e);
                OnLoginFailed(e.Message);
            }
        }
    
        private void OnBornDataRequired()
        {
            NicknameDialog.AttachTo(Hk4eClientRunner.Instance);
            SetStatus("首次登录，请输入昵称");
        }
    
        private void OnStateChanged(Hk4eClientState prev, Hk4eClientState next)
        {
            SetStatus($"状态: {next}");
        }
    
        private void OnLoginSucceeded(Proto.PlayerEnterSceneNotify notify)
        {
            GlobalValue.Uid   = _client.Uid;
            GlobalValue.Token = _comboTokenCache; // 用 combo token,不是那个一次性的 account token
            SetStatus($"登录成功 uid={_client.Uid}");
            // 告诉服务端我们开始加载场景了,然后真正发起 Unity 场景加载。
            // 后续由 Runner 驱动 SceneInitFinish(sceneLoaded 回调时)和 EnterSceneDone(首帧之后)。
            _client.SendEnterSceneReady();
            SceneManager.LoadScene(bigWorldSceneIndex);
        }
    
        private void OnLoginFailed(string reason)
        {
            SetStatus($"登录失败: {reason}");
            if (loginButton != null) loginButton.interactable = true;
        }
    
        private void DetachClient()
        {
            if (_client == null) return;
            _client.OnStateChanged     -= OnStateChanged;
            _client.OnBornDataRequired -= OnBornDataRequired;
            _client.OnLoginSucceeded   -= OnLoginSucceeded;
            _client.OnLoginFailed      -= OnLoginFailed;
        }
    
        private void OnDestroy() { DetachClient(); }
    
        private void SetStatus(string s)
        {
            Debug.Log("[Login] " + s);
            if (statusLabel != null) statusLabel.text = s;
        }
    }
}
