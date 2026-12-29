using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;

namespace MdeDeviceOffboarder
{
    public sealed class AuthException : Exception
    {
        public AuthException(string message) : base(message)
        {
        }
    }

    public sealed class AuthSession
    {
        public string Upn;
        public string DisplayName;
        public string TenantId;
        public string AuthMethod;
        public bool IsDemo;
    }

    public sealed class DeviceCodeFlowInfo
    {
        public string DeviceCode;
        public string UserCode;
        public string VerificationUri;
        public int ExpiresIn;
        public int Interval;
        public string Message;
    }

    internal sealed class PersistedTokenState
    {
        public string RefreshToken;
        public string Upn;
        public string DisplayName;
        public string TenantId;
        public string Authority;
    }

    internal sealed class CachedAccessToken
    {
        public string AccessToken;
        public DateTime ExpiresUtc;
    }

    public static class PkceHelper
    {
        public static string Base64UrlEncode(byte[] bytes)
        {
            return Convert.ToBase64String(bytes)
                .TrimEnd('=')
                .Replace('+', '-')
                .Replace('/', '_');
        }

        public static string GenerateCodeVerifier()
        {
            byte[] buf = new byte[32];
            using (RNGCryptoServiceProvider rng = new RNGCryptoServiceProvider())
            {
                rng.GetBytes(buf);
            }
            return Base64UrlEncode(buf);
        }

        public static string ComputeS256Challenge(string codeVerifier)
        {
            using (SHA256Managed sha = new SHA256Managed())
            {
                byte[] hash = sha.ComputeHash(Encoding.ASCII.GetBytes(codeVerifier));
                return Base64UrlEncode(hash);
            }
        }
    }

    public sealed class OAuthManager
    {
        private readonly string _clientId;
        private readonly string _tenantId;
        private readonly CloudProfile _profile;
        private readonly bool _useDefaultMdeScope;
        private readonly string _cachePath;
        private readonly HttpClient _http;
        private readonly JavaScriptSerializer _json;

        private string _refreshToken;
        private AuthSession _session;
        private readonly Dictionary<string, CachedAccessToken> _accessTokens;

        public OAuthManager(
            string clientId,
            string tenantId,
            CloudProfile profile,
            bool useDefaultMdeScope,
            string cachePath,
            HttpMessageHandler handler)
        {
            _clientId = (clientId ?? "").Trim();
            _tenantId = string.IsNullOrWhiteSpace(tenantId) ? "organizations" : tenantId.Trim();
            _profile = profile ?? CloudProfiles.All["Commercial (Global)"];
            _useDefaultMdeScope = useDefaultMdeScope;
            _cachePath = string.IsNullOrEmpty(cachePath)
                ? Path.Combine(AppSettings.GetAppDataDir(), "native_token_cache.dpapi")
                : cachePath;
            _http = handler != null ? new HttpClient(handler) : new HttpClient();
            _http.Timeout = TimeSpan.FromSeconds(45);
            _json = new JavaScriptSerializer();
            _json.MaxJsonLength = int.MaxValue;
            _accessTokens = new Dictionary<string, CachedAccessToken>(StringComparer.OrdinalIgnoreCase);
        }

        public OAuthManager(
            string clientId,
            string tenantId,
            CloudProfile profile,
            bool useDefaultMdeScope)
            : this(clientId, tenantId, profile, useDefaultMdeScope, null, null)
        {
        }

        public string Authority
        {
            get
            {
                return string.Format("{0}/{1}", _profile.AuthorityHost.TrimEnd('/'), _tenantId);
            }
        }

        public AuthSession Session
        {
            get { return _session; }
        }

        public static List<string> BuildMdeScopes(CloudProfile profile, bool useDefaultScope)
        {
            string baseUri = profile.MdeScopeBase.TrimEnd('/');
            List<string> scopes = new List<string>();
            if (useDefaultScope)
            {
                scopes.Add(baseUri + "/.default");
            }
            else
            {
                scopes.Add(baseUri + "/Machine.ReadWrite");
                scopes.Add(baseUri + "/Machine.Offboard");
            }
            return scopes;
        }

