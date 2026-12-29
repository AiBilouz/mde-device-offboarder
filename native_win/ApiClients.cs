using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;

namespace MdeDeviceOffboarder
{
    public sealed class ApiException : Exception
    {
        public int StatusCode;

        public ApiException(int statusCode, string message)
            : base(string.Format("HTTP {0}: {1}", statusCode, message))
        {
            StatusCode = statusCode;
        }
    }

    public interface IMdeClient
    {
        Task<List<MachineRecord>> ListMachinesAsync(Action<int> progressCallback, CancellationToken ct);
        Task EnrichWithOffboardActionsAsync(List<MachineRecord> machines, CancellationToken ct);
        Task<KeyValuePair<string, string>> OffboardMachineAsync(string machineId, string comment, CancellationToken ct);
        Task<string> AddMachineTagAsync(string machineId, string tagValue, CancellationToken ct);
    }

    public interface IGraphClient
    {
        Task<string> DeleteIntuneDevicesByAadIdAsync(string aadDeviceId, CancellationToken ct);
        Task<string> DeleteEntraDevicesByAadIdAsync(string aadDeviceId, CancellationToken ct);
    }

    public sealed class HttpResponseData
    {
        public int StatusCode;
        public string Body;
    }

    public static class HttpRetryHelper
    {
        public static async Task<HttpResponseData> SendWithRetryAsync(
            HttpClient http,
            HttpMethod method,
            string url,
            Func<CancellationToken, Task<string>> tokenGetter,
            string jsonBody,
            Func<TimeSpan, CancellationToken, Task> delayAsync,
            CancellationToken ct)
        {
            Func<TimeSpan, CancellationToken, Task> effectiveDelay = delayAsync ?? Task.Delay;
            const int maxRetries = 4;

            for (int attempt = 0; attempt <= maxRetries; attempt++)
            {
                string token = await tokenGetter(ct);
                using (HttpRequestMessage req = new HttpRequestMessage(method, url))
                {
                    req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
                    req.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
                    if (jsonBody != null)
                    {
                        req.Content = new StringContent(jsonBody, Encoding.UTF8, "application/json");
                    }

                    using (HttpResponseMessage resp = await http.SendAsync(req, ct))
                    {
                        string respBody = resp.Content != null ? await resp.Content.ReadAsStringAsync() : "";
                        int code = (int)resp.StatusCode;

                        if (code == 429 && attempt < maxRetries)
                        {
                            double waitSeconds = 5.0;
                            IEnumerable<string> values;
                            if (resp.Headers.TryGetValues("Retry-After", out values))
                            {
                                string first = values.FirstOrDefault();
                                double parsed;
                                if (!string.IsNullOrEmpty(first) && double.TryParse(first, out parsed))
                                {
                                    waitSeconds = Math.Min(30.0, Math.Max(1.0, parsed));
                                }
                            }
                            await effectiveDelay(TimeSpan.FromSeconds(waitSeconds), ct);
                            continue;
                        }

                        if ((code == 502 || code == 503 || code == 504) && attempt < maxRetries)
                        {
                            double backoff = Math.Pow(2.0, attempt);
                            await effectiveDelay(TimeSpan.FromSeconds(backoff), ct);
                            continue;
                        }

                        HttpResponseData res = new HttpResponseData();
                        res.StatusCode = code;
                        res.Body = respBody;
                        return res;
                    }
                }
            }

            throw new ApiException(500, "Maximum HTTP retries exceeded.");
        }

        public static string ExtractErrorMessage(string body, int statusCode)
        {
            if (!string.IsNullOrWhiteSpace(body))
            {
                try
                {
                    JavaScriptSerializer ser = new JavaScriptSerializer();
                    ser.MaxJsonLength = int.MaxValue;
                    Dictionary<string, object> dict = ser.Deserialize<Dictionary<string, object>>(body);
                    if (dict != null)
                    {
                        object errObj;
                        if (dict.TryGetValue("error", out errObj) && errObj is IDictionary<string, object>)
                        {
                            IDictionary<string, object> errDict = (IDictionary<string, object>)errObj;
                            string code = errDict.ContainsKey("code") && errDict["code"] != null ? errDict["code"].ToString() : "";
                            string msg = errDict.ContainsKey("message") && errDict["message"] != null ? errDict["message"].ToString() : "";
                            if (!string.IsNullOrEmpty(code) && !string.IsNullOrEmpty(msg))
                            {
                                return code + ": " + msg;
                            }
                            if (!string.IsNullOrEmpty(msg))
                            {
                                return msg;
                            }
                        }
                        if (dict.ContainsKey("message") && dict["message"] != null)
                        {
                            return dict["message"].ToString();
                        }
                    }
                }
                catch
                {
                }
                string trimmed = body.Trim();
                return trimmed.Length > 400 ? trimmed.Substring(0, 400) : trimmed;
            }
            return "HTTP " + statusCode;
        }
    }

