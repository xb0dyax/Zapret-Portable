$ErrorActionPreference = 'Stop'
$root = Join-Path $PSScriptRoot ('watch-' + [Guid]::NewGuid().ToString('N'))
$bin = Join-Path $root 'bin'
New-Item -ItemType Directory -Path $bin | Out-Null
try {
    $compiler = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
    $source = [IO.File]::ReadAllText((Join-Path (Split-Path -Parent $PSScriptRoot) 'src\EngineRun.cs')).Replace('winws2','TestSleeper')
    [IO.File]::WriteAllText((Join-Path $root 'Engine.cs'),$source)
    [IO.File]::WriteAllText((Join-Path $root 'test.bat'),'@bin\TestSleeper.exe')
    $test = Join-Path $root 'Run.cs'
    [IO.File]::WriteAllText($test,@"
using System;
using System.Threading;
enum Reachable { None }
class GameProfiles { public static string PresetArguments(Reachable games) { return ""; } }
class TestSleeper { static void Main() { Thread.Sleep(1500); } }
class Test {
    static int Main() {
        var signal = new ManualResetEvent(false);
        using (var engine = EngineRun.Start(AppDomain.CurrentDomain.BaseDirectory, "test.bat", Reachable.None)) {
            for(int n=0; n<50 && !engine.HasRunningEngine(); n++) Thread.Sleep(20);
            if (!EngineRun.HasExistingEngine() || EngineRun.HasExistingEngine(engine)) return 3;
            Console.WriteLine("OK self-check excludes the current job");
            if (!engine.WatchExit(() => signal.Set()) || signal.WaitOne(100)) return 1;
            if (!signal.WaitOne(5000)) return 2;
            Console.WriteLine("OK child exit via Windows notification in isolated job");
            return 0;
        }
    }
}
"@)
    foreach ($entry in 'TestSleeper','Test') {
        $dest = if ($entry -eq 'TestSleeper') { Join-Path $bin 'TestSleeper.exe' } else { Join-Path $root 'Check.exe' }
        & $compiler /nologo /target:exe "/main:$entry" /platform:x64 /codepage:65001 "/out:$dest" $test (Join-Path $root 'Engine.cs')
        if ($LASTEXITCODE) { throw 'Test build failed' }
    }
    & $dest
    if ($LASTEXITCODE) { throw "Watch failed $LASTEXITCODE" }
} finally {
    $path = (Resolve-Path -LiteralPath $root).Path
    if ($path -eq $root -and (Split-Path -Parent $path) -eq $PSScriptRoot -and
        (Split-Path -Leaf $path) -match '^watch-[a-f0-9]{32}$' -and
        -not ((Get-Item -LiteralPath $path).Attributes -band [IO.FileAttributes]::ReparsePoint)) {
        Remove-Item -LiteralPath $path -Recurse -Force
    }
}
