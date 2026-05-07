using System.Collections;
using System.Collections.Generic;
using UnityEngine;

namespace LostWoods.Game
{
    public class CameraFollow : MonoBehaviour
    {
        // 视角缩放速度
        public float ScrollSpeed = 1.0f;
        // 视角转动速度
        public float RotateSpeed = 3.0f;
        // 角色高度
        public float CharaHeight = 1.0f;
        // 相机偏移矢量(角色中心指向相机的矢量)
        private Vector3 CameOffsetVct;
        private GameObject _localPlayer;
        private EntityManager _entityManager;
        private bool _initialized;
        void Start()
        {
            _entityManager = FindObjectOfType<EntityManager>();
            if (_entityManager != null)
            {
                _entityManager.OnLocalAvatarSpawned    += OnLocalSpawned;
                _entityManager.OnLocalAvatarDespawning += OnLocalDespawning;
                if (_entityManager.LocalAvatar != null) OnLocalSpawned(_entityManager.LocalAvatar);
            }
        }
        void OnDestroy()
        {
            if (_entityManager != null)
            {
                _entityManager.OnLocalAvatarSpawned    -= OnLocalSpawned;
                _entityManager.OnLocalAvatarDespawning -= OnLocalDespawning;
            }
        }
        private void OnLocalSpawned(GameObject player)
        {
            _localPlayer = player;
            if (!_initialized)
            {
                // 将相机移动到角色位置
                transform.position = GetPlayerPosition() + new Vector3(0.0f, 2.2f - CharaHeight, -2.2f);
                transform.eulerAngles = new Vector3(20.0f, 0.0f, 0.0f);
                // 初始相机偏移矢量
                CameOffsetVct = transform.position - GetPlayerPosition();
                _initialized = true;
            }
        }
        private void OnLocalDespawning(Vector3 lastPos, Quaternion lastRot)
        {
            _localPlayer = null;
        }
        void LateUpdate()
        {
            if (_localPlayer == null) return;
            ScrollView();
            RotateView();
        }
        private Vector2 cameScrollTouchALast = Vector2.zero;
        private Vector2 cameScrollTouchBLast = Vector2.zero;
        private Vector2 cameMoveTouchLast = Vector2.zero;
        private bool cameMoveTouchRun = false;
        private bool cameScrollTouchRun = false;
        void ScrollView()
        {
            // 视角缩放
            float cameScroll = 0.0f;
            if (Application.platform == RuntimePlatform.WindowsPlayer || Application.platform == RuntimePlatform.WindowsEditor)
            {
                cameScroll = Input.GetAxis("Mouse ScrollWheel");
            }
            else if (Application.platform == RuntimePlatform.Android)
            {
                List<Touch> touchPointList = new List<Touch>();
                for (int i = 0; i < Input.touchCount; i++)
                {
                    // 排除摇杆区域的触摸输入
                    Touch touchPoint = Input.GetTouch(i);
                    if (touchPoint.position.x > 768.0f || touchPoint.position.y > 768.0f)
                    {
                        touchPointList.Add(touchPoint);
                    }
                }
                if (touchPointList.Count >= 2)
                {
                    if (touchPointList.Count > 2)
                    {
                        cameMoveTouchRun = false;
                        cameScrollTouchRun = false;
                    }
                    else
                    {
                        if (touchPointList[0].phase == TouchPhase.Began || touchPointList[1].phase == TouchPhase.Began)
                        {
                            cameMoveTouchRun = false;
                            cameScrollTouchRun = true;
                            cameScrollTouchALast = touchPointList[0].position;
                            cameScrollTouchBLast = touchPointList[1].position;
                        }
                        else if (touchPointList[0].phase == TouchPhase.Ended || touchPointList[1].phase == TouchPhase.Ended)
                        {
                            cameScrollTouchRun = false;
                        }
                        else
                        {
                            if (cameScrollTouchRun)
                            {
                                Vector2 cameScrollTouchA = touchPointList[0].position;
                                Vector2 cameScrollTouchB = touchPointList[1].position;
                                cameScroll = ((cameScrollTouchB - cameScrollTouchA).magnitude) - ((cameScrollTouchBLast - cameScrollTouchALast).magnitude);
                                cameScroll *= 0.001f;
                                cameScrollTouchALast = cameScrollTouchA;
                                cameScrollTouchBLast = cameScrollTouchB;
                            }
                        }
                    }
                }
            }
            float distance = CameOffsetVct.magnitude;
            distance -= cameScroll * ScrollSpeed;
            // 限制视角缩放最小距离
            if (distance <= 0.9f)
            {
                distance = 0.9f;
            }
            // 缩放相机偏移矢量的模长
            CameOffsetVct = CameOffsetVct.normalized * distance;
            // 根据角色当前位置改变相机的世界坐标
            transform.position = CameOffsetVct + GetPlayerPosition();
        }
        void RotateView()
        {
            // 按住左 Alt 时(CursorLocker 进入"自由光标"模式)暂停视角旋转,让玩家能点 UI 按钮
            if (CursorLocker.IsViewLocked) return;

            // 视角旋转
            float cameMoveX = 0.0f;
            float cameMoveY = 0.0f;
            if (Application.platform == RuntimePlatform.WindowsPlayer || Application.platform == RuntimePlatform.WindowsEditor)
            {
                cameMoveX = Input.GetAxis("Mouse X");
                cameMoveY = Input.GetAxis("Mouse Y");
            }
            else if (Application.platform == RuntimePlatform.Android)
            {
                List<Touch> touchPointList = new List<Touch>();
                for (int i = 0; i < Input.touchCount; i++)
                {
                    // 排除摇杆区域的触摸输入
                    Touch touchPoint = Input.GetTouch(i);
                    if (touchPoint.position.x > 768.0f || touchPoint.position.y > 768.0f)
                    {
                        touchPointList.Add(touchPoint);
                    }
                }
                if (touchPointList.Count == 1)
                {
                    if (touchPointList[0].phase == TouchPhase.Began)
                    {
                        cameMoveTouchLast = touchPointList[0].position;
                        cameMoveTouchRun = true;
                    }
                    else if (touchPointList[0].phase == TouchPhase.Ended)
                    {
                        cameMoveTouchRun = false;
                    }
                    else
                    {
                        if (cameMoveTouchRun)
                        {
                            Vector2 cameMoveTouch = touchPointList[0].position;
                            Vector2 cameMoveVct = (cameMoveTouchLast - cameMoveTouch);
                            cameMoveX = cameMoveVct.x * -1.0f * 0.1f;
                            cameMoveY = cameMoveVct.y * -1.0f * 0.1f;
                            cameMoveTouchLast = cameMoveTouch;
                        }
                    }
                }
            }
            // 绕角色Y轴旋转
            transform.RotateAround(GetPlayerPosition(), Vector3.up, RotateSpeed * cameMoveX);
            Vector3 originPosition = transform.position;
            Quaternion originRotation = transform.rotation;
            // 绕角色X轴旋转
            transform.RotateAround(GetPlayerPosition(), transform.right, -RotateSpeed * cameMoveY);
            // 限制绕角色X轴旋转的最大角度
            if (transform.eulerAngles.x > 70 && transform.eulerAngles.x < 290)
            {
                transform.position = originPosition;
                transform.rotation = originRotation;
            }
            CameOffsetVct = transform.position - GetPlayerPosition();
        }
        Vector3 GetPlayerPosition()
        {
            // 获取角色中心位置
            Vector3 playerPosition = _localPlayer.transform.position;
            playerPosition.Set(playerPosition.x, playerPosition.y + CharaHeight, playerPosition.z);
            return playerPosition;
        }
    }
}
