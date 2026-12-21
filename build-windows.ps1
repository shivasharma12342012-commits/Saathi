# Build Saathi for Windows (native host + Astryx Control Center + Python venv check)
$ErrorActionPreference = "Stop"
$Root = Split-Path -Parent $MyInvocation.MyCommand.Path

Write-Host "==> Checking Python brain virtual environment..." -ForegroundColor Cyan
$VenvPy = Join-Path $Root ".venv\Scripts\python.exe"
if (-not (Test-Path $VenvPy)) {
    if (Get-Command uv -ErrorAction SilentlyContinue) {
        uv venv --python 3.12 (Join-Path $Root ".venv")
        uv pip install --python $VenvPy -e "$Root[dev,voice]"
    } else {
        python -m venv (Join-Path $Root ".venv")
        & $VenvPy -m pip install -e "$Root[dev,voice]"
    }
}

$UiDir = Join-Path $Root "ui-web"
if ((Test-Path (Join-Path $UiDir "package.json")) -and (Get-Command npm.cmd -ErrorAction SilentlyContinue)) {
    Write-Host "==> Building Astryx Control Center..." -ForegroundColor Cyan
    Push-Location $UiDir
    try {
        if (-not (Test-Path (Join-Path $UiDir "node_modules"))) {
            npm.cmd install --no-audit --no-fund
        }
        & (Join-Path $UiDir "node_modules\.bin\vite.cmd") build
        if ($LASTEXITCODE -ne 0) { throw "ui-web build failed" }
    } finally {
        Pop-Location
    }
}

Write-Host "==> Building native Saathi Windows host..." -ForegroundColor Cyan
dotnet build (Join-Path $Root "desktop-windows\Saathi.Windows.csproj") -c Release --nologo
if ($LASTEXITCODE -ne 0) {
    throw "dotnet build failed with exit code $LASTEXITCODE"
}

$Exe = Join-Path $Root "desktop-windows\bin\Release\net10.0-windows\Saathi.exe"
Write-Host "==> Built: $Exe" -ForegroundColor Green
Write-Host "    Launch with: .\Saathi.cmd" -ForegroundColor Gray
