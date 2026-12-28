# Run only on a trusted ZIP produced by build.ps1.
param([Parameter(Mandatory)][string]$Archive, [string]$Compiler)
$ErrorActionPreference = 'Stop'
if (!$Compiler) { $Compiler = Join-Path (Split-Path $PSScriptRoot) '.tools\inno\ISCC.exe' }
$zip = Get-Item -LiteralPath $Archive
if ($zip.Name -cnotmatch '^Zapret-Portable-(?:v\d+\.\d+\.\d+|\d{2,}(?:-\d+)?)\.zip$') { throw 'Unexpected package name.' }
$output = Join-Path $zip.DirectoryName ($zip.BaseName + '-Setup.exe')
if (Test-Path -LiteralPath $output) { throw 'Setup already exists.' }
$stage = Join-Path $PSScriptRoot ('.setup-' + [Guid]::NewGuid().ToString('N'))
[IO.Directory]::CreateDirectory($stage) | Out-Null
try {
    [IO.Compression.ZipFile]::ExtractToDirectory($zip.FullName,$stage)
    $version = [Version][Diagnostics.FileVersionInfo]::GetVersionInfo((Join-Path $stage 'ZapretPortable.exe')).FileVersion
    $v = $version.ToString(3)
    if ($zip.Name.Contains('-v') -and $zip.Name -cne "Zapret-Portable-v$v.zip") { throw 'Version mismatch.' }
    & $Compiler '/Qp' "/DPayload=$stage" "/DOutput=$($zip.DirectoryName)" "/DBaseName=$($zip.BaseName)" "/DAppSemver=$v" (Join-Path $PSScriptRoot 'setup.iss')
    if ($LASTEXITCODE -ne 0) { throw 'Setup compilation failed.' }
    Get-Item -LiteralPath $output
} finally {
    $resolved = (Resolve-Path -LiteralPath $stage).Path
    if ($resolved -eq $stage -and (Split-Path $resolved) -eq $PSScriptRoot -and (Split-Path $resolved -Leaf) -match '^\.setup-[0-9a-f]{32}$' -and
        !((Get-Item -LiteralPath $resolved -Force).Attributes -band [IO.FileAttributes]::ReparsePoint)) {
        Remove-Item -LiteralPath $resolved -Recurse -Force
    }
}
