#requires -Version 5.1
[CmdletBinding()]
param(
    [switch]$Publish, [switch]$Test, [switch]$Render, [switch]$Package,
    [switch]$Installer, [switch]$Offline, [switch]$Tools
)
$ErrorActionPreference = 'Stop'
if ($Installer) { $Package = $true }
$previous = @{}
foreach ($var in 'PATH','CARGO_HOME','RUSTUP_HOME','RUSTFLAGS','CARGO_NET_OFFLINE','CARGO_TARGET_DIR','CARGO_ENCODED_RUSTFLAGS') {
    $previous[$var] = [Environment]::GetEnvironmentVariable($var, 'Process')
}
function Invoke-CoveCheck([string]$Exe, [string]$Arguments) {
    $p = Start-Process -FilePath $Exe -WorkingDirectory $PSScriptRoot -ArgumentList $Arguments -WindowStyle Hidden -Wait -PassThru
    if ($p.ExitCode) { throw "Cove $Arguments exited with code $($p.ExitCode)." }
}
Push-Location $PSScriptRoot
try {
    # A portable local GNU toolchain is optional. Prefer a normal rustup install.
    $portable = Join-Path $PSScriptRoot '.local\rust'
    if (!(Get-Command cargo.exe -ErrorAction SilentlyContinue) -and
        (Test-Path -LiteralPath "$portable\toolchain\bin\cargo.exe")) {
        $lib = "$portable\toolchain\lib\rustlib\x86_64-pc-windows-gnu\bin"
        $env:CARGO_HOME = "$portable\cargo"
        $env:RUSTUP_HOME = "$portable\rustup"
        $env:PATH = "$portable\toolchain\bin;$lib\self-contained;$lib;$portable\mingw\bin;$env:PATH"
        if (Test-Path -LiteralPath "$portable\mingw\bin\llvm-dlltool.exe") {
            $linker = if ($lib.Contains(' ')) { 'rust-lld.exe' } else { "$lib\rust-lld.exe" }
            $env:RUSTFLAGS = "-C dlltool=llvm-dlltool.exe -C linker=$linker -C linker-flavor=ld.lld -C link-self-contained=yes"
        }
    }
    if (!(Get-Command cargo.exe -ErrorAction SilentlyContinue)) {
        throw 'Install 64-bit Rust and Windows SDK (MSVC), or a MinGW Rust toolchain with windres.'
    }
    if ($Offline) { $env:CARGO_NET_OFFLINE = 'true' }
    $env:CARGO_TARGET_DIR = Join-Path $PSScriptRoot 'target'
    # Prevent absolute checkout / local registry paths in strings such as file!().
    $sep = [char]31
    $flags = @()
    if ($env:CARGO_ENCODED_RUSTFLAGS) {
        $flags += $env:CARGO_ENCODED_RUSTFLAGS.Split($sep)
    } elseif ($env:RUSTFLAGS) {
        $flags += $env:RUSTFLAGS.Trim() -split '\s+'
    }
    $cargoHome = if ($env:CARGO_HOME) { $env:CARGO_HOME } else { Join-Path $env:USERPROFILE '.cargo' }
    $flags += "--remap-path-prefix=$env:USERPROFILE=/user"
    $flags += "--remap-path-prefix=$PSScriptRoot=."
    $flags += "--remap-path-prefix=$cargoHome=/cargo"
    $env:CARGO_ENCODED_RUSTFLAGS = $flags -join $sep
    if ($Tools) {
        & cargo.exe build --release --locked --example resources
        if ($LASTEXITCODE) { throw 'Resource sampler build failed.' }
        if (!$Test -and !$Package -and !$Publish -and !$Render) { return }
    }
    if ($Test -or $Package) {
        & cargo.exe test --locked
        if ($LASTEXITCODE) { throw 'Rust unit and integration tests failed.' }
    }
    & cargo.exe build --locked --release --bin Cove
    if ($LASTEXITCODE) { throw 'Cove build failed.' }
    $exe = (Get-Item -LiteralPath 'target\release\Cove.exe').FullName
    if ($Test -or $Package) { Invoke-CoveCheck $exe '--smoke .local/rust-check.json' }
    if ($Render) { Invoke-CoveCheck $exe '--render-demo .local/rust-preview' }
    if ($Publish) {
        $out = Join-Path $PSScriptRoot '.local\rust-app'
        $null = New-Item -ItemType Directory -Path $out -Force
        Copy-Item -LiteralPath $exe -Destination $out -Force
        Write-Host "Published $out\Cove.exe"
    }
    if ($Package) {
        & "$PSScriptRoot\tools\Package.ps1" -Binary $exe -Installer:$Installer
    }
} finally {
    Pop-Location
    foreach ($var in $previous.Keys) {
        [Environment]::SetEnvironmentVariable($var, $previous[$var], 'Process')
    }
}
