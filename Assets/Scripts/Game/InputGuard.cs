// 全局键盘输入守卫:当任何 InputField 有焦点时(玩家在打字),让直接读物理按键的脚本
// 暂停响应,避免 WASD 让角色乱走、空格触发跳跃、M/H/F2/Esc/` 触发对应行为等。
//
// Unity 的 InputField 字符输入和 Input.GetKey* 是两套并行系统:同一个 Space 键,
// InputField 当字符插入,PlayerMover.Input.GetAxis("Jump") 当跳跃信号。两边都触发,
// 没有"InputField 消费按键"这种自动隔离机制 — 必须在游戏侧手动检查。
//
// 用法:
//   bool textInput = InputGuard.IsTextInputActive;
//   if (!textInput && Input.GetKeyDown(KeyCode.M)) { ... }
//   // 或者 Update 开头算一次,后面整个方法用同一个值
using UnityEngine.EventSystems;
using UnityEngine.UI;

namespace LostWoods.Game
{
    public static class InputGuard
    {
        public static bool IsTextInputActive
        {
            get
            {
                var es = EventSystem.current;
                if (es == null) return false;
                var sel = es.currentSelectedGameObject;
                if (sel == null) return false;
                var input = sel.GetComponent<InputField>();
                return input != null && input.isFocused;
            }
        }
    }
}