        public static List<string> BuildGraphScopes(CloudProfile profile, bool needIntune, bool needEntra)
        {
            string baseUri = profile.GraphScopeBase.TrimEnd('/');
            List<string> scopes = new List<string>();
            if (needIntune)
            {
                scopes.Add(baseUri + "/DeviceManagementManagedDevices.ReadWrite.All");
            }
            if (needEntra)
            {
                scopes.Add(baseUri + "/Directory.AccessAsUser.All");
            }
            if (scopes.Count == 0)
            {
                scopes.Add(baseUri + "/User.Read");
            }
            return scopes;
        }

        public static string BuildOidcScopeString(IEnumerable<string> resourceScopes)
        {
            List<string> all = new List<string>();
            all.Add("offline_access");
            all.Add("openid");
            all.Add("profile");
            if (resourceScopes != null)
            {
                foreach (string s in resourceScopes)
                {
                    if (!string.IsNullOrWhiteSpace(s) && !all.Contains(s))
                    {
                        all.Add(s);
                    }
                }
            }
            return string.Join(" ", all.ToArray());
        }

        private void RequireClientId()
        {
            if (string.IsNullOrWhiteSpace(_clientId))
            {
                throw new AuthException(
                    "App Client ID is required. Register a public client app in Entra ID " +
                    "(see 'Entra Setup Guide') or click 'Try Demo Mode'.");
            }
        }

        public async Task<AuthSession> TryRestoreSessionAsync(CancellationToken ct)
        {
            if (string.IsNullOrWhiteSpace(_clientId))
            {
                return null;
            }
            PersistedTokenState state = LoadDpapiState(_cachePath);
            if (state == null || string.IsNullOrWhiteSpace(state.RefreshToken))
            {
                return null;
            }
            if (!string.Equals(state.Authority ?? "", Authority, StringComparison.OrdinalIgnoreCase))
            {
                return null;
            }
            _refreshToken = state.RefreshToken;
            try
            {
                string mdeScopeStr = BuildOidcScopeString(BuildMdeScopes(_profile, _useDefaultMdeScope));
                Dictionary<string, object> tokenResp = await ExchangeRefreshTokenAsync(_refreshToken, mdeScopeStr, ct);
                UpdateTokensFromResponse("mde", tokenResp, "Cached Session", state.Upn, state.DisplayName, state.TenantId);
                return _session;
            }
            catch
            {
                _refreshToken = null;
                return null;
            }
        }

        public async Task<AuthSession> SignInInteractiveAsync(bool needIntune, bool needEntra, CancellationToken ct)
        {
            RequireClientId();
            List<string> mdeScopes = BuildMdeScopes(_profile, _useDefaultMdeScope);
            List<string> authScopes = new List<string>(mdeScopes);
            if (needIntune || needEntra)
            {
                authScopes.AddRange(BuildGraphScopes(_profile, needIntune, needEntra));
            }

            string codeVerifier = PkceHelper.GenerateCodeVerifier();
            string codeChallenge = PkceHelper.ComputeS256Challenge(codeVerifier);
            string stateNonce = PkceHelper.Base64UrlEncode(Guid.NewGuid().ToByteArray());

            TcpListener ipv4 = new TcpListener(IPAddress.Loopback, 0);
            TcpListener ipv6 = null;
            try
            {
                ipv4.Start();
                int port = ((IPEndPoint)ipv4.LocalEndpoint).Port;
                try
                {
                    ipv6 = new TcpListener(IPAddress.IPv6Loopback, port);
                    ipv6.Start();
                }
                catch
                {
                    ipv6 = null;
                }

                string redirectUri = string.Format("http://localhost:{0}", port);
                string authUrl = string.Format(
                    "{0}/oauth2/v2.0/authorize?client_id={1}&response_type=code&redirect_uri={2}&response_mode=query&scope={3}&state={4}&code_challenge={5}&code_challenge_method=S256&prompt=select_account",
                    Authority,
                    Uri.EscapeDataString(_clientId),
                    Uri.EscapeDataString(redirectUri),
                    Uri.EscapeDataString(BuildOidcScopeString(authScopes)),
                    Uri.EscapeDataString(stateNonce),
                    Uri.EscapeDataString(codeChallenge));

                Process.Start(new ProcessStartInfo(authUrl) { UseShellExecute = true });

                string query = await AcceptLoopbackCallbackAsync(ipv4, ipv6, ct);
                Dictionary<string, string> queryParams = ParseQueryString(query);

                string err;
                if (queryParams.TryGetValue("error", out err) && !string.IsNullOrEmpty(err))
                {
                    string errDesc;
                    queryParams.TryGetValue("error_description", out errDesc);
                    throw new AuthException(string.Format("Entra sign-in error ({0}): {1}", err, errDesc ?? ""));
                }

                string returnedState;
                queryParams.TryGetValue("state", out returnedState);
                if (!string.Equals(returnedState, stateNonce, StringComparison.Ordinal))
                {
                    throw new AuthException("OAuth state validation failed on loopback callback.");
                }

                string code;
                if (!queryParams.TryGetValue("code", out code) || string.IsNullOrWhiteSpace(code))
                {
                    throw new AuthException("Authorization code was not returned by Entra ID.");
                }

                // Token exchange MUST request ONLY MDE scopes (never mix MDE + Graph in /token)
                Dictionary<string, string> form = new Dictionary<string, string>();
                form["client_id"] = _clientId;
                form["grant_type"] = "authorization_code";
                form["code"] = code;
                form["redirect_uri"] = redirectUri;
                form["code_verifier"] = codeVerifier;
                form["scope"] = BuildOidcScopeString(mdeScopes);

                Dictionary<string, object> tokenResp = await PostTokenEndpointAsync(form, ct);
                UpdateTokensFromResponse("mde", tokenResp, "Interactive Browser", null, null, null);
                return _session;
            }
            finally
            {
                try { ipv4.Stop(); } catch { }
                if (ipv6 != null)
                {
                    try { ipv6.Stop(); } catch { }
                }
            }
        }

