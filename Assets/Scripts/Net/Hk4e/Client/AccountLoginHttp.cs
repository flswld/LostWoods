// Account-password login handshake for hk4e-go.
//
// Mirrors robot/login/http_login.go AccountLogin() but performs the password RSA encrypt that the
// robot reference intentionally skips (robot exploits the server's "@@" fallback mode). Two steps:
//   1) POST {loginSdkUrl}/hk4e_global/mdk/shield/api/login
//        body    = {"account":<username>, "password":<base64(RSA-PKCS1(password))>, "is_crypto":true}
//        answer  = LoginResult { retcode, message, data.account.{ uid, token, email } }
//   2) POST {loginSdkUrl}/hk4e_global/combo/granter/login/v2/login
//        body    = {"app_id":4, "channel_id":1, "data":"{uid,token,guest:false}"}
//        answer  = ComboTokenRsp { retcode, message, data.{ combo_id, combo_token, open_id } }
//
// The combo token carried back from step 2 (plus the uid as a string → AccountUid/openId) is what
// the gate login packet expects — hk4e-go gate validates combo_token against the sdk account's
// ComboToken field (see hk4e-go/gate/net/session.go). Never send the step-1 token to gate.
//
// Password encryption notes:
//   * account_password_key.pem is 1024-bit RSA, PKCS#1 format → keySize/8 − 11 = 117 byte plaintext cap.
//   * Passwords are bounded by the server to 8-20 chars, well under the cap. No chunking needed.
//   * Ciphertext is 128 B, base64-encoded before putting it in JSON.
using System;
using System.Collections;
using System.Security.Cryptography;
using System.Text;
using LostWoods.Net.Hk4e.Crypto;
using UnityEngine;
using UnityEngine.Networking;

namespace LostWoods.Net.Hk4e.Client
{
    public sealed class AccountLoginResult
    {
        /// <summary>Numeric account id as a string (server calls this "uid" but it's the sdk account id, reused as openId).</summary>
        public string AccountUid;
        /// <summary>Short-lived account token from step 1 — kept only for debug; gate never sees this.</summary>
        public string AccountToken;
        /// <summary>Long-lived combo token from step 2 — this is what gets sent to gate.</summary>
        public string ComboToken;
        public string Error;

        public bool Ok => Error == null;
    }

    public static class AccountLoginHttp
    {
        private const string PwdKeyResource = "Hk4e/Keys/account_password_key";
        private const string ApiLoginPath   = "/hk4e_global/mdk/shield/api/login";
        private const string V2LoginPath    = "/hk4e_global/combo/granter/login/v2/login";
        private const int    AppId          = 4;
        private const int    ChannelId      = 1;

