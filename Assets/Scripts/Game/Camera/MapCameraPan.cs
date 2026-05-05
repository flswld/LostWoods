using System.Collections;
using System.Collections.Generic;
using UnityEngine;

namespace LostWoods.Game
{
    public class MapCameraPan : MonoBehaviour
    {
        // 地图缩放速度
        public float ScrollSpeed = 100.0f;
        // 地图移动速度
        public float MoveSpeed = 10.0f;
        void Start()
        {
            // 将相机移动到初始位置
            transform.position = new Vector3(500.0f, 500.0f, 500.0f);
            transform.eulerAngles = new Vector3(90.0f, 0.0f, 90.0f);
        }
        void Update()
        {
            ScrollMap();
            MoveMap();
        }
        private Vector2 cameScrollTouchALast = Vector2.zero;
        private Vector2 cameScrollTouchBLast = Vector2.zero;
        private Vector2 cameMoveTouchLast = Vector2.zero;
        private bool cameMoveTouchRun = false;
        private bool cameScrollTouchRun = false;
        void ScrollMap()
        {
            // 地图缩放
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
                    Touch touchPoint = Input.GetTouch(i);
                    touchPointList.Add(touchPoint);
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
            float y = transform.position.y;
            y -= cameScroll * ScrollSpeed;
            transform.position = new Vector3(transform.position.x, y, transform.position.z);
        }
        void MoveMap()
        {
            // 地图移动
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
                    Touch touchPoint = Input.GetTouch(i);
                    touchPointList.Add(touchPoint);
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
            float x = transform.position.x;
            float z = transform.position.z;
            x += cameMoveY * MoveSpeed;
            z -= cameMoveX * MoveSpeed;
            transform.position = new Vector3(x, transform.position.y, z);
        }
    }
}
