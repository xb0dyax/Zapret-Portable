$ErrorActionPreference = 'Stop'
$id = [guid]::NewGuid().ToString('N')
$root = Join-Path $PSScriptRoot ('session-'+$id)
[IO.Directory]::CreateDirectory($root) | Out-Null
$owner = $null
try {
    $text = [IO.File]::ReadAllText((Join-Path (Split-Path $PSScriptRoot) 'src\Session.cs')).Replace('FlowsealPortable-', 'TestSession-'+$id+'-')
    $text = $text.Replace('MessageBox.Show(', 'Console.WriteLine(')
    $text += [IO.File]::ReadAllText((Join-Path $PSScriptRoot 'SessionStub.cs'))
    $src = Join-Path $root 'Test.cs'
    [IO.File]::WriteAllText($src,$text.Replace('TESTID',$id))
    $exe = Join-Path $root 'one.exe'
    $second = Join-Path $root 'two.exe'
    & "$env:WINDIR\Microsoft.NET\Framework64\v4.0.30319\csc.exe" /nologo "/out:$exe" $src
    if ($LASTEXITCODE) {throw 'Compile error'}
    Copy-Item $exe $second
    $owner = Start-Process -FilePath $exe -WindowStyle Hidden -PassThru
    function Wait-SessionFile($name) {
        for ($i=0;$i -lt 50;$i++) {
            if(Test-Path (Join-Path $root $name)) {return}
            Start-Sleep -Milliseconds 80
        }
        throw "Timeout $name"
    }
    Wait-SessionFile ready
    & $exe open
    if ($LASTEXITCODE) {throw 'reopen'}
    Wait-SessionFile open
    Write-Output 'OK same path shows window'
    & $second replace
    if ($LASTEXITCODE) {throw 'replace'}
    Wait-SessionFile stop
    Wait-SessionFile acquired
    Write-Output 'OK second copy waits for cleanup and mutex release'
} finally {
    if ($owner) { [void]$owner.WaitForExit(12000) }
    if ((Resolve-Path -LiteralPath $root).Path -eq (Join-Path $PSScriptRoot ('session-'+$id))) {
        Remove-Item -LiteralPath $root -Force -Recurse
    }
}