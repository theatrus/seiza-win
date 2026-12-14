[CmdletBinding()]
param([switch]$UseExistingPublish)

$ErrorActionPreference = "Stop"
$root = (Resolve-Path (Join-Path $PSScriptRoot "..")).Path
$publish = Join-Path $root "artifacts\publish\win-x64"
if (-not $UseExistingPublish) {
    $installer = Join-Path $root "packaging\windows\Seiza.App.wixproj"
    & dotnet build $installer -c Release -t:PublishSeizaApp
    if ($LASTEXITCODE -ne 0) { throw "Portable publish failed ($LASTEXITCODE)." }
}

$required = @("Seiza.App.exe", "coreclr.dll", "seiza_cabi.dll", "seiza_platform.dll", "seiza-build-info.json", "LICENSE")
foreach ($file in $required) {
    if (-not (Test-Path -LiteralPath (Join-Path $publish $file) -PathType Leaf)) {
        throw "Portable build is missing '$file' in '$publish'."
    }
}

Add-Type -AssemblyName System.IO.Compression, System.IO.Compression.FileSystem
$dist = Join-Path $root "dist"
New-Item -ItemType Directory -Path $dist -Force | Out-Null
$name = "seiza-analysis-portable-win-x64-$(Get-Date -Format 'yyyyMMdd-HHmmssfff').zip"
$output = Join-Path $dist $name
$staging = Join-Path $dist (".portable-{0}.tmp" -f [guid]::NewGuid())
try {
    $level = [IO.Compression.CompressionLevel]::Fastest
    [IO.Compression.ZipFile]::CreateFromDirectory($publish, $staging, $level, $false)
    $archive = [IO.Compression.ZipFile]::Open($staging, [IO.Compression.ZipArchiveMode]::Update)
    try {
        [IO.Compression.ZipFileExtensions]::CreateEntryFromFile(
            $archive, (Join-Path $root "rust\seiza-analysis\UPSTREAM.md"), "ANALYSIS-PATCH.md", $level
        ) | Out-Null
        [IO.Compression.ZipFileExtensions]::CreateEntryFromFile(
            $archive, (Join-Path $root "docs\ANALYSIS-PORTABLE.txt"), "README-PORTABLE.txt", $level
        ) | Out-Null
    }
    finally { $archive.Dispose() }
    $hash = (Get-FileHash -LiteralPath $staging -Algorithm SHA256).Hash.ToLowerInvariant()
    Move-Item -LiteralPath $staging -Destination $output
    "$hash  $name" | Set-Content -LiteralPath "$output.sha256" -Encoding ascii
}
finally {
    if (Test-Path -LiteralPath $staging) { Remove-Item -LiteralPath $staging }
}
Write-Output "Portable build: $output"
