using UnityEngine;

public class HiddenController : MonoBehaviour
{
    private bool isHidden = false;
    private GameObject localPlayer = null;
    private GameObject localPlayerHidden = null;

    void Start()
    {
        localPlayer = GameObject.FindGameObjectWithTag("Player");
        localPlayerHidden = Instantiate(Resources.Load("Prefabs/Local_Player_Hidden")) as GameObject;
        PlayerMoveController playerMoveController = localPlayerHidden.GetComponent<PlayerMoveController>();
        Joystick joystick = GameObject.Find("Variable Joystick").GetComponent<Joystick>();
        playerMoveController.joystick = joystick;
        localPlayerHidden.SetActive(false);
    }

    void Update()
    {
        if (Input.GetKeyDown(KeyCode.H))
        {
            HideInput();
        }
        if (isHidden)
        {
            localPlayer.transform.position = localPlayerHidden.transform.position;
            localPlayer.transform.rotation = localPlayerHidden.transform.rotation;
        }
        else
        {
            localPlayerHidden.transform.position = localPlayer.transform.position;
            localPlayerHidden.transform.rotation = localPlayer.transform.rotation;
        }
    }

    public void HideInput()
    {
        if (!isHidden)
        {
            localPlayer.SetActive(false);
            localPlayerHidden.SetActive(true);
            isHidden = true;
        }
        else
        {
            localPlayer.SetActive(true);
            localPlayerHidden.SetActive(false);
            isHidden = false;
        }
    }
}