        public async Task<DeviceCodeFlowInfo> InitiateDeviceCodeAsync(CancellationToken ct)
        {
            RequireClientId();
            string url = string.Format("{0}/oauth2/v2.0/devicecode", Authority);
            Dictionary<string, string> form = new Dictionary<string, string>();
            form["client_id"] = _clientId;
            form["scope"] = BuildOidcScopeString(BuildMdeScopes(_profile, _useDefaultMdeScope));

            using (FormUrlEncodedContent content = new FormUrlEncodedContent(form))
            {
                HttpResponseMessage resp = await _http.PostAsync(url, content, ct);
                string body = await resp.Content.ReadAsStringAsync();
                Dictionary<string, object> data = _json.Deserialize<Dictionary<string, object>>(body);
                if (!resp.IsSuccessStatusCode || data == null || !data.ContainsKey("user_code"))
                {
                    throw new AuthException(FormatOAuthError(data, "Failed to initiate Device Code flow"));
                }
                DeviceCodeFlowInfo info = new DeviceCodeFlowInfo();
                info.DeviceCode = GetDictString(data, "device_code");
                info.UserCode = GetDictString(data, "user_code");
                info.VerificationUri = GetDictString(data, "verification_uri");
                if (string.IsNullOrEmpty(info.VerificationUri))
                {
                    info.VerificationUri = GetDictString(data, "verification_url");
                }
                info.ExpiresIn = GetDictInt(data, "expires_in", 900);
                info.Interval = GetDictInt(data, "interval", 5);
                info.Message = GetDictString(data, "message");
                return info;
            }
        }

        public async Task<AuthSession> CompleteDeviceCodeAsync(DeviceCodeFlowInfo flow, CancellationToken ct)
        {
            RequireClientId();
            if (flow == null || string.IsNullOrEmpty(flow.DeviceCode))
            {
                throw new AuthException("Invalid device code state.");
            }
            DateTime deadline = DateTime.UtcNow.AddSeconds(Math.Max(30, flow.ExpiresIn));
            int pollSeconds = Math.Max(2, flow.Interval);
            string url = string.Format("{0}/oauth2/v2.0/token", Authority);

            while (DateTime.UtcNow < deadline)
            {
                ct.ThrowIfCancellationRequested();
                await Task.Delay(TimeSpan.FromSeconds(pollSeconds), ct);

                Dictionary<string, string> form = new Dictionary<string, string>();
                form["grant_type"] = "urn:ietf:params:oauth:grant-type:device_code";
                form["client_id"] = _clientId;
                form["device_code"] = flow.DeviceCode;

                using (FormUrlEncodedContent content = new FormUrlEncodedContent(form))
                {
                    HttpResponseMessage resp = await _http.PostAsync(url, content, ct);
                    string body = await resp.Content.ReadAsStringAsync();
                    Dictionary<string, object> data = _json.Deserialize<Dictionary<string, object>>(body);

                    if (resp.IsSuccessStatusCode && data != null && data.ContainsKey("access_token"))
                    {
                        UpdateTokensFromResponse("mde", data, "Device Code", null, null, null);
                        return _session;
                    }

                    string err = GetDictString(data, "error");
                    if (string.Equals(err, "authorization_pending", StringComparison.Ordinal))
                    {
                        continue;
                    }
                    if (string.Equals(err, "slow_down", StringComparison.Ordinal))
                    {
                        pollSeconds += 5;
                        continue;
                    }
                    throw new AuthException(FormatOAuthError(data, "Device code sign-in failed"));
                }
            }

            throw new AuthException("Device code sign-in timed out.");
        }

