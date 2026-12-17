#requires -Version 7
[CmdletBinding()]
param(
    [ValidateSet('Install','Verify')][string]$Operation='Install',
    [Parameter(Mandatory)][string]$Configuration,
    [string]$SecretsFile
)
$ErrorActionPreference='Stop'
$c=Get-Content -LiteralPath $Configuration -Raw | ConvertFrom-Json
$root=[IO.Path]::GetFullPath($c.directory)
if (-not [IO.Path]::IsPathFullyQualified($c.directory)) { throw 'Declare an absolute client installation directory.' }
$profiles=$c.public_files.'uci-client.json'.profiles
if (-not $profiles -or $profiles.PSObject.Properties.Count -eq 0) { throw 'Declare at least one service connector profile.' }
foreach($entry in $profiles.PSObject.Properties) {
    $profile=$entry.Value
    $endpoint=$null
    if ($profile.transport -ne 'websocket' -or
        -not [Uri]::TryCreate($profile.endpoint,[UriKind]::Absolute,[ref]$endpoint) -or
        $endpoint.Scheme -ne 'wss' -or $endpoint.UserInfo -or $endpoint.Query -or $endpoint.Fragment) {
        throw "Client profile $($entry.Name) must address an authenticated WSS service. Install engine processes on a service host."
    }
    foreach($field in @('executable','release','arguments','environmentFiles','variables','workingDirectory','sshHost')) {
        if ($profile.PSObject.Properties[$field]) { throw "Client profile $($entry.Name) must not contain server field $field." }
    }
    if (-not [IO.Path]::IsPathFullyQualified($profile.tokenFile) -or
        [IO.Path]::GetDirectoryName([IO.Path]::GetFullPath($profile.tokenFile)) -ine $root -or
        [IO.Path]::GetFileName($profile.tokenFile) -notin @($c.secret_files.PSObject.Properties.Value)) {
        throw "Client profile $($entry.Name) must use a declared private service token."
    }
}
foreach($entry in $c.secret_files.PSObject.Properties) {
    if ($entry.Name -notmatch '^uci_[a-z0-9_]+_token$' -or
        [IO.Path]::GetFileName($entry.Value) -ne $entry.Value -or $entry.Value -notlike '*.token') {
        throw 'The human chess client accepts service tokens only; database credentials belong to service installations.'
    }
}
foreach($name in @($c.obsolete_secret_files)) {
    if ($name -and ([IO.Path]::GetFileName($name) -ne $name -or
        $name -in @($c.secret_files.PSObject.Properties.Value) -or $name -notin @('engine.env','postgres-root.crt'))) {
        throw 'Only retired direct-database client artifacts may be removed.'
    }
}
function Write-Atomic([string]$Path,[string]$Content) {
    $temporary=$Path+'.new'
    [IO.File]::WriteAllText($temporary,$Content)
    [IO.File]::Move($temporary,$Path,$true)
}
[void](New-Item -ItemType Directory -Path $root -Force)
$acl=Get-Acl -LiteralPath $root
$acl.SetAccessRuleProtection($true,$false)
foreach($rule in @($acl.Access)) { [void]$acl.RemoveAccessRuleSpecific($rule) }
foreach($sid in @([Security.Principal.WindowsIdentity]::GetCurrent().User,[Security.Principal.SecurityIdentifier]::new('S-1-5-18'))) {
    $acl.AddAccessRule([Security.AccessControl.FileSystemAccessRule]::new($sid,'FullControl','ContainerInherit,ObjectInherit','None','Allow'))
}
[IO.FileSystemAclExtensions]::SetAccessControl([IO.DirectoryInfo]::new($root),$acl)
$installed=Join-Path $root 'installation.json'
$script=Join-Path $root 'Install-ChessClient.ps1'
if ($Operation -eq 'Install') {
    if ($SecretsFile) {
        $record=Get-Content -LiteralPath $SecretsFile -Raw | ConvertFrom-Json
        if ($record.control_token -notmatch '^[a-f0-9]{64}$') { throw 'The local credential file has no valid controller credential.' }
        Write-Atomic (Join-Path $root 'control.token') $record.control_token
        foreach($entry in $c.secret_files.PSObject.Properties) {
            $value=$record.($entry.Name)
            if ($value -isnot [string] -or $value -notmatch '^[a-f0-9]{64}$') { throw "Invalid service token: $($entry.Name)" }
            Write-Atomic (Join-Path $root $entry.Value) $value
        }
    }
    Write-Atomic $installed ($c | ConvertTo-Json -Depth 8)
    if ($PSCommandPath -ne $script) { Copy-Item -LiteralPath $PSCommandPath -Destination $script -Force }
    $client=Join-Path $root 'api-client.json'
    Write-Atomic $client (@{url=$c.url;tokenFile=(Join-Path $root 'control.token')} | ConvertTo-Json -Depth 5)
    foreach($entry in $c.public_files.PSObject.Properties) {
        if ([IO.Path]::GetFileName($entry.Name) -ne $entry.Name) { throw 'Public configuration must remain in the installation directory.' }
        Write-Atomic (Join-Path $root $entry.Name) $(if($entry.Value -is [string]){$entry.Value}else{$entry.Value | ConvertTo-Json -Depth 12})
    }
    if ($c.connector) {
        $bin=[IO.Path]::GetFullPath($c.connector.bin)
        $release=Join-Path $bin $c.connector.revision
        if ($c.connector.revision -notmatch '^[a-f0-9]{7,64}$' -or -not (Test-Path (Join-Path $c.connector.publish 'laplace-uci-connect.exe'))) { throw 'Declare a published UCI connector revision.' }
        [void](New-Item -ItemType Directory -Path $release -Force)
        Copy-Item -Path (Join-Path $c.connector.publish '*') -Destination $release -Recurse -Force
        $profilePath=Join-Path $root 'uci-client.json'
        Write-Atomic (Join-Path $bin 'laplace-uci-connect.cmd') ('@"'+(Join-Path $release 'laplace-uci-connect.exe')+'" %* --configuration "'+$profilePath+'"'+"`r`n")
        $userPath=[Environment]::GetEnvironmentVariable('Path','User')
        if ($bin -notin ($userPath -split ';')) { [Environment]::SetEnvironmentVariable('Path',($userPath.TrimEnd(';')+';'+$bin),'User') }
    }
    [Environment]::SetEnvironmentVariable('LAPLACE_LICHESS_CONTROL_CLIENT',$client,'User')
}
$tokenPath=Join-Path $root 'control.token'
if (-not (Test-Path -LiteralPath $tokenPath -PathType Leaf)) { throw "Missing host-local controller token: $tokenPath" }
$token=(Get-Content -LiteralPath $tokenPath -Raw).Trim()
foreach($entry in $c.secret_files.PSObject.Properties) {
    $file=Join-Path $root $entry.Value
    if (-not (Test-Path -LiteralPath $file -PathType Leaf)) { throw "Missing host-local token file: $file" }
}
$status=Invoke-RestMethod ($c.url.TrimEnd('/')+'/status') -Headers @{Authorization='Bearer '+$token} -TimeoutSec 10
if ($c.connector) {
    $connector=Join-Path (Join-Path $c.connector.bin $c.connector.revision) 'laplace-uci-connect.exe'
    foreach($profile in $profiles.PSObject.Properties.Name) {
        & $connector verify --configuration (Join-Path $root 'uci-client.json') --profile $profile
        if ($LASTEXITCODE) { throw "Installed service profile $profile failed its engine handshake and search." }
    }
}
foreach($name in @($c.obsolete_secret_files)) {
    if (-not $name) { continue }
    Remove-Item -LiteralPath (Join-Path $root $name) -Force -ErrorAction SilentlyContinue
}
Write-Atomic (Join-Path $root 'installation-receipt.json') (@{
    verified_utc=[DateTime]::UtcNow.ToString('o')
    credential_source='host-local'; controller=$status.controller; bot_selection=$status.selection.profile
    profiles=@($profiles.PSObject.Properties | ForEach-Object { @{id=$_.Name;endpoint=$_.Value.endpoint;transport=$_.Value.transport} })
    engine_handshake_and_search_verified=[bool]$c.connector; direct_database_credentials=$false
} | ConvertTo-Json -Depth 6)
Write-Host "Desktop chess control verified: $($status.controller), selection $($status.selection.profile ?? 'Off'). Host-local private tokens used."
