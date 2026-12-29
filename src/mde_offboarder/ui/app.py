"""Main Tkinter desktop application for M365 Defender Inactive Device Offboarder."""

from __future__ import annotations

import os
import queue
import threading
import tkinter as tk
from datetime import datetime
from pathlib import Path
from tkinter import filedialog, messagebox, ttk
from typing import Any

from ..audit import export_machines_csv, export_results_csv, get_default_logs_dir
from ..auth import AuthError, AuthManager, AuthSession
from ..config import CLOUD_PROFILES, AppSettings, CloudProfile, load_settings, save_settings
from ..graph_client import DemoGraphClient, GraphClient
from ..mde_client import DemoMdeClient, MdeClient
from ..models import (
    DeviceRemediationResult,
    MachineFilterCriteria,
    MachineRecord,
    RemediationOptions,
    filter_machines,
)
from ..workflow import OffboardWorkflowRunner
from .dialogs import ConfirmExecutionDialog, DeviceCodeDialog, SetupGuideDialog
from .theme import COLORS, apply_theme


class MdeOffboarderApp(tk.Tk):
    """Windows Desktop GUI for enumerating and offboarding inactive MDE devices."""

    COLUMNS = (
        ("select", "Sel", 44, "center"),
        ("computer_dns_name", "Device Name", 205, "w"),
        ("health_status", "Health Status", 120, "w"),
        ("days_inactive", "Days Inactive", 90, "e"),
        ("last_seen", "Last Seen (UTC)", 140, "w"),
        ("os_platform", "OS Platform", 115, "w"),
        ("onboarding_status", "Onboarding", 105, "w"),
        ("offboard_action", "Offboard Action", 110, "w"),
        ("tags", "Portal Tags", 145, "w"),
        ("aad_device_id", "Entra Device ID", 225, "w"),
    )

    def __init__(self, demo_mode: bool = False, withdraw_on_start: bool = False) -> None:
        super().__init__()
        if withdraw_on_start:
            self.withdraw()

        self.title("M365 Defender — Inactive Device Offboarder")
        apply_theme(self)

        screen_w = self.winfo_screenwidth()
        screen_h = self.winfo_screenheight()
        win_w = min(1220, max(960, screen_w - 40))
        win_h = min(660, max(580, screen_h - 50))
        pos_x = max(0, (screen_w - win_w) // 2)
        pos_y = max(0, (screen_h - win_h) // 2)
        self.geometry(f"{win_w}x{win_h}+{pos_x}+{pos_y}")
        self.minsize(960, 580)

        self.settings: AppSettings = load_settings()
        self.event_queue: queue.Queue[tuple[str, Any]] = queue.Queue()

        self.auth_manager: AuthManager | None = None
        self.mde_client: Any = None
        self.graph_client: Any = None
        self.session: AuthSession | None = None
        self.is_demo_mode: bool = False

        self.all_machines: list[MachineRecord] = []
        self.filtered_machines: list[MachineRecord] = []
        self.machines_by_id: dict[str, MachineRecord] = {}
        self.selected_ids: set[str] = set()
        self.last_batch_results: list[DeviceRemediationResult] = []
        self.last_audit_dir: Path = get_default_logs_dir()

        self._sort_column: str = "days_inactive"
        self._sort_reverse: bool = True
        self._busy: bool = False
        self._cancel_event: threading.Event | None = None
        self._device_code_dialog: DeviceCodeDialog | None = None
        self._active_device_flow: dict[str, Any] | None = None
        self._inspected_machine: MachineRecord | None = None

        self._init_vars()
        self._build_layout()
        self._update_action_button_style()
        self._update_kpi_bar()

        self.protocol("WM_DELETE_WINDOW", self._on_close)
        self.after(80, self._poll_queue)

        if demo_mode:
            self.enter_demo_mode()
        else:
            self._log("INFO", "Ready. Enter Tenant ID + App Client ID to sign in, or click 'Try Demo Mode'.")
            self.after(200, self._try_auto_restore_session)

    # ------------------------------------------------------------------
    # State Variables & Layout
    # ------------------------------------------------------------------
    def _init_vars(self) -> None:
        self.cloud_var = tk.StringVar(value=self.settings.cloud_profile)
        self.tenant_var = tk.StringVar(value=self.settings.tenant_id)
        self.client_id_var = tk.StringVar(value=self.settings.client_id)
        self.use_default_scope_var = tk.BooleanVar(value=self.settings.use_default_mde_scope)
        self.conn_status_var = tk.StringVar(value="Not Connected")

        # KPI strip
        self.kpi_var = tk.StringVar(
            value="Inventory: 0 onboarded | Matching Filter: 0 | Pending/Offboarded: 0 | Selected: 0"
        )

        # Filters
        self.filter_inactive_var = tk.BooleanVar(value=True)
        self.filter_nosensor_var = tk.BooleanVar(value=self.settings.include_no_sensor_data)
        self.filter_impaired_var = tk.BooleanVar(value=self.settings.include_impaired)
        self.filter_min_days_var = tk.IntVar(value=self.settings.min_days_inactive)
        self.filter_os_var = tk.StringVar(value="All")
        self.filter_only_onboarded_var = tk.BooleanVar(value=self.settings.only_onboarded)
        self.filter_hide_tagged_var = tk.BooleanVar(value=self.settings.hide_already_tagged)
        self.filter_search_var = tk.StringVar(value="")

        # Remediation
        self.dry_run_var = tk.BooleanVar(value=self.settings.dry_run)
        self.enable_offboard_var = tk.BooleanVar(value=self.settings.enable_offboard)
        self.offboard_comment_var = tk.StringVar(value=self.settings.offboard_comment)
        self.enable_tag_var = tk.BooleanVar(value=self.settings.enable_tag)
        self.tag_value_var = tk.StringVar(value=self.settings.tag_value)
        self.enable_intune_var = tk.BooleanVar(value=self.settings.enable_intune_delete)
        self.enable_entra_var = tk.BooleanVar(value=self.settings.enable_entra_delete)
        self.progress_var = tk.DoubleVar(value=0.0)
        self.progress_text_var = tk.StringVar(value="Idle")

        # Inspector variables
        self.insp_vars: dict[str, tk.StringVar] = {
            "name": tk.StringVar(value="-"),
            "machine_id": tk.StringVar(value="-"),
            "health": tk.StringVar(value="-"),
            "onboarding": tk.StringVar(value="-"),
            "last_seen": tk.StringVar(value="-"),
            "days": tk.StringVar(value="-"),
            "os": tk.StringVar(value="-"),
            "ip": tk.StringVar(value="-"),
            "rbac": tk.StringVar(value="-"),
            "exposure": tk.StringVar(value="-"),
            "tags": tk.StringVar(value="-"),
            "offboard": tk.StringVar(value="-"),
            "aad_id": tk.StringVar(value="-"),
        }

        self.dry_run_var.trace_add("write", lambda *_: self._update_action_button_style())

    def _build_layout(self) -> None:
        self._build_header_bar()
        self._build_filter_bar()
        self._build_center_split()
        self._build_log_panel()

    def _build_header_bar(self) -> None:
        header = tk.Frame(self, bg=COLORS["header_bg"], padx=12, pady=8)
        header.pack(fill="x")

        top_row = tk.Frame(header, bg=COLORS["header_bg"])
        top_row.pack(fill="x")

        tk.Label(
            top_row,
            text="M365 Defender — Inactive Device Offboarder",
            bg=COLORS["header_bg"],
            fg=COLORS["header_fg"],
            font=("Segoe UI", 12, "bold"),
        ).pack(side="left")

        self.conn_badge = tk.Label(
            top_row,
            textvariable=self.conn_status_var,
            bg="#334155",
            fg="#f8fafc",
            font=("Segoe UI", 9, "bold"),
            padx=10,
            pady=2,
        )
        self.conn_badge.pack(side="right")

        auth_row = tk.Frame(header, bg=COLORS["header_bg"])
        auth_row.pack(fill="x", pady=(6, 0))

        def _hlabel(text: str) -> tk.Label:
            return tk.Label(
                auth_row,
                text=text,
                bg=COLORS["header_bg"],
                fg=COLORS["header_muted"],
                font=("Segoe UI", 8, "bold"),
            )

        _hlabel("Cloud:").pack(side="left", padx=(0, 4))
        cloud_cb = ttk.Combobox(
            auth_row,
            textvariable=self.cloud_var,
            values=list(CLOUD_PROFILES.keys()),
            state="readonly",
            width=18,
        )
        cloud_cb.pack(side="left", padx=(0, 8))

        _hlabel("Tenant ID:").pack(side="left", padx=(0, 4))
        ttk.Entry(auth_row, textvariable=self.tenant_var, width=18).pack(side="left", padx=(0, 8))

        _hlabel("Client ID:").pack(side="left", padx=(0, 4))
        ttk.Entry(auth_row, textvariable=self.client_id_var, width=28).pack(side="left", padx=(0, 6))

        tk.Checkbutton(
            auth_row,
            text=".default",
            variable=self.use_default_scope_var,
            bg=COLORS["header_bg"],
            fg=COLORS["header_muted"],
            selectcolor=COLORS["header_bg"],
            activebackground=COLORS["header_bg"],
            activeforeground=COLORS["header_fg"],
            font=("Segoe UI", 8),
        ).pack(side="left", padx=(0, 8))

        self.btn_sign_in_browser = ttk.Button(
            auth_row,
            text="Sign In (Browser)",
            style="Primary.TButton",
            command=self._start_interactive_sign_in,
        )
        self.btn_sign_in_browser.pack(side="left", padx=2)

        self.btn_sign_in_code = ttk.Button(
            auth_row,
            text="Device Code",
            command=self._start_device_code_sign_in,
        )
        self.btn_sign_in_code.pack(side="left", padx=2)

        self.btn_demo = ttk.Button(
            auth_row,
            text="Try Demo Mode",
            command=self.enter_demo_mode,
        )
        self.btn_demo.pack(side="left", padx=2)

        ttk.Button(
            auth_row,
            text="Entra Setup Guide",
            command=lambda: SetupGuideDialog(self),
        ).pack(side="left", padx=2)

        self.btn_sign_out = ttk.Button(
            auth_row,
            text="Sign Out",
            command=self._sign_out,
        )
        self.btn_sign_out.pack(side="right", padx=2)

    def _build_filter_bar(self) -> None:
        strip = ttk.Frame(self, padding=(10, 6))
        strip.pack(fill="x")

        kpi_row = ttk.Frame(strip)
        kpi_row.pack(fill="x", pady=(0, 4))
        ttk.Label(kpi_row, textvariable=self.kpi_var, font=("Segoe UI", 9, "bold")).pack(
            side="left"
        )

        self.btn_refresh = ttk.Button(
            kpi_row,
            text="Refresh Devices",
            style="Primary.TButton",
            command=self.refresh_devices,
        )
        self.btn_refresh.pack(side="right", padx=(4, 0))
        ttk.Button(kpi_row, text="Export CSV", command=self._export_filtered_csv).pack(
            side="right", padx=4
        )
        ttk.Button(kpi_row, text="Clear Selection", command=self.clear_selection).pack(
            side="right", padx=4
        )
        ttk.Button(kpi_row, text="Select All Visible", command=self.select_all_visible).pack(
            side="right", padx=4
        )

        filter_row = ttk.Frame(strip)
        filter_row.pack(fill="x")

        ttk.Label(filter_row, text="Health:", style="Muted.TLabel").pack(side="left", padx=(0, 4))
        for text, var in (
            ("Inactive", self.filter_inactive_var),
            ("NoSensorData", self.filter_nosensor_var),
            ("Impaired", self.filter_impaired_var),
        ):
            ttk.Checkbutton(
                filter_row,
                text=text,
                variable=var,
                command=self.apply_filters,
            ).pack(side="left", padx=(0, 6))

        ttk.Label(filter_row, text="Min Days:", style="Muted.TLabel").pack(
            side="left", padx=(6, 4)
        )
        spin = ttk.Spinbox(
            filter_row,
            from_=0,
            to=3650,
            width=5,
            textvariable=self.filter_min_days_var,
            command=self.apply_filters,
        )
        spin.pack(side="left", padx=(0, 4))
        spin.bind("<Return>", lambda _e: self.apply_filters())
        spin.bind("<FocusOut>", lambda _e: self.apply_filters())

        for days_label, days_val in (("All", 0), ("30d+", 30), ("60d+", 60), ("90d+", 90)):
            ttk.Button(
                filter_row,
                text=days_label,
                width=4,
                command=lambda v=days_val: self._set_min_days(v),
            ).pack(side="left", padx=1)

        ttk.Label(filter_row, text="OS:", style="Muted.TLabel").pack(side="left", padx=(8, 4))
        self.os_combo = ttk.Combobox(
            filter_row,
            textvariable=self.filter_os_var,
            values=["All"],
            state="readonly",
            width=14,
        )
        self.os_combo.pack(side="left", padx=(0, 8))
        self.os_combo.bind("<<ComboboxSelected>>", lambda _e: self.apply_filters())

        ttk.Checkbutton(
            filter_row,
            text="Only Onboarded",
            variable=self.filter_only_onboarded_var,
            command=self.apply_filters,
        ).pack(side="left", padx=(0, 6))

        ttk.Checkbutton(
            filter_row,
            text="Hide Tagged",
            variable=self.filter_hide_tagged_var,
            command=self.apply_filters,
        ).pack(side="left", padx=(0, 8))

        ttk.Label(filter_row, text="Search:", style="Muted.TLabel").pack(side="left", padx=(2, 4))
        search_entry = ttk.Entry(filter_row, textvariable=self.filter_search_var, width=18)
        search_entry.pack(side="left", fill="x", expand=True)
        search_entry.bind("<KeyRelease>", lambda _e: self.apply_filters())

    def _build_center_split(self) -> None:
        paned = ttk.PanedWindow(self, orient="horizontal")
        paned.pack(fill="both", expand=True, padx=10, pady=(0, 6))

        # Left pane: Device table
        table_card = ttk.Frame(paned, style="Card.TFrame", padding=6)
        paned.add(table_card, weight=68)

        tree_wrap = ttk.Frame(table_card, style="Card.TFrame")
        tree_wrap.pack(fill="both", expand=True)

        col_ids = [c[0] for c in self.COLUMNS]
        self.tree = ttk.Treeview(
            tree_wrap,
            columns=col_ids,
            show="headings",
            selectmode="browse",
        )
        y_scroll = ttk.Scrollbar(tree_wrap, orient="vertical", command=self.tree.yview)
        x_scroll = ttk.Scrollbar(tree_wrap, orient="horizontal", command=self.tree.xview)
        self.tree.configure(yscrollcommand=y_scroll.set, xscrollcommand=x_scroll.set)

        for col_id, heading, width, anchor in self.COLUMNS:
            self.tree.heading(
                col_id,
                text=heading,
                command=lambda cid=col_id: self._on_column_header_click(cid),
            )
            self.tree.column(col_id, width=width, minwidth=36, anchor=anchor, stretch=False)

        self.tree.tag_configure("odd", background=COLORS["surface"])
        self.tree.tag_configure("even", background=COLORS["row_alt"])
        self.tree.tag_configure("pending", background=COLORS["row_pending"])
        self.tree.tag_configure("tagged", foreground=COLORS["muted"])

        self.tree.grid(row=0, column=0, sticky="nsew")
        y_scroll.grid(row=0, column=1, sticky="ns")
        x_scroll.grid(row=1, column=0, sticky="ew")
        tree_wrap.rowconfigure(0, weight=1)
        tree_wrap.columnconfigure(0, weight=1)

        self.tree.bind("<Button-1>", self._on_tree_click)
        self.tree.bind("<space>", self._on_tree_space)
        self.tree.bind("<<TreeviewSelect>>", self._on_tree_select)

        # Right pane: Vertically scrollable Inspector + Remediation Controls
        right_outer = ttk.Frame(paned, style="Card.TFrame")
        paned.add(right_outer, weight=32)

        self._right_canvas = tk.Canvas(
            right_outer,
            bg=COLORS["surface"],
            highlightthickness=0,
            bd=0,
        )
        right_scroll = ttk.Scrollbar(
            right_outer, orient="vertical", command=self._right_canvas.yview
        )
        self._right_canvas.configure(yscrollcommand=right_scroll.set)
        self._right_canvas.pack(side="left", fill="both", expand=True)
        right_scroll.pack(side="right", fill="y")

        self._right_inner = ttk.Frame(self._right_canvas, style="Card.TFrame", padding=10)
        self._right_window_id = self._right_canvas.create_window(
            (0, 0), window=self._right_inner, anchor="nw"
        )
        self._right_inner.bind(
            "<Configure>",
            lambda _e: self._right_canvas.configure(
                scrollregion=self._right_canvas.bbox("all")
            ),
        )
        self._right_canvas.bind(
            "<Configure>",
            lambda e: self._right_canvas.itemconfigure(self._right_window_id, width=e.width),
        )
        self._right_canvas.bind(
            "<Enter>",
            lambda _e: self._right_canvas.bind_all("<MouseWheel>", self._on_right_mousewheel),
        )
        self._right_canvas.bind(
            "<Leave>",
            lambda _e: self._right_canvas.unbind_all("<MouseWheel>"),
        )

        self._build_inspector_section(self._right_inner)
        ttk.Separator(self._right_inner, orient="horizontal").pack(fill="x", pady=8)
        self._build_remediation_section(self._right_inner)

    def _on_right_mousewheel(self, event: tk.Event) -> None:
        if self._right_canvas.winfo_exists():
            self._right_canvas.yview_scroll(int(-1 * (event.delta / 120)), "units")

    def _build_inspector_section(self, parent: ttk.Frame) -> None:
        ttk.Label(parent, text="Device Inspector", style="CardTitle.TLabel").pack(anchor="w")
        grid = ttk.Frame(parent, style="Card.TFrame")
        grid.pack(fill="x", pady=(4, 4))
        grid.columnconfigure(1, weight=1)

        rows = [
            ("Hostname:", "name"),
            ("MDE ID:", "machine_id"),
            ("Health / Onboard:", "health"),
            ("Last Seen:", "last_seen"),
            ("OS / IP:", "os"),
            ("RBAC / Exposure:", "rbac"),
            ("Offboard Action:", "offboard"),
            ("Tags:", "tags"),
            ("Entra Device ID:", "aad_id"),
        ]
        for idx, (label_text, key) in enumerate(rows):
            ttk.Label(grid, text=label_text, style="CardMuted.TLabel").grid(
                row=idx, column=0, sticky="nw", padx=(0, 6), pady=1
            )
            ttk.Label(
                grid,
                textvariable=self.insp_vars[key],
                style="Card.TLabel",
                wraplength=230,
                justify="left",
            ).grid(row=idx, column=1, sticky="nw", pady=1)

        copy_row = ttk.Frame(parent, style="Card.TFrame")
        copy_row.pack(fill="x", pady=(4, 0))
        ttk.Button(copy_row, text="Copy MDE ID", command=self._copy_machine_id).pack(
            side="left", padx=(0, 4)
        )
        ttk.Button(copy_row, text="Copy Entra ID", command=self._copy_aad_id).pack(side="left")

    def _build_remediation_section(self, parent: ttk.Frame) -> None:
        ttk.Label(
            parent,
            text="Offboarding & Portal Removal",
            style="CardTitle.TLabel",
        ).pack(anchor="w")

        ttk.Label(
            parent,
            text=(
                "MDE retains machine records until the tenant retention window (30–180d) expires. "
                "Tagging lets you hide offboarded devices from portal views immediately."
            ),
            style="CardMuted.TLabel",
            wraplength=330,
            justify="left",
        ).pack(anchor="w", pady=(2, 6))

        ttk.Checkbutton(
            parent,
            text="Dry-Run Mode (Safe Preview — no API writes)",
            variable=self.dry_run_var,
            style="Card.TCheckbutton",
        ).pack(anchor="w", pady=(0, 6))

        ttk.Checkbutton(
            parent,
            text="1. Trigger MDE Offboard API",
            variable=self.enable_offboard_var,
            style="Card.TCheckbutton",
        ).pack(anchor="w")
        ttk.Label(parent, text="Offboard Audit Comment (required):", style="CardMuted.TLabel").pack(
            anchor="w", padx=(18, 0)
        )
        ttk.Entry(parent, textvariable=self.offboard_comment_var).pack(
            fill="x", padx=(18, 0), pady=(2, 6)
        )

        ttk.Checkbutton(
            parent,
            text="2. Apply MDE Portal Exclusion Tag",
            variable=self.enable_tag_var,
            style="Card.TCheckbutton",
        ).pack(anchor="w")
        tag_row = ttk.Frame(parent, style="Card.TFrame")
        tag_row.pack(fill="x", padx=(18, 0), pady=(2, 6))
        ttk.Label(tag_row, text="Tag:", style="CardMuted.TLabel").pack(side="left", padx=(0, 6))
        ttk.Entry(tag_row, textvariable=self.tag_value_var, width=20).pack(
            side="left", fill="x", expand=True
        )

        ttk.Checkbutton(
            parent,
            text="3. Delete Managed Device from Intune (Graph)",
            variable=self.enable_intune_var,
            style="Card.TCheckbutton",
        ).pack(anchor="w", pady=1)

        ttk.Checkbutton(
            parent,
            text="4. Delete Device Object from Entra ID (Graph)",
            variable=self.enable_entra_var,
            style="Card.TCheckbutton",
        ).pack(anchor="w", pady=(1, 8))

        btn_row = ttk.Frame(parent, style="Card.TFrame")
        btn_row.pack(fill="x", pady=(2, 6))
        self.btn_execute = ttk.Button(
            btn_row,
            text="Preview Offboarding (Dry-Run) [0]",
            style="Primary.TButton",
            command=self.start_remediation_batch,
        )
        self.btn_execute.pack(side="left", fill="x", expand=True, padx=(0, 4))

        self.btn_cancel = ttk.Button(
            btn_row,
            text="Cancel",
            state="disabled",
            command=self._cancel_batch,
        )
        self.btn_cancel.pack(side="right")

        self.progress_bar = ttk.Progressbar(
            parent,
            variable=self.progress_var,
            maximum=100.0,
            mode="determinate",
        )
        self.progress_bar.pack(fill="x", pady=(0, 2))
        ttk.Label(parent, textvariable=self.progress_text_var, style="CardMuted.TLabel").pack(
            anchor="w"
        )

    def _build_log_panel(self) -> None:
        log_outer = ttk.Frame(self, padding=(10, 0, 10, 8))
        log_outer.pack(fill="x")

        bar = ttk.Frame(log_outer)
        bar.pack(fill="x", pady=(0, 3))
        ttk.Label(bar, text="Activity & Audit Log", font=("Segoe UI", 9, "bold")).pack(side="left")

        ttk.Button(bar, text="Open Logs Folder", command=self._open_logs_folder).pack(
            side="right", padx=(4, 0)
        )
        ttk.Button(bar, text="Export Last Batch CSV", command=self._export_last_batch_csv).pack(
            side="right"
        )

        text_wrap = ttk.Frame(log_outer)
        text_wrap.pack(fill="x")
        self.log_text = tk.Text(
            text_wrap,
            height=6,
            wrap="word",
            bg=COLORS["log_bg"],
            fg=COLORS["log_fg"],
            font=("Consolas", 8),
            relief="flat",
            padx=8,
            pady=6,
            state="disabled",
        )
        log_scroll = ttk.Scrollbar(text_wrap, orient="vertical", command=self.log_text.yview)
        self.log_text.configure(yscrollcommand=log_scroll.set)
        self.log_text.pack(side="left", fill="x", expand=True)
        log_scroll.pack(side="right", fill="y")

    # ------------------------------------------------------------------
    # Logging & Queue Dispatch
    # ------------------------------------------------------------------
    def _log(self, level: str, message: str) -> None:
        stamp = datetime.now().strftime("%H:%M:%S")
        line = f"[{stamp}] [{level}] {message}\n"
        self.log_text.configure(state="normal")
        self.log_text.insert("end", line)
        self.log_text.see("end")
        self.log_text.configure(state="disabled")

    def _poll_queue(self) -> None:
        try:
            while True:
                event, payload = self.event_queue.get_nowait()
                self._handle_queue_event(event, payload)
        except queue.Empty:
            pass
        if self.winfo_exists():
            self.after(80, self._poll_queue)

    def _handle_queue_event(self, event: str, payload: Any) -> None:
        if event == "log":
            level, msg = payload
            self._log(level, msg)
        elif event == "auth_success":
            self._on_auth_success(payload)
        elif event == "auth_error":
            self._set_busy(False, "Authentication failed")
            self._close_device_code_dialog()
            self._log("ERROR", str(payload))
            messagebox.showerror("Sign-In Error", str(payload), parent=self)
        elif event == "device_code_ready":
            flow = payload
            self._active_device_flow = flow
            self._device_code_dialog = DeviceCodeDialog(
                self,
                verification_uri=flow.get("verification_uri", "https://microsoft.com/devicelogin"),
                user_code=flow.get("user_code", ""),
                on_cancel=self._cancel_device_code_flow,
            )
        elif event == "machines_progress":
            self.progress_text_var.set(f"Loading devices from MDE... ({payload} fetched)")
        elif event == "machines_loaded":
            self._on_machines_loaded(payload)
        elif event == "machines_error":
            self._set_busy(False, "Device load failed")
            self._log("ERROR", f"Failed to load devices: {payload}")
            messagebox.showerror("Load Devices Error", str(payload), parent=self)
        elif event == "batch_progress":
            done, total, result = payload
            pct = (done / total * 100.0) if total else 100.0
            self.progress_var.set(pct)
            self.progress_text_var.set(
                f"Processing {done}/{total}: {result.computer_dns_name or result.machine_id} -> {result.overall_status}"
            )
        elif event == "batch_done":
            results, audit_paths = payload
            self._on_batch_done(results, audit_paths)
        elif event == "batch_error":
            self._set_busy(False, "Batch execution error")
            self._log("ERROR", f"Batch aborted: {payload}")
            messagebox.showerror("Batch Execution Error", str(payload), parent=self)

    # ------------------------------------------------------------------
    # Authentication & Demo Mode
    # ------------------------------------------------------------------
    def _current_profile(self) -> CloudProfile:
        return CLOUD_PROFILES.get(self.cloud_var.get(), CLOUD_PROFILES["Commercial (Global)"])

    def _build_auth_manager(self) -> AuthManager:
        return AuthManager(
            client_id=self.client_id_var.get().strip(),
            tenant_id=self.tenant_var.get().strip() or "organizations",
            profile=self._current_profile(),
            use_default_mde_scope=self.use_default_scope_var.get(),
        )

    def _try_auto_restore_session(self) -> None:
        client_id = self.client_id_var.get().strip()
        if not client_id:
            return
        try:
            mgr = self._build_auth_manager()
            session = mgr.try_restore_session()
            if session:
                self.auth_manager = mgr
                self._on_auth_success(session, auto_refresh=True)
        except Exception as exc:
            self._log("WARN", f"Silent session restore skipped: {exc}")

    def _start_interactive_sign_in(self) -> None:
        if self._busy:
            return
        if not self.client_id_var.get().strip():
            messagebox.showinfo(
                "App Client ID Required",
                "Enter your Entra ID App Registration Client ID (see 'Entra Setup Guide'), "
                "or click 'Try Demo Mode' to test offline.",
                parent=self,
            )
            return
        self._save_current_settings()
        try:
            mgr = self._build_auth_manager()
        except Exception as exc:
            messagebox.showerror("Configuration Error", str(exc), parent=self)
            return
        self.auth_manager = mgr
        need_intune = self.enable_intune_var.get()
        need_entra = self.enable_entra_var.get()

        self._set_busy(True, "Opening browser for Microsoft Entra sign-in...")
        self._log("INFO", "Launching interactive browser sign-in...")

        def _worker() -> None:
            try:
                session = mgr.sign_in_interactive(
                    need_intune=need_intune,
                    need_entra=need_entra,
                )
                self.event_queue.put(("auth_success", session))
            except Exception as exc:
                self.event_queue.put(("auth_error", str(exc)))

        threading.Thread(target=_worker, daemon=True).start()

    def _start_device_code_sign_in(self) -> None:
        if self._busy:
            return
        if not self.client_id_var.get().strip():
            messagebox.showinfo(
                "App Client ID Required",
                "Enter your Entra ID App Registration Client ID first, or use 'Try Demo Mode'.",
                parent=self,
            )
            return
        self._save_current_settings()
        mgr = self._build_auth_manager()
        self.auth_manager = mgr
        self._set_busy(True, "Initiating Device Code sign-in...")
        self._log("INFO", "Initiating OAuth 2.0 Device Code flow...")

        def _worker() -> None:
            try:
                flow = mgr.initiate_device_code_flow()
                self.event_queue.put(("device_code_ready", flow))
                session = mgr.complete_device_code_flow(flow)
                self.event_queue.put(("auth_success", session))
            except Exception as exc:
                self.event_queue.put(("auth_error", str(exc)))

        threading.Thread(target=_worker, daemon=True).start()

    def _cancel_device_code_flow(self) -> None:
        if self.auth_manager and self._active_device_flow:
            self.auth_manager.cancel_device_flow(self._active_device_flow)
        self._active_device_flow = None
        self._log("WARN", "Device code sign-in cancelled by user.")

    def _close_device_code_dialog(self) -> None:
        if self._device_code_dialog and self._device_code_dialog.winfo_exists():
            self._device_code_dialog.destroy()
        self._device_code_dialog = None
        self._active_device_flow = None

    def _on_auth_success(self, session: AuthSession, auto_refresh: bool = True) -> None:
        self._close_device_code_dialog()
        self.session = session
        self.is_demo_mode = session.is_demo
        profile = self._current_profile()

        if session.is_demo:
            self.mde_client = DemoMdeClient()
            self.graph_client = DemoGraphClient()
            self.conn_status_var.set("DEMO MODE (Offline Simulation)")
            self.conn_badge.configure(bg=COLORS["demo"])
        else:
            assert self.auth_manager is not None
            self.mde_client = MdeClient(
                api_base=profile.mde_api_base,
                token_getter=self.auth_manager.get_mde_token,
            )
            self.graph_client = GraphClient(
                graph_base=profile.graph_api_base,
                token_getter=lambda: self.auth_manager.get_graph_token(  # type: ignore[union-attr]
                    need_intune=self.enable_intune_var.get(),
                    need_entra=self.enable_entra_var.get(),
                    allow_interactive=True,
                ),
            )
            self.conn_status_var.set(f"Connected: {session.upn}")
            self.conn_badge.configure(bg=COLORS["success"])

        self._set_busy(False, "Signed in")
        self._save_current_settings()
        self._log("INFO", f"Signed in as {session.upn} ({session.auth_method}).")
        if auto_refresh:
            self.refresh_devices()

    def enter_demo_mode(self) -> None:
        """Connect using the built-in offline simulated MDE & Graph clients."""
        if self._busy:
            return
        demo_session = AuthSession(
            upn="demo.analyst@contoso.onmicrosoft.com",
            display_name="Demo Security Analyst",
            tenant_id="demo-tenant",
            auth_method="Offline Simulation",
            is_demo=True,
        )
        self._on_auth_success(demo_session, auto_refresh=True)

    def _sign_out(self) -> None:
        if self._busy:
            return
        if self.auth_manager:
            self.auth_manager.sign_out()
        self.auth_manager = None
        self.mde_client = None
        self.graph_client = None
        self.session = None
        self.is_demo_mode = False
        self.all_machines = []
        self.filtered_machines = []
        self.machines_by_id = {}
        self.selected_ids.clear()
        self._refresh_tree()
        self._clear_inspector()
        self.conn_status_var.set("Not Connected")
        self.conn_badge.configure(bg="#334155")
        self.progress_var.set(0.0)
        self.progress_text_var.set("Signed out")
        self._log("INFO", "Signed out and cleared local session.")

    # ------------------------------------------------------------------
    # Device Loading & Filtering
    # ------------------------------------------------------------------
    def refresh_devices(self) -> None:
        """Fetch MDE devices and recent offboard actions in a background thread."""
        if self._busy:
            return
        if self.mde_client is None:
            messagebox.showinfo(
                "Not Connected",
                "Sign in to Microsoft 365 Defender or click 'Try Demo Mode' first.",
                parent=self,
            )
            return

        if self.is_demo_mode:
            machines = self.mde_client.list_machines()
            self.mde_client.enrich_machines_with_actions(machines)
            self._on_machines_loaded(machines)
            return

        self._set_busy(True, "Loading devices from Microsoft 365 Defender...")
        self._log("INFO", f"Querying {self._current_profile().mde_api_base}/api/machines ...")

        client = self.mde_client

        def _worker() -> None:
            try:
                machines = client.list_machines(
                    progress_cb=lambda count: self.event_queue.put(("machines_progress", count))
                )
                client.enrich_machines_with_actions(machines)
                self.event_queue.put(("machines_loaded", machines))
            except Exception as exc:
                self.event_queue.put(("machines_error", str(exc)))

        threading.Thread(target=_worker, daemon=True).start()

    def _on_machines_loaded(self, machines: list[MachineRecord]) -> None:
        self.all_machines = machines
        self.machines_by_id = {m.id: m for m in machines}
        self.selected_ids.intersection_update(self.machines_by_id.keys())

        os_values = sorted({m.os_platform for m in machines if m.os_platform})
        self.os_combo.configure(values=["All", *os_values])
        if self.filter_os_var.get() not in ["All", *os_values]:
            self.filter_os_var.set("All")

        self._set_busy(False, f"Loaded {len(machines)} device(s)")
        self._log("INFO", f"Loaded {len(machines)} total device record(s) from MDE inventory.")
        self.apply_filters()

    def _set_min_days(self, days: int) -> None:
        self.filter_min_days_var.set(days)
        self.apply_filters()

    def current_filter_criteria(self) -> MachineFilterCriteria:
        try:
            min_days = max(0, int(self.filter_min_days_var.get()))
        except (tk.TclError, ValueError):
            min_days = 0
        hide_tag = self.tag_value_var.get().strip() if self.filter_hide_tagged_var.get() else None
        return MachineFilterCriteria(
            include_inactive=self.filter_inactive_var.get(),
            include_no_sensor_data=self.filter_nosensor_var.get(),
            include_impaired=self.filter_impaired_var.get(),
            only_onboarded=self.filter_only_onboarded_var.get(),
            min_days_inactive=min_days,
            os_platform=self.filter_os_var.get(),
            hide_tagged_with=hide_tag,
            search_query=self.filter_search_var.get(),
        )

    def apply_filters(self) -> None:
        """Apply UI filter criteria, sort, and refresh the Treeview."""
        criteria = self.current_filter_criteria()
        self.filtered_machines = filter_machines(self.all_machines, criteria)
        self._sort_filtered_machines()
        self._refresh_tree()
        self._update_kpi_bar()
        self._update_action_button_style()

    def _on_column_header_click(self, col_id: str) -> None:
        if col_id == "select":
            if len(self.selected_ids) == len(self.filtered_machines) and self.filtered_machines:
                self.clear_selection()
            else:
                self.select_all_visible()
            return
        if self._sort_column == col_id:
            self._sort_reverse = not self._sort_reverse
        else:
            self._sort_column = col_id
            self._sort_reverse = col_id == "days_inactive"
        self._sort_filtered_machines()
        self._refresh_tree()

    def _sort_filtered_machines(self) -> None:
        col = self._sort_column

        def _key(m: MachineRecord) -> Any:
            if col == "days_inactive":
                return m.days_inactive if m.days_inactive is not None else -1
            if col == "last_seen":
                return m.last_seen.timestamp() if m.last_seen else 0.0
            if col == "computer_dns_name":
                return m.display_name.lower()
            if col == "health_status":
                return m.health_status.lower()
            if col == "os_platform":
                return m.os_platform.lower()
            if col == "onboarding_status":
                return m.onboarding_status.lower()
            if col == "offboard_action":
                return m.last_offboard_status.lower()
            if col == "tags":
                return ",".join(m.machine_tags).lower()
            if col == "aad_device_id":
                return (m.aad_device_id or "").lower()
            return m.display_name.lower()

        self.filtered_machines.sort(key=_key, reverse=self._sort_reverse)

    def _refresh_tree(self) -> None:
        focused = self.tree.focus()
        for item_id in self.tree.get_children():
            self.tree.delete(item_id)

        tag_target = self.tag_value_var.get().strip()
        for idx, m in enumerate(self.filtered_machines):
            checked = "☑" if m.id in self.selected_ids else "☐"
            days_txt = str(m.days_inactive) if m.days_inactive is not None else "-"
            os_txt = f"{m.os_platform} {m.os_version}".strip()
            tags_txt = ", ".join(m.machine_tags)
            action_txt = m.last_offboard_status or "-"

            row_tags = ["even" if idx % 2 == 0 else "odd"]
            if m.last_offboard_status.lower() in {"pending", "inprogress"}:
                row_tags.append("pending")
            if tag_target and m.has_tag(tag_target):
                row_tags.append("tagged")

            self.tree.insert(
                "",
                "end",
                iid=m.id,
                values=(
                    checked,
                    m.display_name,
                    m.health_status,
                    days_txt,
                    m.last_seen_str,
                    os_txt,
                    m.onboarding_status,
                    action_txt,
                    tags_txt,
                    m.aad_device_id or "(None)",
                ),
                tags=tuple(row_tags),
            )

        if focused and self.tree.exists(focused):
            self.tree.selection_set(focused)
            self.tree.focus(focused)
        elif self.filtered_machines:
            first_id = self.filtered_machines[0].id
            self.tree.selection_set(first_id)
            self.tree.focus(first_id)
            self._populate_inspector(self.filtered_machines[0])
        else:
            self._clear_inspector()

    # ------------------------------------------------------------------
    # Selection & Inspector
    # ------------------------------------------------------------------
    def _on_tree_click(self, event: tk.Event) -> str | None:
        region = self.tree.identify("region", event.x, event.y)
        if region != "cell":
            return None
        row_id = self.tree.identify_row(event.y)
        col = self.tree.identify_column(event.x)
        if row_id and col == "#1":
            self.toggle_selection(row_id)
            self.tree.selection_set(row_id)
            self.tree.focus(row_id)
            return "break"
        return None

    def _on_tree_space(self, _event: tk.Event) -> str:
        sel = self.tree.selection()
        if sel:
            self.toggle_selection(sel[0])
        return "break"

    def _on_tree_select(self, _event: tk.Event) -> None:
        sel = self.tree.selection()
        if not sel:
            return
        machine = self.machines_by_id.get(sel[0])
        if machine:
            self._populate_inspector(machine)

    def toggle_selection(self, machine_id: str) -> None:
        """Toggle checkbox selection for a single machine ID."""
        if machine_id not in self.machines_by_id:
            return
        if machine_id in self.selected_ids:
            self.selected_ids.remove(machine_id)
            mark = "☐"
        else:
            self.selected_ids.add(machine_id)
            mark = "☑"
        if self.tree.exists(machine_id):
            vals = list(self.tree.item(machine_id, "values"))
            if vals:
                vals[0] = mark
                self.tree.item(machine_id, values=vals)
        self._update_kpi_bar()
        self._update_action_button_style()

    def select_all_visible(self) -> None:
        """Select every currently visible row in the filtered table."""
        for m in self.filtered_machines:
            self.selected_ids.add(m.id)
        self._refresh_tree()
        self._update_kpi_bar()
        self._update_action_button_style()

    def clear_selection(self) -> None:
        """Clear all device selections."""
        self.selected_ids.clear()
        self._refresh_tree()
        self._update_kpi_bar()
        self._update_action_button_style()

    def _populate_inspector(self, m: MachineRecord) -> None:
        self._inspected_machine = m
        self.insp_vars["name"].set(m.display_name)
        self.insp_vars["machine_id"].set(m.id)
        self.insp_vars["health"].set(f"{m.health_status} / {m.onboarding_status}")
        days_s = f"{m.days_inactive}d ago" if m.days_inactive is not None else "Unknown"
        self.insp_vars["last_seen"].set(f"{m.last_seen_str} ({days_s})")
        self.insp_vars["os"].set(f"{m.os_platform} {m.os_version}  |  {m.last_ip_address or '-'}")
        self.insp_vars["rbac"].set(
            f"{m.rbac_group_name or '-'}  |  Exposure: {m.exposure_level or '-'}"
        )
        action_s = m.last_offboard_status or "None"
        if m.last_offboard_action_id:
            action_s += f" ({m.last_offboard_action_id})"
        self.insp_vars["offboard"].set(action_s)
        self.insp_vars["tags"].set(", ".join(m.machine_tags) if m.machine_tags else "(None)")
        self.insp_vars["aad_id"].set(m.aad_device_id or "(None — Workgroup / Unjoined)")

    def _clear_inspector(self) -> None:
        self._inspected_machine = None
        for var in self.insp_vars.values():
            var.set("-")

    def _copy_machine_id(self) -> None:
        if self._inspected_machine:
            self.clipboard_clear()
            self.clipboard_append(self._inspected_machine.id)
            self._log("INFO", f"Copied MDE Machine ID: {self._inspected_machine.id}")

    def _copy_aad_id(self) -> None:
        if self._inspected_machine and self._inspected_machine.aad_device_id:
            self.clipboard_clear()
            self.clipboard_append(self._inspected_machine.aad_device_id)
            self._log("INFO", f"Copied Entra Device ID: {self._inspected_machine.aad_device_id}")

    def _update_kpi_bar(self) -> None:
        onboarded_total = sum(1 for m in self.all_machines if m.is_onboarded)
        pending_count = sum(
            1
            for m in self.all_machines
            if m.last_offboard_status.lower() in {"pending", "inprogress", "succeeded"}
        )
        self.kpi_var.set(
            f"Inventory: {onboarded_total} onboarded ({len(self.all_machines)} total) | "
            f"Matching Filter: {len(self.filtered_machines)} | "
            f"Offboard Actions: {pending_count} | "
            f"Selected: {len(self.selected_ids)}"
        )

    def _update_action_button_style(self) -> None:
        count = len(self.selected_ids)
        if self.dry_run_var.get():
            self.btn_execute.configure(
                text=f"Preview Offboarding (Dry-Run) [{count}]",
                style="Primary.TButton",
            )
        else:
            self.btn_execute.configure(
                text=f"Execute Live Offboarding [{count}]",
                style="Danger.TButton",
            )

    # ------------------------------------------------------------------
    # Batch Remediation Execution
    # ------------------------------------------------------------------
    def current_remediation_options(self) -> RemediationOptions:
        return RemediationOptions(
            dry_run=self.dry_run_var.get(),
            enable_offboard=self.enable_offboard_var.get(),
            offboard_comment=self.offboard_comment_var.get().strip()
            or "Offboarded inactive device via MDE Device Offboarder",
            enable_tag=self.enable_tag_var.get(),
            tag_value=self.tag_value_var.get().strip() or "Offboarded",
            enable_intune_delete=self.enable_intune_var.get(),
            enable_entra_delete=self.enable_entra_var.get(),
        )

    def start_remediation_batch(self, skip_confirmation: bool = False) -> None:
        """Validate selections, prompt for OFFBOARD confirmation if Live, and run batch."""
        if self._busy:
            return
        if self.mde_client is None:
            messagebox.showinfo(
                "Not Connected",
                "Sign in to Microsoft 365 Defender or activate Demo Mode first.",
                parent=self,
            )
            return

        targets = [
            self.machines_by_id[mid]
            for mid in self.selected_ids
            if mid in self.machines_by_id
        ]
        if not targets:
            messagebox.showinfo(
                "No Devices Selected",
                "Select one or more devices using the checkboxes in the 'Sel' column.",
                parent=self,
            )
            return

        options = self.current_remediation_options()
        if not any(
            [
                options.enable_offboard,
                options.enable_tag,
                options.enable_intune_delete,
                options.enable_entra_delete,
            ]
        ):
            messagebox.showwarning(
                "No Actions Selected",
                "Enable at least one remediation step (Offboard, Tag, Intune, or Entra).",
                parent=self,
            )
            return

        if not options.dry_run and not skip_confirmation:
            summary: list[str] = []
            if options.enable_offboard:
                summary.append(f"MDE Offboard API (Comment: '{options.offboard_comment}')")
            if options.enable_tag:
                summary.append(f"Apply MDE Portal Tag '{options.tag_value}'")
            if options.enable_intune_delete:
                summary.append("DELETE matching Intune Managed Device(s)")
            if options.enable_entra_delete:
                summary.append("DELETE matching Microsoft Entra ID Device Object(s)")

            dlg = ConfirmExecutionDialog(
                self,
                device_count=len(targets),
                sample_names=[m.display_name for m in targets],
                actions_summary=summary,
                has_destructive_graph=(
                    options.enable_intune_delete or options.enable_entra_delete
                ),
            )
            self.wait_window(dlg)
            if not dlg.confirmed:
                self._log("WARN", "Live remediation cancelled at confirmation dialog.")
                return

        self._save_current_settings()

        # Pre-acquire Graph token on UI/auth path before spinning worker if live Graph enabled
        if (
            not options.dry_run
            and not self.is_demo_mode
            and (options.enable_intune_delete or options.enable_entra_delete)
            and self.auth_manager is not None
        ):
            try:
                self.auth_manager.get_graph_token(
                    need_intune=options.enable_intune_delete,
                    need_entra=options.enable_entra_delete,
                    allow_interactive=True,
                )
            except AuthError as exc:
                messagebox.showerror("Microsoft Graph Consent Required", str(exc), parent=self)
                self._log("ERROR", str(exc))
                return

        actor_upn = self.session.upn if self.session else "unknown"
        self._cancel_event = threading.Event()
        self._set_busy(True, f"Running batch for {len(targets)} device(s)...", cancellable=True)
        self.progress_var.set(0.0)

        runner = OffboardWorkflowRunner(logs_dir=self.last_audit_dir)

        def _worker() -> None:
            try:
                results, audit_paths = runner.run_batch(
                    machines=targets,
                    options=options,
                    actor_upn=actor_upn,
                    mde_client=self.mde_client,
                    graph_client=self.graph_client,
                    cancel_event=self._cancel_event,
                    on_progress=lambda i, n, res: self.event_queue.put(
                        ("batch_progress", (i, n, res))
                    ),
                    on_log=lambda lvl, msg: self.event_queue.put(("log", (lvl, msg))),
                )
                self.event_queue.put(("batch_done", (results, audit_paths)))
            except Exception as exc:
                self.event_queue.put(("batch_error", str(exc)))

        threading.Thread(target=_worker, daemon=True).start()

    def _cancel_batch(self) -> None:
        if self._cancel_event:
            self._cancel_event.set()
            self.btn_cancel.configure(state="disabled")
            self._log("WARN", "Cancellation requested; stopping after current device...")

    def _on_batch_done(
        self,
        results: list[DeviceRemediationResult],
        audit_paths: tuple[Path, Path] | None,
    ) -> None:
        self.last_batch_results = results
        self.progress_var.set(100.0)
        succeeded = sum(1 for r in results if r.overall_status in {"Succeeded", "Dry-Run OK"})
        warn = sum(1 for r in results if r.overall_status == "Partial / Warning")
        failed = sum(1 for r in results if r.overall_status == "Failed")

        summary = f"Batch finished: {succeeded} OK, {warn} warning(s), {failed} failed."
        self._set_busy(False, summary)
        self._log("INFO", summary)
        if audit_paths:
            self._log("INFO", f"CSV Audit: {audit_paths[0]}")

        self.apply_filters()
        if self._inspected_machine and self._inspected_machine.id in self.machines_by_id:
            self._populate_inspector(self.machines_by_id[self._inspected_machine.id])

    # ------------------------------------------------------------------
    # Export & Helpers
    # ------------------------------------------------------------------
    def _export_filtered_csv(self) -> None:
        if not self.filtered_machines:
            messagebox.showinfo("No Data", "No devices currently visible to export.", parent=self)
            return
        path = filedialog.asksaveasfilename(
            parent=self,
            title="Export Filtered Devices CSV",
            defaultextension=".csv",
            filetypes=[("CSV files", "*.csv")],
            initialfile=f"mde_inactive_devices_{datetime.now().strftime('%Y%m%d_%H%M')}.csv",
        )
        if path:
            export_machines_csv(self.filtered_machines, Path(path))
            self._log("INFO", f"Exported {len(self.filtered_machines)} device(s) to {path}")

    def _export_last_batch_csv(self) -> None:
        if not self.last_batch_results:
            messagebox.showinfo(
                "No Batch Results",
                "Run a Dry-Run or Live remediation batch first.",
                parent=self,
            )
            return
        path = filedialog.asksaveasfilename(
            parent=self,
            title="Export Batch Audit Results CSV",
            defaultextension=".csv",
            filetypes=[("CSV files", "*.csv")],
            initialfile=f"mde_offboard_results_{datetime.now().strftime('%Y%m%d_%H%M')}.csv",
        )
        if path:
            export_results_csv(self.last_batch_results, Path(path))
            self._log("INFO", f"Exported {len(self.last_batch_results)} result(s) to {path}")

    def _open_logs_folder(self) -> None:
        self.last_audit_dir.mkdir(parents=True, exist_ok=True)
        try:
            os.startfile(str(self.last_audit_dir))
        except Exception as exc:
            self._log("WARN", f"Unable to open folder {self.last_audit_dir}: {exc}")

    def _set_busy(self, busy: bool, status_text: str, cancellable: bool = False) -> None:
        self._busy = busy
        self.progress_text_var.set(status_text)
        state = "disabled" if busy else "normal"
        for btn in (
            self.btn_sign_in_browser,
            self.btn_sign_in_code,
            self.btn_demo,
            self.btn_sign_out,
            self.btn_refresh,
            self.btn_execute,
        ):
            btn.configure(state=state)
        self.btn_cancel.configure(state="normal" if (busy and cancellable) else "disabled")

    def _save_current_settings(self) -> None:
        try:
            min_days = max(0, int(self.filter_min_days_var.get()))
        except (tk.TclError, ValueError):
            min_days = 0
        self.settings = AppSettings(
            tenant_id=self.tenant_var.get().strip() or "organizations",
            client_id=self.client_id_var.get().strip(),
            cloud_profile=self.cloud_var.get(),
            use_default_mde_scope=self.use_default_scope_var.get(),
            min_days_inactive=min_days,
            include_no_sensor_data=self.filter_nosensor_var.get(),
            include_impaired=self.filter_impaired_var.get(),
            only_onboarded=self.filter_only_onboarded_var.get(),
            hide_already_tagged=self.filter_hide_tagged_var.get(),
            tag_value=self.tag_value_var.get().strip() or "Offboarded",
            offboard_comment=self.offboard_comment_var.get().strip()
            or "Offboarded inactive device via MDE Device Offboarder",
            enable_offboard=self.enable_offboard_var.get(),
            enable_tag=self.enable_tag_var.get(),
            enable_intune_delete=self.enable_intune_var.get(),
            enable_entra_delete=self.enable_entra_var.get(),
            dry_run=self.dry_run_var.get(),
        )
        save_settings(self.settings)

    def _on_close(self) -> None:
        self._save_current_settings()
        if self._cancel_event:
            self._cancel_event.set()
        self.destroy()
