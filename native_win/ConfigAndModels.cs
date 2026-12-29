using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Web.Script.Serialization;

namespace MdeDeviceOffboarder
{
    public sealed class CloudProfile
    {
        public string Name;
        public string AuthorityHost;
        public string MdeApiBase;
        public string MdeScopeBase;
        public string GraphApiBase;
        public string GraphScopeBase;

        public CloudProfile(
            string name,
            string authorityHost,
            string mdeApiBase,
            string mdeScopeBase,
            string graphApiBase,
            string graphScopeBase)
        {
            Name = name;
            AuthorityHost = authorityHost;
            MdeApiBase = mdeApiBase;
            MdeScopeBase = mdeScopeBase;
            GraphApiBase = graphApiBase;
            GraphScopeBase = graphScopeBase;
        }
    }

    public static class CloudProfiles
    {
        public static readonly Dictionary<string, CloudProfile> All = BuildAll();

        private static Dictionary<string, CloudProfile> BuildAll()
        {
            Dictionary<string, CloudProfile> map = new Dictionary<string, CloudProfile>(StringComparer.Ordinal);
            map["Commercial (Global)"] = new CloudProfile(
                "Commercial (Global)",
                "https://login.microsoftonline.com",
                "https://api.security.microsoft.com",
                "https://api.securitycenter.microsoft.com",
                "https://graph.microsoft.com/v1.0",
                "https://graph.microsoft.com");
            map["Commercial (US)"] = new CloudProfile(
                "Commercial (US)",
                "https://login.microsoftonline.com",
                "https://api-us.security.microsoft.com",
                "https://api.securitycenter.microsoft.com",
                "https://graph.microsoft.com/v1.0",
                "https://graph.microsoft.com");
            map["Commercial (EU)"] = new CloudProfile(
                "Commercial (EU)",
                "https://login.microsoftonline.com",
                "https://api-eu.security.microsoft.com",
                "https://api.securitycenter.microsoft.com",
                "https://graph.microsoft.com/v1.0",
                "https://graph.microsoft.com");
            map["Commercial (UK)"] = new CloudProfile(
                "Commercial (UK)",
                "https://login.microsoftonline.com",
                "https://api-uk.security.microsoft.com",
                "https://api.securitycenter.microsoft.com",
                "https://graph.microsoft.com/v1.0",
                "https://graph.microsoft.com");
            map["US Gov GCC"] = new CloudProfile(
                "US Gov GCC",
                "https://login.microsoftonline.com",
                "https://api-gcc.securitycenter.microsoft.us",
                "https://api-gcc.securitycenter.microsoft.us",
                "https://graph.microsoft.com/v1.0",
                "https://graph.microsoft.com");
            map["US Gov GCC High"] = new CloudProfile(
                "US Gov GCC High",
                "https://login.microsoftonline.us",
                "https://api-gov.securitycenter.microsoft.us",
                "https://api-gov.securitycenter.microsoft.us",
                "https://graph.microsoft.us/v1.0",
                "https://graph.microsoft.us");
            return map;
        }

        public static CloudProfile GetOrDefault(string name)
        {
            CloudProfile profile;
            if (!string.IsNullOrEmpty(name) && All.TryGetValue(name, out profile))
            {
                return profile;
            }
            return All["Commercial (Global)"];
        }
    }

    public sealed class AppSettings
    {
        public string TenantId;
        public string ClientId;
        public string CloudProfile;
        public bool UseDefaultMdeScope;
        public int MinDaysInactive;
        public bool IncludeNoSensorData;
        public bool IncludeImpaired;
        public bool OnlyOnboarded;
        public bool HideAlreadyTagged;
        public string TagValue;
        public string OffboardComment;
        public bool EnableOffboard;
        public bool EnableTag;
        public bool EnableIntuneDelete;
        public bool EnableEntraDelete;
        public bool DryRun;

        public AppSettings()
        {
            TenantId = "organizations";
            ClientId = "";
            CloudProfile = "Commercial (Global)";
            UseDefaultMdeScope = false;
            MinDaysInactive = 0;
            IncludeNoSensorData = false;
            IncludeImpaired = false;
            OnlyOnboarded = true;
            HideAlreadyTagged = true;
            TagValue = "Offboarded";
            OffboardComment = "Offboarded inactive device via MDE Device Offboarder";
            EnableOffboard = true;
            EnableTag = true;
            EnableIntuneDelete = false;
            EnableEntraDelete = false;
            DryRun = true;
        }

