#requires -Version 7.5
[CmdletBinding(DefaultParameterSetName='Check')]
param(
    [Parameter(ParameterSetName='Create',Mandatory)][switch]$Create,
    [Parameter(ParameterSetName='Create')][switch]$GeneratePassword,
    [Parameter(ParameterSetName='Check',Mandatory)][switch]$SelfTest,
    [Parameter(ParameterSetName='Sign',Mandatory)][string]$Archive,
    [Parameter(ParameterSetName='Create')][Parameter(ParameterSetName='Sign')]
    [string]$KeyDirectory = (Join-Path $HOME 'ZapretReleaseKeys-v2')
)
$ErrorActionPreference = 'Stop'
function New-ExclusiveFile([string]$path,[byte[]]$bytes) {
    $stream=[IO.File]::Open($path,'CreateNew','Write','None')
    try { $stream.Write($bytes,0,$bytes.Length); $stream.Flush($true) } finally { $stream.Dispose() }
}
function Read-KeyPassword([string]$prompt) {
    $secret=Read-Host $prompt -AsSecureString
    try {
        if ($secret.Length -lt 16) { throw 'Минимум 16 символов. Используйте длинный случайный пароль.' }
        $ptr=[Runtime.InteropServices.Marshal]::SecureStringToBSTR($secret)
        $chars=[char[]]::new($secret.Length)
        try {
            [Runtime.InteropServices.Marshal]::Copy($ptr,$chars,0,$chars.Length)
            return ,([Text.Encoding]::UTF8.GetBytes($chars))
        } finally {
            [Array]::Clear($chars,0,$chars.Length)
            [Runtime.InteropServices.Marshal]::ZeroFreeBSTR($ptr)
        }
    } finally { $secret.Dispose() }
}
function New-KeyPassword {
    Add-Type -AssemblyName System.Windows.Forms
    [Windows.Forms.Application]::EnableVisualStyles()
    $form=[Windows.Forms.Form]::new()
    try {
        $form.Text='Zapret Portable · Ключ обновлений'
        $form.Font=[Drawing.Font]::new('Segoe UI',11)
        $form.StartPosition='CenterScreen'
        $form.FormBorderStyle='FixedDialog'
        $form.MaximizeBox=$false
        $form.ClientSize=[Drawing.Size]::new(575,260)
        $label=[Windows.Forms.Label]::new()
        $label.SetBounds(20,18,535,85)
        $label.Text="Сохраните этот пароль в менеджере паролей. Он нужен для подписи каждого выпуска. Без него выпускать обновления этим ключом не получится. Не отправляйте пароль в чат."
        $field=[Windows.Forms.TextBox]::new()
        $field.SetBounds(20,108,535,32)
        $field.ReadOnly=$true
        $field.Font=[Drawing.Font]::new('Consolas',14)
        $field.Text=[Convert]::ToBase64String([Security.Cryptography.RandomNumberGenerator]::GetBytes(24))
        $show=[Windows.Forms.CheckBox]::new()
        $show.SetBounds(20,145,535,34)
        $show.Text='Показать пароль'
        $field.UseSystemPasswordChar=$true
        $show.Add_CheckedChanged({ $field.UseSystemPasswordChar=!$show.Checked })
        $ok=[Windows.Forms.Button]::new()
        $ok.SetBounds(218,198,337,42)
        $ok.Text='Пароль сохранён, продолжить'
        $ok.DialogResult='OK'
        $ok.Enabled=$false
        $show.Add_CheckedChanged({ if ($show.Checked) { $ok.Enabled=$true } })
        $form.Controls.AddRange(@($label,$field,$show,$ok))
        if ($form.ShowDialog() -ne 'OK') {throw 'Создание ключа отменено.'}
        $passwordText=$field.Text
        $field.Clear()
        $field.ReadOnly=$false
        $show.Checked=$false
        $label.Text='Вставьте пароль из менеджера паролей. Ключ будет создан только при полном совпадении всех 32 символов.'
        $ok.Text='Проверить и создать ключ'
        $form.ActiveControl=$field
        do {
            $form.DialogResult='None'
            if ($form.ShowDialog() -ne 'OK') {throw 'Создание ключа отменено.'}
            if ($field.Text -ceq $passwordText) {
                return ,([Text.Encoding]::ASCII.GetBytes($field.Text))
            }
            $field.Clear()
            $show.Checked=$false
            $label.Text='Пароли не совпали. Вставьте все 32 символа сохранённого пароля. Чтобы отменить создание ключа, закройте окно.'
        } while ($true)
    } finally { $form.Dispose() }
}
function Read-LauncherInfo([byte[]]$bytes) {
    $zip=[IO.Compression.ZipArchive]::new([IO.MemoryStream]::new($bytes,$false))
    $buffer=[IO.MemoryStream]::new()
    try {
        $entry=$zip.GetEntry('ZapretPortable.exe')
        if (!$entry -or $entry.Length -gt 16777216) {throw 'Invalid launcher'}
        $source=$entry.Open()
        try { $source.CopyTo($buffer) } finally { $source.Dispose() }
        $buffer.Position=0
        $reader=[Reflection.PortableExecutable.PEReader]::new($buffer)
        try {
            $metadata=[Reflection.Metadata.PEReaderExtensions]::GetMetadataReader($reader)
            $section=$reader.GetSectionData($reader.PEHeaders.CorHeader.ResourcesDirectory.RelativeVirtualAddress)
            $info=@{Version=$metadata.GetAssemblyDefinition().Version.ToString(3)}
            foreach($handle in $metadata.ManifestResources) {
                $res=$metadata.GetManifestResource($handle)
                $name=$metadata.GetString($res.Name)
                if($name -in 'release-key.xml','package-files.txt','feedback-url.txt') {
                    $buf=$section.GetReader()
                    $buf.Offset=$res.Offset
                    $len=$buf.ReadInt32()
                    $info[$name]=$buf.ReadUTF8($len).Trim()
                }
            }
            if (!$info['package-files.txt'] -or (Compare-Object ($info['package-files.txt'] -split '\r?\n') $zip.Entries.FullName -CaseSensitive)) {
                throw 'ZIP inventory differs from launcher'
            }
            return $info
        } finally { $reader.Dispose() }
    } finally { $zip.Dispose(); $buffer.Dispose() }
}