    public sealed class MdeClient : IMdeClient
    {
        private readonly string _apiBase;
        private readonly Func<CancellationToken, Task<string>> _tokenGetter;
        private readonly HttpClient _http;
        private readonly Func<TimeSpan, CancellationToken, Task> _delayAsync;
        private readonly JavaScriptSerializer _json;

        public MdeClient(
            string apiBase,
            Func<CancellationToken, Task<string>> tokenGetter,
            HttpMessageHandler handler,
            Func<TimeSpan, CancellationToken, Task> delayAsync)
        {
            _apiBase = (apiBase ?? "").TrimEnd('/');
            _tokenGetter = tokenGetter;
            _http = handler != null ? new HttpClient(handler) : new HttpClient();
            _http.Timeout = TimeSpan.FromSeconds(45);
            _delayAsync = delayAsync;
            _json = new JavaScriptSerializer();
            _json.MaxJsonLength = int.MaxValue;
        }

        public MdeClient(string apiBase, Func<CancellationToken, Task<string>> tokenGetter)
            : this(apiBase, tokenGetter, null, null)
        {
        }

        public async Task<List<MachineRecord>> ListMachinesAsync(Action<int> progressCallback, CancellationToken ct)
        {
            List<MachineRecord> machines = new List<MachineRecord>();
            string nextUrl = _apiBase + "/api/machines?$top=5000";
            DateTime nowUtc = DateTime.UtcNow;

            while (!string.IsNullOrEmpty(nextUrl))
            {
                HttpResponseData resp = await HttpRetryHelper.SendWithRetryAsync(
                    _http, HttpMethod.Get, nextUrl, _tokenGetter, null, _delayAsync, ct);

                if (resp.StatusCode >= 400)
                {
                    throw new ApiException(resp.StatusCode, HttpRetryHelper.ExtractErrorMessage(resp.Body, resp.StatusCode));
                }

                Dictionary<string, object> payload = _json.Deserialize<Dictionary<string, object>>(resp.Body);
                if (payload != null)
                {
                    object valObj;
                    if (payload.TryGetValue("value", out valObj))
                    {
                        foreach (IDictionary<string, object> item in AsDictEnumerable(valObj))
                        {
                            machines.Add(MachineRecord.FromDictionary(item, nowUtc));
                        }
                    }
                    if (progressCallback != null)
                    {
                        progressCallback(machines.Count);
                    }
                    object nextObj;
                    nextUrl = payload.TryGetValue("@odata.nextLink", out nextObj) && nextObj != null
                        ? nextObj.ToString()
                        : null;
                }
                else
                {
                    nextUrl = null;
                }
            }

            return machines;
        }

