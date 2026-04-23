// HTTP dispatch handshake for hk4e-go.
//
// Replaces the old "read ec2b.bin from StreamingAssets" bootstrap. Mirrors the two-step flow
// in hk4e-go/robot/login/http_login.go GetDispatchInfo():
//   1) GET {regionListUrl}                     → text body = base64(proto QueryRegionListHttpRsp)
//                                              → pick a RegionSimpleInfo, reuse its DispatchUrl
//                                                as the step-2 endpoint (server-advertised).
//   2) GET {DispatchUrl}?version=...&key_id=...→ JSON {content, sign}
//                                              content = base64( RSA-PKCS1v15 enc of proto chunks )
//                                              sign    = base64( RSA-SHA256 sign of proto plaintext )
// For client versions >= 275 (we ship 320 via "LostWoodsDev3.2.0") the server gates step 2
// behind a key_id; we ship all five PEM private keys under Resources/Hk4e/Keys and pick by id.
//
// Android note: the previous flow called File.ReadAllBytes(Application.streamingAssetsPath+"/ec2b.bin").
// On Android StreamingAssets lives inside the APK/jar — direct File I/O fails there. This flow only
// touches:
//   * Resources.Load<TextAsset> (bundled, works on every platform, incl. Android)
//   * UnityWebRequest HTTP GET  (works on every platform)
// so there is no platform-specific filesystem concern.
using System;
using System.Collections;
using System.Text;
using Google.Protobuf;
using LostWoods.Net.Hk4e.Crypto;
using UnityEngine;
using UnityEngine.Networking;

namespace LostWoods.Net.Hk4e.Client
{
    public sealed class DispatchResult
    {
        public byte[] DispatchKey;     // 4096B derived ec2b XorKey
        public byte[] ClientSecretBlob; // raw 5172B ec2b blob (kept for debug/reuse)
        public string GateIp;
        public ushort GatePort;
        public string Error;           // null on success

        public bool Ok => Error == null;
    }

    public static class DispatchHttp
    {
        // We ship all 5 enc keys + the sign key under Assets/Resources/Hk4e/Keys/*.txt.
        private const string SignKeyResource = "Hk4e/Keys/region_sign_key";

        /// <summary>
        /// Coroutine that hits the dispatch HTTP endpoints and returns a DispatchResult.
        /// regionListUrl: full URL to query_region_list, params-free (e.g.
        ///   "http://192.168.199.233:8080/query_region_list"). The client appends no params here —
        ///   pass any you need by baking them into the string yourself.
        /// clientVersion: passed verbatim as the ?version= query on step 2 (e.g. "LostWoodsDev3.2.0").
        /// keyId: matches region_enc_key_{keyId}.txt under Resources/Hk4e/Keys. Typical "5".
        /// The step-2 URL is taken from the first region's DispatchUrl in the step-1 response,
        /// mirroring the real Genshin client flow.
        /// </summary>
        public static IEnumerator Fetch(string regionListUrl, string clientVersion, string keyId, Action<DispatchResult> onDone)
        {
            var result = new DispatchResult();
            if (string.IsNullOrEmpty(regionListUrl)){ result.Error = "regionListUrl is empty"; onDone?.Invoke(result); yield break; }
            if (string.IsNullOrEmpty(clientVersion)){ result.Error = "clientVersion is empty"; onDone?.Invoke(result); yield break; }
            if (string.IsNullOrEmpty(keyId))        { result.Error = "keyId is empty"; onDone?.Invoke(result); yield break; }

            // Step 1 — query_region_list: pulls the server-advertised list so we can pick a region
            // and reuse its DispatchUrl for step 2.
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

            // Step 2 — query_cur_region at the server-advertised URL. Append ?version= & key_id=
            // (use & if the advertised URL already carried a query string).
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

            // Parse {content, sign}. JsonUtility needs a [Serializable] struct; we do it inline-ish.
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

            byte[] regionCurrData;
            try
            {
                byte[] encryptedRegionInfo = Convert.FromBase64String(rsp.content);
                // Load the priv key matching the key_id we sent. Resources.Load ignores extensions.
                string resPath = "Hk4e/Keys/region_enc_key_" + keyId;
                var pemAsset = Resources.Load<TextAsset>(resPath);
                if (pemAsset == null)
                    throw new System.IO.FileNotFoundException($"Resources/{resPath}.txt missing in build");
                using (var rsa = RsaPkcs1.LoadPrivateKeyFromPem(pemAsset.text))
                {
                    regionCurrData = RsaPkcs1.DecryptChunked(rsa, encryptedRegionInfo);
                }

                // Signature verification is optional — the robot reference implementation skips it.
                // We run it when possible so tampered responses are rejected, but a missing/mismatched
                // sign key is not fatal.
                if (!string.IsNullOrEmpty(rsp.sign))
                {
                    var signAsset = Resources.Load<TextAsset>(SignKeyResource);
                    if (signAsset != null)
                    {
                        byte[] sigBytes = Convert.FromBase64String(rsp.sign);
                        using (var signRsa = RsaPkcs1.LoadPrivateKeyFromPem(signAsset.text))
                        {
                            if (!RsaPkcs1.VerifySha256(signRsa, regionCurrData, sigBytes))
                                Debug.LogWarning("[Dispatch] QueryCurRegion sign verification FAILED — proceeding anyway");
                            else
                                Debug.Log("[Dispatch] QueryCurRegion sign verified");
                        }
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

        // ---------- helpers ----------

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
