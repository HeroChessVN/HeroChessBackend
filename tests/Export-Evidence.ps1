# Run from the repository root after collecting TRX, JUnit and Cobertura.
param([string]$root = 'artifacts/ci')
$ErrorActionPreference = 'Stop'
$commit = git rev-parse HEAD
$run = 'local'
if ($env:GITHUB_RUN_ID) {
    $run = "$env:GITHUB_SERVER_URL/$env:GITHUB_REPOSITORY/actions/runs/$env:GITHUB_RUN_ID/attempts/$env:GITHUB_RUN_ATTEMPT"
} elseif (git status --porcelain) { $commit += ' + local changes' }

# Only assign codes for verified tests. A runner case is not a workbook ID.
$rules = Import-PowerShellDataFile "$PSScriptRoot/BusinessRules.psd1"
$references = Import-Csv "$PSScriptRoot/report5-references.csv"
$methodLinks = @{}
$seen = @{}
function Resolve-Rule([string]$name) {
    if ($rules.ContainsKey($name)) {
        $seen[$name] = $true
        return $rules[$name]
    }
    return ''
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
        $key = $method.name
        if ($key -eq 'InvalidEquipmentCannotReplaceSavedArmy' -and $result.testName -match '(DUPLICATE_SKILL|INVALID_SKILL_SLOTS|COSMETIC_NOT_OWNED)') {
            $key += ':' + $Matches[1]
        }
        $br = Resolve-Rule $key
        if ($suite -in 'api','rules') {
            $methodId = "$($method.className.Split('.')[-1]).$($method.name)"
            if (!$methodLinks.ContainsKey($methodId)) { $methodLinks[$methodId] = @() }
            $methodLinks[$methodId] += [pscustomobject]@{ Test=$result.testName; BR=$br; Outcome=$result.outcome; Suite=$suite }
        }
        [pscustomobject]@{ Suite=$suite; Feature=$feature; BR=$br; Test=$result.testName
            Outcome=$result.outcome; Seconds=([timespan]$result.duration).TotalSeconds
            Commit=$commit; Run=$run; Evidence="$suite/$suite.trx" }
    }
})
if (Test-Path "$root/frontend.xml") {
    [xml]$doc = Get-Content "$root/frontend.xml" -Raw -Encoding UTF8
    $rows = @($rows) + @(foreach ($case in $doc.SelectNodes('//testcase')) {
        $outcome = if ($case.SelectSingleNode('failure|error')) {'Failed'} elseif ($case.SelectSingleNode('skipped')) {'Skipped'} else {'Passed'}
        $feature = if ($case.name -match 'replay') {'Replay'} else {'Frontend'}
        [pscustomobject]@{ Suite='frontend'; Feature=$feature; BR=(Resolve-Rule $case.name); Test=$case.name
            Outcome=$outcome; Seconds=$case.time; Commit=$commit; Run=$run; Evidence='frontend.xml' }
    })
}
$rows | Sort-Object Suite,Feature,Test | Export-Csv "$root/test-cases.csv" -Encoding utf8BOM
$parameters = @{ ADMI_018='kind: "board"'; ADMI_019='kind: "piece"'; SHOP_012='kind: "board"'; SHOP_013='kind: "piece"'; BOTM_013='completion: 4' }
$coverageFailures = @()
$workbook = foreach ($ref in $references) {
    $parameter = $parameters[$ref.CaseId]
    $matchesForMethod = @($methodLinks[$ref.Method] | Where-Object { $_.Test -and (!$parameter -or $_.Test.Contains("($parameter)")) })
    [pscustomobject]@{
        CaseId=$ref.CaseId; Scope=$ref.Scope; Method=$ref.Method
        Parameter=$parameter; RunnerCases=$matchesForMethod.Count; Commit=$commit; Run=$run
        Suite=(($matchesForMethod.Suite | Sort-Object -Unique) -join ', ')
        Passed=@($matchesForMethod | Where-Object Outcome -eq Passed).Count
        RelatedBR=(($matchesForMethod.BR -split ',\s*' | Where-Object { $_ } | Sort-Object -Unique) -join ', ')
    }
}
$missing = @($workbook | Where-Object { $_.Method -and !$_.RunnerCases })
$workbook | Export-Csv "$root/workbook-links.csv" -Encoding utf8BOM
$links = @(foreach ($row in $rows) {
    if (!$row.BR) { continue }
    foreach ($id in ($row.BR -split ',\s*')) {
        if ($id -notmatch '^BR-[A-Z]+-\d+$') { throw "Invalid rule ID $id" }
        $row | Select-Object @{n='Rule';e={$id}}, Suite, Feature, Test, Outcome, Evidence, Commit, Run
    }
})
$links | Sort-Object Rule,Suite,Test | Export-Csv "$root/by-rule.csv" -Encoding utf8BOM
$obsolete = @($rules.Keys | Where-Object { !$seen.ContainsKey($_) })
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
    '### Line and branch coverage by suite (do not add percentages)'
    foreach ($suite in 'rules','api') {
        $file = Get-ChildItem "$root/$suite" -Recurse -Filter '*.cobertura.xml' | Sort-Object LastWriteTime -Descending | Select-Object -First 1
        if (!$file) { $coverageFailures += "$suite missing"; continue }
        [xml]$doc = Get-Content $file.FullName -Raw -Encoding UTF8
        $primary = if ($suite -eq 'rules') { 'HeroChess.Rules' } else { 'HeroChess.Api' }
        $target = $doc.coverage.packages.package | Where-Object name -eq $primary
        if (!$target -or [double]$target.'line-rate' -lt 0.85 -or [double]$target.'branch-rate' -lt 0.75) {
            $coverageFailures += "$primary requires 85% lines and 75% branches"
        }
        foreach ($pkg in $doc.coverage.packages.package) {
            if ($pkg.name -in 'HeroChess.Api','HeroChess.Rules','HeroChess.Contracts') {
                "- $suite / $($pkg.name) = $([math]::Round(100 * [double]$pkg.'line-rate',2))% lines, $([math]::Round(100 * [double]$pkg.'branch-rate',2))% branches"
            }
        }
    }
    ''
    foreach ($failure in $coverageFailures) { "Coverage gate failed: $failure" }
    "Runner cases with a verified BR reference: $(@($rows | Where-Object BR).Count) of $($rows.Count)."
    ''
    "Distinct rule IDs: $(@($links.Rule | Sort-Object -Unique).Count). See by-rule.csv for reverse lookup."
    'See test-cases.csv. Empty BR means unmapped. Counts include individual parameter sets.'
    "Report 5 references with matching .NET methods: $(@($workbook | Where-Object RunnerCases).Count) of $($workbook.Count). See workbook-links.csv. A method match does not certify a workbook scenario."
    if ($missing.Count) { "Unmatched workbook references: $($missing.CaseId -join ', ')" }
    if ($obsolete.Count) { "Unmatched test names: $($obsolete -join ', ')" }
)
$summary | Set-Content "$root/summary.md" -Encoding utf8
foreach ($suite in 'rules','api','frontend','benchmark') {
    if ($suite -notin $rows.Suite) { throw "Missing results for $suite" }
}
if ($coverageFailures.Count) { throw ($coverageFailures -join ', ') }
if ($obsolete.Count -or $missing.Count) { throw "Verify stale references in summary.md" }
if ($rows.Where({$_.Outcome -ne 'Passed'}).Count) { throw 'Failed or skipped cases in test-cases.csv' }
