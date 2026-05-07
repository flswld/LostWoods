using System.Collections;
using System.Collections.Generic;
using UnityEngine;

namespace LostWoods.Game
{
    public class BigWorldMap : MonoBehaviour
    {
        private bool showMap = false;
        private GameObject mainCamera = null;
        private GameObject mapCamera = null;
        private GameObject mapTag = null;
        private GameObject joystick = null;
        private GameObject jumpButton = null;
        private GameObject hideButton = null;
        private GameObject _localPlayer;
        private EntityManager _entityManager;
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
    
            _entityManager = FindObjectOfType<EntityManager>();
            if (_entityManager != null)
            {
                _entityManager.OnLocalAvatarSpawned    += OnLocalSpawned;
                _entityManager.OnLocalAvatarDespawning += OnLocalDespawning;
                if (_entityManager.LocalAvatar != null) OnLocalSpawned(_entityManager.LocalAvatar);
            }
        }
        void OnDestroy()
        {
            if (_entityManager != null)
            {
                _entityManager.OnLocalAvatarSpawned    -= OnLocalSpawned;
                _entityManager.OnLocalAvatarDespawning -= OnLocalDespawning;
            }
        }
        private void OnLocalSpawned(GameObject player) { _localPlayer = player; }
        private void OnLocalDespawning(Vector3 lastPos, Quaternion lastRot) { _localPlayer = null; }
        void Update()
        {
            if (_localPlayer != null) mapTag.transform.position = GetPlayerPosition();
            if (!InputGuard.IsTextInputActive && Input.GetKeyDown(KeyCode.M))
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
            Vector3 playerPosition = _localPlayer.transform.position;
            playerPosition.Set(playerPosition.x, playerPosition.y + 50.0f, playerPosition.z);
            return playerPosition;
        }
    }
}
