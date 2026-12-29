"""Microsoft Defender for Endpoint (MDE) REST API client and Demo simulator."""

from __future__ import annotations

import time
from datetime import datetime, timedelta, timezone
from typing import Any, Callable

import requests

from .models import MachineRecord, parse_utc_timestamp


class MdeApiError(Exception):
    """Raised when an MDE or Microsoft Graph API call fails."""

    def __init__(self, status_code: int, message: str) -> None:
        self.status_code = status_code
        self.message = message
        super().__init__(f"HTTP {status_code}: {message}")


def extract_api_error_message(response: requests.Response) -> str:
    """Extract a concise error message from an MDE or Graph error JSON payload."""
    try:
        payload = response.json()
        if isinstance(payload, dict):
            err = payload.get("error")
            if isinstance(err, dict):
                code = err.get("code") or ""
                msg = err.get("message") or ""
                if code and msg:
                    return f"{code}: {msg}"
                if msg:
                    return str(msg)
            if "message" in payload:
                return str(payload["message"])
    except ValueError:
        pass
    text = (response.text or "").strip()
    return text[:400] if text else f"HTTP {response.status_code}"


def request_with_retry(
    session: requests.Session,
    method: str,
    url: str,
    token_getter: Callable[[], str],
    *,
    json_body: dict[str, Any] | None = None,
    timeout: int = 30,
    max_retries: int = 4,
    sleep_fn: Callable[[float], None] = time.sleep,
) -> requests.Response:
    """Execute an HTTP request with Bearer token and HTTP 429 / 5xx retry handling."""
    last_response: requests.Response | None = None
    for attempt in range(max_retries + 1):
        token = token_getter()
        headers = {
            "Authorization": f"Bearer {token}",
            "Accept": "application/json",
            "Content-Type": "application/json",
        }
        response = session.request(
            method=method,
            url=url,
            headers=headers,
            json=json_body,
            timeout=timeout,
        )
        last_response = response

        if response.status_code == 429 and attempt < max_retries:
            retry_after_raw = response.headers.get("Retry-After", "5")
            try:
                delay = min(30.0, max(1.0, float(retry_after_raw)))
            except ValueError:
                delay = 5.0
            sleep_fn(delay)
            continue

        if response.status_code in {502, 503, 504} and attempt < max_retries:
            sleep_fn(float(2**attempt))
            continue

        return response

    assert last_response is not None
    return last_response


