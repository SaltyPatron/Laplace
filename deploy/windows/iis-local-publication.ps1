# Ordinary publication on the installed SSPI workstation uses the Windows
# deployer. Service identity verification remains an explicit operation.
function Assert-IisLocalPublisher($Config) {
    if((Get-IisDatabaseAuthentication $Config) -ne 'sspi' -or $Config.host -ine $env:COMPUTERNAME -or
       $Config.database.host -ine $env:COMPUTERNAME -or
       $Config.deployer_sid -cne [Security.Principal.WindowsIdentity]::GetCurrent().User.Value){
        throw 'Local publication requires the enrolled Windows deployer and local SSPI databases.'
    }
    $access=Get-Content -LiteralPath $Config.database_access_file -Raw | ConvertFrom-Json
    if($access.authentication -cne 'sspi' -or $access.database_host -ine $Config.host -or
       $access.port -ne $Config.database.port -or $access.admin_role -notmatch '^[A-Za-z0-9_-]+$'){
        throw 'Local publication and installation database access disagree.'
    }
    foreach($field in 'application_database','substrate_database','application_role','substrate_role'){
        if($access.$field -cne $Config.database.$field -or $access.$field -notmatch '^[A-Za-z0-9_-]+$'){
            throw "Local publication and installation disagree on $field."
        }
    }
    $access
}

function Test-IisLocalStorage($Config) {
    $access=Assert-IisLocalPublisher $Config
    $saved=@{}
    foreach($entry in @(Get-ChildItem Env: | Where-Object Name -Like 'PG*')){
        $saved[$entry.Name]=$entry.Value
        Remove-Item -LiteralPath ('Env:'+$entry.Name)
    }
    try{
        $env:PGSSLMODE='verify-full'
        $env:PGSSLROOTCERT=$access.root_certificate
        $env:PGREQUIREAUTH='sspi'
        $env:PGCONNECT_TIMEOUT='10'
        foreach($database in $access.substrate_database,$access.application_database){
            $query="SELECT current_user, current_database(), ssl FROM pg_stat_ssl WHERE pid=pg_backend_pid();"
            if($database -ceq $access.substrate_database){
                $query+=" SELECT public.laplace_text(public.laplace_text_id('Laplace deployment validation.'));"
            }
            $rows=@($query | & $access.psql -X -w -h $access.database_host -p $access.port -U $access.admin_role -d $database -Atq -v ON_ERROR_STOP=1 -f - 2>&1)
            if($LASTEXITCODE -or $rows[0] -cne "$($access.admin_role)|$database|t"){
                throw "Local publication failed authenticated TLS readback of $database."
            }
            if($database -ceq $access.substrate_database -and $rows[1] -cne 'Laplace deployment validation.'){
                throw 'The local PostgreSQL extension failed text recomposition.'
            }
        }
    }finally{
        foreach($entry in @(Get-ChildItem Env: | Where-Object Name -Like 'PG*')){Remove-Item -LiteralPath ('Env:'+$entry.Name)}
        foreach($name in $saved.Keys){[Environment]::SetEnvironmentVariable($name,$saved[$name])}
    }
}

function Test-IisProtectedRoutes([string]$Base) {
    foreach($route in 'op','explore/storage-proof','explore/decompose'){
        $result=Invoke-WebRequest "$Base/v1/$route" -Method Post -ContentType application/json -Body '{}' -SkipHttpErrorCheck -MaximumRedirection 0 -NoProxy -TimeoutSec 20
        if([int]$result.StatusCode -ne 401){throw "Expected an authentication challenge on /v1/$route."}
    }
}
