# Run from the repository root after collecting TRX, JUnit and Cobertura.
param([string]$root = 'artifacts/ci')
$ErrorActionPreference = 'Stop'
$commit = git rev-parse HEAD
$run = 'local'
if ($env:GITHUB_RUN_ID) {
    $run = "$env:GITHUB_SERVER_URL/$env:GITHUB_REPOSITORY/actions/runs/$env:GITHUB_RUN_ID/attempts/$env:GITHUB_RUN_ATTEMPT"
} elseif (git status --porcelain) { $commit += ' + local changes' }

# Only assign codes for verified tests. A runner case is not a workbook ID.
$rules = @{
    ArmyV2HttpFlowPinsSelectingReleaseAndSettlesDifferentArmies = 'BR-DEP-12, BR-DEP-13'
    Workshop_shares_one_character_and_biography_across_piece_classes = 'BR-HERO-01'
    Workshop_validates_traits_and_keeps_unmodelled_heroes_in_admin = 'BR-HERO-03, BR-HERO-06'
    Hero_editor_requires_identity_checks_models_and_saves_flags_sp_and_explicit_clears = 'BR-HERO-02, BR-HERO-03'
    Shared_traits_are_split_without_changing_behavior_and_cannot_be_reused_by_another_hero = 'BR-HERO-06'
    MovementAndActiveTraitsMustMatchTheirPieceClass = 'BR-HERO-06'
    Swap_works_across_the_palace_without_consuming_effects_or_mutating_the_input = 'BR-ADV-04, BR-ADV-05'
    Invalid_swap_keeps_the_original_position = 'BR-ADV-04'
    Palace_step_adds_orthogonal_moves_but_still_respects_root_and_self_check = 'BR-ADV-03, BR-ADV-06'
    Advisor_moves_one_diagonal_step_inside_palace = 'BR-ADV-02'
    FourRowDeploymentReservesPalaceCenterOnlyDuringSetup = 'BR-DEP-11'
    ReadyRequiresBothMinimumsButDraftOnlyChecksUpperLimit = 'BR-DEP-12, BR-DEP-13'
}
$rows = @(foreach ($suite in 'rules','api','benchmark') {
    $path = "$root/$suite/$suite.trx"
    if (!(Test-Path $path)) { continue }
    [xml]$doc = Get-Content $path -Raw -Encoding UTF8
    $methods = @{}
    foreach ($definition in $doc.TestRun.TestDefinitions.UnitTest) {
        $methods[$definition.id] = $definition.TestMethod
    }
    foreach ($result in $doc.TestRun.Results.UnitTestResult) {
        $method = $methods[$result.testId]
        $feature = ($method.className.Split('.')[-1] -replace 'Tests$','')
        if ($method.name -match 'replay') { $feature = 'Replay' }
        [pscustomobject]@{ Suite=$suite; Feature=$feature; BR=$rules[$method.name]; Test=$result.testName
            Outcome=$result.outcome; Seconds=([timespan]$result.duration).TotalSeconds
            Commit=$commit; Run=$run; Evidence="$suite/$suite.trx" }
    }
})
if (Test-Path "$root/frontend.xml") {
    [xml]$doc = Get-Content "$root/frontend.xml" -Raw -Encoding UTF8
    $rows = @($rows) + @(foreach ($case in $doc.SelectNodes('//testcase')) {
        $outcome = if ($case.SelectSingleNode('failure|error')) {'Failed'} elseif ($case.SelectSingleNode('skipped')) {'Skipped'} else {'Passed'}
        $feature = if ($case.name -match 'replay') {'Replay'} else {'Frontend'}
        [pscustomobject]@{ Suite='frontend'; Feature=$feature; BR=''; Test=$case.name
            Outcome=$outcome; Seconds=$case.time; Commit=$commit; Run=$run; Evidence='frontend.xml' }
    })
}
$rows | Sort-Object Suite,Feature,Test | Export-Csv "$root/test-cases.csv" -Encoding utf8BOM
$summary = @(
    "## Automated results for $commit"
    "$run"
    ''
    '| Suite | Total | Passed | Failed | Other |'
    '|---|---:|---:|---:|---:|'
    foreach ($suite in 'rules','api','frontend','benchmark') {
        $group = @($rows | Where-Object Suite -eq $suite)
        if (!$group.Count) { "| $suite | No results | - | - | - |"; continue }
        $passed = @($group | Where-Object Outcome -eq Passed).Count
        $failed = @($group | Where-Object Outcome -eq Failed).Count
        "| $suite | $($group.Count) | $passed | $failed | $($group.Count-$passed-$failed) |"
    }
    ''
    '### Line coverage by suite (do not add percentages)'
    foreach ($suite in 'rules','api') {
        $file = Get-ChildItem "$root/$suite" -Recurse -Filter '*.cobertura.xml' | Sort-Object LastWriteTime -Descending | Select-Object -First 1
        if (!$file) { "- $suite unavailable"; continue }
        [xml]$doc = Get-Content $file.FullName -Raw -Encoding UTF8
        foreach ($pkg in $doc.coverage.packages.package) {
            if ($pkg.name -in 'HeroChess.Api','HeroChess.Rules','HeroChess.Contracts') {
                "- $suite / $($pkg.name) = $([math]::Round(100 * [double]$pkg.'line-rate',2))%"
            }
        }
    }
    ''
    "Runner cases with a verified BR reference: $(@($rows | Where-Object BR).Count) of $($rows.Count)."
    ''
    'See test-cases.csv. Empty BR means unmapped. Counts include individual parameter sets. Workbook automation requires separate case mapping.'
)
$summary | Set-Content "$root/summary.md" -Encoding utf8
foreach ($suite in 'rules','api','frontend') {
    if ($suite -notin $rows.Suite) { throw "Missing results for $suite" }
}