        public async Task EnrichWithOffboardActionsAsync(List<MachineRecord> machines, CancellationToken ct)
        {
            if (machines == null || machines.Count == 0)
            {
                return;
            }
            string nextUrl = _apiBase + "/api/machineactions?$filter=type eq 'Offboard'&$top=5000";
            List<IDictionary<string, object>> actions = new List<IDictionary<string, object>>();
            int pages = 0;

            while (!string.IsNullOrEmpty(nextUrl) && pages < 3)
            {
                HttpResponseData resp = await HttpRetryHelper.SendWithRetryAsync(
                    _http, HttpMethod.Get, nextUrl, _tokenGetter, null, _delayAsync, ct);

                if (resp.StatusCode == 403)
                {
                    return;
                }
                if (resp.StatusCode >= 400)
                {
                    throw new ApiException(resp.StatusCode, HttpRetryHelper.ExtractErrorMessage(resp.Body, resp.StatusCode));
                }

                Dictionary<string, object> payload = _json.Deserialize<Dictionary<string, object>>(resp.Body);
                if (payload != null)
                {
                    object valObj;
                    if (payload.TryGetValue("value", out valObj))
                    {
                        foreach (IDictionary<string, object> item in AsDictEnumerable(valObj))
                        {
                            actions.Add(item);
                        }
                    }
                    object nextObj;
                    nextUrl = payload.TryGetValue("@odata.nextLink", out nextObj) && nextObj != null
                        ? nextObj.ToString()
                        : null;
                }
                else
                {
                    nextUrl = null;
                }
                pages++;
            }

            actions.Sort(delegate(IDictionary<string, object> a, IDictionary<string, object> b)
            {
                DateTime? da = TimestampHelper.ParseUtc(GetStr(a, "creationDateTimeUtc"));
                DateTime? db = TimestampHelper.ParseUtc(GetStr(b, "creationDateTimeUtc"));
                DateTime va = da.HasValue ? da.Value : DateTime.MinValue;
                DateTime vb = db.HasValue ? db.Value : DateTime.MinValue;
                return vb.CompareTo(va);
            });

            Dictionary<string, KeyValuePair<string, string>> latestByMachine =
                new Dictionary<string, KeyValuePair<string, string>>(StringComparer.OrdinalIgnoreCase);

            for (int i = 0; i < actions.Count; i++)
            {
                string mid = GetStr(actions[i], "machineId");
                if (string.IsNullOrEmpty(mid) || latestByMachine.ContainsKey(mid))
                {
                    continue;
                }
                latestByMachine[mid] = new KeyValuePair<string, string>(
                    GetStr(actions[i], "status"),
                    GetStr(actions[i], "id"));
            }

            for (int i = 0; i < machines.Count; i++)
            {
                KeyValuePair<string, string> pair;
                if (latestByMachine.TryGetValue(machines[i].Id, out pair))
                {
                    machines[i].LastOffboardStatus = pair.Key;
                    machines[i].LastOffboardActionId = pair.Value;
                }
            }
        }

        public async Task<KeyValuePair<string, string>> OffboardMachineAsync(
            string machineId,
            string comment,
            CancellationToken ct)
        {
            string cleanComment = string.IsNullOrWhiteSpace(comment)
                ? "Offboarded inactive device"
                : comment.Trim();
            string url = string.Format("{0}/api/machines/{1}/offboard", _apiBase, Uri.EscapeDataString(machineId));
            Dictionary<string, object> payload = new Dictionary<string, object>();
            payload["Comment"] = cleanComment;

            HttpResponseData resp = await HttpRetryHelper.SendWithRetryAsync(
                _http, HttpMethod.Post, url, _tokenGetter, _json.Serialize(payload), _delayAsync, ct);

            if (resp.StatusCode == 200 || resp.StatusCode == 201)
            {
                Dictionary<string, object> data = !string.IsNullOrWhiteSpace(resp.Body)
                    ? _json.Deserialize<Dictionary<string, object>>(resp.Body)
                    : null;
                string status = GetStr(data, "status");
                if (string.IsNullOrEmpty(status))
                {
                    status = "Pending";
                }
                string actionId = GetStr(data, "id");
                return new KeyValuePair<string, string>(status, actionId);
            }

            string errMsg = HttpRetryHelper.ExtractErrorMessage(resp.Body, resp.StatusCode);
            string lower = errMsg.ToLowerInvariant();
            if (resp.StatusCode == 400 && (lower.Contains("pending") || lower.Contains("active action") || lower.Contains("already")))
            {
                return new KeyValuePair<string, string>("AlreadyPending", "");
            }
            throw new ApiException(resp.StatusCode, errMsg);
        }

