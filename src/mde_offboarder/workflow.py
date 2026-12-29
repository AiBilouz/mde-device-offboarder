"""Batch remediation workflow orchestrator with Dry-Run, cancellation, and audit trails."""

from __future__ import annotations

import threading
import time
from datetime import datetime, timezone
from pathlib import Path
from typing import Any, Callable

from .audit import write_audit_batch
from .graph_client import normalize_guid
from .models import DeviceRemediationResult, MachineRecord, RemediationOptions


class OffboardWorkflowRunner:
    """Executes MDE offboarding, portal tagging, and optional Intune/Entra cleanup."""

    def __init__(
        self,
        sleep_fn: Callable[[float], None] = time.sleep,
        logs_dir: Path | None = None,
    ) -> None:
        self.sleep_fn = sleep_fn
        self.logs_dir = logs_dir

    def run_batch(
        self,
        machines: list[MachineRecord],
        options: RemediationOptions,
        actor_upn: str,
        mde_client: Any,
        graph_client: Any = None,
        cancel_event: threading.Event | None = None,
        on_progress: Callable[[int, int, DeviceRemediationResult], None] | None = None,
        on_log: Callable[[str, str], None] | None = None,
        pace_seconds: float | None = None,
    ) -> tuple[list[DeviceRemediationResult], tuple[Path, Path] | None]:
        """Process a batch of machines and write CSV/JSON audit logs.

        Returns `(results, (csv_path, json_path) | None)`.
        """
        total = len(machines)
        results: list[DeviceRemediationResult] = []
        if pace_seconds is None:
            if options.dry_run:
                effective_pace = 0.0
            elif total > 10:
                effective_pace = 0.6
            else:
                effective_pace = 0.1
        else:
            effective_pace = max(0.0, pace_seconds)

        def _log(level: str, msg: str) -> None:
            if on_log:
                on_log(level, msg)

        mode_label = "DRY-RUN" if options.dry_run else "LIVE"
        _log("INFO", f"Starting {mode_label} remediation batch for {total} device(s)...")

        for idx, machine in enumerate(machines, start=1):
            if cancel_event and cancel_event.is_set():
                _log("WARN", f"Batch cancelled by user after {idx - 1}/{total} device(s).")
                break

            result = self._process_single(
                machine=machine,
                options=options,
                actor_upn=actor_upn,
                mde_client=mde_client,
                graph_client=graph_client,
                log_fn=_log,
            )
            results.append(result)
            if on_progress:
                on_progress(idx, total, result)

            if effective_pace > 0 and idx < total:
                if cancel_event and cancel_event.is_set():
                    break
                self.sleep_fn(effective_pace)

        audit_paths: tuple[Path, Path] | None = None
        if results:
            audit_paths = write_audit_batch(results, logs_dir=self.logs_dir)
            _log("INFO", f"Audit trail saved: {audit_paths[0].name} & {audit_paths[1].name}")

        return results, audit_paths

    def _process_single(
        self,
        machine: MachineRecord,
        options: RemediationOptions,
        actor_upn: str,
        mde_client: Any,
        graph_client: Any,
        log_fn: Callable[[str, str], None],
    ) -> DeviceRemediationResult:
        now_iso = datetime.now(timezone.utc).strftime("%Y-%m-%dT%H:%M:%SZ")
        errors: list[str] = []
        step_failed = 0
        step_succeeded = 0

        offboard_status = "Not Requested"
        offboard_action_id = ""
        tag_status = "Not Requested"
        intune_status = "Not Requested"
        entra_status = "Not Requested"

        # 1. MDE Offboard API
        if options.enable_offboard:
            existing_status = machine.last_offboard_status.strip()
            if not machine.is_onboarded:
                offboard_status = f"Skipped ({machine.onboarding_status or 'Not Onboarded'})"
            elif existing_status.lower() in {"pending", "inprogress", "succeeded"}:
                offboard_status = f"Skipped (Already {existing_status})"
                offboard_action_id = machine.last_offboard_action_id
            elif options.dry_run:
                offboard_status = "Dry-Run: Would Offboard"
                step_succeeded += 1
            else:
                try:
                    status, action_id = mde_client.offboard_machine(
                        machine.id,
                        options.offboard_comment,
                    )
                    offboard_status = status
                    offboard_action_id = action_id
                    if status != "AlreadyPending":
                        machine.last_offboard_status = status
                        machine.last_offboard_action_id = action_id
                    step_succeeded += 1
                    log_fn("INFO", f"[{machine.display_name}] Offboard -> {status}")
                except Exception as exc:
                    offboard_status = "Failed"
                    errors.append(f"Offboard: {exc}")
                    step_failed += 1
                    log_fn("ERROR", f"[{machine.display_name}] Offboard failed: {exc}")

        # 2. MDE Portal Tagging API
        if options.enable_tag:
            tag_val = options.tag_value.strip()
            if not tag_val:
                tag_status = "Skipped (Empty Tag)"
            elif machine.has_tag(tag_val):
                tag_status = "Already Tagged"
            elif options.dry_run:
                tag_status = f"Dry-Run: Would Tag '{tag_val}'"
                step_succeeded += 1
            else:
                try:
                    tag_status = mde_client.add_machine_tag(machine.id, tag_val)
                    if not machine.has_tag(tag_val):
                        machine.machine_tags.append(tag_val)
                    step_succeeded += 1
                    log_fn("INFO", f"[{machine.display_name}] {tag_status}")
                except Exception as exc:
                    tag_status = "Failed"
                    errors.append(f"Tag: {exc}")
                    step_failed += 1
                    log_fn("ERROR", f"[{machine.display_name}] Tag failed: {exc}")

        valid_aad_guid = normalize_guid(machine.aad_device_id)

        # 3. Intune Managed Device Cleanup (Graph API)
        if options.enable_intune_delete:
            if not valid_aad_guid:
                intune_status = "Skipped (No Entra Device ID)"
            elif options.dry_run:
                intune_status = "Dry-Run: Would Lookup & Delete in Intune"
                step_succeeded += 1
            elif graph_client is None:
                intune_status = "Failed"
                errors.append("Intune: Graph client not initialized")
                step_failed += 1
            else:
                try:
                    intune_status = graph_client.delete_intune_devices_by_aad_id(valid_aad_guid)
                    step_succeeded += 1
                    log_fn("INFO", f"[{machine.display_name}] Intune -> {intune_status}")
                except Exception as exc:
                    intune_status = "Failed"
                    errors.append(f"Intune: {exc}")
                    step_failed += 1
                    log_fn("ERROR", f"[{machine.display_name}] Intune cleanup failed: {exc}")

        # 4. Entra ID Device Object Cleanup (Graph API)
        if options.enable_entra_delete:
            if not valid_aad_guid:
                entra_status = "Skipped (No Entra Device ID)"
            elif options.dry_run:
                entra_status = "Dry-Run: Would Lookup & Delete in Entra ID"
                step_succeeded += 1
            elif graph_client is None:
                entra_status = "Failed"
                errors.append("Entra: Graph client not initialized")
                step_failed += 1
            else:
                try:
                    entra_status = graph_client.delete_entra_devices_by_aad_id(valid_aad_guid)
                    step_succeeded += 1
                    log_fn("INFO", f"[{machine.display_name}] Entra -> {entra_status}")
                except Exception as exc:
                    entra_status = "Failed"
                    errors.append(f"Entra: {exc}")
                    step_failed += 1
                    log_fn("ERROR", f"[{machine.display_name}] Entra cleanup failed: {exc}")

        if options.dry_run:
            overall_status = "Dry-Run OK" if step_failed == 0 else "Partial / Warning"
        elif step_failed == 0:
            overall_status = "Succeeded"
        elif step_succeeded > 0:
            overall_status = "Partial / Warning"
        else:
            overall_status = "Failed"

        return DeviceRemediationResult(
            timestamp_utc=now_iso,
            actor_upn=actor_upn,
            dry_run=options.dry_run,
            machine_id=machine.id,
            computer_dns_name=machine.computer_dns_name,
            aad_device_id=machine.aad_device_id or "",
            days_inactive=machine.days_inactive,
            offboard_status=offboard_status,
            offboard_action_id=offboard_action_id,
            tag_status=tag_status,
            intune_status=intune_status,
            entra_status=entra_status,
            overall_status=overall_status,
            error_message=" | ".join(errors),
        )
