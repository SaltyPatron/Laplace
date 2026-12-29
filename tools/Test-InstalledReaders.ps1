# Use a fresh PowerShell process so already loaded libraries cannot shadow the release.
[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$Release,
    [Parameter(Mandatory)][string]$ImageSha256,
    [ValidateSet('Turn','Readings','Entity','Position','Ranking','Library')][string]$Check,
    [string]$WriterScope
)
$ErrorActionPreference = 'Stop'
if (!$env:LAPLACE_CONNINFO) { throw 'Set LAPLACE_CONNINFO for the populated substrate.' }
if (!$Check) { throw 'Choose the live reader to verify.' }
$client = laplace --where | ConvertFrom-Json
if ($LASTEXITCODE -or !$client.release) { throw 'Installed modular release is unavailable.' }
$manifest = Get-Content -Raw -LiteralPath (Join-Path $client.release 'package.json') | ConvertFrom-Json
foreach ($name in 'firmware','grammars','recipes','highway','tier0') {
    $asset = $client.resolved.$name
    if (!$asset -or !(Test-Path -LiteralPath $asset)) { throw "Missing installed $name." }
    $relative = [IO.Path]::GetRelativePath($client.release,$asset).Replace('\','/')
    if (!$relative.StartsWith('share/',[StringComparison]::Ordinal)) {
        throw "Installed reader resolved $name outside the active package. Check LAPLACE_* overrides."
    }
    if ($name -eq 'firmware' -and (Get-FileHash -LiteralPath $asset).Hash -ine $manifest.files.$relative) {
        throw 'Installed firmware differs from the active package manifest.'
    }
}
$env:LAPLACE_FIRMWARE = $client.resolved.firmware
$env:LAPLACE_GRAMMARS = $client.resolved.grammars
$env:LAPLACE_RECIPES = $client.resolved.recipes
$env:LAPLACE_HIGHWAY = $client.resolved.highway
$env:LAPLACE_TIER0 = $client.resolved.tier0
$env:LAPLACE_ENGINE_ABI = Join-Path $Release 'laplace_engine_abi.dll'
$env:PATH = "$Release;$(Split-Path $client.executable);$env:PATH"
$env:PGOPTIONS = '-c default_transaction_read_only=on -c statement_timeout=55000 -c application_name=laplace_live_readers'
if ((Get-FileHash $env:LAPLACE_ENGINE_ABI).Hash -ne $ImageSha256) { throw 'Unexpected Engine image.' }
foreach ($lib in 'Laplace.Native.Interop','Laplace.Ops','Laplace.Core') {
    [void][Reflection.Assembly]::LoadFrom((Join-Path $Release "$lib.dll"))
}

$reader = [Laplace.Engine.Core.LaplaceEngineRuntime]::new($env:LAPLACE_CONNINFO)
$deadline = [Threading.CancellationTokenSource]::new(55000)
try {
    if ([Laplace.Engine.Core.LaplaceEngineAbi]::LoadedWindowsImageSha256() -ne $ImageSha256) {
        throw 'A different Engine image was loaded.'
    }
    $ct = $deadline.Token
    $snap = [NullString]::Value
    $id = [Laplace.Engine.Core.Hash128]
    $seed = $id::Text('dog')
    $report = [ordered]@{ hostName=$env:COMPUTERNAME; release=$Release; image=$ImageSha256; check=$Check }
    $report.assets = $client.resolved | Select-Object firmware,grammars,recipes,highway,tier0
    $watch = [Diagnostics.Stopwatch]::StartNew()
    switch ($Check) {
        'Turn' {
            $request = [Laplace.Engine.Core.EngineTurnRequest]::new()
            $request.ModelName = 'program'
            $request.Prompt = 'What is a dog?'
            $request.FirmwarePath = $env:LAPLACE_FIRMWARE
            $request.ReadOnly = $true
            $request.Session = 'installed-reader-verification'
            $request.Seed = 1
            $request.IncludeDiagnostics = $true
            $first = $reader.TurnAsync($request,$ct).GetAwaiter().GetResult()
            $report.firstMs = $watch.Elapsed.TotalMilliseconds
            if ($first.StatusCode -or !$first.Diagnostics.Receipt -or !$first.Diagnostics.Trace) {
                throw "Missing native diagnostic channels $($first.Error)"
            }
            $events = $first.Diagnostics.Receipt -split '\r?\n' | Where-Object { $_ } | ForEach-Object { $_ | ConvertFrom-Json }
            $resolved = $events | Where-Object event -eq 'resolve'
            if ($resolved.prompt -ne $id::Text($request.Prompt).ToHex() -or $resolved.roles.Count -ne 8 -or
                $resolved.roles[4].id -ne $id::Text('a').ToHex() -or $resolved.roles[4].exact_probed -or
                $resolved.roles[4].exact_df -le $resolved.roles[6].exact_df) { throw 'Occurrence identity or probe mismatch.' }
            foreach ($fragment in 'a dog','is a dog') {
                $span = @($resolved.spans | Where-Object { $_.source -eq 'window' -and $_.id -eq $id::Text($fragment).ToHex() })
                if ($span.Count -ne 1 -or !$span[0].probed -or $span[0].standing_claims -lt 1) {
                    throw "Missing contiguous standing evidence for $fragment"
                }
            }
            $request.IncludeDiagnostics = $false
            $watch.Restart()
            $again = $reader.TurnAsync($request,$ct).GetAwaiter().GetResult()
            $report.warmMs = $watch.Elapsed.TotalMilliseconds
            if ($again.Diagnostics -or $again.StatusCode -or $again.ResponseId -ne $first.ResponseId -or
                $again.Text -cne $first.Text -or $first.Text -notmatch 'genus Canis') { throw 'Turn mismatch.' }
            $report.windows = $resolved.spans | Where-Object source -eq 'window'
            $report.roles = $resolved.roles | Select-Object index,offset,length,id,tier,exact_df,exact_probed
            $report.response = $again.Text
            $request.Prompt = '2010'
            $other = $reader.TurnAsync($request,$ct).GetAwaiter().GetResult()
            if ($other.StatusCode -or $other.Text -or $other.Disposition -notlike 'abstained:*') {
                throw 'Unsupported prompt did not abstain with empty text.'
            }
            $report.unsupported = $other.Disposition
        }
        'Readings' {
            $request = [Laplace.Engine.Core.EngineTurnRequest]::new()
            $request.ModelName = 'constructive'
            $request.FirmwarePath = Join-Path (Split-Path $env:LAPLACE_FIRMWARE) 'constructive.firmware'
            $request.ReadOnly = $true
            $request.Session = 'installed-reading-verification'
            $request.Seed = 1
            $request.IncludeDiagnostics = $true
            $report.cases = foreach ($prompt in 'wolf hound','hound wolf','What is a dog?') {
                $request.Prompt = $prompt
                $watch.Restart()
                $turn = $reader.TurnAsync($request,$ct).GetAwaiter().GetResult()
                $elapsed = $watch.Elapsed.TotalMilliseconds
                if ($turn.StatusCode -or !$turn.Diagnostics.Receipt) { throw "Missing receipt for $prompt $($turn.Error)" }
                $events = $turn.Diagnostics.Receipt -split '\r?\n' | Where-Object { $_ } | ConvertFrom-Json
                $resolve = $events | Where-Object event -eq 'resolve'
                $frontier = $events | Where-Object event -eq 'frontier'
                $bound = @($frontier.occurrences | Where-Object reading)
                if ($prompt -eq 'What is a dog?') {
                    foreach ($text in 'a dog','is a dog') {
                        $spans = @($resolve.spans | Where-Object {
                            $_.source -eq 'window' -and $_.id -eq $id::Text($text).ToHex() -and
                            $_.probed -and $_.standing_claims -gt 0
                        })
                        if ($spans.Count -ne 1) { throw "Missing constructive interval $text" }
                    }
                } elseif (@($bound.index | Sort-Object -Unique).Count -ne 2) {
                    throw "Missing concept binding for $prompt"
                }
                foreach ($occ in $bound) {
                    if (!$occ.reading_list -or $occ.reading_list -in 'wordnet-pos','webster-pos','language','ptb','brown' -or
                        $occ.reading -eq $id::Text('a').ToHex()) { throw "Non-concept binding for $prompt" }
                }
                [pscustomobject]@{prompt=$prompt; elapsedMs=$elapsed; disposition=$turn.Disposition
                    bindings=$bound | Select-Object index,reading,reading_list,reading_slot
                    spans=$resolve.spans | Where-Object probed}
            }
        }
        'Entity' {
            $web = [Laplace.Engine.Core.WebQuery]::new($seed,$id::Text('member'),$id::Text('trajectory'),0.25,1,8,48)
            $query = [Laplace.Engine.Core.EntityQuery]::new($web,32,16,128,160)
            $item = $reader.ExploreEntity($query,$snap,$ct)
            $report.firstMs = $watch.Elapsed.TotalMilliseconds
            if ($item.Entity.Id -ne $seed -or $item.Tier -ne 1 -or $item.VertexTotal -ne 3 -or
                ($item.Vertices.Child.Text -join '') -cne 'dog' -or !$item.Edges.Count -or
                ($item.Edges | Where-Object { $_.Source.Id -ne $seed -or $_.Hops -ne 1 })) {
                throw 'Word trajectory or one-hop evidence mismatch.'
            }
            $watch.Restart()
            $again = $reader.ExploreEntity($query,$snap,$ct)
            $report.warmMs = $watch.Elapsed.TotalMilliseconds
            if (($item | ConvertTo-Json -Compress -Depth 14) -cne ($again | ConvertTo-Json -Compress -Depth 14)) {
                throw 'Warm entity page changed.'
            }
            $peers = $reader.Cooccurrence([Laplace.Engine.Core.PeerQuery]::new($seed,16,128,160),$snap,$ct)
            if (!$peers.Peers.Count -or $peers.Examined -gt 128 -or $peers.Total -lt $peers.Examined -or
                ($peers | ConvertTo-Json -Compress -Depth 10) -cne ($item.Peers | ConvertTo-Json -Compress -Depth 10)) {
                throw 'Peer scope or projection mismatch.'
            }
            $report.claims = $item.Edges.Claim.Id | ForEach-Object { $_.ToHex() }
            $report.peers = $peers.Peers.Peer.Id | ForEach-Object { $_.ToHex() }
            $report.paths = @($peers.Examined,$peers.Total,$peers.Clipped,$peers.Truncated)
        }
        'Position' {
            $fen = 'rnbqkbnr/pppppppp/8/8/8/8/PPPPPPPP/RNBQKBNR w KQkq - 0 1'
            $query = [Laplace.Engine.Core.PositionQuery]::new($fen,[NullString]::Value,$null,2.0)
            $audit = $reader.ChessPositionAudit($query,$snap,$ct)
            $report.firstMs = $watch.Elapsed.TotalMilliseconds
            $na3 = $audit.Moves | Where-Object Uci -eq 'b1a3'
            if ($audit.Position.ToHex() -ne 'ba7daa3d44d91cbb3405ebf4efe40294' -or
                $na3.Next.ToHex() -ne '21bf9158d77eb27e749ef886f9865bb2' -or
                $audit.Legal -ne 20 -or $audit.Moves.Count -ne 20 -or $audit.Supported -lt 1) {
                throw 'Initial position or Na3 identity mismatch.'
            }
            $watch.Restart()
            $ranked = $reader.ChessExplore($query,20,$snap,$ct)
            $report.warmMs = $watch.Elapsed.TotalMilliseconds
            if ($ranked.Moves.Count -ne $audit.Supported) { throw 'Incorrect evidence coverage.' }
            $prior = [long]::MaxValue
            foreach ($move in $ranked.Moves) {
                if ($move.Games -lt 1 -or $move.Games -gt $prior -or $move -notin $audit.Moves) {
                    throw 'Unsupported, out-of-order or inconsistent move.'
                }
                $prior = $move.Games
            }
            $next = $reader.ChessPositionAudit([Laplace.Engine.Core.PositionQuery]::new(
                $fen,[NullString]::Value,[string[]]@('b1a3'),2.0),$snap,$ct)
            if ($next.Position -ne $na3.Next -or $next.Side -ne 1) { throw 'History was not replayed.' }
            $report.moves = $ranked.Moves | Select-Object Uci,San,Games,Rating,Deviation
        }
        'Ranking' {
            $entries = [Laplace.Engine.Core.LaplaceEngineAbi]::HighwayDivisions('ili',3,2)
            if (($entries.Identifier -join ',') -cne 'i3,i4,i5' -or $reader.PoolStatus().Leases -ne 0) {
                throw 'Highway ROM order or database independence failed.'
            }
            $ids = [Laplace.Engine.Core.Hash128[]]@($seed,$id::Text('is'),$seed)
            $first = $reader.Salience($ids,$snap,$ct)
            $report.firstMs = $watch.Elapsed.TotalMilliseconds
            $watch.Restart()
            $weights = $reader.Salience($ids,$snap,$ct)
            $report.warmMs = $watch.Elapsed.TotalMilliseconds
            if (($weights.Ordinal -join ',') -ne '1,2,3' -or $weights[0].Df -ne $weights[2].Df -or
                $weights[0].Df -lt 1 -or $weights[1].Df -le $weights[0].Df -or
                ($weights | ConvertTo-Json) -cne ($first | ConvertTo-Json)) { throw 'Repeated occurrence mismatch.' }
            $rank = $reader.Rerank('dog dog',[string[]]@('dog','dog dog','dog dog','犬',''),5,$snap,$ct)
            if ($rank[0].Index -ne 1 -or $rank[1].Index -ne 2 -or $rank[0].Coverage -ne 1 -or
                $rank[0].Frechet -ne 0 -or $rank[2].Coverage -ge 1) { throw 'Trajectory or tie order mismatch.' }
            $report.postings = $weights.Df
            $report.total = $weights[0].Total
            $report.ranking = $rank
            # Coverage uses occurrence information, including original layout.
            # Verify the projection against independently returned weights.
            $layout = $id::Text(' ')
            $frequent = $id::Text('a')
            $terms = [Laplace.Engine.Core.Hash128[]]@($frequent,$layout,$seed)
            $expected = $reader.Salience($terms,$snap,$ct)
            $sum = $expected[0].InfoBits + $expected[1].InfoBits + $expected[2].InfoBits
            $watch.Restart()
            $ranked = $reader.Rerank('a dog',[string[]]@('a cat','a dog','dog','dog a'),4,$snap,$ct)
            $report.rerankMs = $watch.Elapsed.TotalMilliseconds
            $partial = $ranked | Where-Object Index -eq 0
            $single = $ranked | Where-Object Index -eq 2
            if ($expected.Count -ne 3 -or $expected[0].Df -le $expected[2].Df -or
                $ranked[0].Index -ne 1 -or $ranked[0].Frechet -ne 0 -or
                $partial.Shared -ne 2 -or $single.Shared -ne 1 -or
                $partial.Coverage -ne (($expected[0].InfoBits + $expected[1].InfoBits) / $sum) -or
                $single.Coverage -ne ($expected[2].InfoBits / $sum)) {
                throw 'Ranked document coverage differs from ordered occurrence weights.'
            }
            $report.layoutRanking = $ranked
        }
        'Library' {
            if (!$WriterScope) { throw 'Supply an authorized Writer scope.' }
            $items = $reader.WriterEditionRead($WriterScope,$null,$null,$snap,$ct)
            if ($items | Where-Object { $_.Lineage -ne $id::Text($WriterScope) }) { throw 'Incorrect ownership.' }
            $report.editions = $items.Count
        }
    }
    $report.pool = $reader.PoolStatus()
    $report | ConvertTo-Json -Depth 8
} finally {
    $deadline.Dispose()
    $reader.Dispose()
}