        public async Task<string> AddMachineTagAsync(string machineId, string tagValue, CancellationToken ct)
        {
            string cleanTag = (tagValue ?? "").Trim();
            if (string.IsNullOrEmpty(cleanTag))
            {
                throw new ArgumentException("Tag value cannot be empty.");
            }
            string url = string.Format("{0}/api/machines/{1}/tags", _apiBase, Uri.EscapeDataString(machineId));
            Dictionary<string, object> payload = new Dictionary<string, object>();
            payload["Value"] = cleanTag;
            payload["Action"] = "Add";

            HttpResponseData resp = await HttpRetryHelper.SendWithRetryAsync(
                _http, HttpMethod.Post, url, _tokenGetter, _json.Serialize(payload), _delayAsync, ct);

            if (resp.StatusCode == 200 || resp.StatusCode == 201 || resp.StatusCode == 204)
            {
                return string.Format("Tagged '{0}'", cleanTag);
            }
            throw new ApiException(resp.StatusCode, HttpRetryHelper.ExtractErrorMessage(resp.Body, resp.StatusCode));
        }

        private static IEnumerable<IDictionary<string, object>> AsDictEnumerable(object raw)
        {
            object[] arr = raw as object[];
            if (arr != null)
            {
                for (int i = 0; i < arr.Length; i++)
                {
                    IDictionary<string, object> d = arr[i] as IDictionary<string, object>;
                    if (d != null) { yield return d; }
                }
                yield break;
            }
            System.Collections.ArrayList list = raw as System.Collections.ArrayList;
            if (list != null)
            {
                for (int i = 0; i < list.Count; i++)
                {
                    IDictionary<string, object> d = list[i] as IDictionary<string, object>;
                    if (d != null) { yield return d; }
                }
            }
        }

        private static string GetStr(IDictionary<string, object> data, string key)
        {
            object val;
            if (data != null && data.TryGetValue(key, out val) && val != null)
            {
                return val.ToString().Trim();
            }
            return "";
        }
    }

    public sealed class GraphClient : IGraphClient
    {
        private readonly string _graphBase;
        private readonly Func<CancellationToken, Task<string>> _tokenGetter;
        private readonly HttpClient _http;
        private readonly Func<TimeSpan, CancellationToken, Task> _delayAsync;
        private readonly JavaScriptSerializer _json;

        public GraphClient(
            string graphBase,
            Func<CancellationToken, Task<string>> tokenGetter,
            HttpMessageHandler handler,
            Func<TimeSpan, CancellationToken, Task> delayAsync)
        {
            _graphBase = (graphBase ?? "").TrimEnd('/');
            _tokenGetter = tokenGetter;
            _http = handler != null ? new HttpClient(handler) : new HttpClient();
            _http.Timeout = TimeSpan.FromSeconds(45);
            _delayAsync = delayAsync;
            _json = new JavaScriptSerializer();
            _json.MaxJsonLength = int.MaxValue;
        }

        public GraphClient(string graphBase, Func<CancellationToken, Task<string>> tokenGetter)
            : this(graphBase, tokenGetter, null, null)
        {
        }

        public static string NormalizeGuid(string raw)
        {
            if (string.IsNullOrWhiteSpace(raw))
            {
                return null;
            }
            Guid parsed;
            if (Guid.TryParse(raw.Trim(), out parsed))
            {
                return parsed.ToString("D");
            }
            return null;
        }

        public async Task<string> DeleteIntuneDevicesByAadIdAsync(string aadDeviceId, CancellationToken ct)
        {
            string guid = NormalizeGuid(aadDeviceId);
            if (guid == null)
            {
                return "Skipped (No Entra Device ID)";
            }

            string lookupUrl = string.Format(
                "{0}/deviceManagement/managedDevices?$filter=azureADDeviceId eq '{1}'&$select=id,deviceName,azureADDeviceId",
                _graphBase,
                guid);

            HttpResponseData resp = await HttpRetryHelper.SendWithRetryAsync(
                _http, HttpMethod.Get, lookupUrl, _tokenGetter, null, _delayAsync, ct);
            if (resp.StatusCode >= 400)
            {
                throw new ApiException(resp.StatusCode, HttpRetryHelper.ExtractErrorMessage(resp.Body, resp.StatusCode));
            }

            List<string> ids = ExtractObjectIds(resp.Body);
            if (ids.Count == 0)
            {
                return "Not Found in Intune";
            }

            int deleted = 0;
            for (int i = 0; i < ids.Count; i++)
            {
                string delUrl = string.Format("{0}/deviceManagement/managedDevices/{1}", _graphBase, Uri.EscapeDataString(ids[i]));
                HttpResponseData delResp = await HttpRetryHelper.SendWithRetryAsync(
                    _http, HttpMethod.Delete, delUrl, _tokenGetter, null, _delayAsync, ct);
                if (delResp.StatusCode == 200 || delResp.StatusCode == 202 || delResp.StatusCode == 204 || delResp.StatusCode == 404)
                {
                    deleted++;
                }
                else
                {
                    throw new ApiException(delResp.StatusCode, HttpRetryHelper.ExtractErrorMessage(delResp.Body, delResp.StatusCode));
                }
            }
            return string.Format("Deleted from Intune ({0})", deleted);
        }

