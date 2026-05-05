// 基于反射的 cmdId <-> protobuf 消息类型注册表。
// protoc 生成在 `Proto` 命名空间下的每个类都带有一个嵌套的 `Types.CmdId` 枚举,
// 其中名为 `CmdId` 的成员就是网络协议 id(对应服务端的 `cmdid` 枚举)。
// 启动时扫一遍 assembly,建两张查找表。
using System;
using System.Collections.Generic;
using System.Reflection;
using Google.Protobuf;
using UnityEngine;

namespace LostWoods.Net.Client
{
    public static class CmdIdRegistry
    {
        private static readonly Dictionary<ushort, Type> s_idToType = new Dictionary<ushort, Type>();
        private static readonly Dictionary<Type, ushort> s_typeToId = new Dictionary<Type, ushort>();
        private static bool s_initialised;

        private static void EnsureInitialised()
        {
            if (s_initialised) return;
            s_initialised = true;

            // 任何一个 proto 生成类都可以做 assembly 锚点 — GetPlayerTokenReq 比较稳,
            // 因为登录必须用到,一定存在。
            Type anchor = Type.GetType("Proto.GetPlayerTokenReq, Assembly-CSharp", throwOnError: false);
            if (anchor == null)
            {
                // 兜底: 遍历所有已加载的 assembly。
                foreach (var asm in AppDomain.CurrentDomain.GetAssemblies())
                {
                    anchor = asm.GetType("Proto.GetPlayerTokenReq", throwOnError: false);
                    if (anchor != null) break;
                }
            }
            if (anchor == null)
            {
                Debug.LogError("[CmdIdRegistry] Proto.GetPlayerTokenReq not found — proto assembly missing?");
                return;
            }

            var messageInterface = typeof(IMessage);
            int registered = 0;
            foreach (var type in anchor.Assembly.GetTypes())
            {
                if (type.Namespace != "Proto") continue;
                if (!messageInterface.IsAssignableFrom(type)) continue;
                if (type.IsAbstract || type.IsInterface) continue;

                // 每个跟登录相关的生成消息都带 Types.CmdId,里面有名为 "CmdId" 的成员。
                var typesHolder = type.GetNestedType("Types", BindingFlags.Public);
                var cmdIdEnum = typesHolder?.GetNestedType("CmdId", BindingFlags.Public);
                if (cmdIdEnum == null || !cmdIdEnum.IsEnum) continue;

                // 跳过 proto 没定义 cmdId 的消息(某些纯嵌套数据类型有时会继承一个无关的 enum)。
                // 只接受名为 "CmdId" 的成员,且要求值 > 0。
                if (!TryGetEnumValue(cmdIdEnum, "CmdId", out int raw) || raw <= 0 || raw > ushort.MaxValue)
                    continue;

                ushort id = (ushort)raw;
                if (s_idToType.TryGetValue(id, out var existing))
                {
                    Debug.LogWarning($"[CmdIdRegistry] cmdId {id} duplicated: {existing.Name} vs {type.Name}");
                    continue;
                }
                s_idToType[id]    = type;
                s_typeToId[type]  = id;
                registered++;
            }
            Debug.Log($"[CmdIdRegistry] registered {registered} cmdId<->message mappings");
        }

        public static bool TryGetType(ushort cmdId, out Type type)
        {
            EnsureInitialised();
            return s_idToType.TryGetValue(cmdId, out type);
        }

        public static bool TryGetCmdId(Type messageType, out ushort cmdId)
        {
            EnsureInitialised();
            return s_typeToId.TryGetValue(messageType, out cmdId);
        }

        public static bool TryGetCmdId<T>(out ushort cmdId) where T : IMessage
        {
            return TryGetCmdId(typeof(T), out cmdId);
        }

        public static bool TryParse(ushort cmdId, byte[] payload, out IMessage message)
        {
            message = null;
            EnsureInitialised();
            if (!s_idToType.TryGetValue(cmdId, out var type)) return false;
            var msg = (IMessage)Activator.CreateInstance(type);
            if (payload != null && payload.Length > 0)
            {
                msg.MergeFrom(payload);
            }
            message = msg;
            return true;
        }

        public static string NameOf(ushort cmdId)
        {
            EnsureInitialised();
            return s_idToType.TryGetValue(cmdId, out var t) ? t.Name : $"Unknown({cmdId})";
        }

        private static bool TryGetEnumValue(Type enumType, string name, out int value)
        {
            value = 0;
            foreach (var field in enumType.GetFields(BindingFlags.Public | BindingFlags.Static))
            {
                if (field.Name != name) continue;
                var raw = field.GetRawConstantValue();
                if (raw == null) return false;
                value = Convert.ToInt32(raw);
                return true;
            }
            return false;
        }
    }
}
