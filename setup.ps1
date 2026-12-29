# Run only on a trusted ZIP produced by build.ps1.
param([Parameter(Mandatory)][string]$Archive, [string]$Compiler)
$ErrorActionPreference = 'Stop'
if (!$Compiler) { $Compiler = Join-Path (Split-Path $PSScriptRoot) '.tools\inno\ISCC.exe' }
$zip = Get-Item -LiteralPath $Archive
if ($zip.Name -cnotmatch '^Zapret-Portable-(?:v\d+\.\d+\.\d+|\d{2,}(?:-\d+)?)\.zip$') { throw 'Unexpected package name.' }
$stage = Join-Path $PSScriptRoot ('.setup-' + [Guid]::NewGuid().ToString('N'))
[IO.Directory]::CreateDirectory($stage) | Out-Null
try {
    $payload = Join-Path $stage 'payload'
    [IO.Compression.ZipFile]::ExtractToDirectory($zip.FullName,$payload)
    $version = [Version][Diagnostics.FileVersionInfo]::GetVersionInfo((Join-Path $payload 'ZapretPortable.exe')).FileVersion
    $v = $version.ToString(3)
    if ($zip.Name.Contains('-v') -and $zip.Name -cne "Zapret-Portable-v$v.zip") { throw 'Version mismatch.' }
    $baseName = "Zapret-Portable-Setup-$v"
    if (!$zip.Name.Contains('-v')) { $baseName = $zip.BaseName + '-Setup' }
    $output = Join-Path $zip.DirectoryName "$baseName.exe"
    if (Test-Path -LiteralPath $output) { throw 'Setup already exists. Use a separate directory for each test copy.' }
    # Keep the build tools and artwork outside the files installed on the user's PC.
    $csc = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
    $art = Join-Path $stage 'Artwork.exe'
    & $csc /nologo /nowarn:0649 /target:exe /codepage:65001 "/out:$art" /reference:System.Drawing.dll /reference:System.Windows.Forms.dll (Join-Path $PSScriptRoot 'src\IconBuilder.cs') (Join-Path $PSScriptRoot 'src\WindowTheme.cs')
    if ($LASTEXITCODE -ne 0) { throw 'Icon compilation failed.' }
    & $art (Join-Path $stage 'Setup.ico') --setup
    if ($LASTEXITCODE -ne 0) { throw 'Setup artwork generation failed.' }
    & $Compiler '/Qp' "/DPayload=$payload" "/DArtwork=$stage" "/DOutput=$($zip.DirectoryName)" "/DBaseName=$baseName" "/DAppSemver=$v" (Join-Path $PSScriptRoot 'setup.iss')
    if ($LASTEXITCODE -ne 0) { throw 'Setup compilation failed.' }
    Get-Item -LiteralPath $output
} finally {
    $resolved = (Resolve-Path -LiteralPath $stage).Path
    if ($resolved -eq $stage -and (Split-Path $resolved) -eq $PSScriptRoot -and (Split-Path $resolved -Leaf) -match '^\.setup-[0-9a-f]{32}$' -and
        !((Get-Item -LiteralPath $resolved -Force).Attributes -band [IO.FileAttributes]::ReparsePoint)) {
        Remove-Item -LiteralPath $resolved -Recurse -Force
    }
}
