#Requires -Version 7
$ErrorActionPreference='Stop'
$work=Join-Path ([IO.Path]::GetTempPath()) ('iis-package-access-'+[Guid]::NewGuid().ToString('N'))
$deploy=Join-Path $work 'deploy/windows'
$scripts=Join-Path $work 'scripts/win'
$null=[IO.Directory]::CreateDirectory($deploy)
$null=[IO.Directory]::CreateDirectory($scripts)
Copy-Item -LiteralPath "$PSScriptRoot/../deploy/windows/Build-IisPackage.ps1" -Destination $deploy
Set-Content -LiteralPath (Join-Path $scripts 'machine-env.ps1') -Value '# Fixture: no installed host configuration.'
Set-Content -LiteralPath (Join-Path $scripts 'laplace-paths.ps1') -Value 'function Import-LaplaceEnv {}'
Set-Content -LiteralPath (Join-Path $deploy 'iis-runtime.ps1') -Value 'function Read-IisInstallation { throw "fixture: installation read" }'
$names=@('VSCMD_VER','SETVARS_COMPLETED','LAPLACE_IIS_INSTALLATION','LAPLACE_API_KEY','LAPLACE_ENGINE_BUILD','LAPLACE_ROOT',
    'LAPLACE_DEVELOPMENT_INSTALLATION','LAPLACE_VERIFICATION_TOKEN','LAPLACE_OPERATOR_TOKEN','LAPLACE_SRC','LAPLACE_WORK','LAPLACE_BUILD_ROOT',
    'LAPLACE_PGHOST','LAPLACE_PGPORT','LAPLACE_PGUSER','LAPLACE_TEST_CHECK_FILE','PGSERVICE','PGHOSTADDR','PGOPTIONS','PGPASSWORD',
    'PGSSLMODE','PGSSLROOTCERT','PGREQUIREAUTH','PGCONNECT_TIMEOUT','PGBIN')
