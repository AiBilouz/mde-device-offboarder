"""Microsoft Graph API client for optional Intune and Entra ID device cleanup."""

from __future__ import annotations

import time
import uuid
from typing import Callable

import requests

from .mde_client import MdeApiError, extract_api_error_message, request_with_retry


def normalize_guid(raw: str | None) -> str | None:
    """Validate and return a canonical lowercase hyphenated GUID, or None if invalid."""
    if not raw or not isinstance(raw, str):
        return None
    text = raw.strip()
    if not text:
        return None
    try:
        return str(uuid.UUID(text))
    except (ValueError, AttributeError, TypeError):
        return None


class GraphClient:
    """Client for cleaning up Intune managedDevices and Entra ID device objects."""

    def __init__(
        self,
        graph_base: str,
        token_getter: Callable[[], str],
        session: requests.Session | None = None,
        sleep_fn: Callable[[float], None] = time.sleep,
    ) -> None:
        self.graph_base = graph_base.rstrip("/")
        self.token_getter = token_getter
        self.session = session or requests.Session()
        self.sleep_fn = sleep_fn

    def delete_intune_devices_by_aad_id(self, aad_device_id: str | None) -> str:
        """Lookup and delete Intune managedDevice record(s) matching `azureADDeviceId`."""
        guid = normalize_guid(aad_device_id)
        if not guid:
            return "Skipped (No Entra Device ID)"

        lookup_url = (
            f"{self.graph_base}/deviceManagement/managedDevices"
            f"?$filter=azureADDeviceId eq '{guid}'&$select=id,deviceName,azureADDeviceId"
        )
        resp = request_with_retry(
            self.session,
            "GET",
            lookup_url,
            self.token_getter,
            sleep_fn=self.sleep_fn,
        )
        if resp.status_code >= 400:
            raise MdeApiError(resp.status_code, extract_api_error_message(resp))

        items = (resp.json() or {}).get("value") or []
        if not items:
            return "Not Found in Intune"

        deleted = 0
        for item in items:
            intune_id = str(item.get("id") or "").strip()
            if not intune_id:
                continue
            del_url = f"{self.graph_base}/deviceManagement/managedDevices/{intune_id}"
            del_resp = request_with_retry(
                self.session,
                "DELETE",
                del_url,
                self.token_getter,
                sleep_fn=self.sleep_fn,
            )
            if del_resp.status_code in {200, 202, 204, 404}:
                deleted += 1
            else:
                raise MdeApiError(del_resp.status_code, extract_api_error_message(del_resp))

        return f"Deleted from Intune ({deleted})"

    def delete_entra_devices_by_aad_id(self, aad_device_id: str | None) -> str:
        """Lookup Entra ID directory object ID from `deviceId` and delete the device."""
        guid = normalize_guid(aad_device_id)
        if not guid:
            return "Skipped (No Entra Device ID)"

        lookup_url = (
            f"{self.graph_base}/devices"
            f"?$filter=deviceId eq '{guid}'&$select=id,displayName,deviceId"
        )
        resp = request_with_retry(
            self.session,
            "GET",
            lookup_url,
            self.token_getter,
            sleep_fn=self.sleep_fn,
        )
        if resp.status_code >= 400:
            raise MdeApiError(resp.status_code, extract_api_error_message(resp))

        items = (resp.json() or {}).get("value") or []
        if not items:
            return "Not Found in Entra ID"

        deleted = 0
        for item in items:
            object_id = str(item.get("id") or "").strip()
            if not object_id:
                continue
            del_url = f"{self.graph_base}/devices/{object_id}"
            del_resp = request_with_retry(
                self.session,
                "DELETE",
                del_url,
                self.token_getter,
                sleep_fn=self.sleep_fn,
            )
            if del_resp.status_code in {200, 202, 204, 404}:
                deleted += 1
            else:
                raise MdeApiError(del_resp.status_code, extract_api_error_message(del_resp))

        return f"Deleted from Entra ID ({deleted})"


class DemoGraphClient:
    """In-memory simulated Graph client for offline Demo Mode testing."""

    def __init__(self) -> None:
        self.deleted_intune: set[str] = set()
        self.deleted_entra: set[str] = set()

    def delete_intune_devices_by_aad_id(self, aad_device_id: str | None) -> str:
        guid = normalize_guid(aad_device_id)
        if not guid:
            return "Skipped (No Entra Device ID)"
        if guid in self.deleted_intune:
            return "Not Found in Intune"
        self.deleted_intune.add(guid)
        return "Deleted from Intune (1)"

    def delete_entra_devices_by_aad_id(self, aad_device_id: str | None) -> str:
        guid = normalize_guid(aad_device_id)
        if not guid:
            return "Skipped (No Entra Device ID)"
        if guid in self.deleted_entra:
            return "Not Found in Entra ID"
        self.deleted_entra.add(guid)
        return "Deleted from Entra ID (1)"