        public static string GetAppDataDir()
        {
            string local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            if (string.IsNullOrEmpty(local))
            {
                local = Path.GetTempPath();
            }
            string dir = Path.Combine(local, "MDEOffboarder");
            Directory.CreateDirectory(dir);
            return dir;
        }

        public static string GetDefaultPath()
        {
            return Path.Combine(GetAppDataDir(), "native_settings.json");
        }

        public static AppSettings Load(string path)
        {
            AppSettings settings = new AppSettings();
            string target = string.IsNullOrEmpty(path) ? GetDefaultPath() : path;
            if (!File.Exists(target))
            {
                return settings;
            }
            try
            {
                string json = File.ReadAllText(target, Encoding.UTF8);
                JavaScriptSerializer ser = new JavaScriptSerializer();
                ser.MaxJsonLength = int.MaxValue;
                AppSettings loaded = ser.Deserialize<AppSettings>(json);
                if (loaded == null)
                {
                    return settings;
                }
                if (string.IsNullOrWhiteSpace(loaded.TenantId))
                {
                    loaded.TenantId = "organizations";
                }
                if (string.IsNullOrWhiteSpace(loaded.CloudProfile) || !CloudProfiles.All.ContainsKey(loaded.CloudProfile))
                {
                    loaded.CloudProfile = "Commercial (Global)";
                }
                if (loaded.MinDaysInactive < 0)
                {
                    loaded.MinDaysInactive = 0;
                }
                if (string.IsNullOrWhiteSpace(loaded.TagValue))
                {
                    loaded.TagValue = "Offboarded";
                }
                if (string.IsNullOrWhiteSpace(loaded.OffboardComment))
                {
                    loaded.OffboardComment = "Offboarded inactive device via MDE Device Offboarder";
                }
                return loaded;
            }
            catch
            {
                return settings;
            }
        }

        public static void Save(AppSettings settings, string path)
        {
            if (settings == null)
            {
                return;
            }
            string target = string.IsNullOrEmpty(path) ? GetDefaultPath() : path;
            try
            {
                string dir = Path.GetDirectoryName(target);
                if (!string.IsNullOrEmpty(dir))
                {
                    Directory.CreateDirectory(dir);
                }
                JavaScriptSerializer ser = new JavaScriptSerializer();
                ser.MaxJsonLength = int.MaxValue;
                File.WriteAllText(target, ser.Serialize(settings), Encoding.UTF8);
            }
            catch
            {
            }
        }
    }

    public static class TimestampHelper
    {
        public static DateTime? ParseUtc(string raw)
        {
            if (string.IsNullOrWhiteSpace(raw))
            {
                return null;
            }
            DateTimeOffset dto;
            if (DateTimeOffset.TryParse(
                raw.Trim(),
                CultureInfo.InvariantCulture,
                DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal,
                out dto))
            {
                return dto.UtcDateTime;
            }
            return null;
        }
    }

    public sealed class MachineRecord
    {
        public string Id;
        public string ComputerDnsName;
        public string OsPlatform;
        public string OsVersion;
        public string HealthStatus;
        public string OnboardingStatus;
        public DateTime? LastSeen;
        public DateTime? FirstSeen;
        public string AadDeviceId;
        public List<string> MachineTags;
        public string RbacGroupName;
        public string ExposureLevel;
        public string RiskScore;
        public string LastIpAddress;
        public int? DaysInactive;
        public string LastOffboardStatus;
        public string LastOffboardActionId;

        public MachineRecord()
        {
            Id = "";
            ComputerDnsName = "";
            OsPlatform = "";
            OsVersion = "";
            HealthStatus = "";
            OnboardingStatus = "";
            AadDeviceId = "";
            MachineTags = new List<string>();
            RbacGroupName = "";
            ExposureLevel = "";
            RiskScore = "";
            LastIpAddress = "";
            LastOffboardStatus = "";
            LastOffboardActionId = "";
        }

