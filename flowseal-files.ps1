# Use the exact same 71 files for public builds, local builds and test fixtures.
function Convert-PresetText([string]$script, [string]$name) {
    $start = '(?im)^start "zapret: %~n0" /min (?="%BIN%winws2\.exe")'
    if ([regex]::Matches($script, $start).Count -ne 1) {
        throw "Unexpected launch line in $name"
    }
    # Skip the service preflight, which modifies system TCP timestamps, and background update checks.
    # Run winws2 in the foreground of the hidden cmd with the original arguments.
    $script = $script -replace '(?im)^call service\.bat (?:status_zapret|check_updates)[ \t]*\r?\n', ''
    $script = $script -replace '(?im)^cd /d %BIN%[ \t]*(?=\r?$)', 'cd /d "%BIN%"'
    $profileOptions = @'
set "PORTABLE_GAME_INCLUDE="
set "PORTABLE_GAME_EXCLUDE="
if not "%~1"=="" if not "%~1"=="-" set "PORTABLE_GAME_INCLUDE=--hostlist-domains=%~1"
if not "%~2"=="" if not "%~2"=="-" set "PORTABLE_GAME_EXCLUDE=--hostlist-exclude-domains=%~2"
'@
    $script = $script -replace $start, ($profileOptions.Replace("`r","").TrimEnd() + [Environment]::NewLine)
    $include = '--hostlist="%LISTS%list-general-user.txt"'
    $exclude = '--hostlist-exclude="%LISTS%list-exclude-user.txt"'
    if ([regex]::Matches($script, [regex]::Escape($include)).Count -ne 2 -or
        [regex]::Matches($script, [regex]::Escape($exclude)).Count -ne 1) {
        throw "Unexpected host list references in $name"
    }
    $script = $script.Replace($include, "$include %PORTABLE_GAME_INCLUDE%")
    $script = $script.Replace($exclude, "$exclude %PORTABLE_GAME_EXCLUDE%")
    $script = $script.TrimEnd() + [Environment]::NewLine + 'exit /b %errorlevel%' + [Environment]::NewLine
    return $script
}

function Read-FlowsealFiles([string]$Directory) {
    $directory = (Get-Item -LiteralPath $Directory -ErrorAction Stop).FullName
    $files = [ordered]@{}
    $utf8 = [Text.UTF8Encoding]::new($false, $true)
    $sha = [Security.Cryptography.SHA256]::Create()
    try {
        foreach ($line in [IO.File]::ReadAllLines((Join-Path $PSScriptRoot 'flowseal-files.sha256'))) {
            if ($line -cnotmatch '^([A-F0-9]{64})  ((?:bin/|lists/|lua/|utils/)?[a-zA-Z0-9_ ()-]+[a-zA-Z0-9_. ()-]*)$') {
                throw 'Invalid payload manifest entry.'
            }
            $hash = $Matches[1]
            $name = $Matches[2]
            $path = Join-Path $directory $name
            if ($name -like 'general*.bat') {
                $bytes = $utf8.GetBytes((Convert-PresetText ([IO.File]::ReadAllText($path,$utf8)) $name))
            } else {
                $bytes = [IO.File]::ReadAllBytes($path)
            }
            if ([BitConverter]::ToString($sha.ComputeHash($bytes)).Replace('-','') -cne $hash) {
                throw "File differs from the verified Flowseal 2.0.0 payload: $name"
            }
            $files.Add($name,$bytes)
        }
    } finally { $sha.Dispose() }
    if ($files.Count -ne 71) { throw 'Incomplete Flowseal payload manifest.' }
    return $files
}
