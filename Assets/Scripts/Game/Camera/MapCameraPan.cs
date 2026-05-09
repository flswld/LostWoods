// 俯视大地图视角的相机 — 挂在场景里的 MapCamera GameObject 上,默认 inactive,
// 由 BigWorldMap 在 M 键时 SetActive(true) 唤醒。
//
// 交互: 鼠标滚轮/双指捏合 → 改 Y 坐标(降高度=放大、升高度=缩小);
//      鼠标拖动/单指拖动 → 改 X/Z 坐标(平移地图)。
// 不绕任何轴旋转 — 始终保持正俯视,跟传统游戏小地图体验一致。
//
// 平台分流: Application.platform runtime 判据(跟 CameraFollow 同套路) —
// PC/Editor 用鼠标输入,Android 真机用 Touch API。
//
// Touch 输入(Android)的状态机抽在 TouchInputHelper 里,跟 CameraFollow 共用同一份实现。
// 跟 CameraFollow 的区别: MapCamera 开图时 BigWorldMap 已经把摇杆 SetActive(false),
// 屏幕上不存在摇杆,所以不需要过滤摇杆区域(传 null touchFilter)。
using UnityEngine;

namespace LostWoods.Game
{
    public class MapCameraPan : MonoBehaviour
    {
        // 滚轮/双指缩放每单位输入对相机高度的影响(单位:米/scroll-unit)
        // 比 CameraFollow 的 ScrollSpeed 大 100 倍 — 因为大地图视野是几百米尺度,
        // 滚轮转一格要能明显改变高度才有手感
        public float ScrollSpeed = 100.0f;
        // 鼠标/触摸每单位位移对地图平移的距离倍率(单位:米/输入单位)
        public float MoveSpeed = 10.0f;
        void Start()
        {
            // 初始相机姿态: 地图正中央(Terrain 是 1000×1000m,中心约在 500/500)上空 500m,
            // 90° 俯视。eulerAngles=(90,0,90) 让相机的"上"方向对齐世界 +X,这样地图上"北"
            // (世界 +Z)显示在屏幕上方,跟玩家方向感对齐。
            transform.position = new Vector3(500.0f, 500.0f, 500.0f);
            transform.eulerAngles = new Vector3(90.0f, 0.0f, 90.0f);
        }
        void Update()
        {
            ScrollMap();
            MoveMap();
        }
        // Android Touch 状态机 — 不过滤摇杆区域(开图时摇杆已被藏掉)
        private readonly TouchInputHelper _touch = new TouchInputHelper();
        void ScrollMap()
        {
            // 地图缩放: PC 滚轮 / Android 双指捏合
            float cameScroll = 0.0f;
            if (Application.platform == RuntimePlatform.WindowsPlayer || Application.platform == RuntimePlatform.WindowsEditor)
            {
                cameScroll = Input.GetAxis("Mouse ScrollWheel");
            }
            else if (Application.platform == RuntimePlatform.Android)
            {
                cameScroll = _touch.SamplePinch();
            }
            float y = transform.position.y;
            y -= cameScroll * ScrollSpeed;
            transform.position = new Vector3(transform.position.x, y, transform.position.z);
        }
        void MoveMap()
        {
            // 地图平移: PC 鼠标 / Android 单指拖动
            float cameMoveX = 0.0f;
            float cameMoveY = 0.0f;
            if (Application.platform == RuntimePlatform.WindowsPlayer || Application.platform == RuntimePlatform.WindowsEditor)
            {
                cameMoveX = Input.GetAxis("Mouse X");
                cameMoveY = Input.GetAxis("Mouse Y");
            }
            else if (Application.platform == RuntimePlatform.Android)
            {
                Vector2 drag = _touch.SampleDrag();
                cameMoveX = drag.x;
                cameMoveY = drag.y;
            }
            float x = transform.position.x;
            float z = transform.position.z;
            x += cameMoveY * MoveSpeed;
            z -= cameMoveX * MoveSpeed;
            transform.position = new Vector3(x, transform.position.y, z);
        }
    }
}
