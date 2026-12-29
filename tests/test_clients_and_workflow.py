"""Tests for MdeClient, GraphClient, retry handling, and OffboardWorkflowRunner."""

from __future__ import annotations

import csv
import json
import sys
import tempfile
import unittest
from pathlib import Path
from typing import Any

SRC_DIR = Path(__file__).resolve().parents[1] / "src"
if str(SRC_DIR) not in sys.path:
    sys.path.insert(0, str(SRC_DIR))

from mde_offboarder.graph_client import GraphClient  # noqa: E402
from mde_offboarder.mde_client import MdeClient  # noqa: E402
from mde_offboarder.models import MachineRecord, RemediationOptions  # noqa: E402
from mde_offboarder.workflow import OffboardWorkflowRunner  # noqa: E402


class FakeResponse:
    def __init__(
        self,
        status_code: int,
        json_data: Any = None,
        headers: dict[str, str] | None = None,
        text: str = "",
    ) -> None:
        self.status_code = status_code
        self._json = json_data
        self.headers = headers or {}
        self.text = text or (json.dumps(json_data) if json_data is not None else "")
        self.content = self.text.encode("utf-8") if self.text else b""

    def json(self) -> Any:
        if self._json is None:
            raise ValueError("No JSON body")
        return self._json


class FakeSession:
    def __init__(self, handler) -> None:
        self.handler = handler
        self.calls: list[dict[str, Any]] = []

    def request(self, method: str, url: str, headers=None, json=None, timeout=30):
        self.calls.append(
            {"method": method, "url": url, "headers": headers, "json": json, "timeout": timeout}
        )
        return self.handler(method, url, json)


