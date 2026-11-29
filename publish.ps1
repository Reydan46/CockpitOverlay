# Release packaging for CockpitOverlay: single-file CockpitOverlay.exe (.NET 9 Desktop Runtime required)
# and README.md packed into publish\CockpitOverlay-<version>.zip.
#   powershell -ExecutionPolicy Bypass -File publish.ps1
param(
    [string]$ConfigFile = "",
    [switch]$NoAudit
)

$ErrorActionPreference = 'Stop'
$ProgressPreference = 'SilentlyContinue'
$root = $PSScriptRoot
$version = ([xml](Get-Content "$root\CockpitOverlay.csproj" -Raw)).Project.PropertyGroup.Version |
    Where-Object { $_ } |
    Select-Object -First 1

$publishRoot = Join-Path $root "publish"
$stage = Join-Path $publishRoot "CockpitOverlay-$version"
$zip = "$stage.zip"

if (Get-Process CockpitOverlay -ErrorAction SilentlyContinue | Where-Object { $_.Path -like "$publishRoot*" }) {
    throw "Close CockpitOverlay running from $publishRoot first."
}

if (Test-Path $stage) {
    Remove-Item -Recurse -Force $stage
}

$publishArgs = @("$root\CockpitOverlay.csproj", "-c", "Release", "-o", $stage, "-nologo", "-v", "q")
if (-not [string]::IsNullOrWhiteSpace($ConfigFile)) {
    $publishArgs += @("--configfile", $ConfigFile)
}
if ($NoAudit) {
    $publishArgs += "-p:NuGetAudit=false"
}

& dotnet publish @publishArgs
if ($LASTEXITCODE -ne 0) {
    throw "dotnet publish exited with code $LASTEXITCODE"
}

# Debug symbols are embedded in exe (DebugType=embedded), remove extra files
Get-ChildItem $stage -Exclude CockpitOverlay.exe | Remove-Item -Recurse -Force

# README - UTF-8 without BOM with CRLF
$readmeText = (Get-Content "$root\README.md" -Raw -Encoding UTF8) -replace "`r?`n", "`r`n"
[IO.File]::WriteAllText("$stage\README.md", $readmeText, (New-Object Text.UTF8Encoding $false))

Copy-Item "$stage\CockpitOverlay.exe" (Join-Path $publishRoot "CockpitOverlay.exe") -Force

if (Test-Path $zip) {
    Remove-Item -Force $zip
}
Compress-Archive -Path "$stage\*" -DestinationPath $zip

$sizeKb = (Get-Item "$stage\CockpitOverlay.exe").Length / 1KB
"Done: $zip (CockpitOverlay.exe {0:0} KB)" -f $sizeKb
