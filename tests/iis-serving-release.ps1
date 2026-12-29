#Requires -Version 7
$ErrorActionPreference='Stop'
. "$PSScriptRoot/../deploy/windows/iis-runtime.ps1"

# Header contract only. Publication exercises the actual bound module.
$manifest=@{revision='a'*64;files=@(@{path='laplace_engine_abi.dll';sha256='b'*64})}
$fresh=@{'X-Laplace-Release'=@($manifest.revision);'X-Laplace-Engine-Sha256'=@('B'*64)}
$checked=Assert-IisServingRelease $manifest $fresh
if($checked.release -cne $manifest.revision -or $checked.engine_sha256 -ine $manifest.files[0].sha256){throw 'Lossy serving receipt'}
foreach($case in 'missing','oldWorker','oldEngine','duplicate'){
    $headers=$fresh.Clone()
    switch($case){
        missing {$headers.Clear()}
        oldWorker {$headers['X-Laplace-Release']='c'*64}
        oldEngine {$headers['X-Laplace-Engine-Sha256']='d'*64}
        duplicate {$headers['X-Laplace-Release']+=@($manifest.revision)}
    }
    $rejected=$false
    try { $null=Assert-IisServingRelease $manifest $headers }
    catch { $rejected=$true }
    if(-not $rejected){throw "Accepted invalid runtime identity ($case)"}
}
Write-Host 'IIS serving release header contract passed.'
