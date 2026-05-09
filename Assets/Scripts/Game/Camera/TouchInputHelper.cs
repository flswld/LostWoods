// 移动端 Touch 输入辅助器 — 把"双指捏合 + 单指拖动"这套 Touch 状态机抽出来,
// 让需要这种交互的相机控制器(CameraFollow / MapCameraPan)共用同一份实现。
//
// 用法:
//   1) 调用方持有一个实例(CameraFollow / MapCameraPan 各自一个 — pinch/drag 互斥
//      状态需要每个控制器独立)
//   2) 每帧调一次 SamplePinch() 拿双指捏合增量(用作 scroll),
//      调一次 SampleDrag() 拿单指拖动位移(用作平移/旋转)
//   3) 通过构造时传入 touchFilter 决定是否排除某些屏幕区域(例如摇杆所在的左下矩形);
//      不需要过滤就传 null
//
// 归属判定(关键):每个触点的归属在 fingerId 第一次出现时锁定 — 用起始位置(TouchPhase.Began)
// 调一次 _touchFilter,结果记入字典;后续帧不再 reclassify,即使手指滑过过滤边界。
//   - 这样"左手按住摇杆然后滑出摇杆区域"不会把这根手指变成"视角触点"
//   - 也防止"右手起始落在视角区域然后滑进摇杆区域"被误判成摇杆
//   - Ended/Canceled 阶段从字典移除,下次同位置再按下会拿新 fingerId,重新走 Began 判定
//
// 互斥语义: 一旦 filtered 后的触点数 ≥2,drag 模式立刻关闭;一旦只剩 0 个 filtered 触点,
// 两个模式都关闭。这跟手指物理特性吻合 — 不可能既"捏合"又"拖动"。
//
// 健壮性: 当 filtered 触点数为 0 时主动清状态(防 Ended phase 偶发丢失);
// 字典里"当前帧已不存在"的 fingerId 也会被清掉(防内存泄漏 + 防 fingerId 复用错乱)。
//
// 性能: 内部 cache 一个 List<Touch> _scratch 跟一个 List<int> _staleFingers,避免每帧 new。
using System;
using System.Collections.Generic;
using UnityEngine;

namespace LostWoods.Game
{
    public sealed class TouchInputHelper
    {
        // 默认灵敏度跟原 CameraFollow / MapCameraPan 一致 (0.001 / 0.1) —
        // 把它们公开成常量,调用方不传参就走默认。
        public const float DefaultPinchSensitivity = 0.001f;
        public const float DefaultDragSensitivity  = 0.1f;

        // 屏幕坐标过滤器: 返回 true 表示这个触点参与捏合/拖动判定。
        // 典型用途: 过滤掉摇杆区域(`pos => pos.x >= Screen.width/3f || pos.y >= Screen.height/2f`)。
        // 在 fingerId 第一次出现时(Began 阶段或第一次见到)用起始位置调一次,之后不再调。
        // null 表示不过滤,接受屏幕上的所有触点。
        private readonly Func<Vector2, bool> _touchFilter;
        // pinch: 每像素的距离变化对应的 scroll 输出
        private readonly float _pinchSensitivity;
        // drag: 每像素的位移对应的输出量 — 输出会取反(屏幕→坐标的方向反转,详见 SampleDrag)
        private readonly float _dragSensitivity;

        // ---- 互斥状态: 同一时刻只有 pinch / drag / 都没有 三种情况 ----
        private bool _pinchActive;
        private bool _dragActive;
        // pinch: 上一帧两根手指的屏幕坐标(用来算本帧的距离变化)
        private Vector2 _pinchALast, _pinchBLast;
        // drag: 上一帧那根手指的屏幕坐标(用来算本帧的位移)
        private Vector2 _dragLast;

        // fingerId → 是否归属本 helper(通过 _touchFilter 判定的结果)。
        // 在 fingerId 第一次出现时锁定,Ended/Canceled 时移除。
        private readonly Dictionary<int, bool> _ownership = new Dictionary<int, bool>(8);

        // 同帧调用 SamplePinch + SampleDrag 时复用,避免每帧 new List
        private readonly List<Touch> _scratch    = new List<Touch>(4);
        private readonly List<int>   _staleFingers = new List<int>(4);

        public TouchInputHelper(Func<Vector2, bool> touchFilter = null,
                                float pinchSensitivity = DefaultPinchSensitivity,
                                float dragSensitivity  = DefaultDragSensitivity)
        {
            _touchFilter      = touchFilter;
            _pinchSensitivity = pinchSensitivity;
            _dragSensitivity  = dragSensitivity;
        }

