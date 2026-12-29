#requires -Version 7.5
# Internal driver. Run tests/smoke.ps1 -UpdatePair to prepare isolated sources.
param([Parameter(Mandatory)][string]$Stage,[Parameter(Mandatory)][string[]]$Sources,[string]$FlowsealDirectory)
$ErrorActionPreference='Stop'
if ((Split-Path $Stage) -ne $PSScriptRoot -or (Split-Path $Stage -Leaf) -notmatch '^offline-[a-f0-9]{32}$') { throw 'Expected a fresh smoke directory' }
$app=Split-Path $PSScriptRoot
$id=[guid]::NewGuid().ToString('N')
$live=Join-Path $Stage 'тест обновления (x) & 1'
$log=Join-Path $Stage 'result.log'
$keyDir=Join-Path ([IO.Path]::GetTempPath()) "zapret-test-$id"
$sign=Join-Path $app 'sign.ps1'
# Only the disposable signer in this script's scope gets the synthetic password.
$testSecret=ConvertTo-SecureString ([Convert]::ToBase64String([Security.Cryptography.RandomNumberGenerator]::GetBytes(32))) -AsPlainText -Force
function Read-Host([string]$Prompt,[switch]$AsSecureString) {
    if (!$AsSecureString) {throw 'Unexpected input'}
    return $testSecret.Copy()
}
function Edit-Fixture($name,$old,$new) {
    $file=Join-Path $Stage $name
    $s=[IO.File]::ReadAllText($file)
    if (!$s.Contains($old)) {throw "Missing test seam in $name"}
    [IO.File]::WriteAllText($file,$s.Replace($old,$new))
}
try {
    & $sign -Create -KeyDirectory $keyDir
    $pub=Join-Path $keyDir 'release-key.xml'
    $inventory=Join-Path $Stage 'package-files.txt'
    $endpoint=Join-Path $Stage 'feedback-url.txt'
    [IO.File]::WriteAllText($endpoint,'https://offline.invalid/feedback')
    $base=Join-Path $Stage 'payload'
    [IO.Directory]::CreateDirectory((Join-Path $base 'flowseal')) | Out-Null
    if ($FlowsealDirectory) {
        . (Join-Path $app 'flowseal-files.ps1')
        $payload=Read-FlowsealFiles $FlowsealDirectory
        foreach ($name in $payload.Keys) {
            $file=Join-Path $base 'flowseal' $name
            [IO.Directory]::CreateDirectory((Split-Path $file)) | Out-Null
            [IO.File]::WriteAllBytes($file,$payload[$name])
        }
    } else {
        $baseZip=Join-Path (Split-Path $app) 'Flowseal-Portable-v1.0.7-doh.zip'
        if ((Get-FileHash $baseZip).Hash -ne '39F06FDE6194BC90470981733AC6BD00C9E776678D105AB0ADADA4600A162973') {throw 'Unexpected fixture'}
        $archive=[IO.Compression.ZipFile]::OpenRead($baseZip)
        try {
            foreach ($entry in $archive.Entries) {
                if ($entry.FullName -notlike 'flowseal/*') {continue}
                $file=Join-Path $base $entry.FullName
                [IO.Directory]::CreateDirectory((Split-Path $file)) | Out-Null
                [IO.Compression.ZipFileExtensions]::ExtractToFile($entry,$file)
            }
        } finally { $archive.Dispose() }
    }
    Copy-Item -LiteralPath (Join-Path $app 'licenses') -Destination $base -Recurse
    Copy-Item -LiteralPath (Join-Path $app 'LICENSE') -Destination (Join-Path $base 'licenses\Zapret-Portable.txt')
    $paths=@('ZapretPortable.exe')+@(Get-ChildItem $base -File -Recurse | ForEach-Object {[IO.Path]::GetRelativePath($base,$_.FullName).Replace('\','/')})
    [IO.File]::WriteAllLines($inventory,[string[]]$paths)
    foreach($name in 'Program.cs','Session.cs'){Edit-Fixture $name 'Local\FlowsealPortable-' "Local\Test-$id-"}
    Edit-Fixture 'Program.cs' 'StartUpdateCheck();' 'Releases.Transport = Receive; StartUpdateCheck(); StartPair();'
    # Keep the actual task command, ownership and upgrade logic, substitute only the scheduler and identity.
    $startup=[IO.File]::ReadAllText((Join-Path $app 'src\LogonStartup.cs')).Replace('class LogonStartup','class PairStartup').Replace('LogonStartup.Digest','PairStartup.Digest')
    $startup=$startup -replace '(?s)internal static string Volume\(string executable\).*?internal static string Digest','internal static string Volume(string executable) {return "42";} internal static string Digest'
    $startup=$startup -replace '(?s)private static string CurrentUser\(\).*?private sealed class Registration','private static string CurrentUser() {return "test";} private static dynamic Scheduler() {return new PairScheduler();} private sealed class Registration'
    if ($startup.Contains('Activator.CreateInstance') -or !$startup.Contains('new PairScheduler()')){throw 'Unsafe scheduler substitution'}
    [IO.File]::WriteAllText((Join-Path $Stage 'PairStartup.cs'),$startup)
    $Sources+=Join-Path $Stage 'PairStartup.cs'
    $stub=[IO.File]::ReadAllText((Join-Path $PSScriptRoot 'Smoke.cs')).Replace('return Enabled = enabled ?? Enabled;', 'return Enabled = PairStartup.Configure(enabled,background);')
    if(!$stub.Contains('PairStartup.Configure')){throw 'Startup stub'}
    [IO.File]::WriteAllText((Join-Path $Stage 'Smoke.cs'),$stub)
    Edit-Fixture 'Program.cs' 'MessageBox.Show(error.Message, "Завершение работы Zapret Portable", MessageBoxButtons.OK, MessageBoxIcon.Warning);' 'MainWindow.TracePair("FAIL " + error); Environment.ExitCode = 3;'
    Edit-Fixture 'Program.cs' 'Application.EnableVisualStyles();' 'Application.SetUnhandledExceptionMode(UnhandledExceptionMode.ThrowException); Application.EnableVisualStyles();'
    Edit-Fixture 'Program.cs' 'Application.Run(window);' '{ Application.Run(window); MainWindow.TracePair("window closed"); }'
    Edit-Fixture 'Updates.cs' '#if !SMOKE' '#if true'
    Edit-Fixture 'Updates.cs' 'tray.ShowBalloonTip(' 'MainWindow.TracePair("notice"); //'
    Edit-Fixture 'Assistant.cs' 'int selected = -1;' 'if (title.StartsWith("Обновить до ")) return answer; int selected = -1;'
    $original=[IO.File]::ReadAllText((Join-Path $Stage 'Session.cs'))
    $compiler=Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
    foreach ($v in '0.9.9','1.0.0') {
        [IO.File]::WriteAllText((Join-Path $Stage 'Session.cs'),($original -replace 'const string Version = "[0-9.]+";',('const string Version = "'+$v+'";')))
        $zip=Join-Path $Stage "Zapret-Portable-v$v.zip"
        $exe=Join-Path $base 'ZapretPortable.exe'
        & $compiler /nologo /target:winexe /main:Program /platform:x64 /define:SMOKE /codepage:65001 "/out:$exe" "/resource:$Stage\required-files.txt,required-files.txt" "/resource:$inventory,package-files.txt" "/resource:$pub,release-key.xml" "/resource:$endpoint,feedback-url.txt" /reference:System.IO.Compression.dll /reference:System.Windows.Forms.dll /reference:System.Drawing.dll /reference:System.Xml.Linq.dll /reference:System.Web.Extensions.dll $Sources (Join-Path $Stage 'Smoke.cs') (Join-Path $PSScriptRoot 'UpdatePair.cs')
        if ($LASTEXITCODE) {throw 'Compilation failed'}
        [IO.Compression.ZipFile]::CreateFromDirectory($base,$zip)
        & $sign -Archive $zip -KeyDirectory $keyDir
        if ($v -eq '0.9.9') { [IO.Compression.ZipFile]::ExtractToDirectory($zip,$live) }
    }
    $preserve='FlowsealPortable\history-1.0.7\fixture.txt','FlowsealPortable\history-1.0.7\fixture.backup.txt','flowseal\lists\list-general-user.txt','flowseal\lists\list-exclude-user.txt'
    foreach($file in $preserve) {
        $target=Join-Path $live $file
        [IO.Directory]::CreateDirectory((Split-Path $target)) | Out-Null
        [IO.File]::WriteAllText($target,"test $file")
    }
    [IO.File]::WriteAllText((Join-Path $live 'licenses\NOTICE.txt'),'old notice')
    $launcher=Join-Path $live 'ZapretPortable.exe'
    $oldHash=(Get-FileHash $launcher).Hash
    $proc=Start-Process -FilePath $launcher -ArgumentList '--start-in-tray' -WorkingDirectory $live -WindowStyle Hidden -PassThru
    if (!$proc.WaitForExit(45000)) {throw 'Old version did not exit'}
    if ($proc.ExitCode -ne 0) {throw "Old version error $($proc.ExitCode)"}
    for($i=0;$i -lt 200;$i++){
        $trace=[IO.File]::ReadAllText($log)
        if ($trace -cmatch ' FAIL |1\.0\.0 window closed') {break}
        Start-Sleep -Milliseconds 100
    }
    if ($trace -cmatch ' FAIL ' -or $trace -notmatch '(?m)^(\d+) 1\.0\.0 window closed') {throw 'Relaunch failed'}
    $nextId=[int]$Matches[1]
    if ($nextId -eq $proc.Id) {throw 'Expected a different process'}
    $child=Get-Process -Id $nextId -ErrorAction SilentlyContinue
    if ($child -and !$child.WaitForExit(5000)){throw 'Updated process did not exit'}
    if ((Get-FileHash $launcher).Hash -eq $oldHash) {throw 'Launcher unchanged'}
    $task=Get-Content -LiteralPath (Join-Path $live 'fake-task.txt') -Raw
    if (!$task.Contains((Get-FileHash $launcher).Hash) -or $task.Contains($oldHash)) {throw 'Stale startup command'}
    'OK simulated logon task now points to new EXE hash'
    foreach($name in $paths) {
        if ((Get-FileHash -LiteralPath (Join-Path $base $name)).Hash -ne (Get-FileHash -LiteralPath (Join-Path $live $name)).Hash) {throw "Wrong bytes in $name"}
    }
    foreach($file in $preserve) { if ([IO.File]::ReadAllText((Join-Path $live $file)) -cne "test $file") {throw "Lost $file"} }
    "OK $($paths.Count) updated files verified, user lists and data preserved"
    $left=@(Get-ChildItem -LiteralPath $live -Directory -Force -Filter '.zapret-*')
    foreach($folder in $left) {
        foreach($file in (Get-ChildItem -LiteralPath $folder.FullName -File -Force)){
            "Leftover $($file.Extension) old launcher hash match: $((Get-FileHash -LiteralPath $file.FullName).Hash -eq $oldHash)"
        }
    }
    if($left.Count) {throw 'Leftover update directory'}
    'OK no leftover backup directories'
} finally {
    if(Test-Path $log){ Get-Content -LiteralPath $log }
    $testSecret.Dispose()
    if((Test-Path $keyDir) -and !((Get-Item $keyDir).Attributes -band [IO.FileAttributes]::ReparsePoint)){
        foreach($file in 'release-key.xml','zapret-release.p8'){[IO.File]::Delete((Join-Path $keyDir $file))}
        [IO.Directory]::Delete($keyDir)
    }
}
