"""Modal dialogs for Device Code Sign-In, Entra ID Setup Guide, and Live Confirmation."""

from __future__ import annotations

import tkinter as tk
from tkinter import ttk
import webbrowser
from typing import Callable

from .theme import COLORS


class DeviceCodeDialog(tk.Toplevel):
    """Displays OAuth 2.0 device code instructions and handles user cancellation."""

    def __init__(
        self,
        parent: tk.Misc,
        verification_uri: str,
        user_code: str,
        on_cancel: Callable[[], None],
    ) -> None:
        super().__init__(parent)
        self.title("Sign In with Device Code")
        self.resizable(False, False)
        self.transient(parent)
        self.grab_set()
        self.configure(bg=COLORS["surface"])
        self._on_cancel = on_cancel
        self._verification_uri = verification_uri
        self._user_code = user_code

        frame = ttk.Frame(self, style="Card.TFrame", padding=18)
        frame.pack(fill="both", expand=True)

        ttk.Label(
            frame,
            text="Complete Sign-In in Your Browser",
            style="CardTitle.TLabel",
        ).pack(anchor="w")

        ttk.Label(
            frame,
            text=(
                "1. Click 'Copy Code & Open Browser' below (or open the URL manually).\n"
                "2. Paste the code, sign in with your M365 Security / Entra account, and approve consent."
            ),
            style="Card.TLabel",
            justify="left",
        ).pack(anchor="w", pady=(8, 10))

        ttk.Label(frame, text="Verification URL:", style="CardMuted.TLabel").pack(anchor="w")
        url_entry = ttk.Entry(frame, width=48)
        url_entry.insert(0, verification_uri)
        url_entry.configure(state="readonly")
        url_entry.pack(fill="x", pady=(2, 8))

        ttk.Label(frame, text="One-Time Device Code:", style="CardMuted.TLabel").pack(anchor="w")
        code_lbl = tk.Label(
            frame,
            text=user_code,
            font=("Consolas", 18, "bold"),
            fg=COLORS["primary"],
            bg="#eff6ff",
            padx=14,
            pady=8,
            relief="solid",
            bd=1,
        )
        code_lbl.pack(fill="x", pady=(2, 10))

        self.status_var = tk.StringVar(value="Waiting for Microsoft Entra sign-in confirmation...")
        ttk.Label(frame, textvariable=self.status_var, style="CardMuted.TLabel").pack(
            anchor="w", pady=(0, 12)
        )

        btn_row = ttk.Frame(frame, style="Card.TFrame")
        btn_row.pack(fill="x")
        ttk.Button(
            btn_row,
            text="Copy Code & Open Browser",
            style="Primary.TButton",
            command=self._copy_and_open,
        ).pack(side="left")
        ttk.Button(
            btn_row,
            text="Cancel",
            command=self._cancel,
        ).pack(side="right")

        self.protocol("WM_DELETE_WINDOW", self._cancel)
        self.update_idletasks()
        self._center(parent)

    def _center(self, parent: tk.Misc) -> None:
        px = parent.winfo_rootx() + max(0, (parent.winfo_width() - self.winfo_width()) // 2)
        py = parent.winfo_rooty() + max(0, (parent.winfo_height() - self.winfo_height()) // 2)
        self.geometry(f"+{px}+{py}")

    def _copy_and_open(self) -> None:
        self.clipboard_clear()
        self.clipboard_append(self._user_code)
        self.status_var.set(f"Code '{self._user_code}' copied to clipboard. Opening browser...")
        webbrowser.open(self._verification_uri)

    def _cancel(self) -> None:
        self._on_cancel()
        if self.winfo_exists():
            self.destroy()


class SetupGuideDialog(tk.Toplevel):
    """In-app instructions for Entra ID App Registration and Portal Tag Filtering."""

    AZ_CLI_SCRIPT = """# Register Public Client App in Entra ID for M365 Defender Offboarder
az ad app create --display-name "MDE-Inactive-Device-Offboarder" \\
  --sign-in-audience AzureADMyOrg \\
  --is-fallback-public-client true \\
  --public-client-redirect-uris "http://localhost"

# Then in Entra Admin Center -> App registrations -> API permissions:
# 1. Add APIs my organization uses -> search "WindowsDefenderATP" -> Delegated:
#      - Machine.ReadWrite
#      - Machine.Offboard
# 2. (Optional, for Intune/Entra cleanup) Microsoft Graph -> Delegated:
#      - DeviceManagementManagedDevices.ReadWrite.All
#      - Directory.AccessAsUser.All
# 3. Grant admin consent for your organization (recommended).
"""

    GUIDE_TEXT = """1. Register a Public Client Application in Microsoft Entra ID
   - Open https://entra.microsoft.com -> Identity -> Applications -> App registrations -> New registration.
   - Name: MDE-Inactive-Device-Offboarder (or similar).
   - Supported account types: Single tenant (or Multi-tenant if managing multiple tenants).
   - Redirect URI: Platform = "Mobile and desktop applications", URI = http://localhost
   - After creation, go to Authentication -> Advanced settings -> "Allow public client flows" = Yes.
   - Copy the Application (client) ID and Directory (tenant) ID into the top bar of this app.

2. Required Delegated API Permissions (No Client Secret Needed)
   - Go to API permissions -> Add a permission -> "APIs my organization uses".
   - Search for "WindowsDefenderATP" (Microsoft Defender for Endpoint) and select Delegated permissions:
       * Machine.ReadWrite   (Read machines, actions, and add/remove device tags)
       * Machine.Offboard    (Trigger remote device offboarding)
   - Optional (only if you enable Intune or Entra ID cleanup checkboxes):
       * Microsoft Graph -> Delegated -> DeviceManagementManagedDevices.ReadWrite.All
       * Microsoft Graph -> Delegated -> Directory.AccessAsUser.All
   - Click "Grant admin consent" so analysts are not blocked by user-consent restrictions.

3. Required User RBAC Roles in Microsoft 365 Defender / Entra
   - The signed-in user must hold Defender RBAC permissions to view devices, manage tags,
     and execute Live Response / Offboard actions (e.g., Security Administrator or custom MDE role)
     plus access to the target Defender Device Groups.
   - For Intune / Entra cleanup, the user needs Intune Administrator or Cloud Device Administrator.

4. How "Removal from Portal" Works in Microsoft 365 Defender
   - By Microsoft security design, Defender for Endpoint does NOT expose a hard-delete button or
     API for machine records; offboarded devices remain in inventory for forensic retention
     (30 to 180 days depending on tenant retention settings) before automatic purge.
   - To clear offboarded devices from daily operational views immediately:
       * This app triggers MDE Offboard AND applies a tag (default: "Offboarded").
       * In https://security.microsoft.com -> Assets -> Devices, add filter:
         Tags -> Does not contain -> Offboarded (or create a Device Group excluding that tag).
       * Optionally enable Intune and Entra ID deletion to clean up stale directory/MDM objects.
"""

    def __init__(self, parent: tk.Misc) -> None:
        super().__init__(parent)
        self.title("Entra ID App Registration & Portal Removal Guide")
        self.geometry("760x540")
        self.minsize(640, 420)
        self.transient(parent)
        self.configure(bg=COLORS["surface"])

        outer = ttk.Frame(self, style="Card.TFrame", padding=14)
        outer.pack(fill="both", expand=True)

        ttk.Label(
            outer,
            text="Setup Guide — Delegated Auth & MDE Portal Removal",
            style="CardTitle.TLabel",
        ).pack(anchor="w", pady=(0, 8))

        text_frame = ttk.Frame(outer, style="Card.TFrame")
        text_frame.pack(fill="both", expand=True)

        text = tk.Text(
            text_frame,
            wrap="word",
            font=("Consolas", 9),
            bg="#f8fafc",
            fg=COLORS["text"],
            padx=10,
            pady=10,
            relief="solid",
            bd=1,
        )
        scroll = ttk.Scrollbar(text_frame, orient="vertical", command=text.yview)
        text.configure(yscrollcommand=scroll.set)
        text.pack(side="left", fill="both", expand=True)
        scroll.pack(side="right", fill="y")

        text.insert("1.0", self.GUIDE_TEXT + "\n--- Azure CLI Helper ---\n" + self.AZ_CLI_SCRIPT)
        text.configure(state="disabled")

        self._copied_var = tk.StringVar(value="")
        btn_row = ttk.Frame(outer, style="Card.TFrame")
        btn_row.pack(fill="x", pady=(10, 0))
        ttk.Button(
            btn_row,
            text="Copy Azure CLI Registration Script",
            style="Primary.TButton",
            command=self._copy_cli,
        ).pack(side="left")
        ttk.Label(btn_row, textvariable=self._copied_var, style="CardMuted.TLabel").pack(
            side="left", padx=10
        )
        ttk.Button(btn_row, text="Close", command=self.destroy).pack(side="right")

        self.update_idletasks()
        px = parent.winfo_rootx() + max(0, (parent.winfo_width() - self.winfo_width()) // 2)
        py = parent.winfo_rooty() + max(0, (parent.winfo_height() - self.winfo_height()) // 2)
        self.geometry(f"+{px}+{py}")

    def _copy_cli(self) -> None:
        self.clipboard_clear()
        self.clipboard_append(self.AZ_CLI_SCRIPT)
        self._copied_var.set("Copied Azure CLI snippet to clipboard.")


class ConfirmExecutionDialog(tk.Toplevel):
    """Confirmation dialog requiring typing OFFBOARD before Live execution."""

    def __init__(
        self,
        parent: tk.Misc,
        device_count: int,
        sample_names: list[str],
        actions_summary: list[str],
        has_destructive_graph: bool,
    ) -> None:
        super().__init__(parent)
        self.title("Confirm Live Device Offboarding")
        self.resizable(False, False)
        self.transient(parent)
        self.grab_set()
        self.configure(bg=COLORS["surface"])
        self.confirmed = False

        frame = ttk.Frame(self, style="Card.TFrame", padding=18)
        frame.pack(fill="both", expand=True)

        ttk.Label(
            frame,
            text=f"Confirm LIVE Execution for {device_count} Device(s)",
            style="DangerCard.TLabel",
        ).pack(anchor="w")

        sample_text = ", ".join(sample_names[:5])
        if device_count > 5:
            sample_text += f", ... (+{device_count - 5} more)"

        ttk.Label(
            frame,
            text=f"Target Devices: {sample_text}",
            style="Card.TLabel",
            wraplength=460,
            justify="left",
        ).pack(anchor="w", pady=(8, 6))

        ttk.Label(
            frame,
            text="Actions to Execute:\n  - " + "\n  - ".join(actions_summary),
            style="Card.TLabel",
            justify="left",
        ).pack(anchor="w", pady=(0, 8))

        if has_destructive_graph:
            ttk.Label(
                frame,
                text=(
                    "WARNING: Intune and/or Entra ID deletion is enabled. Deleted device objects "
                    "cannot be undone and will break device trust if a device later comes online."
                ),
                style="DangerCard.TLabel",
                wraplength=460,
                justify="left",
            ).pack(anchor="w", pady=(0, 10))

        ttk.Label(
            frame,
            text="Type OFFBOARD below to confirm:",
            style="Card.TLabel",
        ).pack(anchor="w")

        self._phrase_var = tk.StringVar()
        entry = ttk.Entry(frame, textvariable=self._phrase_var, width=28)
        entry.pack(anchor="w", pady=(4, 12))
        entry.focus_set()

        btn_row = ttk.Frame(frame, style="Card.TFrame")
        btn_row.pack(fill="x")
        self._confirm_btn = ttk.Button(
            btn_row,
            text="Confirm Live Execution",
            style="Danger.TButton",
            state="disabled",
            command=self._accept,
        )
        self._confirm_btn.pack(side="left")
        ttk.Button(btn_row, text="Cancel", command=self._reject).pack(side="right")

        self._phrase_var.trace_add("write", self._on_phrase_change)
        self.bind("<Return>", lambda _e: self._on_enter())
        self.protocol("WM_DELETE_WINDOW", self._reject)

        self.update_idletasks()
        px = parent.winfo_rootx() + max(0, (parent.winfo_width() - self.winfo_width()) // 2)
        py = parent.winfo_rooty() + max(0, (parent.winfo_height() - self.winfo_height()) // 2)
        self.geometry(f"+{px}+{py}")

    def _on_phrase_change(self, *_args: object) -> None:
        valid = self._phrase_var.get().strip().upper() == "OFFBOARD"
        self._confirm_btn.configure(state="normal" if valid else "disabled")

    def _on_enter(self) -> None:
        if self._phrase_var.get().strip().upper() == "OFFBOARD":
            self._accept()

    def _accept(self) -> None:
        self.confirmed = True
        self.destroy()

    def _reject(self) -> None:
        self.confirmed = False
        self.destroy()
