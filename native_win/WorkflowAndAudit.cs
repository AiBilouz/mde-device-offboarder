using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;

namespace MdeDeviceOffboarder
{
    public sealed class AuditBatchPaths
    {
        public string CsvPath;
        public string JsonPath;
    }

    public static class AuditExporter
    {
        public static string GetDefaultLogsDir()
        {
            try
            {
                string exeDir = AppDomain.CurrentDomain.BaseDirectory;
                string candidate = Path.Combine(exeDir, "logs");
                Directory.CreateDirectory(candidate);
                return candidate;
            }
            catch
            {
                string fallback = Path.Combine(AppSettings.GetAppDataDir(), "logs");
                Directory.CreateDirectory(fallback);
                return fallback;
            }
        }

        public static AuditBatchPaths WriteAuditBatch(List<DeviceRemediationResult> results, string logsDir)
        {
            string dir = string.IsNullOrEmpty(logsDir) ? GetDefaultLogsDir() : logsDir;
            Directory.CreateDirectory(dir);
            string stamp = DateTime.UtcNow.ToString("yyyyMMdd_HHmmss_fff", CultureInfo.InvariantCulture);

            AuditBatchPaths paths = new AuditBatchPaths();
            paths.CsvPath = Path.Combine(dir, string.Format("audit_{0}.csv", stamp));
            paths.JsonPath = Path.Combine(dir, string.Format("audit_{0}.json", stamp));

            ExportResultsCsv(results, paths.CsvPath);

            JavaScriptSerializer ser = new JavaScriptSerializer();
            ser.MaxJsonLength = int.MaxValue;
            File.WriteAllText(paths.JsonPath, ser.Serialize(results), Encoding.UTF8);

            return paths;
        }

        public static void ExportResultsCsv(List<DeviceRemediationResult> results, string outputPath)
        {
            string dir = Path.GetDirectoryName(outputPath);
            if (!string.IsNullOrEmpty(dir))
            {
                Directory.CreateDirectory(dir);
            }

            StringBuilder sb = new StringBuilder();
            sb.AppendLine("timestamp_utc,actor_upn,dry_run,machine_id,computer_dns_name,aad_device_id,days_inactive,offboard_status,offboard_action_id,tag_status,intune_status,entra_status,overall_status,error_message");
            if (results != null)
            {
                for (int i = 0; i < results.Count; i++)
                {
                    DeviceRemediationResult r = results[i];
                    sb.Append(CsvEscape(r.TimestampUtc)).Append(',');
                    sb.Append(CsvEscape(r.ActorUpn)).Append(',');
                    sb.Append(CsvEscape(r.DryRun ? "True" : "False")).Append(',');
                    sb.Append(CsvEscape(r.MachineId)).Append(',');
                    sb.Append(CsvEscape(r.ComputerDnsName)).Append(',');
                    sb.Append(CsvEscape(r.AadDeviceId)).Append(',');
                    sb.Append(CsvEscape(r.DaysInactive.HasValue ? r.DaysInactive.Value.ToString(CultureInfo.InvariantCulture) : "")).Append(',');
                    sb.Append(CsvEscape(r.OffboardStatus)).Append(',');
                    sb.Append(CsvEscape(r.OffboardActionId)).Append(',');
                    sb.Append(CsvEscape(r.TagStatus)).Append(',');
                    sb.Append(CsvEscape(r.IntuneStatus)).Append(',');
                    sb.Append(CsvEscape(r.EntraStatus)).Append(',');
                    sb.Append(CsvEscape(r.OverallStatus)).Append(',');
                    sb.Append(CsvEscape(r.ErrorMessage)).AppendLine();
                }
            }
            File.WriteAllText(outputPath, sb.ToString(), Encoding.UTF8);
        }

