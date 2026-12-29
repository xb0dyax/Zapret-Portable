param([switch]$Benchmark,[switch]$SkipSockets,[switch]$ReleaseUi,[string]$FlowsealDirectory,[switch]$UpdatePair)
$ErrorActionPreference = 'Stop'
$app = Split-Path -Parent $PSScriptRoot
$stage = Join-Path $PSScriptRoot ('offline-' + [Guid]::NewGuid().ToString('N'))
$shots = Join-Path $app 'screenshots'
New-Item -ItemType Directory -Force -Path $stage,$shots | Out-Null
try {
    $source = foreach ($name in 'Program','Session','Usage','Assistant','WindowTheme','Dashboard','Ranking','AutoPreset','GameProfiles','Updates','ReleasePackage','Feedback',
        'NamedProfiles','NetworkDiagnostics','PresetChoice','PresetAudit','RobloxCdnDns','RobloxDnsAlternative','PingDiagnostics','LocalDoh','DnsProviders') {
        $text = [IO.File]::ReadAllText((Join-Path (Join-Path $app 'src') ($name + '.cs')))
        $text = $text.Replace('Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData)', 'AppDomain.CurrentDomain.BaseDirectory')
        $text = $text.Replace('ContextMenuStrip = trayMenu, Visible = true','ContextMenuStrip = trayMenu, Visible = false')
        if ($name -eq 'Program') {
            $text = $text.Replace('Task.Delay(attempt == 0 ? 650 : 1500, token)', 'Task.Delay(45, token)')
            $text = $text -replace 'bool history = false\)\s*\{', 'bool history = false) { if (title == "Сравнение DoH") return; if (title == "Резерв") { BackupNotice = content; return; }'
            if (!$text.Contains('BackupNotice = content')) { throw 'Backup notice substitution failed.' }
        }
        if ($name -eq 'Assistant') {
            $text = $text.Replace('int selected = -1;', 'if (title == "Выйти из Zapret Portable?") return exitAnswer; if (title == "Исправить подключение") return AnswerRepairDialog(note, answers); int selected = -1;')
            if (!$text.Contains('return AnswerRepairDialog(note, answers);')) { throw 'Repair dialog substitution failed.' }
            $text = $text.Replace('int selected = -1;', 'if (title == "Ошибка DNS") { DnsPrompts++; if (changeNetworkOnConsent) AutoPreset.TestNetwork = "changed-on-consent"; return DnsAnswer; } if (title == "Вернуть резерв") { BackupPrompts++; return BackupAnswer; } int selected = -1;')
        }
        if ($name -eq 'RobloxDnsAlternative') {
            $text = $text.Replace('Path.Combine(Environment.SystemDirectory, "curl.exe")', 'Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "OfflineCurl.exe")')
            if (!$text.Contains('OfflineCurl.exe')) { throw 'Offline transport substitution failed.' }
        }
        if ($name -eq 'RobloxCdnDns') {
            $text = $text.Replace('private RobloxCdnDns(int', 'internal RobloxCdnDns(int')
        }
        if ($name -eq 'LocalDoh') {
            $text = $text.Replace('IPAddress.Loopback, 53);','IPAddress.Loopback, 0);').Replace('udp.Client.Bind(new IPEndPoint(IPAddress.Loopback, 53));','udp.Client.Bind(TestEndpoint);')
            $text = $text -replace '(?s)private byte\[\] Exchange.*?private static int QuestionEnd', 'internal IPEndPoint TestEndpoint { get { return (IPEndPoint)tcp.LocalEndpoint; } } private byte[] Exchange(byte[] q) { return Exchange(q, provider, 0, CancellationToken.None); } private static byte[] Exchange(byte[] q, RobloxDnsAlternative.Resolver p, int timeout, CancellationToken token) { var a = q.Concat(new byte[]{192,12,0,1,0,1,0,0,0,60,0,4,1,2,3,4}).ToArray(); a[2]=129; a[3]=128; a[7]=1; return a; } private static int QuestionEnd'
            if ($text.Contains('WebRequest.Create') -or $text.Contains('Loopback, 53') -or !$text.Contains('Bind(TestEndpoint)')) { throw 'Offline relay substitution failed.' }
        }
        if ($name -eq 'PingDiagnostics') {
            $text = $text -replace '(?s)private static async Task<Sample> ServiceAsync.*?internal sealed class Summary', 'private static Task<Sample> ServiceAsync(string host, CancellationToken token) { long ms = EngineRun.Current == "general.bat" ? 45 : 28; return Task.FromResult(new Sample(4, new[]{ms,ms,ms,ms})); } internal sealed class Summary'
            $text = $text.Substring(0,$text.IndexOf('internal static async Task<string> InspectAsync')) +
                'internal static Task<string> InspectAsync(CancellationToken token, Summary summary) { summary.Add(new long[]{11,12,13}); return Task.FromResult("mock"); } }'
            if (!$text.Contains('class Summary') -or $text.Contains('new Ping(') -or $text.Contains('NetworkInterface.GetAll')) { throw 'Offline ping substitution failed.' }
        }
        if ($name -eq 'AutoPreset') {
            $text = $text -replace '(?s)internal static string NetworkKey\(\).*?private static string\[\] ReadHistory', 'internal static string TestNetwork = "offline"; internal static string NetworkKey() { return TestNetwork; } private static string[] ReadHistory'
            $text = $text.Replace('Task.Delay(350, token)', 'Task.Delay(45, token)')
        }
        if ($name -eq 'NetworkDiagnostics') {
            $text = $text.Substring(0,$text.IndexOf('ProbeReading[] readings = await Task.WhenAll')) +
                'await Task.Delay(1, token); return MainWindow.Samples(probes); } }'
        }
        $file = Join-Path $stage ($name + '.cs')
        [IO.File]::WriteAllText($file, $text)
        $file
    }
    $compiler = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
    $exe = Join-Path $stage 'Smoke.exe'
    $curl = Join-Path $stage 'OfflineCurl.exe'
    & $compiler /nologo /target:exe "/out:$curl" (Join-Path $PSScriptRoot 'OfflineCurl.cs')
    if ($LASTEXITCODE -ne 0) { throw 'Offline curl build failed.' }
    . (Join-Path $app 'required-files.ps1')
    $required = Join-Path $stage 'required-files.txt'
    Add-Type -AssemblyName System.IO.Compression.FileSystem
    $samples = Join-Path $stage 'samples'
    New-Item -ItemType Directory -Path $samples | Out-Null
    if ($FlowsealDirectory) {
        . (Join-Path $app 'flowseal-files.ps1')
        $files = Read-FlowsealFiles $FlowsealDirectory
        Write-RequiredFiles ([string[]]$files.Keys) $required
        foreach ($name in ($files.Keys -like 'general*.bat')) {
            [IO.File]::WriteAllBytes((Join-Path $samples $name),$files[$name])
        }
    } else {
        $zip = [IO.Compression.ZipFile]::OpenRead((Join-Path (Split-Path -Parent $app) 'Flowseal-Portable-v1.0.7-doh.zip'))
        try {
            Write-RequiredFiles ($zip.Entries.FullName -replace '^flowseal/', '') $required
            foreach ($entry in $zip.Entries) {
                if ($entry.FullName -match '^flowseal/general(?: \([A-Z0-9 ]+\))?\.bat$') {
                    [IO.Compression.ZipFileExtensions]::ExtractToFile($entry, (Join-Path $samples $entry.Name))
                }
            }
        } finally { $zip.Dispose() }
    }
    if ($UpdatePair) {
        & (Join-Path $PSScriptRoot 'update-pair.ps1') -Stage $stage -Sources $source -FlowsealDirectory $FlowsealDirectory
        return
    }
    & $compiler /nologo /define:SMOKE /target:exe /main:MainWindow /platform:x64 /codepage:65001 "/resource:$required,required-files.txt" "/out:$exe" /reference:System.IO.Compression.dll /reference:System.Windows.Forms.dll /reference:System.Drawing.dll /reference:System.Xml.Linq.dll /reference:System.Web.Extensions.dll $source (Join-Path $PSScriptRoot 'Smoke.cs')
    if ($LASTEXITCODE -ne 0) { throw 'Smoke build failed.' }
    if ($ReleaseUi) { & $exe $shots release-ui } elseif ($Benchmark) { & $exe bench } elseif ($SkipSockets) { & $exe $shots skipSockets } else { & $exe $shots }
    if ($LASTEXITCODE -ne 0) { throw 'Smoke checks failed.' }
} finally {
    $path = (Resolve-Path -LiteralPath $stage).Path
    if ($path -eq $stage -and (Split-Path -Parent $path) -eq $PSScriptRoot -and
        (Split-Path -Leaf $path) -match '^offline-[a-f0-9]{32}$' -and
        -not ((Get-Item -LiteralPath $path).Attributes -band [IO.FileAttributes]::ReparsePoint)) {
        Remove-Item -LiteralPath $path -Recurse -Force
    }
}
