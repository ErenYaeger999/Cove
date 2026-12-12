param([switch]$Publish, [switch]$Test, [switch]$Render, [switch]$Package, [switch]$Installer)
$ErrorActionPreference = 'Stop'
if ($Installer) { $Package = $true }
$localSdk = Join-Path $PSScriptRoot '.local/sdk.txt'
$sdk = if ($env:COVE_DOTNET) { $env:COVE_DOTNET }
       elseif (Test-Path -LiteralPath $localSdk) { (Get-Content -LiteralPath $localSdk -Raw).Trim() }
       else { (Get-Command dotnet -ErrorAction Stop).Source }
$env:DOTNET_ROOT = Split-Path $sdk -Parent
$project = Join-Path $PSScriptRoot 'src/Cove.csproj'
Push-Location $PSScriptRoot
try {
    & $sdk restore $project --locked-mode
    if ($LASTEXITCODE) { throw 'Cove restore failed.' }
    & $sdk build $project -c Release --no-restore
    if ($LASTEXITCODE) { throw 'Cove build failed.' }
    if ($Test -or $Package) {
        & $sdk 'src/bin/Release/net10.0-windows10.0.19041.0/win-x64/Cove.dll' --test
        if ($LASTEXITCODE) { throw 'Cove verification failed.' }
    }
    if ($Publish) {
        & $sdk publish $project -c Release --self-contained true -o '.local/app' -p:RestoreLockedMode=true
        if ($LASTEXITCODE) { throw 'Cove publish failed.' }
    }
    if ($Render) {
        & $sdk 'src/bin/Release/net10.0-windows10.0.19041.0/win-x64/Cove.dll' --render '.local/preview'
        if ($LASTEXITCODE) { throw 'Cove snapshot failed.' }
    }
    if ($Package) {
        & "$PSScriptRoot/tools/Package.ps1" -Sdk $sdk -Installer:$Installer
    }
} finally { Pop-Location }
