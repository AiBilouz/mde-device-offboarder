"""Tests for AuthManager dual-audience scope isolation and Tkinter UI smoke execution."""

from __future__ import annotations

import sys
import tempfile
import unittest
from pathlib import Path
from typing import Any

SRC_DIR = Path(__file__).resolve().parents[1] / "src"
if str(SRC_DIR) not in sys.path:
    sys.path.insert(0, str(SRC_DIR))

from mde_offboarder.auth import AuthManager  # noqa: E402
from mde_offboarder.config import CLOUD_PROFILES  # noqa: E402
from mde_offboarder.ui.app import MdeOffboarderApp  # noqa: E402


class FakePCA:
    def __init__(self, client_id: str, authority: str, token_cache: Any) -> None:
        self.client_id = client_id
        self.authority = authority
        self.token_cache = token_cache
        self.interactive_calls: list[dict[str, Any]] = []
        self.silent_calls: list[dict[str, Any]] = []
        self._accounts = [{"username": "secops@contoso.com", "home_account_id": "acc-1"}]

    def get_accounts(self, username: str | None = None):
        return self._accounts

    def acquire_token_interactive(self, scopes, **kwargs):
        self.interactive_calls.append({"scopes": list(scopes), **kwargs})
        return {
            "access_token": "interactive-token-123",
            "id_token_claims": {
                "preferred_username": "secops@contoso.com",
                "name": "SecOps User",
                "tid": "tenant-abc",
            },
        }

    def acquire_token_silent(self, scopes, account=None):
        self.silent_calls.append({"scopes": list(scopes), "account": account})
        if any("graph.microsoft.com" in s for s in scopes):
            return {"access_token": "silent-graph-token"}
        return {"access_token": "silent-mde-token"}

    def remove_account(self, account):
        self._accounts = []


class TestAuthAndUiSmoke(unittest.TestCase):
    def test_auth_manager_never_mixes_mde_and_graph_scopes(self) -> None:
        created: list[FakePCA] = []

        def factory(client_id: str, authority: str, token_cache: Any) -> FakePCA:
            pca = FakePCA(client_id, authority, token_cache)
            created.append(pca)
            return pca

        with tempfile.TemporaryDirectory() as tmp:
            mgr = AuthManager(
                client_id="client-123",
                tenant_id="tenant-abc",
                profile=CLOUD_PROFILES["Commercial (Global)"],
                cache_path=Path(tmp) / "cache.bin",
                pca_factory=factory,
            )
            session = mgr.sign_in_interactive(need_intune=True, need_entra=True)
            self.assertEqual(session.upn, "secops@contoso.com")

            pca = created[0]
            self.assertEqual(len(pca.interactive_calls), 1)
            call = pca.interactive_calls[0]
            # Primary scopes must only contain MDE audience
            self.assertTrue(all("api.securitycenter.microsoft.com" in s for s in call["scopes"]))
            self.assertFalse(any("graph.microsoft.com" in s for s in call["scopes"]))
            # Graph scopes must be passed via extra_scopes_to_consent
            self.assertEqual(
                call["extra_scopes_to_consent"],
                [
                    "https://graph.microsoft.com/DeviceManagementManagedDevices.ReadWrite.All",
                    "https://graph.microsoft.com/Directory.AccessAsUser.All",
                ],
            )

            self.assertEqual(mgr.get_mde_token(), "silent-mde-token")
            self.assertEqual(
                mgr.get_graph_token(need_intune=True, need_entra=False, allow_interactive=False),
                "silent-graph-token",
            )

    def test_ui_smoke_demo_mode_filter_select_and_batch(self) -> None:
        with tempfile.TemporaryDirectory() as tmp:
            app = MdeOffboarderApp(demo_mode=False, withdraw_on_start=True)
            try:
                app.last_audit_dir = Path(tmp)
                app.enter_demo_mode()
                app.update()

                self.assertTrue(app.is_demo_mode)
                self.assertEqual(len(app.all_machines), 12)
                # Default filters: Inactive + Onboarded + Hide Tagged('Offboarded') -> 6 devices
                self.assertEqual(len(app.filtered_machines), 6)

                app.select_all_visible()
                self.assertEqual(len(app.selected_ids), 6)

                app.dry_run_var.set(True)
                app.start_remediation_batch(skip_confirmation=True)
                while app._busy:
                    app.update()

                self.assertEqual(len(app.last_batch_results), 6)
                self.assertTrue(
                    all(r.overall_status == "Dry-Run OK" for r in app.last_batch_results)
                )
            finally:
                if app.winfo_exists():
                    app.destroy()


if __name__ == "__main__":
    unittest.main()