        public bool IsOnboarded
        {
            get
            {
                return string.Equals((OnboardingStatus ?? "").Trim(), "onboarded", StringComparison.OrdinalIgnoreCase);
            }
        }

        public string DisplayName
        {
            get
            {
                return !string.IsNullOrWhiteSpace(ComputerDnsName) ? ComputerDnsName : Id;
            }
        }

        public string LastSeenDisplay
        {
            get
            {
                if (!LastSeen.HasValue)
                {
                    return "Never / Unknown";
                }
                return LastSeen.Value.ToUniversalTime().ToString("yyyy-MM-dd HH:mm 'UTC'", CultureInfo.InvariantCulture);
            }
        }

        public bool HasTag(string tag)
        {
            if (string.IsNullOrWhiteSpace(tag) || MachineTags == null)
            {
                return false;
            }
            string target = tag.Trim();
            for (int i = 0; i < MachineTags.Count; i++)
            {
                if (string.Equals((MachineTags[i] ?? "").Trim(), target, StringComparison.OrdinalIgnoreCase))
                {
                    return true;
                }
            }
            return false;
        }

        public static MachineRecord FromDictionary(IDictionary<string, object> data, DateTime utcNow)
        {
            MachineRecord rec = new MachineRecord();
            if (data == null)
            {
                return rec;
            }
            rec.Id = GetString(data, "id");
            rec.ComputerDnsName = GetString(data, "computerDnsName");
            rec.OsPlatform = GetString(data, "osPlatform");
            rec.OsVersion = GetString(data, "osVersion");
            rec.HealthStatus = GetString(data, "healthStatus");
            rec.OnboardingStatus = GetString(data, "onboardingStatus");
            rec.LastSeen = TimestampHelper.ParseUtc(GetString(data, "lastSeen"));
            rec.FirstSeen = TimestampHelper.ParseUtc(GetString(data, "firstSeen"));
            rec.AadDeviceId = GetString(data, "aadDeviceId");
            rec.RbacGroupName = GetString(data, "rbacGroupName");
            rec.ExposureLevel = GetString(data, "exposureLevel");
            rec.RiskScore = GetString(data, "riskScore");
            rec.LastIpAddress = GetString(data, "lastIpAddress");

            if (rec.LastSeen.HasValue)
            {
                double totalDays = (utcNow - rec.LastSeen.Value).TotalDays;
                rec.DaysInactive = totalDays > 0 ? (int)Math.Floor(totalDays) : 0;
            }

            object rawTagsObj;
            if (data.TryGetValue("machineTags", out rawTagsObj) && rawTagsObj != null)
            {
                object[] tagArray = rawTagsObj as object[];
                if (tagArray != null)
                {
                    for (int i = 0; i < tagArray.Length; i++)
                    {
                        string t = tagArray[i] != null ? tagArray[i].ToString().Trim() : "";
                        if (!string.IsNullOrEmpty(t))
                        {
                            rec.MachineTags.Add(t);
                        }
                    }
                }
                else
                {
                    System.Collections.ArrayList listObj = rawTagsObj as System.Collections.ArrayList;
                    if (listObj != null)
                    {
                        for (int i = 0; i < listObj.Count; i++)
                        {
                            string t = listObj[i] != null ? listObj[i].ToString().Trim() : "";
                            if (!string.IsNullOrEmpty(t))
                            {
                                rec.MachineTags.Add(t);
                            }
                        }
                    }
                }
            }

            return rec;
        }

        private static string GetString(IDictionary<string, object> data, string key)
        {
            object val;
            if (data.TryGetValue(key, out val) && val != null)
            {
                return val.ToString().Trim();
            }
            return "";
        }
    }

    public sealed class MachineFilterCriteria
    {
        public bool IncludeInactive;
        public bool IncludeNoSensorData;
        public bool IncludeImpaired;
        public bool OnlyOnboarded;
        public int MinDaysInactive;
        public string OsPlatform;
        public string HideTaggedWith;
        public string SearchQuery;

        public MachineFilterCriteria()
        {
            IncludeInactive = true;
            IncludeNoSensorData = false;
            IncludeImpaired = false;
            OnlyOnboarded = true;
            MinDaysInactive = 0;
            OsPlatform = "All";
            HideTaggedWith = "Offboarded";
            SearchQuery = "";
        }
    }

