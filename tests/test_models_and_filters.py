"""Tests for timestamp parsing, MachineRecord construction, and MachineFilterCriteria."""

from __future__ import annotations

import sys
import unittest
from datetime import datetime, timedelta, timezone
from pathlib import Path

SRC_DIR = Path(__file__).resolve().parents[1] / "src"
if str(SRC_DIR) not in sys.path:
    sys.path.insert(0, str(SRC_DIR))

from mde_offboarder.models import (  # noqa: E402
    MachineFilterCriteria,
    MachineRecord,
    filter_machines,
    parse_utc_timestamp,
)


class TestModelsAndFilters(unittest.TestCase):
    def test_parse_dotnet_7digit_timestamp(self) -> None:
        dt = parse_utc_timestamp("2026-10-01T08:15:30.1234567Z")
        self.assertIsNotNone(dt)
        assert dt is not None
        self.assertEqual(dt.tzinfo, timezone.utc)
        self.assertEqual((dt.year, dt.month, dt.day, dt.hour), (2026, 10, 1, 8))

    def test_parse_invalid_or_empty_timestamp(self) -> None:
        self.assertIsNone(parse_utc_timestamp(None))
        self.assertIsNone(parse_utc_timestamp(""))
        self.assertIsNone(parse_utc_timestamp("not-a-timestamp"))

    def test_from_api_dict_computes_days_inactive(self) -> None:
        now = datetime(2026, 11, 13, 12, 0, 0, tzinfo=timezone.utc)
        last_seen = (now - timedelta(days=45, hours=3)).strftime("%Y-%m-%dT%H:%M:%SZ")
        rec = MachineRecord.from_api_dict(
            {
                "id": "m1",
                "computerDnsName": "WS-01.contoso.local",
                "healthStatus": "Inactive",
                "onboardingStatus": "Onboarded",
                "lastSeen": last_seen,
                "machineTags": ["Finance", "  Legacy  "],
                "aadDeviceId": "11111111-1111-4111-8111-111111111111",
            },
            now_utc=now,
        )
        self.assertEqual(rec.days_inactive, 45)
        self.assertTrue(rec.is_onboarded)
        self.assertTrue(rec.has_tag("finance"))
        self.assertEqual(rec.machine_tags, ["Finance", "Legacy"])

    def test_filter_machines_combinations(self) -> None:
        now = datetime(2026, 11, 13, 12, 0, 0, tzinfo=timezone.utc)
        machines = [
            MachineRecord(
                id="m-active",
                computer_dns_name="ACTIVE-01",
                health_status="Active",
                onboarding_status="Onboarded",
                os_platform="Windows11",
                days_inactive=0,
            ),
            MachineRecord(
                id="m-inact-10",
                computer_dns_name="INACT-10",
                health_status="Inactive",
                onboarding_status="Onboarded",
                os_platform="Windows11",
                days_inactive=10,
            ),
            MachineRecord(
                id="m-inact-60",
                computer_dns_name="INACT-60",
                health_status="Inactive",
                onboarding_status="Onboarded",
                os_platform="Windows10",
                days_inactive=60,
            ),
            MachineRecord(
                id="m-tagged",
                computer_dns_name="TAGGED-90",
                health_status="Inactive",
                onboarding_status="Onboarded",
                os_platform="Windows10",
                days_inactive=90,
                machine_tags=["Offboarded"],
            ),
            MachineRecord(
                id="m-nosensor",
                computer_dns_name="LINUX-40",
                health_status="NoSensorData",
                onboarding_status="Onboarded",
                os_platform="Ubuntu",
                days_inactive=40,
            ),
            MachineRecord(
                id="m-unmanaged",
                computer_dns_name="UNMANAGED-50",
                health_status="Inactive",
                onboarding_status="CanBeOnboarded",
                os_platform="Windows10",
                days_inactive=50,
                last_seen=now - timedelta(days=50),
            ),
        ]

        # Default: Inactive only, Onboarded only, hide Offboarded tag
        res = filter_machines(machines, MachineFilterCriteria())
        self.assertEqual([m.id for m in res], ["m-inact-60", "m-inact-10"])

        # Min days >= 30 and include NoSensorData
        res2 = filter_machines(
            machines,
            MachineFilterCriteria(
                include_inactive=True,
                include_no_sensor_data=True,
                min_days_inactive=30,
            ),
        )
        self.assertEqual([m.id for m in res2], ["m-inact-60", "m-nosensor"])

        # Search query + show tagged + include non-onboarded
        res3 = filter_machines(
            machines,
            MachineFilterCriteria(
                only_onboarded=False,
                hide_tagged_with=None,
                search_query="unmanaged",
            ),
        )
        self.assertEqual([m.id for m in res3], ["m-unmanaged"])


if __name__ == "__main__":
    unittest.main()
