using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace MdeDeviceOffboarder
{
    public sealed class DoubleBufferedDataGridView : DataGridView
    {
        public DoubleBufferedDataGridView()
        {
            DoubleBuffered = true;
        }
    }

    public sealed class MainForm : Form
    {
        private AppSettings _settings;
        private OAuthManager _oauth;
        private IMdeClient _mdeClient;
        private IGraphClient _graphClient;
        private AuthSession _session;
        private bool _isDemoMode;

        private List<MachineRecord> _allMachines = new List<MachineRecord>();
        private List<MachineRecord> _filteredMachines = new List<MachineRecord>();
        private readonly Dictionary<string, MachineRecord> _machinesById =
            new Dictionary<string, MachineRecord>(StringComparer.OrdinalIgnoreCase);
        private readonly HashSet<string> _selectedIds =
            new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        private List<DeviceRemediationResult> _lastBatchResults = new List<DeviceRemediationResult>();
        private string _auditDir;

        private string _sortColumn = "DaysInactive";
        private bool _sortReverse = true;
        private bool _busy;
        private CancellationTokenSource _batchCts;
        private MachineRecord _inspectedMachine;
        private float _scale = 1.0f;
        private int _rightWrapWidth = 340;

        // Top auth bar controls
        private ComboBox _cloudCombo;
        private TextBox _tenantBox;
        private TextBox _clientIdBox;
        private CheckBox _defaultScopeChk;
        private Button _btnBrowser;
        private Button _btnDeviceCode;
        private Button _btnDemo;
        private Button _btnSetupGuide;
        private Button _btnSignOut;
        private Label _connBadge;

        // Filter & KPI controls
        private Label _kpiLabel;
        private Button _btnSelectAll;
        private Button _btnClearSel;
        private Button _btnExportCsv;
        private Button _btnRefresh;
        private CheckBox _chkInactive;
        private CheckBox _chkNoSensor;
        private CheckBox _chkImpaired;
        private NumericUpDown _minDaysSpin;
        private ComboBox _osCombo;
        private CheckBox _chkOnlyOnboarded;
        private CheckBox _chkHideTagged;
        private TextBox _searchBox;

        // Grid & Inspector/Remediation controls
        private DoubleBufferedDataGridView _grid;
        private Label _emptyStateLabel;
        private TableLayoutPanel _rightStack;
        private Label _infoCalloutLabel;
        private Label _inspName;
        private Label _inspMachineId;
        private Label _inspHealth;
        private Label _inspLastSeen;
        private Label _inspOs;
        private Label _inspRbac;
        private Label _inspOffboard;
        private Label _inspTags;
        private Label _inspAadId;

        private CheckBox _chkDryRun;
        private CheckBox _chkOffboard;
        private TextBox _commentBox;
        private CheckBox _chkTag;
        private TextBox _tagBox;
        private CheckBox _chkIntune;
        private CheckBox _chkEntra;
        private Button _btnExecute;
        private Button _btnCancel;
        private ProgressBar _progressBar;
        private Label _progressLabel;

        // Bottom log panel
        private TextBox _logBox;

        public MainForm(bool demoMode)
        {
            Text = "M365 Defender — Inactive Device Offboarder";
            Font = new Font("Segoe UI", 9f);
            BackColor = ThemePalette.Bg;
            ForeColor = ThemePalette.Text;

            try
            {
                Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath);
            }
            catch
            {
            }

            _scale = UiLayout.GetScaleFactor(this);

            Rectangle workArea = Screen.PrimaryScreen != null
                ? Screen.PrimaryScreen.WorkingArea
                : new Rectangle(0, 0, 1280, 720);

            int targetW = Math.Min(UiLayout.Scale(_scale, 1260), Math.Max(800, workArea.Width - UiLayout.Scale(_scale, 20)));
            int targetH = Math.Min(UiLayout.Scale(_scale, 760), Math.Max(560, workArea.Height - UiLayout.Scale(_scale, 16)));
            Size = new Size(targetW, targetH);

            int minW = Math.Min(UiLayout.Scale(_scale, 980), workArea.Width - 16);
            int minH = Math.Min(UiLayout.Scale(_scale, 580), workArea.Height - 16);
            MinimumSize = new Size(minW, minH);
            StartPosition = FormStartPosition.CenterScreen;

            _settings = AppSettings.Load(null);
            _auditDir = AuditExporter.GetDefaultLogsDir();

            BuildLayout();
            LoadSettingsToUi();
            UpdateActionButtonStyle();
            UpdateKpiBar();
            UpdateEmptyState();

            FormClosing += OnMainFormClosing;
            Shown += async delegate
            {
                if (demoMode)
                {
                    await EnterDemoModeAsync();
                }
                else
                {
                    Log("INFO", "Ready. Enter Tenant ID + App Client ID to sign in, or click 'Try Demo Mode'.");
                    await TryAutoRestoreSessionAsync();
                }
            };
        }

        // Exposed helpers for --self-test verification
        public List<MachineRecord> AllMachines { get { return _allMachines; } }
        public List<MachineRecord> FilteredMachines { get { return _filteredMachines; } }
        public HashSet<string> SelectedIds { get { return _selectedIds; } }
        public List<DeviceRemediationResult> LastBatchResults { get { return _lastBatchResults; } }
        public string AuditDir { get { return _auditDir; } set { _auditDir = value; } }

        private void BuildLayout()
        {
            Panel logPanel = BuildLogPanel();
            Control filterPanel = BuildFilterBar();
            Control headerPanel = BuildHeaderBar();
            Control centerSplit = BuildCenterSplit();

            Controls.Add(centerSplit);
            Controls.Add(filterPanel);
            Controls.Add(headerPanel);
            Controls.Add(logPanel);
        }

        private Control BuildHeaderBar()
        {
            TableLayoutPanel header = new TableLayoutPanel();
            header.Dock = DockStyle.Top;
            header.AutoSize = true;
            header.AutoSizeMode = AutoSizeMode.GrowAndShrink;
            header.ColumnCount = 1;
            header.RowCount = 2;
            header.BackColor = ThemePalette.HeaderBg;
            header.Padding = UiLayout.ScalePadding(_scale, 12, 6, 12, 6);
            header.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));
            header.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            header.RowStyles.Add(new RowStyle(SizeType.AutoSize));

            // Row 0: App Title + Status Badge + Utility Actions
            TableLayoutPanel row0 = new TableLayoutPanel();
            row0.Dock = DockStyle.Top;
            row0.AutoSize = true;
            row0.AutoSizeMode = AutoSizeMode.GrowAndShrink;
            row0.ColumnCount = 2;
            row0.RowCount = 1;
            row0.BackColor = ThemePalette.HeaderBg;
            row0.Margin = new Padding(0);
            row0.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));
            row0.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));

            Label title = UiLayout.MakeLabel(
                "M365 Defender — Inactive Device Offboarder",
                new Font("Segoe UI", 12f, FontStyle.Bold),
                ThemePalette.HeaderFg,
                true);
            title.Anchor = AnchorStyles.Left;
            title.Margin = new Padding(0);
            row0.Controls.Add(title, 0, 0);

            FlowLayoutPanel rightTop = new FlowLayoutPanel();
            rightTop.AutoSize = true;
            rightTop.AutoSizeMode = AutoSizeMode.GrowAndShrink;
            rightTop.WrapContents = false;
            rightTop.BackColor = ThemePalette.HeaderBg;
            rightTop.Anchor = AnchorStyles.Right;
            rightTop.Margin = new Padding(0);

            _connBadge = UiLayout.MakeLabel(
                "Not Connected",
                new Font("Segoe UI", 8.5f, FontStyle.Bold),
                ThemePalette.HeaderFg,
                true);
            _connBadge.BackColor = ThemePalette.HeaderButtonBg;
            _connBadge.Padding = UiLayout.ScalePadding(_scale, 10, 5, 10, 5);
            _connBadge.Margin = UiLayout.ScalePadding(_scale, 0, 2, 8, 2);
            rightTop.Controls.Add(_connBadge);

            _btnSetupGuide = UiLayout.MakeStyledButton(
                "Entra Setup Guide",
                ThemePalette.HeaderButtonBg,
                Color.White,
                false,
                _scale,
                10,
                4,
                false);
            _btnSetupGuide.Margin = UiLayout.ScalePadding(_scale, 0, 0, 6, 0);
            _btnSetupGuide.Click += delegate
            {
                using (SetupGuideDialog dlg = new SetupGuideDialog())
                {
                    dlg.ShowDialog(this);
                }
            };
            rightTop.Controls.Add(_btnSetupGuide);

            _btnSignOut = UiLayout.MakeStyledButton(
                "Sign Out",
                ThemePalette.HeaderButtonBg,
                Color.White,
                false,
                _scale,
                10,
                4,
                false);
            _btnSignOut.Margin = new Padding(0);
            _btnSignOut.Click += delegate { SignOut(); };
            rightTop.Controls.Add(_btnSignOut);

            row0.Controls.Add(rightTop, 1, 0);
            header.Controls.Add(row0, 0, 0);

            // Row 1: Cloud + Tenant + Client ID + .default + Sign-In Action Buttons (wraps cleanly if narrow)
            FlowLayoutPanel row1 = new FlowLayoutPanel();
            row1.Dock = DockStyle.Top;
            row1.AutoSize = true;
            row1.AutoSizeMode = AutoSizeMode.GrowAndShrink;
            row1.WrapContents = true;
            row1.BackColor = ThemePalette.HeaderBg;
            row1.Margin = UiLayout.ScalePadding(_scale, 0, 8, 0, 0);

            TableLayoutPanel fieldsGroup = new TableLayoutPanel();
            fieldsGroup.AutoSize = true;
            fieldsGroup.AutoSizeMode = AutoSizeMode.GrowAndShrink;
            fieldsGroup.ColumnCount = 7;
            fieldsGroup.RowCount = 1;
            fieldsGroup.BackColor = ThemePalette.HeaderBg;
            fieldsGroup.Margin = UiLayout.ScalePadding(_scale, 0, 0, 12, 2);
            for (int c = 0; c < 7; c++)
            {
                fieldsGroup.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            }
            fieldsGroup.RowStyles.Add(new RowStyle(SizeType.AutoSize));

            fieldsGroup.Controls.Add(MakeHeaderFieldLabel("Cloud:"), 0, 0);
            _cloudCombo = new ComboBox();
            _cloudCombo.DropDownStyle = ComboBoxStyle.DropDownList;
            _cloudCombo.Width = UiLayout.Scale(_scale, 150);
            _cloudCombo.Anchor = AnchorStyles.Left;
            _cloudCombo.Margin = UiLayout.ScalePadding(_scale, 0, 2, 10, 2);
            foreach (string name in CloudProfiles.All.Keys)
            {
                _cloudCombo.Items.Add(name);
            }
            fieldsGroup.Controls.Add(_cloudCombo, 1, 0);

            fieldsGroup.Controls.Add(MakeHeaderFieldLabel("Tenant:"), 2, 0);
            _tenantBox = new TextBox();
            _tenantBox.Width = UiLayout.Scale(_scale, 125);
            _tenantBox.Anchor = AnchorStyles.Left;
            _tenantBox.Margin = UiLayout.ScalePadding(_scale, 0, 2, 10, 2);
            UiLayout.SetPlaceholder(_tenantBox, "organizations or GUID");
            fieldsGroup.Controls.Add(_tenantBox, 3, 0);

            fieldsGroup.Controls.Add(MakeHeaderFieldLabel("Client ID:"), 4, 0);
            _clientIdBox = new TextBox();
            _clientIdBox.Width = UiLayout.Scale(_scale, 230);
            _clientIdBox.Anchor = AnchorStyles.Left;
            _clientIdBox.Margin = UiLayout.ScalePadding(_scale, 0, 2, 8, 2);
            UiLayout.SetPlaceholder(_clientIdBox, "Enter Entra App Client ID (GUID)");
            fieldsGroup.Controls.Add(_clientIdBox, 5, 0);

            _defaultScopeChk = new CheckBox();
            _defaultScopeChk.Text = ".default";
            _defaultScopeChk.UseMnemonic = false;
            _defaultScopeChk.ForeColor = ThemePalette.HeaderMuted;
            _defaultScopeChk.BackColor = ThemePalette.HeaderBg;
            _defaultScopeChk.AutoSize = true;
            _defaultScopeChk.Anchor = AnchorStyles.Left;
            _defaultScopeChk.Margin = UiLayout.ScalePadding(_scale, 0, 2, 0, 2);
            fieldsGroup.Controls.Add(_defaultScopeChk, 6, 0);

            row1.Controls.Add(fieldsGroup);

            FlowLayoutPanel signInBtns = new FlowLayoutPanel();
            signInBtns.AutoSize = true;
            signInBtns.AutoSizeMode = AutoSizeMode.GrowAndShrink;
            signInBtns.WrapContents = false;
            signInBtns.BackColor = ThemePalette.HeaderBg;
            signInBtns.Margin = new Padding(0);

            _btnBrowser = UiLayout.MakeStyledButton(
                "Sign In (Browser)",
                ThemePalette.Primary,
                Color.White,
                true,
                _scale,
                10,
                4,
                false);
            _btnBrowser.Margin = UiLayout.ScalePadding(_scale, 0, 0, 6, 0);
            _btnBrowser.Click += async delegate { await StartInteractiveSignInAsync(); };
            signInBtns.Controls.Add(_btnBrowser);

            _btnDeviceCode = UiLayout.MakeStyledButton(
                "Device Code",
                ThemePalette.HeaderButtonBg,
                Color.White,
                false,
                _scale,
                10,
                4,
                false);
            _btnDeviceCode.Margin = UiLayout.ScalePadding(_scale, 0, 0, 6, 0);
            _btnDeviceCode.Click += async delegate { await StartDeviceCodeSignInAsync(); };
            signInBtns.Controls.Add(_btnDeviceCode);

            _btnDemo = UiLayout.MakeStyledButton(
                "Try Demo Mode",
                ThemePalette.Demo,
                Color.White,
                true,
                _scale,
                10,
                4,
                false);
            _btnDemo.Margin = new Padding(0);
            _btnDemo.Click += async delegate { await EnterDemoModeAsync(); };
            signInBtns.Controls.Add(_btnDemo);

            row1.Controls.Add(signInBtns);
            header.Controls.Add(row1, 0, 1);

            return header;
        }

        private Label MakeHeaderFieldLabel(string text)
        {
            Label lbl = UiLayout.MakeLabel(
                text,
                new Font("Segoe UI", 8.5f, FontStyle.Bold),
                ThemePalette.HeaderMuted,
                true);
            lbl.Anchor = AnchorStyles.Left;
            lbl.Margin = UiLayout.ScalePadding(_scale, 0, 2, 4, 2);
            return lbl;
        }

        private Control BuildFilterBar()
        {
            TableLayoutPanel strip = new TableLayoutPanel();
            strip.Dock = DockStyle.Top;
            strip.AutoSize = true;
            strip.AutoSizeMode = AutoSizeMode.GrowAndShrink;
            strip.ColumnCount = 1;
            strip.RowCount = 2;
            strip.BackColor = ThemePalette.Bg;
            strip.Padding = UiLayout.ScalePadding(_scale, 12, 5, 12, 5);
            strip.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));
            strip.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            strip.RowStyles.Add(new RowStyle(SizeType.AutoSize));

            // Row 0: KPI summary + Inventory Action Buttons
            TableLayoutPanel kpiRow = new TableLayoutPanel();
            kpiRow.Dock = DockStyle.Top;
            kpiRow.AutoSize = true;
            kpiRow.AutoSizeMode = AutoSizeMode.GrowAndShrink;
            kpiRow.ColumnCount = 2;
            kpiRow.RowCount = 1;
            kpiRow.Margin = UiLayout.ScalePadding(_scale, 0, 0, 0, 4);
            kpiRow.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));
            kpiRow.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));

            _kpiLabel = UiLayout.MakeLabel(
                "Inventory: 0 onboarded (0 total) | Matching Filter: 0 | Offboard Actions: 0 | Selected: 0",
                new Font("Segoe UI", 9.5f, FontStyle.Bold),
                ThemePalette.Text,
                true);
            _kpiLabel.Anchor = AnchorStyles.Left;
            _kpiLabel.Margin = new Padding(0);
            kpiRow.Controls.Add(_kpiLabel, 0, 0);

            FlowLayoutPanel invBtns = new FlowLayoutPanel();
            invBtns.AutoSize = true;
            invBtns.AutoSizeMode = AutoSizeMode.GrowAndShrink;
            invBtns.WrapContents = false;
            invBtns.Anchor = AnchorStyles.Right;
            invBtns.Margin = new Padding(0);

            _btnSelectAll = UiLayout.MakeStyledButton("Select All Visible", ThemePalette.Surface, ThemePalette.Text, false, _scale, 9, 3, true);
            _btnSelectAll.Margin = UiLayout.ScalePadding(_scale, 0, 0, 5, 0);
            _btnSelectAll.Click += delegate { SelectAllVisible(); };
            invBtns.Controls.Add(_btnSelectAll);

            _btnClearSel = UiLayout.MakeStyledButton("Clear Selection", ThemePalette.Surface, ThemePalette.Text, false, _scale, 9, 3, true);
            _btnClearSel.Margin = UiLayout.ScalePadding(_scale, 0, 0, 5, 0);
            _btnClearSel.Click += delegate { ClearSelection(); };
            invBtns.Controls.Add(_btnClearSel);

            _btnExportCsv = UiLayout.MakeStyledButton("Export CSV", ThemePalette.Surface, ThemePalette.Text, false, _scale, 9, 3, true);
            _btnExportCsv.Margin = UiLayout.ScalePadding(_scale, 0, 0, 5, 0);
            _btnExportCsv.Click += delegate { ExportFilteredCsv(); };
            invBtns.Controls.Add(_btnExportCsv);

            _btnRefresh = UiLayout.MakeStyledButton("Refresh Devices", ThemePalette.Primary, Color.White, true, _scale, 10, 3, false);
            _btnRefresh.Margin = new Padding(0);
            _btnRefresh.Click += async delegate { await RefreshDevicesAsync(); };
            invBtns.Controls.Add(_btnRefresh);

            kpiRow.Controls.Add(invBtns, 1, 0);
            strip.Controls.Add(kpiRow, 0, 0);

            // Row 1: Wrapping Filter Card (dynamically measures wrapped height so 2nd line is never clipped on narrow windows)
            Panel filterCard = new Panel();
            filterCard.Dock = DockStyle.Top;
            filterCard.AutoSize = false;
            filterCard.Height = UiLayout.Scale(_scale, 36);
            filterCard.BackColor = ThemePalette.Surface;
            filterCard.BorderStyle = BorderStyle.FixedSingle;
            filterCard.Padding = UiLayout.ScalePadding(_scale, 6, 3, 6, 3);
            filterCard.Margin = new Padding(0);

            FlowLayoutPanel filterFlow = new FlowLayoutPanel();
            filterFlow.Dock = DockStyle.Fill;
            filterFlow.AutoSize = false;
            filterFlow.WrapContents = true;
            filterFlow.BackColor = ThemePalette.Surface;

            filterFlow.Controls.Add(MakeFilterLabel("Health:"));
            _chkInactive = MakeFilterCheck("Inactive", true);
            _chkNoSensor = MakeFilterCheck("NoSensorData", false);
            _chkImpaired = MakeFilterCheck("Impaired", false);
            filterFlow.Controls.Add(_chkInactive);
            filterFlow.Controls.Add(_chkNoSensor);
            filterFlow.Controls.Add(_chkImpaired);

            filterFlow.Controls.Add(MakeFilterDivider());

            filterFlow.Controls.Add(MakeFilterLabel("Min Days:"));
            _minDaysSpin = new NumericUpDown();
            _minDaysSpin.Minimum = 0;
            _minDaysSpin.Maximum = 3650;
            _minDaysSpin.Width = UiLayout.Scale(_scale, 46);
            _minDaysSpin.Margin = UiLayout.ScalePadding(_scale, 0, 2, 3, 2);
            _minDaysSpin.ValueChanged += delegate { ApplyFilters(); };
            filterFlow.Controls.Add(_minDaysSpin);

            AddDayPresetButton(filterFlow, "All", 0);
            AddDayPresetButton(filterFlow, "30d+", 30);
            AddDayPresetButton(filterFlow, "60d+", 60);
            AddDayPresetButton(filterFlow, "90d+", 90);

            filterFlow.Controls.Add(MakeFilterDivider());

            filterFlow.Controls.Add(MakeFilterLabel("OS:"));
            _osCombo = new ComboBox();
            _osCombo.DropDownStyle = ComboBoxStyle.DropDownList;
            _osCombo.Items.Add("All");
            _osCombo.SelectedIndex = 0;
            _osCombo.Width = UiLayout.Scale(_scale, 94);
            _osCombo.Margin = UiLayout.ScalePadding(_scale, 0, 2, 4, 2);
            _osCombo.SelectedIndexChanged += delegate { ApplyFilters(); };
            filterFlow.Controls.Add(_osCombo);

            _chkOnlyOnboarded = MakeFilterCheck("Only Onboarded", true);
            _chkHideTagged = MakeFilterCheck("Hide Tagged", true);
            filterFlow.Controls.Add(_chkOnlyOnboarded);
            filterFlow.Controls.Add(_chkHideTagged);

            filterFlow.Controls.Add(MakeFilterDivider());

            // Keep "Search:" label and TextBox paired so they never separate across wrap lines
            FlowLayoutPanel searchPair = new FlowLayoutPanel();
            searchPair.AutoSize = true;
            searchPair.AutoSizeMode = AutoSizeMode.GrowAndShrink;
            searchPair.WrapContents = false;
            searchPair.BackColor = ThemePalette.Surface;
            searchPair.Margin = new Padding(0);

            searchPair.Controls.Add(MakeFilterLabel("Search:"));
            _searchBox = new TextBox();
            _searchBox.Width = UiLayout.Scale(_scale, 118);
            _searchBox.Margin = UiLayout.ScalePadding(_scale, 0, 2, 0, 2);
            UiLayout.SetPlaceholder(_searchBox, "Host, ID, IP, tag...");
            _searchBox.TextChanged += delegate { ApplyFilters(); };
            searchPair.Controls.Add(_searchBox);
            filterFlow.Controls.Add(searchPair);

            filterCard.Controls.Add(filterFlow);
            Action syncFilterCardHeight = delegate
            {
                int availW = Math.Max(UiLayout.Scale(_scale, 200), filterCard.ClientSize.Width - filterCard.Padding.Horizontal);
                Size pref = filterFlow.GetPreferredSize(new Size(availW, 0));
                int neededH = Math.Max(UiLayout.Scale(_scale, 34), pref.Height + filterCard.Padding.Vertical + 2);
                if (filterCard.Height != neededH)
                {
                    filterCard.Height = neededH;
                }
            };
            filterCard.SizeChanged += delegate { syncFilterCardHeight(); };
            filterCard.Layout += delegate { syncFilterCardHeight(); };
            strip.Controls.Add(filterCard, 0, 1);

            return strip;
        }

        private Label MakeFilterLabel(string text)
        {
            Label lbl = UiLayout.MakeLabel(text, Font, ThemePalette.Muted, true);
            lbl.Margin = UiLayout.ScalePadding(_scale, 1, 5, 2, 3);
            return lbl;
        }

        private Panel MakeFilterDivider()
        {
            Panel sep = new Panel();
            sep.Width = 1;
            sep.Height = UiLayout.Scale(_scale, 18);
            sep.BackColor = ThemePalette.Border;
            sep.Margin = UiLayout.ScalePadding(_scale, 3, 3, 3, 3);
            return sep;
        }

        private CheckBox MakeFilterCheck(string text, bool checkedVal)
        {
            CheckBox chk = new CheckBox();
            chk.Text = text;
            chk.UseMnemonic = false;
            chk.Checked = checkedVal;
            chk.AutoSize = true;
            chk.BackColor = ThemePalette.Surface;
            chk.Margin = UiLayout.ScalePadding(_scale, 1, 4, 2, 2);
            chk.CheckedChanged += delegate { ApplyFilters(); };
            return chk;
        }

        private void AddDayPresetButton(FlowLayoutPanel row, string label, int days)
        {
            Button b = UiLayout.MakeStyledButton(label, ThemePalette.Bg, ThemePalette.Text, false, _scale, 4, 2, true);
            b.MinimumSize = UiLayout.ScaleSize(_scale, 0, 22);
            b.Margin = UiLayout.ScalePadding(_scale, 1, 1, 1, 1);
            b.Click += delegate { _minDaysSpin.Value = days; };
            row.Controls.Add(b);
        }

        private Control BuildCenterSplit()
        {
            Panel container = new Panel();
            container.Dock = DockStyle.Fill;
            container.Padding = UiLayout.ScalePadding(_scale, 12, 0, 12, 4);
            container.BackColor = ThemePalette.Bg;

            SplitContainer split = new SplitContainer();
            split.Dock = DockStyle.Fill;
            split.Orientation = Orientation.Vertical;
            split.SplitterWidth = UiLayout.Scale(_scale, 7);

            // Left panel: Device DataGridView + Empty State Label
            Panel leftCard = new Panel();
            leftCard.Dock = DockStyle.Fill;
            leftCard.BackColor = ThemePalette.Surface;
            leftCard.BorderStyle = BorderStyle.FixedSingle;

            _grid = new DoubleBufferedDataGridView();
            _grid.Dock = DockStyle.Fill;
            _grid.AllowUserToAddRows = false;
            _grid.AllowUserToDeleteRows = false;
            _grid.AllowUserToResizeRows = false;
            _grid.AutoGenerateColumns = false;
            _grid.BackgroundColor = ThemePalette.Surface;
            _grid.BorderStyle = BorderStyle.None;
            _grid.CellBorderStyle = DataGridViewCellBorderStyle.SingleHorizontal;
            _grid.ColumnHeadersHeightSizeMode = DataGridViewColumnHeadersHeightSizeMode.DisableResizing;
            _grid.ColumnHeadersHeight = UiLayout.Scale(_scale, 32);
            _grid.EnableHeadersVisualStyles = false;
            _grid.ColumnHeadersDefaultCellStyle.BackColor = Color.FromArgb(226, 232, 240);
            _grid.ColumnHeadersDefaultCellStyle.ForeColor = ThemePalette.Text;
            _grid.ColumnHeadersDefaultCellStyle.Font = new Font("Segoe UI", 8.5f, FontStyle.Bold);
            _grid.ColumnHeadersDefaultCellStyle.Padding = UiLayout.ScalePadding(_scale, 4, 0, 4, 0);
            _grid.DefaultCellStyle.Padding = UiLayout.ScalePadding(_scale, 3, 0, 3, 0);
            _grid.GridColor = Color.FromArgb(226, 232, 240);
            _grid.MultiSelect = false;
            _grid.RowHeadersVisible = false;
            _grid.SelectionMode = DataGridViewSelectionMode.FullRowSelect;
            _grid.RowTemplate.Height = UiLayout.Scale(_scale, 27);

            AddGridCheckColumn("Sel", "Sel", UiLayout.Scale(_scale, 42));
            AddGridTextColumn("DisplayName", "Device Name", UiLayout.Scale(_scale, 172));
            AddGridTextColumn("HealthStatus", "Health Status", UiLayout.Scale(_scale, 94));
            AddGridTextColumn("DaysInactive", "Days Inactive", UiLayout.Scale(_scale, 102), DataGridViewContentAlignment.MiddleRight);
            AddGridTextColumn("LastSeen", "Last Seen (UTC)", UiLayout.Scale(_scale, 132));
            AddGridTextColumn("OsPlatform", "OS Platform", UiLayout.Scale(_scale, 104));
            AddGridTextColumn("OnboardingStatus", "Onboarding", UiLayout.Scale(_scale, 90));
            AddGridTextColumn("OffboardAction", "Offboard Action", UiLayout.Scale(_scale, 108));
            AddGridTextColumn("Tags", "Portal Tags", UiLayout.Scale(_scale, 118));
            AddGridTextColumn("AadDeviceId", "Entra Device ID", UiLayout.Scale(_scale, 215));

            _grid.CellContentClick += OnGridCellContentClick;
            _grid.CellClick += OnGridCellClick;
            _grid.ColumnHeaderMouseClick += OnGridColumnHeaderClick;
            _grid.SelectionChanged += OnGridSelectionChanged;
            _grid.KeyDown += OnGridKeyDown;

            _emptyStateLabel = UiLayout.MakeLabel(
                "No devices loaded yet.\r\n\r\n" +
                "Enter your Entra Tenant ID + App Client ID above to sign in,\r\n" +
                "or click 'Try Demo Mode' to explore with 12 simulated devices.",
                new Font("Segoe UI", 9.5f),
                ThemePalette.Muted,
                false);
            _emptyStateLabel.Name = "EmptyStateLabel";
            _emptyStateLabel.Dock = DockStyle.None;
            _emptyStateLabel.TextAlign = ContentAlignment.MiddleCenter;
            _emptyStateLabel.BackColor = ThemePalette.InfoBg;
            _emptyStateLabel.BorderStyle = BorderStyle.FixedSingle;
            _emptyStateLabel.Padding = UiLayout.ScalePadding(_scale, 16, 12, 16, 12);
            _emptyStateLabel.Size = UiLayout.ScaleSize(_scale, 460, 118);

            // Place empty-state overlay directly inside _grid so WS_CLIPCHILDREN keeps it above the blank grid canvas
            _grid.Controls.Add(_emptyStateLabel);
            _emptyStateLabel.BringToFront();
            _grid.Resize += delegate { CenterEmptyStateLabel(); };

            leftCard.Controls.Add(_grid);
            split.Panel1.Controls.Add(leftCard);

            // Right panel: Scrollable AutoSize Card Stack
            Panel rightOuter = new Panel();
            rightOuter.Dock = DockStyle.Fill;
            rightOuter.BackColor = ThemePalette.Surface;
            rightOuter.BorderStyle = BorderStyle.FixedSingle;
            rightOuter.AutoScroll = true;

            _rightWrapWidth = UiLayout.Scale(_scale, 460);
            _rightStack = new TableLayoutPanel();
            _rightStack.Location = new Point(0, 0);
            _rightStack.Width = UiLayout.Scale(_scale, 460);
            _rightStack.MinimumSize = new Size(UiLayout.Scale(_scale, 340), 0);
            _rightStack.MaximumSize = new Size(UiLayout.Scale(_scale, 900), 0);
            _rightStack.AutoSize = true;
            _rightStack.AutoSizeMode = AutoSizeMode.GrowAndShrink;
            _rightStack.ColumnCount = 1;
            _rightStack.BackColor = ThemePalette.Surface;
            _rightStack.Padding = UiLayout.ScalePadding(_scale, 10, 5, 10, 5);
            _rightStack.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));

            BuildInspectorSection(_rightStack);
            BuildDivider(_rightStack);
            BuildRemediationSection(_rightStack);

            rightOuter.Controls.Add(_rightStack);
            Action syncRightWidth = delegate
            {
                int clientW = rightOuter.ClientSize.Width;
                if (clientW < 60) { return; }
                int avail = Math.Max(120, clientW - 2);
                int calloutPad = (_infoCalloutLabel != null && _infoCalloutLabel.Parent != null)
                    ? _infoCalloutLabel.Parent.Padding.Horizontal
                    : 12;
                if (_infoCalloutLabel != null)
                {
                    _infoCalloutLabel.MaximumSize = new Size(Math.Max(120, avail - _rightStack.Padding.Horizontal - calloutPad - 4), 0);
                }
                if (_rightStack.MinimumSize.Width != avail || _rightStack.MaximumSize.Width != avail)
                {
                    _rightStack.MinimumSize = new Size(avail, 0);
                    _rightStack.MaximumSize = new Size(avail, 0);
                }
                _rightStack.Width = avail;

                if (_rightStack.PreferredSize.Height > rightOuter.ClientSize.Height)
                {
                    int availScroll = Math.Max(120, clientW - SystemInformation.VerticalScrollBarWidth - 4);
                    if (_infoCalloutLabel != null)
                    {
                        _infoCalloutLabel.MaximumSize = new Size(Math.Max(120, availScroll - _rightStack.Padding.Horizontal - calloutPad - 4), 0);
                    }
                    if (_rightStack.MinimumSize.Width != availScroll || _rightStack.MaximumSize.Width != availScroll)
                    {
                        _rightStack.MinimumSize = new Size(availScroll, 0);
                        _rightStack.MaximumSize = new Size(availScroll, 0);
                    }
                    _rightStack.Width = availScroll;
                }
                _rightWrapWidth = Math.Max(120, _rightStack.Width - _rightStack.Padding.Horizontal - 4);
            };
            rightOuter.Resize += delegate { syncRightWidth(); };

            split.Panel2.Controls.Add(rightOuter);

            split.SizeChanged += delegate
            {
                int minRight = UiLayout.Scale(_scale, 390);
                int minLeft = UiLayout.Scale(_scale, 420);
                if (split.Width > minLeft + minRight + 40)
                {
                    split.Panel1MinSize = minLeft;
                    split.Panel2MinSize = minRight;
                    int desiredLeft = (int)(split.Width * 0.58);
                    int clamped = Math.Max(minLeft, Math.Min(desiredLeft, split.Width - minRight));
                    try { split.SplitterDistance = clamped; } catch { }
                }
                syncRightWidth();
            };

            container.Controls.Add(split);
            return container;
        }

        private void CenterEmptyStateLabel()
        {
            if (_emptyStateLabel == null || _grid == null)
            {
                return;
            }
            int headerH = _grid.ColumnHeadersVisible ? _grid.ColumnHeadersHeight : 0;
            int hScrollReserve = UiLayout.Scale(_scale, 20);
            int availW = Math.Max(0, _grid.ClientSize.Width);
            int availH = Math.Max(0, _grid.ClientSize.Height - headerH - hScrollReserve);
            int w = Math.Min(UiLayout.Scale(_scale, 460), Math.Max(UiLayout.Scale(_scale, 180), availW - UiLayout.Scale(_scale, 28)));
            int h = Math.Min(UiLayout.Scale(_scale, 118), Math.Max(UiLayout.Scale(_scale, 64), availH - UiLayout.Scale(_scale, 16)));
            _emptyStateLabel.Size = new Size(w, h);
            _emptyStateLabel.Location = new Point(
                Math.Max(0, (availW - w) / 2),
                headerH + Math.Max(0, (availH - h) / 2));
        }

        private void AddGridCheckColumn(string name, string header, int width)
        {
            DataGridViewCheckBoxColumn col = new DataGridViewCheckBoxColumn();
            col.Name = name;
            col.HeaderText = header;
            col.Width = width;
            col.ReadOnly = true;
            col.SortMode = DataGridViewColumnSortMode.Programmatic;
            _grid.Columns.Add(col);
        }

        private void AddGridTextColumn(
            string name,
            string header,
            int width,
            DataGridViewContentAlignment align = DataGridViewContentAlignment.MiddleLeft)
        {
            DataGridViewTextBoxColumn col = new DataGridViewTextBoxColumn();
            col.Name = name;
            col.HeaderText = header;
            col.Width = width;
            col.ReadOnly = true;
            col.SortMode = DataGridViewColumnSortMode.Programmatic;
            col.DefaultCellStyle.Alignment = align;
            _grid.Columns.Add(col);
        }

        private void BuildInspectorSection(TableLayoutPanel stack)
        {
            TableLayoutPanel hdrRow = new TableLayoutPanel();
            hdrRow.Dock = DockStyle.Top;
            hdrRow.AutoSize = true;
            hdrRow.AutoSizeMode = AutoSizeMode.GrowAndShrink;
            hdrRow.ColumnCount = 2;
            hdrRow.RowCount = 1;
            hdrRow.Margin = UiLayout.ScalePadding(_scale, 0, 0, 0, 4);
            hdrRow.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));
            hdrRow.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));

            Label hdr = UiLayout.MakeLabel(
                "Device Inspector",
                new Font("Segoe UI", 9.5f, FontStyle.Bold),
                ThemePalette.Text,
                true);
            hdr.Anchor = AnchorStyles.Left;
            hdr.Margin = new Padding(0);
            hdrRow.Controls.Add(hdr, 0, 0);

            FlowLayoutPanel copyRow = new FlowLayoutPanel();
            copyRow.AutoSize = true;
            copyRow.AutoSizeMode = AutoSizeMode.GrowAndShrink;
            copyRow.WrapContents = false;
            copyRow.Anchor = AnchorStyles.Right;
            copyRow.Margin = new Padding(0);

            Button copyMde = UiLayout.MakeStyledButton("Copy MDE ID", ThemePalette.Bg, ThemePalette.Text, false, _scale, 8, 2, true);
            copyMde.MinimumSize = UiLayout.ScaleSize(_scale, 0, 22);
            copyMde.Margin = UiLayout.ScalePadding(_scale, 0, 0, 4, 0);
            copyMde.Click += delegate
            {
                if (_inspectedMachine != null && !string.IsNullOrEmpty(_inspectedMachine.Id))
                {
                    try { Clipboard.SetText(_inspectedMachine.Id); } catch { }
                    Log("INFO", "Copied MDE Machine ID: " + _inspectedMachine.Id);
                }
            };
            copyRow.Controls.Add(copyMde);

            Button copyAad = UiLayout.MakeStyledButton("Copy Entra ID", ThemePalette.Bg, ThemePalette.Text, false, _scale, 8, 2, true);
            copyAad.MinimumSize = UiLayout.ScaleSize(_scale, 0, 22);
            copyAad.Margin = new Padding(0);
            copyAad.Click += delegate
            {
                if (_inspectedMachine != null && !string.IsNullOrEmpty(_inspectedMachine.AadDeviceId))
                {
                    try { Clipboard.SetText(_inspectedMachine.AadDeviceId); } catch { }
                    Log("INFO", "Copied Entra Device ID: " + _inspectedMachine.AadDeviceId);
                }
            };
            copyRow.Controls.Add(copyAad);
            hdrRow.Controls.Add(copyRow, 1, 0);
            stack.Controls.Add(hdrRow);

            TableLayoutPanel kv = new TableLayoutPanel();
            kv.Dock = DockStyle.Top;
            kv.AutoSize = true;
            kv.AutoSizeMode = AutoSizeMode.GrowAndShrink;
            kv.ColumnCount = 4;
            kv.Margin = new Padding(0);
            kv.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            kv.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50f));
            kv.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            kv.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50f));

            Font inspFont = new Font("Segoe UI", 8.2f);
            _inspName = AddInspectorRowFull(kv, 0, "Hostname:", inspFont);
            AddInspectorPair(kv, 1, "Health:", "Offboard:", inspFont, out _inspHealth, out _inspOffboard);
            AddInspectorPair(kv, 2, "MDE ID:", "Portal Tags:", inspFont, out _inspMachineId, out _inspTags);
            AddInspectorPair(kv, 3, "Last Seen:", "OS / IP:", inspFont, out _inspLastSeen, out _inspOs);
            _inspRbac = AddInspectorRowFull(kv, 4, "RBAC:", inspFont);
            _inspAadId = AddInspectorRowFull(kv, 5, "Entra ID:", inspFont);
            stack.Controls.Add(kv);
        }

        private void AddInspectorPair(
            TableLayoutPanel kv,
            int rowIndex,
            string leftLabel,
            string rightLabel,
            Font inspFont,
            out Label leftVal,
            out Label rightVal)
        {
            kv.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            int rowH = UiLayout.Scale(_scale, 14);

            Label k1 = UiLayout.MakeLabel(leftLabel, inspFont, ThemePalette.Muted, true);
            k1.Anchor = AnchorStyles.Left;
            k1.Margin = UiLayout.ScalePadding(_scale, 0, 0, 4, 1);
            kv.Controls.Add(k1, 0, rowIndex);

            Label v1 = UiLayout.MakeLabel("-", inspFont, ThemePalette.Text, false);
            v1.Height = rowH;
            v1.TextAlign = ContentAlignment.MiddleLeft;
            v1.Dock = DockStyle.Fill;
            v1.AutoEllipsis = true;
            v1.Margin = UiLayout.ScalePadding(_scale, 0, 0, 8, 1);
            kv.Controls.Add(v1, 1, rowIndex);

            Label k2 = UiLayout.MakeLabel(rightLabel, inspFont, ThemePalette.Muted, true);
            k2.Anchor = AnchorStyles.Left;
            k2.Margin = UiLayout.ScalePadding(_scale, 0, 0, 4, 1);
            kv.Controls.Add(k2, 2, rowIndex);

            Label v2 = UiLayout.MakeLabel("-", inspFont, ThemePalette.Text, false);
            v2.Height = rowH;
            v2.TextAlign = ContentAlignment.MiddleLeft;
            v2.Dock = DockStyle.Fill;
            v2.AutoEllipsis = true;
            v2.Margin = UiLayout.ScalePadding(_scale, 0, 0, 0, 1);
            kv.Controls.Add(v2, 3, rowIndex);

            leftVal = v1;
            rightVal = v2;
        }

        private Label AddInspectorRowFull(TableLayoutPanel kv, int rowIndex, string label, Font inspFont)
        {
            kv.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            int rowH = UiLayout.Scale(_scale, 14);

            Label k = UiLayout.MakeLabel(label, inspFont, ThemePalette.Muted, true);
            k.Anchor = AnchorStyles.Left;
            k.Margin = UiLayout.ScalePadding(_scale, 0, 0, 4, 1);
            kv.Controls.Add(k, 0, rowIndex);

            Label v = UiLayout.MakeLabel("-", inspFont, ThemePalette.Text, false);
            v.Height = rowH;
            v.TextAlign = ContentAlignment.MiddleLeft;
            v.Dock = DockStyle.Fill;
            v.AutoEllipsis = true;
            v.Margin = UiLayout.ScalePadding(_scale, 0, 0, 0, 1);
            kv.Controls.Add(v, 1, rowIndex);
            kv.SetColumnSpan(v, 3);

            return v;
        }

        private void BuildDivider(TableLayoutPanel stack)
        {
            Panel sep = new Panel();
            sep.Dock = DockStyle.Top;
            sep.Height = 1;
            sep.BackColor = ThemePalette.Border;
            sep.Margin = UiLayout.ScalePadding(_scale, 0, 3, 0, 3);
            stack.Controls.Add(sep);
        }

        private void BuildRemediationSection(TableLayoutPanel stack)
        {
            Label hdr = UiLayout.MakeLabel(
                "Offboarding & Portal Removal",
                new Font("Segoe UI", 9.5f, FontStyle.Bold),
                ThemePalette.Text,
                true);
            hdr.Margin = UiLayout.ScalePadding(_scale, 0, 0, 0, 2);
            stack.Controls.Add(hdr);

            Panel callout = new Panel();
            callout.Dock = DockStyle.Top;
            callout.AutoSize = true;
            callout.AutoSizeMode = AutoSizeMode.GrowAndShrink;
            callout.BackColor = ThemePalette.InfoBg;
            callout.Padding = UiLayout.ScalePadding(_scale, 6, 3, 6, 3);
            callout.Margin = UiLayout.ScalePadding(_scale, 0, 0, 0, 3);

            _infoCalloutLabel = UiLayout.MakeLabel(
                "MDE keeps records 30-180d; Portal Tag hides offboarded devices.",
                new Font("Segoe UI", 8.0f),
                ThemePalette.Muted,
                true);
            _infoCalloutLabel.Dock = DockStyle.Top;
            _infoCalloutLabel.MaximumSize = new Size(_rightWrapWidth - UiLayout.Scale(_scale, 16), 0);
            callout.Controls.Add(_infoCalloutLabel);
            callout.Resize += delegate
            {
                int cw = Math.Max(UiLayout.Scale(_scale, 180), callout.ClientSize.Width - callout.Padding.Horizontal - 2);
                _infoCalloutLabel.MaximumSize = new Size(cw, 0);
            };
            stack.Controls.Add(callout);

            _chkDryRun = new CheckBox();
            _chkDryRun.Text = "Dry-Run Mode (Safe Preview — no API writes)";
            _chkDryRun.UseMnemonic = false;
            _chkDryRun.Font = new Font("Segoe UI", 8.8f, FontStyle.Bold);
            _chkDryRun.AutoSize = true;
            _chkDryRun.Margin = UiLayout.ScalePadding(_scale, 0, 0, 0, 2);
            _chkDryRun.CheckedChanged += delegate { UpdateActionButtonStyle(); };
            stack.Controls.Add(_chkDryRun);

            _chkOffboard = new CheckBox();
            _chkOffboard.Text = "1. Trigger MDE Offboard API";
            _chkOffboard.UseMnemonic = false;
            _chkOffboard.Font = new Font("Segoe UI", 8.5f);
            _chkOffboard.AutoSize = true;
            _chkOffboard.Margin = new Padding(0);
            stack.Controls.Add(_chkOffboard);

            TableLayoutPanel commentWrap = new TableLayoutPanel();
            commentWrap.Dock = DockStyle.Top;
            commentWrap.AutoSize = true;
            commentWrap.ColumnCount = 2;
            commentWrap.RowCount = 1;
            commentWrap.Padding = UiLayout.ScalePadding(_scale, 18, 0, 0, 2);
            commentWrap.Margin = new Padding(0);
            commentWrap.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            commentWrap.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));

            Label cLbl = UiLayout.MakeLabel("Audit Comment:", new Font("Segoe UI", 8.3f), ThemePalette.Muted, true);
            cLbl.Anchor = AnchorStyles.Left;
            cLbl.Margin = UiLayout.ScalePadding(_scale, 0, 1, 6, 1);
            commentWrap.Controls.Add(cLbl, 0, 0);

            _commentBox = new TextBox();
            _commentBox.Font = new Font("Segoe UI", 8.3f);
            _commentBox.Dock = DockStyle.Fill;
            _commentBox.Margin = new Padding(0);
            commentWrap.Controls.Add(_commentBox, 1, 0);
            stack.Controls.Add(commentWrap);

            TableLayoutPanel tagRow = new TableLayoutPanel();
            tagRow.Dock = DockStyle.Top;
            tagRow.AutoSize = true;
            tagRow.ColumnCount = 3;
            tagRow.RowCount = 1;
            tagRow.Margin = UiLayout.ScalePadding(_scale, 0, 0, 0, 2);
            tagRow.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            tagRow.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            tagRow.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));

            _chkTag = new CheckBox();
            _chkTag.Text = "2. Apply MDE Portal Tag";
            _chkTag.UseMnemonic = false;
            _chkTag.Font = new Font("Segoe UI", 8.5f);
            _chkTag.AutoSize = true;
            _chkTag.Anchor = AnchorStyles.Left;
            _chkTag.Margin = UiLayout.ScalePadding(_scale, 0, 0, 8, 0);
            tagRow.Controls.Add(_chkTag, 0, 0);

            Label tLbl = UiLayout.MakeLabel("Tag:", new Font("Segoe UI", 8.3f), ThemePalette.Muted, true);
            tLbl.Anchor = AnchorStyles.Left;
            tLbl.Margin = UiLayout.ScalePadding(_scale, 0, 1, 4, 1);
            tagRow.Controls.Add(tLbl, 1, 0);

            _tagBox = new TextBox();
            _tagBox.Font = new Font("Segoe UI", 8.3f);
            _tagBox.Dock = DockStyle.Fill;
            _tagBox.Margin = new Padding(0);
            tagRow.Controls.Add(_tagBox, 2, 0);
            stack.Controls.Add(tagRow);

            _chkIntune = new CheckBox();
            _chkIntune.Text = "3. Delete Managed Device from Intune (Graph)";
            _chkIntune.UseMnemonic = false;
            _chkIntune.Font = new Font("Segoe UI", 8.5f);
            _chkIntune.AutoSize = true;
            _chkIntune.Margin = new Padding(0);
            stack.Controls.Add(_chkIntune);

            _chkEntra = new CheckBox();
            _chkEntra.Text = "4. Delete Device Object from Entra ID (Graph)";
            _chkEntra.UseMnemonic = false;
            _chkEntra.Font = new Font("Segoe UI", 8.5f);
            _chkEntra.AutoSize = true;
            _chkEntra.Margin = UiLayout.ScalePadding(_scale, 0, 0, 0, 2);
            stack.Controls.Add(_chkEntra);

            TableLayoutPanel actRow = new TableLayoutPanel();
            actRow.Dock = DockStyle.Top;
            actRow.AutoSize = true;
            actRow.ColumnCount = 2;
            actRow.RowCount = 1;
            actRow.Margin = UiLayout.ScalePadding(_scale, 0, 0, 0, 2);
            actRow.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));
            actRow.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));

            _btnExecute = UiLayout.MakeStyledButton(
                "Preview Offboarding (Dry-Run) [0]",
                ThemePalette.Primary,
                Color.White,
                true,
                _scale,
                10,
                3,
                false);
            _btnExecute.Dock = DockStyle.Fill;
            _btnExecute.MinimumSize = UiLayout.ScaleSize(_scale, 0, 28);
            _btnExecute.Margin = UiLayout.ScalePadding(_scale, 0, 0, 6, 0);
            _btnExecute.Click += async delegate { await StartRemediationBatchAsync(false); };
            actRow.Controls.Add(_btnExecute, 0, 0);

            _btnCancel = UiLayout.MakeStyledButton(
                "Cancel",
                ThemePalette.Surface,
                ThemePalette.Text,
                false,
                _scale,
                12,
                3,
                true);
            _btnCancel.MinimumSize = UiLayout.ScaleSize(_scale, 74, 28);
            _btnCancel.Enabled = false;
            _btnCancel.Margin = new Padding(0);
            _btnCancel.Click += delegate
            {
                if (_batchCts != null)
                {
                    _batchCts.Cancel();
                    _btnCancel.Enabled = false;
                    Log("WARN", "Cancellation requested; stopping after current device...");
                }
            };
            actRow.Controls.Add(_btnCancel, 1, 0);
            stack.Controls.Add(actRow);

            TableLayoutPanel progRow = new TableLayoutPanel();
            progRow.Dock = DockStyle.Top;
            progRow.AutoSize = true;
            progRow.ColumnCount = 2;
            progRow.RowCount = 1;
            progRow.Margin = new Padding(0);
            progRow.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 45f));
            progRow.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 55f));

            _progressBar = new ProgressBar();
            _progressBar.Dock = DockStyle.Fill;
            _progressBar.Height = UiLayout.Scale(_scale, 13);
            _progressBar.Maximum = 100;
            _progressBar.Margin = UiLayout.ScalePadding(_scale, 0, 1, 8, 1);
            progRow.Controls.Add(_progressBar, 0, 0);

            _progressLabel = UiLayout.MakeLabel("Idle", new Font("Segoe UI", 8.2f), ThemePalette.Muted, false);
            _progressLabel.Height = UiLayout.Scale(_scale, 15);
            _progressLabel.Dock = DockStyle.Fill;
            _progressLabel.AutoEllipsis = true;
            _progressLabel.TextAlign = ContentAlignment.MiddleLeft;
            _progressLabel.Margin = new Padding(0);
            progRow.Controls.Add(_progressLabel, 1, 0);
            stack.Controls.Add(progRow);
        }

        private Panel BuildLogPanel()
        {
            Panel outer = new Panel();
            outer.Dock = DockStyle.Bottom;
            outer.Height = UiLayout.Scale(_scale, 82);
            outer.Padding = UiLayout.ScalePadding(_scale, 12, 2, 12, 4);
            outer.BackColor = ThemePalette.Bg;

            TableLayoutPanel tbl = new TableLayoutPanel();
            tbl.Dock = DockStyle.Fill;
            tbl.ColumnCount = 1;
            tbl.RowCount = 2;
            tbl.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));
            tbl.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            tbl.RowStyles.Add(new RowStyle(SizeType.Percent, 100f));

            TableLayoutPanel headerRow = new TableLayoutPanel();
            headerRow.Dock = DockStyle.Top;
            headerRow.AutoSize = true;
            headerRow.ColumnCount = 2;
            headerRow.RowCount = 1;
            headerRow.Margin = UiLayout.ScalePadding(_scale, 0, 0, 0, 4);
            headerRow.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));
            headerRow.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));

            Label lbl = UiLayout.MakeLabel(
                "Activity & Audit Log",
                new Font("Segoe UI", 9.5f, FontStyle.Bold),
                ThemePalette.Text,
                true);
            lbl.Anchor = AnchorStyles.Left;
            lbl.Margin = new Padding(0);
            headerRow.Controls.Add(lbl, 0, 0);

            FlowLayoutPanel logBtns = new FlowLayoutPanel();
            logBtns.AutoSize = true;
            logBtns.AutoSizeMode = AutoSizeMode.GrowAndShrink;
            logBtns.WrapContents = false;
            logBtns.Anchor = AnchorStyles.Right;
            logBtns.Margin = new Padding(0);

            Button exportBatchBtn = UiLayout.MakeStyledButton("Export Last Batch CSV", ThemePalette.Surface, ThemePalette.Text, false, _scale, 9, 3, true);
            exportBatchBtn.MinimumSize = UiLayout.ScaleSize(_scale, 0, 26);
            exportBatchBtn.Margin = UiLayout.ScalePadding(_scale, 0, 0, 6, 0);
            exportBatchBtn.Click += delegate { ExportLastBatchCsv(); };
            logBtns.Controls.Add(exportBatchBtn);

            Button openLogsBtn = UiLayout.MakeStyledButton("Open Logs Folder", ThemePalette.Surface, ThemePalette.Text, false, _scale, 9, 3, true);
            openLogsBtn.MinimumSize = UiLayout.ScaleSize(_scale, 0, 26);
            openLogsBtn.Margin = new Padding(0);
            openLogsBtn.Click += delegate { OpenLogsFolder(); };
            logBtns.Controls.Add(openLogsBtn);

            headerRow.Controls.Add(logBtns, 1, 0);
            tbl.Controls.Add(headerRow, 0, 0);

            _logBox = new TextBox();
            _logBox.Multiline = true;
            _logBox.ReadOnly = true;
            _logBox.ScrollBars = ScrollBars.Vertical;
            _logBox.BackColor = ThemePalette.LogBg;
            _logBox.ForeColor = ThemePalette.LogFg;
            _logBox.Font = new Font("Consolas", 8.5f);
            _logBox.BorderStyle = BorderStyle.FixedSingle;
            _logBox.Dock = DockStyle.Fill;
            _logBox.Margin = new Padding(0);
            tbl.Controls.Add(_logBox, 0, 1);

            outer.Controls.Add(tbl);
            return outer;
        }

        private void UpdateEmptyState()
        {
            if (_emptyStateLabel != null)
            {
                bool show = (_allMachines.Count == 0);
                _emptyStateLabel.Visible = show;
                if (show)
                {
                    CenterEmptyStateLabel();
                    _emptyStateLabel.BringToFront();
                }
            }
        }

        private void LoadSettingsToUi()
        {
            if (_cloudCombo.Items.Contains(_settings.CloudProfile))
            {
                _cloudCombo.SelectedItem = _settings.CloudProfile;
            }
            else if (_cloudCombo.Items.Count > 0)
            {
                _cloudCombo.SelectedIndex = 0;
            }
            _tenantBox.Text = _settings.TenantId;
            _clientIdBox.Text = _settings.ClientId;
            _defaultScopeChk.Checked = _settings.UseDefaultMdeScope;

            _chkInactive.Checked = true;
            _chkNoSensor.Checked = _settings.IncludeNoSensorData;
            _chkImpaired.Checked = _settings.IncludeImpaired;
            _minDaysSpin.Value = Math.Max(0, Math.Min(3650, _settings.MinDaysInactive));
            _chkOnlyOnboarded.Checked = _settings.OnlyOnboarded;
            _chkHideTagged.Checked = _settings.HideAlreadyTagged;

            _chkDryRun.Checked = _settings.DryRun;
            _chkOffboard.Checked = _settings.EnableOffboard;
            _commentBox.Text = _settings.OffboardComment;
            _chkTag.Checked = _settings.EnableTag;
            _tagBox.Text = _settings.TagValue;
            _chkIntune.Checked = _settings.EnableIntuneDelete;
            _chkEntra.Checked = _settings.EnableEntraDelete;
        }

        private void SaveCurrentSettings()
        {
            _settings.CloudProfile = _cloudCombo.SelectedItem != null
                ? _cloudCombo.SelectedItem.ToString()
                : "Commercial (Global)";
            _settings.TenantId = string.IsNullOrWhiteSpace(_tenantBox.Text) ? "organizations" : _tenantBox.Text.Trim();
            _settings.ClientId = _clientIdBox.Text.Trim();
            _settings.UseDefaultMdeScope = _defaultScopeChk.Checked;

            _settings.IncludeNoSensorData = _chkNoSensor.Checked;
            _settings.IncludeImpaired = _chkImpaired.Checked;
            _settings.MinDaysInactive = (int)_minDaysSpin.Value;
            _settings.OnlyOnboarded = _chkOnlyOnboarded.Checked;
            _settings.HideAlreadyTagged = _chkHideTagged.Checked;

            _settings.DryRun = _chkDryRun.Checked;
            _settings.EnableOffboard = _chkOffboard.Checked;
            _settings.OffboardComment = string.IsNullOrWhiteSpace(_commentBox.Text)
                ? "Offboarded inactive device via MDE Device Offboarder"
                : _commentBox.Text.Trim();
            _settings.EnableTag = _chkTag.Checked;
            _settings.TagValue = string.IsNullOrWhiteSpace(_tagBox.Text) ? "Offboarded" : _tagBox.Text.Trim();
            _settings.EnableIntuneDelete = _chkIntune.Checked;
            _settings.EnableEntraDelete = _chkEntra.Checked;

            AppSettings.Save(_settings, null);
        }

        private CloudProfile CurrentProfile()
        {
            string name = _cloudCombo.SelectedItem != null ? _cloudCombo.SelectedItem.ToString() : "Commercial (Global)";
            return CloudProfiles.GetOrDefault(name);
        }

        private OAuthManager BuildOAuthManager()
        {
            return new OAuthManager(
                _clientIdBox.Text.Trim(),
                string.IsNullOrWhiteSpace(_tenantBox.Text) ? "organizations" : _tenantBox.Text.Trim(),
                CurrentProfile(),
                _defaultScopeChk.Checked);
        }

        private async Task TryAutoRestoreSessionAsync()
        {
            if (string.IsNullOrWhiteSpace(_clientIdBox.Text))
            {
                return;
            }
            try
            {
                OAuthManager mgr = BuildOAuthManager();
                AuthSession session = await mgr.TryRestoreSessionAsync(CancellationToken.None);
                if (session != null)
                {
                    _oauth = mgr;
                    await OnAuthSuccessAsync(session, true);
                }
            }
            catch (Exception ex)
            {
                Log("WARN", "Silent session restore skipped: " + ex.Message);
            }
        }

        private async Task StartInteractiveSignInAsync()
        {
            if (_busy) { return; }
            if (string.IsNullOrWhiteSpace(_clientIdBox.Text))
            {
                MessageBox.Show(
                    this,
                    "Enter your Entra ID App Registration Client ID (see 'Entra Setup Guide'), or click 'Try Demo Mode' to test offline.",
                    "App Client ID Required",
                    MessageBoxButtons.OK,
                    MessageBoxIcon.Information);
                return;
            }
            SaveCurrentSettings();
            _oauth = BuildOAuthManager();
            SetBusy(true, "Waiting for interactive browser sign-in...", false);
            Log("INFO", "Launching interactive browser PKCE sign-in...");
            try
            {
                using (CancellationTokenSource cts = new CancellationTokenSource(TimeSpan.FromMinutes(3)))
                {
                    AuthSession session = await _oauth.SignInInteractiveAsync(_chkIntune.Checked, _chkEntra.Checked, cts.Token);
                    await OnAuthSuccessAsync(session, true);
                }
            }
            catch (Exception ex)
            {
                SetBusy(false, "Authentication failed", false);
                Log("ERROR", ex.Message);
                MessageBox.Show(this, ex.Message, "Sign-In Error", MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
        }

        private async Task StartDeviceCodeSignInAsync()
        {
            if (_busy) { return; }
            if (string.IsNullOrWhiteSpace(_clientIdBox.Text))
            {
                MessageBox.Show(
                    this,
                    "Enter your Entra ID App Registration Client ID first, or use 'Try Demo Mode'.",
                    "App Client ID Required",
                    MessageBoxButtons.OK,
                    MessageBoxIcon.Information);
                return;
            }
            SaveCurrentSettings();
            _oauth = BuildOAuthManager();
            SetBusy(true, "Initiating Device Code sign-in...", false);
            Log("INFO", "Initiating OAuth 2.0 Device Code flow...");

            CancellationTokenSource cts = new CancellationTokenSource();
            DeviceCodeDialog dlg = null;
            try
            {
                DeviceCodeFlowInfo flow = await _oauth.InitiateDeviceCodeAsync(cts.Token);
                dlg = new DeviceCodeDialog(flow.VerificationUri, flow.UserCode, delegate { cts.Cancel(); });
                dlg.Show(this);

                AuthSession session = await _oauth.CompleteDeviceCodeAsync(flow, cts.Token);
                if (dlg != null && !dlg.IsDisposed) { dlg.Close(); }
                await OnAuthSuccessAsync(session, true);
            }
            catch (OperationCanceledException)
            {
                if (dlg != null && !dlg.IsDisposed) { dlg.Close(); }
                SetBusy(false, "Sign-in cancelled", false);
                Log("WARN", "Device code sign-in cancelled by user.");
            }
            catch (Exception ex)
            {
                if (dlg != null && !dlg.IsDisposed) { dlg.Close(); }
                SetBusy(false, "Authentication failed", false);
                Log("ERROR", ex.Message);
                MessageBox.Show(this, ex.Message, "Device Code Error", MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
            finally
            {
                cts.Dispose();
            }
        }

        public async Task EnterDemoModeAsync()
        {
            if (_busy) { return; }
            AuthSession demoSession = new AuthSession();
            demoSession.Upn = "demo.analyst@contoso.onmicrosoft.com";
            demoSession.DisplayName = "Demo Security Analyst";
            demoSession.TenantId = "demo-tenant";
            demoSession.AuthMethod = "Offline Simulation";
            demoSession.IsDemo = true;
            await OnAuthSuccessAsync(demoSession, true);
        }

        private async Task OnAuthSuccessAsync(AuthSession session, bool autoRefresh)
        {
            _session = session;
            _isDemoMode = session.IsDemo;
            CloudProfile profile = CurrentProfile();

            if (_isDemoMode)
            {
                _mdeClient = new DemoMdeClient();
                _graphClient = new DemoGraphClient();
                _connBadge.Text = "DEMO MODE (Offline)";
                _connBadge.BackColor = ThemePalette.Demo;
            }
            else
            {
                _mdeClient = new MdeClient(
                    profile.MdeApiBase,
                    delegate(CancellationToken ct) { return _oauth.GetMdeTokenAsync(ct); });
                _graphClient = new GraphClient(
                    profile.GraphApiBase,
                    delegate(CancellationToken ct)
                    {
                        return _oauth.GetGraphTokenAsync(_chkIntune.Checked, _chkEntra.Checked, true, ct);
                    });
                _connBadge.Text = "Connected: " + session.Upn;
                _connBadge.BackColor = ThemePalette.Success;
            }

            SetBusy(false, "Signed in", false);
            SaveCurrentSettings();
            Log("INFO", string.Format("Signed in as {0} ({1}).", session.upnFallback(), session.AuthMethod));

            if (autoRefresh)
            {
                await RefreshDevicesAsync();
            }
        }

        private void SignOut()
        {
            if (_busy) { return; }
            if (_oauth != null) { _oauth.SignOut(); }
            _oauth = null;
            _mdeClient = null;
            _graphClient = null;
            _session = null;
            _isDemoMode = false;
            _allMachines.Clear();
            _filteredMachines.Clear();
            _machinesById.Clear();
            _selectedIds.Clear();
            RefreshGrid();
            ClearInspector();
            UpdateEmptyState();
            UpdateKpiBar();
            UpdateActionButtonStyle();
            _connBadge.Text = "Not Connected";
            _connBadge.BackColor = ThemePalette.HeaderButtonBg;
            _progressBar.Value = 0;
            _progressLabel.Text = "Signed out";
            Log("INFO", "Signed out and cleared local session.");
        }

        public async Task RefreshDevicesAsync()
        {
            if (_busy) { return; }
            if (_mdeClient == null)
            {
                MessageBox.Show(
                    this,
                    "Sign in to Microsoft 365 Defender or click 'Try Demo Mode' first.",
                    "Not Connected",
                    MessageBoxButtons.OK,
                    MessageBoxIcon.Information);
                return;
            }

            SetBusy(true, "Loading devices from Microsoft 365 Defender...", false);
            Log("INFO", string.Format("Querying {0}/api/machines ...", CurrentProfile().MdeApiBase));
            try
            {
                List<MachineRecord> machines = await _mdeClient.ListMachinesAsync(
                    delegate(int count)
                    {
                        if (IsHandleCreated)
                        {
                            BeginInvoke(new Action(delegate
                            {
                                if (_busy)
                                {
                                    _progressLabel.Text = string.Format("Loading devices from MDE... ({0} fetched)", count);
                                }
                            }));
                        }
                    },
                    CancellationToken.None);

                await _mdeClient.EnrichWithOffboardActionsAsync(machines, CancellationToken.None);

                _allMachines = machines;
                _machinesById.Clear();
                for (int i = 0; i < machines.Count; i++)
                {
                    _machinesById[machines[i].Id] = machines[i];
                }
                _selectedIds.IntersectWith(_machinesById.Keys);

                SortedSet<string> osSet = new SortedSet<string>(StringComparer.OrdinalIgnoreCase);
                for (int i = 0; i < machines.Count; i++)
                {
                    if (!string.IsNullOrWhiteSpace(machines[i].OsPlatform))
                    {
                        osSet.Add(machines[i].OsPlatform);
                    }
                }
                string prevOs = _osCombo.SelectedItem != null ? _osCombo.SelectedItem.ToString() : "All";
                _osCombo.BeginUpdate();
                _osCombo.Items.Clear();
                _osCombo.Items.Add("All");
                foreach (string os in osSet) { _osCombo.Items.Add(os); }
                _osCombo.SelectedItem = _osCombo.Items.Contains(prevOs) ? prevOs : "All";
                _osCombo.EndUpdate();

                SetBusy(false, string.Format("Loaded {0} device(s)", machines.Count), false);
                Log("INFO", string.Format("Loaded {0} total device record(s) from MDE inventory.", machines.Count));
                UpdateEmptyState();
                ApplyFilters();
            }
            catch (Exception ex)
            {
                SetBusy(false, "Device load failed", false);
                Log("ERROR", "Failed to load devices: " + ex.Message);
                MessageBox.Show(this, ex.Message, "Load Devices Error", MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
        }

        public void ApplyFilters()
        {
            if (_chkInactive == null) { return; }
            MachineFilterCriteria criteria = new MachineFilterCriteria();
            criteria.IncludeInactive = _chkInactive.Checked;
            criteria.IncludeNoSensorData = _chkNoSensor.Checked;
            criteria.IncludeImpaired = _chkImpaired.Checked;
            criteria.OnlyOnboarded = _chkOnlyOnboarded.Checked;
            criteria.MinDaysInactive = (int)_minDaysSpin.Value;
            criteria.OsPlatform = _osCombo.SelectedItem != null ? _osCombo.SelectedItem.ToString() : "All";
            criteria.HideTaggedWith = _chkHideTagged.Checked ? _tagBox.Text.Trim() : null;
            criteria.SearchQuery = _searchBox.Text;

            _filteredMachines = MachineFilter.Apply(_allMachines, criteria);
            SortFilteredMachines();
            RefreshGrid();
            UpdateKpiBar();
            UpdateActionButtonStyle();
        }

        private void SortFilteredMachines()
        {
            _filteredMachines.Sort(delegate(MachineRecord a, MachineRecord b)
            {
                int cmp = 0;
                if (_sortColumn == "DaysInactive")
                {
                    int da = a.DaysInactive.HasValue ? a.DaysInactive.Value : -1;
                    int db = b.DaysInactive.HasValue ? b.DaysInactive.Value : -1;
                    cmp = da.CompareTo(db);
                }
                else if (_sortColumn == "LastSeen")
                {
                    DateTime ta = a.LastSeen.HasValue ? a.LastSeen.Value : DateTime.MinValue;
                    DateTime tb = b.LastSeen.HasValue ? b.LastSeen.Value : DateTime.MinValue;
                    cmp = ta.CompareTo(tb);
                }
                else if (_sortColumn == "HealthStatus")
                {
                    cmp = string.Compare(a.HealthStatus, b.HealthStatus, StringComparison.OrdinalIgnoreCase);
                }
                else if (_sortColumn == "OsPlatform")
                {
                    cmp = string.Compare(a.OsPlatform, b.OsPlatform, StringComparison.OrdinalIgnoreCase);
                }
                else if (_sortColumn == "OnboardingStatus")
                {
                    cmp = string.Compare(a.OnboardingStatus, b.OnboardingStatus, StringComparison.OrdinalIgnoreCase);
                }
                else if (_sortColumn == "OffboardAction")
                {
                    cmp = string.Compare(a.LastOffboardStatus, b.LastOffboardStatus, StringComparison.OrdinalIgnoreCase);
                }
                else if (_sortColumn == "Tags")
                {
                    cmp = string.Compare(string.Join(",", a.MachineTags.ToArray()), string.Join(",", b.MachineTags.ToArray()), StringComparison.OrdinalIgnoreCase);
                }
                else if (_sortColumn == "AadDeviceId")
                {
                    cmp = string.Compare(a.AadDeviceId, b.AadDeviceId, StringComparison.OrdinalIgnoreCase);
                }
                else
                {
                    cmp = string.Compare(a.DisplayName, b.DisplayName, StringComparison.OrdinalIgnoreCase);
                }
                return _sortReverse ? -cmp : cmp;
            });
        }

        private void RefreshGrid()
        {
            string prevId = _inspectedMachine != null ? _inspectedMachine.Id : null;
            _grid.SuspendLayout();
            _grid.Rows.Clear();

            string targetTag = _tagBox.Text.Trim();
            int restoreIndex = -1;
            for (int i = 0; i < _filteredMachines.Count; i++)
            {
                MachineRecord m = _filteredMachines[i];
                bool isChecked = _selectedIds.Contains(m.Id);
                string daysTxt = m.DaysInactive.HasValue ? m.DaysInactive.Value.ToString(CultureInfo.InvariantCulture) : "-";
                string osTxt = (m.OsPlatform + " " + m.OsVersion).Trim();
                string tagsTxt = string.Join(", ", m.MachineTags.ToArray());
                string actTxt = string.IsNullOrEmpty(m.LastOffboardStatus) ? "-" : m.LastOffboardStatus;
                string aadTxt = string.IsNullOrEmpty(m.AadDeviceId) ? "(None)" : m.AadDeviceId;

                int idx = _grid.Rows.Add(
                    isChecked,
                    m.DisplayName,
                    m.HealthStatus,
                    daysTxt,
                    m.LastSeenDisplay,
                    osTxt,
                    m.OnboardingStatus,
                    actTxt,
                    tagsTxt,
                    aadTxt);
                DataGridViewRow row = _grid.Rows[idx];
                row.Tag = m;

                if (string.Equals(m.LastOffboardStatus, "Pending", StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(m.LastOffboardStatus, "InProgress", StringComparison.OrdinalIgnoreCase))
                {
                    row.DefaultCellStyle.BackColor = ThemePalette.RowPending;
                }
                else if (idx % 2 == 1)
                {
                    row.DefaultCellStyle.BackColor = ThemePalette.RowAlt;
                }
                if (!string.IsNullOrEmpty(targetTag) && m.HasTag(targetTag))
                {
                    row.DefaultCellStyle.ForeColor = ThemePalette.Muted;
                }
                if (prevId != null && string.Equals(m.Id, prevId, StringComparison.OrdinalIgnoreCase))
                {
                    restoreIndex = idx;
                }
            }
            _grid.ResumeLayout();

            if (restoreIndex >= 0)
            {
                _grid.Rows[restoreIndex].Selected = true;
                PopulateInspector((MachineRecord)_grid.Rows[restoreIndex].Tag);
            }
            else if (_grid.Rows.Count > 0)
            {
                _grid.Rows[0].Selected = true;
                PopulateInspector((MachineRecord)_grid.Rows[0].Tag);
            }
            else
            {
                ClearInspector();
            }
        }

        private void OnGridCellContentClick(object sender, DataGridViewCellEventArgs e)
        {
            if (e.RowIndex >= 0 && e.ColumnIndex == 0)
            {
                MachineRecord m = _grid.Rows[e.RowIndex].Tag as MachineRecord;
                if (m != null)
                {
                    ToggleSelection(m.Id);
                }
            }
        }

        private void OnGridCellClick(object sender, DataGridViewCellEventArgs e)
        {
            if (e.RowIndex >= 0 && e.ColumnIndex == 0)
            {
                MachineRecord m = _grid.Rows[e.RowIndex].Tag as MachineRecord;
                if (m != null)
                {
                    ToggleSelection(m.Id);
                }
            }
        }

        private void OnGridKeyDown(object sender, KeyEventArgs e)
        {
            if (e.KeyCode == Keys.Space && _grid.SelectedRows.Count > 0)
            {
                MachineRecord m = _grid.SelectedRows[0].Tag as MachineRecord;
                if (m != null)
                {
                    ToggleSelection(m.Id);
                    e.Handled = true;
                }
            }
        }

        private void OnGridColumnHeaderClick(object sender, DataGridViewCellMouseEventArgs e)
        {
            if (e.ColumnIndex < 0) { return; }
            string colName = _grid.Columns[e.ColumnIndex].Name;
            if (colName == "Sel")
            {
                if (_filteredMachines.Count > 0 && _selectedIds.Count == _filteredMachines.Count)
                {
                    ClearSelection();
                }
                else
                {
                    SelectAllVisible();
                }
                return;
            }
            if (_sortColumn == colName)
            {
                _sortReverse = !_sortReverse;
            }
            else
            {
                _sortColumn = colName;
                _sortReverse = (colName == "DaysInactive");
            }
            SortFilteredMachines();
            RefreshGrid();
        }

        private void OnGridSelectionChanged(object sender, EventArgs e)
        {
            if (_grid.SelectedRows.Count > 0)
            {
                MachineRecord m = _grid.SelectedRows[0].Tag as MachineRecord;
                if (m != null)
                {
                    PopulateInspector(m);
                }
            }
        }

        public void ToggleSelection(string machineId)
        {
            if (!_machinesById.ContainsKey(machineId)) { return; }
            bool nextState;
            if (_selectedIds.Contains(machineId))
            {
                _selectedIds.Remove(machineId);
                nextState = false;
            }
            else
            {
                _selectedIds.Add(machineId);
                nextState = true;
            }

            for (int i = 0; i < _grid.Rows.Count; i++)
            {
                MachineRecord m = _grid.Rows[i].Tag as MachineRecord;
                if (m != null && string.Equals(m.Id, machineId, StringComparison.OrdinalIgnoreCase))
                {
                    _grid.Rows[i].Cells[0].Value = nextState;
                    break;
                }
            }
            UpdateKpiBar();
            UpdateActionButtonStyle();
        }

        public void SelectAllVisible()
        {
            for (int i = 0; i < _filteredMachines.Count; i++)
            {
                _selectedIds.Add(_filteredMachines[i].Id);
            }
            RefreshGrid();
            UpdateKpiBar();
            UpdateActionButtonStyle();
        }

        public void ClearSelection()
        {
            _selectedIds.Clear();
            RefreshGrid();
            UpdateKpiBar();
            UpdateActionButtonStyle();
        }

        private void PopulateInspector(MachineRecord m)
        {
            _inspectedMachine = m;
            _inspName.Text = m.DisplayName;
            _inspMachineId.Text = m.Id;
            _inspHealth.Text = string.Format("{0} / {1}", m.HealthStatus, m.OnboardingStatus);
            string daysStr = m.DaysInactive.HasValue ? string.Format("{0}d ago", m.DaysInactive.Value) : "Unknown";
            _inspLastSeen.Text = string.Format("{0} ({1})", m.LastSeenDisplay, daysStr);
            _inspOs.Text = string.Format("{0} {1} | {2}", m.OsPlatform, m.OsVersion, string.IsNullOrEmpty(m.LastIpAddress) ? "-" : m.LastIpAddress);
            _inspRbac.Text = string.Format("{0} | Exposure: {1}", string.IsNullOrEmpty(m.RbacGroupName) ? "-" : m.RbacGroupName, string.IsNullOrEmpty(m.ExposureLevel) ? "-" : m.ExposureLevel);
            string act = string.IsNullOrEmpty(m.LastOffboardStatus) ? "None" : m.LastOffboardStatus;
            if (!string.IsNullOrEmpty(m.LastOffboardActionId))
            {
                act += string.Format(" ({0})", m.LastOffboardActionId);
            }
            _inspOffboard.Text = act;
            _inspTags.Text = m.MachineTags.Count > 0 ? string.Join(", ", m.MachineTags.ToArray()) : "(None)";
            _inspAadId.Text = !string.IsNullOrEmpty(m.AadDeviceId) ? m.AadDeviceId : "(None — Workgroup / Unjoined)";
        }

        private void ClearInspector()
        {
            _inspectedMachine = null;
            _inspName.Text = "-";
            _inspMachineId.Text = "-";
            _inspHealth.Text = "-";
            _inspLastSeen.Text = "-";
            _inspOs.Text = "-";
            _inspRbac.Text = "-";
            _inspOffboard.Text = "-";
            _inspTags.Text = "-";
            _inspAadId.Text = "-";
        }

        private void UpdateKpiBar()
        {
            int onboarded = 0;
            int actions = 0;
            for (int i = 0; i < _allMachines.Count; i++)
            {
                if (_allMachines[i].IsOnboarded) { onboarded++; }
                string st = (_allMachines[i].LastOffboardStatus ?? "").Trim();
                if (string.Equals(st, "Pending", StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(st, "InProgress", StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(st, "Succeeded", StringComparison.OrdinalIgnoreCase))
                {
                    actions++;
                }
            }
            _kpiLabel.Text = string.Format(
                "Inventory: {0} onboarded ({1} total) | Matching Filter: {2} | Offboard Actions: {3} | Selected: {4}",
                onboarded,
                _allMachines.Count,
                _filteredMachines.Count,
                actions,
                _selectedIds.Count);
        }

        private void UpdateActionButtonStyle()
        {
            int count = _selectedIds.Count;
            if (_chkDryRun.Checked)
            {
                _btnExecute.Text = string.Format("Preview Offboarding (Dry-Run) [{0}]", count);
                _btnExecute.BackColor = ThemePalette.Primary;
            }
            else
            {
                _btnExecute.Text = string.Format("Execute Live Offboarding [{0}]", count);
                _btnExecute.BackColor = ThemePalette.Danger;
            }
        }

        public RemediationOptions CurrentRemediationOptions()
        {
            RemediationOptions opts = new RemediationOptions();
            opts.DryRun = _chkDryRun.Checked;
            opts.EnableOffboard = _chkOffboard.Checked;
            opts.OffboardComment = string.IsNullOrWhiteSpace(_commentBox.Text)
                ? "Offboarded inactive device via MDE Device Offboarder"
                : _commentBox.Text.Trim();
            opts.EnableTag = _chkTag.Checked;
            opts.TagValue = string.IsNullOrWhiteSpace(_tagBox.Text) ? "Offboarded" : _tagBox.Text.Trim();
            opts.EnableIntuneDelete = _chkIntune.Checked;
            opts.EnableEntraDelete = _chkEntra.Checked;
            return opts;
        }

        public async Task StartRemediationBatchAsync(bool skipConfirmation)
        {
            if (_busy) { return; }
            if (_mdeClient == null)
            {
                MessageBox.Show(this, "Sign in to M365 Defender or activate Demo Mode first.", "Not Connected", MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }

            List<MachineRecord> targets = new List<MachineRecord>();
            foreach (string id in _selectedIds)
            {
                MachineRecord rec;
                if (_machinesById.TryGetValue(id, out rec))
                {
                    targets.Add(rec);
                }
            }
            if (targets.Count == 0)
            {
                MessageBox.Show(this, "Select one or more devices using the 'Sel' checkboxes.", "No Devices Selected", MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }

            RemediationOptions opts = CurrentRemediationOptions();
            if (!opts.EnableOffboard && !opts.EnableTag && !opts.EnableIntuneDelete && !opts.EnableEntraDelete)
            {
                MessageBox.Show(this, "Enable at least one remediation step (Offboard, Tag, Intune, or Entra).", "No Actions Selected", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }

            if (!opts.DryRun && !skipConfirmation)
            {
                List<string> summary = new List<string>();
                if (opts.EnableOffboard) { summary.Add(string.Format("MDE Offboard API (Comment: '{0}')", opts.OffboardComment)); }
                if (opts.EnableTag) { summary.Add(string.Format("Apply MDE Portal Tag '{0}'", opts.TagValue)); }
                if (opts.EnableIntuneDelete) { summary.Add("DELETE matching Intune Managed Device(s)"); }
                if (opts.EnableEntraDelete) { summary.Add("DELETE matching Microsoft Entra ID Device Object(s)"); }

                List<string> sampleNames = new List<string>();
                for (int i = 0; i < targets.Count; i++) { sampleNames.Add(targets[i].DisplayName); }

                using (ConfirmExecutionDialog dlg = new ConfirmExecutionDialog(
                    targets.Count, sampleNames, summary, opts.EnableIntuneDelete || opts.EnableEntraDelete))
                {
                    if (dlg.ShowDialog(this) != DialogResult.OK || !dlg.Confirmed)
                    {
                        Log("WARN", "Live remediation cancelled at confirmation dialog.");
                        return;
                    }
                }
            }

            SaveCurrentSettings();

            if (!opts.DryRun && !_isDemoMode && (opts.EnableIntuneDelete || opts.EnableEntraDelete) && _oauth != null)
            {
                try
                {
                    await _oauth.GetGraphTokenAsync(opts.EnableIntuneDelete, opts.EnableEntraDelete, true, CancellationToken.None);
                }
                catch (Exception ex)
                {
                    Log("ERROR", ex.Message);
                    MessageBox.Show(this, ex.Message, "Microsoft Graph Consent Required", MessageBoxButtons.OK, MessageBoxIcon.Error);
                    return;
                }
            }

            string actorUpn = _session != null ? _session.Upn : "unknown";
            _batchCts = new CancellationTokenSource();
            SetBusy(true, string.Format("Running batch for {0} device(s)...", targets.Count), true);
            _progressBar.Value = 0;

            try
            {
                OffboardWorkflowRunner runner = new OffboardWorkflowRunner(_auditDir);
                BatchRunOutput output = await runner.RunBatchAsync(
                    targets,
                    opts,
                    actorUpn,
                    _mdeClient,
                    _graphClient,
                    delegate(int done, int total, DeviceRemediationResult res)
                    {
                        int pct = total > 0 ? Math.Min(100, (int)(done * 100.0 / total)) : 100;
                        if (IsHandleCreated)
                        {
                            BeginInvoke(new Action(delegate
                            {
                                _progressBar.Value = pct;
                                _progressLabel.Text = string.Format("Processing {0}/{1}: {2} -> {3}",
                                    done, total, string.IsNullOrEmpty(res.ComputerDnsName) ? res.MachineId : res.ComputerDnsName, res.OverallStatus);
                            }));
                        }
                    },
                    delegate(string lvl, string msg)
                    {
                        if (IsHandleCreated)
                        {
                            BeginInvoke(new Action(delegate { Log(lvl, msg); }));
                        }
                    },
                    _batchCts.Token,
                    null);

                _lastBatchResults = output.Results;
                _progressBar.Value = 100;
                int ok = 0;
                int warn = 0;
                int fail = 0;
                for (int i = 0; i < output.Results.Count; i++)
                {
                    string st = output.Results[i].OverallStatus;
                    if (st == "Succeeded" || st == "Dry-Run OK") { ok++; }
                    else if (st == "Partial / Warning") { warn++; }
                    else { fail++; }
                }
                string doneMsg = string.Format("Batch finished: {0} OK, {1} warning(s), {2} failed.", ok, warn, fail);
                SetBusy(false, doneMsg, false);
                Log("INFO", doneMsg);
                if (output.AuditPaths != null)
                {
                    Log("INFO", "CSV Audit: " + output.AuditPaths.CsvPath);
                }
                ApplyFilters();
            }
            catch (Exception ex)
            {
                SetBusy(false, "Batch execution error", false);
                Log("ERROR", "Batch aborted: " + ex.Message);
                MessageBox.Show(this, ex.Message, "Batch Execution Error", MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
            finally
            {
                _batchCts.Dispose();
                _batchCts = null;
            }
        }

        private void ExportFilteredCsv()
        {
            if (_filteredMachines.Count == 0)
            {
                MessageBox.Show(this, "No devices currently visible to export.", "No Data", MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }
            using (SaveFileDialog sfd = new SaveFileDialog())
            {
                sfd.Title = "Export Filtered Devices CSV";
                sfd.Filter = "CSV files (*.csv)|*.csv";
                sfd.FileName = string.Format("mde_inactive_devices_{0}.csv", DateTime.Now.ToString("yyyyMMdd_HHmm"));
                if (sfd.ShowDialog(this) == DialogResult.OK)
                {
                    AuditExporter.ExportMachinesCsv(_filteredMachines, sfd.FileName);
                    Log("INFO", string.Format("Exported {0} device(s) to {1}", _filteredMachines.Count, sfd.FileName));
                }
            }
        }

        private void ExportLastBatchCsv()
        {
            if (_lastBatchResults.Count == 0)
            {
                MessageBox.Show(this, "Run a Dry-Run or Live remediation batch first.", "No Batch Results", MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }
            using (SaveFileDialog sfd = new SaveFileDialog())
            {
                sfd.Title = "Export Batch Audit Results CSV";
                sfd.Filter = "CSV files (*.csv)|*.csv";
                sfd.FileName = string.Format("mde_offboard_results_{0}.csv", DateTime.Now.ToString("yyyyMMdd_HHmm"));
                if (sfd.ShowDialog(this) == DialogResult.OK)
                {
                    AuditExporter.ExportResultsCsv(_lastBatchResults, sfd.FileName);
                    Log("INFO", string.Format("Exported {0} result(s) to {1}", _lastBatchResults.Count, sfd.FileName));
                }
            }
        }

        private void OpenLogsFolder()
        {
            try
            {
                Directory.CreateDirectory(_auditDir);
                Process.Start(new ProcessStartInfo(_auditDir) { UseShellExecute = true });
            }
            catch (Exception ex)
            {
                Log("WARN", string.Format("Unable to open folder {0}: {1}", _auditDir, ex.Message));
            }
        }

        private void SetBusy(bool busy, string statusText, bool cancellable)
        {
            _busy = busy;
            _progressLabel.Text = statusText;
            bool enabled = !busy;
            _btnBrowser.Enabled = enabled;
            _btnDeviceCode.Enabled = enabled;
            _btnDemo.Enabled = enabled;
            _btnSignOut.Enabled = enabled;
            _btnRefresh.Enabled = enabled;
            _btnExecute.Enabled = enabled;
            _btnCancel.Enabled = busy && cancellable;
        }

        public void SetOptionsForSelfTest(bool dryRun, bool intune, bool entra)
        {
            _chkDryRun.Checked = dryRun;
            _chkIntune.Checked = intune;
            _chkEntra.Checked = entra;
        }

        private void Log(string level, string message)
        {
            string line = string.Format("[{0}] [{1}] {2}\r\n", DateTime.Now.ToString("HH:mm:ss"), level, message);
            _logBox.AppendText(line);
        }

        private void OnMainFormClosing(object sender, FormClosingEventArgs e)
        {
            SaveCurrentSettings();
            if (_batchCts != null)
            {
                _batchCts.Cancel();
            }
        }
    }

    internal static class AuthSessionExtensions
    {
        public static string upnFallback(this AuthSession s)
        {
            return s != null && !string.IsNullOrEmpty(s.Upn) ? s.Upn : "unknown";
        }
    }
}
