// lost-woods-go 的 HTTP dispatch 握手。
//
// 对应 lost-woods-go/robot/login/http_login.go GetDispatchInfo() 的两步流程:
//   1) GET {regionListUrl}                     → 文本响应 = base64(proto QueryRegionListHttpRsp)
//                                              → 选一个 RegionSimpleInfo,把它的 DispatchUrl
//                                                作为第 2 步的 endpoint(服务端下发的)。
//   2) GET {DispatchUrl}?version=...&key_id=...→ JSON {content, sign}
//                                              content = base64( RSA-PKCS1v15 加密的 proto 分块 )
//                                              sign    = base64( 对明文 proto 的 RSA-SHA256 签名 )
// 客户端版本 >= 275(我们用 "LostWoodsDev3.2.0",对应 320)时,服务端要求第 2 步带 key_id;
// 我们把 5 个 PEM 私钥都放在 StreamingAssets/Keys 下,按 id 选。
using System;
using System.Collections;
using System.Text;
using Google.Protobuf;
using LostWoods;
using LostWoods.Net.Crypto;
using UnityEngine;
using UnityEngine.Networking;

namespace LostWoods.Net.Client
{
    public sealed class DispatchResult
    {
        public byte[] DispatchKey;     // 推导出的 4096 字节 ec2b XorKey
        public byte[] ClientSecretBlob; // 原始 5172 字节 ec2b blob(留着调试/复用)
        public string GateIp;
        public ushort GatePort;
        public string Error;           // 成功时为 null

        public bool Ok => Error == null;
    }

    public static class DispatchHttp
    {
        // 5 个加密 key + 1 个签名 key 都放在 Assets/StreamingAssets/Keys/*.txt 下。
        private const string SignKeyPath = "Keys/region_sign_key.txt";

