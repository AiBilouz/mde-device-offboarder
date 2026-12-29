"""Delegated MSAL authentication manager for MDE and Microsoft Graph APIs."""

from __future__ import annotations

from dataclasses import dataclass
from pathlib import Path
from typing import Any, Callable

import msal
import msal_extensions

from .config import CloudProfile, get_app_data_dir


class AuthError(Exception):
    """Raised when delegated authentication or token acquisition fails."""


@dataclass
class AuthSession:
    """Represents the currently signed-in user session."""

    upn: str
    display_name: str
    tenant_id: str
    auth_method: str
    is_demo: bool = False


def build_mde_scopes(profile: CloudProfile, use_default_scope: bool = False) -> list[str]:
    """Build delegated OAuth scopes strictly for the MDE resource audience."""
    base = profile.mde_scope_base.rstrip("/")
    if use_default_scope:
        return [f"{base}/.default"]
    return [f"{base}/Machine.ReadWrite", f"{base}/Machine.Offboard"]


def build_graph_scopes(
    profile: CloudProfile,
    need_intune: bool,
    need_entra: bool,
) -> list[str]:
    """Build delegated OAuth scopes strictly for the Microsoft Graph audience."""
    base = profile.graph_scope_base.rstrip("/")
    scopes: list[str] = []
    if need_intune:
        scopes.append(f"{base}/DeviceManagementManagedDevices.ReadWrite.All")
    if need_entra:
        scopes.append(f"{base}/Directory.AccessAsUser.All")
    if not scopes:
        scopes.append(f"{base}/User.Read")
    return scopes


def _build_token_cache(cache_path: Path) -> msal.TokenCache:
    """Create a DPAPI-encrypted token cache on Windows with JSON fallback."""
    cache_path.parent.mkdir(parents=True, exist_ok=True)
    try:
        persistence = msal_extensions.build_encrypted_persistence(str(cache_path))
        return msal_extensions.PersistedTokenCache(persistence)
    except Exception:
        return msal.SerializableTokenCache()


