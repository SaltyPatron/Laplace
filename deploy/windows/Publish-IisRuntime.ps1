#Requires -Version 7
[CmdletBinding()]
param([string]$Installation,[Parameter(Mandatory)][string]$Package,[switch]$Force)
$ErrorActionPreference='Stop'
if(-not $Installation -and -not $env:LAPLACE_IIS_INSTALLATION){
    if(Test-Path -LiteralPath (Join-Path $PSScriptRoot 'installation.json')){
        $Installation=Join-Path $PSScriptRoot 'installation.json'
    }else{
        . "$PSScriptRoot/../../scripts/win/machine-env.ps1"
    }
}
if(-not $Installation){$Installation=$env:LAPLACE_IIS_INSTALLATION}
if(-not $Installation){throw 'No IIS installation is configured. Use -Installation for initial setup.'}
. "$PSScriptRoot/iis-runtime.ps1"
. "$PSScriptRoot/iis-access.ps1"
$c=Read-IisInstallation $Installation
. "$PSScriptRoot/../../scripts/win/machine-env.ps1"
. (Join-Path $env:LAPLACE_SRC 'Laplace-Operations/installation/storage.ps1')
$storageOperation=Enter-DesktopStorageOperation
try {
Add-Type -Path "$env:windir/System32/inetsrv/Microsoft.Web.Administration.dll"
function Restart-PublishedIisPool {
    $principal=[Security.Principal.WindowsPrincipal]::new([Security.Principal.WindowsIdentity]::GetCurrent())
    if($principal.IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)){
        $manager=[Microsoft.Web.Administration.ServerManager]::new()
        try {
            $pool=$manager.ApplicationPools[$c.pool]
            if(-not $pool){throw "The declared IIS pool is missing: $($c.pool)"}
            if($pool.State -eq 'Stopped'){$null=$pool.Start()}else{$null=$pool.Recycle()}
            return
        }finally{$manager.Dispose()}
    }
    $offline=Join-Path (Join-Path $c.directory 'web') 'app_offline.htm'
    $origin=$c.origin.TrimEnd('/')
    $token='laplace-restart-'+[Guid]::NewGuid().ToString('N')
    $marker="<!doctype html><html><body>Application restarting. <!-- $token --></body></html>"
    $markerStream=$null;$created=$false;$observed=$false
    try {
        $markerStream=[IO.File]::Open($offline,'CreateNew','Write','Read')
        $created=$true
        $bytes=[Text.Encoding]::UTF8.GetBytes($marker)
        $markerStream.Write($bytes,0,$bytes.Length)
        $markerStream.Flush($true)
        $markerStream.Dispose()
        $markerStream=$null
        $lastStatus=0;$lastBody=''
        for($attempt=0;$attempt -lt 15;$attempt++){
            $response=Invoke-WebRequest $origin -NoProxy -SkipHttpErrorCheck -TimeoutSec 10
            $lastStatus=[int]$response.StatusCode;$lastBody=[string]$response.Content
            if($lastBody.Contains($token)){$observed=$true;break}
            Start-Sleep -Milliseconds 200
        }
        if(-not $observed){
            if($lastStatus -eq 503 -and $lastBody -match '0x800704e7'){
                throw "IIS worker for pool '$($c.pool)' is wedged in AspNetCoreModuleV2 shutdown (HTTP 503.0 / 0x800704e7) and cannot process app_offline.htm without elevation; run elevated: pwsh -NoProfile -File `"$PSScriptRoot/Install-IisRuntime.ps1`" -Installation `"$Installation`" -Operation Repair"
            }
            throw 'IIS did not serve the restart marker; the selected website has not confirmed the restart.'
        }
    }finally{
        if($markerStream){$markerStream.Dispose()}
        if($created){
            if([IO.File]::ReadAllText($offline) -cne $marker){throw 'The offline marker changed during restart; it was preserved for inspection.'}
            Remove-Item -LiteralPath $offline -ErrorAction Stop
        }
    }
}
$localPublication=(Get-IisDatabaseAuthentication $c) -eq 'sspi'
$check=if($localPublication){
    $null=Assert-IisLocalPublisher $c
    @{LocalPublication=$true}
}else{
    @{Bearer=Get-IisVerificationBearer $c}
}
$manifest=Test-IisPackage $Package
if($manifest.revision -notmatch '^[a-f0-9]{7,64}$'){throw 'Invalid package revision.'}
$catalogRevision=if($manifest.PSObject.Properties['engine_catalog_revision']){$manifest.engine_catalog_revision}
$abiLibraries = foreach ($component in @('','cli','uci','migrations')) {
    Join-Path (Join-Path $Package $component) 'laplace_engine_abi.dll'
}
& "$PSScriptRoot/Test-NativeSqlCatalog.ps1" -Library $abiLibraries -CatalogRevision $catalogRevision
$web=Join-Path $c.directory 'web';$target=Join-Path $web ('releases/'+$manifest.revision)
$lock=[IO.File]::Open((Join-Path $web '.publication.lock'),'OpenOrCreate','ReadWrite','None')
try {
    $readers=@(Get-IisRuntimeReaders $c)
    if(Test-Path $target){
        $null=Test-IisPackage $target
        Grant-IisRuntimeReaders $target $readers -Recurse
    }else{
        $null=New-Item -ItemType Directory -Path $target -Force
        Grant-IisRuntimeReaders $target $readers
        Copy-IisArtifactTree $Package $target
        Grant-IisRuntimeReaders $target $readers -Recurse
        $null=Test-IisPackage $target
    }
    $config=Join-Path $web 'web.config';$previous=Get-Content -LiteralPath $config -Raw
    $state=Join-Path $c.directory 'state'
    $runtime=New-IisRuntimeConfig $target $state $readers
    $desired=Get-IisWebConfig $manifest.revision $state $runtime
    $changed=$previous -cne $desired
    try {
        if ($changed) { Write-IisPublicAtomic $config $desired $readers }
        # ANCM hosts the runtime inside the worker. Select a fresh worker after
        # changing its executable, including when returning to the prior release.
        if ($changed -or $Force) { Restart-PublishedIisPool }
        else { Write-Host 'IIS package and configuration unchanged: app pool recycling skipped; verifying the running application.' }
        for($i=0;$i -lt 12;$i++){
            try{$result=Test-IisEndpoint $c -Manifest $manifest @check;break}catch{if($i -eq 11){throw};Start-Sleep -Seconds 2}
        }
    } catch {
        if ($changed) {
            Write-IisPublicAtomic $config $previous $readers
            Restart-PublishedIisPool
        }
        throw
    }
    $result.revision=$manifest.revision
    $result.activation=if ($changed -or $Force) {'restarted'} else {'reused'}
    $receipt=Join-Path $c.directory ('receipts/publication-'+[DateTime]::UtcNow.ToString('yyyyMMddTHHmmssZ')+'.json')
    Write-IisAtomic $receipt (Iis-Json $result)
    Write-IisPublicAtomic (Join-Path $web 'active.json') (Iis-Json @{revision=$manifest.revision}) $readers
    Write-Host "Published $($manifest.revision) at $($c.origin) with $($result.scope) checks. Receipt: $receipt"
    if($localPublication){Write-Host 'Run Verify-IisApplication.ps1 separately for authenticated API storage proofs and the remote chess controller.'}
} finally {$lock.Dispose()}
} finally { Exit-DesktopStorageOperation -Operation $storageOperation -Iis $c }
