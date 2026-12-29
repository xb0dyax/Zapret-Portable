$ErrorActionPreference = 'Stop'
$root = Join-Path $PSScriptRoot ('startup-' + [guid]::NewGuid().ToString('N'))
$dir = Join-Path $root "тест & ' (x) [2] `$abc"
[IO.Directory]::CreateDirectory($dir) | Out-Null
try {
    $source = [IO.File]::ReadAllText((Join-Path (Split-Path $PSScriptRoot) 'src\LogonStartup.cs'))
    $source = $source.Replace('internal static','public static')
    # Read-only task inspection against a fake scheduler, without querying Windows tasks.
    $source = $source.Replace('Scheduler().GetFolder(@"\")', 'FakeFolder.Instance')
    $source = $source.Replace('Application.ExecutablePath', 'FakeFolder.Executable')
    $source += @'
public class FakeFolder {
    public static string Executable;
    public static FakeFolder Instance = new FakeFolder();
    public FakeTask Task;
    public FakeTask GetTask(string name) { return Task; }
}
public class FakeTask {
    public bool Enabled = true;
    public DateTime LastRunTime = new DateTime(2026,1,1,12,30,0);
    public FakeTask Definition { get { return this; } }
    public string Data;
    public FakeItems Actions = new FakeItems();
    public FakeItems Triggers = new FakeItems();
}
public class FakeItems {
    public int Count = 1;
    public FakeItem Entry = new FakeItem();
    public FakeItem this[int index] { get { return Entry; } }
}
public class FakeItem {
    public int Type;
    public string Path, Arguments, UserId;
    public bool Enabled = true;
}
'@
    $src = Join-Path $root 'Test.cs'
    $dll = Join-Path $root 'Test.dll'
    [IO.File]::WriteAllText($src,$source)
    & "$env:WINDIR\Microsoft.NET\Framework64\v4.0.30319\csc.exe" /nologo /target:library "/out:$dll" $src
    if ($LASTEXITCODE) { throw 'Compile failed' }
    [Reflection.Assembly]::Load([IO.File]::ReadAllBytes($dll)) | Out-Null
    $exe = Join-Path $dir 'Test.exe'
    [IO.File]::WriteAllText($exe,'dummy')
    $payload = Join-Path $dir 'flowseal'
    [IO.Directory]::CreateDirectory($payload) | Out-Null
    $serial = [LogonStartup]::Volume($exe)
    $hash = [LogonStartup]::Digest($exe)
    $key = [guid]::NewGuid().ToString('N')
    $line = [LogonStartup]::Arguments($exe,$serial,$hash,$key)
    $shell = Join-Path ([Environment]::SystemDirectory) 'WindowsPowerShell\v1.0\powershell.exe'
    if (![LogonStartup]::KnownLaunch($shell,$line,$key) -or [LogonStartup]::KnownLaunch($shell,$line+'x',$key)) { throw 'Registration recognition' }
    Write-Output 'OK known registration from different path, reject modified command'
    [FakeFolder]::Executable = $exe
    $task = [FakeTask]::new()
    [FakeFolder]::Instance.Task = $task
    $task.Data = $key
    $task.Actions.Entry.Path = $shell
    $task.Actions.Entry.Arguments = $line
    $task.Triggers.Entry.Type = 9
    $task.Triggers.Entry.UserId = [Security.Principal.WindowsIdentity]::GetCurrent().User.Value
    if ([LogonStartup]::Inspect($true) -notmatch '12:30:00') { throw 'Task inspection' }
    $task.Triggers.Entry.Enabled = $false
    if ([LogonStartup]::Inspect($true) -notmatch 'Нет активного запуска') { throw 'Disabled trigger' }
    $task.Triggers.Entry.Enabled = $true
    $task.Enabled = $false
    if ([LogonStartup]::Inspect($true) -notmatch 'отключена') { throw 'Disabled task' }
    $task.Enabled = $true
    $task.Actions.Entry.Arguments = $line + 'x'
    if ([LogonStartup]::Inspect($true) -notmatch 'не распознана') { throw 'Altered action' }
    $task.Actions.Entry.Arguments = $line
    [IO.File]::WriteAllText($exe,'changed')
    if ([LogonStartup]::Inspect($true) -notmatch 'устарела') { throw 'Stale hash' }
    [IO.File]::WriteAllText($exe,'dummy')
    [FakeFolder]::Instance.Task = $null
    if ([LogonStartup]::Inspect($true) -notmatch 'отсутствует') { throw 'Missing task' }
    Write-Output 'OK read-only task check, last run, disabled trigger and task, tampered command, stale hash, missing task'
    if ($line -notmatch ' -Command "([^"]+)"$') { throw 'Malformed command line' }
    $scriptText = $Matches[1]
    # Replace scheduler, process and exit operations before running the production decision logic.
    $scriptText = $scriptText.Replace('exit','return').Replace('[void][Diagnostics.Process]::Start($i)', 'if($i.FileName -eq $exe -and $i.Arguments -eq ''--start-in-tray''){return ''launch''}')
    $scriptText = $scriptText.Replace('$s=New-Object -ComObject Schedule.Service;$s.Connect();$f=$s.GetFolder(''\'');','')
    $scriptText = $scriptText.Replace('$f.GetTask($n).Definition.Data','$registered').Replace('$f.DeleteTask($n,0)','return ''removed''')
    if ($scriptText -match 'Schedule.Service|DeleteTask|::Start\(') { throw 'Unsafe test substitution' }
    function Assert-StartupResult($code,$expected,$label) {
        $actual = & ([scriptblock]::Create($code))
        if ($actual -ne $expected) { throw "$label failed ($actual)" }
        Write-Output "OK $label"
    }
    $registered = $key
    Assert-StartupResult $scriptText 'launch' 'intact launch with special characters'
    [IO.File]::WriteAllText($exe,'changed')
    Assert-StartupResult $scriptText $null 'changed executable'
    [IO.File]::WriteAllText($exe,'dummy')
    [IO.Directory]::Delete($payload)
    Assert-StartupResult $scriptText 'removed' 'missing payload'
    [IO.File]::Delete($exe)
    Assert-StartupResult $scriptText 'removed' 'missing executable'
    [IO.Directory]::Delete($dir)
    Assert-StartupResult $scriptText 'removed' 'missing directory'
    Assert-StartupResult ($scriptText.Replace('$d.IsReady','$false')) $null 'offline drive'
    Assert-StartupResult ($scriptText.Replace('$d.SerialNumber','99999999999')) $null 'other volume'
    $registered = 'different'
    Assert-StartupResult $scriptText $null 'replacement registration'
} finally {
    if ((Split-Path $root -Parent) -eq $PSScriptRoot -and (Split-Path $root -Leaf) -match '^startup-[0-9a-f]{32}$') {
        Remove-Item -LiteralPath $root -Recurse -Force
    }
}
