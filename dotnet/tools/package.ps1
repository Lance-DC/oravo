# Build the release zip: dotnet/dist/Oravo-<version>-win-x64.zip
$ErrorActionPreference = 'Stop'

$root = Split-Path $PSScriptRoot -Parent
$project = Join-Path $root 'src\Oravo.Cli'
$dist = Join-Path $root 'dist'
$publish = Join-Path $dist 'publish'

# global.json, which picks the SDK, is found from the current folder.
Set-Location $root
$version = (& dotnet msbuild $project -getProperty:Version).Trim()
if ($LASTEXITCODE -ne 0 -or -not $version) { throw 'Could not read the version.' }
$framework = (& dotnet msbuild $project -getProperty:TargetFramework).Trim()
if ($LASTEXITCODE -ne 0 -or -not $framework) { throw 'Could not read the target framework.' }
$name = "Oravo-$version-win-x64"
$stage = Join-Path $dist $name
$zip = Join-Path $dist "$name.zip"

foreach ($path in $publish, $stage, $zip) {
    if (Test-Path $path) { Remove-Item $path -Recurse -Force }
}

# Fail instead of silently using packages that differ from the lock files.
$env:LOCKED_RESTORE = 'true'
& dotnet publish $project -c Release -r win-x64 --self-contained true -o $publish
if ($LASTEXITCODE -ne 0) { throw 'Publish failed.' }

# Only these are needed to run; the publish folder also holds symbols and debug libraries.
New-Item -ItemType Directory $stage | Out-Null
foreach ($file in 'Oravo.exe', 'onnxruntime.dll', 'DirectML.dll') {
    Copy-Item (Join-Path $publish $file) $stage
}
Copy-Item (Join-Path $root 'packaging\README.txt') $stage

# Oravo's own license, from the repository root.
Copy-Item (Join-Path (Split-Path $root -Parent) 'LICENSE') (Join-Path $stage 'LICENSE.txt')

# Ship the license texts of what is inside the zip.
$packages = $env:NUGET_PACKAGES
if (-not $packages) { $packages = Join-Path $env:USERPROFILE '.nuget\packages' }
$lock = Get-Content (Join-Path $project 'packages.lock.json') -Raw | ConvertFrom-Json
$locked = $lock.dependencies.$framework

function Copy-Licenses($source, $target, [string[]]$files) {
    $folder = Join-Path $stage "licenses\$target"
    New-Item -ItemType Directory $folder -Force | Out-Null
    foreach ($file in $files) { Copy-Item (Join-Path $source $file) $folder }
}

$ort = $locked.'Microsoft.ML.OnnxRuntime.DirectML'.resolved
Copy-Licenses (Join-Path $packages "microsoft.ml.onnxruntime.directml\$ort") 'onnxruntime' 'LICENSE', 'ThirdPartyNotices.txt'
$directml = $locked.'Microsoft.AI.DirectML'.resolved
Copy-Licenses (Join-Path $packages "microsoft.ai.directml\$directml") 'directml' 'LICENSE.txt', 'LICENSE-CODE.txt', 'ThirdPartyNotices.txt'
Copy-Licenses (Split-Path (Get-Command dotnet).Source -Parent) 'dotnet' 'LICENSE.txt', 'ThirdPartyNotices.txt'

Compress-Archive -Path $stage -DestinationPath $zip
$hash = (Get-FileHash $zip -Algorithm SHA256).Hash.ToLowerInvariant()
Write-Output "$zip"
Write-Output "SHA-256: $hash"
