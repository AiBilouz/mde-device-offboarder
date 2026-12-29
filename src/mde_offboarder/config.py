"""Cloud profiles and persisted user settings for MDE Device Offboarder."""

from __future__ import annotations

import json
import os
from dataclasses import asdict, dataclass
from pathlib import Path


@dataclass(frozen=True)
class CloudProfile:
    """Endpoints and OAuth resource bases for a Microsoft cloud environment."""

    name: str
    authority_host: str
    mde_api_base: str
    mde_scope_base: str
    graph_api_base: str
    graph_scope_base: str


CLOUD_PROFILES: dict[str, CloudProfile] = {
    "Commercial (Global)": CloudProfile(
        name="Commercial (Global)",
        authority_host="https://login.microsoftonline.com",
        mde_api_base="https://api.security.microsoft.com",
        mde_scope_base="https://api.securitycenter.microsoft.com",
        graph_api_base="https://graph.microsoft.com/v1.0",
        graph_scope_base="https://graph.microsoft.com",
    ),
    "Commercial (US)": CloudProfile(
        name="Commercial (US)",
        authority_host="https://login.microsoftonline.com",
        mde_api_base="https://api-us.security.microsoft.com",
        mde_scope_base="https://api.securitycenter.microsoft.com",
        graph_api_base="https://graph.microsoft.com/v1.0",
        graph_scope_base="https://graph.microsoft.com",
    ),
    "Commercial (EU)": CloudProfile(
        name="Commercial (EU)",
        authority_host="https://login.microsoftonline.com",
        mde_api_base="https://api-eu.security.microsoft.com",
        mde_scope_base="https://api.securitycenter.microsoft.com",
        graph_api_base="https://graph.microsoft.com/v1.0",
        graph_scope_base="https://graph.microsoft.com",
    ),
    "Commercial (UK)": CloudProfile(
        name="Commercial (UK)",
        authority_host="https://login.microsoftonline.com",
        mde_api_base="https://api-uk.security.microsoft.com",
        mde_scope_base="https://api.securitycenter.microsoft.com",
        graph_api_base="https://graph.microsoft.com/v1.0",
        graph_scope_base="https://graph.microsoft.com",
    ),
    "US Gov GCC": CloudProfile(
        name="US Gov GCC",
        authority_host="https://login.microsoftonline.com",
        mde_api_base="https://api-gcc.securitycenter.microsoft.us",
        mde_scope_base="https://api-gcc.securitycenter.microsoft.us",
        graph_api_base="https://graph.microsoft.com/v1.0",
        graph_scope_base="https://graph.microsoft.com",
    ),
    "US Gov GCC High": CloudProfile(
        name="US Gov GCC High",
        authority_host="https://login.microsoftonline.us",
        mde_api_base="https://api-gov.securitycenter.microsoft.us",
        mde_scope_base="https://api-gov.securitycenter.microsoft.us",
        graph_api_base="https://graph.microsoft.us/v1.0",
        graph_scope_base="https://graph.microsoft.us",
    ),
}


@dataclass
class AppSettings:
    """User preferences and non-secret connection configuration."""

    tenant_id: str = "organizations"
    client_id: str = ""
    cloud_profile: str = "Commercial (Global)"
    use_default_mde_scope: bool = False
    min_days_inactive: int = 0
    include_no_sensor_data: bool = False
    include_impaired: bool = False
    only_onboarded: bool = True
    hide_already_tagged: bool = True
    tag_value: str = "Offboarded"
    offboard_comment: str = "Offboarded inactive device via MDE Device Offboarder"
    enable_offboard: bool = True
    enable_tag: bool = True
    enable_intune_delete: bool = False
    enable_entra_delete: bool = False
    dry_run: bool = True


def get_app_data_dir() -> Path:
    """Return the per-user local application data directory, creating it if needed."""
    local_app_data = os.environ.get("LOCALAPPDATA")
    base = Path(local_app_data) if local_app_data else Path.home() / "AppData" / "Local"
    app_dir = base / "MDEOffboarder"
    app_dir.mkdir(parents=True, exist_ok=True)
    return app_dir


def get_default_settings_path() -> Path:
    """Return the default JSON settings path."""
    return get_app_data_dir() / "settings.json"


def load_settings(path: Path | None = None) -> AppSettings:
    """Load persisted settings from disk, returning defaults if missing or invalid."""
    target = path or get_default_settings_path()
    if not target.exists():
        return AppSettings()
    try:
        raw = json.loads(target.read_text(encoding="utf-8"))
        if not isinstance(raw, dict):
            return AppSettings()
        defaults = asdict(AppSettings())
        merged = {k: raw.get(k, v) for k, v in defaults.items()}
        if merged.get("cloud_profile") not in CLOUD_PROFILES:
            merged["cloud_profile"] = "Commercial (Global)"
        merged["min_days_inactive"] = max(0, int(merged.get("min_days_inactive") or 0))
        return AppSettings(**merged)
    except (OSError, ValueError, TypeError):
        return AppSettings()


def save_settings(settings: AppSettings, path: Path | None = None) -> None:
    """Persist settings to disk as UTF-8 JSON."""
    target = path or get_default_settings_path()
    target.parent.mkdir(parents=True, exist_ok=True)
    target.write_text(json.dumps(asdict(settings), indent=2), encoding="utf-8")
