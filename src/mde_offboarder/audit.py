"""CSV and JSON audit logging helpers for machine inventory and offboarding batches."""

from __future__ import annotations

import csv
import json
from dataclasses import asdict
from datetime import datetime, timezone
from pathlib import Path

from .models import DeviceRemediationResult, MachineRecord


def get_default_logs_dir() -> Path:
    """Return the workspace `logs` directory and ensure it exists."""
    logs_dir = Path(__file__).resolve().parents[2] / "logs"
    logs_dir.mkdir(parents=True, exist_ok=True)
    return logs_dir


def export_results_csv(results: list[DeviceRemediationResult], output_path: Path) -> None:
    """Export remediation batch results to a UTF-8 CSV file."""
    output_path.parent.mkdir(parents=True, exist_ok=True)
    fieldnames = [
        "timestamp_utc",
        "actor_upn",
        "dry_run",
        "machine_id",
        "computer_dns_name",
        "aad_device_id",
        "days_inactive",
        "offboard_status",
        "offboard_action_id",
        "tag_status",
        "intune_status",
        "entra_status",
        "overall_status",
        "error_message",
    ]
    with output_path.open("w", newline="", encoding="utf-8") as handle:
        writer = csv.DictWriter(handle, fieldnames=fieldnames)
        writer.writeheader()
        for item in results:
            writer.writerow(asdict(item))


def write_audit_batch(
    results: list[DeviceRemediationResult],
    logs_dir: Path | None = None,
) -> tuple[Path, Path]:
    """Write timestamped CSV and JSON audit logs for a completed remediation batch."""
    target_dir = logs_dir or get_default_logs_dir()
    target_dir.mkdir(parents=True, exist_ok=True)
    stamp = datetime.now(timezone.utc).strftime("%Y%m%d_%H%M%S_%f")[:-3]
    csv_path = target_dir / f"audit_{stamp}.csv"
    json_path = target_dir / f"audit_{stamp}.json"

    export_results_csv(results, csv_path)
    json_path.write_text(
        json.dumps([asdict(r) for r in results], indent=2),
        encoding="utf-8",
    )
    return csv_path, json_path


def export_machines_csv(machines: list[MachineRecord], output_path: Path) -> None:
    """Export filtered or full MDE machine inventory to a UTF-8 CSV file."""
    output_path.parent.mkdir(parents=True, exist_ok=True)
    fieldnames = [
        "id",
        "computer_dns_name",
        "health_status",
        "days_inactive",
        "last_seen_utc",
        "onboarding_status",
        "os_platform",
        "os_version",
        "last_offboard_status",
        "last_offboard_action_id",
        "machine_tags",
        "aad_device_id",
        "rbac_group_name",
        "exposure_level",
        "risk_score",
        "last_ip_address",
    ]
    with output_path.open("w", newline="", encoding="utf-8") as handle:
        writer = csv.DictWriter(handle, fieldnames=fieldnames)
        writer.writeheader()
        for m in machines:
            writer.writerow(
                {
                    "id": m.id,
                    "computer_dns_name": m.computer_dns_name,
                    "health_status": m.health_status,
                    "days_inactive": m.days_inactive if m.days_inactive is not None else "",
                    "last_seen_utc": m.last_seen_str,
                    "onboarding_status": m.onboarding_status,
                    "os_platform": m.os_platform,
                    "os_version": m.os_version,
                    "last_offboard_status": m.last_offboard_status,
                    "last_offboard_action_id": m.last_offboard_action_id,
                    "machine_tags": ";".join(m.machine_tags),
                    "aad_device_id": m.aad_device_id or "",
                    "rbac_group_name": m.rbac_group_name,
                    "exposure_level": m.exposure_level,
                    "risk_score": m.risk_score,
                    "last_ip_address": m.last_ip_address,
                }
            )
