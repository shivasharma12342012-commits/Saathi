param(
    [switch]$SkipShortcut,
    [switch]$NonInteractive,
    [switch]$SkipUi
)

$ErrorActionPreference = "Stop"
$Root = Split-Path -Parent $MyInvocation.MyCommand.Path

Write-Host "==> Saathi Windows Setup" -ForegroundColor Cyan

# 1. Python brain venv
$VenvPy = Join-Path $Root ".venv\Scripts\python.exe"
if (-not (Test-Path $VenvPy)) {
    Write-Host "==> Creating Python virtual environment..." -ForegroundColor Cyan
    if (Get-Command uv -ErrorAction SilentlyContinue) {
        uv venv --python 3.12 (Join-Path $Root ".venv")
        if ($LASTEXITCODE -ne 0) { throw "uv venv failed with exit code $LASTEXITCODE" }
        uv pip install --python $VenvPy -e "$Root[dev,voice]"
        if ($LASTEXITCODE -ne 0) { throw "uv pip install failed with exit code $LASTEXITCODE" }
    } elseif (Get-Command python -ErrorAction SilentlyContinue) {
        python -m venv (Join-Path $Root ".venv")
        if ($LASTEXITCODE -ne 0) { throw "python -m venv failed with exit code $LASTEXITCODE" }
        & $VenvPy -m pip install -e "$Root[dev,voice]"
        if ($LASTEXITCODE -ne 0) { throw "pip install failed with exit code $LASTEXITCODE" }
    } else {
        throw "Python 3.11+ or uv is required. Install Python from https://python.org or uv from https://docs.astral.sh/uv/."
    }
} else {
    Write-Host "    .venv already present." -ForegroundColor Gray
}

# 2. Astryx React Control Center (ui-web)
if (-not $SkipUi) {
    $UiDir = Join-Path $Root "ui-web"
    if (Test-Path (Join-Path $UiDir "package.json")) {
        $NpmCmd = Get-Command npm.cmd -ErrorAction SilentlyContinue
        if ($NpmCmd) {
            Write-Host "==> Building Astryx Control Center (ui-web)..." -ForegroundColor Cyan
            Push-Location $UiDir
            try {
                if (-not (Test-Path (Join-Path $UiDir "node_modules"))) {
                    & $NpmCmd.Source install --no-audit --no-fund
                    if ($LASTEXITCODE -ne 0) { throw "npm install failed with exit code $LASTEXITCODE" }
                }
                $TscCmd = Join-Path $UiDir "node_modules\.bin\tsc.cmd"
                if (Test-Path $TscCmd) {
                    & $TscCmd --noEmit
                    if ($LASTEXITCODE -ne 0) { throw "ui-web type check failed with exit code $LASTEXITCODE" }
                }
                $ViteCmd = Join-Path $UiDir "node_modules\.bin\vite.cmd"
                if (-not (Test-Path $ViteCmd)) { throw "vite.cmd missing after npm install" }
                & $ViteCmd build
                if ($LASTEXITCODE -ne 0) { throw "ui-web build failed with exit code $LASTEXITCODE" }
            } finally {
                Pop-Location
            }
        } else {
            Write-Host "    npm not found — skipping Control Center build (classic Settings remains available)." -ForegroundColor Yellow
        }
    }
}

# 3. Native .NET 10 Windows desktop host
if (-not (Get-Command dotnet -ErrorAction SilentlyContinue)) {
    throw ".NET 10 SDK is required to build the Windows host. Install it from https://dotnet.microsoft.com/download."
}
Write-Host "==> Building Saathi desktop host..." -ForegroundColor Cyan
dotnet build (Join-Path $Root "desktop-windows\Saathi.Windows.csproj") -c Release --nologo
if ($LASTEXITCODE -ne 0) {
    throw "dotnet build failed with exit code $LASTEXITCODE"
}

# 4. Optional Start Menu / Desktop shortcut
if (-not $SkipShortcut) {
    try {
        $Wsh = New-Object -ComObject WScript.Shell
        $Desktop = [Environment]::GetFolderPath("Desktop")
        $Lnk = $Wsh.CreateShortcut((Join-Path $Desktop "Saathi.lnk"))
        $Lnk.TargetPath = Join-Path $Root "Saathi.cmd"
        $Lnk.WorkingDirectory = $Root
        $Ico = Join-Path $Root "desktop-windows\saathi.ico"
        if (Test-Path $Ico) { $Lnk.IconLocation = $Ico }
        $Lnk.Description = "Saathi desktop companion"
        $Lnk.Save()
        Write-Host "==> Created Desktop shortcut: Saathi.lnk" -ForegroundColor Green
    } catch {
        Write-Host "    Could not create Desktop shortcut: $($_.Exception.Message)" -ForegroundColor Yellow
    }
}

# 5. Guided config setup
if (-not $NonInteractive) {
    $CfgPath = Join-Path $env:USERPROFILE ".config\saathi\config.toml"
    if (-not (Test-Path $CfgPath)) {
        & $VenvPy -m saathi setup
    }
}

Write-Host "`n==> Saathi is ready." -ForegroundColor Green
Write-Host "    Start desktop app: .\Saathi.cmd"
Write-Host "    Check health:      .venv\Scripts\saathi.exe check"
Write-Host "    Run a dry task:    .venv\Scripts\saathi.exe do --preset turbo `"scroll down`""
