using System.Collections;
using UnityEngine;
using UnityEngine.SceneManagement;
using UnityEngine.UI;
using Proto;
using LostWoods.Net.Hk4e.Client;
using LostWoods.UI;

public class MainUiController : MonoBehaviour
{
    private bool _loggingOut;
    private MpDialogController _mpDialog;

    private void Start()
    {
        // The MpButton is wired in code (not via Inspector) so the component stays
        // self-contained — no scene hookup needed beyond the GameObject existing.
        _mpDialog = GetComponent<MpDialogController>();
        if (_mpDialog == null) _mpDialog = gameObject.AddComponent<MpDialogController>();

        var mpBtnT = transform.Find("MpButton");
        if (mpBtnT != null)
        {
            var btn = mpBtnT.GetComponent<Button>();
            if (btn != null) btn.onClick.AddListener(MpButton);
        }
    }

    public void LogoutButton()
    {
        Logout();
    }
    public void JumpButton()
    {
        PlayerMoveController playerMoveController = GameObject.FindGameObjectWithTag("Player").GetComponent<PlayerMoveController>();
        playerMoveController.JumpInput();
    }
    public void HideButton()
    {
        HiddenController hiddenController = GameObject.Find("GM").GetComponent<HiddenController>();
        hiddenController.HideInput();
    }
    public void MapButton()
    {
        BigWorldMap bigWorldMap = GameObject.Find("GM").GetComponent<BigWorldMap>();
        bigWorldMap.SwitchMap();
    }
    public void MpButton()
    {
        if (_mpDialog != null) _mpDialog.Show();
    }
    void Logout()
    {
        if (_loggingOut) return;
        _loggingOut = true;
        StartCoroutine(LogoutSequence());
    }

    private IEnumerator LogoutSequence()
    {
        // Notify server so it cleans up immediately instead of waiting for KCP timeout.
        var runner = Hk4eClientRunner.Instance;
        if (runner != null && runner.Client != null && runner.Client.State == Hk4eClientState.EnteredScene)
        {
            runner.Client.Send(new PlayerForceExitReq());
            // Give the background KCP thread a moment to flush the packet.
            yield return new WaitForSeconds(0.1f);
        }
        if (runner != null)
        {
            runner.Client?.Shutdown();   // suppress auto-reconnect before tearing down
            Destroy(runner.gameObject);
        }
        SceneManager.LoadScene(0);
    }

    void Update()
    {
        if (!_loggingOut && Input.GetKey(KeyCode.Escape))
        {
            Logout();
        }
    }
}