class TestClientsAndWorkflow(unittest.TestCase):
    def test_mde_list_machines_pagination_and_429_retry(self) -> None:
        sleeps: list[float] = []
        state = {"page1_attempts": 0}

        def handler(method: str, url: str, body: Any) -> FakeResponse:
            if "machines?$top=5000" in url:
                state["page1_attempts"] += 1
                if state["page1_attempts"] == 1:
                    return FakeResponse(429, {"error": {"message": "Too many requests"}}, {"Retry-After": "2"})
                return FakeResponse(
                    200,
                    {
                        "value": [{"id": "m1", "computerDnsName": "PC-1", "healthStatus": "Inactive", "onboardingStatus": "Onboarded"}],
                        "@odata.nextLink": "https://api.security.microsoft.com/api/machines?$skiptoken=p2",
                    },
                )
            if "$skiptoken=p2" in url:
                return FakeResponse(
                    200,
                    {
                        "value": [{"id": "m2", "computerDnsName": "PC-2", "healthStatus": "Inactive", "onboardingStatus": "Onboarded"}]
                    },
                )
            raise AssertionError(f"Unexpected URL: {url}")

        session = FakeSession(handler)
        client = MdeClient(
            "https://api.security.microsoft.com",
            lambda: "mde-tok",
            session=session,
            sleep_fn=sleeps.append,
        )
        machines = client.list_machines()
        self.assertEqual([m.id for m in machines], ["m1", "m2"])
        self.assertEqual(sleeps, [2.0])

    def test_mde_offboard_and_tag_payloads_and_already_pending(self) -> None:
        def handler(method: str, url: str, body: Any) -> FakeResponse:
            if url.endswith("/m1/offboard"):
                self.assertEqual(body, {"Comment": "Retire stale laptop"})
                return FakeResponse(201, {"id": "act-123", "status": "Pending"})
            if url.endswith("/m2/offboard"):
                return FakeResponse(400, {"error": {"code": "InvalidInput", "message": "Pending action already exists for machine"}})
            if url.endswith("/m1/tags"):
                self.assertEqual(body, {"Value": "Offboarded", "Action": "Add"})
                return FakeResponse(200, {"id": "m1"})
            raise AssertionError(f"Unexpected call: {method} {url}")

        session = FakeSession(handler)
        client = MdeClient("https://api.security.microsoft.com", lambda: "tok", session=session)

        status1, aid1 = client.offboard_machine("m1", "Retire stale laptop")
        self.assertEqual((status1, aid1), ("Pending", "act-123"))

        status2, aid2 = client.offboard_machine("m2", "Retire stale laptop")
        self.assertEqual((status2, aid2), ("AlreadyPending", ""))

        tag_res = client.add_machine_tag("m1", "Offboarded")
        self.assertEqual(tag_res, "Tagged 'Offboarded'")

    def test_graph_client_lookup_and_delete_and_invalid_guid_guardrail(self) -> None:
        aad_guid = "22222222-2222-4222-8222-222222222203"

        def handler(method: str, url: str, body: Any) -> FakeResponse:
            if method == "GET" and f"azureADDeviceId eq '{aad_guid}'" in url:
                return FakeResponse(200, {"value": [{"id": "intune-obj-99", "azureADDeviceId": aad_guid}]})
            if method == "DELETE" and url.endswith("/deviceManagement/managedDevices/intune-obj-99"):
                return FakeResponse(204)
            if method == "GET" and f"deviceId eq '{aad_guid}'" in url:
                return FakeResponse(200, {"value": [{"id": "entra-dir-obj-88", "deviceId": aad_guid}]})
            if method == "DELETE" and url.endswith("/devices/entra-dir-obj-88"):
                return FakeResponse(204)
            raise AssertionError(f"Unexpected Graph call: {method} {url}")

        session = FakeSession(handler)
        gclient = GraphClient("https://graph.microsoft.com/v1.0", lambda: "graph-tok", session=session)

        self.assertEqual(gclient.delete_intune_devices_by_aad_id(aad_guid), "Deleted from Intune (1)")
        self.assertEqual(gclient.delete_entra_devices_by_aad_id(aad_guid), "Deleted from Entra ID (1)")

        calls_before = len(session.calls)
        self.assertEqual(gclient.delete_intune_devices_by_aad_id(None), "Skipped (No Entra Device ID)")
        self.assertEqual(gclient.delete_entra_devices_by_aad_id("not-a-guid"), "Skipped (No Entra Device ID)")
        self.assertEqual(len(session.calls), calls_before)

    def test_workflow_dry_run_and_live_audit_trail(self) -> None:
        m_onboarded = MachineRecord(
            id="m1",
            computer_dns_name="PC-OFFBOARD.contoso.local",
            health_status="Inactive",
            onboarding_status="Onboarded",
            aad_device_id="22222222-2222-4222-8222-222222222201",
            days_inactive=45,
        )
        m_unmanaged = MachineRecord(
            id="m2",
            computer_dns_name="UNMANAGED-01",
            health_status="Inactive",
            onboarding_status="CanBeOnboarded",
            aad_device_id=None,
            days_inactive=60,
        )

        mutating_calls: list[str] = []

        class StubMde:
            def offboard_machine(self, mid: str, comment: str):
                mutating_calls.append(f"offboard:{mid}")
                return ("Pending", "act-999")

            def add_machine_tag(self, mid: str, tag: str):
                mutating_calls.append(f"tag:{mid}:{tag}")
                return f"Tagged '{tag}'"

        class StubGraph:
            def delete_intune_devices_by_aad_id(self, guid: str):
                mutating_calls.append(f"intune:{guid}")
                return "Deleted from Intune (1)"

            def delete_entra_devices_by_aad_id(self, guid: str):
                mutating_calls.append(f"entra:{guid}")
                return "Deleted from Entra ID (1)"

        with tempfile.TemporaryDirectory() as tmp:
            runner = OffboardWorkflowRunner(sleep_fn=lambda _s: None, logs_dir=Path(tmp))

            # Dry-run: zero mutating calls
            dry_opts = RemediationOptions(
                dry_run=True,
                enable_offboard=True,
                enable_tag=True,
                enable_intune_delete=True,
                enable_entra_delete=True,
            )
            dry_res, dry_paths = runner.run_batch(
                [m_onboarded, m_unmanaged],
                dry_opts,
                "analyst@contoso.com",
                StubMde(),
                StubGraph(),
            )
            self.assertEqual(mutating_calls, [])
            self.assertEqual(dry_res[0].overall_status, "Dry-Run OK")
            self.assertTrue(dry_res[1].offboard_status.startswith("Skipped"))
            self.assertEqual(dry_res[1].intune_status, "Skipped (No Entra Device ID)")
            assert dry_paths is not None
            self.assertTrue(dry_paths[0].exists())
            self.assertTrue(dry_paths[1].exists())

            # Live run
            live_opts = RemediationOptions(
                dry_run=False,
                enable_offboard=True,
                enable_tag=True,
                enable_intune_delete=True,
                enable_entra_delete=True,
            )
            live_res, live_paths = runner.run_batch(
                [m_onboarded, m_unmanaged],
                live_opts,
                "analyst@contoso.com",
                StubMde(),
                StubGraph(),
            )
            self.assertEqual(
                mutating_calls,
                [
                    "offboard:m1",
                    "tag:m1:Offboarded",
                    "intune:22222222-2222-4222-8222-222222222201",
                    "entra:22222222-2222-4222-8222-222222222201",
                    "tag:m2:Offboarded",
                ],
            )
            self.assertEqual(live_res[0].offboard_status, "Pending")
            self.assertEqual(live_res[0].overall_status, "Succeeded")
            self.assertTrue(m_onboarded.has_tag("Offboarded"))

            assert live_paths is not None
            with live_paths[0].open("r", encoding="utf-8") as fh:
                rows = list(csv.DictReader(fh))
                self.assertEqual(len(rows), 2)
                self.assertEqual(rows[0]["actor_upn"], "analyst@contoso.com")
            parsed_json = json.loads(live_paths[1].read_text(encoding="utf-8"))
            self.assertEqual(len(parsed_json), 2)


if __name__ == "__main__":
    unittest.main()
