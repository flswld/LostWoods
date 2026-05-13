// 本地玩家的隐身切换器。
//
// 隐身不是 SetActive(false) 真身,而是:
//   - 关闭真身 Renderer / PlayerMover / CharacterController 等可见与控制表现。
//   - 启用 Player_Hidden 小树替身继续承载移动输入。
//   - 通过 EvtEntityRenderersChangedNotify 把"当前是否隐藏 Renderer"广播给其他客户端。
//
// 这样本地仍有一个可移动对象,远端也能通过 EntityAuthorityInfo 在进场时恢复隐身状态。
using System;
using LostWoods.Core;
using UnityEngine;
using LostWoods.Net;
using Proto;

namespace LostWoods.Game
{
    public class HiddenToggle : MonoBehaviour
    {
        // 切到隐身(树)时相机距离的倍率 — 树模型比角色大,镜头需要拉远才能看到全貌。
        // 倒数用作切回真身时的缩回倍率。
        private const float kHiddenCameraZoom = 3f;

        private bool isHidden = false;
        private GameObject localPlayer = null;
        private GameObject localPlayerHidden = null;
        private EntityManager _entityManager;
        private CameraFollow _camera;
    
        void Start()
        {
            _entityManager = GetComponent<EntityManager>();
            if (_entityManager == null) _entityManager = FindObjectOfType<EntityManager>();
            if (_entityManager != null)
            {
                _entityManager.OnLocalAvatarSpawned    += OnLocalSpawned;
                _entityManager.OnLocalAvatarDespawning += OnLocalDespawning;
            }
            // 缓存主相机的 CameraFollow,切换替身时调 Zoom 把镜头推远/拉近
            _camera = FindObjectOfType<CameraFollow>();
            var runner = Hk4eClientRunner.Instance;
            if (runner != null && runner.Client != null)
            {
                runner.Client.OnReEnterScene += OnReEnterScene;
            }
        }

        void OnDestroy()
        {
            if (_entityManager != null)
            {
                _entityManager.OnLocalAvatarSpawned    -= OnLocalSpawned;
                _entityManager.OnLocalAvatarDespawning -= OnLocalDespawning;
            }
            // Existing 而不是 Instance — Instance 的懒创建会在场景卸载途中 spawn
            // 新的 [Hk4eClientRunner] GameObject,触发 Unity 报"Some objects were
            // not cleaned up when closing the scene"。
            var runner = Hk4eClientRunner.Existing;
            if (runner != null && runner.Client != null)
            {
                runner.Client.OnReEnterScene -= OnReEnterScene;
            }
            if (localPlayerHidden != null) Destroy(localPlayerHidden);
        }

        // 跨场景 re-enter(MP 加入他人世界 / 传送 / 副本)时强制取消隐身:
        //   - localPlayerHidden 的 transform 还停在旧世界坐标,新角色 spawn 后会被
        //     OnLocalSpawned 的 isHidden 分支拽到旧坐标 → 角色像没动还是隐身模型;
        //   - 进新世界默认显身更符合直觉,玩家想隐身可以再按 H。
        // 单纯的 avatar swap(切换队伍激活角色)走 OnLocalDespawning,不走这里,所以
        // 不影响那条路径上的隐身保持。
        private void OnReEnterScene(PlayerEnterSceneNotify notify)
        {
            if (!isHidden) return;
            isHidden = false;
            if (localPlayerHidden != null) localPlayerHidden.SetActive(false);
        }
    
        private void OnLocalSpawned(GameObject player)
        {
            localPlayer = player;
            if (localPlayerHidden == null)
            {
                localPlayerHidden = Instantiate(Resources.Load("Prefabs/Player_Hidden")) as GameObject;
                var pmc = localPlayerHidden.GetComponent<PlayerMover>();
                if (pmc != null)
                {
                    var joystickGo = GameObject.Find("Variable Joystick");
                    if (joystickGo != null) pmc.joystick = joystickGo.GetComponent<Joystick>();
                }
            }
            if (isHidden)
            {
                // 把之前隐身替身的位姿延续到新角色上。
                localPlayer.transform.position = localPlayerHidden.transform.position;
                localPlayer.transform.rotation = localPlayerHidden.transform.rotation;
                SetRealAvatarVisible(false);
                localPlayerHidden.SetActive(true);
            }
            else
            {
                localPlayerHidden.transform.position = localPlayer.transform.position;
                localPlayerHidden.transform.rotation = localPlayer.transform.rotation;
                localPlayerHidden.SetActive(false);
            }
        }
    
        private void OnLocalDespawning(Vector3 lastPos, Quaternion lastRot)
        {
            if (localPlayerHidden != null)
            {
                localPlayerHidden.transform.position = lastPos;
                localPlayerHidden.transform.rotation = lastRot;
            }
            localPlayer = null;
        }
    
