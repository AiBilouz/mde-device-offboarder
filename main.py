"""Entrypoint for M365 Defender Inactive Device Offboarder."""

from __future__ import annotations

import argparse
import sys
import tempfile
from pathlib import Path

ROOT_DIR = Path(__file__).resolve().parent
SRC_DIR = ROOT_DIR / "src"
if str(SRC_DIR) not in sys.path:
    sys.path.insert(0, str(SRC_DIR))

from mde_offboarder.ui.app import MdeOffboarderApp  # noqa: E402
from mde_offboarder.ui.theme import enable_windows_dpi_awareness  # noqa: E402


def run_self_test() -> int:
    """Run an end-to-end automated verification in withdrawn Demo Mode."""
    enable_windows_dpi_awareness()
    with tempfile.TemporaryDirectory() as tmp_dir:
        app = MdeOffboarderApp(demo_mode=False, withdraw_on_start=True)
        try:
            app.last_audit_dir = Path(tmp_dir)
            app.enter_demo_mode()
            app.update()

            filtered_count = len(app.filtered_machines)
            assert filtered_count > 0, "Expected inactive demo devices after filtering"

            # Select first two visible inactive devices
            target_ids = [m.id for m in app.filtered_machines[:2]]
            for mid in target_ids:
                app.toggle_selection(mid)
            assert len(app.selected_ids) == len(target_ids)

            # 1. Run Dry-Run batch
            app.dry_run_var.set(True)
            app.start_remediation_batch(skip_confirmation=True)
            while app._busy:
                app.update()
            dry_results = list(app.last_batch_results)
            assert len(dry_results) == len(target_ids)
            assert all(r.overall_status == "Dry-Run OK" for r in dry_results)

            # 2. Run Live Demo batch (Offboard + Tag + Intune + Entra)
            app.dry_run_var.set(False)
            app.enable_intune_var.set(True)
            app.enable_entra_var.set(True)
            app.start_remediation_batch(skip_confirmation=True)
            while app._busy:
                app.update()
            live_results = list(app.last_batch_results)
            assert len(live_results) == len(target_ids)
            assert all(r.overall_status == "Succeeded" for r in live_results)

            audit_files = list(Path(tmp_dir).glob("audit_*.csv")) + list(
                Path(tmp_dir).glob("audit_*.json")
            )
            assert len(audit_files) >= 4, f"Expected CSV+JSON audit files, found {audit_files}"

            print(
                f"SELF_TEST_OK: filtered={filtered_count}, "
                f"dry_run={len(dry_results)}, live={len(live_results)}, "
                f"audit_files={len(audit_files)}"
            )
            return 0
        finally:
            if app.winfo_exists():
                app.destroy()


def main(argv: list[str] | None = None) -> int:
    parser = argparse.ArgumentParser(
        description="M365 Defender Inactive Device Offboarder (Windows Desktop GUI)"
    )
    parser.add_argument(
        "--demo",
        action="store_true",
        help="Launch immediately in offline Demo / Simulation Mode.",
    )
    parser.add_argument(
        "--self-test",
        action="store_true",
        help="Run automated GUI + Demo workflow verification and exit.",
    )
    args = parser.parse_args(argv)

    if args.self_test:
        return run_self_test()

    enable_windows_dpi_awareness()
    app = MdeOffboarderApp(demo_mode=args.demo)
    app.mainloop()
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
