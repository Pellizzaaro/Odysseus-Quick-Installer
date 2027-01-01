# Builds OdysseusTray.exe with the C# compiler that ships with Windows.
param([string]$Out = (Join-Path $PSScriptRoot "dist"))
$ErrorActionPreference = "Stop"
$csc = Join-Path $env:WINDIR "Microsoft.NET\Framework64\v4.0.30319\csc.exe"
New-Item -ItemType Directory -Force -Path $Out | Out-Null
$root = $PSScriptRoot
& $csc /nologo /target:winexe /platform:x64 "/out:$Out\OdysseusTray.exe" "/win32icon:$root\assets\icon.ico" `
    "/resource:$root\assets\fonts\Outfit.ttf,Outfit.ttf" "/resource:$root\assets\fonts\Outfit-SemiBold.ttf,Outfit-SemiBold.ttf" /r:System.Windows.Forms.dll /r:System.Drawing.dll /r:System.Management.dll "$root\src\Odysseus.cs" "$root\src\SetupWizard.cs"
if ($LASTEXITCODE -ne 0) { throw "Build failed." }
Write-Host "Built $Out\OdysseusTray.exe"
