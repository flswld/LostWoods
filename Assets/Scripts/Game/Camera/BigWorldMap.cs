using LostWoods.Core;
using UnityEngine;

namespace LostWoods.Game
{
    // M 键与 UI 地图按钮共用 SwitchMap；场景直接绑定两台相机、标记和移动控件。
    public class BigWorldMap : MonoBehaviour
    {
        [SerializeField] private CameraFollow mainCamera;
        [SerializeField] private MapCameraPan mapCamera;
        [SerializeField] private Transform mapTag;
        [SerializeField] private RectTransform[] playerControls;

        private bool _showMap;
        private Transform _player;
        private EntityManager _entities;

        private void Start()
        {
            mapCamera.gameObject.SetActive(false);
            mapTag.gameObject.SetActive(false);
        }

        private void OnEnable()
        {
            _entities = FindObjectOfType<EntityManager>();
            if (!_entities) return;
            _entities.OnLocalAvatarSpawned += OnLocalSpawned;
            _entities.OnLocalAvatarDespawning += OnLocalDespawning;
            if (_entities.LocalAvatar) OnLocalSpawned(_entities.LocalAvatar);
        }

        private void OnDisable()
        {
            if (!_entities) return;
            _entities.OnLocalAvatarSpawned -= OnLocalSpawned;
            _entities.OnLocalAvatarDespawning -= OnLocalDespawning;
        }

        private void OnLocalSpawned(GameObject player) => _player = player.transform;
        private void OnLocalDespawning(Vector3 lastPosition, Quaternion lastRotation) => _player = null;

        private void Update()
        {
            if (!InputGuard.IsTextInputActive && Input.GetKeyDown(KeyCode.M)) SwitchMap();
        }

        private void LateUpdate()
        {
            if (!_showMap || !_player) return;
            var mover = _entities.ControlledMover;
            var target = mover ? mover.transform : _player;
            mapTag.position = target.position + Vector3.up * 50f;
        }

        public void SwitchMap()
        {
            _showMap = !_showMap;
            mainCamera.gameObject.SetActive(!_showMap);
            mapCamera.gameObject.SetActive(_showMap);
            mapTag.gameObject.SetActive(_showMap);
            foreach (RectTransform control in playerControls) control.gameObject.SetActive(!_showMap);
        }
    }
}