class MdeClient:
    """Client for Microsoft Defender for Endpoint `/api/machines` and `/api/machineactions`."""

    def __init__(
        self,
        api_base: str,
        token_getter: Callable[[], str],
        session: requests.Session | None = None,
        sleep_fn: Callable[[float], None] = time.sleep,
    ) -> None:
        self.api_base = api_base.rstrip("/")
        self.token_getter = token_getter
        self.session = session or requests.Session()
        self.sleep_fn = sleep_fn

    def list_machines(
        self,
        progress_cb: Callable[[int], None] | None = None,
        now_utc: datetime | None = None,
    ) -> list[MachineRecord]:
        """Retrieve all machines across OData pages."""
        url: str | None = f"{self.api_base}/api/machines?$top=5000"
        machines: list[MachineRecord] = []
        ref_now = now_utc or datetime.now(timezone.utc)

        while url:
            response = request_with_retry(
                self.session,
                "GET",
                url,
                self.token_getter,
                sleep_fn=self.sleep_fn,
            )
            if response.status_code >= 400:
                raise MdeApiError(response.status_code, extract_api_error_message(response))
            payload = response.json()
            for item in payload.get("value") or []:
                machines.append(MachineRecord.from_api_dict(item, now_utc=ref_now))
            if progress_cb:
                progress_cb(len(machines))
            url = payload.get("@odata.nextLink")

        return machines

    def list_offboard_actions(self, max_pages: int = 3) -> dict[str, tuple[str, str]]:
        """Fetch recent Offboard machine actions keyed by machineId -> (status, action_id)."""
        url: str | None = f"{self.api_base}/api/machineactions?$filter=type eq 'Offboard'&$top=5000"
        raw_actions: list[dict[str, Any]] = []
        pages = 0

        while url and pages < max_pages:
            response = request_with_retry(
                self.session,
                "GET",
                url,
                self.token_getter,
                sleep_fn=self.sleep_fn,
            )
            if response.status_code == 403:
                return {}
            if response.status_code >= 400:
                raise MdeApiError(response.status_code, extract_api_error_message(response))
            payload = response.json()
            raw_actions.extend(payload.get("value") or [])
            url = payload.get("@odata.nextLink")
            pages += 1

        def _sort_key(action: dict[str, Any]) -> datetime:
            dt = parse_utc_timestamp(action.get("creationDateTimeUtc"))
            return dt or datetime.min.replace(tzinfo=timezone.utc)

        raw_actions.sort(key=_sort_key, reverse=True)
        latest: dict[str, tuple[str, str]] = {}
        for action in raw_actions:
            machine_id = str(action.get("machineId") or "").strip()
            if not machine_id or machine_id in latest:
                continue
            latest[machine_id] = (
                str(action.get("status") or ""),
                str(action.get("id") or ""),
            )
        return latest

    def enrich_machines_with_actions(self, machines: list[MachineRecord]) -> list[MachineRecord]:
        """Attach the most recent Offboard action status and ID to each MachineRecord."""
        actions_by_machine = self.list_offboard_actions()
        for machine in machines:
            if machine.id in actions_by_machine:
                status, action_id = actions_by_machine[machine.id]
                machine.last_offboard_status = status
                machine.last_offboard_action_id = action_id
        return machines

    def offboard_machine(self, machine_id: str, comment: str) -> tuple[str, str]:
        """Trigger `POST /api/machines/{id}/offboard` with required PascalCase `Comment`."""
        clean_comment = (comment or "").strip() or "Offboarded inactive device"
        url = f"{self.api_base}/api/machines/{machine_id}/offboard"
        response = request_with_retry(
            self.session,
            "POST",
            url,
            self.token_getter,
            json_body={"Comment": clean_comment},
            sleep_fn=self.sleep_fn,
        )
        if response.status_code in {200, 201}:
            data = response.json() if response.content else {}
            return (
                str(data.get("status") or "Pending"),
                str(data.get("id") or ""),
            )
        err_msg = extract_api_error_message(response)
        if response.status_code == 400 and any(
            kw in err_msg.lower() for kw in ("pending", "active action", "already")
        ):
            return ("AlreadyPending", "")
        raise MdeApiError(response.status_code, err_msg)

    def add_machine_tag(self, machine_id: str, tag_value: str) -> str:
        """Apply a custom tag to an MDE machine using PascalCase `Value` and `Action`."""
        clean_tag = (tag_value or "").strip()
        if not clean_tag:
            raise ValueError("Tag value cannot be empty.")
        url = f"{self.api_base}/api/machines/{machine_id}/tags"
        response = request_with_retry(
            self.session,
            "POST",
            url,
            self.token_getter,
            json_body={"Value": clean_tag, "Action": "Add"},
            sleep_fn=self.sleep_fn,
        )
        if response.status_code in {200, 201, 204}:
            return f"Tagged '{clean_tag}'"
        raise MdeApiError(response.status_code, extract_api_error_message(response))


