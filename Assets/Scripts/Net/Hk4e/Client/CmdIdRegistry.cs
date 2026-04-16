// Reflection-based cmdId <-> protobuf message type registry.
// protoc-generated classes in the `Proto` namespace each carry a nested `Types.CmdId` enum
// whose member named `CmdId` is the wire protocol id (mirrors the server's `cmdid` enum).
// We scan the assembly once at startup and build two lookup tables.
using System;
using System.Collections.Generic;
using System.Reflection;
using Google.Protobuf;
using UnityEngine;

namespace LostWoods.Net.Hk4e.Client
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

            // Any generated type works as an assembly anchor — GetPlayerTokenReq is a safe bet because
            // it's required for login and must exist.
            Type anchor = Type.GetType("Proto.GetPlayerTokenReq, Assembly-CSharp", throwOnError: false);
            if (anchor == null)
            {
                // Fallback: walk all loaded assemblies.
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

                // Every login-relevant generated message carries Types.CmdId with a "CmdId" member.
                var typesHolder = type.GetNestedType("Types", BindingFlags.Public);
                var cmdIdEnum = typesHolder?.GetNestedType("CmdId", BindingFlags.Public);
                if (cmdIdEnum == null || !cmdIdEnum.IsEnum) continue;

                // Skip messages whose proto defines no cmdId (purely nested data types sometimes
                // inherit an unrelated enum). We only accept the "CmdId" member and require it > 0.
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
