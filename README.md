# M365 Defender — Inactive Device Offboarder

A standalone native Windows x64 desktop GUI (**`MdeDeviceOffboarder.exe`**) — plus an equivalent Python source implementation — that connects to the **Microsoft 365 Defender** security portal using **delegated user sign-in** (Interactive Browser PKCE or Device Code), lists inactive devices, and triggers remote offboarding, portal exclusion tagging, and optional Microsoft Intune / Entra ID device cleanup.

![M365 Defender Inactive Device Offboarder UI (Demo Mode)](docs/screenshot-demo.png)

## Download & Quick Start (Windows x64)

Download the prebuilt **`MdeDeviceOffboarder.exe`** from the [Latest Release](https://github.com/AiBilouz/mde-device-offboarder/releases/latest) (no runtime install required on Windows 10/11 with .NET Framework 4.8).

Double-click **`MdeDeviceOffboarder.exe`** (or **`run_app.bat`**), or launch from PowerShell:

```powershell
.\MdeDeviceOffboarder.exe
```

To explore the UI offline with 12 simulated devices without signing in to a tenant:

```powershell
.\MdeDeviceOffboarder.exe --demo
```

## Build from Source

Compile **`MdeDeviceOffboarder.exe`** directly on Windows using the built-in .NET Framework 4.8 C# compiler (`csc.exe`, `/target:winexe /platform:x64`) from `native_win/*.cs`:

```powershell
powershell -ExecutionPolicy Bypass -File .\build_exe.ps1
```

Run the built-in self-test (validates filtering, remediation workflow, audit export, and high-DPI UI layout checks):

```powershell
.\MdeDeviceOffboarder.exe --self-test
```

### Running the Python Version (Optional)

```powershell
pip install -r requirements.txt
python main.py
```

Run the Python unit test suite:

```powershell
python -m unittest discover -s tests -v
```

## Entra ID App Registration (Delegated User Sign-In)

1. Open [Microsoft Entra admin center](https://entra.microsoft.com) → **Identity** → **Applications** → **App registrations** → **New registration**.
2. Under **Redirect URI**, choose **Mobile and desktop applications** and add `http://localhost`.
3. Under **Authentication** → **Advanced settings**, set **Allow public client flows** to **Yes**.
4. Under **API permissions** → **Add a permission** → **APIs my organization uses**, search for **`WindowsDefenderATP`** and select **Delegated permissions**:
   - `Machine.ReadWrite` (read inventory, machine actions, and apply machine tags)
   - `Machine.Offboard` (trigger `POST /api/machines/{id}/offboard`)
5. *(Optional — only needed if enabling Intune or Entra ID cleanup)* Under **Microsoft Graph** → **Delegated permissions**:
   - `DeviceManagementManagedDevices.ReadWrite.All` (delete Intune managed devices)
   - `Directory.AccessAsUser.All` (delete Microsoft Entra ID device objects)
6. Click **Grant admin consent** for your organization.
7. Paste your **Directory (tenant) ID** (or `organizations`) and **Application (client) ID** into the app's top bar and click **Sign In (Browser)** or **Device Code**.

> **Note on User RBAC:** Delegated permissions also require the signed-in user to hold Defender RBAC permissions to view devices, manage tags, and offboard endpoints in the target Device Groups (plus Intune/Cloud Device Administrator for optional Graph cleanup).

## How "Removal from Portal" Works in M365 Defender

Microsoft Defender for Endpoint intentionally does **not** expose a hard-delete button or API for machine inventory records. Offboarded machines remain in the portal until your tenant's data retention period expires (30–180 days) so forensic timelines and alerts are preserved.

To remove inactive devices from active operations immediately, this application combines:
1. **MDE Offboard API** (`POST /api/machines/{id}/offboard` with required `Comment` field) — queues remote sensor offboarding and stops active telemetry/exposure scoring.
2. **MDE Portal Tagging** (`POST /api/machines/{id}/tags`, default tag `"Offboarded"`) — lets you filter `Tags does not contain Offboarded` in `security.microsoft.com` → **Assets** → **Devices** (or exclude them via a Defender Device Group).
3. **Optional Intune & Entra ID Cleanup** (Graph API, opt-in) — deletes matching `managedDevices` and Entra `devices` records strictly by validated `aadDeviceId` GUID (never by hostname).

## Safety Guardrails & Audit Logs

- **Dry-Run Mode enabled by default** — previews every action without making any write API calls.
- **Live Confirmation Gate** — requires typing `OFFBOARD` before executing live changes.
- **Pre-flight checks** — skips `/offboard` on non-onboarded (`CanBeOnboarded` / `Unsupported`) devices and detects already-`Pending` offboard actions.
- **Audit Trail** — every Dry-Run and Live batch automatically writes timestamped CSV & JSON reports under `logs/`.
- **DPAPI Token Cache** — cached refresh tokens are encrypted per Windows user via `ProtectedData.Protect` (`DataProtectionScope.CurrentUser`).

## License

Released under the [MIT License](LICENSE).
