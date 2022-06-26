using System.Collections;
using System.Collections.Generic;
using UnityEngine;

using UnityEngine.UI;
using UnityEngine.SceneManagement;

public class LoginUiController : MonoBehaviour
{
    private string uid;
    private string serverAddr;
    private string character;
    void Start()
    {
        character = "LuoTianYiV2";
    }
    void Update()
    {
    }
    public void LoginButtonClick()
    {
        GlobalValue.Uid = uint.Parse(uid);
        GlobalValue.Character = character;
        NetworkController.instance.ConnectToServer(serverAddr);
        SceneManager.LoadScene(1);
    }
    public void UidInputEnd()
    {
        uid = GameObject.Find("UidInput").GetComponent<InputField>().text;
    }
    public void ServerInputEnd()
    {
        serverAddr = GameObject.Find("ServerInput").GetComponent<InputField>().text;
    }
    // 角色选择
    public void LuoTianYiV1ToggleChange()
    {
        character = "LuoTianYiV1";
    }
    public void LuoTianYiV2ToggleChange()
    {
        character = "LuoTianYiV2";
    }
    public void LuoTianYiV3ToggleChange()
    {
        character = "LuoTianYiV3";
    }
    public void LuoTianYiV4ToggleChange()
    {
        character = "LuoTianYiV4";
    }
    public void LuoTianYiV5ToggleChange()
    {
        character = "LuoTianYiV5";
    }
}
