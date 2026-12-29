using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace MdeDeviceOffboarder
{
    internal sealed class StubHttpMessageHandler : HttpMessageHandler
    {
        private readonly Func<HttpRequestMessage, string, HttpResponseMessage> _fn;
        public readonly List<string> Calls = new List<string>();

        public StubHttpMessageHandler(Func<HttpRequestMessage, string, HttpResponseMessage> fn)
        {
            _fn = fn;
        }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            string body = request.Content != null ? await request.Content.ReadAsStringAsync() : "";
            Calls.Add(request.Method.Method + " " + request.RequestUri);
            return _fn(request, body);
        }
    }

    public static class SelfTest
    {
        private static void Assert(bool condition, string message)
        {
            if (!condition)
            {
                throw new InvalidOperationException("SelfTest assertion failed: " + message);
            }
        }

        public static int Run()
        {
            string tmpDir = Path.Combine(Path.GetTempPath(), "mde_native_selftest_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(tmpDir);
            try
            {
                TestTimestampsAndFilters();
                TestPkceScopeIsolationAndDpapi(tmpDir);
                TestMdeAndGraphClientsAsync().GetAwaiter().GetResult();
                TestWorkflowDryRunAndLiveAsync(tmpDir).GetAwaiter().GetResult();
                int uiFilteredCount = TestWinFormsDemoAndLayoutEndToEnd(tmpDir);

                Console.WriteLine(string.Format("NATIVE_EXE_SELF_TEST_OK: checks=9, demo_filtered={0}", uiFilteredCount));
                Console.Out.Flush();
                return 0;
            }
            finally
            {
                try { Directory.Delete(tmpDir, true); } catch { }
            }
        }

        private static void TestTimestampsAndFilters()
        {
            DateTime? dt = TimestampHelper.ParseUtc("2026-10-01T08:15:30.1234567Z");
            Assert(dt.HasValue && dt.Value.Year == 2026 && dt.Value.Month == 10 && dt.Value.Day == 1, "7-digit .NET UTC parse");
            Assert(!TimestampHelper.ParseUtc("").HasValue, "Empty timestamp returns null");
            Assert(!TimestampHelper.ParseUtc("not-a-date").HasValue, "Invalid timestamp returns null");

            DateTime now = new DateTime(2026, 11, 13, 12, 0, 0, DateTimeKind.Utc);
            Dictionary<string, object> raw = new Dictionary<string, object>();
            raw["id"] = "m1";
            raw["computerDnsName"] = "WS-01.contoso.local";
            raw["healthStatus"] = "Inactive";
            raw["onboardingStatus"] = "Onboarded";
            raw["lastSeen"] = now.AddDays(-45).ToString("yyyy-MM-ddTHH:mm:ss'Z'");
            raw["machineTags"] = new object[] { "Finance", "Legacy" };
            MachineRecord rec = MachineRecord.FromDictionary(raw, now);
            Assert(rec.DaysInactive == 45, "DaysInactive == 45");
            Assert(rec.IsOnboarded, "IsOnboarded true");
            Assert(rec.HasTag("finance"), "Case-insensitive tag match");

            List<MachineRecord> pool = new List<MachineRecord>();
            pool.Add(rec);
            MachineRecord tagged = new MachineRecord();
            tagged.Id = "m2";
            tagged.ComputerDnsName = "OLD-02";
            tagged.HealthStatus = "Inactive";
            tagged.OnboardingStatus = "Onboarded";
            tagged.DaysInactive = 90;
            tagged.MachineTags.Add("Offboarded");
            pool.Add(tagged);

            MachineRecord unmanaged = new MachineRecord();
            unmanaged.Id = "m3";
            unmanaged.ComputerDnsName = "UNMANAGED-03";
            unmanaged.HealthStatus = "Inactive";
            unmanaged.OnboardingStatus = "CanBeOnboarded";
            unmanaged.DaysInactive = 50;
            pool.Add(unmanaged);

            List<MachineRecord> filtered = MachineFilter.Apply(pool, new MachineFilterCriteria());
            Assert(filtered.Count == 1 && filtered[0].Id == "m1", "Default filter excludes tagged & non-onboarded");
        }

        private static void TestPkceScopeIsolationAndDpapi(string tmpDir)
        {
            string challenge = PkceHelper.ComputeS256Challenge("dBjftJeZ4CVP-mB92K27uhbUJU1p1r_wW1gFWFOEjXk");
            Assert(challenge == "E9Melhoa2OwvFrEMTJguCHaoeK1t8URWbuGJSstw-cM", "PKCE RFC 7636 S256 vector");

            CloudProfile profile = CloudProfiles.GetOrDefault("Commercial (Global)");
            List<string> mdeScopes = OAuthManager.BuildMdeScopes(profile, false);
            List<string> graphScopes = OAuthManager.BuildGraphScopes(profile, true, true);
            for (int i = 0; i < mdeScopes.Count; i++)
            {
                Assert(!mdeScopes[i].Contains("graph.microsoft.com"), "MDE scopes isolated from Graph");
            }
            for (int i = 0; i < graphScopes.Count; i++)
            {
                Assert(!graphScopes[i].Contains("securitycenter.microsoft.com"), "Graph scopes isolated from MDE");
            }

            string dpapiPath = Path.Combine(tmpDir, "test_cache.dpapi");
            PersistedTokenState state = new PersistedTokenState();
            state.RefreshToken = "rt-secret-value";
            state.Upn = "secops@contoso.com";
            state.DisplayName = "SecOps";
            state.TenantId = "tid-1";
            state.Authority = "https://login.microsoftonline.com/tid-1";
            OAuthManager.SaveDpapiState(dpapiPath, state);
            PersistedTokenState loaded = OAuthManager.LoadDpapiState(dpapiPath);
            Assert(loaded != null && loaded.RefreshToken == "rt-secret-value" && loaded.Upn == "secops@contoso.com", "DPAPI round-trip");
        }

        private static async Task TestMdeAndGraphClientsAsync()
        {
            int page1Attempt = 0;
            StubHttpMessageHandler mdeHandler = new StubHttpMessageHandler(delegate(HttpRequestMessage req, string body)
            {
                string u = req.RequestUri.ToString();
                if (u.Contains("machines?$top=5000"))
                {
                    page1Attempt++;
                    if (page1Attempt == 1)
                    {
                        HttpResponseMessage r429 = new HttpResponseMessage((HttpStatusCode)429);
                        r429.Headers.Add("Retry-After", "1");
                        r429.Content = new StringContent("{\"error\":{\"message\":\"Rate limit\"}}", Encoding.UTF8, "application/json");
                        return r429;
                    }
                    return new HttpResponseMessage(HttpStatusCode.OK)
                    {
                        Content = new StringContent(
                            "{\"value\":[{\"id\":\"m1\",\"computerDnsName\":\"PC-1\",\"healthStatus\":\"Inactive\",\"onboardingStatus\":\"Onboarded\"}],\"@odata.nextLink\":\"https://api.security.microsoft.com/api/machines?$skiptoken=p2\"}",
                            Encoding.UTF8, "application/json")
                    };
                }
                if (u.Contains("$skiptoken=p2"))
                {
                    return new HttpResponseMessage(HttpStatusCode.OK)
                    {
                        Content = new StringContent(
                            "{\"value\":[{\"id\":\"m2\",\"computerDnsName\":\"PC-2\",\"healthStatus\":\"Inactive\",\"onboardingStatus\":\"Onboarded\"}]}",
                            Encoding.UTF8, "application/json")
                    };
                }
                if (u.EndsWith("/m1/offboard"))
                {
                    Assert(body.Contains("\"Comment\":\"Test offboard\""), "PascalCase Comment in offboard body");
                    return new HttpResponseMessage(HttpStatusCode.Created)
                    {
                        Content = new StringContent("{\"id\":\"act-1\",\"status\":\"Pending\"}", Encoding.UTF8, "application/json")
                    };
                }
                if (u.EndsWith("/m2/offboard"))
                {
                    return new HttpResponseMessage(HttpStatusCode.BadRequest)
                    {
                        Content = new StringContent("{\"error\":{\"code\":\"InvalidInput\",\"message\":\"Pending action already exists\"}}", Encoding.UTF8, "application/json")
                    };
                }
                if (u.EndsWith("/m1/tags"))
                {
                    Assert(body.Contains("\"Value\":\"Offboarded\"") && body.Contains("\"Action\":\"Add\""), "PascalCase Value+Action in tags body");
                    return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("{}", Encoding.UTF8, "application/json") };
                }
                throw new InvalidOperationException("Unexpected MDE URI: " + u);
            });

            MdeClient mde = new MdeClient(
                "https://api.security.microsoft.com",
                delegate { return Task.FromResult("mde-token"); },
                mdeHandler,
                delegate(TimeSpan d, CancellationToken ct) { return Task.FromResult(0); });

            List<MachineRecord> machines = await mde.ListMachinesAsync(null, CancellationToken.None);
            Assert(machines.Count == 2 && machines[0].Id == "m1" && machines[1].Id == "m2", "MDE pagination + 429 retry");
            KeyValuePair<string, string> off1 = await mde.OffboardMachineAsync("m1", "Test offboard", CancellationToken.None);
            Assert(off1.Key == "Pending" && off1.Value == "act-1", "MDE offboard created");
            KeyValuePair<string, string> off2 = await mde.OffboardMachineAsync("m2", "Test offboard", CancellationToken.None);
            Assert(off2.Key == "AlreadyPending", "MDE 400 Pending mapped to AlreadyPending");
            string tagRes = await mde.AddMachineTagAsync("m1", "Offboarded", CancellationToken.None);
            Assert(tagRes == "Tagged 'Offboarded'", "MDE tag added");

            string guid = "22222222-2222-4222-8222-222222222203";
            StubHttpMessageHandler graphHandler = new StubHttpMessageHandler(delegate(HttpRequestMessage req, string body)
            {
                string u = req.RequestUri.ToString();
                if (req.Method == HttpMethod.Get && u.Contains("azureADDeviceId eq '" + guid + "'"))
                {
                    return new HttpResponseMessage(HttpStatusCode.OK)
                    {
                        Content = new StringContent("{\"value\":[{\"id\":\"intune-99\"}]}", Encoding.UTF8, "application/json")
                    };
                }
                if (req.Method == HttpMethod.Delete && u.EndsWith("/deviceManagement/managedDevices/intune-99"))
                {
                    return new HttpResponseMessage(HttpStatusCode.NoContent);
                }
                if (req.Method == HttpMethod.Get && u.Contains("deviceId eq '" + guid + "'"))
                {
                    return new HttpResponseMessage(HttpStatusCode.OK)
                    {
                        Content = new StringContent("{\"value\":[{\"id\":\"entra-88\"}]}", Encoding.UTF8, "application/json")
                    };
                }
                if (req.Method == HttpMethod.Delete && u.EndsWith("/devices/entra-88"))
                {
                    return new HttpResponseMessage(HttpStatusCode.NoContent);
                }
                throw new InvalidOperationException("Unexpected Graph URI: " + u);
            });

            GraphClient graph = new GraphClient(
                "https://graph.microsoft.com/v1.0",
                delegate { return Task.FromResult("graph-token"); },
                graphHandler,
                delegate(TimeSpan d, CancellationToken ct) { return Task.FromResult(0); });

            Assert(await graph.DeleteIntuneDevicesByAadIdAsync(guid, CancellationToken.None) == "Deleted from Intune (1)", "Intune deletion");
            Assert(await graph.DeleteEntraDevicesByAadIdAsync(guid, CancellationToken.None) == "Deleted from Entra ID (1)", "Entra deletion");
            int callsBefore = graphHandler.Calls.Count;
            Assert(await graph.DeleteIntuneDevicesByAadIdAsync("", CancellationToken.None) == "Skipped (No Entra Device ID)", "Empty GUID skipped");
            Assert(await graph.DeleteEntraDevicesByAadIdAsync("not-a-guid", CancellationToken.None) == "Skipped (No Entra Device ID)", "Invalid GUID skipped");
            Assert(graphHandler.Calls.Count == callsBefore, "No Graph calls made for invalid GUID");
        }

        private static async Task TestWorkflowDryRunAndLiveAsync(string tmpDir)
        {
            DemoMdeClient demoMde = new DemoMdeClient();
            DemoGraphClient demoGraph = new DemoGraphClient();
            List<MachineRecord> all = await demoMde.ListMachinesAsync(null, CancellationToken.None);
            List<MachineRecord> targets = all.FindAll(delegate(MachineRecord m) { return m.Id == "mde-0003-inact-fin-lt12"; });
            Assert(targets.Count == 1, "Found target demo device");

            OffboardWorkflowRunner runner = new OffboardWorkflowRunner(Path.Combine(tmpDir, "wf_logs"), delegate(TimeSpan t, CancellationToken c) { return Task.FromResult(0); });

            RemediationOptions dryOpts = new RemediationOptions();
            dryOpts.DryRun = true;
            dryOpts.EnableIntuneDelete = true;
            dryOpts.EnableEntraDelete = true;
            BatchRunOutput dryOut = await runner.RunBatchAsync(targets, dryOpts, "tester@contoso.com", demoMde, demoGraph, null, null, CancellationToken.None, 0);
            Assert(dryOut.Results.Count == 1 && dryOut.Results[0].OverallStatus == "Dry-Run OK", "Workflow Dry-Run OK");
            Assert(!targets[0].HasTag("Offboarded"), "Dry-Run did not mutate tag");

            RemediationOptions liveOpts = new RemediationOptions();
            liveOpts.DryRun = false;
            liveOpts.EnableIntuneDelete = true;
            liveOpts.EnableEntraDelete = true;
            BatchRunOutput liveOut = await runner.RunBatchAsync(targets, liveOpts, "tester@contoso.com", demoMde, demoGraph, null, null, CancellationToken.None, 0);
            Assert(liveOut.Results.Count == 1 && liveOut.Results[0].OverallStatus == "Succeeded", "Workflow Live Succeeded");
            Assert(targets[0].HasTag("Offboarded"), "Live run applied Offboarded tag");
            Assert(File.Exists(liveOut.AuditPaths.CsvPath) && File.Exists(liveOut.AuditPaths.JsonPath), "CSV + JSON audit logs created");
        }

        private static int TestWinFormsDemoAndLayoutEndToEnd(string tmpDir)
        {
            int filteredCount = 0;
            using (MainForm form = new MainForm(false))
            {
                form.AuditDir = Path.Combine(tmpDir, "ui_logs");
                form.ShowInTaskbar = false;
                form.Opacity = 0;
                form.Show();
                Application.DoEvents();

                // Audit layout at default size (empty state)
                AssertNoSiblingOverlapsOrClipping(form, "MainForm(Default, Empty)");

                form.EnterDemoModeAsync().GetAwaiter().GetResult();
                Application.DoEvents();

                // Audit layout at default size (populated demo state)
                AssertNoSiblingOverlapsOrClipping(form, "MainForm(Default, Demo)");

                // Resize down to MinimumSize and re-audit layout
                form.Size = form.MinimumSize;
                Application.DoEvents();
                AssertNoSiblingOverlapsOrClipping(form, "MainForm(MinimumSize, Demo)");

                filteredCount = form.FilteredMachines.Count;
                Assert(form.AllMachines.Count == 12, "MainForm loaded 12 demo machines");
                Assert(filteredCount == 6, "MainForm filtered 6 inactive onboarded untagged devices");

                form.ToggleSelection(form.FilteredMachines[0].Id);
                form.ToggleSelection(form.FilteredMachines[1].Id);
                Assert(form.SelectedIds.Count == 2, "Selected 2 devices");

                form.SetOptionsForSelfTest(true, false, false);
                form.StartRemediationBatchAsync(true).GetAwaiter().GetResult();
                Assert(form.LastBatchResults.Count == 2 && form.LastBatchResults[0].OverallStatus == "Dry-Run OK", "UI Dry-Run batch OK");

                form.SetOptionsForSelfTest(false, true, true);
                form.StartRemediationBatchAsync(true).GetAwaiter().GetResult();
                Assert(form.LastBatchResults.Count == 2 && form.LastBatchResults[0].OverallStatus == "Succeeded", "UI Live batch OK");

                string[] csvFiles = Directory.GetFiles(form.AuditDir, "audit_*.csv");
                string[] jsonFiles = Directory.GetFiles(form.AuditDir, "audit_*.json");
                Assert(csvFiles.Length >= 2 && jsonFiles.Length >= 2, "UI generated audit CSV + JSON files");
                form.Close();
            }

            // Audit all modal dialogs
            using (SetupGuideDialog dlg = new SetupGuideDialog())
            {
                dlg.ShowInTaskbar = false;
                dlg.Opacity = 0;
                dlg.Show();
                Application.DoEvents();
                AssertNoSiblingOverlapsOrClipping(dlg, "SetupGuideDialog");
                dlg.Close();
            }
            using (DeviceCodeDialog dlg = new DeviceCodeDialog("https://microsoft.com/devicelogin", "ABCD-1234", null))
            {
                dlg.ShowInTaskbar = false;
                dlg.Opacity = 0;
                dlg.Show();
                Application.DoEvents();
                AssertNoSiblingOverlapsOrClipping(dlg, "DeviceCodeDialog");
                dlg.Close();
            }
            using (ConfirmExecutionDialog dlg = new ConfirmExecutionDialog(
                2,
                new List<string> { "FIN-LT-044", "SALES-NB-209" },
                new List<string> { "MDE Offboard API", "Apply MDE Portal Tag 'Offboarded'" },
                true))
            {
                dlg.ShowInTaskbar = false;
                dlg.Opacity = 0;
                dlg.Show();
                Application.DoEvents();
                AssertNoSiblingOverlapsOrClipping(dlg, "ConfirmExecutionDialog");
                dlg.Close();
            }

            return filteredCount;
        }

        private static void AssertNoSiblingOverlapsOrClipping(Control root, string contextName)
        {
            if (root == null) { return; }

            // Check button height & mnemonic handling on current control
            Button btn = root as Button;
            if (btn != null && btn.Visible)
            {
                Assert(!btn.UseMnemonic || !btn.Text.Contains(" & "),
                    string.Format("{0}: Button '{1}' has UseMnemonic=true with '&'", contextName, btn.Text));
                Assert(btn.Height >= btn.Font.Height + 4,
                    string.Format("{0}: Button '{1}' height {2} < font height {3}+4", contextName, btn.Text, btn.Height, btn.Font.Height));
            }

            Label lbl = root as Label;
            if (lbl != null && lbl.Visible && lbl.Text.Contains(" & "))
            {
                Assert(!lbl.UseMnemonic,
                    string.Format("{0}: Label '{1}' has UseMnemonic=true with '&'", contextName, lbl.Text));
            }

            CheckBox chk = root as CheckBox;
            if (chk != null && chk.Visible && chk.Text.Contains(" & "))
            {
                Assert(!chk.UseMnemonic,
                    string.Format("{0}: CheckBox '{1}' has UseMnemonic=true with '&'", contextName, chk.Text));
            }

            // Skip overlap check for the centered empty-state overlay (it intentionally floats over an empty DataGridView)
            List<Control> visibleChildren = new List<Control>();
            foreach (Control child in root.Controls)
            {
                if (!child.Visible) { continue; }
                if (string.Equals(child.Name, "EmptyStateLabel", StringComparison.Ordinal))
                {
                    continue;
                }
                visibleChildren.Add(child);
            }

            for (int i = 0; i < visibleChildren.Count; i++)
            {
                for (int j = i + 1; j < visibleChildren.Count; j++)
                {
                    Control a = visibleChildren[i];
                    Control b = visibleChildren[j];
                    Rectangle ra = a.Bounds;
                    Rectangle rb = b.Bounds;
                    if (ra.Width <= 0 || ra.Height <= 0 || rb.Width <= 0 || rb.Height <= 0) { continue; }
                    if (ra.IntersectsWith(rb))
                    {
                        throw new InvalidOperationException(string.Format(
                            "{0}: Overlapping sibling controls in {1}: '{2}' {3} vs '{4}' {5}",
                            contextName,
                            root.GetType().Name,
                            string.IsNullOrEmpty(a.Text) ? a.GetType().Name : a.Text,
                            ra,
                            string.IsNullOrEmpty(b.Text) ? b.GetType().Name : b.Text,
                            rb));
                    }
                }
            }

            foreach (Control child in root.Controls)
            {
                if (child.Visible && !(child is DataGridView))
                {
                    AssertNoSiblingOverlapsOrClipping(child, contextName);
                }
            }
        }
    }
}
