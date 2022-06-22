using System.Collections;
using System.Collections.Generic;
using UnityEngine;

public class BigWorldMap : MonoBehaviour
{
    private bool showMap = false;
    private GameObject mainCamera = null;
    private GameObject mapCamera = null;
    private GameObject mapTag = null;
    private GameObject joystick = null;
    private GameObject jumpButton = null;
    private GameObject hideButton = null;
    void Start()
    {
        mainCamera = GameObject.Find("MainCamera");
        mapCamera = GameObject.Find("MapCamera");
        mapTag = GameObject.Find("MapTag");
        joystick = GameObject.Find("Variable Joystick");
        jumpButton = GameObject.Find("JumpButton");
        hideButton = GameObject.Find("HideButton");
        mapCamera.SetActive(false);
        mapTag.SetActive(false);
    }
    void Update()
    {
        mapTag.transform.position = GetPlayerPosition();
        if (Input.GetKeyDown(KeyCode.M))
        {
            SwitchMap();
        }
    }
    public void SwitchMap()
    {
        if (!showMap)
        {
            // 打开地图
            showMap = true;
            mainCamera.SetActive(false);
            mapCamera.SetActive(true);
            mapTag.SetActive(true);
            joystick.SetActive(false);
            jumpButton.SetActive(false);
            hideButton.SetActive(false);
        }
        else
        {
            // 关闭地图
            showMap = false;
            mainCamera.SetActive(true);
            mapCamera.SetActive(false);
            mapTag.SetActive(false);
            joystick.SetActive(true);
            jumpButton.SetActive(true);
            hideButton.SetActive(true);
        }
    }
    Vector3 GetPlayerPosition()
    {
        // 获取角色位置
        Vector3 playerPosition = GameObject.FindGameObjectWithTag("Player").transform.position;
        playerPosition.Set(playerPosition.x, playerPosition.y + 50.0f, playerPosition.z);
        return playerPosition;
    }
}
