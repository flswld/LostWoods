// Thin MonoBehaviour that ticks a single process-wide Hk4eClient so its KCP callbacks
// fire on the Unity main thread. Created on demand via Hk4eClientRunner.Instance.
//
// Also drives the realistic scene-entry handshake timing for initial login:
//   PlayerEnterSceneNotify → (UI: SendEnterSceneReady + LoadScene)
//   → SceneManager.sceneLoaded             → SendSceneInitFinish
//   → yield return null (first frame drawn) → SendEnterSceneDone
//   → Hk4eClient schedules PostEnterSceneReq 1s after the Done Rsp.
// Reconnect skips all this — Hk4eClient chain-fires internally since no scene reload happens.
using System;
using System.Collections;
using System.IO;
using LostWoods.Net.Hk4e.Crypto;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace LostWoods.Net.Hk4e.Client
{
    public sealed class Hk4eClientRunner : MonoBehaviour
    {
        private static Hk4eClientRunner s_instance;
        private Hk4eClient _client;
        private byte[] _dispatchKey;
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

        /// <summary>The shared client. Lazily constructed; requires ec2b.bin to have been loaded.</summary>
        public Hk4eClient Client
        {
            get
            {
                if (_client == null)
                {
                    if (_dispatchKey == null) _dispatchKey = LoadDispatchKey();
                    _client = new Hk4eClient(_dispatchKey);
                    _client.OnLoginSucceeded += OnLoginSucceeded;
                    ReconnectOverlay.AttachTo(this);
                }
                return _client;
            }
        }

        private static byte[] LoadDispatchKey()
        {
            var path = Path.Combine(Application.streamingAssetsPath, "ec2b.bin");
            if (!File.Exists(path))
                throw new FileNotFoundException($"ec2b.bin not found at {path}");
            var blob = File.ReadAllBytes(path);
            var ec2b = Ec2b.Load(blob);
            return ec2b.XorKey;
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
