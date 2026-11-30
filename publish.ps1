# Release packaging & local deployment for CockpitOverlay.
# Examples:
#   powershell -ExecutionPolicy Bypass -File publish.ps1
#   powershell -ExecutionPolicy Bypass -File publish.ps1 -Deploy
#   powershell -ExecutionPolicy Bypass -File publish.ps1 -Deploy -DeployDir "C:\Tools\CockpitOverlay"
#   powershell -ExecutionPolicy Bypass -File publish.ps1 -Bump patch -Deploy
#   powershell -ExecutionPolicy Bypass -File publish.ps1 -Bump auto -Tag
param(
    [ValidateSet("", "auto", "patch", "minor", "major")]
    [string]$Bump = "",
    [string]$Version = "",
    [switch]$SkipTests,
    [switch]$Deploy,
    [string]$DeployDir = "",
    [switch]$Tag,
    [string]$ConfigFile = "",
    [switch]$NoAudit
)

$ErrorActionPreference = 'Stop'
$ProgressPreference = 'SilentlyContinue'
$root = $PSScriptRoot
$propsPath = Join-Path $root "Directory.Build.props"
$deployCachePath = Join-Path $root ".deploy-target"

function Test-SemVer([string]$v) {
    return $v -match '^(0|[1-9]\d*)\.(0|[1-9]\d*)\.(0|[1-9]\d*)(?:-[0-9A-Za-z.-]+)?$'
}

function Get-CurrentVersion([string]$path) {
    if (-not (Test-Path $path)) {
        throw "Directory.Build.props not found at $path"
    }
    $xml = [xml](Get-Content $path -Raw -Encoding UTF8)
    $ver = $xml.Project.PropertyGroup.VersionPrefix | Where-Object { $_ } | Select-Object -First 1
    if ([string]::IsNullOrWhiteSpace($ver)) {
        throw "<VersionPrefix> not found in $path"
    }
    return $ver.Trim()
}

function Set-VersionPrefix([string]$path, [string]$newVer) {
    $raw = Get-Content $path -Raw -Encoding UTF8
    $updated = [regex]::Replace($raw, '(<VersionPrefix>)[^<]+(</VersionPrefix>)', "`${1}$newVer`${2}", 1)
    [IO.File]::WriteAllText($path, $updated, (New-Object Text.UTF8Encoding $false))
}

function Resolve-AutoBumpKind() {
    $lastTag = & git -C $root describe --tags --abbrev=0 --match "v*" 2>$null
    $range = if ($LASTEXITCODE -eq 0 -and -not [string]::IsNullOrWhiteSpace($lastTag)) {
        "$($lastTag.Trim())..HEAD"
    } else {
        "HEAD"
    }

    $logText = (& git -C $root log $range --pretty=format:"%s%n%b" 2>$null) -join "`n"
    if ($logText -match '(?m)(BREAKING CHANGE:|^[a-zA-Z]+(\([^)]+\))?!:)') {
        return "major"
    }
    if ($logText -match '(?m)^feat(\([^)]+\))?:') {
        return "minor"
    }
    return "patch"
}

function Step-SemVer([string]$current, [string]$kind) {
    if ($current -notmatch '^(\d+)\.(\d+)\.(\d+)') {
        throw "Cannot bump non-standard version '$current'"
    }
    [int]$maj = $Matches[1]
    [int]$min = $Matches[2]
    [int]$pat = $Matches[3]

    switch ($kind) {
        "major" { return "$($maj + 1).0.0" }
        "minor" { return "$maj.$($min + 1).0" }
        "patch" { return "$maj.$min.$($pat + 1)" }
        default { throw "Unsupported bump kind '$kind'" }
    }
}

