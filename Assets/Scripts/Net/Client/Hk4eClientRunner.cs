// 一个轻量 MonoBehaviour,负责驱动进程级的单一 Hk4eClient,让它的 KCP 回调
// 在 Unity 主线程触发。通过 Hk4eClientRunner.Instance 按需创建。
//
// Hk4eClient 由 LoginUi 在 HTTP dispatch 握手(DispatchHttp.Fetch)拿到 ec2b 推导出的
// xor key 之后才真正构造。
//
// 同时驱动首次登录的进场握手时序,模拟真实客户端:
//   PlayerEnterSceneNotify → (UI: SendEnterSceneReady + LoadScene)
//   → SceneManager.sceneLoaded             → SendSceneInitFinish
//   → yield return null (首帧渲染完成)     → SendEnterSceneDone
//   → Hk4eClient 在 Done Rsp 后 1s 调度 PostEnterSceneReq。
// 重连路径下完全跳过这一套 — Hk4eClient 内部链式触发(因为没有真实场景加载发生)。
using System;
using System.Collections;
using UnityEngine;
using UnityEngine.SceneManagement;
using LostWoods.UI;

namespace LostWoods.Net.Client
{
    public sealed class Hk4eClientRunner : MonoBehaviour
    {
        private static Hk4eClientRunner s_instance;
        private Hk4eClient _client;
        private bool _overlayAttached;
        private bool _expectingSceneLoad; // OnLoginSucceeded 时置位,下一次 sceneLoaded 时清掉

        public static Hk4eClientRunner Instance
        {
            get
            {
                if (s_instance == null)
                {
                    var go = new GameObject("[Hk4eClientRunner]");
                    DontDestroyOnLoad(go);
                    s_instance = go.AddComponent<Hk4eClientRunner>();
                }
                return s_instance;
            }
        }

        /// <summary>已存在则返回,不存在则返回 null(不会自动创建)。
        /// OnDestroy / 应用退出阶段必须用这个 — 此时 Instance getter 的"懒创建"会
        /// 在场景卸载途中 spawn 新 GameObject,触发 Unity 的"Some objects were not
        /// cleaned up when closing the scene"错误。</summary>
        public static Hk4eClientRunner Existing => s_instance;

        /// <summary>共享的客户端。<see cref="InitializeClient"/> 完成前为 null。</summary>
        public Hk4eClient Client => _client;

        /// <summary>
        /// 用 <see cref="DispatchHttp.Fetch"/> 拿到的 ec2b 推导出的 xor key 装载 Hk4eClient。
        /// 通常由 LoginUi 在 HTTP dispatch 握手成功后调用,且在任何 UI 订阅 OnMessage 之前。
        /// 仅在终态下幂等 — 如果有活跃客户端时再次调用,只会返回已有实例(打 warning),
        /// 避免把一个会话中途的连接拆掉。
        /// </summary>
        public Hk4eClient InitializeClient(byte[] dispatchKey)
        {
            if (_client != null)
            {
                if (_client.State != Hk4eClientState.Failed && _client.State != Hk4eClientState.Disconnected)
                {
                    Debug.LogWarning($"[Hk4eClientRunner] InitializeClient called while existing client is active (state={_client.State}); reusing");
                    return _client;
                }
                // 终态 — 拆掉旧客户端,这样才能用新 key 重新构建。
                try { _client.OnLoginSucceeded -= OnLoginSucceeded; } catch { /* 尽力清理,失败也无所谓 */ }
                try { _client.Dispose(); } catch { /* 尽力清理,失败也无所谓 */ }
                _client = null;
            }

            _client = new Hk4eClient(dispatchKey);
            _client.OnLoginSucceeded += OnLoginSucceeded;
            if (!_overlayAttached)
            {
                ReconnectOverlay.AttachTo(this);
                _overlayAttached = true;
            }
            return _client;
        }

        private void OnEnable()
        {
            SceneManager.sceneLoaded += OnSceneLoaded;
        }

        private void OnDisable()
        {
            SceneManager.sceneLoaded -= OnSceneLoaded;
        }

        private void OnLoginSucceeded(Proto.PlayerEnterSceneNotify _)
        {
            // 登录 UI 会发 EnterSceneReadyReq,然后 LoadScene(BigWorld)。
            // 这里置位闩锁,让下一次 sceneLoaded 事件触发 SceneInitFinish。
            _expectingSceneLoad = true;
        }

        private void OnSceneLoaded(Scene scene, LoadSceneMode mode)
        {
            if (!_expectingSceneLoad) return;
            if (_client == null || _client.State != Hk4eClientState.EnteredScene) return;
            _expectingSceneLoad = false;
            _client.SendSceneInitFinish();
            StartCoroutine(SendEnterSceneDoneAfterFirstFrame());
        }

        private IEnumerator SendEnterSceneDoneAfterFirstFrame()
        {
            // 让出一帧,跨过 Start()/首次 Update,等 Unity 真正渲染完一帧之后,
            // 再告诉服务端"场景已完全激活,可以下发实体 notify 了"。
            yield return null;
            if (_client != null && _client.State == Hk4eClientState.EnteredScene)
                _client.SendEnterSceneDone();
        }

        private void Update()
        {
            try { _client?.DispatchEvents(); }
            catch (Exception e) { Debug.LogException(e); }
        }

        private void OnDestroy()
        {
            if (_client != null)
            {
                try { _client.OnLoginSucceeded -= OnLoginSucceeded; } catch { /* 尽力清理,失败也无所谓 */ }
                try { _client.Dispose(); } catch { /* 尽力清理,失败也无所谓 */ }
            }
            _client = null;
            if (s_instance == this) s_instance = null;
        }

        private void OnApplicationQuit()
        {
            try { _client?.Dispose(); } catch { /* 尽力清理,失败也无所谓 */ }
            _client = null;
        }
    }
}
