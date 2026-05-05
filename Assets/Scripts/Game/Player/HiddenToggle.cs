using UnityEngine;

namespace LostWoods.Game
{
    public class HiddenToggle : MonoBehaviour
    {
        private bool isHidden = false;
        private GameObject localPlayer = null;
        private GameObject localPlayerHidden = null;
        private EntityManager _entityManager;
    
        void Start()
        {
            _entityManager = GetComponent<EntityManager>();
            if (_entityManager == null) _entityManager = FindObjectOfType<EntityManager>();
            if (_entityManager != null)
            {
                _entityManager.OnLocalAvatarSpawned    += OnLocalSpawned;
                _entityManager.OnLocalAvatarDespawning += OnLocalDespawning;
            }
        }
    
        void OnDestroy()
        {
            if (_entityManager != null)
            {
                _entityManager.OnLocalAvatarSpawned    -= OnLocalSpawned;
                _entityManager.OnLocalAvatarDespawning -= OnLocalDespawning;
            }
            if (localPlayerHidden != null) Destroy(localPlayerHidden);
        }
    
        private void OnLocalSpawned(GameObject player)
        {
            localPlayer = player;
            if (localPlayerHidden == null)
            {
                localPlayerHidden = Instantiate(Resources.Load("Prefabs/Local_Player_Hidden")) as GameObject;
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
                localPlayer.SetActive(false);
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
            if (Input.GetKeyDown(KeyCode.H)) HideInput();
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
}