class DemoMdeClient:
    """In-memory simulated MDE client with 12 realistic enterprise devices."""

    def __init__(self) -> None:
        now = datetime.now(timezone.utc)
        self._action_seq = 100
        self._records: list[MachineRecord] = [
            MachineRecord(
                id="mde-0001-active-corp-lt01",
                computer_dns_name="CORP-LT-101.contoso.local",
                os_platform="Windows11",
                os_version="23H2",
                health_status="Active",
                onboarding_status="Onboarded",
                last_seen=now - timedelta(hours=1),
                first_seen=now - timedelta(days=240),
                aad_device_id="11111111-1111-4111-8111-111111111101",
                machine_tags=["Executive"],
                rbac_group_name="Corporate Workstations",
                exposure_level="Low",
                risk_score="None",
                last_ip_address="10.20.1.15",
                days_inactive=0,
            ),
            MachineRecord(
                id="mde-0002-active-srv-dc01",
                computer_dns_name="DC01.contoso.local",
                os_platform="WindowsServer2022",
                os_version="21H2",
                health_status="Active",
                onboarding_status="Onboarded",
                last_seen=now - timedelta(minutes=15),
                first_seen=now - timedelta(days=500),
                aad_device_id="11111111-1111-4111-8111-111111111102",
                machine_tags=["Tier0", "DomainController"],
                rbac_group_name="Core Infrastructure",
                exposure_level="Low",
                risk_score="None",
                last_ip_address="10.10.0.10",
                days_inactive=0,
            ),
            MachineRecord(
                id="mde-0003-inact-fin-lt12",
                computer_dns_name="FIN-LT-044.contoso.local",
                os_platform="Windows11",
                os_version="22H2",
                health_status="Inactive",
                onboarding_status="Onboarded",
                last_seen=now - timedelta(days=12),
                first_seen=now - timedelta(days=320),
                aad_device_id="22222222-2222-4222-8222-222222222203",
                machine_tags=["Finance"],
                rbac_group_name="Corporate Workstations",
                exposure_level="Medium",
                risk_score="Low",
                last_ip_address="10.20.4.88",
                days_inactive=12,
            ),
            MachineRecord(
                id="mde-0004-inact-sales-34",
                computer_dns_name="SALES-NB-209.contoso.local",
                os_platform="Windows10",
                os_version="22H2",
                health_status="Inactive",
                onboarding_status="Onboarded",
                last_seen=now - timedelta(days=34),
                first_seen=now - timedelta(days=610),
                aad_device_id="22222222-2222-4222-8222-222222222204",
                machine_tags=["FieldSales"],
                rbac_group_name="Field Devices",
                exposure_level="High",
                risk_score="Medium",
                last_ip_address="172.16.8.42",
                days_inactive=34,
            ),
            MachineRecord(
                id="mde-0005-inact-eng-48",
                computer_dns_name="ENG-WS-017.contoso.local",
                os_platform="Windows11",
                os_version="23H2",
                health_status="Inactive",
                onboarding_status="Onboarded",
                last_seen=now - timedelta(days=48),
                first_seen=now - timedelta(days=400),
                aad_device_id="22222222-2222-4222-8222-222222222205",
                machine_tags=["Engineering"],
                rbac_group_name="Engineering",
                exposure_level="Medium",
                risk_score="Low",
                last_ip_address="10.30.2.19",
                days_inactive=48,
            ),
            MachineRecord(
                id="mde-0006-inact-wkgrp-72",
                computer_dns_name="DMZ-LEGACY-APP02",
                os_platform="WindowsServer2022",
                os_version="21H2",
                health_status="Inactive",
                onboarding_status="Onboarded",
                last_seen=now - timedelta(days=72),
                first_seen=now - timedelta(days=700),
                aad_device_id=None,  # Workgroup server with no Entra Device ID
                machine_tags=["DMZ", "Workgroup"],
                rbac_group_name="DMZ Servers",
                exposure_level="High",
                risk_score="Medium",
                last_ip_address="192.168.50.22",
                days_inactive=72,
            ),
            MachineRecord(
                id="mde-0007-inact-pend-105",
                computer_dns_name="HR-LT-088.contoso.local",
                os_platform="Windows10",
                os_version="21H2",
                health_status="Inactive",
                onboarding_status="Onboarded",
                last_seen=now - timedelta(days=105),
                first_seen=now - timedelta(days=800),
                aad_device_id="22222222-2222-4222-8222-222222222207",
                machine_tags=["HR"],
                rbac_group_name="Corporate Workstations",
                exposure_level="High",
                risk_score="Low",
                last_ip_address="10.20.9.11",
                days_inactive=105,
                last_offboard_status="Pending",
                last_offboard_action_id="act-demo-0007",
            ),
            MachineRecord(
                id="mde-0008-inact-tagged-152",
                computer_dns_name="OLD-KIOSK-03.contoso.local",
                os_platform="Windows10",
                os_version="20H2",
                health_status="Inactive",
                onboarding_status="Onboarded",
                last_seen=now - timedelta(days=152),
                first_seen=now - timedelta(days=920),
                aad_device_id="22222222-2222-4222-8222-222222222208",
                machine_tags=["Offboarded", "Retired"],
                rbac_group_name="Retail Kiosks",
                exposure_level="High",
                risk_score="None",
                last_ip_address="10.40.3.77",
                days_inactive=152,
                last_offboard_status="Succeeded",
                last_offboard_action_id="act-demo-0008",
            ),
            MachineRecord(
                id="mde-0009-nosensor-25",
                computer_dns_name="MKT-UBUNTU-05.contoso.local",
                os_platform="Ubuntu",
                os_version="22.04",
                health_status="NoSensorData",
                onboarding_status="Onboarded",
                last_seen=now - timedelta(days=25),
                first_seen=now - timedelta(days=290),
                aad_device_id="22222222-2222-4222-8222-222222222209",
                machine_tags=["Linux"],
                rbac_group_name="Marketing",
                exposure_level="Medium",
                risk_score="Low",
                last_ip_address="10.25.6.31",
                days_inactive=25,
            ),
            MachineRecord(
                id="mde-0010-impaired-19",
                computer_dns_name="LAB-TEST-14.contoso.local",
                os_platform="Windows11",
                os_version="23H2",
                health_status="ImpairedCommunication",
                onboarding_status="Onboarded",
                last_seen=now - timedelta(days=19),
                first_seen=now - timedelta(days=180),
                aad_device_id="22222222-2222-4222-8222-222222222210",
                machine_tags=["TestLab"],
                rbac_group_name="Lab",
                exposure_level="Low",
                risk_score="None",
                last_ip_address="10.99.1.14",
                days_inactive=19,
            ),
            MachineRecord(
                id="mde-0011-unmanaged-40",
                computer_dns_name="PRINTER-GW-01.contoso.local",
                os_platform="Windows10",
                os_version="1909",
                health_status="Inactive",
                onboarding_status="CanBeOnboarded",
                last_seen=now - timedelta(days=40),
                first_seen=now - timedelta(days=120),
                aad_device_id=None,
                machine_tags=["Discovered"],
                rbac_group_name="UnassignedGroup",
                exposure_level="Medium",
                risk_score="None",
                last_ip_address="10.20.0.210",
                days_inactive=40,
            ),
            MachineRecord(
                id="mde-0012-inact-mac-64",
                computer_dns_name="DESIGN-MBP-11.contoso.local",
                os_platform="macOS",
                os_version="14.5",
                health_status="Inactive",
                onboarding_status="Onboarded",
                last_seen=now - timedelta(days=64),
                first_seen=now - timedelta(days=450),
                aad_device_id="22222222-2222-4222-8222-222222222212",
                machine_tags=["Creative"],
                rbac_group_name="Design Studio",
                exposure_level="Low",
                risk_score="None",
                last_ip_address="10.22.7.54",
                days_inactive=64,
            ),
        ]

    def list_machines(
        self,
        progress_cb: Callable[[int], None] | None = None,
        now_utc: datetime | None = None,
    ) -> list[MachineRecord]:
        if progress_cb:
            progress_cb(len(self._records))
        return list(self._records)

    def enrich_machines_with_actions(self, machines: list[MachineRecord]) -> list[MachineRecord]:
        return machines

    def offboard_machine(self, machine_id: str, comment: str) -> tuple[str, str]:
        self._action_seq += 1
        action_id = f"act-demo-{self._action_seq}"
        for record in self._records:
            if record.id == machine_id:
                if record.last_offboard_status in {"Pending", "InProgress"}:
                    return ("AlreadyPending", record.last_offboard_action_id)
                record.last_offboard_status = "Pending"
                record.last_offboard_action_id = action_id
                return ("Pending", action_id)
        raise MdeApiError(404, f"Machine {machine_id} not found")

    def add_machine_tag(self, machine_id: str, tag_value: str) -> str:
        clean_tag = (tag_value or "").strip()
        if not clean_tag:
            raise ValueError("Tag value cannot be empty.")
        for record in self._records:
            if record.id == machine_id:
                if not record.has_tag(clean_tag):
                    record.machine_tags.append(clean_tag)
                return f"Tagged '{clean_tag}'"
        raise MdeApiError(404, f"Machine {machine_id} not found")
