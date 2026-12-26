# Build a portable source plugin. Run from any directory, with the editor closed.
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.IO.Compression.FileSystem
$root = Split-Path -Parent $PSScriptRoot
$plugin = Join-Path $root 'Plugins/PlanarReflections'
$out = Join-Path $root 'Output'
New-Item -ItemType Directory -Force -Path $out | Out-Null
$package = Join-Path $out 'PlanarReflections.zip'

$files = @('PlanarReflections.flaxproj', 'README.md', 'LICENSE', '.gitignore') |
    ForEach-Object { Get-Item -LiteralPath (Join-Path $plugin $_) -Force }
$files += Get-ChildItem -LiteralPath (Join-Path $plugin 'Source') -Recurse -File |
    Where-Object { $_.Extension -in '.cs', '.shader' -and $_.Name -notlike '*.Gen.cs' -and
        $_.FullName -notmatch '[\\/](obj|bin)[\\/]' }
$files += Get-ChildItem -LiteralPath (Join-Path $plugin 'Content') -Recurse -File -Filter '*.flax'
if (!($files.Name -contains 'PlanarSurface.flax')) { throw 'Missing mirror shader asset.' }

$temp = Join-Path $out ([IO.Path]::GetRandomFileName())
$zip = [IO.Compression.ZipFile]::Open($temp, [IO.Compression.ZipArchiveMode]::Create)
try {
    foreach ($file in $files) {
        $name = 'PlanarReflections/' + $file.FullName.Substring($plugin.Length + 1).Replace('\','/')
        [IO.Compression.ZipFileExtensions]::CreateEntryFromFile($zip, $file.FullName, $name) | Out-Null
    }
}
finally {
    $zip.Dispose()
}
Move-Item -LiteralPath $temp -Destination $package -Force
Get-Item -LiteralPath $package