$rsa=[Security.Cryptography.RSA]::Create()
$password=$confirm=$null
$sha=[Security.Cryptography.HashAlgorithmName]::SHA256
$padding=[Security.Cryptography.RSASignaturePadding]::Pkcs1
try {
    if (!$SelfTest) {
        $folder=[IO.Path]::GetFullPath($KeyDirectory)
        $root=[IO.Path]::GetFullPath((Split-Path $PSScriptRoot))
        if ($folder -eq $root -or $folder.StartsWith($root + '\',[StringComparison]::OrdinalIgnoreCase) -or $folder.StartsWith('\\')) {
            throw 'Choose a private local folder outside the workspace.'
        }
        $private=Join-Path $folder 'zapret-release.p8'
        $public=Join-Path $folder 'release-key.xml'
    }
    if ($SelfTest -or $Create) {
        if ($Create) {
            if (Test-Path -LiteralPath $folder) {throw 'Use a new private directory. Never overwrite an existing signing key.'}
            if ($GeneratePassword) {
                $password=New-KeyPassword
            } else {
                $password=Read-KeyPassword 'Новый пароль ключа'
                $confirm=Read-KeyPassword 'Повторите пароль'
                if (![Security.Cryptography.CryptographicOperations]::FixedTimeEquals($password,$confirm)) {throw 'Пароли не совпадают.'}
            }
        } else { $password=[Security.Cryptography.RandomNumberGenerator]::GetBytes(32) }
        $rsa.KeySize=3072
        $expected=$rsa.ToXmlString($false)
        $pbe=[Security.Cryptography.PbeParameters]::new('Aes256Cbc',$sha,600000)
        $encrypted=$rsa.ExportEncryptedPkcs8PrivateKey($password,$pbe)
        $rsa.Dispose()
        $rsa=[Security.Cryptography.RSA]::Create()
    } else {
        $package=Get-Item -LiteralPath $Archive
        if ($package.Length -gt 32MB) {throw 'Package too large'}
        $bytes=[IO.File]::ReadAllBytes($package.FullName)
        $info=Read-LauncherInfo $bytes
        $version=$info.Version
        if ($package.Name -cne "Zapret-Portable-v$version.zip") {throw 'ZIP name must match launcher version.'}
        $expected=[IO.File]::ReadAllText($public).Trim()
        if ($info['release-key.xml'] -cne $expected -or !$info['feedback-url.txt']) {throw 'Missing feedback URL or wrong public key.'}
        Write-Host "Подпись версии $version. Адрес обратной связи $($info['feedback-url.txt'])"
        Write-Host "SHA-256 $([Convert]::ToHexString([Security.Cryptography.SHA256]::HashData($bytes)))"
        $encrypted=[IO.File]::ReadAllBytes($private)
        $password=Read-KeyPassword 'Пароль ключа выпуска'
    }
    $used=0
    $rsa.ImportEncryptedPkcs8PrivateKey($password,$encrypted,[ref]$used)
    if ($used -ne $encrypted.Length -or $rsa.KeySize -lt 3072 -or $rsa.ToXmlString($false) -cne $expected) {throw 'Key mismatch'}
    if ($Create) {
        [IO.Directory]::CreateDirectory($folder) | Out-Null
        New-ExclusiveFile $private $encrypted
        New-ExclusiveFile $public ([Text.Encoding]::ASCII.GetBytes($expected))
        Write-Host "Ключ создан. Для сборки нужен только $public"
        return
    }
    if ($SelfTest) { $bytes=[byte[]](1,2,3); $version='1.0.0' }
    $hash=[Convert]::ToHexString([Security.Cryptography.SHA256]::HashData($bytes))
    $message=[Text.Encoding]::ASCII.GetBytes(("xb0dyax/Zapret-Portable", "v$version", $hash, "") -join [char]10)
    $signature=$rsa.SignData($message,$sha,$padding)
    $verify=[Security.Cryptography.RSA]::Create()
    try {
        $verify.FromXmlString($expected)
        if (!$verify.VerifyData($message,$signature,$sha,$padding)) {throw 'Signature verification failed'}
    } finally { $verify.Dispose() }
    if ($SelfTest) { 'OK ephemeral key, PKCS8 round trip and SHA-256 signature' }
    else { New-ExclusiveFile ($package.FullName+'.sig') $signature; 'Подпись проверена и сохранена.' }
} finally {
    $rsa.Dispose()
    if ($password) { [Array]::Clear($password,0,$password.Length) }
    if ($confirm) { [Array]::Clear($confirm,0,$confirm.Length) }
}
