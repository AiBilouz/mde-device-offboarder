using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace MdeDeviceOffboarder
{
    internal static class ThemePalette
    {
        public static readonly Color Bg = Color.FromArgb(241, 245, 249);
        public static readonly Color Surface = Color.White;
        public static readonly Color HeaderBg = Color.FromArgb(15, 23, 42);
        public static readonly Color HeaderFg = Color.FromArgb(248, 250, 252);
        public static readonly Color HeaderMuted = Color.FromArgb(203, 213, 225);
        public static readonly Color HeaderButtonBg = Color.FromArgb(51, 65, 85);
        public static readonly Color Border = Color.FromArgb(203, 213, 225);
        public static readonly Color Text = Color.FromArgb(15, 23, 42);
        public static readonly Color Muted = Color.FromArgb(71, 85, 105);
        public static readonly Color Primary = Color.FromArgb(0, 103, 184);
        public static readonly Color Danger = Color.FromArgb(196, 43, 28);
        public static readonly Color Success = Color.FromArgb(16, 124, 65);
        public static readonly Color Demo = Color.FromArgb(109, 40, 217);
        public static readonly Color InfoBg = Color.FromArgb(239, 246, 255);
        public static readonly Color WarnBg = Color.FromArgb(254, 242, 242);
        public static readonly Color RowAlt = Color.FromArgb(248, 250, 252);
        public static readonly Color RowPending = Color.FromArgb(255, 251, 235);
        public static readonly Color LogBg = Color.FromArgb(15, 23, 42);
        public static readonly Color LogFg = Color.FromArgb(226, 232, 240);
    }

    internal static class UiLayout
    {
        private const int EM_SETCUEBANNER = 0x1501;

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern IntPtr SendMessage(IntPtr hWnd, int msg, IntPtr wParam, string lParam);

        public static float GetScaleFactor(Control ctrl)
        {
            if (ctrl != null)
            {
                try
                {
                    using (Graphics g = ctrl.CreateGraphics())
                    {
                        if (g.DpiX > 0)
                        {
                            return Math.Max(1.0f, g.DpiX / 96.0f);
                        }
                    }
                }
                catch
                {
                }
            }
            return 1.0f;
        }

        public static int Scale(float scale, int logicalPx)
        {
            return (int)Math.Round(logicalPx * scale);
        }

        public static Padding ScalePadding(float scale, int left, int top, int right, int bottom)
        {
            return new Padding(
                Scale(scale, left),
                Scale(scale, top),
                Scale(scale, right),
                Scale(scale, bottom));
        }

        public static Size ScaleSize(float scale, int width, int height)
        {
            return new Size(Scale(scale, width), Scale(scale, height));
        }

        public static Label MakeLabel(string text, Font font, Color fg, bool autoSize)
        {
            Label lbl = new Label();
            lbl.Text = text;
            lbl.Font = font;
            lbl.ForeColor = fg;
            lbl.AutoSize = autoSize;
            lbl.UseMnemonic = false;
            return lbl;
        }

        public static Button MakeStyledButton(
            string text,
            Color bg,
            Color fg,
            bool bold,
            float scale,
            int padX,
            int padY,
            bool bordered)
        {
            Button btn = new Button();
            btn.Text = text;
            btn.UseMnemonic = false;
            btn.BackColor = bg;
            btn.ForeColor = fg;
            btn.Font = new Font("Segoe UI", 9f, bold ? FontStyle.Bold : FontStyle.Regular);
            btn.FlatStyle = FlatStyle.Flat;
            btn.FlatAppearance.BorderSize = bordered ? 1 : 0;
            if (bordered)
            {
                btn.FlatAppearance.BorderColor = ThemePalette.Border;
            }
            btn.AutoSize = true;
            btn.AutoSizeMode = AutoSizeMode.GrowAndShrink;
            btn.Padding = ScalePadding(scale, padX, padY, padX, padY);
            btn.MinimumSize = ScaleSize(scale, 0, 28);
            btn.Cursor = Cursors.Hand;
            return btn;
        }

        public static void SetPlaceholder(TextBox box, string placeholder)
        {
            if (box == null || string.IsNullOrEmpty(placeholder))
            {
                return;
            }
            if (box.IsHandleCreated)
            {
                try { SendMessage(box.Handle, EM_SETCUEBANNER, (IntPtr)1, placeholder); } catch { }
            }
            box.HandleCreated += delegate
            {
                try { SendMessage(box.Handle, EM_SETCUEBANNER, (IntPtr)1, placeholder); } catch { }
            };
        }
    }

    public sealed class DeviceCodeDialog : Form
    {
        private readonly string _verificationUri;
        private readonly string _userCode;
        private readonly Action _onCancel;
        private readonly Label _statusLabel;

        public DeviceCodeDialog(string verificationUri, string userCode, Action onCancel)
        {
            _verificationUri = string.IsNullOrWhiteSpace(verificationUri)
                ? "https://microsoft.com/devicelogin"
                : verificationUri;
            _userCode = userCode ?? "";
            _onCancel = onCancel;

            float s = UiLayout.GetScaleFactor(this);

            Text = "Sign In with Device Code";
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MaximizeBox = false;
            MinimizeBox = false;
            StartPosition = FormStartPosition.CenterParent;
            BackColor = ThemePalette.Surface;
            Font = new Font("Segoe UI", 9f);
            ClientSize = UiLayout.ScaleSize(s, 500, 310);
            MinimumSize = UiLayout.ScaleSize(s, 460, 280);

            TableLayoutPanel root = new TableLayoutPanel();
            root.Dock = DockStyle.Fill;
            root.ColumnCount = 1;
            root.RowCount = 8;
            root.Padding = UiLayout.ScalePadding(s, 18, 16, 18, 16);
            root.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));
            root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            root.RowStyles.Add(new RowStyle(SizeType.Percent, 100f));
            root.RowStyles.Add(new RowStyle(SizeType.AutoSize));

            Label title = UiLayout.MakeLabel(
                "Complete Sign-In in Your Browser",
                new Font("Segoe UI", 10.5f, FontStyle.Bold),
                ThemePalette.Text,
                true);
            title.Margin = UiLayout.ScalePadding(s, 0, 0, 0, 6);
            root.Controls.Add(title, 0, 0);

            Label desc = UiLayout.MakeLabel(
                "1. Click 'Copy Code & Open Browser' below (or open the URL manually).\r\n" +
                "2. Paste the code and sign in with your Microsoft 365 Security account.",
                Font,
                ThemePalette.Muted,
                true);
            desc.MaximumSize = new Size(UiLayout.Scale(s, 456), 0);
            desc.Margin = UiLayout.ScalePadding(s, 0, 0, 0, 10);
            root.Controls.Add(desc, 0, 1);

            Label urlLbl = UiLayout.MakeLabel("Verification URL:", Font, ThemePalette.Text, true);
            urlLbl.Margin = UiLayout.ScalePadding(s, 0, 0, 0, 2);
            root.Controls.Add(urlLbl, 0, 2);

            TextBox urlBox = new TextBox();
            urlBox.Text = _verificationUri;
            urlBox.ReadOnly = true;
            urlBox.Dock = DockStyle.Top;
            urlBox.Margin = UiLayout.ScalePadding(s, 0, 0, 0, 8);
            root.Controls.Add(urlBox, 0, 3);

            Label codeLbl = UiLayout.MakeLabel("One-Time Device Code:", Font, ThemePalette.Text, true);
            codeLbl.Margin = UiLayout.ScalePadding(s, 0, 0, 0, 2);
            root.Controls.Add(codeLbl, 0, 4);

            TextBox codeBox = new TextBox();
            codeBox.Text = _userCode;
            codeBox.ReadOnly = true;
            codeBox.TextAlign = HorizontalAlignment.Center;
            codeBox.Font = new Font("Consolas", 16f, FontStyle.Bold);
            codeBox.ForeColor = ThemePalette.Primary;
            codeBox.BackColor = ThemePalette.InfoBg;
            codeBox.Dock = DockStyle.Top;
            codeBox.Margin = UiLayout.ScalePadding(s, 0, 0, 0, 8);
            root.Controls.Add(codeBox, 0, 5);

            _statusLabel = UiLayout.MakeLabel(
                "Waiting for Microsoft Entra sign-in confirmation...",
                Font,
                ThemePalette.Muted,
                true);
            _statusLabel.Anchor = AnchorStyles.Left | AnchorStyles.Top;
            root.Controls.Add(_statusLabel, 0, 6);

            TableLayoutPanel btnRow = new TableLayoutPanel();
            btnRow.Dock = DockStyle.Fill;
            btnRow.AutoSize = true;
            btnRow.ColumnCount = 2;
            btnRow.RowCount = 1;
            btnRow.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));
            btnRow.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));

            Button openBtn = UiLayout.MakeStyledButton(
                "Copy Code & Open Browser",
                ThemePalette.Primary,
                Color.White,
                true,
                s,
                12,
                4,
                false);
            openBtn.Anchor = AnchorStyles.Left;
            openBtn.Click += delegate
            {
                try { Clipboard.SetText(_userCode); } catch { }
                _statusLabel.Text = string.Format("Code '{0}' copied. Opening browser...", _userCode);
                try { Process.Start(new ProcessStartInfo(_verificationUri) { UseShellExecute = true }); } catch { }
            };
            btnRow.Controls.Add(openBtn, 0, 0);

            Button cancelBtn = UiLayout.MakeStyledButton(
                "Cancel",
                ThemePalette.Surface,
                ThemePalette.Text,
                false,
                s,
                12,
                4,
                true);
            cancelBtn.Anchor = AnchorStyles.Right;
            cancelBtn.Click += delegate
            {
                if (_onCancel != null) { _onCancel(); }
                Close();
            };
            btnRow.Controls.Add(cancelBtn, 1, 0);

            root.Controls.Add(btnRow, 0, 7);
            Controls.Add(root);

            FormClosing += delegate(object sender, FormClosingEventArgs e)
            {
                if (e.CloseReason == CloseReason.UserClosing && _onCancel != null)
                {
                    _onCancel();
                }
            };
        }
    }

    public sealed class SetupGuideDialog : Form
    {
        private const string AzCliScript =
            "# Register Public Client App in Entra ID for M365 Defender Offboarder\r\n" +
            "az ad app create --display-name \"MDE-Inactive-Device-Offboarder\" \\\r\n" +
            "  --sign-in-audience AzureADMyOrg \\\r\n" +
            "  --is-fallback-public-client true \\\r\n" +
            "  --public-client-redirect-uris \"http://localhost\"\r\n\r\n" +
            "# Then in Entra Admin Center -> App registrations -> API permissions:\r\n" +
            "# 1. Add APIs my organization uses -> search \"WindowsDefenderATP\" -> Delegated:\r\n" +
            "#      - Machine.ReadWrite\r\n" +
            "#      - Machine.Offboard\r\n" +
            "# 2. (Optional, for Intune/Entra cleanup) Microsoft Graph -> Delegated:\r\n" +
            "#      - DeviceManagementManagedDevices.ReadWrite.All\r\n" +
            "#      - Directory.AccessAsUser.All\r\n" +
            "# 3. Grant admin consent for your organization (recommended).";

        private const string GuideText =
            "1. Register a Public Client Application in Microsoft Entra ID\r\n" +
            "   - Open https://entra.microsoft.com -> Identity -> Applications -> App registrations -> New registration.\r\n" +
            "   - Name: MDE-Inactive-Device-Offboarder.\r\n" +
            "   - Redirect URI: Platform = 'Mobile and desktop applications', URI = http://localhost\r\n" +
            "   - Authentication -> Advanced settings -> 'Allow public client flows' = Yes.\r\n" +
            "   - Copy Application (client) ID and Directory (tenant) ID into the top bar.\r\n\r\n" +
            "2. Required Delegated API Permissions (No Client Secret Needed)\r\n" +
            "   - API permissions -> Add a permission -> 'APIs my organization uses' -> search 'WindowsDefenderATP':\r\n" +
            "       * Machine.ReadWrite   (Read inventory, machine actions, and apply tags)\r\n" +
            "       * Machine.Offboard    (Trigger remote device offboarding)\r\n" +
            "   - Optional (if enabling Intune or Entra ID deletion):\r\n" +
            "       * Microsoft Graph -> Delegated -> DeviceManagementManagedDevices.ReadWrite.All\r\n" +
            "       * Microsoft Graph -> Delegated -> Directory.AccessAsUser.All\r\n" +
            "   - Click 'Grant admin consent' for your organization.\r\n\r\n" +
            "3. Required User RBAC Roles\r\n" +
            "   - Defender portal: Security Administrator (or RBAC role with View Data, Manage security setting, Offboard).\r\n" +
            "   - Intune / Entra cleanup: Intune Administrator or Cloud Device Administrator.\r\n\r\n" +
            "4. How 'Removal from Portal' Works in M365 Defender\r\n" +
            "   - Defender for Endpoint intentionally provides no hard-delete API for machine records;\r\n" +
            "     offboarded devices stay in inventory until your retention window expires (30-180 days).\r\n" +
            "   - This app triggers MDE Offboard AND applies a portal tag (default: 'Offboarded') so you\r\n" +
            "     can filter 'Tags does not contain Offboarded' in security.microsoft.com immediately,\r\n" +
            "     plus optionally removes stale objects from Intune and Entra ID.\r\n\r\n" +
            "--- Azure CLI Helper ---\r\n" + AzCliScript;

        public SetupGuideDialog()
        {
            float s = UiLayout.GetScaleFactor(this);

            Text = "Entra ID App Registration & Portal Removal Guide";
            StartPosition = FormStartPosition.CenterParent;
            BackColor = ThemePalette.Surface;
            Font = new Font("Segoe UI", 9f);
            ClientSize = UiLayout.ScaleSize(s, 780, 560);
            MinimumSize = UiLayout.ScaleSize(s, 620, 420);

            TableLayoutPanel root = new TableLayoutPanel();
            root.Dock = DockStyle.Fill;
            root.ColumnCount = 1;
            root.RowCount = 3;
            root.Padding = UiLayout.ScalePadding(s, 16, 14, 16, 14);
            root.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));
            root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            root.RowStyles.Add(new RowStyle(SizeType.Percent, 100f));
            root.RowStyles.Add(new RowStyle(SizeType.AutoSize));

            Label header = UiLayout.MakeLabel(
                "Setup Guide — Delegated Auth & MDE Portal Removal",
                new Font("Segoe UI", 10.5f, FontStyle.Bold),
                ThemePalette.Text,
                true);
            header.Margin = UiLayout.ScalePadding(s, 0, 0, 0, 8);
            root.Controls.Add(header, 0, 0);

            TextBox box = new TextBox();
            box.Multiline = true;
            box.ReadOnly = true;
            box.ScrollBars = ScrollBars.Vertical;
            box.Font = new Font("Consolas", 9f);
            box.BackColor = ThemePalette.RowAlt;
            box.Text = GuideText;
            box.Dock = DockStyle.Fill;
            box.SelectionStart = 0;
            box.SelectionLength = 0;
            root.Controls.Add(box, 0, 1);

            TableLayoutPanel footer = new TableLayoutPanel();
            footer.Dock = DockStyle.Fill;
            footer.AutoSize = true;
            footer.ColumnCount = 3;
            footer.RowCount = 1;
            footer.Margin = UiLayout.ScalePadding(s, 0, 10, 0, 0);
            footer.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            footer.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));
            footer.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));

            Button copyBtn = UiLayout.MakeStyledButton(
                "Copy Azure CLI Registration Script",
                ThemePalette.Primary,
                Color.White,
                true,
                s,
                12,
                4,
                false);
            footer.Controls.Add(copyBtn, 0, 0);

            Label copiedLbl = UiLayout.MakeLabel("", Font, ThemePalette.Success, true);
            copiedLbl.Anchor = AnchorStyles.Left;
            copiedLbl.Margin = UiLayout.ScalePadding(s, 10, 0, 10, 0);
            footer.Controls.Add(copiedLbl, 1, 0);

            Button closeBtn = UiLayout.MakeStyledButton(
                "Close",
                ThemePalette.Surface,
                ThemePalette.Text,
                false,
                s,
                14,
                4,
                true);
            closeBtn.Anchor = AnchorStyles.Right;
            closeBtn.Click += delegate { Close(); };
            footer.Controls.Add(closeBtn, 2, 0);

            copyBtn.Click += delegate
            {
                try { Clipboard.SetText(AzCliScript); } catch { }
                copiedLbl.Text = "Copied Azure CLI snippet to clipboard.";
            };

            root.Controls.Add(footer, 0, 2);
            Controls.Add(root);
        }
    }

    public sealed class ConfirmExecutionDialog : Form
    {
        public bool Confirmed { get; private set; }

        public ConfirmExecutionDialog(
            int deviceCount,
            List<string> sampleNames,
            List<string> actionsSummary,
            bool hasDestructiveGraph)
        {
            float s = UiLayout.GetScaleFactor(this);

            Text = "Confirm Live Device Offboarding";
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MaximizeBox = false;
            MinimizeBox = false;
            StartPosition = FormStartPosition.CenterParent;
            BackColor = ThemePalette.Surface;
            Font = new Font("Segoe UI", 9f);
            AutoSize = true;
            AutoSizeMode = AutoSizeMode.GrowAndShrink;
            MinimumSize = UiLayout.ScaleSize(s, 520, 260);

            int wrapWidth = UiLayout.Scale(s, 480);

            TableLayoutPanel root = new TableLayoutPanel();
            root.Dock = DockStyle.Fill;
            root.AutoSize = true;
            root.AutoSizeMode = AutoSizeMode.GrowAndShrink;
            root.ColumnCount = 1;
            root.Padding = UiLayout.ScalePadding(s, 18, 16, 18, 16);
            root.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));

            Label title = UiLayout.MakeLabel(
                string.Format("Confirm LIVE Execution for {0} Device(s)", deviceCount),
                new Font("Segoe UI", 10.5f, FontStyle.Bold),
                ThemePalette.Danger,
                true);
            title.Margin = UiLayout.ScalePadding(s, 0, 0, 0, 8);
            root.Controls.Add(title);

            int maxShow = Math.Min(5, sampleNames.Count);
            string sampleStr = string.Join(", ", sampleNames.GetRange(0, maxShow).ToArray());
            if (deviceCount > 5)
            {
                sampleStr += string.Format(", ... (+{0} more)", deviceCount - 5);
            }

            Label targetsLbl = UiLayout.MakeLabel("Target Devices: " + sampleStr, Font, ThemePalette.Text, true);
            targetsLbl.MaximumSize = new Size(wrapWidth, 0);
            targetsLbl.Margin = UiLayout.ScalePadding(s, 0, 0, 0, 8);
            root.Controls.Add(targetsLbl);

            Label actionsLbl = UiLayout.MakeLabel(
                "Actions to Execute:\r\n  - " + string.Join("\r\n  - ", actionsSummary.ToArray()),
                Font,
                ThemePalette.Text,
                true);
            actionsLbl.MaximumSize = new Size(wrapWidth, 0);
            actionsLbl.Margin = UiLayout.ScalePadding(s, 0, 0, 0, 10);
            root.Controls.Add(actionsLbl);

            if (hasDestructiveGraph)
            {
                Panel warnBox = new Panel();
                warnBox.BackColor = ThemePalette.WarnBg;
                warnBox.AutoSize = true;
                warnBox.Dock = DockStyle.Top;
                warnBox.Padding = UiLayout.ScalePadding(s, 10, 8, 10, 8);
                warnBox.Margin = UiLayout.ScalePadding(s, 0, 0, 0, 10);

                Label warnLbl = UiLayout.MakeLabel(
                    "WARNING: Intune and/or Entra ID deletion is enabled. Deleted directory/MDM objects cannot be undone.",
                    new Font("Segoe UI", 8.5f, FontStyle.Bold),
                    ThemePalette.Danger,
                    true);
                warnLbl.MaximumSize = new Size(wrapWidth - UiLayout.Scale(s, 24), 0);
                warnLbl.Dock = DockStyle.Fill;
                warnBox.Controls.Add(warnLbl);
                root.Controls.Add(warnBox);
            }

            Label promptLbl = UiLayout.MakeLabel("Type OFFBOARD below to confirm:", Font, ThemePalette.Text, true);
            promptLbl.Margin = UiLayout.ScalePadding(s, 0, 0, 0, 4);
            root.Controls.Add(promptLbl);

            TextBox phraseBox = new TextBox();
            phraseBox.Width = UiLayout.Scale(s, 230);
            phraseBox.Margin = UiLayout.ScalePadding(s, 0, 0, 0, 14);
            root.Controls.Add(phraseBox);

            TableLayoutPanel btnRow = new TableLayoutPanel();
            btnRow.Dock = DockStyle.Top;
            btnRow.AutoSize = true;
            btnRow.ColumnCount = 2;
            btnRow.RowCount = 1;
            btnRow.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));
            btnRow.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));

            Button confirmBtn = UiLayout.MakeStyledButton(
                "Confirm Live Execution",
                ThemePalette.Danger,
                Color.White,
                true,
                s,
                14,
                5,
                false);
            confirmBtn.Enabled = false;
            confirmBtn.Anchor = AnchorStyles.Left;
            confirmBtn.Click += delegate
            {
                Confirmed = true;
                DialogResult = DialogResult.OK;
                Close();
            };
            btnRow.Controls.Add(confirmBtn, 0, 0);

            Button cancelBtn = UiLayout.MakeStyledButton(
                "Cancel",
                ThemePalette.Surface,
                ThemePalette.Text,
                false,
                s,
                14,
                5,
                true);
            cancelBtn.Anchor = AnchorStyles.Right;
            cancelBtn.Click += delegate
            {
                Confirmed = false;
                DialogResult = DialogResult.Cancel;
                Close();
            };
            btnRow.Controls.Add(cancelBtn, 1, 0);

            root.Controls.Add(btnRow);
            Controls.Add(root);

            phraseBox.TextChanged += delegate
            {
                confirmBtn.Enabled = string.Equals(phraseBox.Text.Trim(), "OFFBOARD", StringComparison.OrdinalIgnoreCase);
            };
            AcceptButton = confirmBtn;
            CancelButton = cancelBtn;
        }
    }
}
