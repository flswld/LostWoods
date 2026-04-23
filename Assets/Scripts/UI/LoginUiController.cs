// Login UI — drives the hk4e-go full login handshake in three steps:
//   1) HTTP dispatch: DispatchHttp.Fetch hits {regionListUrl} (first-level dispatch), reads the
//      server-advertised DispatchUrl out of the response, then hits that (second-level dispatch)
//      to pull back the gate KCP ip/port + the ec2b xor key.
//   2) HTTP account login: AccountLoginHttp.Login hits {loginSdkUrl} twice — apiLogin exchanges
//      an RSA-encrypted password for an account token, v2Login exchanges the account token for a
//      combo token. The combo token is what gate expects; the intermediate account token never
//      leaves this class.
//   3) Hk4eClient.Connect to the dispatched gate address using accountUid (as openId) + comboToken.
//
// Previous builds read Assets/StreamingAssets/ec2b.bin off disk and used a hard-coded gate
// ip/port + inspector-filled accountToken. All three are gone:
//   * File I/O against StreamingAssets doesn't work on Android (the APK packs them inside a jar URI)
//   * Account auth now flows through /hk4e_global/mdk/shield/api/login + /v2/login
using System;
using System.Collections;
using UnityEngine;
using UnityEngine.Serialization;
using UnityEngine.UI;
using UnityEngine.SceneManagement;
using LostWoods.Net.Hk4e.Client;

public class LoginUiController : MonoBehaviour
{
    [Header("HK4E Dispatch / Login (Inspector defaults)")]
    // Full URL of the first-level dispatch endpoint — no query params, the client appends none.
    // The second-level URL comes from the RegionSimpleInfo.DispatchUrl carried in the response.
    [FormerlySerializedAs("serverHost")]
    [FormerlySerializedAs("dispatchHttpUrl")]
    [SerializeField] private string regionListUrl = "http://192.168.111.233:8080/query_region_list";
    // Base URL of the hk4e-go dispatch binary's sdk routes (same host as regionListUrl in a
    // single-binary deploy, distinct in a split deploy). No trailing slash — the client appends
    // "/hk4e_global/mdk/shield/api/login" and "/hk4e_global/combo/granter/login/v2/login".
    [SerializeField] private string loginSdkUrl   = "http://192.168.111.233:8080";
    [SerializeField] private string clientVersion = "LostWoodsDev3.2.0";
    [SerializeField] private string keyId         = "5"; // matches Resources/Hk4e/Keys/region_enc_key_{keyId}.txt
    [SerializeField] private int    bigWorldSceneIndex = 1;

    [Header("UI")]
    // Account + password inputs. Account is 6-20 alnum, password is 8-20 chars — server enforces these.
    [FormerlySerializedAs("uidInput")]
    [FormerlySerializedAs("accountUidInput")]
    [SerializeField] private InputField accountInput;
    [SerializeField] private InputField passwordInput;
    [SerializeField] private Button     loginButton;
    [SerializeField] private Text       statusLabel;

    private Hk4eClient _client;
    private string    _comboTokenCache; // latched from AccountLoginHttp → handed to gate on connect → stored in GlobalValue on success.

    public void LoginButtonClick()
    {
        if (accountInput == null || passwordInput == null)
        {
            Debug.LogError("[Login] accountInput/passwordInput not bound in Inspector");
            return;
        }
        var account  = (accountInput.text  ?? "").Trim();
        var password = (passwordInput.text ?? ""); // DON'T Trim password — server enforces length 8-20 exact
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
        // ---- Step 1: dispatch (HTTP) → gate addr + ec2b xor key ----
        SetStatus($"查询调度 {regionListUrl} ...");
        DispatchResult dispatch = null;
        yield return DispatchHttp.Fetch(regionListUrl, clientVersion, keyId, r => dispatch = r);
        if (dispatch == null || !dispatch.Ok)
        {
            OnLoginFailed(dispatch?.Error ?? "dispatch returned no result");
            yield break;
        }

        // ---- Step 2: account login (HTTP) → combo token ----
        SetStatus($"账号登录 {loginSdkUrl} ...");
        AccountLoginResult accountResult = null;
        yield return AccountLoginHttp.Login(loginSdkUrl, account, password, r => accountResult = r);
        if (accountResult == null || !accountResult.Ok)
        {
            OnLoginFailed(accountResult?.Error ?? "account login returned no result");
            yield break;
        }
        _comboTokenCache = accountResult.ComboToken;

        // ---- Step 3: gate connect (KCP) ----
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
            // openId = account uid from apiLogin response (stringified sdk account id).
            // token  = combo token from v2Login — THIS is what gate validates against the sdk account.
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
        GlobalValue.Token = _comboTokenCache; // combo token, not the throwaway account token
        SetStatus($"登录成功 uid={_client.Uid}");
        // Tell the server we're starting to load the scene, then kick off the actual Unity load.
        // Runner drives SceneInitFinish (on sceneLoaded) and EnterSceneDone (after first frame).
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
