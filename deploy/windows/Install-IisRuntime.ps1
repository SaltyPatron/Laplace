#Requires -Version 7
[CmdletBinding()]
param([Parameter(Mandatory)][string]$Installation,[string]$SecretsFile,[string]$Package,[ValidateSet('Install','Repair','Verify')][string]$Operation='Install',[string]$OwnerDeclaration,[string]$AccessConfiguration,[switch]$Plan)
. "$PSScriptRoot/iis-runtime.ps1"
. "$PSScriptRoot/iis-access.ps1"
. "$PSScriptRoot/iis-owner-lifecycle.ps1"
$c=Read-IisInstallation $Installation
$setup=$Operation -in @('Install','Repair')
$root=$c.directory;$private=Join-Path $root 'agent';$state=Join-Path $root 'state';$web=Join-Path $root 'web'
$selection=Join-Path $web 'active.json'
if($Package){
    if(-not $setup){throw '-Package applies only to installation or repair.'}
    $manifest=Test-IisPackage $Package
    $c.revision=$manifest.revision;$c.publish=[IO.Path]::GetFullPath($Package)
}elseif(Test-Path -LiteralPath $selection){
    $active=Get-Content -LiteralPath $selection -Raw|ConvertFrom-Json
    if($active.revision -notmatch '^[a-f0-9]{7,64}$'){throw 'The installed release selection is invalid.'}
    $c.revision=$active.revision;$c.publish=Join-Path $web ('releases/'+$c.revision)
}
if($Plan){$c | ConvertTo-Json -Depth 12;return}
$chessAccess=@(Get-IisChessAccess $c)
if($Operation -eq 'Verify'){
    . "$PSScriptRoot/../../scripts/win/machine-env.ps1"
    $manifest=Test-IisPackage $c.publish
    Test-IisEndpoint $c -Manifest $manifest | ConvertTo-Json
    return
}
if($setup){
    . "$PSScriptRoot/../../scripts/win/machine-env.ps1"
    $null=Get-IisVerificationBearer $c
    if(-not $OwnerDeclaration){
        if($c.platform_owner_declaration_file){$OwnerDeclaration=$c.platform_owner_declaration_file}
        else{
            $candidate=Join-Path $env:LAPLACE_SRC ('Laplace-Operations/installation/'+$c.host+'-operator.json')
            if(Test-Path -LiteralPath $candidate){$OwnerDeclaration=$candidate}
        }
    }
    $declaredOwners=if($OwnerDeclaration){Read-IisOwnerJson $OwnerDeclaration}else{$null}
    if($declaredOwners){Assert-IisOwnerSelection $c $declaredOwners}
    $databaseAccess=$null
    if((Get-IisDatabaseAuthentication $c) -eq 'sspi'){
        if(-not $AccessConfiguration){$AccessConfiguration=if($c.database_access_file){$c.database_access_file}else{Join-Path $env:LAPLACE_SRC 'Laplace-Operations/development/installation.json'}}
        $databaseAccess=Get-Content -LiteralPath $AccessConfiguration -Raw | ConvertFrom-Json
        if($databaseAccess.authentication -cne 'sspi' -or $databaseAccess.database_host -ine $c.database.host -or $databaseAccess.port -ne $c.database.port -or
            $databaseAccess.application_database -cne $c.database.application_database){throw 'Setup database access selects another installation.'}
    }
}
if(-not ([Security.Principal.WindowsPrincipal]::new([Security.Principal.WindowsIdentity]::GetCurrent())).IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)){throw 'IIS, machine certificates and service installation require Administrator PowerShell.'}
foreach($legacyService in 'laplace-mono-credentials'){
    $svc=Get-Service -Name $legacyService -ErrorAction SilentlyContinue
    if($svc){
        if($svc.Status -ne 'Stopped'){Stop-Service -Name $legacyService -Force -ErrorAction SilentlyContinue}
        & sc.exe delete $legacyService 2>&1 | Out-Null
    }
}
foreach($legacyFile in 'agent.hcl','role-id','secret-id','role_id','secret_id','enrollment.json'){
    $candidate=Join-Path $private $legacyFile
    if(Test-Path -LiteralPath $candidate -PathType Leaf){Remove-Item -LiteralPath $candidate -Force}
}
Add-Type -Path "$env:windir/System32/inetsrv/Microsoft.Web.Administration.dll"
function Protect-IisDirectory([string]$Path,[string]$PoolRights='',[string]$DeployerRights='FullControl') {
    $null=New-Item -ItemType Directory -Path $Path -Force
    $acl=Get-Acl -LiteralPath $Path;$acl.SetAccessRuleProtection($true,$false)
    foreach($rule in @($acl.Access)){$null=$acl.RemoveAccessRuleSpecific($rule)}
    foreach($sid in 'S-1-5-18','S-1-5-32-544'){$acl.AddAccessRule([Security.AccessControl.FileSystemAccessRule]::new([Security.Principal.SecurityIdentifier]::new($sid),'FullControl','ContainerInherit,ObjectInherit','None','Allow'))}
    if($PoolRights){$acl.AddAccessRule([Security.AccessControl.FileSystemAccessRule]::new(('IIS APPPOOL\'+$c.pool),$PoolRights,'ContainerInherit,ObjectInherit','None','Allow'))}
    if($DeployerRights -and $c.deployer_sid){$acl.AddAccessRule([Security.AccessControl.FileSystemAccessRule]::new([Security.Principal.SecurityIdentifier]::new($c.deployer_sid),$DeployerRights,'ContainerInherit,ObjectInherit','None','Allow'))}
    [IO.FileSystemAclExtensions]::SetAccessControl([IO.DirectoryInfo]::new($Path),$acl)
}
$manifest=Test-IisPackage $c.publish
if($manifest.revision -ne $c.revision){throw 'Package revision differs from the installation declaration.'}
foreach($file in 'Install-IisRuntime.ps1','iis-runtime.ps1','iis-access.ps1','iis-owner-lifecycle.ps1','database-connection.ps1','Publish-IisRuntime.ps1'){
    if(-not(Test-Path (Join-Path $PSScriptRoot $file))){throw "Missing installation script: $file"}
}
if($c.environment.LAPLACE_DATA -and -not(Test-Path -LiteralPath $c.environment.LAPLACE_DATA -PathType Container)){throw 'Declared source data directory is missing.'}
$manager=[Microsoft.Web.Administration.ServerManager]::new()
try {
    if(-not @($manager.GetApplicationHostConfiguration().GetSection('system.webServer/globalModules').GetCollection() | Where-Object {$_['name'] -eq 'AspNetCoreModuleV2'}).Count){throw 'The ASP.NET Core Hosting Bundle is not installed.'}
    if($c.legacy_site){
        $legacy=$manager.Sites[$c.legacy_site]
        if($legacy -and $legacy.Applications['/'].VirtualDirectories['/'].PhysicalPath -ne $c.legacy_path){throw 'Legacy site has changed; refusing to stop a different installation.'}
    }
    $pool=$manager.ApplicationPools[$c.pool]
    if(-not $pool){$pool=$manager.ApplicationPools.Add($c.pool)}
    $pool.ManagedRuntimeVersion='';$pool.Enable32BitAppOnWin64=$false
    $pool.ProcessModel.IdentityType=[Microsoft.Web.Administration.ProcessModelIdentityType]::ApplicationPoolIdentity
    $pool.ProcessModel.LoadUserProfile=$true;$pool.ProcessModel.IdleTimeout=[TimeSpan]::Zero
    $pool.StartMode=[Microsoft.Web.Administration.StartMode]::AlwaysRunning
    $pool.Recycling.PeriodicRestart.Time=[TimeSpan]::Zero
    $manager.CommitChanges()
} finally {$manager.Dispose()}
$runtimeReaders=@(Get-IisRuntimeReaders $c)
Protect-IisDirectory $root 'ReadAndExecute' 'ReadAndExecute'
Protect-IisDirectory $private
Protect-IisDirectory $state 'ReadAndExecute'
Protect-IisDirectory (Join-Path $state 'platform-owners') 'ReadAndExecute' 'Modify'
$ownerPolicyPath=Get-IisOwnerPolicyPath $c
$localRecords = if ($SecretsFile) { Get-Content -LiteralPath $SecretsFile -Raw | ConvertFrom-Json }
elseif (Test-Path -LiteralPath (Join-Path $private 'identity.json')) { [pscustomobject]@{ identity = Read-IisLocalIdentity $c $private } }
else { $null }
$ownerEnrollment = [pscustomobject]@{ owner_count = 0; changed = $false }
if ($localRecords -and $localRecords.identity) {
    $ownerEnrollment=Sync-IisPlatformOwnerPolicy $c $localRecords.identity $declaredOwners {
        if(-not $databaseAccess){throw 'Initial owner enrollment requires a verified policy in the installation identity record.'}
        Read-IisOwnerBindings $c $databaseAccess
    }
} elseif (Test-Path -LiteralPath $ownerPolicyPath) {
    $existingPolicy = Read-IisOwnerJson $ownerPolicyPath
    $ownerEnrollment = [pscustomobject]@{ owner_count = @($existingPolicy.owners).Count; changed = $false }
}
if($declaredOwners){
    $installedDeclaration=Join-Path $state 'platform-owners/declaration.json'
    $declarationJson=Iis-Json $declaredOwners
    if(-not(Test-Path -LiteralPath $installedDeclaration) -or [IO.File]::ReadAllText($installedDeclaration) -cne $declarationJson){Write-IisAtomic $installedDeclaration $declarationJson}
    $c | Add-Member -NotePropertyName platform_owner_declaration_file -NotePropertyValue $installedDeclaration -Force
}
if($databaseAccess){$c | Add-Member -NotePropertyName database_access_file -NotePropertyValue ([IO.Path]::GetFullPath($AccessConfiguration)) -Force}
$c | Add-Member -NotePropertyName platform_owner_policy_file -NotePropertyValue $ownerPolicyPath -Force
foreach($leaf in 'keys','logs','output'){Protect-IisDirectory (Join-Path $state $leaf) 'Modify'}
Protect-IisDirectory $web 'ReadAndExecute' 'Modify'
Grant-IisRuntimeReaders $web $runtimeReaders
Protect-IisDirectory (Join-Path $root 'receipts') 'ReadAndExecute' 'Modify'
if($c.environment.LAPLACE_DATA){
    $acl=Get-Acl -LiteralPath $c.environment.LAPLACE_DATA
    $acl.AddAccessRule([Security.AccessControl.FileSystemAccessRule]::new(('IIS APPPOOL\'+$c.pool),'ReadAndExecute','ContainerInherit,ObjectInherit','None','Allow'))
    Set-Acl -LiteralPath $c.environment.LAPLACE_DATA -AclObject $acl
}
Write-IisAtomic (Join-Path $state 'postgres-root.crt') $c.database.certificate
foreach($entry in $chessAccess){
    if($entry.Directory){$null=New-Item -ItemType Directory -Path $entry.Path -Force}
    $acl=Get-Acl -LiteralPath $entry.Path
    $inheritance=if($entry.Directory){'ContainerInherit,ObjectInherit'}else{'None'}
    $acl.AddAccessRule([Security.AccessControl.FileSystemAccessRule]::new(('IIS APPPOOL\'+$c.pool),$entry.Rights,$inheritance,'None','Allow'))
    Set-Acl -LiteralPath $entry.Path -AclObject $acl
}
$release=Join-Path $web ('releases/'+$c.revision)
if(Test-Path -LiteralPath $release){$null=Test-IisPackage $release}else{
    $null=New-Item -ItemType Directory -Path $release -Force
    Copy-Item -Path (Join-Path $c.publish '*') -Destination $release -Recurse -Force
    $null=Test-IisPackage $release
}
$webConfig=Join-Path $web 'web.config'
$oldConfig=if(Test-Path $webConfig){Get-Content $webConfig -Raw}else{$null}
$runtime=New-IisRuntimeConfig $release $state $runtimeReaders
Write-IisPublicAtomic $webConfig (Get-IisWebConfig $c.revision $state $runtime) $runtimeReaders
foreach($file in 'Install-IisRuntime.ps1','iis-runtime.ps1','iis-access.ps1','iis-owner-lifecycle.ps1','database-connection.ps1','Publish-IisRuntime.ps1'){Copy-Item -LiteralPath (Join-Path $PSScriptRoot $file) -Destination (Join-Path $private $file) -Force}
foreach($file in 'iis-access.ps1','iis-runtime.ps1','database-connection.ps1','Publish-IisRuntime.ps1'){Copy-Item -LiteralPath (Join-Path $PSScriptRoot $file) -Destination (Join-Path $root $file) -Force}
$c.publish=$release
Write-IisAtomic (Join-Path $root 'installation.json') (Iis-Json $c)
Write-IisAtomic (Join-Path $private 'installation.json') (Iis-Json $c)
if($localRecords -and $localRecords.api -and $localRecords.identity){
    $values=Get-IisEnvironment $c $localRecords
    $manager=[Microsoft.Web.Administration.ServerManager]::new()
    try {
        $pool=$manager.ApplicationPools[$c.pool]
        $collection=$pool.GetCollection('environmentVariables')
        $current=@{};foreach($item in $collection){$current[[string]$item['name']]=[string]$item['value']}
        $changed=$current.Count -ne $values.Count
        foreach($key in $values.Keys){if($current[$key] -cne $values[$key]){$changed=$true}}
        if($changed){
            $collection.Clear()
            foreach($key in $values.Keys){$entry=$collection.CreateElement('add');$entry['name']=$key;$entry['value']=$values[$key];$null=$collection.Add($entry)}
            $manager.CommitChanges()
        }
    } finally {$manager.Dispose()}
}
$manager=[Microsoft.Web.Administration.ServerManager]::new()
try {
    $uri=[Uri]$c.origin;$binding='*:'+$uri.Port+':'+$uri.DnsSafeHost
    $site=$manager.Sites[$c.site]
    if(-not $site){$site=$manager.Sites.Add($c.site,'https',$binding,$web);$site.ServerAutoStart=$false}
    elseif($site.Applications['/'].VirtualDirectories['/'].PhysicalPath -ne $web){throw 'Existing site points outside the declared installation.'}
    $site.Applications['/'].ApplicationPoolName=$c.pool
    if(-not @($site.Bindings | Where-Object {$_.Protocol -eq 'https' -and $_.BindingInformation -eq $binding}).Count){$null=$site.Bindings.Add($binding,'https')}
    foreach($https in $site.Bindings | Where-Object {$_.Protocol -eq 'https' -and $_.BindingInformation -eq $binding}){$https.SslFlags=[Microsoft.Web.Administration.SslFlags]::Sni}
    $anonymous=$manager.GetApplicationHostConfiguration().GetSection('system.webServer/security/authentication/anonymousAuthentication',$c.site)
    $anonymous['enabled']=$true;$anonymous['userName']=''
    $manager.CommitChanges()
} finally {$manager.Dispose()}
if($databaseAccess){
    & "$PSScriptRoot/Invoke-IisDatabase.ps1" -Installation (Join-Path $root 'installation.json') -AccessConfiguration $AccessConfiguration -MigrationRuntime (Join-Path $release 'migrations/Laplace.Migrations.dll') -Database application -Operation repair -InstalledCredentials
}
try{
    $preProbe=Invoke-WebRequest ($c.origin.TrimEnd('/')+'/health') -NoProxy -SkipHttpErrorCheck -TimeoutSec 5
    if([int]$preProbe.StatusCode -eq 503 -and [string]$preProbe.Content -match '0x800704e7'){
        & "$env:windir\System32\iisreset.exe" /restart 2>&1 | Out-Null
    }
}catch{}
$manager=[Microsoft.Web.Administration.ServerManager]::new()
try{if($manager.ApplicationPools[$c.pool].State -ne 'Started'){$null=$manager.ApplicationPools[$c.pool].Start()};$manager.Sites[$c.site].ServerAutoStart=$true;$manager.CommitChanges();if($manager.Sites[$c.site].State -ne 'Started'){$null=$manager.Sites[$c.site].Start()}}finally{$manager.Dispose()}
try {
    $verified=$null
    $verificationBearer=Get-IisVerificationBearer $c
    for($attempt=0;$attempt -lt 12;$attempt++){
        try{$verified=Test-IisEndpoint $c -Manifest $manifest -Bearer $verificationBearer;break}catch{if($attempt -eq 11){throw};Start-Sleep -Seconds 2}
    }
    $manager=[Microsoft.Web.Administration.ServerManager]::new()
    try{$null=$manager.ApplicationPools[$c.pool].Recycle()}finally{$manager.Dispose()}
    for($attempt=0;$attempt -lt 12;$attempt++){
        try{$verified=Test-IisEndpoint $c -Manifest $manifest -Bearer $verificationBearer;break}catch{if($attempt -eq 11){throw};Start-Sleep -Seconds 2}
    }
    $verified.pool_restart='passed'
}catch{
    if($oldConfig){Write-IisAtomic $webConfig $oldConfig}
    throw
}
if($c.legacy_site){$manager=[Microsoft.Web.Administration.ServerManager]::new();try{$legacy=$manager.Sites[$c.legacy_site];if($legacy){if($legacy.State -eq 'Started'){$null=$legacy.Stop()};$legacy.ServerAutoStart=$false;$manager.CommitChanges()}}finally{$manager.Dispose()}}
$machine=@(Get-Content -LiteralPath $c.machine_env | Where-Object {$_ -notmatch '^LAPLACE_(IIS_SITE|IIS_POOL|IIS_API|IIS_INSTALLATION|PUBLIC_BASE_URL)='})
$settings=@{LAPLACE_IIS_SITE=$c.site;LAPLACE_IIS_POOL=$c.pool;LAPLACE_IIS_API=$web;LAPLACE_PUBLIC_BASE_URL=$c.origin;LAPLACE_IIS_INSTALLATION=(Join-Path $root 'installation.json')}
foreach($key in $settings.Keys){$machine+=$key+'='+$settings[$key]}
Write-IisAtomic $c.machine_env (($machine -join "`r`n")+"`r`n")
$verified.revision=$c.revision;$verified.credential_source='host-local';$verified.legacy_site_retired=$c.legacy_site
$verified.owner_count=$ownerEnrollment.owner_count;$verified.owner_policy_changed=$ownerEnrollment.changed
$verified.owner_authority=if($databaseAccess){'application-repair-and-check-passed'}else{'policy-persisted'}
$receiptPath=Join-Path $root ('receipts/setup-'+[DateTime]::UtcNow.ToString('yyyyMMddTHHmmssZ')+'.json')
Write-IisAtomic $receiptPath (Iis-Json $verified)
Write-IisPublicAtomic $selection (Iis-Json @{revision=$c.revision}) $runtimeReaders
Write-Host "Installed and verified $($c.origin). Receipt: $receiptPath"