    public static class MachineFilter
    {
        public static List<MachineRecord> Apply(IEnumerable<MachineRecord> source, MachineFilterCriteria criteria)
        {
            List<MachineRecord> result = new List<MachineRecord>();
            if (source == null || criteria == null)
            {
                return result;
            }

            HashSet<string> allowedHealth = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            if (criteria.IncludeInactive)
            {
                allowedHealth.Add("Inactive");
            }
            if (criteria.IncludeNoSensorData)
            {
                allowedHealth.Add("NoSensorData");
                allowedHealth.Add("NoSensorDataImpairedCommunication");
            }
            if (criteria.IncludeImpaired)
            {
                allowedHealth.Add("ImpairedCommunication");
                allowedHealth.Add("NoSensorDataImpairedCommunication");
            }

            if (allowedHealth.Count == 0)
            {
                return result;
            }

            string osFilter = (criteria.OsPlatform ?? "").Trim();
            string hideTag = (criteria.HideTaggedWith ?? "").Trim();
            string query = (criteria.SearchQuery ?? "").Trim().ToLowerInvariant();

            foreach (MachineRecord m in source)
            {
                if (!allowedHealth.Contains((m.HealthStatus ?? "").Trim()))
                {
                    continue;
                }
                if (criteria.OnlyOnboarded && !m.IsOnboarded)
                {
                    continue;
                }
                if (criteria.MinDaysInactive > 0)
                {
                    if (!m.DaysInactive.HasValue || m.DaysInactive.Value < criteria.MinDaysInactive)
                    {
                        continue;
                    }
                }
                if (!string.IsNullOrEmpty(osFilter) && !string.Equals(osFilter, "All", StringComparison.OrdinalIgnoreCase))
                {
                    if (!string.Equals((m.OsPlatform ?? "").Trim(), osFilter, StringComparison.OrdinalIgnoreCase))
                    {
                        continue;
                    }
                }
                if (!string.IsNullOrEmpty(hideTag) && m.HasTag(hideTag))
                {
                    continue;
                }
                if (!string.IsNullOrEmpty(query))
                {
                    string joinedTags = m.MachineTags != null ? string.Join(",", m.MachineTags) : "";
                    string haystack = string.Format(
                        CultureInfo.InvariantCulture,
                        "{0} {1} {2} {3} {4} {5} {6}",
                        m.ComputerDnsName,
                        m.Id,
                        m.AadDeviceId,
                        m.LastIpAddress,
                        m.RbacGroupName,
                        m.OsPlatform,
                        joinedTags).ToLowerInvariant();
                    if (!haystack.Contains(query))
                    {
                        continue;
                    }
                }
                result.Add(m);
            }

            result.Sort(delegate(MachineRecord a, MachineRecord b)
            {
                int da = a.DaysInactive.HasValue ? a.DaysInactive.Value : -1;
                int db = b.DaysInactive.HasValue ? b.DaysInactive.Value : -1;
                int cmp = db.CompareTo(da);
                if (cmp != 0)
                {
                    return cmp;
                }
                return string.Compare(a.DisplayName, b.DisplayName, StringComparison.OrdinalIgnoreCase);
            });

            return result;
        }
    }

    public sealed class RemediationOptions
    {
        public bool DryRun;
        public bool EnableOffboard;
        public string OffboardComment;
        public bool EnableTag;
        public string TagValue;
        public bool EnableIntuneDelete;
        public bool EnableEntraDelete;

        public RemediationOptions()
        {
            DryRun = true;
            EnableOffboard = true;
            OffboardComment = "Offboarded inactive device via MDE Device Offboarder";
            EnableTag = true;
            TagValue = "Offboarded";
            EnableIntuneDelete = false;
            EnableEntraDelete = false;
        }
    }

    public sealed class DeviceRemediationResult
    {
        public string TimestampUtc;
        public string ActorUpn;
        public bool DryRun;
        public string MachineId;
        public string ComputerDnsName;
        public string AadDeviceId;
        public int? DaysInactive;
        public string OffboardStatus;
        public string OffboardActionId;
        public string TagStatus;
        public string IntuneStatus;
        public string EntraStatus;
        public string OverallStatus;
        public string ErrorMessage;
    }
}
