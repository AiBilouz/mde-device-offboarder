param(
    [switch]$CopyToParent
)

$ErrorActionPreference = "Stop"

$RootDir = Split-Path -Parent $MyInvocation.MyCommand.Path
$ParentDir = Split-Path -Parent $RootDir
$NativeDir = Join-Path $RootDir "native_win"
$IconPath = Join-Path $RootDir "mde_offboarder.ico"
$OutExe = Join-Path $RootDir "MdeDeviceOffboarder.exe"
$Csc = "C:\Windows\Microsoft.NET\Framework64\v4.0.30319\csc.exe"

if (-not (Test-Path $Csc)) {
    throw "C# compiler not found at $Csc (.NET Framework 4.8 required)."
}

Get-Process -Name "MdeDeviceOffboarder" -ErrorAction SilentlyContinue | Stop-Process -Force -ErrorAction SilentlyContinue
Start-Sleep -Milliseconds 200

if (-not (Test-Path $IconPath)) {
    $py = (Get-Command python -ErrorAction SilentlyContinue).Source
    if (-not $py) { $py = (Get-Command py -ErrorAction SilentlyContinue).Source }
    if (-not $py) { throw "Icon missing and Python not found to generate $IconPath" }
    & $py (Join-Path $NativeDir "generate_icon.py")
    if ($LASTEXITCODE -ne 0) { throw "Failed to generate icon." }
}

$CsFiles = Get-ChildItem -Path $NativeDir -Filter "*.cs" | ForEach-Object { $_.FullName }
if (-not $CsFiles) {
    throw "No .cs source files found under $NativeDir"
}

Write-Host "Compiling native Windows x64 executable: $OutExe"
& $Csc /nologo /target:winexe /platform:x64 /optimize+ `
    /win32icon:"$IconPath" `
    /out:"$OutExe" `
    /r:System.dll `
    /r:System.Core.dll `
    /r:System.Drawing.dll `
    /r:System.Windows.Forms.dll `
    /r:System.Net.Http.dll `
    /r:System.Security.dll `
    /r:System.Web.Extensions.dll `
    $CsFiles

if ($LASTEXITCODE -ne 0) {
    throw "csc.exe compilation failed with exit code $LASTEXITCODE"
}

if ($CopyToParent) {
    $WorkspaceCopyExe = Join-Path $ParentDir "MdeDeviceOffboarder.exe"
    Write-Host "Copying executable to parent directory: $WorkspaceCopyExe"
    Copy-Item -Path $OutExe -Destination $WorkspaceCopyExe -Force
}

$info = Get-Item $OutExe
Write-Host ("Build succeeded: {0} ({1:N0} bytes)" -f $info.FullName, $info.Length)
