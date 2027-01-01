# Installs Odysseus natively on Windows (no Docker). Safe to run again.
# Run by Odysseus Tray setup. It asks before each install. Answer y to continue.

$ErrorActionPreference = 'Continue'
$Dir = Join-Path $env:USERPROFILE 'odysseus'

function Confirm-Step($Question) { (Read-Host "$Question [y/N]") -match '^\s*(y|yes)\s*$' }
function Step($Text) { Write-Host ''; Write-Host "== $Text" -ForegroundColor Cyan }
function Stop-Script($Text) { Write-Host $Text -ForegroundColor Red; Read-Host 'Press Enter to close'; exit 1 }
function Update-Path {
    $env:Path = [Environment]::GetEnvironmentVariable('Path', 'Machine') + ';' + [Environment]::GetEnvironmentVariable('Path', 'User')
}
function Install-Package($Id, $Name) {
    if (-not (Confirm-Step "Install $Name?")) { Stop-Script "$Name is required. Nothing more was done." }
    winget install --id $Id -e --source winget
    Update-Path
}
# Python 3.12 only: the newest Python can lack builds of some packages.
function Find-Python312 {
    if (Get-Command py -ErrorAction SilentlyContinue) {
        $exe = & py -3.12 -c "import sys; print(sys.executable)" 2>$null
        if ($LASTEXITCODE -eq 0 -and $exe) { return $exe.Trim() }
    }
    foreach ($base in (Join-Path $env:LOCALAPPDATA 'Programs\Python'), $env:ProgramFiles) {
        $exe = Join-Path $base 'Python312\python.exe'
        if (Test-Path $exe) { return $exe }
    }
    return $null
}

$isAdmin = ([Security.Principal.WindowsPrincipal][Security.Principal.WindowsIdentity]::GetCurrent()).IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)
if ($isAdmin) { Stop-Script 'Run this in a normal window, not as Administrator. Otherwise the agent would run with admin rights.' }
if (-not (Get-Command winget -ErrorAction SilentlyContinue)) { Stop-Script 'winget is missing. Install "App Installer" from the Microsoft Store, then run this again.' }

Step '1. Git for Windows'
if (Get-Command git -ErrorAction SilentlyContinue) { Write-Host 'Already installed.' }
else { Install-Package 'Git.Git' 'Git for Windows' }
if (-not (Get-Command git -ErrorAction SilentlyContinue)) { Stop-Script 'Git is still not found. Close this window and run the script again.' }

Step '2. Python 3.12'
$python = Find-Python312
if (-not $python) {
    Install-Package 'Python.Python.3.12' 'Python 3.12'
    $python = Find-Python312
}
if (-not $python) { Stop-Script 'Python 3.12 is still not found. Close this window and run the script again.' }
Write-Host "Using $python"

Step '3. Download Odysseus'
if (Test-Path (Join-Path $Dir 'launch-windows.ps1')) {
    Write-Host "Already in $Dir."
} else {
    if (-not (Confirm-Step "Download Odysseus (main branch) to $Dir?")) { Stop-Script 'Stopped.' }
    git clone -b main https://github.com/odysseus-dev/odysseus.git $Dir
    if ($LASTEXITCODE -ne 0) { Stop-Script 'Download failed. See the message above.' }
}
Set-Location $Dir

Step '4. Python environment'
$venvPy = Join-Path $Dir 'venv\Scripts\python.exe'
if (Test-Path $venvPy) {
    $version = & $venvPy -c "import sys; print('%d.%d' % sys.version_info[:2])" 2>$null
    if ($version -ne '3.12') {
        if (-not (Confirm-Step "The existing environment is not Python 3.12. Delete and rebuild it?")) { Stop-Script 'Stopped.' }
        cmd /c rmdir /s /q "$Dir\venv"
    }
}
if (-not (Test-Path $venvPy)) {
    & $python -m venv (Join-Path $Dir 'venv')
    if (-not (Test-Path $venvPy)) { Stop-Script 'Could not create the environment.' }
}
Write-Host 'Ready.'

Step '5. Hugging Face token (optional, avoids download limits)'
$envFile = Join-Path $Dir '.env'
if (-not (Test-Path $envFile)) { Copy-Item (Join-Path $Dir '.env.example') $envFile }
if (Select-String -Path $envFile -Pattern '^HF_TOKEN=\S' -Quiet) {
    Write-Host 'A token is already saved.'
} else {
    $token = Read-Host 'Paste a Read token to save it in .env, or press Enter to skip'
    if ($token.Trim()) { [IO.File]::AppendAllText($envFile, "`r`nHF_TOKEN=$($token.Trim())`r`n") }
}

Step '6. Python packages'
if (-not (Confirm-Step 'Download and install the Python packages now? This takes a few minutes.')) { Stop-Script 'Stopped.' }
& $venvPy -m pip install --require-hashes --only-binary=:all: --no-deps -r requirements-bootstrap.txt
if ($LASTEXITCODE -ne 0) { Stop-Script 'Package install failed. See the message above.' }
& $venvPy -m pip install -r requirements.txt
if ($LASTEXITCODE -ne 0) { Stop-Script 'Package install failed. See the message above.' }

Step '7. Agent web browser (optional, about 200 MB)'
$marker = Join-Path $Dir 'tray-nobrowser'
if (Confirm-Step "Install the agent's own Chrome on first start, so it can open web pages?") {
    if (Test-Path $marker) { Remove-Item $marker }
} else {
    New-Item -ItemType File -Force -Path $marker | Out-Null
}

Set-Content -Path (Join-Path $Dir 'tray-installed') -Value 'ok'
Write-Host ''
Write-Host 'Setup finished. The first start also downloads ChromaDB (about 55 MB) and installs ffmpeg (about 100 MB) with winget.'
Write-Host 'When the page opens:'
Write-Host '  1. Create your account.'
Write-Host '  2. Settings > Agent Tools > Agent: turn OFF "Run commands without a sandbox".'
Write-Host '  3. In the tray window that opens, press Download to get the Ajax model.'
Read-Host 'Press Enter to finish setup'
exit 0