        /// <summary>
        /// Coroutine that runs apiLogin (password RSA encrypt) → v2Login (combo token exchange).
        /// loginSdkUrl: base URL without trailing slash, e.g. "http://192.168.111.233:8080". The hk4e_global
        ///   path prefix and per-endpoint suffix are appended inside this helper.
        /// </summary>
        public static IEnumerator Login(string loginSdkUrl, string account, string password, Action<AccountLoginResult> onDone)
        {
            var result = new AccountLoginResult();
            if (string.IsNullOrEmpty(loginSdkUrl)) { result.Error = "loginSdkUrl is empty"; onDone?.Invoke(result); yield break; }
            if (string.IsNullOrEmpty(account))     { result.Error = "account is empty";     onDone?.Invoke(result); yield break; }
            if (string.IsNullOrEmpty(password))    { result.Error = "password is empty";    onDone?.Invoke(result); yield break; }

            // ---- Step 0: RSA-encrypt the password -----------------------------------------
            string encPasswordB64;
            try
            {
                var pemAsset = Resources.Load<TextAsset>(PwdKeyResource);
                if (pemAsset == null)
                    throw new System.IO.FileNotFoundException($"Resources/{PwdKeyResource}.txt missing in build");
                using (var rsa = RsaPkcs1.LoadPrivateKeyFromPem(pemAsset.text))
                {
                    byte[] pwdBytes  = Encoding.UTF8.GetBytes(password);
                    byte[] encBytes  = RsaPkcs1.EncryptPkcs1(rsa, pwdBytes);
                    encPasswordB64   = Convert.ToBase64String(encBytes);
                }
            }
            catch (Exception e)
            {
                result.Error = $"encrypt password: {e.Message}";
                onDone?.Invoke(result); yield break;
            }

            // ---- Step 1: apiLogin ---------------------------------------------------------
            string apiLoginUrl  = loginSdkUrl.TrimEnd('/') + ApiLoginPath;
            string apiLoginBody = JsonUtility.ToJson(new LoginAccountRequestJson {
                account   = account,
                password  = encPasswordB64,
                is_crypto = true,
            });
            Debug.Log($"[AccountLogin] POST {apiLoginUrl} account={account}");
            string apiLoginJson = null;
            yield return HttpPostJson(apiLoginUrl, apiLoginBody, (body, err) =>
            {
                if (err != null) result.Error = $"apiLogin: {err}";
                else apiLoginJson = body;
            });
            if (result.Error != null) { onDone?.Invoke(result); yield break; }

            LoginResult loginResult;
            try { loginResult = JsonUtility.FromJson<LoginResult>(apiLoginJson); }
            catch (Exception e)
            {
                result.Error = $"parse LoginResult JSON: {e.Message}";
                onDone?.Invoke(result); yield break;
            }
            if (loginResult == null)
            {
                result.Error = "apiLogin returned null";
                onDone?.Invoke(result); yield break;
            }
            if (loginResult.retcode != 0)
            {
                result.Error = $"apiLogin retcode={loginResult.retcode} msg='{loginResult.message}'";
                onDone?.Invoke(result); yield break;
            }
            if (loginResult.data == null || loginResult.data.account == null
                || string.IsNullOrEmpty(loginResult.data.account.uid)
                || string.IsNullOrEmpty(loginResult.data.account.token))
            {
                result.Error = "apiLogin missing uid/token";
                onDone?.Invoke(result); yield break;
            }
            result.AccountUid   = loginResult.data.account.uid;
            result.AccountToken = loginResult.data.account.token;
            Debug.Log($"[AccountLogin] apiLogin OK uid={result.AccountUid}");

            // ---- Step 2: v2Login (combo token exchange) ----------------------------------
            string v2LoginUrl = loginSdkUrl.TrimEnd('/') + V2LoginPath;
            // The inner "data" field is a JSON string — we serialize it explicitly, not nested.
            string loginTokenDataJson = JsonUtility.ToJson(new LoginTokenData {
                uid   = result.AccountUid,
                token = result.AccountToken,
                guest = false,
            });
            string v2LoginBody = JsonUtility.ToJson(new ComboTokenReq {
                app_id     = AppId,
                channel_id = ChannelId,
                data       = loginTokenDataJson,
                device     = "",
                sign       = "",
            });
            Debug.Log($"[AccountLogin] POST {v2LoginUrl}");
            string v2LoginJson = null;
            yield return HttpPostJson(v2LoginUrl, v2LoginBody, (body, err) =>
            {
                if (err != null) result.Error = $"v2Login: {err}";
                else v2LoginJson = body;
            });
            if (result.Error != null) { onDone?.Invoke(result); yield break; }

            ComboTokenRsp comboRsp;
            try { comboRsp = JsonUtility.FromJson<ComboTokenRsp>(v2LoginJson); }
            catch (Exception e)
            {
                result.Error = $"parse ComboTokenRsp JSON: {e.Message}";
                onDone?.Invoke(result); yield break;
            }
            if (comboRsp == null)
            {
                result.Error = "v2Login returned null";
                onDone?.Invoke(result); yield break;
            }
            if (comboRsp.retcode != 0)
            {
                result.Error = $"v2Login retcode={comboRsp.retcode} msg='{comboRsp.message}'";
                onDone?.Invoke(result); yield break;
            }
            if (comboRsp.data == null || string.IsNullOrEmpty(comboRsp.data.combo_token))
            {
                result.Error = "v2Login missing combo_token";
                onDone?.Invoke(result); yield break;
            }
            result.ComboToken = comboRsp.data.combo_token;
            Debug.Log($"[AccountLogin] v2Login OK combo_token len={result.ComboToken.Length}");
            onDone?.Invoke(result);
        }

        // ---------- helpers ----------

        private static IEnumerator HttpPostJson(string url, string json, Action<string, string> onDone)
        {
            byte[] bodyBytes = Encoding.UTF8.GetBytes(json ?? "");
            // UnityWebRequest.Post(string, string) url-encodes the body in older flows — use the raw
            // constructor + uploadHandler so the JSON hits the wire verbatim.
            using (var req = new UnityWebRequest(url, UnityWebRequest.kHttpVerbPOST))
            {
                req.uploadHandler   = new UploadHandlerRaw(bodyBytes) { contentType = "application/json" };
                req.downloadHandler = new DownloadHandlerBuffer();
                req.timeout         = 10;
                req.SetRequestHeader("Content-Type", "application/json");
                req.SetRequestHeader("Accept", "application/json");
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

        // ---------- JSON DTOs ----------
        // JsonUtility can't map snake_case → PascalCase, so we mirror the server struct names
        // verbatim and keep fields public (required by JsonUtility). Disable the "lower_case" warning.
#pragma warning disable IDE1006
        [Serializable]
        private class LoginAccountRequestJson
        {
            public string account;
            public string password;
            public bool   is_crypto;
        }

        [Serializable]
        private class LoginResult
        {
            public string     message;
            public int        retcode;
            public VerifyData data;
        }

        [Serializable]
        private class VerifyData
        {
            public VerifyAccountData account;
        }

        [Serializable]
        private class VerifyAccountData
        {
            public string uid;
            public string token;
            public string email;
        }

        [Serializable]
        private class LoginTokenData
        {
            public string uid;
            public string token;
            public bool   guest;
        }

        [Serializable]
        private class ComboTokenReq
        {
            public int    app_id;
            public int    channel_id;
            public string data;
            public string device;
            public string sign;
        }

        [Serializable]
        private class ComboTokenRsp
        {
            public string    message;
            public int       retcode;
            public LoginData data;
        }

        [Serializable]
        private class LoginData
        {
            public string combo_id;
            public string combo_token;
            public string open_id;
        }
#pragma warning restore IDE1006
    }
}
