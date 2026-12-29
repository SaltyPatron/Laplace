#Requires -Version 7
$ErrorActionPreference='Stop'
. "$PSScriptRoot/../deploy/windows/iis-runtime.ps1"
$work=Join-Path ([IO.Path]::GetTempPath()) ('iis-cache-closure-'+[Guid]::NewGuid().ToString('N'))
$files=@()
$names=@('tier0.bin','tier0.flags','tier0.flags.layout','tier0.highway','tier0.chess','tier0.math')
foreach($component in @('','cli','uci','migrations')) {
    $share=Join-Path (Join-Path $work $component) 'share/laplace'
    $null=New-Item -ItemType Directory -Path $share -Force
    foreach($name in $names) {
        $path=Join-Path $share $name
        [IO.File]::WriteAllBytes($path,[byte[]]@(1,2,3,4))
        $files+=$path
    }
}
Test-IisCacheClosure $work
foreach($path in $files) {
    $bytes=[IO.File]::ReadAllBytes($path)
    Remove-Item -LiteralPath $path
    $caught=$false
    try {Test-IisCacheClosure $work} catch {
        if($_.Exception.Message -notlike 'Incomplete IIS cache:*'){throw}
        $caught=$true
    } finally {[IO.File]::WriteAllBytes($path,$bytes)}
    if(-not $caught){throw "Missing cache was accepted: $path"}
}
foreach($component in 'cli','uci','migrations') {
  foreach($name in $names) {
    $path=Join-Path $work "$component/share/laplace/$name"
    [IO.File]::WriteAllBytes($path,[byte[]]@(4,3,2,1))
    $caught=$false
    try {Test-IisCacheClosure $work} catch {
        if($_.Exception.Message -notlike 'IIS cache differs*'){throw}
        $caught=$true
    } finally {[IO.File]::WriteAllBytes($path,[byte[]]@(1,2,3,4))}
    if(-not $caught){throw "Mismatched cache was accepted: $component"}
  }
}
Test-IisCacheClosure $work
Write-Host 'API, CLI, UCI and migrations must carry identical Tier-0, highway, chess and math caches.'
