# Run in a dedicated pwsh process with a fresh, disposable PostgreSQL database.
param([string]$Api = 'HeroChess.Api/bin/Release/net10.0/HeroChess.Api.dll',
      [string]$Output = 'artifacts/ci/smoke', [int]$Port = 5197)
$ErrorActionPreference = 'Stop'
if ($env:HERO_CHESS_TEST_DB -notmatch '^Host=127\.0\.0\.1;Port=\d+;Database=hc_smoke\w*;Username=postgres;Password=[^;]+$') {
    throw 'Expected a disposable localhost database named hc_smoke*'
}
$env:HERO_CHESS_SMOKE_URL = "http://127.0.0.1:$Port"
$env:SMOKE_BASE = "$env:HERO_CHESS_SMOKE_URL/api/v1"
$env:ASPNETCORE_ENVIRONMENT = $env:DOTNET_ENVIRONMENT = 'Development'
$env:ConnectionStrings__DefaultConnection = $env:HERO_CHESS_TEST_DB
$env:DatabaseBootstrap__Enabled = $env:DatabaseBootstrap__SeedDevelopmentFixtures = 'true'
$env:DatabaseBootstrap__IsProductionDatabase = $env:AccountEmail__Enabled = $env:Observability__Enabled = 'false'
$env:Onboarding__GrantDevelopmentFixtureHeroes = 'true'
$env:Onboarding__DevelopmentStartingCoins = '1000'
$env:MatchRuntime__NewFactionSkillsEnabled = 'true'
$env:LOAD_MODE = 'mixed'
$env:LOAD_USERS = '4'
$env:LOAD_SECONDS = '30'
New-Item -ItemType Directory -Force $Output | Out-Null
$apiFile = Get-Item $Api
$opts = @{FilePath='dotnet'; ArgumentList=@('HeroChess.Api.dll','--urls',$env:HERO_CHESS_SMOKE_URL)
    WorkingDirectory=$apiFile.DirectoryName; PassThru=$true
    RedirectStandardOutput="$Output/../smoke-server.log"; RedirectStandardError="$Output/../smoke-errors.log"}
if ($IsWindows) { $opts.WindowStyle = 'Hidden' }
$server = Start-Process @opts
try {
    for ($i=0; $i -lt 90; $i++) {
        if ($server.HasExited) { throw 'Local API stopped before readiness' }
        try { Invoke-RestMethod "$env:HERO_CHESS_SMOKE_URL/health/ready" -TimeoutSec 3 | Out-Null; break }
        catch { Start-Sleep 1 }
    }
    if ($i -eq 90 -or $server.HasExited) { throw 'Local API not ready' }
    foreach ($name in 'traffic','ws','ranking-history','capacity') {
        if ($server.HasExited) { throw 'Local API stopped during smoke tests' }
        node "$PSScriptRoot/$name-smoke.mjs" > "$Output/$name.log"
        if ($LASTEXITCODE) { throw "$name smoke failed" }
        Write-Host "$name passed"
        if ($name -ne 'capacity') { Start-Sleep 6 }
    }
} finally {
    if (!$server.HasExited) { $server.Kill($true); $server.WaitForExit() }
}
