function Write-RequiredFiles([string[]]$paths, [string]$destination) {
    $files = @($paths | Where-Object {
        $_ -match '^(general.*\.bat|service\.bat|bin/[^/]+\.(exe|sys|dll|bin)|lua/[^/]+\.lua|lists/[^/]+\.txt)$' -and
        $_ -notlike '*-user.txt'
    } | Sort-Object)
    if (@($files -like 'general*.bat').Count -ne 24 -or 'general.bat' -notin $files) {
        throw 'Expected 24 stock presets in the launcher file list.'
    }
    [IO.File]::WriteAllLines($destination, $files, [Text.Encoding]::UTF8)
}