        public async Task<string> DeleteEntraDevicesByAadIdAsync(string aadDeviceId, CancellationToken ct)
        {
            string guid = NormalizeGuid(aadDeviceId);
            if (guid == null)
            {
                return "Skipped (No Entra Device ID)";
            }

            string lookupUrl = string.Format(
                "{0}/devices?$filter=deviceId eq '{1}'&$select=id,displayName,deviceId",
                _graphBase,
                guid);

            HttpResponseData resp = await HttpRetryHelper.SendWithRetryAsync(
                _http, HttpMethod.Get, lookupUrl, _tokenGetter, null, _delayAsync, ct);
            if (resp.StatusCode >= 400)
            {
                throw new ApiException(resp.StatusCode, HttpRetryHelper.ExtractErrorMessage(resp.Body, resp.StatusCode));
            }

            List<string> ids = ExtractObjectIds(resp.Body);
            if (ids.Count == 0)
            {
                return "Not Found in Entra ID";
            }

            int deleted = 0;
            for (int i = 0; i < ids.Count; i++)
            {
                string delUrl = string.Format("{0}/devices/{1}", _graphBase, Uri.EscapeDataString(ids[i]));
                HttpResponseData delResp = await HttpRetryHelper.SendWithRetryAsync(
                    _http, HttpMethod.Delete, delUrl, _tokenGetter, null, _delayAsync, ct);
                if (delResp.StatusCode == 200 || delResp.StatusCode == 202 || delResp.StatusCode == 204 || delResp.StatusCode == 404)
                {
                    deleted++;
                }
                else
                {
                    throw new ApiException(delResp.StatusCode, HttpRetryHelper.ExtractErrorMessage(delResp.Body, delResp.StatusCode));
                }
            }
            return string.Format("Deleted from Entra ID ({0})", deleted);
        }

        private List<string> ExtractObjectIds(string body)
        {
            List<string> ids = new List<string>();
            if (string.IsNullOrWhiteSpace(body))
            {
                return ids;
            }
            Dictionary<string, object> payload = _json.Deserialize<Dictionary<string, object>>(body);
            if (payload == null)
            {
                return ids;
            }
            object valObj;
            if (!payload.TryGetValue("value", out valObj) || valObj == null)
            {
                return ids;
            }
            System.Collections.IEnumerable seq = valObj as System.Collections.IEnumerable;
            if (seq == null)
            {
                return ids;
            }
            foreach (object obj in seq)
            {
                IDictionary<string, object> d = obj as IDictionary<string, object>;
                object idObj;
                if (d != null && d.TryGetValue("id", out idObj) && idObj != null)
                {
                    string s = idObj.ToString().Trim();
                    if (!string.IsNullOrEmpty(s))
                    {
                        ids.Add(s);
                    }
                }
            }
            return ids;
        }
    }

    public sealed class DemoMdeClient : IMdeClient
    {
        private readonly List<MachineRecord> _records;
        private int _actionSeq;

