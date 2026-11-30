#Requires -Version 7
[CmdletBinding()]
param(
    [Parameter(Mandatory)][ValidateSet('substrate','application')][string]$Database,
    [ValidateSet('status','migrate','repair','remigrate','recreate')][string]$Operation='status',
    [string]$Installation,
    [string]$AccessConfiguration,
    [string]$MigrationRuntime,
    [string]$ReceiptDirectory,
    [switch]$ConfigureLogs,
    [switch]$InstalledCredentials,
    [switch]$Yes
)
$ErrorActionPreference='Stop'
. "$PSScriptRoot/../../scripts/win/machine-env.ps1"
. "$PSScriptRoot/iis-runtime.ps1"
. "$PSScriptRoot/iis-access.ps1"
. "$PSScriptRoot/iis-owner-lifecycle.ps1"
if($ConfigureLogs -and ($Database -ne 'substrate' -or $Operation -ne 'status')){throw '-ConfigureLogs requires substrate status after publication.'}
if(-not $Installation){$Installation=$env:LAPLACE_IIS_INSTALLATION}
if(-not $Installation){throw 'Declare the IIS installation with LAPLACE_IIS_INSTALLATION or -Installation.'}
$c=Read-IisInstallation $Installation
if(-not $AccessConfiguration){$AccessConfiguration=if($c.database_access_file){$c.database_access_file}else{Join-Path $env:LAPLACE_SRC 'Laplace-Operations/development/installation.json'}}
$access=Get-Content -LiteralPath $AccessConfiguration -Raw | ConvertFrom-Json
if($access.authentication -ne 'sspi' -or (Get-IisDatabaseAuthentication $c) -ne 'sspi' -or
    $access.database_host -ine $env:COMPUTERNAME -or $c.database.host -ine $access.database_host -or
    $c.database.port -ne $access.port){throw 'Select the declared local IIS installation and Windows SSPI database access.'}
