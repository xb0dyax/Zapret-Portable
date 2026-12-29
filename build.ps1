param([string]$ArchiveName = 'Zapret-Portable-v1.0.4.zip', [switch]$FromDohArchive, [string]$PublicKey, [string]$FeedbackUrl, [string]$FlowsealDirectory)

$ErrorActionPreference = 'Stop'
$workspace = Split-Path -Parent $PSScriptRoot
if ($FromDohArchive -and $FlowsealDirectory) { throw 'Choose one source only.' }
if (!$FromDohArchive -and !$FlowsealDirectory) { throw 'Specify -FlowsealDirectory or -FromDohArchive.' }
$compiler = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
if ($ArchiveName -notmatch '\A[A-Za-z0-9][A-Za-z0-9._-]*\.zip\z') {
    throw 'ArchiveName must be a plain ZIP filename.'
}
$archive = Join-Path $workspace $ArchiveName
if (Test-Path -LiteralPath $archive) { throw 'Output already exists.' }
if (!$PublicKey -and $ArchiveName -notmatch '^Zapret-Portable-[0-9]{2,}(-[0-9]+)?\.zip$') {
    throw 'Release builds require -PublicKey. For a test build, use a numbered Zapret-Portable-NN.zip.'
}
$licenses = [ordered]@{'Zapret-Portable.txt' = (Join-Path $PSScriptRoot 'LICENSE')}
foreach ($license in (Get-ChildItem (Join-Path $PSScriptRoot 'licenses') -Filter '*.txt' -File)) {
    $licenses.Add($license.Name,$license.FullName)
}
$stageName = '.portable-build-' + [Guid]::NewGuid().ToString('N')
$stage = Join-Path $PSScriptRoot $stageName
$payload = Join-Path $stage 'flowseal'
. (Join-Path $PSScriptRoot 'required-files.ps1')
$required = Join-Path $stage 'required-files.txt'
function New-PortableLauncher([string]$stage,[string[]]$paths) {
    $exe = Join-Path $stage 'ZapretPortable.exe'
    $iconTool = Join-Path $stage 'Artwork.exe'
    $icon = Join-Path $stage 'Zapret.ico'
    $inventory = Join-Path $stage 'package-files.txt'
    $files = @('ZapretPortable.exe') + @($paths | ForEach-Object { 'flowseal/' + $_ }) + @($licenses.Keys | ForEach-Object { 'licenses/' + $_ })
    [IO.File]::WriteAllLines($inventory,[string[]]$files)
    $manifest = Join-Path $PSScriptRoot 'launcher.manifest'
    $sources = 'Program.cs', 'Session.cs', 'Usage.cs', 'Assistant.cs', 'WindowTheme.cs', 'Dashboard.cs', 'Ranking.cs', 'EngineRun.cs', 'AutoPreset.cs', 'GameProfiles.cs', 'ExternalFlowseal.cs',
        'PortableWinDivert.cs', 'LogonStartup.cs', 'PresetChoice.cs', 'NetworkDiagnostics.cs', 'PingDiagnostics.cs','Updates.cs','ReleasePackage.cs',
        'PresetAudit.cs', 'NamedProfiles.cs', 'RobloxCdnDns.cs', 'RobloxDnsAlternative.cs', 'DnsNetworkSwitch.cs', 'LocalDoh.cs', 'DnsRecovery.cs', 'DnsProviders.cs' |
        ForEach-Object { Join-Path (Join-Path $PSScriptRoot 'src') $_ }
    $sources += Join-Path $PSScriptRoot 'src\Feedback.cs'
    $recovery = Join-Path $stage 'DnsRestore.exe'
    $buildInfo = Join-Path $stage 'CopyNumber.cs'
    $validatedKey = $null
    $endpoint = Join-Path $stage 'feedback-url.txt'
    $restoreSources = 'DnsNetworkSwitch.cs', 'DnsRecovery.cs', 'DnsProviders.cs' | ForEach-Object { Join-Path (Join-Path $PSScriptRoot 'src') $_ }
    try {
        $extra = @()
        if ($FeedbackUrl) {
            if ($FeedbackUrl -cnotmatch '\Ahttps://[a-z0-9][a-z0-9.-]+\.[a-z]{2,}/feedback\z') { throw 'Expected https://your.host/feedback' }
            [IO.File]::WriteAllText($endpoint,$FeedbackUrl)
            $extra += "/resource:$endpoint,feedback-url.txt"
        }
        if ($PublicKey) {
            $pub = [IO.File]::ReadAllText((Resolve-Path -LiteralPath $PublicKey).Path).Trim()
            if ($pub -cnotmatch '^<RSAKeyValue><Modulus>[a-zA-Z0-9+/=]{512,}</Modulus><Exponent>AQAB</Exponent></RSAKeyValue>$') { throw 'Expected RSA public key only.' }
            $validatedKey = Join-Path $stage 'release-key.xml'
            [IO.File]::WriteAllText($validatedKey, $pub)
            $extra += "/resource:$validatedKey,release-key.xml"
        }
        & $compiler /nologo /nowarn:0649 /target:exe /codepage:65001 "/out:$iconTool" /reference:System.Drawing.dll /reference:System.Windows.Forms.dll (Join-Path $PSScriptRoot 'src\IconBuilder.cs') (Join-Path $PSScriptRoot 'src\WindowTheme.cs')
        if ($LASTEXITCODE) { throw 'Icon compilation failed.' }
        & $iconTool $icon
        if ($LASTEXITCODE) { throw 'Icon generation failed.' }
        if ($ArchiveName -match '^(?:Flowseal|Zapret)-Portable-([0-9]{2,}(?:-[0-9]+)?)\.zip$') {
            [IO.File]::WriteAllText($buildInfo, ('[assembly: System.Reflection.AssemblyConfiguration("' + $Matches[1] + '")]'))
            $sources += $buildInfo
        }
        & $compiler /nologo /target:winexe /platform:x64 /optimize+ /codepage:65001 /define:RECOVERY "/out:$recovery" "/win32manifest:$manifest" $restoreSources
        if ($LASTEXITCODE -ne 0) { throw 'DNS recovery build failed.' }
        & $compiler /nologo "/resource:$recovery,DnsRestore.exe" "/resource:$required,required-files.txt" "/resource:$inventory,package-files.txt" @extra "/win32icon:$icon" /target:winexe /platform:x64 /optimize+ /codepage:65001 "/out:$exe" "/win32manifest:$manifest" /reference:System.IO.Compression.dll /reference:System.Windows.Forms.dll /reference:System.Drawing.dll /reference:System.ServiceProcess.dll /reference:System.Xml.Linq.dll /reference:System.Web.Extensions.dll $sources
    } finally {
        if ($validatedKey) { Remove-Item -LiteralPath $validatedKey -ErrorAction SilentlyContinue }
        Remove-Item -LiteralPath $recovery,$required,$buildInfo,$iconTool,$icon,$inventory,$endpoint -ErrorAction SilentlyContinue
    }
    if ($LASTEXITCODE -ne 0) {
        throw "C# compilation failed ($LASTEXITCODE)."
    }
}

