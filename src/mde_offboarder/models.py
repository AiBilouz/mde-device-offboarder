"""Domain models, timestamp helpers, and filtering logic for MDE machines."""

from __future__ import annotations

from dataclasses import dataclass, field
from datetime import datetime, timezone
from typing import Any

from dateutil.parser import isoparse


def parse_utc_timestamp(raw: str | None) -> datetime | None:
    """Parse an ISO-8601 timestamp string (including .NET 7-digit fractions) as UTC."""
    if not raw or not isinstance(raw, str):
        return None
    text = raw.strip()
    if not text:
        return None
    try:
        parsed = isoparse(text)
    except (ValueError, TypeError, OverflowError):
        return None
    if parsed.tzinfo is None:
        return parsed.replace(tzinfo=timezone.utc)
    return parsed.astimezone(timezone.utc)


@dataclass
class MachineRecord:
    """Represents a Microsoft Defender for Endpoint machine inventory record."""

    id: str
    computer_dns_name: str = ""
    os_platform: str = ""
    os_version: str = ""
    health_status: str = ""
    onboarding_status: str = ""
    last_seen: datetime | None = None
    first_seen: datetime | None = None
    aad_device_id: str | None = None
    machine_tags: list[str] = field(default_factory=list)
    rbac_group_name: str = ""
    exposure_level: str = ""
    risk_score: str = ""
    last_ip_address: str = ""
    days_inactive: int | None = None
    last_offboard_status: str = ""
    last_offboard_action_id: str = ""

    @classmethod
    def from_api_dict(
        cls,
        data: dict[str, Any],
        now_utc: datetime | None = None,
    ) -> MachineRecord:
        """Build a MachineRecord from a raw MDE `/api/machines` JSON object."""
        ref_now = now_utc or datetime.now(timezone.utc)
        last_seen = parse_utc_timestamp(data.get("lastSeen"))
        first_seen = parse_utc_timestamp(data.get("firstSeen"))
        days_inactive: int | None = None
        if last_seen is not None:
            delta_days = (ref_now - last_seen).total_seconds() / 86400.0
            days_inactive = max(0, int(delta_days))

        raw_tags = data.get("machineTags") or []
        tags = [str(tag).strip() for tag in raw_tags if str(tag).strip()]

        raw_aad = data.get("aadDeviceId")
        aad_device_id = str(raw_aad).strip() if raw_aad else None

        return cls(
            id=str(data.get("id") or "").strip(),
            computer_dns_name=str(data.get("computerDnsName") or "").strip(),
            os_platform=str(data.get("osPlatform") or "").strip(),
            os_version=str(data.get("osVersion") or "").strip(),
            health_status=str(data.get("healthStatus") or "").strip(),
            onboarding_status=str(data.get("onboardingStatus") or "").strip(),
            last_seen=last_seen,
            first_seen=first_seen,
            aad_device_id=aad_device_id,
            machine_tags=tags,
            rbac_group_name=str(data.get("rbacGroupName") or "").strip(),
            exposure_level=str(data.get("exposureLevel") or "").strip(),
            risk_score=str(data.get("riskScore") or "").strip(),
            last_ip_address=str(data.get("lastIpAddress") or "").strip(),
            days_inactive=days_inactive,
        )

    @property
    def is_onboarded(self) -> bool:
        """Return True if the machine's onboardingStatus is 'Onboarded'."""
        return self.onboarding_status.strip().lower() == "onboarded"

    def has_tag(self, tag: str) -> bool:
        """Return True if the machine already has the given tag (case-insensitive)."""
        target = tag.strip().lower()
        if not target:
            return False
        return any(existing.strip().lower() == target for existing in self.machine_tags)

    @property
    def display_name(self) -> str:
        """Return hostname if available, otherwise fall back to machine ID."""
        return self.computer_dns_name or self.id

    @property
    def last_seen_str(self) -> str:
        """Return a human-readable UTC timestamp for lastSeen."""
        if self.last_seen is None:
            return "Never / Unknown"
        return self.last_seen.astimezone(timezone.utc).strftime("%Y-%m-%d %H:%M UTC")


@dataclass
class MachineFilterCriteria:
    """Filter configuration applied to the loaded MDE machine inventory."""

    include_inactive: bool = True
    include_no_sensor_data: bool = False
    include_impaired: bool = False
    only_onboarded: bool = True
    min_days_inactive: int = 0
    os_platform: str = "All"
    hide_tagged_with: str | None = "Offboarded"
    search_query: str = ""


def filter_machines(
    machines: list[MachineRecord],
    criteria: MachineFilterCriteria,
) -> list[MachineRecord]:
    """Filter and sort machines according to the supplied criteria."""
    allowed_health: set[str] = set()
    if criteria.include_inactive:
        allowed_health.add("inactive")
    if criteria.include_no_sensor_data:
        allowed_health.add("nosensordata")
        allowed_health.add("nosensordataimpairedcommunication")
    if criteria.include_impaired:
        allowed_health.add("impairedcommunication")
        allowed_health.add("nosensordataimpairedcommunication")

    os_filter = criteria.os_platform.strip().lower()
    hide_tag = (criteria.hide_tagged_with or "").strip()
    query = criteria.search_query.strip().lower()

    matched: list[MachineRecord] = []
    for machine in machines:
        if allowed_health and machine.health_status.strip().lower() not in allowed_health:
            continue
        if not allowed_health:
            continue
        if criteria.only_onboarded and not machine.is_onboarded:
            continue
        if criteria.min_days_inactive > 0:
            if machine.days_inactive is None or machine.days_inactive < criteria.min_days_inactive:
                continue
        if os_filter and os_filter != "all":
            if machine.os_platform.strip().lower() != os_filter:
                continue
        if hide_tag and machine.has_tag(hide_tag):
            continue
        if query:
            haystack = " ".join(
                [
                    machine.computer_dns_name,
                    machine.id,
                    machine.aad_device_id or "",
                    machine.last_ip_address,
                    machine.rbac_group_name,
                    machine.os_platform,
                    ",".join(machine.machine_tags),
                ]
            ).lower()
            if query not in haystack:
                continue
        matched.append(machine)

    matched.sort(
        key=lambda m: (
            -(m.days_inactive if m.days_inactive is not None else -1),
            m.display_name.lower(),
        )
    )
    return matched


@dataclass
class RemediationOptions:
    """User-selected remediation steps for an offboarding batch."""

    dry_run: bool = True
    enable_offboard: bool = True
    offboard_comment: str = "Offboarded inactive device via MDE Device Offboarder"
    enable_tag: bool = True
    tag_value: str = "Offboarded"
    enable_intune_delete: bool = False
    enable_entra_delete: bool = False


@dataclass
class DeviceRemediationResult:
    """Audit outcome for a single device processed in a remediation batch."""

    timestamp_utc: str
    actor_upn: str
    dry_run: bool
    machine_id: str
    computer_dns_name: str
    aad_device_id: str
    days_inactive: int | None
    offboard_status: str
    offboard_action_id: str
    tag_status: str
    intune_status: str
    entra_status: str
    overall_status: str
    error_message: str
