$ErrorActionPreference = 'Stop'
$compiler = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
$tool = Join-Path $PSScriptRoot 'Connect.exe'
$source = Join-Path $PSScriptRoot 'Connect.cs'
$worker = Join-Path $PSScriptRoot 'worker.mjs'
& $compiler /nologo /target:winexe /codepage:65001 /optimize+ /warnaserror+ /r:System.Net.Http.dll /r:System.Web.Extensions.dll /r:System.Windows.Forms.dll /r:System.Drawing.dll "/resource:$worker,worker.mjs" "/out:$tool" $source
if ($LASTEXITCODE -ne 0) { throw 'Connect compilation failed.' }
Write-Output $tool