if ($FromDohArchive) {
    $base = Join-Path $workspace 'Flowseal-Portable-v1.0.7-doh.zip'
    if ((Get-FileHash -LiteralPath $base).Hash -ne '39F06FDE6194BC90470981733AC6BD00C9E776678D105AB0ADADA4600A162973') {
        throw 'Expected the tested v1.0.7-doh archive.'
    }
    Add-Type -AssemblyName System.IO.Compression.FileSystem
    New-Item -ItemType Directory -Path $stage | Out-Null
    $exe = Join-Path $stage 'ZapretPortable.exe'
    $candidate = Join-Path $stage 'release.zip'
    try {
        $inputZip = [IO.Compression.ZipFile]::OpenRead($base)
        try {
            $paths = $inputZip.Entries.FullName -like 'flowseal/*' -replace '^flowseal/', ''
            Write-RequiredFiles $paths $required
        } finally { $inputZip.Dispose() }
        New-PortableLauncher $stage $paths
        Copy-Item -LiteralPath $base -Destination $candidate
        $zip = [IO.Compression.ZipFile]::Open($candidate, [IO.Compression.ZipArchiveMode]::Update)
        try {
            $zip.GetEntry('FlowsealPortable.exe').Delete()
            [IO.Compression.ZipFileExtensions]::CreateEntryFromFile($zip, $exe, 'ZapretPortable.exe') | Out-Null
            foreach ($name in $licenses.Keys) {
                [IO.Compression.ZipFileExtensions]::CreateEntryFromFile($zip, $licenses[$name], ('licenses/' + $name)) | Out-Null
            }
        } finally { $zip.Dispose() }
        [IO.File]::Move($candidate, $archive)
        Get-Item -LiteralPath $archive
    } finally {
        Remove-Item -LiteralPath $exe,$candidate -ErrorAction SilentlyContinue
        [IO.Directory]::Delete($stage)
    }
    return
}

. (Join-Path $PSScriptRoot 'flowseal-files.ps1')
$files = Read-FlowsealFiles $FlowsealDirectory
New-Item -ItemType Directory -Path $payload | Out-Null
try {
    $paths = [string[]]$files.Keys
    foreach ($name in $paths) {
        $path = Join-Path $payload $name
        [IO.Directory]::CreateDirectory([IO.Path]::GetDirectoryName($path)) | Out-Null
        [IO.File]::WriteAllBytes($path,$files[$name])
    }
    Write-RequiredFiles $paths $required
    New-PortableLauncher $stage $paths
    $noticeDir = New-Item -ItemType Directory -Path (Join-Path $stage 'licenses')
    foreach ($name in $licenses.Keys) {
        Copy-Item -LiteralPath $licenses[$name] -Destination (Join-Path $noticeDir.FullName $name)
    }

    Add-Type -AssemblyName System.IO.Compression.FileSystem
    [IO.Compression.ZipFile]::CreateFromDirectory($stage,$archive)
    Get-Item -LiteralPath $archive
}
finally {
    $resolved = (Resolve-Path -LiteralPath $stage).Path
    if ($resolved -eq (Join-Path (Resolve-Path -LiteralPath $PSScriptRoot).Path $stageName) -and
        -not ((Get-Item -LiteralPath $resolved -Force).Attributes -band [IO.FileAttributes]::ReparsePoint)) {
        Remove-Item -LiteralPath $resolved -Recurse -Force
    }
}
