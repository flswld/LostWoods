// 跨场景共享的全局值容器 — 只放"任何场景都可能要读"的轻量数据(Uid + Token)。
//
// 由 LoginUi.OnLoginSucceeded 写入: 拿到的 Hk4eClient.Uid 写进 Uid,combo token
// 写进 Token。后续 BigWorld 场景里任何脚本都可以静态读这两个值(目前只在 LoginUi
// 内部使用,留这个静态全局是给后续业务扩展用的)。
//
// MonoBehaviour 继承是历史遗留 — 类里全是静态字段,实际上不需要挂在 GameObject 上
// 也能用。保留继承是为了兼容老场景里可能存在的 GameObject 挂载(虽然现在已经没了),
// 改成普通 static class 在 Unity 里就是把 .meta 的 GUID 关联也一起改了,不值得动。
//
// Token 字段的默认值 "abcdefg" 是占位测试串,正常流程里登录成功就会被立刻覆盖;
// 唯一会读到这个默认值的情况是有人在登录前就提前读 Token,目前没有这种代码路径。
using UnityEngine;

namespace LostWoods.Core
{
    public class GlobalValue : MonoBehaviour
    {
        /// <summary>当前已登录玩家的服务端 Uid(GetPlayerTokenRsp 返回)。0 = 未登录。</summary>
        public static uint Uid;

        /// <summary>当前会话的 combo token(账号登录第 2 步换来的)。默认值是占位串,登录成功后会覆盖。</summary>
        public static string Token = "abcdefg";
    }
}
