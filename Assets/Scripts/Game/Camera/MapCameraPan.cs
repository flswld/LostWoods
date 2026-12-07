using UnityEngine;

namespace LostWoods.Game
{
    // 大地图始终俯视；拖动平移，滚轮和双指捏合改变高度。
    public class MapCameraPan : MonoBehaviour
    {
        public float ScrollSpeed = 100f;
        [Min(0f)] public float ScrollSmoothTime = 0.1f;
        public float MoveSpeed = 10f;

        private readonly TouchInputHelper _input = new TouchInputHelper();
        private float _targetHeight;
        private float _heightVelocity;

        private void Start()
        {
            Vector3 start = new Vector3(500f, 500f, 500f);
            transform.SetPositionAndRotation(start, Quaternion.Euler(90f, 0f, 90f));
            _targetHeight = start.y;
        }

        private void OnDisable() => _input.Reset();

        private void Update()
        {
            _input.Read(out Vector2 drag, out float scroll);
            UpdateView(drag, scroll, Time.deltaTime);
        }

        private void UpdateView(Vector2 drag, float scroll, float dt)
        {
            Vector3 position = transform.position;
            _targetHeight -= scroll * ScrollSpeed;
            if (ScrollSmoothTime <= 0f)
            {
                position.y = _targetHeight;
                _heightVelocity = 0f;
            }
            else if (dt > 0f)
            {
                position.y = Mathf.SmoothDamp(position.y, _targetHeight, ref _heightVelocity,
                    ScrollSmoothTime, Mathf.Infinity, dt);
            }
            position.x += drag.y * MoveSpeed;
            position.z -= drag.x * MoveSpeed;
            transform.position = position;
        }
    }
}