        public DemoMdeClient()
        {
            _actionSeq = 100;
            DateTime now = DateTime.UtcNow;
            _records = new List<MachineRecord>
            {
                Make("mde-0001-active-corp-lt01", "CORP-LT-101.contoso.local", "Windows11", "23H2", "Active", "Onboarded", now.AddHours(-1), now.AddDays(-240), "11111111-1111-4111-8111-111111111101", new[] { "Executive" }, "Corporate Workstations", "Low", "None", "10.20.1.15", 0, "", ""),
                Make("mde-0002-active-srv-dc01", "DC01.contoso.local", "WindowsServer2022", "21H2", "Active", "Onboarded", now.AddMinutes(-15), now.AddDays(-500), "11111111-1111-4111-8111-111111111102", new[] { "Tier0", "DomainController" }, "Core Infrastructure", "Low", "None", "10.10.0.10", 0, "", ""),
                Make("mde-0003-inact-fin-lt12", "FIN-LT-044.contoso.local", "Windows11", "22H2", "Inactive", "Onboarded", now.AddDays(-12), now.AddDays(-320), "22222222-2222-4222-8222-222222222203", new[] { "Finance" }, "Corporate Workstations", "Medium", "Low", "10.20.4.88", 12, "", ""),
                Make("mde-0004-inact-sales-34", "SALES-NB-209.contoso.local", "Windows10", "22H2", "Inactive", "Onboarded", now.AddDays(-34), now.AddDays(-610), "22222222-2222-4222-8222-222222222204", new[] { "FieldSales" }, "Field Devices", "High", "Medium", "172.16.8.42", 34, "", ""),
                Make("mde-0005-inact-eng-48", "ENG-WS-017.contoso.local", "Windows11", "23H2", "Inactive", "Onboarded", now.AddDays(-48), now.AddDays(-400), "22222222-2222-4222-8222-222222222205", new[] { "Engineering" }, "Engineering", "Medium", "Low", "10.30.2.19", 48, "", ""),
                Make("mde-0006-inact-wkgrp-72", "DMZ-LEGACY-APP02", "WindowsServer2022", "21H2", "Inactive", "Onboarded", now.AddDays(-72), now.AddDays(-700), "", new[] { "DMZ", "Workgroup" }, "DMZ Servers", "High", "Medium", "192.168.50.22", 72, "", ""),
                Make("mde-0007-inact-pend-105", "HR-LT-088.contoso.local", "Windows10", "21H2", "Inactive", "Onboarded", now.AddDays(-105), now.AddDays(-800), "22222222-2222-4222-8222-222222222207", new[] { "HR" }, "Corporate Workstations", "High", "Low", "10.20.9.11", 105, "Pending", "act-demo-0007"),
                Make("mde-0008-inact-tagged-152", "OLD-KIOSK-03.contoso.local", "Windows10", "20H2", "Inactive", "Onboarded", now.AddDays(-152), now.AddDays(-920), "22222222-2222-4222-8222-222222222208", new[] { "Offboarded", "Retired" }, "Retail Kiosks", "High", "None", "10.40.3.77", 152, "Succeeded", "act-demo-0008"),
                Make("mde-0009-nosensor-25", "MKT-UBUNTU-05.contoso.local", "Ubuntu", "22.04", "NoSensorData", "Onboarded", now.AddDays(-25), now.AddDays(-290), "22222222-2222-4222-8222-222222222209", new[] { "Linux" }, "Marketing", "Medium", "Low", "10.25.6.31", 25, "", ""),
                Make("mde-0010-impaired-19", "LAB-TEST-14.contoso.local", "Windows11", "23H2", "ImpairedCommunication", "Onboarded", now.AddDays(-19), now.AddDays(-180), "22222222-2222-4222-8222-222222222210", new[] { "TestLab" }, "Lab", "Low", "None", "10.99.1.14", 19, "", ""),
                Make("mde-0011-unmanaged-40", "PRINTER-GW-01.contoso.local", "Windows10", "1909", "Inactive", "CanBeOnboarded", now.AddDays(-40), now.AddDays(-120), "", new[] { "Discovered" }, "UnassignedGroup", "Medium", "None", "10.20.0.210", 40, "", ""),
                Make("mde-0012-inact-mac-64", "DESIGN-MBP-11.contoso.local", "macOS", "14.5", "Inactive", "Onboarded", now.AddDays(-64), now.AddDays(-450), "22222222-2222-4222-8222-222222222212", new[] { "Creative" }, "Design Studio", "Low", "None", "10.22.7.54", 64, "", ""),
            };
        }

