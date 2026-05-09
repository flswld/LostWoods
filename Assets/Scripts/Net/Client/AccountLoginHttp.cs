// lost-woods-go 的账号密码登录握手。
//
// 对应 robot/login/http_login.go AccountLogin(),但执行了 robot 参考实现刻意跳过的密码 RSA 加密
// (robot 利用服务端的 "@@" 兜底模式)。两步:
//   1) POST {loginSdkUrl}/hk4e_global/mdk/shield/api/login
//        body    = {"account":<username>, "password":<base64(RSA-PKCS1(password))>, "is_crypto":true}
//        answer  = LoginResult { retcode, message, data.account.{ uid, token, email } }
//   2) POST {loginSdkUrl}/hk4e_global/combo/granter/login/v2/login
//        body    = {"app_id":4, "channel_id":1, "data":"{uid,token,guest:false}"}
//        answer  = ComboTokenRsp { retcode, message, data.{ combo_id, combo_token, open_id } }
//
// 第 2 步回来的 combo token(加上 uid 字符串 → AccountUid/openId)就是 gate 登录包要的内容 —
// lost-woods-go gate 会用 combo_token 跟 sdk 账户的 ComboToken 字段比对(见 lost-woods-go/gate/net/session.go)。
// 第 1 步那个 token 永远不要发给 gate。
//
// 密码加密说明:
//   * account_password_key.pem 是 1024 位 RSA,PKCS#1 格式 → 明文上限 keySize/8 − 11 = 117 字节。
//   * 密码长度服务端限制在 8-20 之间,远低于上限,无需分块。
//   * 密文 128 字节,base64 编码后写进 JSON。
using System;
using System.Collections;
using System.Security.Cryptography;
using System.Text;
using LostWoods;
using LostWoods.Net.Crypto;
using UnityEngine;
using UnityEngine.Networking;

namespace LostWoods.Net.Client
{
    public sealed class AccountLoginResult
    {
        /// <summary>账号数字 id 的字符串形式(服务端叫 "uid",其实是 sdk 账户 id,同时复用为 openId)。</summary>
        public string AccountUid;
        /// <summary>第 1 步拿到的短期账号 token — 仅留作调试,绝不发给 gate。</summary>
        public string AccountToken;
        /// <summary>第 2 步拿到的长期 combo token — 这才是要发给 gate 的。</summary>
        public string ComboToken;
        public string Error;

        public bool Ok => Error == null;
    }

    public static class AccountLoginHttp
    {
        private const string PwdKeyPath     = "Keys/account_password_key.txt";
        private const string ApiLoginPath   = "/hk4e_global/mdk/shield/api/login";
        private const string V2LoginPath    = "/hk4e_global/combo/granter/login/v2/login";
        private const int    AppId          = 4;
        private const int    ChannelId      = 1;

        /// <summary>
        /// 一个 coroutine,跑 apiLogin(密码 RSA 加密)→ v2Login(换取 combo token)。
        /// loginSdkUrl: 不带尾斜杠的基址,例如 "http://192.168.111.222:8080"。hk4e_global 路径
        ///   前缀和每个 endpoint 的后缀都在内部追加。
        /// </summary>
        public static IEnumerator Login(string loginSdkUrl, string account, string password, Action<AccountLoginResult> onDone)
        {
            var result = new AccountLoginResult();
            if (string.IsNullOrEmpty(loginSdkUrl)) { result.Error = "loginSdkUrl is empty"; onDone?.Invoke(result); yield break; }
            if (string.IsNullOrEmpty(account))     { result.Error = "account is empty";     onDone?.Invoke(result); yield break; }
            if (string.IsNullOrEmpty(password))    { result.Error = "password is empty";    onDone?.Invoke(result); yield break; }

            // ---- 第 0 步: 用 RSA 加密密码 -----------------------------------------
            string pwdPemText = null, pwdKeyErr = null;
            yield return StreamingAssetsLoader.LoadText(PwdKeyPath, (t, e) => { pwdPemText = t; pwdKeyErr = e; });
            if (pwdKeyErr != null)
            {
                result.Error = $"load StreamingAssets/{PwdKeyPath}: {pwdKeyErr}";
                onDone?.Invoke(result); yield break;
            }

            string encPasswordB64;
            try
            {
                using (var rsa = RsaPkcs1.LoadPrivateKeyFromPem(pwdPemText))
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

            // ---- 第 1 步: apiLogin ---------------------------------------------------------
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

            // ---- 第 2 步: v2Login (换取 combo token) ----------------------------------
            string v2LoginUrl = loginSdkUrl.TrimEnd('/') + V2LoginPath;
            // 内层 "data" 字段是个 JSON 字符串 — 我们显式序列化,不嵌套。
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

        // ---------- 辅助方法 ----------

        private static IEnumerator HttpPostJson(string url, string json, Action<string, string> onDone)
        {
            byte[] bodyBytes = Encoding.UTF8.GetBytes(json ?? "");
            // 老版本的 UnityWebRequest.Post(string, string) 会对 body 做 url-encode — 这里改用原始
            // 构造函数 + uploadHandler,让 JSON 原封不动地发出去。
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

        // ---------- JSON DTO ----------
        // JsonUtility 不会做 snake_case → PascalCase 的映射,所以这里照抄服务端 struct 字段名,
        // 字段必须 public(JsonUtility 要求)。屏蔽 "lower_case" 命名警告。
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
