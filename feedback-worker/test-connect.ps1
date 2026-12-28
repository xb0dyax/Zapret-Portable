# Windows PowerShell 5.1, offline. Inspect pure methods without running the UI.
param([ValidateSet('Connect.exe', 'Connect-fixed.exe')][string]$Tool = 'Connect.exe')
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.Net.Http
$asm = [Reflection.Assembly]::Load([IO.File]::ReadAllBytes((Join-Path $PSScriptRoot $Tool)))
$type = $asm.GetType('Connect', $true)
$flags = [Reflection.BindingFlags]'NonPublic,Static'
$parse = $type.GetMethod('ParseResult',$flags)
$find = $type.GetMethod('PrivateChat',$flags)
$package = $type.GetMethod('Package',$flags)
$inputJson = '{"ok":true,"result":[{"message":{"text":"other","chat":{"id":100,"type":"private"},"from":{"id":100,"is_bot":false}}},{"message":{"text":"code","chat":{"id":5190000123,"type":"private"},"from":{"id":5190000123,"is_bot":false}}}]}'
function Get-MatchedChat([string] $json) {
    $data = $parse.Invoke($null, @($json))
    $find.Invoke($null, @($data['result'],'code'))
}
if ((Get-MatchedChat $inputJson) -ne '5190000123') { throw 'Private chat' }
foreach ($invalid in @($inputJson.Replace('other','code'),$inputJson.Replace('private','group'),
    $inputJson.Replace('"is_bot":false','"is_bot":true'),$inputJson.Replace('code','incorrect'),
    $inputJson.Replace('"text":"code"','"text":"code","forward_origin":{}'),
    $inputJson.Replace('"from":{"id":5190000123','"from":{"id":2'))) {
    if (Get-MatchedChat $invalid) { throw 'Unexpected recipient' }
}
$result = $parse.Invoke($null, @('{"success":true,"result":[{"id":"demo"}]}'))
if ($result['result'] -isnot [object[]] -or $result['result'][0]['id'] -ne 'demo') { throw 'Worker list' }
$form = $package.Invoke($null,@('mock-key','5190000123'))
try {
    $parts = @($form)
    if ($parts.Count -ne 2) { throw 'Multipart' }
    $metadata = $parts[0].ReadAsStringAsync().GetAwaiter().GetResult() | ConvertFrom-Json
    $source = $parts[1].ReadAsStringAsync().GetAwaiter().GetResult()
    if ($source -cne [IO.File]::ReadAllText((Join-Path $PSScriptRoot 'worker.mjs'))) { throw 'Embedded module' }
    if ($metadata.main_module -ne 'worker.mjs' -or $metadata.observability.enabled -ne $false -or
        $metadata.bindings.Count -ne 4 -or $metadata.bindings[0].text -ne 'mock-key' -or
        $metadata.bindings[1].text -ne '5190000123' -or ($metadata.bindings.type -join ',') -ne 'secret_text,secret_text,ratelimit,ratelimit') { throw 'Bindings' }
    $toml = Get-Content -Raw -LiteralPath (Join-Path $PSScriptRoot 'wrangler.toml')
    foreach ($limit in $metadata.bindings[2..3]) {
        $config = 'name = "{0}"\nnamespace_id = "{1}"\nsimple = {{ limit = {2}, period = {3} }}' -f $limit.name,$limit.namespace_id,$limit.simple.limit,$limit.simple.period
        if (!$toml.Replace("`r",'').Contains($config.Replace('\n',"`n"))) { throw 'Unexpected limits' }
    }
} finally { $form.Dispose() }
Write-Output 'OK offline chat selection, ambiguous / forwarded / group / bot rejection, embedded worker, secrets and rate limits'
