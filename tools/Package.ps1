#requires -Version 7.0
param([Parameter(Mandatory)][string]$Sdk, [switch]$Installer)
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$props = [xml](Get-Content "$root/Directory.Build.props" -Raw)
$version = $props.Project.PropertyGroup.Version
$name = "Cove-$version-win-x64"
$folder = Join-Path $root ('.local/releases/' + (Get-Date -Format 'yyyyMMdd-HHmmss-fff'))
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
# Never reuse a developer/test build compiled with a local CodeView path.
$obj = Join-Path $root ('.local/package-obj/' + (Split-Path $folder -Leaf))
& $Sdk publish "$root/src/Cove.csproj" -c Release --self-contained true -o $app -p:RestoreLockedMode=true -p:DebugType=None -p:DebugSymbols=false "-p:IntermediateOutputPath=$obj/"
if ($LASTEXITCODE -ne 0) { throw 'Self-contained publish failed.' }
$product = (Get-Item "$app/Cove.exe").VersionInfo.ProductVersion
if ($product.Split('+')[0] -ne $version) { throw 'Unexpected version in the published executable.' }
$pe = [System.Reflection.PortableExecutable.PEReader]::new([IO.File]::OpenRead("$app/Cove.dll"))
try {
    foreach ($entry in $pe.ReadDebugDirectory()) {
        if ($entry.Type -in 'CodeView','EmbeddedPortablePdb') { throw 'Debug data found in the packaged Cove.dll.' }
    }
} finally { $pe.Dispose() }

# Only the new publish output, the public docs and runtime notices are packaged.
# Never copy a checkout, preview screenshots, or a previous user's settings.
Copy-Item -LiteralPath "$root/README.md","$root/CHANGELOG.md" -Destination $app
$null = New-Item -Type Directory -Path "$app/docs"
Get-ChildItem -LiteralPath "$root/docs" -Filter '*.md' -File | Copy-Item -Destination "$app/docs"
$null = New-Item -Type Directory -Path "$app/docs/assets"
Copy-Item -LiteralPath "$root/docs/assets/cove-desktop.png" -Destination "$app/docs/assets"
$nuget = (Get-Content "$root/src/obj/project.assets.json" -Raw | ConvertFrom-Json -AsHashtable).packageFolders.Keys
$frameworks = (Get-Content "$app/Cove.runtimeconfig.json" -Raw | ConvertFrom-Json).runtimeOptions.includedFrameworks
foreach ($fx in $frameworks) {
    $relative = $fx.name.ToLowerInvariant() + '.runtime.win-x64/' + $fx.version
    $pack = $nuget | ForEach-Object { Join-Path $_ $relative } | Where-Object { Test-Path -LiteralPath $_ } | Select-Object -First 1
    if (-not $pack) { throw "Missing runtime notices for $relative." }
    $dest = Join-Path $app "notices/$($fx.name)"
    $null = New-Item -Type Directory -Path $dest
    Get-ChildItem -LiteralPath $pack -File | Where-Object { $_.Name -match '^(LICENSE|THIRD-PARTY-NOTICES)(\.txt)?$' } |
        Copy-Item -Destination $dest
    if (-not (Get-ChildItem -LiteralPath $dest -Filter 'LICENSE*')) { throw "Missing license for $relative." }
}

[IO.Compression.ZipFile]::CreateFromDirectory($app,$zip,[IO.Compression.CompressionLevel]::Optimal,$true)
$sum = (Get-FileHash -LiteralPath $zip -Algorithm SHA256).Hash
Set-Content -LiteralPath "$zip.sha256" -Value "$sum  $name.zip" -Encoding ascii
$extracted = Join-Path $folder 'verify'
[IO.Compression.ZipFile]::ExtractToDirectory($zip,$extracted)
$exe = Join-Path $extracted "$name/Cove.exe"
$check = Start-Process -FilePath $exe -WorkingDirectory $extracted -WindowStyle Hidden -ArgumentList '--test' -Wait -PassThru
if ($check.ExitCode -ne 0) { throw 'Packaged self-test failed.' }
Write-Host "Verified $zip"
Write-Host "Build $product, SHA256 $sum"
$hashes = @("$sum  $name.zip")
if ($Installer) {
    $setupName = "Cove-Setup-$version-win-x64"
    & $compiler /Qp "/DCoveSource=$app" "/DCoveVersion=$version" "/O$folder" "/F$setupName" "$root/tools/Cove.iss"
    if ($LASTEXITCODE) { throw 'Installer compilation failed.' }
    $setup = Get-Item -LiteralPath "$folder/$setupName.exe"
    $hashes += (Get-FileHash -LiteralPath $setup.FullName -Algorithm SHA256).Hash + "  $($setup.Name)"
    Write-Host "Created $setup"
}
Set-Content -LiteralPath "$folder/SHA256SUMS.txt" -Value $hashes -Encoding ascii
