using System;
using UnityEngine;
using UnityEngine.Serialization;
using UnityEngine.UI;
using UnityEngine.SceneManagement;
using LostWoods.Net.Hk4e.Client;

public class LoginUiController : MonoBehaviour
{
    [Header("HK4E Server (Inspector defaults)")]
    [SerializeField] private string serverHost    = "192.168.199.233";
    [SerializeField] private ushort serverPort    = 22222;
    [SerializeField] private string accountToken  = "";
    [SerializeField] private string clientVersion = "LostWoodsDev3.2.0";
    [SerializeField] private int    bigWorldSceneIndex = 1;

    [Header("UI")]
    // The field used to accept numeric uid; now carries the hk4e openId (AccountUid).
    [FormerlySerializedAs("uidInput")]
    [SerializeField] private InputField accountUidInput;
    // Optional override "host:port" — if set, wins over the Inspector serverHost/serverPort.
    [SerializeField] private InputField serverInput;
    [SerializeField] private Button     loginButton;
    [SerializeField] private Text       statusLabel;

    private string character = "LuoTianYiV4";
    private Hk4eClient _client;

    public void LoginButtonClick()
    {
        if (accountUidInput == null)
        {
            Debug.LogError("[Login] accountUidInput not bound in Inspector");
            return;
        }
        var openId = (accountUidInput.text ?? "").Trim();
        if (string.IsNullOrEmpty(openId))
        {
            SetStatus("请输入 AccountUid");
            return;
        }

        string host = serverHost;
        ushort port = serverPort;
        if (serverInput != null && !string.IsNullOrWhiteSpace(serverInput.text))
        {
            if (!TryParseHostPort(serverInput.text.Trim(), out var h2, out var p2))
            {
                SetStatus($"服务器地址格式错误: {serverInput.text}");
                return;
            }
            host = h2;
            port = p2;
        }

        GlobalValue.Character = character;

        var runner = Hk4eClientRunner.Instance;
        DetachClient();
        _client = runner.Client;
        _client.OnStateChanged     += OnStateChanged;
        _client.OnBornDataRequired += OnBornDataRequired;
        _client.OnLoginSucceeded   += OnLoginSucceeded;
        _client.OnLoginFailed      += OnLoginFailed;

        if (loginButton != null) loginButton.interactable = false;
        SetStatus($"连接中 {host}:{port} ...");
        try
        {
            _client.Connect(host, port, openId, accountToken);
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
        GlobalValue.Token = accountToken;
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

    private static bool TryParseHostPort(string s, out string host, out ushort port)
    {
        host = null; port = 0;
        int i = s.LastIndexOf(':');
        if (i <= 0 || i >= s.Length - 1) return false;
        host = s.Substring(0, i);
        return ushort.TryParse(s.Substring(i + 1), out port);
    }

    // 角色选择
    public void LuoTianYiV1ToggleChange() => character = "LuoTianYiV1";
    public void LuoTianYiV2ToggleChange() => character = "LuoTianYiV2";
    public void LuoTianYiV3ToggleChange() => character = "LuoTianYiV3";
    public void LuoTianYiV4ToggleChange() => character = "LuoTianYiV4";
    public void LuoTianYiV5ToggleChange() => character = "LuoTianYiV5";
}
