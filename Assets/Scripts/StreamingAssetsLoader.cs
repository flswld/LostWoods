// Assets/StreamingAssets 的跨平台文本加载器。
//
// Android 上 streamingAssetsPath 是 APK 内的 jar://...!/assets/... URI,File.* 无法读取,
// 必须走 UnityWebRequest。编辑器/桌面/iOS 上路径是真实的文件系统位置,File.ReadAllText
// 同步读取即可。
//
// API 保持统一 —— 始终是 coroutine 友好的 IEnumerator,通过回调返回 (text, error)。
using System;
using System.Collections;
using System.IO;
using UnityEngine;
using UnityEngine.Networking;

namespace LostWoods
{
    public static class StreamingAssetsLoader
    {
        /// <summary>
        /// 异步加载 Application.streamingAssetsPath 下的文本文件。
        /// relativePath 使用正斜杠,例如 "Keys/region_enc_key_5.txt"。
        /// onDone: (text, error) —— 两者中恰好一个非 null。
        /// </summary>
        public static IEnumerator LoadText(string relativePath, Action<string, string> onDone)
        {
            if (string.IsNullOrEmpty(relativePath))
            {
                onDone?.Invoke(null, "relativePath is empty");
                yield break;
            }

            string fullPath = Application.streamingAssetsPath + "/" + relativePath;

#if UNITY_ANDROID && !UNITY_EDITOR
            using (var req = UnityWebRequest.Get(fullPath))
            {
                req.timeout = 10;
                yield return req.SendWebRequest();
                if (req.result != UnityWebRequest.Result.Success)
                {
                    onDone?.Invoke(null, req.error ?? $"http {req.responseCode}");
                    yield break;
                }
                onDone?.Invoke(req.downloadHandler.text, null);
            }
#else
            string text;
            try
            {
                text = File.ReadAllText(fullPath);
            }
            catch (Exception e)
            {
                onDone?.Invoke(null, e.Message);
                yield break;
            }
            onDone?.Invoke(text, null);
#endif
        }
    }
}