        /// <summary>
        /// 一个 coroutine,打 dispatch HTTP 接口并返回 DispatchResult。
        /// regionListUrl: query_region_list 的完整 URL,不带参数(例如
        ///   "http://192.168.199.233:8080/query_region_list")。客户端这里不会再追加任何参数 —
        ///   要传参数请直接拼到字符串里。
        /// clientVersion: 在第 2 步原样作为 ?version= 查询参数传出去(例如 "LostWoodsDev3.2.0")。
        /// keyId: 对应 StreamingAssets/Keys 下的 region_enc_key_{keyId}.txt,通常是 "5"。
        /// 第 2 步的 URL 取自第 1 步响应里第一个 region 的 DispatchUrl,跟真实原神客户端流程一致。
        /// </summary>
        public static IEnumerator Fetch(string regionListUrl, string clientVersion, string keyId, Action<DispatchResult> onDone)
        {
            var result = new DispatchResult();
            if (string.IsNullOrEmpty(regionListUrl)){ result.Error = "regionListUrl is empty"; onDone?.Invoke(result); yield break; }
            if (string.IsNullOrEmpty(clientVersion)){ result.Error = "clientVersion is empty"; onDone?.Invoke(result); yield break; }
            if (string.IsNullOrEmpty(keyId))        { result.Error = "keyId is empty"; onDone?.Invoke(result); yield break; }

            // 第 1 步 — query_region_list: 拉取服务端下发的 region 列表,选一个 region 出来,
            // 复用它的 DispatchUrl 作为第 2 步的地址。
            Debug.Log($"[Dispatch] GET {regionListUrl}");
            string regionListBase64 = null;
            yield return HttpGetString(regionListUrl, (body, err) =>
            {
                if (err != null) result.Error = $"query_region_list: {err}";
                else regionListBase64 = (body ?? "").Trim();
            });
            if (result.Error != null) { onDone?.Invoke(result); yield break; }

            Proto.QueryRegionListHttpRsp regionList;
            try
            {
                byte[] rlBytes = Convert.FromBase64String(regionListBase64);
                regionList = Proto.QueryRegionListHttpRsp.Parser.ParseFrom(rlBytes);
            }
            catch (Exception e)
            {
                result.Error = $"parse QueryRegionListHttpRsp: {e.Message}";
                onDone?.Invoke(result); yield break;
            }
            if (regionList.RegionList == null || regionList.RegionList.Count == 0)
            {
                result.Error = "query_region_list returned empty RegionList";
                onDone?.Invoke(result); yield break;
            }
            var region = regionList.RegionList[0];
            string curRegionBaseUrl = region.DispatchUrl ?? "";
            if (string.IsNullOrEmpty(curRegionBaseUrl))
            {
                result.Error = $"region '{region.Name}' has empty DispatchUrl";
                onDone?.Invoke(result); yield break;
            }
            Debug.Log($"[Dispatch] query_region_list OK — {regionList.RegionList.Count} region(s), selected '{region.Name}' ({region.Title}) → {curRegionBaseUrl}");

            // 第 2 步 — 用服务端下发的 URL 调 query_cur_region。追加 ?version= 和 key_id=
            // (如果下发的 URL 本身已带 query string,改用 &)。
            string sep = curRegionBaseUrl.IndexOf('?') >= 0 ? "&" : "?";
            string curRegionUrl = curRegionBaseUrl + sep
                + "version=" + UnityWebRequest.EscapeURL(clientVersion)
                + "&key_id=" + UnityWebRequest.EscapeURL(keyId);
            Debug.Log($"[Dispatch] GET {curRegionUrl}");
            string curRegionJson = null;
            yield return HttpGetString(curRegionUrl, (body, err) =>
            {
                if (err != null) result.Error = $"query_cur_region: {err}";
                else curRegionJson = body;
            });
            if (result.Error != null) { onDone?.Invoke(result); yield break; }

            // 解析 {content, sign}。JsonUtility 需要一个 [Serializable] 结构,这里就近声明一个。
            QueryCurRegionRspJson rsp;
            try { rsp = JsonUtility.FromJson<QueryCurRegionRspJson>(curRegionJson); }
            catch (Exception e)
            {
                result.Error = $"parse query_cur_region JSON: {e.Message}";
                onDone?.Invoke(result); yield break;
            }
            if (rsp == null || string.IsNullOrEmpty(rsp.content))
            {
                result.Error = "query_cur_region JSON missing content";
                onDone?.Invoke(result); yield break;
            }

            // 异步加载跟我们发出去的 key_id 对应的私钥(yield 不能放在 try/catch 里)。
            string encKeyPath = "Keys/region_enc_key_" + keyId + ".txt";
            string encPemText = null, encKeyErr = null;
            yield return StreamingAssetsLoader.LoadText(encKeyPath, (t, e) => { encPemText = t; encKeyErr = e; });
            if (encKeyErr != null)
            {
                result.Error = $"load StreamingAssets/{encKeyPath}: {encKeyErr}";
                onDone?.Invoke(result); yield break;
            }

            // 签名 key 可选 — 参考的 robot 实现根本没做签名校验。
            // 我们尽量加载,这样能拒绝被篡改的响应,但 sign key 缺失/读不到也不致命。
            string signPemText = null;
            if (!string.IsNullOrEmpty(rsp.sign))
            {
                yield return StreamingAssetsLoader.LoadText(SignKeyPath, (t, e) =>
                {
                    if (e != null) Debug.LogWarning($"[Dispatch] sign key load failed: {e}");
                    else signPemText = t;
                });
            }

            byte[] regionCurrData;
            try
            {
                byte[] encryptedRegionInfo = Convert.FromBase64String(rsp.content);
                using (var rsa = RsaPkcs1.LoadPrivateKeyFromPem(encPemText))
                {
                    regionCurrData = RsaPkcs1.DecryptChunked(rsa, encryptedRegionInfo);
                }

                if (signPemText != null)
                {
                    byte[] sigBytes = Convert.FromBase64String(rsp.sign);
                    using (var signRsa = RsaPkcs1.LoadPrivateKeyFromPem(signPemText))
                    {
                        if (!RsaPkcs1.VerifySha256(signRsa, regionCurrData, sigBytes))
                            Debug.LogWarning("[Dispatch] QueryCurRegion sign verification FAILED — proceeding anyway");
                        else
                            Debug.Log("[Dispatch] QueryCurRegion sign verified");
                    }
                }
            }
            catch (Exception e)
            {
                result.Error = $"decrypt QueryCurrRegionHttpRsp: {e.Message}";
                onDone?.Invoke(result); yield break;
            }

            Proto.QueryCurrRegionHttpRsp regionCurr;
            try { regionCurr = Proto.QueryCurrRegionHttpRsp.Parser.ParseFrom(regionCurrData); }
            catch (Exception e)
            {
                result.Error = $"parse QueryCurrRegionHttpRsp: {e.Message}";
                onDone?.Invoke(result); yield break;
            }

            if (regionCurr.RegionInfo == null)
            {
                result.Error = $"query_cur_region RegionInfo is null (retcode={regionCurr.Retcode}, msg='{regionCurr.Msg}')";
                onDone?.Invoke(result); yield break;
            }

            byte[] ec2bBlob = regionCurr.ClientSecretKey?.ToByteArray();
            if (ec2bBlob == null || ec2bBlob.Length == 0)
            {
                result.Error = "query_cur_region ClientSecretKey empty";
                onDone?.Invoke(result); yield break;
            }

            try
            {
                var ec2b = Ec2b.Load(ec2bBlob);
                result.DispatchKey      = ec2b.XorKey;
                result.ClientSecretBlob = ec2bBlob;
            }
            catch (Exception e)
            {
                result.Error = $"Ec2b.Load: {e.Message}";
                onDone?.Invoke(result); yield break;
            }

            result.GateIp   = regionCurr.RegionInfo.GateserverIp;
            result.GatePort = (ushort)regionCurr.RegionInfo.GateserverPort;
            Debug.Log($"[Dispatch] gate = {result.GateIp}:{result.GatePort}, ec2b xorKey {result.DispatchKey.Length}B");
            onDone?.Invoke(result);
        }

        // ---------- 辅助方法 ----------

        private static IEnumerator HttpGetString(string url, Action<string, string> onDone)
        {
            using (var req = UnityWebRequest.Get(url))
            {
                req.timeout = 10;
                yield return req.SendWebRequest();
#if UNITY_2020_1_OR_NEWER
                bool failed = req.result != UnityWebRequest.Result.Success;
#else
                bool failed = req.isHttpError || req.isNetworkError;
#endif
                if (failed)
                {
                    onDone(null, req.error ?? $"http status {req.responseCode}");
                    yield break;
                }
                byte[] raw = req.downloadHandler?.data;
                string body = raw != null && raw.Length > 0
                    ? Encoding.UTF8.GetString(raw)
                    : (req.downloadHandler?.text ?? "");
                onDone(body, null);
            }
        }

        [Serializable]
        private class QueryCurRegionRspJson
        {
            public string content;
            public string sign;
        }
    }
}