class AuthManager:
    """Manages interactive browser and device-code delegated auth with separate resource tokens."""

    def __init__(
        self,
        client_id: str,
        tenant_id: str,
        profile: CloudProfile,
        use_default_mde_scope: bool = False,
        cache_path: Path | None = None,
        pca_factory: Callable[..., Any] | None = None,
    ) -> None:
        self.client_id = client_id.strip()
        self.tenant_id = (tenant_id or "organizations").strip() or "organizations"
        self.profile = profile
        self.use_default_mde_scope = use_default_mde_scope
        self.cache_path = cache_path or (get_app_data_dir() / "msal_token_cache.bin")
        self._pca_factory = pca_factory or msal.PublicClientApplication
        self._cache = _build_token_cache(self.cache_path)
        self._pca = self._create_pca()
        self._account: dict[str, Any] | None = None
        self._session: AuthSession | None = None

    @property
    def authority(self) -> str:
        """Return the Microsoft Entra authority URL for the configured cloud and tenant."""
        return f"{self.profile.authority_host.rstrip('/')}/{self.tenant_id}"

    @property
    def session(self) -> AuthSession | None:
        """Return the active AuthSession, if signed in."""
        return self._session

    def _create_pca(self) -> Any:
        if not self.client_id:
            return None
        return self._pca_factory(
            client_id=self.client_id,
            authority=self.authority,
            token_cache=self._cache,
        )

    def _require_pca(self) -> Any:
        if not self.client_id:
            raise AuthError(
                "App Client ID is required. Register a public client app in Entra ID "
                "(see 'Entra Setup Guide') or use Demo Mode."
            )
        if self._pca is None:
            self._pca = self._create_pca()
        return self._pca

    def _mde_scopes(self) -> list[str]:
        return build_mde_scopes(self.profile, self.use_default_mde_scope)

    def _extract_session(
        self,
        result: dict[str, Any],
        auth_method: str,
        fallback_account: dict[str, Any] | None = None,
    ) -> AuthSession:
        claims = result.get("id_token_claims") or {}
        upn = (
            claims.get("preferred_username")
            or claims.get("upn")
            or (fallback_account or {}).get("username")
            or "signed-in-user"
        )
        display_name = claims.get("name") or upn
        tenant = claims.get("tid") or self.tenant_id

        pca = self._require_pca()
        accounts = pca.get_accounts(username=upn) or pca.get_accounts()
        self._account = accounts[0] if accounts else fallback_account
        self._session = AuthSession(
            upn=str(upn),
            display_name=str(display_name),
            tenant_id=str(tenant),
            auth_method=auth_method,
        )
        return self._session

    @staticmethod
    def _format_msal_error(result: dict[str, Any] | None, context: str) -> str:
        if not result:
            return f"{context}: Empty response from authentication provider."
        err = result.get("error") or "auth_error"
        desc = result.get("error_description") or "No details returned."
        return f"{context} ({err}): {desc}"

    def try_restore_session(self) -> AuthSession | None:
        """Attempt silent token acquisition from the DPAPI-protected cache."""
        if not self.client_id:
            return None
        pca = self._require_pca()
        accounts = pca.get_accounts()
        if not accounts:
            return None
        account = accounts[0]
        result = pca.acquire_token_silent(self._mde_scopes(), account=account)
        if result and "access_token" in result:
            return self._extract_session(result, auth_method="Cached Session", fallback_account=account)
        return None

    def sign_in_interactive(
        self,
        need_intune: bool = False,
        need_entra: bool = False,
        timeout: int = 180,
    ) -> AuthSession:
        """Sign in interactively using the system browser (PKCE).

        Graph scopes are passed in `extra_scopes_to_consent` so MDE and Graph
        resource scopes are never combined into the primary `scopes` parameter.
        """
        pca = self._require_pca()
        mde_scopes = self._mde_scopes()
        extra_scopes = (
            build_graph_scopes(self.profile, need_intune, need_entra)
            if (need_intune or need_entra)
            else None
        )
        result = pca.acquire_token_interactive(
            scopes=mde_scopes,
            prompt="select_account",
            extra_scopes_to_consent=extra_scopes,
            timeout=timeout,
        )
        if not result or "access_token" not in result:
            raise AuthError(self._format_msal_error(result, "Interactive browser sign-in failed"))
        return self._extract_session(result, auth_method="Interactive Browser")

    def initiate_device_code_flow(self) -> dict[str, Any]:
        """Start an OAuth 2.0 Device Authorization Grant flow for MDE scopes."""
        pca = self._require_pca()
        flow = pca.initiate_device_flow(scopes=self._mde_scopes())
        if not isinstance(flow, dict) or "user_code" not in flow:
            raise AuthError(self._format_msal_error(flow if isinstance(flow, dict) else None, "Failed to initiate device code flow"))
        return flow

    def complete_device_code_flow(self, flow: dict[str, Any]) -> AuthSession:
        """Poll and finish an initiated Device Code flow."""
        pca = self._require_pca()
        result = pca.acquire_token_by_device_flow(flow)
        if not result or "access_token" not in result:
            raise AuthError(self._format_msal_error(result, "Device code sign-in failed"))
        return self._extract_session(result, auth_method="Device Code")

    @staticmethod
    def cancel_device_flow(flow: dict[str, Any] | None) -> None:
        """Cancel a running MSAL device flow polling loop."""
        if isinstance(flow, dict):
            flow["expires_at"] = 0

    def get_mde_token(self) -> str:
        """Acquire a valid delegated access token for Microsoft Defender for Endpoint."""
        pca = self._require_pca()
        scopes = self._mde_scopes()
        account = self._account
        if account is None:
            accounts = pca.get_accounts()
            account = accounts[0] if accounts else None
        result = pca.acquire_token_silent(scopes, account=account)
        if result and "access_token" in result:
            return str(result["access_token"])
        raise AuthError(
            self._format_msal_error(
                result,
                "MDE access token unavailable or expired. Please sign in again",
            )
        )

    def get_graph_token(
        self,
        need_intune: bool,
        need_entra: bool,
        allow_interactive: bool = True,
    ) -> str:
        """Acquire a delegated Microsoft Graph token using refresh-token exchange first."""
        pca = self._require_pca()
        graph_scopes = build_graph_scopes(self.profile, need_intune, need_entra)
        account = self._account
        if account is None:
            accounts = pca.get_accounts()
            account = accounts[0] if accounts else None

        result = pca.acquire_token_silent(graph_scopes, account=account)
        if result and "access_token" in result:
            return str(result["access_token"])

        if allow_interactive:
            login_hint = self._session.upn if self._session else None
            interactive_res = pca.acquire_token_interactive(
                scopes=graph_scopes,
                login_hint=login_hint,
                timeout=180,
            )
            if interactive_res and "access_token" in interactive_res:
                return str(interactive_res["access_token"])
            raise AuthError(
                self._format_msal_error(
                    interactive_res,
                    f"Microsoft Graph consent required for scopes {', '.join(graph_scopes)}",
                )
            )

        raise AuthError(
            self._format_msal_error(
                result,
                f"Microsoft Graph token unavailable for scopes {', '.join(graph_scopes)}",
            )
        )

    def sign_out(self) -> None:
        """Remove cached accounts and clear the persisted token cache file."""
        if self._pca is not None:
            for account in list(self._pca.get_accounts()):
                try:
                    self._pca.remove_account(account)
                except Exception:
                    pass
        self._account = None
        self._session = None
        if self.cache_path.exists():
            try:
                self.cache_path.unlink()
            except OSError:
                pass