$saved=@{}
foreach($name in $names){$saved[$name]=[Environment]::GetEnvironmentVariable($name)}
function icx.exe {}
# Stub the current component builder; the production PowerShell entry point still
# performs real source/path selection, publication preflight, and ordering.
$buildResult=73
function python {
    param([Parameter(ValueFromRemainingArguments=$true)][string[]]$Arguments)
    $global:LASTEXITCODE=$buildResult
    if($buildResult -eq 0){
        $index=[Array]::IndexOf($Arguments,'--output')
        if($index -lt 0){throw 'Component builder did not receive its output receipt.'}
        Set-Content -LiteralPath $Arguments[$index+1] -Value '{"components":[]}'
    }
}
function git { $global:LASTEXITCODE=0; '1111111111111111111111111111111111111111' }
function Expect-Failure([hashtable]$Arguments,[string]$Expected){
    $caught=$false
    try { & (Join-Path $deploy 'Build-IisPackage.ps1') @Arguments }
    catch {
        if($_.Exception.Message -cne $Expected){throw}
        $caught=$true
    }
    if(-not $caught){throw "Expected failure: $Expected"}
}
try {
    $env:VSCMD_VER='fixture';$env:SETVARS_COMPLETED='1'
    $env:LAPLACE_SRC=$work
    $env:LAPLACE_WORK=Join-Path $work 'work'
    $env:LAPLACE_BUILD_ROOT=Join-Path $work 'managed'
    $storage=Join-Path $work 'Laplace-Operations/installation'
    $null=[IO.Directory]::CreateDirectory($storage)
    Set-Content -LiteralPath (Join-Path $storage 'storage.ps1') -Value 'function Enter-DesktopStorageOperation {}; function Exit-DesktopStorageOperation {}'
    $env:LAPLACE_ENGINE_BUILD=Join-Path $work 'native'
    $env:LAPLACE_DEVELOPMENT_INSTALLATION=Join-Path $work 'unconfigured/installation.json'
    Remove-Item Env:LAPLACE_IIS_INSTALLATION,Env:LAPLACE_API_KEY,Env:LAPLACE_OPERATOR_TOKEN -ErrorAction SilentlyContinue
    $buildBoundary='Component build failed; no application package was activated.'
    Expect-Failure @{} $buildBoundary
    $env:LAPLACE_IIS_INSTALLATION=Join-Path $work 'protected/installation.json'
    Expect-Failure @{} $buildBoundary
    Expect-Failure @{Installation=(Join-Path $work 'explicit/installation.json')} $buildBoundary
    Write-Host 'PASS ordinary package builds reach the component builder without installed IIS configuration or credentials.'

    Remove-Item Env:LAPLACE_IIS_INSTALLATION -ErrorAction SilentlyContinue
    Expect-Failure @{Publish=$true} 'Publication requires an IIS installation. Use -Installation or LAPLACE_IIS_INSTALLATION.'
    $env:LAPLACE_IIS_INSTALLATION=Join-Path $work 'protected/installation.json'
    Expect-Failure @{Publish=$true} 'fixture: installation read'
    $env:LAPLACE_API_KEY='fixture-only-not-a-credential'
    Expect-Failure @{Publish=$true} 'fixture: installation read'
    Write-Host 'PASS publication checks its installation and workload credential before building.'

    # Controlled build/installer boundaries: assert configuration selection,
    # ordering and restoration without touching an installed database or DLL.
    $buildResult=0
    Set-Content -LiteralPath (Join-Path $deploy 'iis-runtime.ps1') -Value @'
function Read-IisInstallation($Path) { Get-Content -LiteralPath $Path -Raw | ConvertFrom-Json }
function Get-IisVerificationBearer($Installation) {
    if (-not $Installation.database.host) {throw 'Verifier did not receive the installation'}
    if (-not $env:LAPLACE_TEST_CHECK_FILE) {throw 'fixture: workload unavailable'}
    'fixture'
}
'@
    $certificate=Join-Path $work 'test-root.crt'
    Set-Content -LiteralPath $certificate -Value 'fixture-only'
    $accessPath=Join-Path $work 'access.json'
    @{database_host=$env:COMPUTERNAME;port=5432;authentication='sspi';admin_role='fixture_owner';root_certificate=$certificate} |
        ConvertTo-Json | Set-Content -LiteralPath $accessPath
    $env:LAPLACE_IIS_INSTALLATION=Join-Path $work 'installation.json'
    @{database_access_file=$accessPath;database=@{host=$env:COMPUTERNAME;port=5432}} |
        ConvertTo-Json | Set-Content -LiteralPath $env:LAPLACE_IIS_INSTALLATION
    Remove-Item Env:LAPLACE_TEST_CHECK_FILE -ErrorAction SilentlyContinue
    Expect-Failure @{Publish=$true} 'fixture: workload unavailable'
    # The PostgreSQL installer has its own connection tests in windows-extension-preflight.ps1.
    # IIS preflights the selected host and workload before building a release.
    $env:LAPLACE_TEST_CHECK_FILE=Join-Path $work 'preflight-ran'
    $buildResult=73
    Expect-Failure @{Publish=$true} $buildBoundary
    . "$PSScriptRoot/../deploy/windows/iis-runtime.ps1"
    $state=Join-Path $work 'private & protected'
    [xml]$xml=Get-IisWebConfig ('a'*64) $state
    $hostConfig=$xml.configuration.'system.webServer'.aspNetCore
    $setting=$hostConfig.environmentVariables.environmentVariable
    if ($setting.name -cne 'LAPLACE_WORKLOAD_POLICY_FILE' -or $setting.value -cne (Join-Path $state 'workloads.json') -or
        $hostConfig.stdoutLogFile -cne (Join-Path $state 'logs/iis')){throw 'Incorrect IIS state or verification policy selection.'}
    $env:LAPLACE_DEVELOPMENT_INSTALLATION=$accessPath
    Set-Content -LiteralPath (Join-Path $work 'credentials.ps1') -Value @'
function Read-DevelopmentConfig($Path) { Get-Content -LiteralPath $Path -Raw | ConvertFrom-Json }
function Get-DevelopmentWorkloadAssertion($Config,$PolicyFile) { $PolicyFile }
'@
    Remove-Item Env:LAPLACE_VERIFICATION_TOKEN -ErrorAction SilentlyContinue
    $installation=@{directory=$work;database=@{host=$env:COMPUTERNAME}}
    if ((Get-IisVerificationBearer $installation) -cne (Join-Path $work 'state/workloads.json')) {
        throw 'An ambient client key displaced the selected IIS identity.'
    }
    $installation.database.host='other-host'
    try { $null=Get-IisVerificationBearer $installation; throw 'Mismatched database accepted' }
    catch { if ($_.Exception.Message -ne 'Verifier and application database selections disagree.') {throw} }
    Write-Host 'PASS IIS binds the installed policy and rejects a mismatched host with an ambient client key.'
} finally {
    foreach($name in $names){[Environment]::SetEnvironmentVariable($name,$saved[$name])}
    $resolved=[IO.Path]::GetFullPath($work)
    $temp=[IO.Path]::GetFullPath([IO.Path]::GetTempPath()).TrimEnd('\','/')+[IO.Path]::DirectorySeparatorChar
    if(-not $resolved.StartsWith($temp,[StringComparison]::OrdinalIgnoreCase)){throw 'Unexpected test directory outside temporary storage.'}
    Remove-Item -LiteralPath $resolved -Recurse -Force
}
exit 0
