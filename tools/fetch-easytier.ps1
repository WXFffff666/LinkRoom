# Fetch an official release. No administrator access or changes to global toolchains.
[CmdletBinding()] param(
    [string]$Version = 'v2.7.2',
    [string]$OutputDir = 'src\LinkRoom.Core\Assets\easytier',
    [string]$ArchiveSha256
)
$ErrorActionPreference = 'Stop'
$ProgressPreference = 'SilentlyContinue'
if ($Version -notmatch '^v[0-9]+\.[0-9]+\.[0-9]+$') { throw 'Invalid release tag.' }
if (!$ArchiveSha256 -and $Version -eq 'v2.7.2') {
    $ArchiveSha256 = 'db80fa6721df18cd2a11df9a9ee5061fc39d6ce2ffca005f213eb2b5d9c8bc95'
}
if ($ArchiveSha256 -notmatch '^[a-fA-F0-9]{64}$') { throw 'Supply a verified upstream archive SHA256 for this version.' }
$root = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..'))
$target = [IO.Path]::GetFullPath((Join-Path $root $OutputDir))
if (!$target.StartsWith($root + [IO.Path]::DirectorySeparatorChar,[StringComparison]::OrdinalIgnoreCase)) {throw 'Target must be inside the repository.'}
$temp = Join-Path ([IO.Path]::GetTempPath()) ('linkroom-fetch-' + [guid]::NewGuid().ToString('N'))
[void](New-Item -ItemType Directory -Path $temp)
try {
    $zip = Join-Path $temp 'upstream.zip'
    $name = "easytier-windows-x86_64-$Version.zip"
    Invoke-WebRequest -UseBasicParsing -Uri "https://github.com/EasyTier/EasyTier/releases/download/$Version/$name" -OutFile $zip
    if ((Get-FileHash $zip -Algorithm SHA256).Hash -ne $ArchiveSha256) {throw 'Archive checksum mismatch; files have not been installed.'}
    Add-Type -AssemblyName System.IO.Compression.FileSystem
    $pkg = [IO.Compression.ZipFile]::OpenRead($zip)
    try {
        $files = @('easytier-core.exe','easytier-cli.exe','easytier-web.exe','easytier-web-embed.exe','wintun.dll','WinDivert64.sys')
        foreach ($f in $files) {
            $entry = @($pkg.Entries | Where-Object { $_.Name -ceq $f })
            if ($entry.Count -ne 1 -or $entry[0].Length -le 0) {throw "Missing or ambiguous upstream file: $f"}
            [IO.Compression.ZipFileExtensions]::ExtractToFile($entry[0], (Join-Path $temp $f))
        }
        [void](New-Item -Type Directory -Force -Path $target)
        foreach ($f in $files) { Copy-Item -LiteralPath (Join-Path $temp $f) -Destination (Join-Path $target $f) -Force }
    } finally { $pkg.Dispose() }
    Write-Output "Verified $Version, installed $($files.Count) files."
} finally {
    $safe = [IO.Path]::GetFullPath($temp)
    if ([IO.Path]::GetDirectoryName($safe).TrimEnd('\') -eq [IO.Path]::GetTempPath().TrimEnd('\') -and [IO.Path]::GetFileName($safe) -match '^linkroom-fetch-[a-f0-9]{32}$') { Remove-Item -LiteralPath $safe -Recurse -Force }
}