        private static MachineRecord Make(
            string id, string dns, string os, string osVer, string health, string onboard,
            DateTime lastSeen, DateTime firstSeen, string aadId, string[] tags,
            string rbac, string exp, string risk, string ip, int days,
            string offStatus, string offActionId)
        {
            MachineRecord r = new MachineRecord();
            r.Id = id;
            r.ComputerDnsName = dns;
            r.OsPlatform = os;
            r.OsVersion = osVer;
            r.HealthStatus = health;
            r.OnboardingStatus = onboard;
            r.LastSeen = lastSeen;
            r.FirstSeen = firstSeen;
            r.AadDeviceId = aadId;
            r.MachineTags = new List<string>(tags);
            r.RbacGroupName = rbac;
            r.ExposureLevel = exp;
            r.RiskScore = risk;
            r.LastIpAddress = ip;
            r.DaysInactive = days;
            r.LastOffboardStatus = offStatus;
            r.LastOffboardActionId = offActionId;
            return r;
        }

        public Task<List<MachineRecord>> ListMachinesAsync(Action<int> progressCallback, CancellationToken ct)
        {
            if (progressCallback != null)
            {
                progressCallback(_records.Count);
            }
            return Task.FromResult(new List<MachineRecord>(_records));
        }

        public Task EnrichWithOffboardActionsAsync(List<MachineRecord> machines, CancellationToken ct)
        {
            return Task.FromResult(0);
        }

        public Task<KeyValuePair<string, string>> OffboardMachineAsync(string machineId, string comment, CancellationToken ct)
        {
            _actionSeq++;
            string actionId = "act-demo-" + _actionSeq;
            for (int i = 0; i < _records.Count; i++)
            {
                if (string.Equals(_records[i].Id, machineId, StringComparison.OrdinalIgnoreCase))
                {
                    if (string.Equals(_records[i].LastOffboardStatus, "Pending", StringComparison.OrdinalIgnoreCase) ||
                        string.Equals(_records[i].LastOffboardStatus, "InProgress", StringComparison.OrdinalIgnoreCase))
                    {
                        return Task.FromResult(new KeyValuePair<string, string>("AlreadyPending", _records[i].LastOffboardActionId));
                    }
                    _records[i].LastOffboardStatus = "Pending";
                    _records[i].LastOffboardActionId = actionId;
                    return Task.FromResult(new KeyValuePair<string, string>("Pending", actionId));
                }
            }
            throw new ApiException(404, "Machine not found: " + machineId);
        }

        public Task<string> AddMachineTagAsync(string machineId, string tagValue, CancellationToken ct)
        {
            string cleanTag = (tagValue ?? "").Trim();
            if (string.IsNullOrEmpty(cleanTag))
            {
                throw new ArgumentException("Tag value cannot be empty.");
            }
            for (int i = 0; i < _records.Count; i++)
            {
                if (string.Equals(_records[i].Id, machineId, StringComparison.OrdinalIgnoreCase))
                {
                    if (!_records[i].HasTag(cleanTag))
                    {
                        _records[i].MachineTags.Add(cleanTag);
                    }
                    return Task.FromResult(string.Format("Tagged '{0}'", cleanTag));
                }
            }
            throw new ApiException(404, "Machine not found: " + machineId);
        }
    }

    public sealed class DemoGraphClient : IGraphClient
    {
        private readonly HashSet<string> _deletedIntune = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        private readonly HashSet<string> _deletedEntra = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        public Task<string> DeleteIntuneDevicesByAadIdAsync(string aadDeviceId, CancellationToken ct)
        {
            string guid = GraphClient.NormalizeGuid(aadDeviceId);
            if (guid == null)
            {
                return Task.FromResult("Skipped (No Entra Device ID)");
            }
            if (_deletedIntune.Contains(guid))
            {
                return Task.FromResult("Not Found in Intune");
            }
            _deletedIntune.Add(guid);
            return Task.FromResult("Deleted from Intune (1)");
        }

        public Task<string> DeleteEntraDevicesByAadIdAsync(string aadDeviceId, CancellationToken ct)
        {
            string guid = GraphClient.NormalizeGuid(aadDeviceId);
            if (guid == null)
            {
                return Task.FromResult("Skipped (No Entra Device ID)");
            }
            if (_deletedEntra.Contains(guid))
            {
                return Task.FromResult("Not Found in Entra ID");
            }
            _deletedEntra.Add(guid);
            return Task.FromResult("Deleted from Entra ID (1)");
        }
    }
}