        public async Task<string> GetMdeTokenAsync(CancellationToken ct)
        {
            CachedAccessToken cached;
            if (_accessTokens.TryGetValue("mde", out cached) && cached.ExpiresUtc > DateTime.UtcNow.AddMinutes(2))
            {
                return cached.AccessToken;
            }
            if (string.IsNullOrWhiteSpace(_refreshToken))
            {
                throw new AuthException("MDE session expired. Please sign in again.");
            }
            string scopeStr = BuildOidcScopeString(BuildMdeScopes(_profile, _useDefaultMdeScope));
            Dictionary<string, object> resp = await ExchangeRefreshTokenAsync(_refreshToken, scopeStr, ct);
            UpdateTokensFromResponse("mde", resp, _session != null ? _session.AuthMethod : "Refresh", null, null, null);
            return _accessTokens["mde"].AccessToken;
        }

        public async Task<string> GetGraphTokenAsync(
            bool needIntune,
            bool needEntra,
            bool allowInteractive,
            CancellationToken ct)
        {
            List<string> scopes = BuildGraphScopes(_profile, needIntune, needEntra);
            string cacheKey = "graph:" + string.Join("|", scopes.ToArray());

            CachedAccessToken cached;
            if (_accessTokens.TryGetValue(cacheKey, out cached) && cached.ExpiresUtc > DateTime.UtcNow.AddMinutes(2))
            {
                return cached.AccessToken;
            }

            string scopeStr = BuildOidcScopeString(scopes);
            if (!string.IsNullOrWhiteSpace(_refreshToken))
            {
                try
                {
                    Dictionary<string, object> resp = await ExchangeRefreshTokenAsync(_refreshToken, scopeStr, ct);
                    UpdateTokensFromResponse(cacheKey, resp, _session != null ? _session.AuthMethod : "Refresh", null, null, null);
                    return _accessTokens[cacheKey].AccessToken;
                }
                catch (AuthException)
                {
                    if (!allowInteractive)
                    {
                        throw;
                    }
                }
            }

            if (allowInteractive)
            {
                return await SignInGraphInteractiveFallbackAsync(scopes, cacheKey, ct);
            }

            throw new AuthException("Microsoft Graph token unavailable. Please grant Graph consent.");
        }

