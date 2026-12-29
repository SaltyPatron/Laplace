#Requires -Version 7
[CmdletBinding()]
param([string]$Installation,[string]$ReceiptDirectory,[switch]$Browser,[string]$BrowserChannel='msedge',
      [pscustomobject]$DesktopInventory)
$ErrorActionPreference='Stop'
. "$PSScriptRoot/../../scripts/win/machine-env.ps1"
. "$PSScriptRoot/iis-runtime.ps1"
if(-not $Installation){$Installation=$env:LAPLACE_IIS_INSTALLATION}
if(-not $Installation){throw 'Declare LAPLACE_IIS_INSTALLATION or -Installation.'}
$c=Read-IisInstallation $Installation
$web=Join-Path $c.directory 'web'
$lock=$null
try{
    $lock=[IO.File]::Open((Join-Path $web '.publication.lock'),'Open','Read','None')
    $active=Get-Content -LiteralPath (Join-Path $web 'active.json') -Raw|ConvertFrom-Json
    if($active.revision -notmatch '^[a-f0-9]{7,64}$'){throw 'Invalid installed IIS release selection.'}
    $release=Join-Path $web ('releases/'+$active.revision)
    $manifest=Test-IisPackage $release
    if($manifest.revision -cne $active.revision){throw 'Installed release and package identities disagree.'}
    [xml]$configuration=Get-Content -LiteralPath (Join-Path $web 'web.config') -Raw
    $expected='.\releases\'+$active.revision+'\Laplace.Endpoints.OpenAICompat.exe'
    if($configuration.configuration.'system.webServer'.aspNetCore.processPath -cne $expected -or
       $configuration.configuration.'system.webServer'.aspNetCore.hostingModel -ne 'inprocess'){
        throw 'ANCM does not select the declared installed release.'
    }
    $bearer=Get-IisVerificationBearer $c
    $result=Test-IisEndpoint $c -Manifest $manifest -Bearer $bearer
    if($PSBoundParameters.ContainsKey('DesktopInventory')){
        if($DesktopInventory.passed -ne $true -or $DesktopInventory.host -ine $c.database.host -or
           $DesktopInventory.substrates.Count -ne 1 -or
           $DesktopInventory.substrates[0].database -cne $c.database.substrate_database -or
           $DesktopInventory.serving.release -cne $manifest.revision -or
           $DesktopInventory.serving.engine_sha256 -ine $result.serving.engine_sha256){
            throw 'Database verification and live IIS verification selected different installations.'
        }
        $result.installed_extension=$DesktopInventory.substrates[0].extension
        $result.installed_cluster=$DesktopInventory.cluster
        $result.installed_uci=$DesktopInventory.uci.status
    }
    $result.revision=$manifest.revision
    $result.release=$release
    $result.package_integrity='passed'
    $result.hosting='installed IIS / ANCM in-process'
    if(-not $ReceiptDirectory){$ReceiptDirectory=Join-Path $env:LAPLACE_WORK 'operations'}
    [void][IO.Directory]::CreateDirectory($ReceiptDirectory)
    if($Browser){
        $saved=$env:LAPLACE_VERIFICATION_TOKEN
        try {
            $env:LAPLACE_VERIFICATION_TOKEN=$bearer
            & node (Join-Path $PSScriptRoot '../../web/scripts/verify-live-runtime.mjs') --base $c.origin --output $ReceiptDirectory --channel $BrowserChannel --revision $active.revision
        } finally { $env:LAPLACE_VERIFICATION_TOKEN=$saved }
        if($LASTEXITCODE -ne 0){throw 'Installed browser verification failed; see browser.json in the receipt directory.'}
        $result.browser_receipt=Join-Path $ReceiptDirectory 'browser.json'
    }
    $receipt=Join-Path $ReceiptDirectory ('iis-verification-'+[DateTime]::UtcNow.ToString('yyyyMMddTHHmmssfffffffZ')+'.json')
    Write-IisAtomic $receipt (Iis-Json $result)
    $result.receipt=$receipt
    $result|ConvertTo-Json -Depth 6
}finally{if($lock){$lock.Dispose()}}
