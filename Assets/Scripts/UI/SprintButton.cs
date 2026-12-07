using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;

namespace LostWoods.UI
{
    public sealed class SprintButton : Selectable
    {
        private int? pointerId;
        private int pressFrame = -2;
        public bool IsHeld => pointerId.HasValue && IsInteractable();

        // EventSystem 可能晚于角色更新，保留按下边沿到下一帧，也能识别快速点按。
        public bool ConsumePress()
        {
            bool pressed = Time.frameCount - pressFrame <= 1 && IsInteractable();
            pressFrame = -2;
            return pressed;
        }

        public override void OnPointerDown(PointerEventData eventData)
        {
            if (pointerId.HasValue || eventData.button != PointerEventData.InputButton.Left || !IsInteractable()) return;
            pointerId = eventData.pointerId;
            pressFrame = Time.frameCount;
            base.OnPointerDown(eventData);
        }

        public override void OnPointerUp(PointerEventData eventData)
        {
            if (pointerId != eventData.pointerId || eventData.button != PointerEventData.InputButton.Left) return;
            pointerId = null;
            base.OnPointerUp(eventData);
        }

        // 界面隐藏或失去焦点时，松开可能不会再送达这个按钮。
        protected override void InstantClearState()
        {
            pointerId = null;
            pressFrame = -2;
            base.InstantClearState();
        }

        private void OnApplicationPause(bool paused)
        {
            if (paused) InstantClearState();
        }
    }
}
