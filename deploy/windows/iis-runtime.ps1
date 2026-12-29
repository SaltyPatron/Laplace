# Shared data validation for setup, credential rendering and ordinary publication.
$ErrorActionPreference='Stop'
. "$PSScriptRoot/database-connection.ps1"
. "$PSScriptRoot/iis-local-publication.ps1"
function Invoke-IisNativeCommand([string]$FilePath,[string[]]$Arguments,[int]$MaxSuccessExitCode=0) {
    # These callers pass pool/site names and paths, never credential arguments.
    # Own native exit policy locally so redirected stderr and the actual return
    # code survive regardless of the caller's PSNativeCommand preference.
    $PSNativeCommandUseErrorActionPreference=$false
    $output=@(& $FilePath @Arguments 2>&1)
    $code=$LASTEXITCODE
    if($code -lt 0 -or $code -gt $MaxSuccessExitCode){
        throw "Native IIS publication command failed (exit $code): $FilePath $($Arguments -join ' ')`n$($output -join [Environment]::NewLine)"
    }
    return $output
}
function Get-IisDatabaseAuthentication($c) {
    $authentication=if($c.database.PSObject.Properties['authentication']){$c.database.authentication}else{'scram'}
    Get-LaplaceWindowsDatabaseAuthentication @{host=$c.database.host;authentication=$authentication}
}
function Read-IisInstallation([string]$Path) {
    $c=Get-Content -LiteralPath $Path -Raw | ConvertFrom-Json
    if($c.version -ne 1 -or $c.host -ne $env:COMPUTERNAME.ToLowerInvariant()){throw 'IIS declaration version or host does not match.'}
    foreach($key in 'directory','publish','machine_env') {
        if(-not [IO.Path]::IsPathFullyQualified($c.$key)){throw "Declare an absolute $key path."}
    }
    if([IO.Path]::GetFullPath($c.directory).TrimEnd('\') -eq [IO.Path]::GetPathRoot($c.directory).TrimEnd('\')){throw 'The installation cannot be a volume root.'}
    foreach($key in 'site','pool'){if($c.$key -notmatch '^[a-zA-Z0-9-]+$'){throw "Invalid $key."}}
    $uri=[Uri]$c.origin
    if(-not $uri.IsAbsoluteUri -or $uri.Scheme -ne 'https' -or $uri.UserInfo -or $uri.Query -or $uri.Fragment -or $uri.AbsolutePath -ne '/'){throw 'Declare an HTTPS origin for origin.'}
    if($c.revision -notmatch '^[a-f0-9]{7,64}$'){throw 'Declare the package revision.'}
    if($c.database.pool_max -lt 1 -or $c.database.port -lt 1 -or $c.database.port -gt 65535){throw 'Invalid database budget or port.'}
    $poolMinProp=$c.database.PSObject.Properties['pool_min']
    if($null -ne $poolMinProp -and $null -ne $poolMinProp.Value -and ([int]$poolMinProp.Value -lt 0 -or [int]$poolMinProp.Value -gt [int]$c.database.pool_max)){
        throw 'Invalid database minimum pool size.'
    }
    return $c
}
function Write-IisAtomic([string]$Path,[string]$Content) {
    $temp=$Path+'.'+[Guid]::NewGuid().ToString('N')+'.new'
    [IO.File]::WriteAllText($temp,$Content)
    [IO.File]::Move($temp,$Path,$true)
}
function Iis-Json($Value){ConvertTo-Json -InputObject $Value -Depth 16 -Compress}
function Copy-IisArtifactFile([string]$Source,[string]$Destination) {
    # Both sides are immutable release/artifact files. Hardlinks share their
    # storage without introducing a runtime dependency on another directory.
    $null=New-Item -ItemType Directory -Path ([IO.Path]::GetDirectoryName($Destination)) -Force
    if(Test-Path -LiteralPath $Destination -PathType Leaf){
        if((Get-FileHash -LiteralPath $Source).Hash -eq (Get-FileHash -LiteralPath $Destination).Hash){return}
        # Unlink the destination before replacing it; never modify an inode
        # shared with a previous immutable release.
        Remove-Item -LiteralPath $Destination -Force
    }
    try { $null=New-Item -ItemType HardLink -Path $Destination -Target $Source -ErrorAction Stop }
    catch { Copy-Item -LiteralPath $Source -Destination $Destination -ErrorAction Stop }
}
function Copy-IisArtifactTree([string]$Source,[string]$Destination,[string[]]$Exclude=@()) {
    foreach($file in Get-ChildItem -LiteralPath $Source -File -Recurse) {
        $relative=[IO.Path]::GetRelativePath($Source,$file.FullName)
        $normalized=$relative.Replace('\','/')
        if(@($Exclude | Where-Object {$normalized -eq $_ -or $normalized.StartsWith($_+'/')}).Count){continue}
        Copy-IisArtifactFile $file.FullName (Join-Path $Destination $relative)
    }
}
function Get-IisOwnerPolicyPath($c){Join-Path $c.directory 'state/platform-owners/policy.json'}
function ConvertTo-IisCanonicalOwnerPolicy($Policy){
    $owners=@($Policy.owners | Sort-Object -Property provider,issuer,subject -CaseSensitive | ForEach-Object {
        [ordered]@{provider=$_.provider;issuer=$_.issuer;subject=$_.subject;client_id=$_.client_id;verified_at=$_.verified_at}
    })
    Iis-Json ([ordered]@{version=$Policy.version;owners=$owners})
}
function Get-IisInstallationIdentityEnvironment($c,$Identity,[switch]$IncludeSecrets){
    $path=Get-IisOwnerPolicyPath $c
    if($c.PSObject.Properties['platform_owner_policy_file']){
        if($c.platform_owner_policy_file -cne $path -or -not(Test-Path -LiteralPath $path -PathType Leaf -ErrorAction Stop)){
            throw 'The declared installed owner policy file is missing or selects another location.'
        }
    }
    if(Test-Path -LiteralPath $path -ErrorAction Stop){
        try{
            $file=Get-Item -LiteralPath $path -ErrorAction Stop
            if($file.PSIsContainer -or $file.Length -gt 65536 -or ($file.Attributes -band [IO.FileAttributes]::ReparsePoint)){throw 'invalid file'}
            $policy=Get-Content -LiteralPath $path -Raw -ErrorAction Stop | ConvertFrom-Json -DateKind String -ErrorAction Stop
        }catch{throw 'The installed owner policy cannot be read as bounded private JSON.'}
        if($Identity.PSObject.Properties['platform_owner_policy'] -and $null -ne $Identity.platform_owner_policy -and
            (ConvertTo-IisCanonicalOwnerPolicy $Identity.platform_owner_policy) -cne (ConvertTo-IisCanonicalOwnerPolicy $policy)){throw 'Installed and credential-record owner policies disagree.'}
        $Identity=Iis-Json $Identity | ConvertFrom-Json -DateKind String
        $Identity | Add-Member platform_owner_policy $policy -Force
        $values=Get-IisIdentityEnvironment $Identity -IncludeSecrets:$IncludeSecrets
        $values.LAPLACE_PLATFORM_OWNER_POLICY_FILE=$path
        return $values
    }
    Get-IisIdentityEnvironment $Identity -IncludeSecrets:$IncludeSecrets
}
function Get-IisIdentityEnvironment($Identity,[switch]$IncludeSecrets) {
    $values=[ordered]@{}
    foreach($provider in 'google','microsoft'){
        $id=$Identity.("${provider}_client_id")
        if(-not ($id -is [string]) -or -not $id -or $id -match '[\x00-\x1f]'){throw 'Invalid provider client configuration.'}
        $values["LAPLACE_AUTH_$($provider.ToUpperInvariant())_CLIENT_ID"]=$id
        if($IncludeSecrets){
            $secret=$Identity.("${provider}_client_secret")
            if(-not ($secret -is [string]) -or -not $secret -or $secret -match '[\x00-\x1f]'){throw 'Invalid provider secret configuration.'}
            $values["LAPLACE_AUTH_$($provider.ToUpperInvariant())_CLIENT_SECRET"]=$secret
        }
    }
    if($Identity.PSObject.Properties['platform_owner_policy'] -and $null -ne $Identity.platform_owner_policy){
        $policy=$Identity.platform_owner_policy
        if($policy.version -cne 1 -or -not ($policy.owners -is [array]) -or $policy.owners.Count -gt 16){throw 'Invalid owner policy contract.'}
        $seen=[Collections.Generic.HashSet[string]]::new([StringComparer]::Ordinal)
        foreach($owner in $policy.owners){
            if($owner.provider -cnotin @('google','microsoft')){throw 'Invalid owner policy provider.'}
            foreach($field in 'issuer','subject','client_id','verified_at'){
                $value=$owner.$field
                if(-not ($value -is [string]) -or [string]::IsNullOrWhiteSpace($value) -or $value.Length -gt 4096 -or $value -match '[\x00-\x1f]'){throw 'Invalid owner policy binding.'}
            }
            if($owner.client_id -cne $Identity.("$($owner.provider)_client_id")){throw 'Owner policy belongs to a different provider client.'}
            $verified=[DateTimeOffset]::MinValue
            if($owner.verified_at -notmatch '(Z|[+-]\d\d:\d\d)$' -or -not [DateTimeOffset]::TryParse($owner.verified_at,[ref]$verified) -or $verified -gt [DateTimeOffset]::UtcNow){throw 'Invalid owner policy verification timestamp.'}
            $binding=Iis-Json @($owner.provider,$owner.issuer,$owner.subject)
            if(-not $seen.Add($binding)){throw 'Duplicate owner policy binding.'}
        }
        $json=Iis-Json $policy
        if([Text.Encoding]::UTF8.GetByteCount($json) -gt 65536){throw 'Owner policy exceeds its size limit.'}
        $values.LAPLACE_PLATFORM_OWNER_POLICY=$json
    }
    return $values
}
function Get-IisChessAccess($c) {
    if($c.chess.match_engines){
        $connector=$c.chess.match_engines.connector
        if(-not [IO.Path]::IsPathFullyQualified($connector) -or -not(Test-Path -LiteralPath $connector -PathType Leaf)){
            throw 'Match engines require an existing absolute connector executable.'
        }
        [pscustomobject]@{Path=(Split-Path -Parent $connector);Rights='ReadAndExecute';Directory=$true}
    }
    $file=$c.environment.LAPLACE_CHESS_ENV
    if(-not $file){return}
    if(-not [IO.Path]::IsPathFullyQualified($file) -or -not(Test-Path -LiteralPath $file -PathType Leaf)){throw 'LAPLACE_CHESS_ENV must name an existing absolute public configuration file.'}
    [pscustomobject]@{Path=$file;Rights='ReadAndExecute';Directory=$false}
    $executables=@('LAPLACE_STOCKFISH','LAPLACE_CUTECHESS','LAPLACE_CUTECHESS_GUI','LAPLACE_FASTCHESS','LAPLACE_ORDO','LAPLACE_LC0','LAPLACE_UCI','LAPLACE_ZSTD_LIBRARY')
    $files=@('LAPLACE_LC0_NET','LAPLACE_CUTECHESS_GUI_RECEIPT')
    $directories=@('LAPLACE_DATA','LAPLACE_SYZYGY','LAPLACE_CHESS_OPENINGS','LAPLACE_CHESS_BOOKS','LAPLACE_QT_BIN')
    foreach($line in [IO.File]::ReadLines($file)){
        if($line.TrimStart().StartsWith('#') -or -not $line.Contains('=')){continue}
        $key,$value=$line.Split('=',2);$key=$key.Trim();$value=$value.Trim().Trim('"',"'")
        if($key -match 'TOKEN|SECRET|PASSWORD|API_KEY'){throw 'The shared chess configuration must not contain credentials.'}
        if($key -notin ($executables+$files+$directories+@('LAPLACE_CHESS_LAB_DIR'))){continue}
        if(-not [IO.Path]::IsPathFullyQualified($value)){throw "Declare an absolute $key path."}
        if($key -eq 'LAPLACE_CHESS_LAB_DIR'){
            if([IO.Path]::GetFullPath($value).TrimEnd('\') -eq [IO.Path]::GetPathRoot($value).TrimEnd('\')){throw 'Chess job output cannot be a volume root.'}
            [pscustomobject]@{Path=$value;Rights='Modify';Directory=$true}
        }else{
            $kind=if($key -in $directories){'Container'}else{'Leaf'}
            if(-not(Test-Path -LiteralPath $value -PathType $kind)){throw "Declared $key is missing: $value"}
            $path=if($key -in $executables){Split-Path -Parent $value}else{$value}
            [pscustomobject]@{Path=$path;Rights='ReadAndExecute';Directory=($key -notin $files)}
        }
    }
}
function Get-IisPageAssets([string]$Html) {
    @([regex]::Matches($Html,'(?:src|href)="(/assets/[^"]+)"') | ForEach-Object {$_.Groups[1].Value} | Select-Object -Unique)
}
function Test-IisCacheClosure([string]$Path,[hashtable]$Digests) {
    $highway=if(Test-Path -LiteralPath (Join-Path $Path 'share/laplace/tier0.highway')){'tier0.highway'}else{'highway.bin'}
    foreach($name in 'tier0.bin','tier0.flags','tier0.flags.layout',$highway,'tier0.chess','tier0.math') {
        $expected=$null
        foreach($component in @('','cli','uci','migrations')) {
            $file=Join-Path (Join-Path $Path $component) ('share/laplace/'+$name)
            if(-not(Test-Path -LiteralPath $file -PathType Leaf)){throw "Incomplete IIS cache: $file"}
            $digest=(Get-FileHash -LiteralPath $file -Algorithm SHA256).Hash
            if ($null -ne $Digests) { $Digests[[IO.Path]::GetFullPath($file)]=$digest }
            if($expected -and $digest -ne $expected){throw "IIS cache differs between application components: $name ($component)"}
            $expected=$digest
        }
    }
}
function Test-IisNativeClosure([string]$Path,[hashtable]$Digests) {
    foreach($name in 'laplace.dll','laplace_engine_abi.dll','laplace.exe') {
        $expected=$null
        foreach($component in @('','cli','uci','migrations')) {
            $file=Join-Path (Join-Path $Path $component) $name
            if(-not(Test-Path -LiteralPath $file -PathType Leaf)){throw "Incomplete IIS native runtime: $file"}
            $digest=(Get-FileHash -LiteralPath $file -Algorithm SHA256).Hash
            if ($null -ne $Digests) { $Digests[[IO.Path]::GetFullPath($file)]=$digest }
            if($expected -and $digest -ne $expected){throw "Native runtime binary differs between application components: $name ($component)"}
            $expected=$digest
        }
    }
}
function Test-IisGrammarClosure([string]$Path,[hashtable]$Digests) {
    # Recipes read pgn, code, tables and PDFs through run-time grammars + PDFium; an Engine shipped without them
    # fails every such ingest (chess import, uploads, Riemann/PDF corpora), so each Engine-carrying component must hold the same bundle.
    foreach($name in 'libtree-sitter-pgn.dll','libtree-sitter-xml.dll','libtree-sitter-lp_words.dll','libtree-sitter-lp_tsv.dll','pdfium.dll','pdfium-LICENSES.txt') {
        $expected=$null
        foreach($component in @('','cli','uci')) {
            $file=Join-Path (Join-Path $Path $component) ('grammars/'+$name)
            if(-not(Test-Path -LiteralPath $file -PathType Leaf)){throw "Incomplete IIS grammar bundle: $file"}
            $digest=(Get-FileHash -LiteralPath $file -Algorithm SHA256).Hash
            if ($null -ne $Digests) { $Digests[[IO.Path]::GetFullPath($file)]=$digest }
            if($expected -and $digest -ne $expected){throw "Grammar differs between application components: $name ($component)"}
            $expected=$digest
        }
    }
}
function Test-IisPackage([string]$Path) {
    # Reuse the hashes just measured for closure comparisons. A new
    # package verification always starts with an empty map.
    $digests=@{}
    Test-IisCacheClosure $Path $digests
    Test-IisNativeClosure $Path $digests
    Test-IisGrammarClosure $Path $digests
    foreach($file in 'migrations/Laplace.Migrations.dll','migrations/Laplace.Migrations.deps.json','migrations/Laplace.Migrations.runtimeconfig.json') {
        if(-not(Test-Path -LiteralPath (Join-Path $Path $file) -PathType Leaf)){throw "Incomplete IIS migration runtime: $file"}
    }
    if(-not @(Get-ChildItem -LiteralPath (Join-Path $Path 'migrations/db/schema') -Filter '*.sql' -File -ErrorAction SilentlyContinue).Count){throw 'The IIS migration runtime has no declared schema (db/schema).'}
    foreach($file in @('Laplace.Endpoints.OpenAICompat.exe','Laplace.Endpoints.OpenAICompat.dll','Laplace.Endpoints.OpenAICompat.runtimeconfig.json','wwwroot/index.html','laplace.dll','laplace_engine_abi.dll','laplace.exe','cli/Laplace.Cli.exe')) {
        if(-not(Test-Path -LiteralPath (Join-Path $Path $file) -PathType Leaf)){throw "Incomplete IIS package: $file"}
    }
    $manifest=Get-Content (Join-Path $Path 'iis-package.json') -Raw | ConvertFrom-Json
    if(-not $manifest.files -or $manifest.revision -notmatch '^[a-f0-9]{7,64}$'){throw 'Incomplete package manifest.'}
    if($manifest.components -contains 'uci'){
        foreach($file in 'laplace-uci.exe','laplace-uci.dll','laplace-uci.deps.json','laplace-uci.runtimeconfig.json','laplace.dll','laplace_engine_abi.dll','laplace.exe','stockfish-profiles.json','lc0-profiles.json','chess-ladder-release.json','cutechess-release.json','stockfish-release.json','zstd-release.json'){
            if(-not(Test-Path -LiteralPath (Join-Path $Path ('uci/'+$file)) -PathType Leaf)){throw "Incomplete IIS chess runtime: uci/$file"}
        }
    }
    if(Test-Path -LiteralPath (Join-Path $Path 'web.config')){throw 'The package contains a host-specific web.config; use New-IisPackage.ps1.'}
    $listed=@($manifest.files.path)
    foreach($required in 'Laplace.Endpoints.OpenAICompat.exe','Laplace.Endpoints.OpenAICompat.dll','cli\Laplace.Cli.exe'){
        if($required -notin $listed){throw "Untracked required package file: $required"}
    }
    $actual=@(Get-ChildItem -LiteralPath $Path -File -Recurse | Where-Object Name -NE 'iis-package.json' |
        ForEach-Object {[IO.Path]::GetRelativePath($Path,$_.FullName)})
    $listedSet=[Collections.Generic.HashSet[string]]::new([string[]]$listed,[StringComparer]::OrdinalIgnoreCase)
    $actualSet=[Collections.Generic.HashSet[string]]::new([string[]]$actual,[StringComparer]::OrdinalIgnoreCase)
    if($listedSet.Count -ne $listed.Count){throw 'The package manifest contains duplicate file paths.'}
    $missing=@($listed | Where-Object {-not $actualSet.Contains($_)})
    $unlisted=@($actual | Where-Object {-not $listedSet.Contains($_)})
    if($missing.Count -or $unlisted.Count){
        throw "Package files differ from the manifest. Missing ($($missing.Count)): $(($missing | Select-Object -First 20) -join ', '); unlisted ($($unlisted.Count)): $(($unlisted | Select-Object -First 20) -join ', ')."
    }
    $assets=Get-IisPageAssets (Get-Content -LiteralPath (Join-Path $Path 'wwwroot/index.html') -Raw)
    if(-not $assets){throw 'The UI entry point has no compiled asset references.'}
    foreach($asset in $assets){
        if(-not(Test-Path -LiteralPath (Join-Path $Path ('wwwroot/'+$asset.TrimStart('/'))) -PathType Leaf)){throw "Missing compiled UI asset: $asset"}
    }
    foreach($file in $manifest.files) {
        $target=[IO.Path]::GetFullPath((Join-Path $Path $file.path))
        if(-not $target.StartsWith([IO.Path]::GetFullPath($Path).TrimEnd('\')+'\',[StringComparison]::OrdinalIgnoreCase)){throw 'Package member escapes the package.'}
        $actualHash=$digests[$target]
        if(-not $actualHash){$actualHash=(Get-FileHash -LiteralPath $target -Algorithm SHA256).Hash}
        if($actualHash -ne $file.sha256){throw "Package digest mismatch: $($file.path)"}
    }
    return $manifest
}
function Get-IisEnvironment($c,$records) {
    $state=Join-Path $c.directory 'state'
    $values=[ordered]@{}
    foreach($item in $c.environment.PSObject.Properties){
        if($item.Name -notmatch '^(LAPLACE_|ASPNETCORE_|DOTNET_|OMP_|MKL_)' -or $item.Name -match 'TOKEN|SECRET|PASSWORD|AUTH_DEV_PRINCIPAL|API_KEY|PLATFORM_OWNER_POLICY'){throw 'Public environment must contain only non-secret runtime configuration.'}
        $values[$item.Name]=[string]$item.Value
    }
    foreach($item in @(@('substrate','substrate_database','substrate_role','LAPLACE_DB'),@('appdb','application_database','application_role','LAPLACE_APP_DB'))) {
        $authentication=Get-IisDatabaseAuthentication $c
        $poolMinProp=$c.database.PSObject.Properties['pool_min']
        $selection=@{host=$c.database.host;port=$c.database.port;database=$c.database.($item[1]);role=$c.database.($item[2]);pool_max=$c.database.pool_max;authentication=$authentication;root_certificate=(Join-Path $state 'postgres-root.crt')}
        if($null -ne $poolMinProp -and $null -ne $poolMinProp.Value){$selection['pool_min']=[int]$poolMinProp.Value}
        $record=if($authentication -eq 'sspi'){$null}else{$records.($item[0])}
        if($authentication -eq 'scram' -and $record.password -notmatch '^[a-f0-9]{64}$'){throw 'Invalid database credential contract.'}
        $values[$item[3]]=New-LaplaceWindowsDatabaseConnection $selection $record
    }
    if($records.api.operator_token -notmatch '^[a-f0-9]{64}$'){throw 'Missing runtime operator credential.'}
    $values.LAPLACE_OPERATOR_TOKEN=$records.api.operator_token
    $identityValues=Get-IisInstallationIdentityEnvironment $c $records.identity -IncludeSecrets
    # The API reads the canonical file at each startup; do not retain an older
    # JSON value in its pool environment after an ordinary operator update.
    if($identityValues.Contains('LAPLACE_PLATFORM_OWNER_POLICY_FILE')){$identityValues.Remove('LAPLACE_PLATFORM_OWNER_POLICY')}
    foreach($key in $identityValues.Keys){$values[$key]=$identityValues[$key]}
    $values.LAPLACE_PUBLIC_BASE_URL=$c.origin.TrimEnd('/')
    $values.LAPLACE_AUTH_MODE='identity';$values.LAPLACE_BILLING_STORE='postgres'
    $values.LAPLACE_DATA_PROTECTION_KEYS=Join-Path $state 'keys'
    $values.LAPLACE_LICHESS_CONTROL_CLIENT=Join-Path $state 'chess-client.json'
    if($c.chess.match_engines){
        $values.LAPLACE_CHESS_UCI_CONNECTOR=$c.chess.match_engines.connector
        $values.LAPLACE_CHESS_UCI_CONFIG=Join-Path $state 'engine-connections/connector.json'
    }
    return $values
}
function New-IisRuntimeConfig([string]$Release,[string]$StateDirectory,[string[]]$Readers) {
    if ($env:LAPLACE_IIS_READER -and $Readers) {
        # Grant execute access only to the verified package's public binary
        # directory. Its configuration and client credentials stay private.
        $bin=Split-Path -Parent $env:LAPLACE_IIS_READER
        $package=Get-Content -LiteralPath (Join-Path (Split-Path -Parent $bin) 'package.json') -Raw | ConvertFrom-Json
        if ($package.schema -cne 'laplace.modular-package/v1' -or (Split-Path -Leaf $bin) -ine 'bin' -or
            (Split-Path -Leaf $env:LAPLACE_IIS_READER) -ine 'lpm.exe') {throw 'Invalid IIS reader selection'}
        foreach ($binary in Get-ChildItem -LiteralPath $bin -Force) {
            $member='bin/'+$binary.Name
            if ($binary.PSIsContainer -or ($binary.Attributes -band [IO.FileAttributes]::ReparsePoint) -or
                $binary.Extension -notin '.exe','.dll' -or
                (Get-FileHash -LiteralPath $binary.FullName -Algorithm SHA256).Hash -ine $package.files.$member) {
                throw "Unverified IIS reader binary: $member"
            }
        }
        Grant-IisRuntimeReaders $bin $Readers -Recurse
    }
    # Keep non-secret paths beside the service state. Switching web.config
    # selects the executable and its configuration together, including rollback.
    $root=[IO.Path]::GetFullPath($Release)
    $share=Join-Path $root 'share/laplace'
    $highway=if(Test-Path -LiteralPath "$share/tier0.highway"){'tier0.highway'}else{'highway.bin'}
    $paths=[ordered]@{
        release=$root; engine=(Join-Path $root 'laplace.exe'); grammars=(Join-Path $root 'grammars')
        tier0=(Join-Path $share 'tier0.bin'); flags=(Join-Path $share 'tier0.flags')
        highway=(Join-Path $share $highway); chess=(Join-Path $share 'tier0.chess')
        recipes=(Join-Path $share 'recipes'); manifest=(Join-Path $share 'manifest')
        firmware=(Join-Path $share 'firmware/program.firmware')
        chess_firmware=(Join-Path $share 'firmware/chess.firmware')
    }
    foreach($file in $paths.Values){if(-not(Test-Path -LiteralPath $file)){throw "Missing IIS resource $file"}}
    $content=Iis-Json ([ordered]@{schema='laplace.config/v1';paths=$paths})
    $id=[Convert]::ToHexString([Security.Cryptography.SHA256]::HashData([Text.Encoding]::UTF8.GetBytes($content))).ToLowerInvariant()
    $file=Join-Path $StateDirectory "runtime-$id.json"
    if(-not(Test-Path -LiteralPath $file) -or [IO.File]::ReadAllText($file) -cne $content){
        if($Readers){Write-IisPublicAtomic $file $content $Readers}else{Write-IisAtomic $file $content}
    }
    foreach($name in 'laplace.exe','Laplace.Endpoints.OpenAICompat.exe'){
        $output=Invoke-IisNativeCommand (Join-Path $root $name) @('--config',$file,'--where')
        $selection=$output | ConvertFrom-Json
        if([IO.Path]::GetFullPath($selection.release) -ine $root -or [IO.Path]::GetFullPath($selection.configuration) -ine $file){
            throw "$name selected a different IIS release or configuration"
        }
        foreach($key in 'tier0','flags','highway','chess','recipes','manifest','grammars','firmware','engine'){
            if([IO.Path]::GetFullPath($selection.resolved.$key) -ine $paths[$key]){throw "$name selected a different IIS resource for $key"}
        }
    }
    return $file
}
function Get-IisWebConfig([string]$Revision,[string]$StateDirectory,[string]$RuntimeConfig) {
    $log=[Security.SecurityElement]::Escape((Join-Path $StateDirectory 'logs/iis'))
    $policy=[Security.SecurityElement]::Escape((Join-Path $StateDirectory 'workloads.json'))
    $selection=if($RuntimeConfig){'<environmentVariable name="LAPLACE_CONFIG" value="'+[Security.SecurityElement]::Escape($RuntimeConfig)+'" />'}else{''}
    if ($env:LAPLACE_IIS_READER) {
        $selection+='<environmentVariable name="LAPLACE_MCP_EXE" value="'+[Security.SecurityElement]::Escape($env:LAPLACE_IIS_READER)+'" />'
    }
    # A browser may still be running the preceding entry point. Only successful
    # publications with retained assets are eligible to serve its lazy imports.
    $root=Split-Path $StateDirectory -Parent
    $receipts=Join-Path $root 'receipts'
    if(Test-Path -LiteralPath $receipts -PathType Container){
        $retained=@(Get-ChildItem -LiteralPath $receipts -Filter 'publication-*.json' -File |
            Sort-Object Name -Descending | ForEach-Object {
                $prior=(Get-Content -LiteralPath $_.FullName -Raw | ConvertFrom-Json).revision
                if($prior -cmatch '^[a-f0-9]{7,64}$' -and $prior -ne $Revision -and
                   (Test-Path -LiteralPath (Join-Path $root "web/releases/$prior/wwwroot/assets") -PathType Container)){
                    $prior
                }
            } | Select-Object -Unique)
        if($retained.Count){
            $selection+='<environmentVariable name="LAPLACE_IIS_ASSET_RELEASES" value="'+($retained -join ',')+'" />'
        }
    }
    return '<configuration><system.webServer><handlers><add name="aspNetCore" path="*" verb="*" modules="AspNetCoreModuleV2" resourceType="Unspecified" /></handlers><aspNetCore processPath=".\releases\'+$Revision+'\Laplace.Endpoints.OpenAICompat.exe" hostingModel="inprocess" stdoutLogEnabled="true" stdoutLogFile="'+$log+'"><environmentVariables><environmentVariable name="LAPLACE_WORKLOAD_POLICY_FILE" value="'+$policy+'" />'+$selection+'</environmentVariables></aspNetCore></system.webServer></configuration>'
}
function Get-IisVerificationBearer($c) {
    # The interactive client's persistent key belongs to a different principal.
    if($env:LAPLACE_VERIFICATION_TOKEN){return $env:LAPLACE_VERIFICATION_TOKEN}
    $configFile=if($env:LAPLACE_DEVELOPMENT_INSTALLATION){$env:LAPLACE_DEVELOPMENT_INSTALLATION}else{Join-Path $env:LAPLACE_SRC 'Laplace-Operations/development/installation.json'}
    . (Join-Path (Split-Path -Parent $configFile) 'credentials.ps1')
    $config=Read-DevelopmentConfig $configFile
    if($config.database_host -ine $c.database.host -or $config.substrate_database -ne $c.database.substrate_database -or
       $config.application_database -ne $c.database.application_database){throw 'Verifier and application database selections disagree.'}
    Get-DevelopmentWorkloadAssertion $config (Join-Path $c.directory 'state/workloads.json')
}
function Assert-IisServingRelease($Manifest,$Headers) {
    # Test-IisPackage already verified the four copies with Test-IisNativeClosure.
    $image=@($Manifest.files | Where-Object path -EQ 'laplace_engine_abi.dll')
    if($image.Count -ne 1 -or $image[0].sha256 -notmatch '^[a-f0-9]{64}$'){throw 'Missing or ambiguous API Engine digest.'}
    $revision=[string]($Headers['X-Laplace-Release'] -join ',')
    $engine=[string]($Headers['X-Laplace-Engine-Sha256'] -join ',')
    if(-not $revision -or $revision -cne $Manifest.revision){throw "The IIS worker did not confirm release $($Manifest.revision). Reported '$revision'."}
    if($engine -ine $image[0].sha256){throw 'The bound IIS Engine image differs from the verified package.'}
    return @{release=$revision;engine_sha256=$engine;consumers=@('api','cli','uci','migrations')}
}

function Test-IisEndpoint($c,[Parameter(Mandatory)]$Manifest,[string]$Bearer='',[string]$Base='',[switch]$LocalPublication) {
    $base=if($Base){$Base.TrimEnd('/')}else{$c.origin.TrimEnd('/')}
    if($LocalPublication){
        if($Bearer -or $base -cne $c.origin.TrimEnd('/')){throw 'Select the installed local origin without a service assertion.'}
        Test-IisLocalStorage $c
        if($c.platform_owner_policy_file){
            . "$PSScriptRoot/iis-owner-lifecycle.ps1"
            $ownerEnvironment=Get-IisEnrolledOwnerEnvironment $c
        }
    }
    $health=Invoke-RestMethod "$base/health" -NoProxy -TimeoutSec 20
    if($health.status -ne 'ok'){throw 'IIS application liveness failed.'}
    $ready=Invoke-WebRequest "$base/health/ready" -NoProxy -TimeoutSec 20 -SkipHttpErrorCheck
    $serving=Assert-IisServingRelease $Manifest $ready.Headers
    $state=$ready.Content | ConvertFrom-Json
    if($state.substrate_reachable -ne $true){throw "IIS application cannot reach its substrate database: $($state.detail)"}
    if($state.perfcache_ready -ne $true){throw "IIS application native perfcache is unavailable: $($state.detail)"}
    # A database recreated by this deployment holds nothing until it is seeded. That is the data's state, not a
    # failed installation: it is reported as EMPTY, and every other readiness failure still fails the deployment.
    $unseeded=$state.substrate_reachable -eq $true -and $state.perfcache_ready -eq $true -and ($state.has_entities -eq $false -or $state.has_consensus -eq $false)
    if($unseeded){Write-Warning "EMPTY: the substrate is not yet seeded; seed it (laplace-ops ingest / seed). $($state.detail)"}
    elseif([int]$ready.StatusCode -ne 200 -or $state.ready -ne $true){throw "IIS application is not ready: $($state.detail)"}
    $page=Invoke-WebRequest $base -NoProxy -TimeoutSec 20
    if($page.Content -notmatch '<html'){throw 'The installed UI was not served.'}
    $assets=Get-IisPageAssets $page.Content
    if(-not $assets){throw 'The UI entry point has no compiled asset references.'}
    foreach($asset in $assets){
        $response=Invoke-WebRequest ($base+$asset) -NoProxy -TimeoutSec 20
        if(-not $response.RawContentLength -or [string]$response.Headers['Content-Type'] -match 'text/html'){throw "Invalid compiled UI asset response: $asset"}
    }
    $auth=Invoke-RestMethod "$base/v1/auth/config" -NoProxy -TimeoutSec 20
    foreach($name in 'google','microsoft'){if($name -notin @($auth.providers.id)){throw "IIS $name authentication is not configured."}}
    if($LocalPublication){
        Test-IisProtectedRoutes $base
    }else{
        if(-not $Bearer){$Bearer=Get-IisVerificationBearer $c}
        if(-not $Bearer){throw 'Missing verification identity.'}
        if(([uri]$base).Scheme -ne 'https' -and -not ([uri]$base).IsLoopback){throw 'Verification requires HTTPS or loopback.'}
        $headers=@{Authorization="Bearer $Bearer"}
        # The measured testimony count scans every live partition. This is a
        # verification workload. Leave the interactive operation timeout intact.
        $op=Invoke-RestMethod "$base/v1/op" -Method Post -ContentType application/json -Body '{"name":"ops.substrate_counts","max_rows":20,"timeout_seconds":120}' -Headers $headers -MaximumRedirection 0 -NoProxy -TimeoutSec 135
        if($op.object -ne 'op.result' -or $op.name -ne 'ops.substrate_counts'){throw 'Typed substrate operation returned the wrong contract.'}
        $measured=@($op.rows | Where-Object metric -CEQ 'attestations(MEASURED)')
        if($measured.Count -ne 1 -or [string]$measured[0].value -notmatch '^\d+$'){throw 'No measured attestation count was returned.'}
        $body='{"text":"Laplace deployment validation."}'
        $proof=Invoke-RestMethod "$base/v1/explore/storage-proof" -Method Post -ContentType application/json -Body $body -Headers $headers -MaximumRedirection 0 -NoProxy -TimeoutSec 20
        if($proof.perfcache_aligned -ne $true -or -not $proof.perfcache_receipt_hex -or $proof.perfcache_receipt_hex -ne $proof.database_perfcache_receipt_hex -or $proof.database_perfcache_error){throw 'API and PostgreSQL native artifacts disagree.'}
        foreach($name in 'tier0_rom','merkle_recomposition','trajectory_roundtrip'){
            if(-not @($proof.invariants | Where-Object {$_.key -eq $name -and $_.passed -eq $true}).Count){throw "Native storage invariant failed: $name"}
        }
        if(@($proof.invariants | Where-Object {$_.passed -ne $true}).Count){throw 'Native storage proof contains a failed invariant.'}
        $decomposition=Invoke-RestMethod "$base/v1/explore/decompose" -Method Post -ContentType application/json -Body $body -Headers $headers -MaximumRedirection 0 -NoProxy -TimeoutSec 20
        if(-not $proof.root_id_hex -or $proof.root_id_hex -ne $decomposition.root_id_hex){throw 'Native operations disagree on canonical identity.'}
        $chess=Invoke-RestMethod "$base/chess/lichess/control" -Headers $headers -MaximumRedirection 0 -NoProxy -TimeoutSec 20
        if($chess.available -ne $true){throw 'The declared Lichess controller is unavailable through this application.'}
    }
    $redirects=@{}
    if($base -eq $c.origin.TrimEnd('/')){
        $handler=[Net.Http.HttpClientHandler]::new();$handler.AllowAutoRedirect=$false;$handler.UseProxy=$false
        $client=[Net.Http.HttpClient]::new($handler);$client.Timeout=[TimeSpan]::FromSeconds(20)
        try{
            foreach($provider in 'google','microsoft'){
                $response=$client.GetAsync("$base/v1/auth/login/$provider").GetAwaiter().GetResult()
                try{
                    $location=[string]$response.Headers.Location
                    if([int]$response.StatusCode -ne 302 -or $location -notmatch '[?&]redirect_uri=([^&]+)'){throw "$provider did not issue its authorization redirect."}
                    $callback=[Net.WebUtility]::UrlDecode($Matches[1])
                    if($callback -ne "$base/signin-$provider"){throw "$provider callback differs from the declared origin."}
                    if($LocalPublication -and $c.platform_owner_policy_file){
                        $clientName="LAPLACE_AUTH_$($provider.ToUpperInvariant())_CLIENT_ID"
                        if($ownerEnvironment.ContainsKey($clientName)){
                            $clientIds=[regex]::Matches($location,'[?&]client_id=([^&]+)')
                            if($clientIds.Count -ne 1 -or [Net.WebUtility]::UrlDecode($clientIds[0].Groups[1].Value) -cne $ownerEnvironment[$clientName]){
                                throw "$provider client differs from the enrolled owner policy."
                            }
                        }
                    }
                    $redirects[$provider]=$callback
                }finally{$response.Dispose()}
            }
        }finally{$client.Dispose();$handler.Dispose()}
    }
    $result=@{verified_utc=[DateTime]::UtcNow.ToString('o');origin=$base;health='passed';substrate='passed';perfcache='passed';ui='passed';ui_entry_assets=$assets.Count;providers=@($auth.providers.id);callbacks=$redirects;product_ready=$state.ready;serving=$serving}
    if($LocalPublication){
        $result.scope='local-publication'
        $result.sspi_tls_databases='passed'
        $result.postgres_text_roundtrip='passed'
        $result.protected_routes='anonymous requests rejected'
        $result.authenticated_sql=$result.native_storage=$result.lichess_controller='not run'
    }else{
        $result.scope='workload-verification'
        $result.measured_attestations=[int64]$measured[0].value
        $result.authenticated_sql=$result.native_storage=$result.lichess_controller='passed'
    }
    return $result
}