        /// <summary>
        /// 本帧的双指捏合增量。两指距离比上帧变大返回正值(放大手势),变小返回负值。
        /// 没有有效双指输入返回 0。
        /// </summary>
        public float SamplePinch()
        {
            CollectTouches();
            int n = _scratch.Count;

            // 归属本 helper 的触点完全没有: 清状态(防 Ended 丢失)
            if (n == 0)
            {
                _pinchActive = false;
                _dragActive  = false;
                return 0f;
            }
            // 多于 2 个: 既不算 pinch 也不算 drag,清状态
            if (n > 2)
            {
                _pinchActive = false;
                _dragActive  = false;
                return 0f;
            }
            // 单指: 不是 pinch,但也不动 pinch 状态(让 SampleDrag 接管)
            if (n == 1) return 0f;

            // 正好 2 根手指
            var a = _scratch[0];
            var b = _scratch[1];
            // 任一根 Began: 重设基线,本帧不输出 scroll(没有可比的上帧基线)
            if (a.phase == TouchPhase.Began || b.phase == TouchPhase.Began)
            {
                _dragActive  = false;
                _pinchActive = true;
                _pinchALast  = a.position;
                _pinchBLast  = b.position;
                return 0f;
            }
            // 任一根 Ended: pinch 结束(下一次 Began 才重新开始)
            if (a.phase == TouchPhase.Ended || b.phase == TouchPhase.Ended)
            {
                _pinchActive = false;
                return 0f;
            }
            // Moved / Stationary 阶段 — 算距离变化
            if (!_pinchActive) return 0f;
            float currDist = (b.position - a.position).magnitude;
            float lastDist = (_pinchBLast - _pinchALast).magnitude;
            float scroll = (currDist - lastDist) * _pinchSensitivity;
            _pinchALast = a.position;
            _pinchBLast = b.position;
            return scroll;
        }

        /// <summary>
        /// 本帧的单指拖动位移(像素)。返回的方向是"手指位移取反" — 手指向右拖,
        /// 返回值 x 为正(用作"视角向右转 / 地图向右平移");这跟原代码行为一致。
        /// 没有有效单指输入返回 Vector2.zero。
        /// </summary>
        public Vector2 SampleDrag()
        {
            CollectTouches();
            int n = _scratch.Count;

            if (n == 0)
            {
                _pinchActive = false;
                _dragActive  = false;
                return Vector2.zero;
            }
            // 多指: drag 模式停掉(交给 SamplePinch 处理或忽略)
            if (n != 1)
            {
                _dragActive = false;
                return Vector2.zero;
            }

            var t = _scratch[0];
            if (t.phase == TouchPhase.Began)
            {
                _dragLast   = t.position;
                _dragActive = true;
                return Vector2.zero;
            }
            if (t.phase == TouchPhase.Ended)
            {
                _dragActive = false;
                return Vector2.zero;
            }
            if (!_dragActive) return Vector2.zero;

            // 原代码: (last - curr) * (-1) * sens
            //         = (curr - last) * sens   — 直觉是"手指向右,值为正"
            //         但写成 (last - curr) * -1 * sens 是历史 idiom,这里保留同样的数学
            //         结果以确保完全跟原代码行为一致。
            Vector2 result = (_dragLast - t.position) * (-1f * _dragSensitivity);
            _dragLast = t.position;
            return result;
        }

        // 把当前帧所有"归属本 helper"的触点收集到 _scratch。归属在每个 fingerId 第一次
        // 出现时按起始位置锁定,后续帧不再 reclassify。
        private void CollectTouches()
        {
            _scratch.Clear();
            int touchCount = Input.touchCount;

            // 1) 先把"字典里有但当前帧已不存在"的 fingerId 清掉(防累积)。
            //    Ended/Canceled phase 通常会下面的循环里被显式移除,这里是兜底:
            //    Unity Touch 偶发丢 Ended phase,或者整个 Touch 流被 OS 中断时,字典里会
            //    留下"幽灵"fingerId,如果新触点又复用了同一 fingerId 会拿到错误的归属。
            _staleFingers.Clear();
            foreach (var kv in _ownership)
            {
                bool stillThere = false;
                for (int i = 0; i < touchCount; i++)
                {
                    if (Input.GetTouch(i).fingerId == kv.Key) { stillThere = true; break; }
                }
                if (!stillThere) _staleFingers.Add(kv.Key);
            }
            for (int i = 0; i < _staleFingers.Count; i++)
                _ownership.Remove(_staleFingers[i]);

            // 2) 遍历当前帧的所有触点,按 fingerId 查/记归属
            for (int i = 0; i < touchCount; i++)
            {
                var t = Input.GetTouch(i);
                bool keep;
                // Began 或 fingerId 第一次见到(后者发生在 helper 中途创建,初始触点已经过 Began)
                if (t.phase == TouchPhase.Began || !_ownership.TryGetValue(t.fingerId, out keep))
                {
                    keep = _touchFilter == null || _touchFilter(t.position);
                    _ownership[t.fingerId] = keep;
                }
                // 触点结束时移除归属(下次同位置再按下会拿新 fingerId)
                if (t.phase == TouchPhase.Ended || t.phase == TouchPhase.Canceled)
                    _ownership.Remove(t.fingerId);
                if (keep) _scratch.Add(t);
            }
        }
    }
}
