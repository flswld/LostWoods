using System.Collections;
using UnityEngine;
using UnityEngine.SceneManagement;
using Proto;
using LostWoods.Net.Hk4e.Client;

public class MainUiController : MonoBehaviour
{
    private bool _loggingOut;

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
