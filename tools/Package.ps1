
#requires -Version 5.1
param([Parameter(Mandatory)][string]$Binary, [switch]$Installer)
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$target = ((& rustc.exe -vV | Select-String '^host: ').Line -replace '^host: ', '').Trim()
if ($target -notmatch '^x86_64-pc-windows-(msvc|gnu)$') { throw "Unsupported target $target." }
$metadata = & cargo.exe metadata --locked --format-version 1 --filter-platform $target
if ($LASTEXITCODE) { throw 'Cargo metadata failed.' }
$packages = ($metadata | ConvertFrom-Json).packages
$version = ($packages | Where-Object name -eq 'cove').version
$name = "Cove-$version-win-x64"
$folder = Join-Path $root ('.local/rust-releases/' + (Get-Date -Format 'yyyyMMdd-HHmmss-fff'))
$app = Join-Path $folder $name
$zip = Join-Path $folder "$name.zip"
if ($Installer) {
    $compiler = @(
        $env:COVE_ISCC
        (Get-Command ISCC.exe -ErrorAction SilentlyContinue).Source
        "$root/.local/setup-tools/Inno7/ISCC.exe"
        "$env:LOCALAPPDATA/Programs/Inno Setup 7/ISCC.exe"
        "$env:ProgramFiles/Inno Setup 7/ISCC.exe"
    ) | Where-Object { $_ -and (Test-Path -LiteralPath $_ -PathType Leaf) } | Select-Object -First 1
    if (!$compiler) { throw 'Set COVE_ISCC to the path of Inno Setup 7 ISCC.exe with ChineseSimplified.isl.' }
}
$null = New-Item -Type Directory -Path $app

# Explicit allowlist. Do not include the checkout, local preview renders or settings.
$exe = Join-Path $app 'Cove.exe'
Copy-Item -LiteralPath $Binary -Destination $exe
$product = (Get-Item -LiteralPath $exe).VersionInfo.ProductVersion
if ($product -ne $version) { throw "Unexpected executable version $product." }
Copy-Item -LiteralPath "$root/README.md","$root/CHANGELOG.md" -Destination $app
$null = New-Item -Type Directory -Path "$app/docs/assets"
Get-ChildItem -LiteralPath "$root/docs" -Filter '*.md' -File | Copy-Item -Destination "$app/docs"
Copy-Item -LiteralPath "$root/docs/assets/cove-desktop.png" -Destination "$app/docs/assets"

$bytes = [IO.File]::ReadAllBytes($exe)
foreach ($encoding in [Text.Encoding]::UTF8, [Text.Encoding]::Unicode) {
    $strings = $encoding.GetString($bytes)
    foreach ($local in $root, $env:USERPROFILE, $env:CARGO_HOME) {
        if ($local -and $strings.Contains($local)) { throw 'Local path in executable. Check compiler path remapping.' }
    }
}
# Preserve notices of the exact locked crates, including build-time dependencies.
$index = foreach ($pkg in ($packages | Sort-Object name,version)) {
    if ($pkg.name -eq 'cove') { continue }
    $src = Split-Path $pkg.manifest_path
    $id = "$($pkg.name)-$($pkg.version)"
    $dest = Join-Path $app "notices/$id"
    $null = New-Item -Type Directory -Path $dest
    $notices = Get-ChildItem -LiteralPath $src -File | Where-Object Name -Match '^(LICENSE|LICENCE|COPYING|NOTICE|UNLICENSE)'
    if (!$notices) { throw "No license found for $id." }
    $notices | Copy-Item -Destination $dest
    "$id   $($pkg.license)   https://crates.io/crates/$($pkg.name)/$($pkg.version)"
}
$sysroot = & rustc.exe --print sysroot
$rustdoc = Join-Path $sysroot 'share/doc/rust'
if (!(Test-Path -LiteralPath "$rustdoc/COPYRIGHT-library.html")) {
    throw 'Install the Rust toolchain documentation (rustup component add rust-docs) for standard library notices.'
}
$null = New-Item -Type Directory -Path "$app/notices/rust/licenses"
Copy-Item -LiteralPath "$rustdoc/COPYRIGHT-library.html" -Destination "$app/notices/rust"
Get-ChildItem -LiteralPath "$rustdoc/licenses" -File | Copy-Item -Destination "$app/notices/rust/licenses"
@((& rustc.exe --version), $target) + $index | Set-Content -LiteralPath "$app/notices/INDEX.txt" -Encoding utf8

Add-Type -AssemblyName System.IO.Compression.FileSystem
[IO.Compression.ZipFile]::CreateFromDirectory($app,$zip,[IO.Compression.CompressionLevel]::Optimal,$true)
$sum = (Get-FileHash -LiteralPath $zip -Algorithm SHA256).Hash
Set-Content -LiteralPath "$zip.sha256" -Value "$sum  $name.zip" -Encoding ascii
$extracted = Join-Path $folder 'verify'
[IO.Compression.ZipFile]::ExtractToDirectory($zip,$extracted)
$exe = Join-Path $extracted "$name/Cove.exe"
if ((Get-FileHash -LiteralPath $exe).Hash -ne (Get-FileHash -LiteralPath $Binary).Hash) { throw 'ZIP binary mismatch.' }
$check = Start-Process -FilePath $exe -WorkingDirectory $extracted -WindowStyle Hidden -ArgumentList '--test' -Wait -PassThru
if ($check.ExitCode -ne 0) { throw 'Packaged self-test failed.' }
Write-Host "Verified $zip"
Write-Host "Build $product, SHA256 $sum"
$hashes = @("$sum  $name.zip")
if ($Installer) {
    $setupName = "Cove-Setup-$version-win-x64"
    & $compiler /Q "/DCoveSource=$app" "/DCoveVersion=$version" "/O$folder" "/F$setupName" "$root/tools/Cove.iss"
    if ($LASTEXITCODE) { throw 'Installer compilation failed.' }
    $setup = Get-Item -LiteralPath "$folder/$setupName.exe"
    $hashes += (Get-FileHash -LiteralPath $setup.FullName -Algorithm SHA256).Hash + "  $($setup.Name)"
    Write-Host "Created $setup"
}
Set-Content -LiteralPath "$folder/SHA256SUMS.txt" -Value $hashes -Encoding ascii
