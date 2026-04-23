// Thin MonoBehaviour that ticks a single process-wide Hk4eClient so its KCP callbacks
// fire on the Unity main thread. Created on demand via Hk4eClientRunner.Instance.
//
// The client is constructed lazily by LoginUiController once the HTTP dispatch handshake
// (DispatchHttp.Fetch) has returned an ec2b-derived xor key. The runner no longer touches
// the filesystem — the previous StreamingAssets/ec2b.bin fallback path was Android-hostile
// (jar://... URIs don't work with File.ReadAllBytes) and has been removed entirely.
//
// Also drives the realistic scene-entry handshake timing for initial login:
//   PlayerEnterSceneNotify → (UI: SendEnterSceneReady + LoadScene)
//   → SceneManager.sceneLoaded             → SendSceneInitFinish
//   → yield return null (first frame drawn) → SendEnterSceneDone
//   → Hk4eClient schedules PostEnterSceneReq 1s after the Done Rsp.
// Reconnect skips all this — Hk4eClient chain-fires internally since no scene reload happens.
using System;
using System.Collections;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace LostWoods.Net.Hk4e.Client
{
    public sealed class Hk4eClientRunner : MonoBehaviour
    {
        private static Hk4eClientRunner s_instance;
        private Hk4eClient _client;
        private bool _overlayAttached;
        private bool _expectingSceneLoad; // armed by OnLoginSucceeded, consumed by next sceneLoaded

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

        /// <summary>The shared client. Null until <see cref="InitializeClient"/> completes.</summary>
        public Hk4eClient Client => _client;

        /// <summary>
        /// Install the Hk4eClient with an ec2b-derived xor key fetched via
        /// <see cref="DispatchHttp.Fetch"/>. Typically called by LoginUiController after the
        /// HTTP dispatch handshake succeeds, and before any UI subscribes to OnMessage/etc.
        /// Idempotent only in the terminal-state case — re-calling while a live client exists
        /// just returns the existing instance (logged at warning) so we don't tear down a
        /// mid-session connection.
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
                // Terminal state — tear the old client down so we can rebuild with a fresh key.
                try { _client.OnLoginSucceeded -= OnLoginSucceeded; } catch { /* best-effort */ }
                try { _client.Dispose(); } catch { /* best-effort */ }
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
            // Login UI will send EnterSceneReadyReq then LoadScene(BigWorld).
            // Arm the latch so the next sceneLoaded event triggers SceneInitFinish.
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
            // Yield past Start()/first Update so Unity has a chance to render one frame
            // before we tell the server "scene fully active, ready for entity notifies".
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
                try { _client.OnLoginSucceeded -= OnLoginSucceeded; } catch { /* best-effort */ }
                try { _client.Dispose(); } catch { /* best-effort */ }
            }
            _client = null;
            if (s_instance == this) s_instance = null;
        }

        private void OnApplicationQuit()
        {
            try { _client?.Dispose(); } catch { /* best-effort */ }
            _client = null;
        }
    }
}
