// M 键切换"主世界视角 ↔ 俯视大地图"的开关。
//
// 实现方式: 场景里同时存在两个 Camera GameObject(MainCamera 和 MapCamera),
// 按 M 时把一个 SetActive(true) 另一个 SetActive(false) 互换。同时切换 UI:
// 开图时藏掉摇杆/跳跃/隐身按钮(避免误触),关图时再开回来。
//
// 玩家当前位置由场景里的 "MapTag" 标记表示 — 每帧把 MapTag 移到玩家头顶 50m,
// 让俯视相机能看到一个红点(MapTag prefab 的视觉表现)指示玩家在地图上的位置。
// 50m 是为了让 MapTag 高出植被层 + 角色头顶留余量,俯视镜头从更高处看下来不会被树挡住。
//
// ⚠️ 场景节点契约 — 下面这些 GameObject 名称是硬编码,改场景节点名要同步改这里:
//   - "MainCamera"        场景主相机(挂 CameraFollow)
//   - "MapCamera"         俯视地图相机(挂 MapCameraPan,默认 inactive)
//   - "MapTag"            俯视模式下的玩家位置标记(默认 inactive)
//   - "Variable Joystick" Android 摇杆 UI(开图时藏掉)
//   - "JumpButton"        跳跃按钮(开图时藏掉)
//   - "HideButton"        隐身按钮(开图时藏掉)
//
// 跟 EntityManager 的协作: 订阅 OnLocalAvatarSpawned/Despawning 拿到本地角色引用,
// 角色切换(Promote/Demote/Despawn)时跟着更新 _localPlayer,避免悬挂引用。
using UnityEngine;
using LostWoods.Core;

namespace LostWoods.Game
{
    public class BigWorldMap : MonoBehaviour
    {
        // 当前是否处于"俯视大地图"模式
        private bool showMap = false;
        // 场景里通过 GameObject.Find 拿到的契约节点(见文件头部"场景节点契约")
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
            // 一次性拿到所有契约节点。注意 GameObject.Find 只搜场景里 active 的根节点,
            // 所以这几个节点在场景里必须存在且 active(MapCamera/MapTag 自身可以是 inactive,
            // 但它们的父节点必须是 active 的)。
            mainCamera = GameObject.Find("MainCamera");
            mapCamera = GameObject.Find("MapCamera");
            mapTag = GameObject.Find("MapTag");
            joystick = GameObject.Find("Variable Joystick");
            jumpButton = GameObject.Find("JumpButton");
            hideButton = GameObject.Find("HideButton");
            // 初始进场默认"主世界视角",所以地图相机和地图标记先关掉
            mapCamera.SetActive(false);
            mapTag.SetActive(false);

            _entityManager = FindObjectOfType<EntityManager>();
            if (_entityManager != null)
            {
                _entityManager.OnLocalAvatarSpawned    += OnLocalSpawned;
                _entityManager.OnLocalAvatarDespawning += OnLocalDespawning;
                // 已经存在本地角色的情况(组件挂得比 EntityManager 晚): 直接补一次回调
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
            // 持续把 MapTag 跟着玩家位置走(俯视相机里那个红点)
            if (_localPlayer != null) mapTag.transform.position = GetPlayerPosition();
            // M 键切换 — InputGuard 拦住打字时按 M 的误触(GmDialog/MpDialog 等输入框)
            if (!InputGuard.IsTextInputActive && Input.GetKeyDown(KeyCode.M))
            {
                SwitchMap();
            }
        }
        // 由 M 键(Update)和 UI MapButton(MainUi.MapButton)共同调用。
        // 切换主相机 ↔ 地图相机,同时切换 UI 元素的可见性。
        public void SwitchMap()
        {
            if (!showMap)
            {
                // 打开地图: 关主相机/摇杆/跳跃/隐身按钮,开地图相机和 MapTag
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
                // 关闭地图: 反向操作,回到主世界视角
                showMap = false;
                mainCamera.SetActive(true);
                mapCamera.SetActive(false);
                mapTag.SetActive(false);
                joystick.SetActive(true);
                jumpButton.SetActive(true);
                hideButton.SetActive(true);
            }
        }
        // MapTag 浮在角色头顶 50m 的位置 — 高出植被层 + 给俯视相机留视角余量,
        // 避免 MapTag 跟周围的树/草混在一起被遮挡。
        Vector3 GetPlayerPosition()
        {
            Vector3 playerPosition = _localPlayer.transform.position;
            playerPosition.Set(playerPosition.x, playerPosition.y + 50.0f, playerPosition.z);
            return playerPosition;
        }
    }
}