        private async Task<string> SignInGraphInteractiveFallbackAsync(
            List<string> graphScopes,
            string cacheKey,
            CancellationToken ct)
        {
            RequireClientId();
            string codeVerifier = PkceHelper.GenerateCodeVerifier();
            string codeChallenge = PkceHelper.ComputeS256Challenge(codeVerifier);
            string stateNonce = PkceHelper.Base64UrlEncode(Guid.NewGuid().ToByteArray());

            TcpListener ipv4 = new TcpListener(IPAddress.Loopback, 0);
            TcpListener ipv6 = null;
            try
            {
                ipv4.Start();
                int port = ((IPEndPoint)ipv4.LocalEndpoint).Port;
                try
                {
                    ipv6 = new TcpListener(IPAddress.IPv6Loopback, port);
                    ipv6.Start();
                }
                catch
                {
                    ipv6 = null;
                }

                string redirectUri = string.Format("http://localhost:{0}", port);
                string loginHintParam = (_session != null && !string.IsNullOrEmpty(_session.Upn))
                    ? "&login_hint=" + Uri.EscapeDataString(_session.Upn)
                    : "";
                string scopeStr = BuildOidcScopeString(graphScopes);
                string authUrl = string.Format(
                    "{0}/oauth2/v2.0/authorize?client_id={1}&response_type=code&redirect_uri={2}&response_mode=query&scope={3}&state={4}&code_challenge={5}&code_challenge_method=S256{6}",
                    Authority,
                    Uri.EscapeDataString(_clientId),
                    Uri.EscapeDataString(redirectUri),
                    Uri.EscapeDataString(scopeStr),
                    Uri.EscapeDataString(stateNonce),
                    Uri.EscapeDataString(codeChallenge),
                    loginHintParam);

                Process.Start(new ProcessStartInfo(authUrl) { UseShellExecute = true });
                string query = await AcceptLoopbackCallbackAsync(ipv4, ipv6, ct);
                Dictionary<string, string> queryParams = ParseQueryString(query);

                string err;
                if (queryParams.TryGetValue("error", out err) && !string.IsNullOrEmpty(err))
                {
                    string errDesc;
                    queryParams.TryGetValue("error_description", out errDesc);
                    throw new AuthException(string.Format("Microsoft Graph consent failed ({0}): {1}", err, errDesc ?? ""));
                }

                string returnedState;
                queryParams.TryGetValue("state", out returnedState);
                if (!string.Equals(returnedState, stateNonce, StringComparison.Ordinal))
                {
                    throw new AuthException("OAuth state mismatch during Microsoft Graph consent.");
                }

                string code;
                if (!queryParams.TryGetValue("code", out code) || string.IsNullOrWhiteSpace(code))
                {
                    throw new AuthException("Authorization code missing during Microsoft Graph consent.");
                }

                Dictionary<string, string> form = new Dictionary<string, string>();
                form["client_id"] = _clientId;
                form["grant_type"] = "authorization_code";
                form["code"] = code;
                form["redirect_uri"] = redirectUri;
                form["code_verifier"] = codeVerifier;
                form["scope"] = scopeStr;

                Dictionary<string, object> tokenResp = await PostTokenEndpointAsync(form, ct);
                UpdateTokensFromResponse(cacheKey, tokenResp, _session != null ? _session.AuthMethod : "Interactive", null, null, null);
                return _accessTokens[cacheKey].AccessToken;
            }
            finally
            {
                try { ipv4.Stop(); } catch { }
                if (ipv6 != null)
                {
                    try { ipv6.Stop(); } catch { }
                }
            }
        }

        public void SignOut()
        {
            _refreshToken = null;
            _session = null;
            _accessTokens.Clear();
            try
            {
                if (File.Exists(_cachePath))
                {
                    File.Delete(_cachePath);
                }
            }
            catch
            {
            }
        }

        private async Task<Dictionary<string, object>> ExchangeRefreshTokenAsync(
            string refreshToken,
            string scopeString,
            CancellationToken ct)
        {
            Dictionary<string, string> form = new Dictionary<string, string>();
            form["client_id"] = _clientId;
            form["grant_type"] = "refresh_token";
            form["refresh_token"] = refreshToken;
            form["scope"] = scopeString;
            return await PostTokenEndpointAsync(form, ct);
        }

        private async Task<Dictionary<string, object>> PostTokenEndpointAsync(
            Dictionary<string, string> form,
            CancellationToken ct)
        {
            string url = string.Format("{0}/oauth2/v2.0/token", Authority);
            using (FormUrlEncodedContent content = new FormUrlEncodedContent(form))
            {
                HttpResponseMessage resp = await _http.PostAsync(url, content, ct);
                string body = await resp.Content.ReadAsStringAsync();
                Dictionary<string, object> data = _json.Deserialize<Dictionary<string, object>>(body);
                if (!resp.IsSuccessStatusCode || data == null || !data.ContainsKey("access_token"))
                {
                    throw new AuthException(FormatOAuthError(data, "Token request failed"));
                }
                return data;
            }
        }

