#Requires -Version 7
# Installed monorepo command. It does not import a checkout or compiler shell.
$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest
$connectionPolicy=Join-Path $PSScriptRoot 'database-connection.ps1'
if(-not(Test-Path -LiteralPath $connectionPolicy)){$connectionPolicy=Join-Path $PSScriptRoot '../windows/database-connection.ps1'}
. $connectionPolicy
$arguments = [Collections.Generic.List[string]]::new()
foreach ($argument in $args) { $arguments.Add([string]$argument) }
$configPath = if ($env:LAPLACE_MONO_CLIENT_CONFIG) { $env:LAPLACE_MONO_CLIENT_CONFIG } else { Join-Path $PSScriptRoot 'client.json' }

function Absolute-Path([string]$Value, [string]$Name) {
    if (-not [IO.Path]::IsPathFullyQualified($Value)) { throw "Declare an absolute $Name path." }
    [IO.Path]::GetFullPath($Value)
}
function Read-ProfileRuntime($Profile) {
    $directory = Absolute-Path $Profile.runtime.directory 'runtime directory'
    switch ($Profile.runtime.kind) {
        'iis-release' {
            $active = Get-Content -LiteralPath (Join-Path $directory 'active.json') -Raw | ConvertFrom-Json
            if ($active.revision -notmatch '^[a-f0-9]{64}$') { throw 'Invalid installed IIS release selection.' }
            $directory = Join-Path $directory "releases/$($active.revision)/cli"
        }
        'directory' { }
        default { throw 'Runtime kind must be directory or iis-release.' }
    }
    $executable = Join-Path $directory 'Laplace.Cli.exe'
    if (-not (Test-Path -LiteralPath $executable -PathType Leaf)) { throw "Installed monorepo CLI is missing: $executable" }
    $executable
}

try {
    $config = Get-Content -LiteralPath (Absolute-Path $configPath 'client configuration') -Raw | ConvertFrom-Json -AsHashtable
    if ($config.version -notin @(1,2)) { throw 'Unsupported monorepo client configuration version.' }
    $selection = if ($env:LAPLACE_MONO_PROFILE) { $env:LAPLACE_MONO_PROFILE } else { $config.default_profile }
    if ($arguments.Count -gt 0 -and $arguments[0] -eq '--profiles') {
        foreach ($name in $config.profiles.Keys) {
            $p=$config.profiles[$name]
            if ($config.version -eq 2) { [pscustomobject]@{Profile=$name;Api=$p.api.origin;Runtime=$p.runtime.directory} }
            else { [pscustomobject]@{Profile=$name;Host=$p.database.host;Database=$p.database.database;Runtime=$p.runtime.directory} }
        }
        exit 0
    }
    if ($arguments.Count -gt 0 -and $arguments[0] -eq '--profile') {
        if ($arguments.Count -lt 2) { throw 'Usage: laplace-mono --profile <name> <command> [arguments]' }
        $selection=$arguments[1]; $arguments.RemoveRange(0,2)
    }
    if (-not $selection -or -not $config.profiles.ContainsKey($selection)) { throw 'Unknown profile. Run laplace-mono --profiles.' }
    $profile=$config.profiles[$selection]
    $remote = $config.version -eq 2
    if ($remote) {
        if ($profile.ContainsKey('database') -or $profile.ContainsKey('credential')) { throw 'API profiles must not include database credentials or targets.' }
        $origin=[Uri]$profile.api.origin
        if (-not $origin.IsAbsoluteUri -or $origin.Scheme -ne 'https' -or $origin.UserInfo -or $origin.Query -or $origin.Fragment -or $origin.AbsolutePath -ne '/') { throw 'API address must be an HTTPS origin.' }
        $keyFile=Absolute-Path $profile.api.key_file 'API credential file'
    }
    $executable=Read-ProfileRuntime $profile
    if ($arguments.Count -gt 0 -and $arguments[0] -eq '--where') {
        if ($remote) { [ordered]@{implementation='laplace-mono';profile=$selection;configuration=$configPath;executable=$executable;api_origin=$origin.AbsoluteUri} | ConvertTo-Json }
        else { [ordered]@{implementation='laplace-mono';profile=$selection;configuration=$configPath;executable=$executable;database_host=$profile.database.host;database_name=$profile.database.database;database_role=$profile.database.role} | ConvertTo-Json }
        exit 0
    }
    $start=[Diagnostics.ProcessStartInfo]::new($executable)
    $start.UseShellExecute=$false
    $start.WorkingDirectory=(Get-Location).ProviderPath
    if ($remote) { $start.ArgumentList.Add('--api-client') }
    foreach ($argument in $arguments) { $start.ArgumentList.Add($argument) }
    foreach ($name in @('LAPLACE_API_URL','LAPLACE_API_KEY_FILE','LAPLACE_DB','LAPLACE_APP_DB','PGPASSWORD','PGPASSFILE','LAPLACE_ENGINE_BUILD','LAPLACE_EXT_BUILD','LAPLACE_BUILD_ROOT','LAPLACE_PERFCACHE_BIN','LAPLACE_NATIVE_DIR')) {
        [void]$start.Environment.Remove($name)
    }
    # This profile supplies the complete connection. libpq/Npgsql environment
    # defaults may select another target or incompatible authentication method.
    foreach($name in @($start.Environment.Keys|Where-Object { $_.StartsWith('PG',[StringComparison]::OrdinalIgnoreCase) })){
        [void]$start.Environment.Remove($name)
    }
    if ($profile.ContainsKey('environment')) {
        foreach ($name in $profile.environment.Keys) { $start.Environment[$name]=[string]$profile.environment[$name] }
    }
    if ($remote) {
        foreach ($name in @($start.Environment.Keys)) {
            if ($name.StartsWith('PG',[StringComparison]::OrdinalIgnoreCase) -or $name -in @('LAPLACE_DB','LAPLACE_APP_DB')) { [void]$start.Environment.Remove($name) }
        }
        $start.Environment['LAPLACE_API_URL']=$origin.AbsoluteUri
        $start.Environment['LAPLACE_API_KEY_FILE']=$keyFile
    }
    $offline = $arguments.Count -eq 0 -or $arguments.Contains('--help') -or $arguments.Contains('-h') -or $arguments[0] -in @('decompose','cpu-topology')
    if (-not $remote -and -not $offline) {
        $database=$profile.database
        $authentication=Get-LaplaceWindowsDatabaseAuthentication $database
        if($authentication -ne 'sspi'){ throw 'Direct Windows database profiles require SSPI authentication.' }
        $start.Environment['LAPLACE_DB']=New-LaplaceWindowsDatabaseConnection $database $null
    }
    $process=[Diagnostics.Process]::Start($start)
    try { $process.WaitForExit(); $result=$process.ExitCode } finally { $process.Dispose() }
    exit $result
} catch {
    [Console]::Error.WriteLine('laplace-mono: '+$_.Exception.Message)
    exit 1
}