foreach($name in 'substrate_database','application_database','substrate_role','application_role'){
    if($c.database.$name -cne $access.$name){throw "IIS and access declarations disagree on $name."}
}
foreach($value in $access.substrate_database,$access.application_database,$access.substrate_role,$access.application_role,$access.application_owner,$access.admin_role){
    if($value -notmatch '^[A-Za-z0-9_-]+$'){throw 'Invalid declared database or role name.'}
}
if($access.substrate_database -ceq $access.application_database){throw 'Select distinct application and substrate databases.'}
$selected=if($Database -eq 'application'){$access.application_database}else{$access.substrate_database}
$role=if($Database -eq 'application'){$access.application_role}else{$access.substrate_role}
if($selected -in 'postgres','template0','template1'){throw 'A system database cannot be maintained through this command.'}
$usesInstalledRuntime=-not $MigrationRuntime
if($usesInstalledRuntime){
    $web=Join-Path $c.directory 'web'
    $config=Join-Path $web 'web.config'
    [xml]$xml=Get-Content -LiteralPath $config -Raw
    $release=[IO.Path]::GetDirectoryName([IO.Path]::GetFullPath((Join-Path $web $xml.configuration.'system.webServer'.aspNetCore.processPath)))
    $releases=[IO.Path]::GetFullPath((Join-Path $web 'releases')).TrimEnd('\')+'\'
    if(-not $release.StartsWith($releases,[StringComparison]::OrdinalIgnoreCase)){throw 'The IIS executable is outside its declared releases directory.'}
    $MigrationRuntime=Join-Path $release 'migrations/Laplace.Migrations.dll'
}
$MigrationRuntime=[IO.Path]::GetFullPath($MigrationRuntime)
if(-not(Test-Path -LiteralPath $MigrationRuntime -PathType Leaf)){throw "Installed migrations are missing: $MigrationRuntime. Publish a package containing migrations or explicitly supply -MigrationRuntime from the matching release."}
$runtimeGrants=$null
if($Database -eq 'substrate' -and $Operation -ne 'status'){
    $runtimeGrants=Join-Path (Split-Path -Parent $MigrationRuntime) 'db/schema/20_substrate_grants.sql'
    if(-not(Test-Path -LiteralPath $runtimeGrants -PathType Leaf)){throw "The selected runtime is missing its canonical substrate grants: $runtimeGrants"}
}
$psql=$access.psql
if(-not(Test-Path -LiteralPath $psql -PathType Leaf)){throw 'The declared PostgreSQL client is missing.'}
if(-not(Test-Path -LiteralPath $access.root_certificate -PathType Leaf)){throw 'The declared PostgreSQL root certificate is missing.'}
$null=Get-Command dotnet -ErrorAction Stop
Write-Host "$Operation $Database database $selected on $($access.database_host):$($access.port) as $($access.admin_role)"
if($Operation -in 'remigrate','recreate' -and -not $Yes){
    $effect=if($Operation -eq 'recreate'){'delete its data and recreate it'}else{'re-apply the declared schema (there is no journal)'}
    if((Read-Host "Type $selected to $effect") -cne $selected){throw 'Operation canceled before database changes.'}
}
if(-not $ReceiptDirectory){$ReceiptDirectory=Join-Path $env:LAPLACE_WORK 'operations'}
$receiptRoot=Join-Path $ReceiptDirectory ('iis-database-'+[DateTime]::UtcNow.ToString('yyyyMMddTHHmmssfffffffZ'))
$null=New-Item -ItemType Directory -Path $receiptRoot
$saved=@{}
$identityNames=@('LAPLACE_PLATFORM_OWNER_POLICY','LAPLACE_PLATFORM_OWNER_POLICY_FILE','LAPLACE_AUTH_GOOGLE_CLIENT_ID','LAPLACE_AUTH_MICROSOFT_CLIENT_ID')
foreach($name in @('LAPLACE_DB','LAPLACE_APP_DB','LAPLACE_OPS_LOG_DIR','DATABASE_URL')+$identityNames+@(Get-ChildItem Env: | Where-Object Name -Like 'PG*' | ForEach-Object Name)){
    $saved[$name]=[Environment]::GetEnvironmentVariable($name)
    Remove-Item -LiteralPath ('Env:'+$name) -ErrorAction SilentlyContinue
}
$receipt=[ordered]@{host=$env:COMPUTERNAME;database=$selected;scope=$Database;operation=$Operation;runtime=$MigrationRuntime;runtime_selection=$(if($usesInstalledRuntime){'installed'}else{'explicit'});runtime_sha256=(Get-FileHash -LiteralPath $MigrationRuntime -Algorithm SHA256).Hash;started_utc=[DateTime]::UtcNow.ToString('o');completed=$false}
function Query([string]$Sql,[string]$Name='postgres'){
    $result=$Sql | & $psql -X -w -h $access.database_host -p $access.port -U $access.admin_role -d $Name -Atq -v ON_ERROR_STOP=1 -f - 2>&1
    if($LASTEXITCODE){throw ($result -join "`n")}
    ($result -join "`n").Trim()
}
function Get-SubstrateExtensionDirectories {
    $dirs=[Collections.Generic.List[string]]::new()
    $pgRoot=if($env:LAPLACE_PG_DIR){$env:LAPLACE_PG_DIR}elseif($psql){Split-Path -Parent (Split-Path -Parent $psql)}else{''}
    if($pgRoot){
        $pgExt=Join-Path $pgRoot 'share/extension'
        if(Test-Path -LiteralPath $pgExt -PathType Container){$dirs.Add([IO.Path]::GetFullPath($pgExt))}
    }
    $deployRoot=if($env:LAPLACE_DEPLOY){$env:LAPLACE_DEPLOY}elseif($env:LAPLACE_DATA_ROOT){Join-Path $env:LAPLACE_DATA_ROOT 'deploy'}else{''}
    if($deployRoot){
        $depExt=Join-Path $deployRoot 'share/extension'
        if(Test-Path -LiteralPath $depExt -PathType Container){
            $full=[IO.Path]::GetFullPath($depExt)
            if(-not ($dirs | Where-Object { $_ -ieq $full })){$dirs.Add($full)}
        }
    }
    ,$dirs
}
function Get-SubstrateExtensionDirectory {
    $dirs=Get-SubstrateExtensionDirectories
    if($dirs.Count -gt 0){return $dirs[0]}
    ''
}
$tempTransitionScripts=[Collections.Generic.List[string]]::new()
function Clear-TemporaryTransitionScripts {
    foreach($path in $tempTransitionScripts){
        if($path -and (Test-Path -LiteralPath $path -PathType Leaf)){
            Remove-Item -LiteralPath $path -Force -ErrorAction SilentlyContinue
        }
    }
    $tempTransitionScripts.Clear()
}
function PrepareInPlaceExtensionUpdates {
    if($Database -ne 'substrate' -or $Operation -notin 'migrate','repair'){return}
    if((Query "SELECT count(*) FROM pg_database WHERE datname='$selected';") -ne '1'){return}
    $extDirs=Get-SubstrateExtensionDirectories
    if($extDirs.Count -eq 0){return}
    foreach($extDir in $extDirs){
        Get-ChildItem -LiteralPath $extDir -Filter 'laplace*--*--*.sql' -File -ErrorAction SilentlyContinue | Remove-Item -Force -ErrorAction SilentlyContinue
    }
    foreach($ext in @('laplace')){
        $installed=Query "SELECT extversion FROM pg_extension WHERE extname='$ext';" $selected
        $avail=Query "SELECT default_version FROM pg_available_extensions WHERE name='$ext';" $selected
        if(-not $installed -or -not $avail -or $installed -ceq $avail){continue}
        $reconcile=$null; $verify=$null
        foreach($extDir in $extDirs){
            $r=Join-Path $extDir "$ext.reconcile.sql"
            $v=Join-Path $extDir "$ext.verify-storage.sql"
            if((Test-Path -LiteralPath $r -PathType Leaf) -and (Test-Path -LiteralPath $v -PathType Leaf)){$reconcile=$r; $verify=$v; break}
        }
        if($reconcile -and $verify){
            if((Query ([IO.File]::ReadAllText($verify)) $selected) -ceq 'ok'){
                foreach($extDir in $extDirs){
                    $transition=Join-Path $extDir "$ext--$installed--$avail.sql"
                    Copy-Item -LiteralPath $reconcile -Destination $transition -Force
                    $tempTransitionScripts.Add($transition)
                }
            }
        }
    }
}
# Each extension of the selected substrate whose installed version cannot reach the available one in place.
function ExtensionDrift {
    if($Database -ne 'substrate' -or $Operation -notin 'migrate','repair'){return}
    if((Query "SELECT count(*) FROM pg_database WHERE datname='$selected';") -ne '1'){return}
    foreach($ext in @('laplace')){
        $installed=Query "SELECT extversion FROM pg_extension WHERE extname='$ext';" $selected
        $avail=Query "SELECT default_version FROM pg_available_extensions WHERE name='$ext';" $selected
        if(-not $installed -or -not $avail -or $installed -ceq $avail){continue}
        if((Query "SELECT count(*) FROM pg_extension_update_paths('$ext') WHERE source='$installed' AND target='$avail' AND path IS NOT NULL;" $selected) -eq '1'){continue}
        "$ext $installed -> $avail"
    }
}
function Migrate([string]$Verb){
    & dotnet $MigrationRuntime $Verb --yes
    if($LASTEXITCODE){throw "Migration command $Verb failed (exit $LASTEXITCODE)."}
}
function Connection([string]$Name){
    $builder=[System.Data.Common.DbConnectionStringBuilder]::new()
    $builder['Host']=$access.database_host;$builder['Port']=[string]$access.port
    $builder['Username']=$access.admin_role;$builder['Database']=$Name
    $builder['SSL Mode']='VerifyFull';$builder['Root Certificate']=$access.root_certificate
    # Npgsql 10 parses this case-sensitively; libpq's PGREQUIREAUTH uses lowercase.
    $builder['Require Auth']='SSPI'
    $builder.ConnectionString
}
$lock=$null
try {
    $env:PGSSLMODE='verify-full';$env:PGSSLROOTCERT=$access.root_certificate
    $env:PGREQUIREAUTH='sspi';$env:PGCONNECT_TIMEOUT='10';$env:PGPASSFILE=Join-Path $receiptRoot 'unused-no-password-file'
    $env:LAPLACE_DB=Connection $access.substrate_database
    $env:LAPLACE_APP_DB=Connection $access.application_database
    $env:LAPLACE_OPS_LOG_DIR=Join-Path $receiptRoot 'logs'
    # Even --help initializes persistent logging. Configure its mutable output
    # before starting the staged runtime; the package manifest must remain sealed.
    $savedNoColor=$env:NO_COLOR
    try {
        $env:NO_COLOR='1'
        $help=& dotnet $MigrationRuntime --help 2>&1
    }finally{
        [Environment]::SetEnvironmentVariable('NO_COLOR',$savedNoColor)
    }
    if($LASTEXITCODE){throw "The selected migration runtime cannot start (exit $LASTEXITCODE): $($help -join "`n")"}
    $needed=if($Database -eq 'application'){@('app-status','app-up','app-check','app-reset','app-nuke')}else{@('substrate-status','substrate-up','reset','nuke')}
    foreach($verb in $needed){
        if(($help -join "`n") -notmatch ('(?m)^\s*'+[regex]::Escape($verb)+'(?:\s|$)')){throw "The selected migration runtime does not support $verb. Publish the matching migration runtime before maintenance."}
    }
    if($Database -eq 'application'){
        $identityRecord=$null
        $receipt.platform_owner_policy='no-owner-config'
        if($InstalledCredentials){
            $identityRecord=Read-IisWorkloadIdentity $c (Join-Path $c.directory 'agent') $null
        }elseif($access.PSObject.Properties['identity_reference']){
            if(($access.identity_reference -replace '^kv/','kv/data/') -cne $c.records.identity -or
                $access.client -ine $c.host -or $access.bao_address.TrimEnd('/') -cne $c.address.TrimEnd('/')){
                throw 'The development identity record differs from the IIS installation.'
            }
            $credentialHelper=Join-Path (Split-Path -Parent $AccessConfiguration) 'credentials.ps1'
            if(-not(Test-Path -LiteralPath $credentialHelper -PathType Leaf)){throw 'The declared development credential helper is missing.'}
            . $credentialHelper
            $token=$null
            try {
                $token=New-DevelopmentBaoSession $access
                $identityRecord=(Invoke-DevelopmentBao $access GET $c.records.identity $token).data.data
            }finally{
                try{if($token){$null=Invoke-DevelopmentBao $access POST 'auth/token/revoke-self' $token @{}}}
                finally{$token=$null}
            }
        }
        if($identityRecord){
            if($c.platform_owner_declaration_file -and $Operation -ne 'status'){
                $ownerDeclaration=Read-IisOwnerJson $c.platform_owner_declaration_file
                $ownerEnrollment=Sync-IisPlatformOwnerPolicy $c $identityRecord $ownerDeclaration {Read-IisOwnerBindings $c $access}
                $receipt.owner_count=$ownerEnrollment.owner_count;$receipt.owner_policy_changed=$ownerEnrollment.changed
            }
            $identityValues=Get-IisInstallationIdentityEnvironment $c $identityRecord
            foreach($name in $identityValues.Keys){[Environment]::SetEnvironmentVariable($name,$identityValues[$name])}
            if($identityValues.Contains('LAPLACE_PLATFORM_OWNER_POLICY')){$receipt.platform_owner_policy='configured'}
            $identityRecord=$null;$identityValues=$null
        }elseif($c.platform_owner_policy_file -or $c.platform_owner_declaration_file){throw 'The declared owner policy requires installation identity configuration before database maintenance.'}
        Write-Host "Platform owner policy: $($receipt.platform_owner_policy)"
    }
    # Only installed-runtime selection depends on the active IIS publication.
    if($usesInstalledRuntime){
        $lock=[IO.File]::Open((Join-Path $web '.publication.lock'),'OpenOrCreate','ReadWrite','None')
        [xml]$current=Get-Content -LiteralPath $config -Raw
        if($current.configuration.'system.webServer'.aspNetCore.processPath -cne $xml.configuration.'system.webServer'.aspNetCore.processPath){throw 'The installed release changed; retry against the active package.'}
    }
    $receipt.cluster=Query 'SELECT system_identifier FROM pg_control_system();'
    $actualData=Query 'SHOW data_directory;'
    if([IO.Path]::GetFullPath($actualData) -ine [IO.Path]::GetFullPath($env:LAPLACE_PGDATA)){throw 'The connection reaches another PostgreSQL data directory.'}
    if($Operation -ne 'status'){
        $requiredRoles=@($role,$access.admin_role)
        if($Database -eq 'application'){$requiredRoles+=@($access.application_owner)}
        foreach($requiredRole in $requiredRoles){
            if((Query "SELECT count(*) FROM pg_roles WHERE rolname='$requiredRole';") -ne '1'){throw "Declared role $requiredRole is missing; configure the installation roles before database maintenance."}
        }
        if($Database -eq 'substrate'){
            foreach($extension in 'postgis','laplace','file_fdw','pg_stat_statements'){
                if((Query "SELECT count(*) FROM pg_available_extensions WHERE name='$extension';") -ne '1'){throw "Required substrate extension $extension is unavailable in this PostgreSQL installation."}
            }
        }
    }
    # Compatible extension updates upgrade in place via verified reconcile scripts;
    # only incompatible storage DDL requires an explicit recreate opt-in.
    PrepareInPlaceExtensionUpdates
    $stale=@(ExtensionDrift)
    $prefix=if($Database -eq 'application'){'app-'}else{'substrate-'}
    switch($Operation){
        status { Migrate ($prefix+'status') }
        {$_ -in 'migrate','repair' -and $stale} {
            Clear-TemporaryTransitionScripts
            if($env:LAPLACE_SUBSTRATE_RECREATE -notin @('version','version-including-application')){
                throw "Substrate storage schema changed ($($stale -join ', ')) and has no in-place upgrade path; recreate deliberately with: laplace-ops db substrate recreate -Yes"
            }
            Write-Host "Recreating substrate database $selected (incompatible storage schema): $($stale -join ', ')"
            $receipt.recreated_for=$stale
            Migrate 'nuke'
        }
        {$_ -in 'migrate','repair' -and -not $stale} {
            if($Database -eq 'substrate' -and (Query "SELECT count(*) FROM pg_database WHERE datname='$selected';") -eq '1'){
                $extDir=Get-SubstrateExtensionDirectory
                foreach($ext in @('laplace')){
                    $installed=Query "SELECT extversion FROM pg_extension WHERE extname='$ext';" $selected
                    $avail=Query "SELECT default_version FROM pg_available_extensions WHERE name='$ext';" $selected
                    if($installed -and $avail -and $installed -cne $avail){
                        Write-Host "Upgrading extension $ext from $installed to $avail in $selected (in place)"
                        $null=Query "SET lock_timeout = '20s'; ALTER EXTENSION $ext UPDATE TO '$avail';" $selected
                    }
                    if($ext -eq 'laplace' -and $installed -and $extDir){
                        $controlPath=Join-Path $extDir 'laplace.control'
                        if(Test-Path -LiteralPath $controlPath -PathType Leaf){
                            $controlText=[IO.File]::ReadAllText($controlPath)
                            if($controlText -match "module_pathname\s*=\s*'([^']+)'"){
                                $moduleLit=$Matches[1].Replace("'","''")
                                $null=Query "SET lock_timeout = '20s'; CREATE OR REPLACE FUNCTION public.laplace_restore_function_bindings() RETURNS void LANGUAGE c AS '$moduleLit', 'laplace_restore_function_bindings'; SELECT public.laplace_restore_function_bindings();" $selected
                            }
                        }
                    }
                }
                Clear-TemporaryTransitionScripts
            }
            Migrate ($prefix+'up')
        }
        remigrate {
            Migrate $(if($Database -eq 'application'){'app-reset'}else{'reset'})
            Migrate ($prefix+'up')
        }
        recreate { Migrate $(if($Database -eq 'application'){'app-nuke'}else{'nuke'}) }
    }
    if($Operation -ne 'status' -and $Database -eq 'substrate'){
        # Prefer the installed modular release's prepared perf-caches so IIS
        # substrate migration never clobbers laplace.highway (or other caches)
        # back to a stale legacy deploy\share\highway.bin.
        $deployRoot=if($env:LAPLACE_DEPLOY){$env:LAPLACE_DEPLOY}else{Join-Path $env:LAPLACE_DATA_ROOT 'deploy'}
        $deployShareDir=Join-Path $deployRoot 'share'
        $modularInst=$null
        $modularInstPath=Join-Path $env:LAPLACE_DATA_ROOT 'clients\laplace\installation.json'
        if(Test-Path -LiteralPath $modularInstPath -PathType Leaf){
            try { $modularInst=Get-Content -LiteralPath $modularInstPath -Raw | ConvertFrom-Json } catch { $modularInst=$null }
        }
        $pickCache={
            param([string]$preferred,[string]$fallback)
            if($preferred -and (Test-Path -LiteralPath $preferred -PathType Leaf)){ return $preferred }
            if($fallback -and (Test-Path -LiteralPath $fallback -PathType Leaf)){ return $fallback }
            return $null
        }
        $modProp={
            param($obj,[string]$name)
            if($null -ne $obj -and $obj.PSObject.Properties.Name -contains $name){ return [string]$obj.$name }
            return $null
        }
        $modRelease=& $modProp $modularInst 'release'
        $modChess=if($modRelease){ Join-Path $modRelease 'share\prepared\tier0.chess' }else{ $null }
        foreach($cacheSetting in @(
            @{Name='laplace.tier0';File=(& $pickCache (& $modProp $modularInst 'tier0') (Join-Path $deployShareDir 'tier0.bin'))},
            @{Name='laplace.flags';File=(& $pickCache (& $modProp $modularInst 'flags') (Join-Path $deployShareDir 'tier0.flags'))},
            @{Name='laplace.highway';File=(& $pickCache (& $modProp $modularInst 'highway') (Join-Path $deployShareDir 'highway.bin'))},
            @{Name='laplace.chess';File=(& $pickCache $modChess (Join-Path $deployShareDir 'tier0.chess'))}
        )){
            if($cacheSetting.File){
                $normalizedPath=$cacheSetting.File.Replace('\','/').Replace("'","''")
                $null=Query "ALTER DATABASE `"$selected`" SET $($cacheSetting.Name) = '$normalizedPath';" 'postgres'
            }
        }
        # Recreation above leaves nothing to reach; what remains is Native's laplace where an update script exists.
        $remaining=@(ExtensionDrift)
        if($remaining){throw "Extensions have no upgrade path and $selected still carries $($remaining -join ', ') after migration; recreate the substrate database: laplace-ops db substrate recreate -Yes"}
        $installed=(Query "SELECT extversion FROM pg_extension WHERE extname='laplace';" $selected)
        $avail=(Query "SELECT default_version FROM pg_available_extensions WHERE name='laplace';" $selected)
        if($installed -and $avail -and $installed -cne $avail){
            Write-Host "Upgrading extension laplace from $installed to $avail in $selected"
            $null=Query "SET lock_timeout = '20s'; ALTER EXTENSION laplace UPDATE TO '$avail';" $selected
        }
    }
    if($Operation -ne 'status'){
        # Recreating an absent database cannot copy its old grants; the access declaration owns them.
        $null=Query ('REVOKE CONNECT ON DATABASE "'+$selected+'" FROM PUBLIC; GRANT CONNECT ON DATABASE "'+$selected+'" TO "'+$role+'";')
        if($Database -eq 'application'){
            $owner=$access.application_owner
            $null=Query ('ALTER DATABASE "'+$selected+'" OWNER TO "'+$owner+'";')
            $null=Query ('ALTER SCHEMA app OWNER TO "'+$owner+'"; REVOKE CREATE ON SCHEMA public FROM PUBLIC;') $selected
            $schemas=@('app')
            $owners=@($owner,$access.admin_role)
        }else{
            # Extension updates can add objects after substrate-up. Reuse the
            # selected package's canonical, delta-only grants for those objects;
            # a second blanket GRANT stack blocks active UNLOGGED ingest tables.
            $null=Query ([IO.File]::ReadAllText($runtimeGrants)) $selected
            $receipt.substrate_runtime_grants=$runtimeGrants
            $receipt.substrate_runtime_grants_sha256=(Get-FileHash -LiteralPath $runtimeGrants -Algorithm SHA256).Hash
            $schemas=@()
        }
        foreach($schema in $schemas){
            if($schema -notmatch '^[A-Za-z0-9_]+$'){throw 'Unexpected schema identifier.'}
            $permissions=if($schema -eq 'public'){'SELECT'}elseif($Database -eq 'substrate'){'SELECT,INSERT,UPDATE,DELETE,MAINTAIN'}else{'SELECT,INSERT,UPDATE,DELETE'}
            $null=Query "GRANT USAGE ON SCHEMA `"$schema`" TO `"$role`"; GRANT $permissions ON ALL TABLES IN SCHEMA `"$schema`" TO `"$role`"; GRANT USAGE,SELECT ON ALL SEQUENCES IN SCHEMA `"$schema`" TO `"$role`";" $selected
            if($Database -eq 'substrate'){$null=Query "GRANT EXECUTE ON ALL FUNCTIONS IN SCHEMA `"$schema`" TO `"$role`";" $selected}
            foreach($owner in $owners){$null=Query "ALTER DEFAULT PRIVILEGES FOR ROLE `"$owner`" IN SCHEMA `"$schema`" GRANT $permissions ON TABLES TO `"$role`"; ALTER DEFAULT PRIVILEGES FOR ROLE `"$owner`" IN SCHEMA `"$schema`" GRANT USAGE,SELECT ON SEQUENCES TO `"$role`";" $selected}
        }
        if($Database -eq 'application'){
            Migrate 'app-check'
            $null=Query "SET ROLE `"$role`"; SELECT 1 FROM app.billing_quotes LIMIT 1; SELECT 1 FROM app.users LIMIT 1; RESET ROLE;" $selected
        }else{
            Migrate 'substrate-status'
            $null=Query "SET ROLE `"$role`"; SELECT EXISTS (SELECT FROM public.entity), EXISTS (SELECT FROM public.consensus); SELECT * FROM ops.substrate_counts(); SELECT public.blake3_send(public.laplace_text_id('the')); RESET ROLE;" $selected
            $receipt.substrate_runtime_access_verified=$true
        }
    }
    if($ConfigureLogs){
        $apiLogDirectory=Join-Path $c.directory 'state/logs'
        Grant-IisPostgresLogReader $apiLogDirectory $env:LAPLACE_PG_SERVICE_ACCOUNT
        $sqlLogDirectory=$apiLogDirectory.Replace("'","''")
        $null=Query "SELECT ops.repoint_app_log('api','$sqlLogDirectory');" $selected
        $null=Query ('SET ROLE "'+$role+'"; DO $log_read$ BEGIN IF NOT EXISTS(SELECT FROM ops.app_log(''api'',CURRENT_TIMESTAMP - INTERVAL ''10 minutes'',NULL,1)) THEN RAISE EXCEPTION ''Published API has no readable recent application log events''; END IF; END $log_read$; RESET ROLE;') $selected
        $receipt.api_log_directory=$apiLogDirectory
        $receipt.api_log_source_verified=$true
    }
    $receipt.completed=$true
}catch{
    $receipt.error=$_.Exception.Message
    throw
}finally{
    Clear-TemporaryTransitionScripts
    if($lock){$lock.Dispose()}
    $receipt.finished_utc=[DateTime]::UtcNow.ToString('o')
    $receipt | ConvertTo-Json -Depth 5 | Set-Content -LiteralPath (Join-Path $receiptRoot 'receipt.json') -Encoding utf8
    foreach($name in @('LAPLACE_DB','LAPLACE_APP_DB','LAPLACE_OPS_LOG_DIR','DATABASE_URL')+$identityNames+@(Get-ChildItem Env: | Where-Object Name -Like 'PG*' | ForEach-Object Name)){Remove-Item -LiteralPath ('Env:'+$name) -ErrorAction SilentlyContinue}
    foreach($name in $saved.Keys){[Environment]::SetEnvironmentVariable($name,$saved[$name])}
    Write-Host "Receipt: $(Join-Path $receiptRoot 'receipt.json')"
}