        private void UpdateTokensFromResponse(
            string cacheKey,
            Dictionary<string, object> data,
            string authMethod,
            string fallbackUpn,
            string fallbackDisplayName,
            string fallbackTenantId)
        {
            string accessToken = GetDictString(data, "access_token");
            int expiresIn = GetDictInt(data, "expires_in", 3600);
            CachedAccessToken entry = new CachedAccessToken();
            entry.AccessToken = accessToken;
            entry.ExpiresUtc = DateTime.UtcNow.AddSeconds(expiresIn);
            _accessTokens[cacheKey] = entry;

            string newRefresh = GetDictString(data, "refresh_token");
            if (!string.IsNullOrWhiteSpace(newRefresh))
            {
                _refreshToken = newRefresh;
            }

            string idToken = GetDictString(data, "id_token");
            Dictionary<string, object> claims = ParseJwtPayload(idToken);
            string upn = GetDictString(claims, "preferred_username");
            if (string.IsNullOrEmpty(upn))
            {
                upn = GetDictString(claims, "upn");
            }
            if (string.IsNullOrEmpty(upn))
            {
                upn = !string.IsNullOrEmpty(fallbackUpn)
                    ? fallbackUpn
                    : (_session != null ? _session.Upn : "signed-in-user");
            }

            string displayName = GetDictString(claims, "name");
            if (string.IsNullOrEmpty(displayName))
            {
                displayName = !string.IsNullOrEmpty(fallbackDisplayName)
                    ? fallbackDisplayName
                    : (_session != null ? _session.DisplayName : upn);
            }

            string tid = GetDictString(claims, "tid");
            if (string.IsNullOrEmpty(tid))
            {
                tid = !string.IsNullOrEmpty(fallbackTenantId) ? fallbackTenantId : _tenantId;
            }

            AuthSession nextSession = new AuthSession();
            nextSession.Upn = upn;
            nextSession.DisplayName = displayName;
            nextSession.TenantId = tid;
            nextSession.AuthMethod = authMethod;
            nextSession.IsDemo = false;
            _session = nextSession;

            if (!string.IsNullOrWhiteSpace(_refreshToken))
            {
                PersistedTokenState state = new PersistedTokenState();
                state.RefreshToken = _refreshToken;
                state.Upn = upn;
                state.DisplayName = displayName;
                state.TenantId = tid;
                state.Authority = Authority;
                SaveDpapiState(_cachePath, state);
            }
        }

        public static void SaveDpapiState(string path, object state)
        {
            try
            {
                string dir = Path.GetDirectoryName(path);
                if (!string.IsNullOrEmpty(dir))
                {
                    Directory.CreateDirectory(dir);
                }
                JavaScriptSerializer ser = new JavaScriptSerializer();
                byte[] plain = Encoding.UTF8.GetBytes(ser.Serialize(state));
                byte[] encrypted = ProtectedData.Protect(plain, null, DataProtectionScope.CurrentUser);
                File.WriteAllBytes(path, encrypted);
            }
            catch
            {
            }
        }

        internal static PersistedTokenState LoadDpapiState(string path)
        {
            try
            {
                if (!File.Exists(path))
                {
                    return null;
                }
                byte[] encrypted = File.ReadAllBytes(path);
                byte[] plain = ProtectedData.Unprotect(encrypted, null, DataProtectionScope.CurrentUser);
                string json = Encoding.UTF8.GetString(plain);
                JavaScriptSerializer ser = new JavaScriptSerializer();
                return ser.Deserialize<PersistedTokenState>(json);
            }
            catch
            {
                return null;
            }
        }

        private Dictionary<string, object> ParseJwtPayload(string jwt)
        {
            Dictionary<string, object> empty = new Dictionary<string, object>();
            if (string.IsNullOrWhiteSpace(jwt))
            {
                return empty;
            }
            string[] parts = jwt.Split('.');
            if (parts.Length < 2)
            {
                return empty;
            }
            try
            {
                string b64 = parts[1].Replace('-', '+').Replace('_', '/');
                int mod = b64.Length % 4;
                if (mod == 2) { b64 += "=="; }
                else if (mod == 3) { b64 += "="; }
                byte[] bytes = Convert.FromBase64String(b64);
                string json = Encoding.UTF8.GetString(bytes);
                return _json.Deserialize<Dictionary<string, object>>(json) ?? empty;
            }
            catch
            {
                return empty;
            }
        }

