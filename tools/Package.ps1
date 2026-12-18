# Build into an empty staging directory so previous WinUI files cannot enter the portable ZIP.
$ErrorActionPreference = 'Stop'
$project = Split-Path -Parent $PSScriptRoot
$id = Get-Date -Format 'yyyyMMdd-HHmmss-fff'
$stage = Join-Path $project ".build\portable-$id"
$out = Join-Path $project "dist\desktop-$id"
New-Item -ItemType Directory -Path $stage, $out | Out-Null
& (Join-Path $PSScriptRoot 'Build.ps1') -OutputDirectory $stage

foreach ($item in 'LICENSE', 'README.md', 'README.en.md', 'CHANGELOG.md', '使用说明.md', 'KeyHold 功能与使用指南.html') {
    Copy-Item -LiteralPath (Join-Path $project $item) -Destination $stage -Recurse
}
$examples = New-Item -ItemType Directory -Path (Join-Path $stage 'examples')
foreach ($item in 'example.json','personalized-example.json','battle.json','baauto-keys.json') {
    Copy-Item -LiteralPath (Join-Path $project "examples\$item") -Destination $examples.FullName
}
$docs = New-Item -ItemType Directory -Path (Join-Path $stage 'docs')
Copy-Item -LiteralPath (Join-Path $project 'docs\screenshots') -Destination $docs.FullName -Recurse

# Retain notices for the assemblies shipped with the application.
$assets = Get-Content -LiteralPath (Join-Path $project 'obj\project.assets.json') -Encoding UTF8 -Raw | ConvertFrom-Json
$packages = $assets.packageFolders.PSObject.Properties.Name
foreach ($entry in $assets.libraries.PSObject.Properties) {
    $name = $entry.Name.Split('/')[0]
    if (!(Test-Path -LiteralPath (Join-Path $stage "$name.dll"))) { continue }
    $license = New-Item -ItemType Directory -Path (Join-Path $stage "licenses\$name")
    foreach ($file in 'LICENSE.TXT', 'THIRD-PARTY-NOTICES.TXT') {
        $relative = Join-Path $entry.Value.path $file
        $path = $packages | ForEach-Object { Join-Path $_ $relative } |
            Where-Object { Test-Path -LiteralPath $_ } | Select-Object -First 1
        Copy-Item -LiteralPath $path -Destination $license.FullName
    }
}
foreach ($file in 'KeyHold.exe','KeyHold.exe.config','keyhold_worker.dll','System.Text.Json.dll','KeyHold 功能与使用指南.html') {
    if (!(Test-Path -LiteralPath (Join-Path $stage $file))) { throw "Missing file: $file" }
}
$size = (Get-ChildItem -LiteralPath $stage -Recurse -File | Measure-Object Length -Sum).Sum
if ($size -gt 50000000) { throw "Portable folder exceeds 50 MB ($size bytes)." }
Add-Type -AssemblyName System.IO.Compression.FileSystem
$name = 'KeyHold-desktop-win-x64.zip'
$zip = Join-Path $out $name
[IO.Compression.ZipFile]::CreateFromDirectory($stage, $zip, [IO.Compression.CompressionLevel]::Optimal, $false)
$hash = (Get-FileHash -LiteralPath $zip -Algorithm SHA256).Hash.ToLowerInvariant()
Set-Content -LiteralPath (Join-Path $out 'SHA256SUMS.txt') -Value "$hash  $name" -Encoding ASCII
Write-Output "Unpacked $size bytes, ZIP $((Get-Item -LiteralPath $zip).Length) bytes"
Write-Output $zip