        void Update()
        {
            if (!InputGuard.IsTextInputActive && Input.GetKeyDown(KeyCode.H)) HideInput();
            if (localPlayer == null || localPlayerHidden == null) return;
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
            if (localPlayer == null || localPlayerHidden == null) return;
            if (!isHidden)
            {
                // 真实角色保持 active(MMD 物理 LateUpdate 继续跑),只关渲染 + 输入 + CC。
                // 这样 cloth particle 在隐身期间一直跟着 transform 同步,显身瞬间不会被
                // 物理引擎从 A 点"扯"到 B 点。
                SetRealAvatarVisible(false);
                // 激活树前清树的跳跃残留 — 树上次被 SetActive(false) 关掉时如果 mover 还在
                // 上升期(isJump=true / jumpTotalTime<JumpTime),恢复 active 后 Update 会继续
                // 跑上升期逻辑 → "弹起来一下"。
                ResetMoverJumpState(localPlayerHidden);
                localPlayerHidden.SetActive(true);
                if (_camera != null) _camera.Zoom(kHiddenCameraZoom);
                isHidden = true;
            }
            else
            {
                // 同上,反过来:激活真身前清真身跳跃残留。
                ResetMoverJumpState(localPlayer);
                SetRealAvatarVisible(true);
                localPlayerHidden.SetActive(false);
                if (_camera != null) _camera.Zoom(1f);
                isHidden = false;
            }
            // 同时通知服务端转发给同场景其他玩家,让他们也 toggle 我的渲染状态
            NotifyRenderersChanged();
        }

        private static void ResetMoverJumpState(GameObject go)
        {
            if (go == null) return;
            var mover = go.GetComponent<PlayerMover>();
            if (mover != null) mover.ResetJumpState();
        }

        // 发 EvtEntityRenderersChangedNotify 让其他玩家同步隐身/显身状态。
        //   - ForwardToAllExceptCur: 服务端只转给同场景其他玩家,不 echo 给自己
        //   - IsServerCache=true:    服务端缓存,新加入玩家也能看到当前状态
        //   - RendererChangedInfo.ChangedRenderers: 用 map 是否非空表达"显式状态"
        //     (空=显身,非空=隐身),不是 toggle — 即使丢包/重发也不会让两端状态翻转
        private void NotifyRenderersChanged()
        {
            if (_entityManager == null || _entityManager.ActiveAvatarEntityId == 0) return;
            var runner = Hk4eClientRunner.Instance;
            if (runner == null || runner.Client == null) return;

            var info = new EntityRendererChangedInfo();
            if (isHidden) info.ChangedRenderers.Add("avatar", 0);   // 任意 entry 即可,key 不被读

            var notify = new EvtEntityRenderersChangedNotify
            {
                EntityId            = _entityManager.ActiveAvatarEntityId,
                ForwardType         = ForwardType.ForwardToAllExceptCur,
                IsServerCache       = true,
                RendererChangedInfo = info,
            };
            try { runner.Client.Send(notify); }
            catch (Exception e) { Debug.LogException(e); }
        }

        // 控制真实角色的"可见 + 可控"状态。不用 GameObject.SetActive,因为那会停掉
        // MMD 物理的 LateUpdate,让 cloth particle 状态被冻结,显身时与已经移动到新位置
        // 的 transform 不一致 → 衣服被瞬间拉过来。
        private void SetRealAvatarVisible(bool visible)
        {
            if (localPlayer == null) return;
            // 关所有 SkinnedMeshRenderer / MeshRenderer(MMD 模型一般有多个: 身体/衣服/头发等)
            foreach (var smr in localPlayer.GetComponentsInChildren<SkinnedMeshRenderer>(true))
                smr.enabled = visible;
            foreach (var mr in localPlayer.GetComponentsInChildren<MeshRenderer>(true))
                mr.enabled = visible;
            var normalLight = localPlayer.GetComponent<NormalAvatarPointLight>();
            if (normalLight != null) normalLight.SetAvatarVisible(visible);
            // 关键盘/摇杆响应,避免隐身期间真实角色还在动。跳跃状态的 reset 在 HideInput
            // 里集中处理 — 哪边被激活就 reset 哪边,SetRealAvatarVisible 这里只管显隐。
            var mover = localPlayer.GetComponent<PlayerMover>();
            if (mover != null) mover.enabled = visible;
            // 关 CharacterController,避免和隐身替身的 CC 互相挤
            var cc = localPlayer.GetComponent<CharacterController>();
            if (cc != null) cc.enabled = visible;
        }
    }
}