        private static async Task<string> AcceptLoopbackCallbackAsync(
            TcpListener ipv4,
            TcpListener ipv6,
            CancellationToken ct)
        {
            using (ct.Register(delegate
            {
                try { ipv4.Stop(); } catch { }
                if (ipv6 != null) { try { ipv6.Stop(); } catch { } }
            }))
            {
                Task<TcpClient> t4 = ipv4.AcceptTcpClientAsync();
                Task<TcpClient> t6 = ipv6 != null ? ipv6.AcceptTcpClientAsync() : null;

                Task<TcpClient> winnerTask;
                if (t6 != null)
                {
                    Task completed = await Task.WhenAny(t4, t6);
                    winnerTask = (Task<TcpClient>)completed;
                }
                else
                {
                    winnerTask = t4;
                }

                using (TcpClient client = await winnerTask)
                using (NetworkStream stream = client.GetStream())
                {
                    byte[] buffer = new byte[8192];
                    int read = await stream.ReadAsync(buffer, 0, buffer.Length, ct);
                    string reqText = Encoding.ASCII.GetString(buffer, 0, read);
                    string firstLine = reqText.Split(new[] { "\r\n", "\n" }, StringSplitOptions.None)[0];
                    string[] parts = firstLine.Split(' ');
                    string pathAndQuery = parts.Length >= 2 ? parts[1] : "/";
                    int qIdx = pathAndQuery.IndexOf('?');
                    string query = qIdx >= 0 ? pathAndQuery.Substring(qIdx + 1) : "";

                    bool hasErr = query.IndexOf("error=", StringComparison.OrdinalIgnoreCase) >= 0;
                    string html = hasErr
                        ? "<html><body style='font-family:Segoe UI,sans-serif;padding:30px;'><h2>Sign-in was not completed</h2><p>You may close this browser tab and return to M365 Defender Inactive Device Offboarder.</p></body></html>"
                        : "<html><body style='font-family:Segoe UI,sans-serif;padding:30px;'><h2>Authentication Complete</h2><p>You may close this browser tab and return to <b>M365 Defender Inactive Device Offboarder</b>.</p></body></html>";

                    byte[] bodyBytes = Encoding.UTF8.GetBytes(html);
                    string header = string.Format(
                        "HTTP/1.1 200 OK\r\nContent-Type: text/html; charset=utf-8\r\nContent-Length: {0}\r\nConnection: close\r\n\r\n",
                        bodyBytes.Length);
                    byte[] headerBytes = Encoding.ASCII.GetBytes(header);
                    await stream.WriteAsync(headerBytes, 0, headerBytes.Length, ct);
                    await stream.WriteAsync(bodyBytes, 0, bodyBytes.Length, ct);
                    await stream.FlushAsync(ct);

                    return query;
                }
            }
        }

        private static Dictionary<string, string> ParseQueryString(string query)
        {
            Dictionary<string, string> map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            if (string.IsNullOrEmpty(query))
            {
                return map;
            }
            string[] pairs = query.Split('&');
            for (int i = 0; i < pairs.Length; i++)
            {
                if (string.IsNullOrEmpty(pairs[i]))
                {
                    continue;
                }
                int eq = pairs[i].IndexOf('=');
                if (eq >= 0)
                {
                    string k = Uri.UnescapeDataString(pairs[i].Substring(0, eq).Replace('+', ' '));
                    string v = Uri.UnescapeDataString(pairs[i].Substring(eq + 1).Replace('+', ' '));
                    map[k] = v;
                }
                else
                {
                    map[Uri.UnescapeDataString(pairs[i])] = "";
                }
            }
            return map;
        }

        private static string FormatOAuthError(Dictionary<string, object> data, string context)
        {
            if (data == null)
            {
                return context + ": Empty response from Microsoft Entra ID.";
            }
            string err = GetDictString(data, "error");
            string desc = GetDictString(data, "error_description");
            if (string.IsNullOrEmpty(err) && string.IsNullOrEmpty(desc))
            {
                return context;
            }
            return string.Format("{0} ({1}): {2}", context, err, desc);
        }

        private static string GetDictString(Dictionary<string, object> data, string key)
        {
            object val;
            if (data != null && data.TryGetValue(key, out val) && val != null)
            {
                return val.ToString();
            }
            return "";
        }

        private static int GetDictInt(Dictionary<string, object> data, string key, int fallback)
        {
            object val;
            int parsed;
            if (data != null && data.TryGetValue(key, out val) && val != null && int.TryParse(val.ToString(), out parsed))
            {
                return parsed;
            }
            return fallback;
        }
    }
}
