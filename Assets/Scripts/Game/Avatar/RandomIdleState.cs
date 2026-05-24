using UnityEngine;

namespace LostWoods.Game
{
    // 每个 Animator 独立选择待机动作；移动和跳跃的切换仍由状态机条件处理。
    public sealed class RandomIdleState : StateMachineBehaviour
    {
        static readonly int[] States =
        {
            Animator.StringToHash("Base Layer.Idle"),
            Animator.StringToHash("Base Layer.Idle02"),
            Animator.StringToHash("Base Layer.Idle03"),
            Animator.StringToHash("Base Layer.Idle04"),
            Animator.StringToHash("Base Layer.Idle05")
        };
        static readonly int Speed = Animator.StringToHash("Speed");
        static readonly int Jump = Animator.StringToHash("Jump");
        bool requested;

        public override void OnStateEnter(Animator animator, AnimatorStateInfo stateInfo, int layerIndex)
        {
            requested = false;
        }

        public override void OnStateUpdate(Animator animator, AnimatorStateInfo stateInfo, int layerIndex)
        {
            if (requested || stateInfo.normalizedTime < 1 || animator.IsInTransition(layerIndex)
                || animator.GetFloat(Speed) >= 0.1f || animator.GetBool(Jump)) return;
            int current = System.Array.IndexOf(States, stateInfo.fullPathHash);
            if (current < 0) return;
            int next = Random.Range(0, States.Length - 1);
            if (next >= current) next++;
            requested = true;
            animator.CrossFadeInFixedTime(States[next], 0.3f, layerIndex);
        }
    }
}
