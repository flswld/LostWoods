using System;
using System.Collections.Generic;
using UnityEngine;

namespace LostWoods.Game
{
    // 主相机和大地图共用输入映射，各自持有独立的手势状态。
    public sealed class TouchInputHelper
    {
        public const float DefaultPinchSensitivity = 0.001f;
        public const float DefaultDragSensitivity = 0.1f;
        private readonly Func<Vector2, bool> _touchFilter;
        private readonly float _pinchSensitivity;
        private readonly float _dragSensitivity;
        private readonly Dictionary<int, bool> _ownership = new Dictionary<int, bool>(8);
        private readonly List<int> _missing = new List<int>(8);
        private readonly List<Touch> _active = new List<Touch>(4);
        private int _firstId = -1;
        private int _secondId = -1;
        private float _pinchDistance;
        private int _sampledFrame = -1;
        private Vector2 _drag;
        private float _scroll;
        public bool HasActiveTouch => _active.Count > 0;

        public TouchInputHelper(Func<Vector2, bool> touchFilter = null,
            float pinchSensitivity = DefaultPinchSensitivity, float dragSensitivity = DefaultDragSensitivity)
        {
            _touchFilter = touchFilter;
            _pinchSensitivity = pinchSensitivity;
            _dragSensitivity = dragSensitivity;
        }

        public void Read(out Vector2 drag, out float scroll)
        {
#if UNITY_ANDROID && !UNITY_EDITOR
            SampleTouches();
            drag = _drag;
            scroll = _scroll;
#else
            drag = new Vector2(Input.GetAxis("Mouse X"), Input.GetAxis("Mouse Y"));
            scroll = Input.GetAxis("Mouse ScrollWheel");
#endif
        }

        public void Reset()
        {
            _ownership.Clear();
            _active.Clear();
            _firstId = _secondId = _sampledFrame = -1;
            _drag = Vector2.zero;
            _scroll = 0f;
        }

        public float SamplePinch()
        {
            SampleTouches();
            return _scroll;
        }

        public Vector2 SampleDrag()
        {
            SampleTouches();
            return _drag;
        }

        private void SampleTouches()
        {
            if (_sampledFrame == Time.frameCount) return;
            _sampledFrame = Time.frameCount;
            _active.Clear();
            _missing.Clear();
            foreach (int id in _ownership.Keys) _missing.Add(id);

            for (int i = 0; i < Input.touchCount; i++)
            {
                Touch touch = Input.GetTouch(i);
                int id = touch.fingerId;
                _missing.Remove(id);
                if (touch.phase == TouchPhase.Ended || touch.phase == TouchPhase.Canceled)
                {
                    _ownership.Remove(id);
                    continue;
                }

                // 只按触点起始位置判归属，摇杆和冲刺按钮上的手指滑出后仍由 UI 独占。
                if (touch.phase == TouchPhase.Began || !_ownership.TryGetValue(id, out bool allowed))
                {
                    allowed = _touchFilter == null || _touchFilter(touch.position);
                    _ownership[id] = allowed;
                }
                if (allowed) _active.Add(touch);
            }
            foreach (int missing in _missing) _ownership.Remove(missing);
            UpdateGesture(_active);
        }

        private void UpdateGesture(List<Touch> touches)
        {
            _scroll = 0f;
            _drag = Vector2.zero;
            if (touches.Count == 1)
            {
                Touch finger = touches[0];
                if (_firstId == finger.fingerId && _secondId == -1 && finger.phase != TouchPhase.Began)
                    _drag = finger.deltaPosition * _dragSensitivity;
                _firstId = finger.fingerId;
                _secondId = -1;
            }
            else if (touches.Count == 2)
            {
                Touch a = touches[0], b = touches[1];
                int first = Mathf.Min(a.fingerId, b.fingerId);
                int second = Mathf.Max(a.fingerId, b.fingerId);
                float distance = Vector2.Distance(a.position, b.position);
                if (_firstId == first && _secondId == second && a.phase != TouchPhase.Began && b.phase != TouchPhase.Began)
                    _scroll = (distance - _pinchDistance) * _pinchSensitivity;
                _firstId = first;
                _secondId = second;
                _pinchDistance = distance;
            }
            else
            {
                _firstId = _secondId = -1;
            }
        }
    }
}
