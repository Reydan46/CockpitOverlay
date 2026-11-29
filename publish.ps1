# Сборка релиза CockpitOverlay: единый CockpitOverlay.exe (нужен .NET 9 Desktop Runtime)
# и README.md, упакованные в publish\CockpitOverlay-<версия>.zip.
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
    throw "Закройте CockpitOverlay, запущенный из $publishRoot"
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
    throw "dotnet publish завершился с кодом $LASTEXITCODE"
}

# Отладочные данные уже встроены в exe (DebugType=embedded), лишние файлы удаляем
Get-ChildItem $stage -Exclude CockpitOverlay.exe | Remove-Item -Recurse -Force

# README — UTF-8 без BOM с CRLF
$readmeText = (Get-Content "$root\README.md" -Raw -Encoding UTF8) -replace "`r?`n", "`r`n"
[IO.File]::WriteAllText("$stage\README.md", $readmeText, (New-Object Text.UTF8Encoding $false))

Copy-Item "$stage\CockpitOverlay.exe" (Join-Path $publishRoot "CockpitOverlay.exe") -Force

if (Test-Path $zip) {
    Remove-Item -Force $zip
}
Compress-Archive -Path "$stage\*" -DestinationPath $zip

$sizeKb = (Get-Item "$stage\CockpitOverlay.exe").Length / 1KB
"Готово: $zip (CockpitOverlay.exe {0:0} КБ)" -f $sizeKb