function Test-IsInsideRepoBuildDirs([string]$candidateDir) {
    if ([string]::IsNullOrWhiteSpace($candidateDir)) { return $true }
    $full = [IO.Path]::GetFullPath($candidateDir).TrimEnd('\')
    $binDir = [IO.Path]::GetFullPath((Join-Path $root "bin")).TrimEnd('\')
    $objDir = [IO.Path]::GetFullPath((Join-Path $root "obj")).TrimEnd('\')
    return $full.StartsWith($binDir, [StringComparison]::OrdinalIgnoreCase) -or
           $full.StartsWith($objDir, [StringComparison]::OrdinalIgnoreCase)
}

function Resolve-DeployTargetDir() {
    if (-not [string]::IsNullOrWhiteSpace($DeployDir)) {
        return [IO.Path]::GetFullPath($DeployDir)
    }

    $publishDirFull = [IO.Path]::GetFullPath((Join-Path $root "publish")).TrimEnd('\')

    # 1. Running CockpitOverlay process outside bin/obj/publish
    $runningProcs = @(Get-Process CockpitOverlay -ErrorAction SilentlyContinue)
    foreach ($p in $runningProcs) {
        try {
            $exePath = $p.Path
            if (-not [string]::IsNullOrWhiteSpace($exePath)) {
                $dir = [IO.Path]::GetFullPath((Split-Path -Parent $exePath)).TrimEnd('\')
                if (-not (Test-IsInsideRepoBuildDirs $dir) -and -not $dir.StartsWith($publishDirFull, [StringComparison]::OrdinalIgnoreCase)) {
                    return $dir
                }
            }
        } catch { }
    }

    # 2. Windows Autostart registry entry (HKCU\...\Run\CockpitOverlay)
    try {
        $regVal = (Get-ItemProperty -Path "HKCU:\Software\Microsoft\Windows\CurrentVersion\Run" -Name "CockpitOverlay" -ErrorAction SilentlyContinue).CockpitOverlay
        if (-not [string]::IsNullOrWhiteSpace($regVal)) {
            $trimmed = $regVal.Trim().Trim('"')
            if (Test-Path $trimmed) {
                $regDir = [IO.Path]::GetFullPath((Split-Path -Parent $trimmed)).TrimEnd('\')
                if (-not (Test-IsInsideRepoBuildDirs $regDir)) {
                    return $regDir
                }
            }
        }
    } catch { }

    # 3. Cached .deploy-target from previous deploy
    if (Test-Path $deployCachePath) {
        $cached = (Get-Content $deployCachePath -Encoding UTF8 | Select-Object -First 1)
        if (-not [string]::IsNullOrWhiteSpace($cached)) {
            return [IO.Path]::GetFullPath($cached.Trim())
        }
    }

    # 4. Fallback if running directly from publish\
    foreach ($p in $runningProcs) {
        try {
            if (-not [string]::IsNullOrWhiteSpace($p.Path)) {
                $dir = [IO.Path]::GetFullPath((Split-Path -Parent $p.Path)).TrimEnd('\')
                if (-not (Test-IsInsideRepoBuildDirs $dir)) {
                    return $dir
                }
            }
        } catch { }
    }

    throw "Не удалось автоматически определить папку установки CockpitOverlay (процесс не запущен из внешней папки, автозапуск не задан, .deploy-target отсутствует). Укажите путь один раз: -Deploy -DeployDir `"C:\путь\к\папке`""
}

function Stop-RunningCockpitOverlay() {
    $procs = @(Get-Process CockpitOverlay -ErrorAction SilentlyContinue)
    if ($procs.Count -eq 0) {
        return $false
    }

    Write-Host "-> Stopping running CockpitOverlay (PID: $($procs.Id -join ', '))..."
    foreach ($p in $procs) {
        try { [void]$p.CloseMainWindow() } catch { }
    }

    $deadline = (Get-Date).AddMilliseconds(1800)
    while ((Get-Date) -lt $deadline) {
        if (-not (Get-Process CockpitOverlay -ErrorAction SilentlyContinue)) {
            return $true
        }
        Start-Sleep -Milliseconds 120
    }

    Get-Process CockpitOverlay -ErrorAction SilentlyContinue | Stop-Process -Force -ErrorAction SilentlyContinue
    for ($i = 0; $i -lt 25; $i++) {
        if (-not (Get-Process CockpitOverlay -ErrorAction SilentlyContinue)) {
            break
        }
        Start-Sleep -Milliseconds 120
    }
    return $true
}

function Copy-WithRetry([string]$src, [string]$dst) {
    for ($attempt = 1; $attempt -le 15; $attempt++) {
        try {
            Copy-Item -LiteralPath $src -Destination $dst -Force
            return
        } catch {
            if ($attempt -eq 15) { throw }
            Start-Sleep -Milliseconds 200
        }
    }
}

# 1. Resolve & optionally bump version
$currentVersion = Get-CurrentVersion $propsPath
$targetVersion = $currentVersion

if (-not [string]::IsNullOrWhiteSpace($Version) -and -not [string]::IsNullOrWhiteSpace($Bump)) {
    throw "Specify either -Version or -Bump, not both."
}

if (-not [string]::IsNullOrWhiteSpace($Version)) {
    if (-not (Test-SemVer $Version)) {
        throw "Invalid SemVer '$Version' (expected Major.Minor.Patch)"
    }
    $targetVersion = $Version
} elseif (-not [string]::IsNullOrWhiteSpace($Bump)) {
    $resolvedBump = if ($Bump -eq "auto") { Resolve-AutoBumpKind } else { $Bump }
    $targetVersion = Step-SemVer $currentVersion $resolvedBump
}

if ($targetVersion -ne $currentVersion) {
    Set-VersionPrefix $propsPath $targetVersion
    Write-Host "-> Version bumped: $currentVersion -> $targetVersion (Directory.Build.props)"
} else {
    Write-Host "-> Building CockpitOverlay v$targetVersion"
}

# Capture deploy target BEFORE stopping running process so we can inspect its live Path!
$resolvedDeployDir = $null
if ($Deploy) {
    $resolvedDeployDir = Resolve-DeployTargetDir
    Write-Host "-> Deploy target resolved: $resolvedDeployDir"
}

# 2. Run unit tests unless skipped
if (-not $SkipTests) {
    Write-Host "-> Running unit tests..."
    $testArgs = @("run", "--project", "$root\tests\CockpitOverlay.Tests\CockpitOverlay.Tests.csproj", "-c", "Release", "-nologo")
    if (-not [string]::IsNullOrWhiteSpace($ConfigFile)) {
        $testArgs += @("--configfile", $ConfigFile)
    }
    if ($NoAudit) {
        $testArgs += "-p:NuGetAudit=false"
    }
    & dotnet @testArgs
    if ($LASTEXITCODE -ne 0) {
        throw "Unit tests failed (exit code $LASTEXITCODE). Release aborted."
    }
}

# 3. Publish single-file Release executable
$publishRoot = Join-Path $root "publish"
$stage = Join-Path $publishRoot "_stage_v$targetVersion"
$artifactBase = "CockpitOverlay-v$targetVersion-win-x64"
$zipPath = Join-Path $publishRoot "$artifactBase.zip"
$shaPath = "$zipPath.sha256"

if (-not $Deploy) {
    $pubProc = Get-Process CockpitOverlay -ErrorAction SilentlyContinue | Where-Object { $_.Path -like "$publishRoot*" }
    if ($pubProc) {
        throw "CockpitOverlay is currently running from $publishRoot. Close it first or run publish.ps1 -Deploy."
    }
}

if (Test-Path $stage) {
    Remove-Item -Recurse -Force $stage
}

Write-Host "-> Publishing single-file Release (win-x64)..."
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

# Keep only CockpitOverlay.exe (debug symbols are embedded) + normalized README.md
Get-ChildItem $stage -Exclude CockpitOverlay.exe | Remove-Item -Recurse -Force

$readmeText = (Get-Content "$root\README.md" -Raw -Encoding UTF8) -replace "`r?`n", "`r`n"
[IO.File]::WriteAllText("$stage\README.md", $readmeText, (New-Object Text.UTF8Encoding $false))

if (Test-Path $zipPath) {
    Remove-Item -Force $zipPath
}
Compress-Archive -Path "$stage\*" -DestinationPath $zipPath

$hash = (Get-FileHash -LiteralPath $zipPath -Algorithm SHA256).Hash.ToLowerInvariant()
[IO.File]::WriteAllText($shaPath, "$hash *$artifactBase.zip`r`n", (New-Object Text.UTF8Encoding $false))

# If deploying, stop running instance BEFORE updating publish\CockpitOverlay.exe and target install folder
if ($Deploy) {
    [void](Stop-RunningCockpitOverlay)
}

$publishExe = Join-Path $publishRoot "CockpitOverlay.exe"
Copy-WithRetry "$stage\CockpitOverlay.exe" $publishExe

$sizeKb = (Get-Item "$stage\CockpitOverlay.exe").Length / 1KB
Remove-Item -Recurse -Force $stage

# 4. Deploy to user's installation directory if requested
if ($Deploy) {
    if (-not (Test-Path $resolvedDeployDir)) {
        New-Item -ItemType Directory -Path $resolvedDeployDir -Force | Out-Null
    }

    $publishDirFull = [IO.Path]::GetFullPath($publishRoot).TrimEnd('\')
    $targetDirFull = [IO.Path]::GetFullPath($resolvedDeployDir).TrimEnd('\')
    if (-not $targetDirFull.Equals($publishDirFull, [StringComparison]::OrdinalIgnoreCase)) {
        [IO.File]::WriteAllText($deployCachePath, "$targetDirFull`r`n", (New-Object Text.UTF8Encoding $false))
        $deployedExe = Join-Path $targetDirFull "CockpitOverlay.exe"
        Copy-WithRetry $publishExe $deployedExe
    } else {
        $deployedExe = $publishExe
    }

    Start-Process -FilePath $deployedExe -WorkingDirectory $targetDirFull | Out-Null
    Write-Host "-> Deployed & restarted: $deployedExe (v$targetVersion)"
}

# 5. Optional annotated git tag
if ($Tag) {
    & git -C $root tag -a "v$targetVersion" -m "Release v$targetVersion"
    if ($LASTEXITCODE -ne 0) {
        throw "Failed to create git tag v$targetVersion"
    }
    Write-Host "-> Created git tag: v$targetVersion"
}

"Done: $zipPath (CockpitOverlay.exe {0:0} KB, sha256={1})" -f $sizeKb, $hash.Substring(0, 12)
