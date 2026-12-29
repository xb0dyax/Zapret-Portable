$ErrorActionPreference = 'Stop'
$app = Split-Path -Parent $PSScriptRoot
$stage = Join-Path $PSScriptRoot ('recovery-' + [Guid]::NewGuid().ToString('N'))
$dir = Join-Path $stage 'portable'
New-Item -ItemType Directory -Path $dir | Out-Null
try {
    $dns = [IO.File]::ReadAllText((Join-Path $app 'src\DnsNetworkSwitch.cs'))
    $task = [IO.File]::ReadAllText((Join-Path $app 'src\DnsRecovery.cs'))
    $task = $task -replace '(?s)internal static readonly string Root = .*?;','internal static readonly string Root = AppDomain.CurrentDomain.BaseDirectory;'
    $task = $task -replace '(?s)private static dynamic Scheduler.*?private static FileSystemWatcher files;','private static FileSystemWatcher files; internal static Process guard;'
    $task = $task.Replace('#endif','').Replace('#else','').Replace('Scheduler().GetFolder(@"\").DeleteTask(TaskName(key), 0);','File.WriteAllText(Path.Combine(Root, "done"), key);')
    $task = $task -replace '(?s)    \[DllImport\("kernel32.dll", CharSet.*?    private static int Main', '    private static void CleanupAfterCrash(string key) { File.WriteAllText(Path.Combine(Root,"queued"), key); } private static int Main'
    $task = $task.Replace('private static void Finish','internal static void Finish')
    if ($task.Contains('MoveFileEx')) { throw 'Real reboot deletion forbidden' }
    $dns = $dns -replace '(?s)    \[DllImport.*?    private readonly Guid adapter;', '    private static bool DnsFlushResolverCache() { return true; } private readonly Guid adapter;'
    $dns = $dns -replace '(?s)    internal static bool RequiresShutdown.*?    internal static void EndSession', '    internal static void EndSession'
    $dns = $dns -replace '(?s)    private static NetworkInterface ActiveAdapter.*?    internal bool Restore\(', '    internal bool Restore('
    $dns = $dns -replace '(?s)    internal bool Restore\(.*?    private bool RestoreCore\(', '    private bool RestoreCore('
    $dns = $dns -replace '(?s)    internal void Confirm\(.*?    private Configuration ReadCurrent', '    private Configuration ReadCurrent'
    $dns = $dns.Replace('#if !RECOVERY','').Replace('#endif','').Replace('#else','').Replace('    private static LocalDoh relay;', '').Replace('if (relay != null) relay.Dispose();','').Replace('relay = null;', '')
    $dns = $dns.Substring(0,$dns.IndexOf('    private static string ReadConfiguredDns')) + @"
    private static string AdapterFile { get { return Path.Combine(DnsRecovery.Root, "fake"); } }
    private static string Normalize(string s) { return s; }
    private static string ReadConfiguredDns(Guid id) { return File.ReadAllLines(AdapterFile)[0]; }
    private static Configuration ReadDohConfiguration(Guid id) {
        string[] lines = File.ReadAllLines(AdapterFile);
        return new Configuration(lines[0], lines.Skip(1).Select(DohSettings.Parse).ToArray());
    }
    private static void SetStatic(Guid id, string s) { File.WriteAllLines(AdapterFile, new[]{s}); }
    private static void ResetAutomatic(Guid id) { SetStatic(id, ""); }
    private static void SetDohConfiguration(Guid id, Configuration c) {
        File.WriteAllLines(AdapterFile, new[]{c.Servers}.Concat(c.Doh.Select(x => x.Serialize())));
    }
    public static void Main(string[] args) {
        if(args[0]=="observe"){
            var signal = new ManualResetEvent(false);
            DnsRecovery.guard = Process.GetCurrentProcess();
            if(!DnsRecovery.Watch(() => signal.Set())) throw new Exception("Subscription failed");
            signal.Reset();
            var folder = Path.Combine(DnsRecovery.Root, "observed");
            Directory.CreateDirectory(folder);
            Directory.Delete(folder);
            if(!signal.WaitOne(3000)) throw new Exception("Deletion not detected");
            Console.WriteLine("OK directory deletion notification");
            return;
        }
        lease = DnsRecovery.Acquire();
        activeKey = args[0];
        File.WriteAllText(Path.Combine(DnsRecovery.Root,"locked"), "");
        if (args.Length > 1) { EndSession(); return; }
        Thread.Sleep(15000);
    }
}
"@
    if ($task -match 'Scheduler\(|ProgramFiles|RegisterTaskDefinition' -or
        $dns -match 'DllImport|netsh.exe|RegistryKey|SetInterfaceDnsSettings|LocalDoh') { throw 'Test isolation failed' }
    $src = Join-Path $stage 'Fake.cs'
    $guard = Join-Path $stage 'Guard.cs'
    [IO.File]::WriteAllText($src,$dns)
    [IO.File]::WriteAllText($guard,$task)
    $compiler = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
    $exe = Join-Path $stage 'RecoveryTest.exe'
    $owner = Join-Path $stage 'OwnerTest.exe'
    foreach ($entry in 'DnsRecovery','DnsNetworkSwitch') {
        $dest = if ($entry -eq 'DnsRecovery') { $exe } else { $owner }
        & $compiler /nologo /target:exe "/main:$entry" /platform:x64 /codepage:65001 "/out:$dest" $src $guard (Join-Path $app 'src\DnsProviders.cs')
        if ($LASTEXITCODE) { throw 'Test compile failed' }
    }
    & $owner observe
    if ($LASTEXITCODE) { throw 'Observer test failed' }
    $local = 'local-v1'
    $system = 'doh-v2'
    $old = '8.8.8.8,8.8.4.4'
    $cloud = "0`t2`t" + [Convert]::ToBase64String([Text.Encoding]::UTF8.GetBytes('https://cloudflare-dns.com/dns-query'))
    $custom = "1`t2`t" + [Convert]::ToBase64String([Text.Encoding]::UTF8.GetBytes('https://dns.google/dns-query'))
    $state = Join-Path $stage 'adapter.txt'
    $fake = Join-Path $stage 'fake'
    function Test-DnsRollback($title,$kind,$before,$current,$expected,$phase='confirmed',$mode='boot') {
        $key = [Guid]::NewGuid().ToString('N')
        $lines = @([Guid]::NewGuid().ToString(), $before[0], '1.1.1.1', $phase, $kind, $key) + @($before | Select-Object -Skip 1)
        [IO.File]::WriteAllLines($state, [string[]]$lines)
        [IO.File]::WriteAllLines($fake, [string[]]$current)
        $module = Join-Path $stage ("DnsRestore-" + $key + ".exe")
        if ($mode -eq 'exit') { [IO.File]::WriteAllText($module, 'fake') }
        if ($mode -eq 'kill') {
            [IO.Directory]::CreateDirectory($dir) | Out-Null
            $locked = Join-Path $stage 'locked'
            [IO.File]::Delete($locked)
            $ready = Join-Path $stage ($key + '.ready')
            $dummy = Join-Path $dir 'settings.txt'
            [IO.File]::WriteAllText($dummy, 'dummy')
            $child = Start-Process -FilePath $owner -ArgumentList $key -PassThru -WindowStyle Hidden
            try {
                for($i=0; $i -lt 100 -and !(Test-Path $locked); $i++) { Start-Sleep -Milliseconds 50 }
                if (!(Test-Path $locked)) { throw 'Missing owner lock' }
                $watch = Start-Process -FilePath $exe -ArgumentList $key -PassThru -WindowStyle Hidden
                for($i=0; $i -lt 100 -and !(Test-Path $ready); $i++) { Start-Sleep -Milliseconds 50 }
                if (!(Test-Path $ready) -or $watch.HasExited) { throw 'No watcher' }
                [IO.File]::Delete($dummy)
                [IO.Directory]::Delete($dir)
                if (!(Test-Path $state)) { throw 'Premature rollback' }
            } finally { if (!$child.HasExited) { $child.Kill(); $child.WaitForExit() } }
            if (!$watch.WaitForExit(6000) -or $watch.ExitCode) { throw 'Watcher failed' }
        } elseif ($mode -eq 'exit') { & $owner $key 'exit' }
        else { & $exe $key }
        if ((Test-Path $state) -or ([IO.File]::ReadAllLines($fake) -join '|') -cne ($expected -join '|')) { throw "Failed $title" }
        if ($mode -eq 'exit' -and (Test-Path $module)) { throw 'Cleanup missing' }
        if ($mode -eq 'kill' -and [IO.File]::ReadAllText((Join-Path $stage 'queued')) -ne $key) { throw 'Missing deferred cleanup' }
        if (Test-Path (Join-Path $stage 'adapter.lock')) { throw 'Stale lock file' }
        Write-Output "OK $title"
    }
    Test-DnsRollback 'killed owner + deleted portable directory' $local @('') @('127.0.0.1') @('') 'confirmed' 'kill'
    Test-DnsRollback 'Win10 static on exit' $local @($old) @('127.0.0.1') @($old) 'confirmed' 'exit'
    Test-DnsRollback 'Win11 custom DoH on exit' $system @($old,$custom) @('1.1.1.1',$cloud) @($old,$custom) 'confirmed' 'exit'
    Test-DnsRollback 'Win11 DHCP at boot' $system @('') @('1.1.1.1',$cloud) @('')
    Test-DnsRollback 'Win10 static at boot' $local @($old) @('127.0.0.1') @($old)
    Test-DnsRollback 'Win11 interrupted switch' $system @($old,$custom) @('1.1.1.1') @($old,$custom) 'pending'
    Test-DnsRollback 'Win11 interrupted restore' $system @('') @('1.1.1.1') @('') 'restoring'
    Test-DnsRollback 'preserve external changes' $local @($old) @('9.9.9.9') @('9.9.9.9')
    Test-DnsRollback 'Win11 killed with original DoH' $system @($old,$custom) @('1.1.1.1',$cloud) @($old,$custom) 'confirmed' 'kill'
    $key = [Guid]::NewGuid().ToString('N')
    [IO.File]::WriteAllLines($state, @([Guid]::NewGuid().ToString(), $old, '1.1.1.1', 'confirmed', $local, $key))
    [IO.File]::WriteAllLines($fake, @('127.0.0.1'))
    & $exe ([Guid]::NewGuid().ToString('N'))
    if (!(Test-Path $state) -or [IO.File]::ReadAllLines($fake)[0] -ne '127.0.0.1') { throw 'Stale watcher changed new session' }
    'OK stale recovery cannot undo current session'
    [IO.File]::Delete($fake)
    & $exe $key
    if ($LASTEXITCODE -eq 0 -or !(Test-Path $state)) { throw 'Missing adapter lost state' }
    [IO.File]::WriteAllLines($fake, @('127.0.0.1'))
    & $exe $key
    if ((Test-Path $state) -or [IO.File]::ReadAllLines($fake)[0] -ne $old) { throw 'Retry failed' }
    'OK retry after adapter unavailable'
} finally {
    $path = (Resolve-Path -LiteralPath $stage).Path
    if ($path -eq $stage -and (Split-Path -Parent $path) -eq $PSScriptRoot -and
        (Split-Path -Leaf $path) -match '^recovery-[a-f0-9]{32}$' -and
        -not ((Get-Item -LiteralPath $path).Attributes -band [IO.FileAttributes]::ReparsePoint)) {
        Remove-Item -LiteralPath $path -Recurse -Force
    }
}
