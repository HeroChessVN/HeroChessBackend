$ErrorActionPreference = 'Stop'
$run = Get-Content -LiteralPath (Join-Path $PSScriptRoot 'self-play.json') -Raw | ConvertFrom-Json
if (-not $run.realClock -or $run.data.Count -ne 300) { throw 'Expected 300 completed real-clock games.' }
$groups = @($run.data | Group-Object challenger,challengerProfile,opponent,opponentProfile)
if ($groups.Count -ne 5 -or @($groups | Where-Object Count -ne 60).Count) { throw 'Expected five pairs of 60 games.' }
$bad = @($run.data | Group-Object seed | Where-Object { @($_.Group.initialHash | Select-Object -Unique).Count -ne 1 })
if ($bad.Count) { throw 'Starting positions differ between configurations.' }
$pairs = @($groups | ForEach-Object {
    $games = $_.Group
    $points = ($games.points | Measure-Object -Sum).Sum
    [pscustomobject]@{
        pair = $_.Name; games = $games.Count
        wins = @($games | Where-Object points -eq 1).Count
        draws = @($games | Where-Object points -eq 0.5).Count
        losses = @($games | Where-Object points -eq 0).Count
        points = $points; percent = [Math]::Round(100 * $points / $games.Count, 3)
    }
})
$roles = @($run.data | ForEach-Object {
    [pscustomobject]@{profile="$($_.challenger)/$($_.challengerProfile)"; ms=$_.challengerMs; depths=$_.challengerDepths; exhausted=$_.challengerExhausted}
    [pscustomobject]@{profile="$($_.opponent)/$($_.opponentProfile)"; ms=$_.opponentMs; depths=$_.opponentDepths; exhausted=$_.opponentExhausted}
})
$timing = @($roles | Group-Object profile | ForEach-Object {
    $items = $_.Group
    $samples = @($items | ForEach-Object { $_.ms } | Sort-Object)
    $depths = @(0,1,2,3 | ForEach-Object {
        $index = $_
        ($items | ForEach-Object { $_.depths[$index] } | Measure-Object -Sum).Sum
    })
    [pscustomobject]@{
        profile=$_.Name; decisions=$samples.Count
        meanMs=[Math]::Round(($samples | Measure-Object -Average).Average,3)
        p50Ms=[Math]::Round($samples[[Math]::Ceiling($samples.Count * 0.50)-1],3)
        p95Ms=[Math]::Round($samples[[Math]::Ceiling($samples.Count * 0.95)-1],3)
        maxMs=[Math]::Round($samples[-1],3)
        over200MsPercent=[Math]::Round(100 * @($samples | Where-Object { $_ -gt 200 }).Count / $samples.Count,3)
        depths=$depths; budgetExhausted=($items.exhausted | Measure-Object -Sum).Sum
        depth3Percent=[Math]::Round(100 * $depths[3] / $samples.Count,3)
    }
})
$deltas = @(foreach ($opponent in @('guarded-v1','tactical-v4')) {
    $older = @($run.data | Where-Object { $_.challenger -eq 'tactical-v5' -and $_.challengerProfile -eq 'bounded-v2' -and $_.opponent -eq $opponent })
    $newer = @($run.data | Where-Object { $_.challenger -eq 'tactical-v5' -and $_.challengerProfile -eq 'bounded-v3' -and $_.opponent -eq $opponent })
    $seedChanges = @(foreach ($seed in 0..29) {
        $a = ($older | Where-Object seed -eq $seed | Measure-Object points -Sum).Sum
        $b = ($newer | Where-Object seed -eq $seed | Measure-Object points -Sum).Sum
        [pscustomobject]@{seed=$seed; pointsChange=$b-$a}
    })
    $change = ($seedChanges.pointsChange | Measure-Object -Sum).Sum
    [pscustomobject]@{opponent=$opponent; pointsChange=$change; percentagePointsChange=[Math]::Round(100*$change/60,3)
        improvedSeeds=@($seedChanges | Where-Object pointsChange -gt 0).Count
        unchangedSeeds=@($seedChanges | Where-Object pointsChange -eq 0).Count
        worseSeeds=@($seedChanges | Where-Object pointsChange -lt 0).Count; seeds=$seedChanges}
})
$summary = [ordered]@{realClock=$true; workers=$run.workers; matchedInitialHashes=$true; games=$run.data.Count; pairs=$pairs; timing=$timing; deltas=$deltas}
$summary | ConvertTo-Json -Depth 8 | Set-Content -Encoding UTF8 -LiteralPath (Join-Path $PSScriptRoot 'summary.json')
$pairs | Format-Table
$timing | Format-Table profile,decisions,meanMs,p95Ms,depth3Percent
$deltas | Select-Object opponent,pointsChange,percentagePointsChange,improvedSeeds,unchangedSeeds,worseSeeds | Format-Table