        public static void ExportMachinesCsv(List<MachineRecord> machines, string outputPath)
        {
            string dir = Path.GetDirectoryName(outputPath);
            if (!string.IsNullOrEmpty(dir))
            {
                Directory.CreateDirectory(dir);
            }

            StringBuilder sb = new StringBuilder();
            sb.AppendLine("id,computer_dns_name,health_status,days_inactive,last_seen_utc,onboarding_status,os_platform,os_version,last_offboard_status,last_offboard_action_id,machine_tags,aad_device_id,rbac_group_name,exposure_level,risk_score,last_ip_address");
            if (machines != null)
            {
                for (int i = 0; i < machines.Count; i++)
                {
                    MachineRecord m = machines[i];
                    sb.Append(CsvEscape(m.Id)).Append(',');
                    sb.Append(CsvEscape(m.ComputerDnsName)).Append(',');
                    sb.Append(CsvEscape(m.HealthStatus)).Append(',');
                    sb.Append(CsvEscape(m.DaysInactive.HasValue ? m.DaysInactive.Value.ToString(CultureInfo.InvariantCulture) : "")).Append(',');
                    sb.Append(CsvEscape(m.LastSeenDisplay)).Append(',');
                    sb.Append(CsvEscape(m.OnboardingStatus)).Append(',');
                    sb.Append(CsvEscape(m.OsPlatform)).Append(',');
                    sb.Append(CsvEscape(m.OsVersion)).Append(',');
                    sb.Append(CsvEscape(m.LastOffboardStatus)).Append(',');
                    sb.Append(CsvEscape(m.LastOffboardActionId)).Append(',');
                    sb.Append(CsvEscape(m.MachineTags != null ? string.Join(";", m.MachineTags.ToArray()) : "")).Append(',');
                    sb.Append(CsvEscape(m.AadDeviceId)).Append(',');
                    sb.Append(CsvEscape(m.RbacGroupName)).Append(',');
                    sb.Append(CsvEscape(m.ExposureLevel)).Append(',');
                    sb.Append(CsvEscape(m.RiskScore)).Append(',');
                    sb.Append(CsvEscape(m.LastIpAddress)).AppendLine();
                }
            }
            File.WriteAllText(outputPath, sb.ToString(), Encoding.UTF8);
        }

        private static string CsvEscape(string value)
        {
            string s = value ?? "";
            if (s.IndexOfAny(new[] { ',', '"', '\r', '\n' }) >= 0)
            {
                return "\"" + s.Replace("\"", "\"\"") + "\"";
            }
            return s;
        }
    }

    public sealed class BatchRunOutput
    {
        public List<DeviceRemediationResult> Results;
        public AuditBatchPaths AuditPaths;
    }

    public sealed class OffboardWorkflowRunner
    {
        private readonly string _logsDir;
        private readonly Func<TimeSpan, CancellationToken, Task> _delayAsync;

        public OffboardWorkflowRunner(string logsDir, Func<TimeSpan, CancellationToken, Task> delayAsync)
        {
            _logsDir = logsDir;
            _delayAsync = delayAsync ?? Task.Delay;
        }

        public OffboardWorkflowRunner(string logsDir)
            : this(logsDir, null)
        {
        }

        public async Task<BatchRunOutput> RunBatchAsync(
            List<MachineRecord> machines,
            RemediationOptions options,
            string actorUpn,
            IMdeClient mdeClient,
            IGraphClient graphClient,
            Action<int, int, DeviceRemediationResult> onProgress,
            Action<string, string> onLog,
            CancellationToken ct,
            int? overridePaceMs)
        {
            List<DeviceRemediationResult> results = new List<DeviceRemediationResult>();
            int total = machines != null ? machines.Count : 0;

            int paceMs;
            if (overridePaceMs.HasValue)
            {
                paceMs = Math.Max(0, overridePaceMs.Value);
            }
            else if (options.DryRun)
            {
                paceMs = 0;
            }
            else if (total > 10)
            {
                paceMs = 600;
            }
            else
            {
                paceMs = 100;
            }

            string modeLabel = options.DryRun ? "DRY-RUN" : "LIVE";
            if (onLog != null)
            {
                onLog("INFO", string.Format("Starting {0} remediation batch for {1} device(s)...", modeLabel, total));
            }

            for (int i = 0; i < total; i++)
            {
                if (ct.IsCancellationRequested)
                {
                    if (onLog != null)
                    {
                        onLog("WARN", string.Format("Batch cancelled by user after {0}/{1} device(s).", i, total));
                    }
                    break;
                }

                DeviceRemediationResult res = await ProcessSingleAsync(
                    machines[i], options, actorUpn, mdeClient, graphClient, onLog, ct);
                results.Add(res);

                if (onProgress != null)
                {
                    onProgress(i + 1, total, res);
                }

                if (paceMs > 0 && i + 1 < total)
                {
                    if (ct.IsCancellationRequested)
                    {
                        break;
                    }
                    try
                    {
                        await _delayAsync(TimeSpan.FromMilliseconds(paceMs), ct);
                    }
                    catch (OperationCanceledException)
                    {
                        break;
                    }
                }
            }

            AuditBatchPaths paths = null;
            if (results.Count > 0)
            {
                paths = AuditExporter.WriteAuditBatch(results, _logsDir);
                if (onLog != null)
                {
                    onLog("INFO", string.Format("Audit trail saved: {0} & {1}", Path.GetFileName(paths.CsvPath), Path.GetFileName(paths.JsonPath)));
                }
            }

            BatchRunOutput output = new BatchRunOutput();
            output.Results = results;
            output.AuditPaths = paths;
            return output;
        }

