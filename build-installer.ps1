# Builds artifacts\LaggySetup-<version>.exe: publishes Laggy, zips it, and embeds the zip in the setup program.
# Run from any folder: powershell -ExecutionPolicy Bypass -File build-installer.ps1
$ErrorActionPreference = 'Stop'
$root = $PSScriptRoot
$out = Join-Path $root 'artifacts'
$stage = Join-Path $out 'app'
$zip = Join-Path $out 'payload.zip'
$version = ([xml](Get-Content (Join-Path $root 'Laggy.csproj'))).Project.PropertyGroup.Version | Where-Object { $_ } | Select-Object -First 1

if (Test-Path $stage) { Remove-Item $stage -Recurse -Force }
if (Test-Path $zip) { Remove-Item $zip -Force }

# LaggyInstaller=true: the installed edition (no DEV badge, %ProgramData%\Laggy); every other build is the dev edition.
# Its own bin and obj folders, so the dev build in bin\Release stays the dev build.
# PublishReadyToRun: compiled ahead, so Windows doesn't have to do that at every start.
dotnet publish (Join-Path $root 'Laggy.csproj') -c Release -r win-x64 --self-contained false -p:PublishReadyToRun=true -o $stage -p:LaggyInstaller=true "-p:OutDir=$out\installer-bin\" "-p:IntermediateOutputPath=$out\installer-obj\"
if ($LASTEXITCODE -ne 0) { throw 'Publishing Laggy failed.' }
Get-ChildItem $stage -Recurse -Filter *.pdb | Remove-Item -Force

Add-Type -AssemblyName System.IO.Compression.FileSystem
[System.IO.Compression.ZipFile]::CreateFromDirectory($stage, $zip, [System.IO.Compression.CompressionLevel]::Optimal, $false)

dotnet publish (Join-Path $root 'Setup\Setup.csproj') -c Release -o (Join-Path $out 'setup') "-p:Payload=$zip" "-p:Version=$version"
if ($LASTEXITCODE -ne 0) { throw 'Building the setup program failed.' }

$exe = Join-Path $out "LaggySetup-$version.exe"
Copy-Item (Join-Path $out 'setup\LaggySetup.exe') $exe -Force
Write-Host "Built $exe ($([math]::Round((Get-Item $exe).Length / 1MB, 1)) MB)"
