using System.Collections;
using System.Collections.Generic;
using UnityEngine;

namespace LostWoods.Game
{
    public class PlayerMover : MonoBehaviour
    {
        public Joystick joystick;
        // 跑步速度
        public float RunSpeed = 3.0f;
        // 行走速度
        public float WalkSpeed = 1.5f;
        // 转身速度
        public float RotateSpeed = 300.0f;
        public float MinAngle = 10.0f;
        // 跳跃速度
        public float JumpSpeed = 3.0f;
        // 跳跃时间
        public float JumpTime = 0.5f;
        // 重力
        public float G = 8.0f;
        private CharacterController charCtrl;
        private Animator anim;
        private Camera came;
        private bool isRun;
        private bool isJump;
        // 跳跃累计时间
        private float jumpTotalTime;
        private bool jumpInput = false;
        public void JumpInput()
        {
            jumpInput = true;
        }
        void Start()
        {
            charCtrl = GetComponent<CharacterController>();
            anim = GetComponent<Animator>();
            came = Camera.main;
            isRun = true;
            isJump = false;
            jumpTotalTime = 0.0f;
        }
        void Update()
        {
            // 获取方向输入矢量
            float horizontal = 0.0f;
            float vertical = 0.0f;
            if (Application.platform == RuntimePlatform.WindowsPlayer || Application.platform == RuntimePlatform.WindowsEditor)
            {
                horizontal = Input.GetAxisRaw("Horizontal");
                vertical = Input.GetAxisRaw("Vertical");
            }
            else if (Application.platform == RuntimePlatform.Android)
            {
                horizontal = joystick.Horizontal;
                vertical = joystick.Vertical;
            }
            Vector3 inputVct = new Vector3(horizontal, 0.0f, vertical);
            // 角色向前移动矢量
            Vector3 moveFwdVct = Vector3.zero;
            if (inputVct.magnitude > 0.0f)
            {
                // 有移动输入
                // 输入矢量的角度
                float inputAng = Mathf.Atan2(horizontal, vertical) * Mathf.Rad2Deg;
                // 归一化为[0,360)范围的欧拉角
                if (inputAng < 0.0f)
                {
                    inputAng += 360.0f;
                }
                // 相机朝向的欧拉角Y
                float cameAheadEulAngY = came.transform.eulerAngles.y;
                // 目标欧拉角Y
                float aimEulAngY = cameAheadEulAngY + inputAng;
                // 归一化为[0,360)范围的欧拉角
                if (aimEulAngY > 360.0f)
                {
                    aimEulAngY -= 360.0f;
                }
                float subEulAngY = aimEulAngY - transform.eulerAngles.y;
                float absSubEulAngY = Mathf.Abs(subEulAngY);
                bool rotateFinish = true;
                // 第二个判断条件为解决跨0度角旋转的抖动问题
                if (absSubEulAngY > MinAngle && absSubEulAngY < (360.0f - MinAngle))
                {
                    rotateFinish = false;
                    // 目标欧拉角和当前角色欧拉角的差值大于MinAngle时，不断旋转角色
                    // 根据目标欧拉角和当前角色欧拉角的差值，判断顺时针或逆时针旋转角色
                    float rotVecY = 0.0f;
                    if (subEulAngY > 0.0f)
                    {
                        if (absSubEulAngY <= 180.0f)
                        {
                            rotVecY = RotateSpeed * Time.deltaTime;
                        }
                        else if (absSubEulAngY > 180.0f)
                        {
                            rotVecY = -1.0f * RotateSpeed * Time.deltaTime;
                        }
                    }
                    else if (subEulAngY < 0.0f)
                    {
                        if (absSubEulAngY <= 180.0f)
                        {
                            rotVecY = -1.0f * RotateSpeed * Time.deltaTime;
                        }
                        else if (absSubEulAngY > 180.0f)
                        {
                            rotVecY = RotateSpeed * Time.deltaTime;
                        }
                    }
                    if (absSubEulAngY > 45.0f)
                    {
                        // 旋转大角度前段加速
                        rotVecY *= 3.0f;
                    }
                    transform.Rotate(new Vector3(0.0f, rotVecY, 0.0f));
                }
                else
                {
                    // 目标欧拉角和当前角色欧拉角的差值小于MinAngle时，直接改变角色角度为目标角度，防止不收敛而抖动
                    transform.eulerAngles = new Vector3(0.0f, aimEulAngY, 0.0f);
                    rotateFinish = true;
                }
                float moveSpeed = 0.0f;
                if (isRun)
                {
                    if (anim != null)
                    {
                        anim.SetFloat("Speed", 0.9f);
                    }
                    if (rotateFinish)
                    {
                        moveSpeed = RunSpeed;
                    }
                }
                else
                {
                    if (anim != null)
                    {
                        anim.SetFloat("Speed", 0.3f);
                    }
                    if (rotateFinish)
                    {
                        moveSpeed = WalkSpeed;
                    }
                }
                moveFwdVct = transform.forward * moveSpeed * Time.deltaTime;
            }
            else
            {
                // 无移动输入
                if (anim != null)
                {
                    float animSpeed = anim.GetFloat("Speed");
                    if (animSpeed > 0.0f)
                    {
                        // 缓慢停止动画
                        animSpeed -= 0.1f;
                        anim.SetFloat("Speed", animSpeed);
                    }
                    else
                    {
                        anim.SetFloat("Speed", 0.0f);
                    }
                }
            }
            // 角色垂直移动矢量
            Vector3 moveHeightVct = Vector3.zero;
            // 获取跳跃输入
            if (anim != null)
            {
                anim.SetBool("Jump", false);
            }
            float jump = 0.0f;
            jump = Input.GetAxis("Jump");
            if (jump > 0.0f || jumpInput)
            {
                // 有跳跃输入
                isJump = true;
                if (anim != null)
                {
                    anim.SetBool("Jump", true);
                }
                jumpInput = false;
            }
            if (isJump)
            {
                // 跳跃状态
                if (jumpTotalTime < JumpTime)
                {
                    // 跳跃上升过程，累计时间
                    moveHeightVct = new Vector3(0.0f, JumpSpeed * Time.deltaTime, 0.0f);
                    jumpTotalTime += Time.deltaTime;
                }
                else
                {
                    // 跳跃下落过程，受到重力
                    moveHeightVct = new Vector3(0.0f, -1.0f * G * Time.deltaTime, 0.0f);
                    if (charCtrl.isGrounded)
                    {
                        // 下落到地面
                        jumpTotalTime = 0.0f;
                        isJump = false;
                    }
                }
            }
            else
            {
                // 非跳跃状态
                if (charCtrl.isGrounded == false)
                {
                    // 不在地面时受到重力
                    moveHeightVct = new Vector3(0.0f, -1.0f * G * Time.deltaTime, 0.0f);
                }
            }
            charCtrl.Move(moveFwdVct + moveHeightVct);
            // 切换行走模式
            if (Input.GetKeyDown(KeyCode.LeftControl))
            {
                isRun = !isRun;
            }
        }
    }
}