        private static async Task<DeviceRemediationResult> ProcessSingleAsync(
            MachineRecord machine,
            RemediationOptions options,
            string actorUpn,
            IMdeClient mdeClient,
            IGraphClient graphClient,
            Action<string, string> logFn,
            CancellationToken ct)
        {
            List<string> errors = new List<string>();
            int stepSucceeded = 0;
            int stepFailed = 0;

            string offboardStatus = "Not Requested";
            string offboardActionId = "";
            string tagStatus = "Not Requested";
            string intuneStatus = "Not Requested";
            string entraStatus = "Not Requested";

            // 1. MDE Offboard API
            if (options.EnableOffboard)
            {
                string existing = (machine.LastOffboardStatus ?? "").Trim();
                if (!machine.IsOnboarded)
                {
                    string statusLabel = string.IsNullOrEmpty(machine.OnboardingStatus) ? "Not Onboarded" : machine.OnboardingStatus;
                    offboardStatus = string.Format("Skipped ({0})", statusLabel);
                }
                else if (string.Equals(existing, "Pending", StringComparison.OrdinalIgnoreCase) ||
                         string.Equals(existing, "InProgress", StringComparison.OrdinalIgnoreCase) ||
                         string.Equals(existing, "Succeeded", StringComparison.OrdinalIgnoreCase))
                {
                    offboardStatus = string.Format("Skipped (Already {0})", existing);
                    offboardActionId = machine.LastOffboardActionId ?? "";
                }
                else if (options.DryRun)
                {
                    offboardStatus = "Dry-Run: Would Offboard";
                    stepSucceeded++;
                }
                else
                {
                    try
                    {
                        KeyValuePair<string, string> pair = await mdeClient.OffboardMachineAsync(
                            machine.Id, options.OffboardComment, ct);
                        offboardStatus = pair.Key;
                        offboardActionId = pair.Value;
                        if (!string.Equals(pair.Key, "AlreadyPending", StringComparison.OrdinalIgnoreCase))
                        {
                            machine.LastOffboardStatus = pair.Key;
                            machine.LastOffboardActionId = pair.Value;
                        }
                        stepSucceeded++;
                        if (logFn != null)
                        {
                            logFn("INFO", string.Format("[{0}] Offboard -> {1}", machine.DisplayName, pair.Key));
                        }
                    }
                    catch (Exception ex)
                    {
                        offboardStatus = "Failed";
                        errors.Add("Offboard: " + ex.Message);
                        stepFailed++;
                        if (logFn != null)
                        {
                            logFn("ERROR", string.Format("[{0}] Offboard failed: {1}", machine.DisplayName, ex.Message));
                        }
                    }
                }
            }

            // 2. MDE Portal Tagging API
            if (options.EnableTag)
            {
                string tagVal = (options.TagValue ?? "").Trim();
                if (string.IsNullOrEmpty(tagVal))
                {
                    tagStatus = "Skipped (Empty Tag)";
                }
                else if (machine.HasTag(tagVal))
                {
                    tagStatus = "Already Tagged";
                }
                else if (options.DryRun)
                {
                    tagStatus = string.Format("Dry-Run: Would Tag '{0}'", tagVal);
                    stepSucceeded++;
                }
                else
                {
                    try
                    {
                        tagStatus = await mdeClient.AddMachineTagAsync(machine.Id, tagVal, ct);
                        if (!machine.HasTag(tagVal))
                        {
                            machine.MachineTags.Add(tagVal);
                        }
                        stepSucceeded++;
                        if (logFn != null)
                        {
                            logFn("INFO", string.Format("[{0}] {1}", machine.DisplayName, tagStatus));
                        }
                    }
                    catch (Exception ex)
                    {
                        tagStatus = "Failed";
                        errors.Add("Tag: " + ex.Message);
                        stepFailed++;
                        if (logFn != null)
                        {
                            logFn("ERROR", string.Format("[{0}] Tag failed: {1}", machine.DisplayName, ex.Message));
                        }
                    }
                }
            }

            string validGuid = GraphClient.NormalizeGuid(machine.AadDeviceId);

            // 3. Intune Managed Device Cleanup
            if (options.EnableIntuneDelete)
            {
                if (validGuid == null)
                {
                    intuneStatus = "Skipped (No Entra Device ID)";
                }
                else if (options.DryRun)
                {
                    intuneStatus = "Dry-Run: Would Lookup & Delete in Intune";
                    stepSucceeded++;
                }
                else if (graphClient == null)
                {
                    intuneStatus = "Failed";
                    errors.Add("Intune: Graph client not initialized");
                    stepFailed++;
                }
                else
                {
                    try
                    {
                        intuneStatus = await graphClient.DeleteIntuneDevicesByAadIdAsync(validGuid, ct);
                        stepSucceeded++;
                        if (logFn != null)
                        {
                            logFn("INFO", string.Format("[{0}] Intune -> {1}", machine.DisplayName, intuneStatus));
                        }
                    }
                    catch (Exception ex)
                    {
                        intuneStatus = "Failed";
                        errors.Add("Intune: " + ex.Message);
                        stepFailed++;
                        if (logFn != null)
                        {
                            logFn("ERROR", string.Format("[{0}] Intune cleanup failed: {1}", machine.DisplayName, ex.Message));
                        }
                    }
                }
            }

            // 4. Entra ID Device Cleanup
            if (options.EnableEntraDelete)
            {
                if (validGuid == null)
                {
                    entraStatus = "Skipped (No Entra Device ID)";
                }
                else if (options.DryRun)
                {
                    entraStatus = "Dry-Run: Would Lookup & Delete in Entra ID";
                    stepSucceeded++;
                }
                else if (graphClient == null)
                {
                    entraStatus = "Failed";
                    errors.Add("Entra: Graph client not initialized");
                    stepFailed++;
                }
                else
                {
                    try
                    {
                        entraStatus = await graphClient.DeleteEntraDevicesByAadIdAsync(validGuid, ct);
                        stepSucceeded++;
                        if (logFn != null)
                        {
                            logFn("INFO", string.Format("[{0}] Entra -> {1}", machine.DisplayName, entraStatus));
                        }
                    }
                    catch (Exception ex)
                    {
                        entraStatus = "Failed";
                        errors.Add("Entra: " + ex.Message);
                        stepFailed++;
                        if (logFn != null)
                        {
                            logFn("ERROR", string.Format("[{0}] Entra cleanup failed: {1}", machine.DisplayName, ex.Message));
                        }
                    }
                }
            }

            string overall;
            if (options.DryRun)
            {
                overall = stepFailed == 0 ? "Dry-Run OK" : "Partial / Warning";
            }
            else if (stepFailed == 0)
            {
                overall = "Succeeded";
            }
            else if (stepSucceeded > 0)
            {
                overall = "Partial / Warning";
            }
            else
            {
                overall = "Failed";
            }

            DeviceRemediationResult res = new DeviceRemediationResult();
            res.TimestampUtc = DateTime.UtcNow.ToString("yyyy-MM-ddTHH:mm:ss'Z'", CultureInfo.InvariantCulture);
            res.ActorUpn = actorUpn ?? "";
            res.DryRun = options.DryRun;
            res.MachineId = machine.Id;
            res.ComputerDnsName = machine.ComputerDnsName;
            res.AadDeviceId = machine.AadDeviceId ?? "";
            res.DaysInactive = machine.DaysInactive;
            res.OffboardStatus = offboardStatus;
            res.OffboardActionId = offboardActionId;
            res.TagStatus = tagStatus;
            res.IntuneStatus = intuneStatus;
            res.EntraStatus = entraStatus;
            res.OverallStatus = overall;
            res.ErrorMessage = string.Join(" | ", errors.ToArray());
            return res;
        }
    }
}
