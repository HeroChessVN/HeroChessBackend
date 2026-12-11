param([ValidateRange(1024,65535)][int]$Port=5014)
$ErrorActionPreference='Stop'
$taskRepo=(Resolve-Path (Join-Path $PSScriptRoot '..')).Path
$taskOutput=Join-Path $taskRepo 'artifacts/web-test-local'
New-Item -ItemType Directory -Path $taskOutput -Force | Out-Null
$taskDocker=(Get-Command docker -ErrorAction SilentlyContinue).Source
if (!$taskDocker) { $taskDocker='C:/Program Files/Docker/Docker/resources/bin/docker.exe' }
$taskContainer='herochess-web-test'
$taskApi='http://127.0.0.1:'+ $Port
$taskServer=$null
# The runner owns only this explicitly labelled local container and volume. No project .env is loaded.
& $taskDocker info --format '{{.ServerVersion}}' | Out-Null
if ($LASTEXITCODE -ne 0) { throw 'Start Docker Desktop before running the local web test.' }
$taskExisting=& $taskDocker ps -a --filter ('name=^/'+$taskContainer+'$') --format '{{.Names}}'
if ($taskExisting) {
  $taskInfo=(& $taskDocker inspect $taskContainer | ConvertFrom-Json)[0]
  $taskLabel=$taskInfo.Config.Labels.'com.herochess.purpose'
  if ($taskLabel -ne 'web-test') {throw 'Container name is already used by another task.'}
  & $taskDocker start $taskContainer | Out-Null
} else {
  & $taskDocker run --detach --name $taskContainer --label com.herochess.purpose=web-test --publish 127.0.0.1:55438:5432 --mount type=volume,source=herochess-web-test-data,target=/var/lib/postgresql/data --env POSTGRES_PASSWORD=HeroChessLocalOnly2026 postgres:17.12-alpine | Out-Null
}
if ($LASTEXITCODE -ne 0) {throw 'Could not start the isolated local database.'}
for($taskAttempt=0;$taskAttempt -lt 30;$taskAttempt++) {
  & $taskDocker exec $taskContainer pg_isready -U postgres *> $null
  if($LASTEXITCODE -eq 0){break};Start-Sleep -Seconds 1
}
$env:ConnectionStrings__DefaultConnection='Host=127.0.0.1;Port=55438;Database=postgres;Username=postgres;Password=HeroChessLocalOnly2026'
$env:ASPNETCORE_ENVIRONMENT='Development'
$env:DatabaseBootstrap__Enabled='true'
$env:DatabaseBootstrap__SeedDevelopmentFixtures='true'
$env:DatabaseBootstrap__IsProductionDatabase='false'
$env:Onboarding__GrantDevelopmentFixtureHeroes='true'
$env:Onboarding__DevelopmentStartingCoins='100000'
$env:Onboarding__DevelopmentAdminEmails__0='web-admin@herochess.local'
$env:AccountEmail__Enabled='false'
$env:MatchRuntime__NewFactionSkillsEnabled='true'
$env:MatchRuntime__HeroTraitsEnabled='true'
$env:Logging__LogLevel__Microsoft='Warning'
$env:Logging__LogLevel__Default='Warning'
Push-Location $taskRepo
try {
  if(!(Test-Path (Join-Path $PSScriptRoot 'node_modules/vite/bin/vite.js'))) {
    & npm.cmd ci --prefix frontend
    if($LASTEXITCODE -ne 0){throw 'npm ci failed.'}
  }
  & node (Join-Path $PSScriptRoot 'node_modules/vite/bin/vite.js') build $PSScriptRoot --config (Join-Path $PSScriptRoot 'vite.config.js')
  if($LASTEXITCODE -ne 0){throw 'Frontend build failed.'}
  & dotnet build HeroChess.Api/HeroChess.Api.csproj --nologo
  if($LASTEXITCODE -ne 0){throw 'Backend build failed.'}
  $taskListening=Get-NetTCPConnection -LocalPort $Port -State Listen -ErrorAction SilentlyContinue
  if($taskListening){throw ('Port '+$Port+' is already in use. Stop the old runner first or pass -Port.')}
  $taskServer=Start-Process dotnet -ArgumentList @('run','--no-build','--no-launch-profile','--project','HeroChess.Api/HeroChess.Api.csproj','--urls',$taskApi) -WorkingDirectory $taskRepo -WindowStyle Hidden -PassThru -RedirectStandardOutput (Join-Path $taskOutput 'api.log') -RedirectStandardError (Join-Path $taskOutput 'api-error.log')
  $taskReady=$false
  for($taskAttempt=0;$taskAttempt -lt 60;$taskAttempt++){
    if($taskServer.HasExited){throw 'API exited. Read artifacts/web-test-local/api.log.'}
    try{if((Invoke-RestMethod ($taskApi+'/health/ready')).status -eq 'ready'){$taskReady=$true;break}}catch{}
    Start-Sleep -Seconds 1
  }
  if(!$taskReady){throw 'API did not become ready. Read artifacts/web-test-local/api.log.'}
  # These Development-only placeholder skills deliberately have no gameplay handler.
  & $taskDocker exec $taskContainer psql -U postgres -d postgres -c 'UPDATE hero_chess.team_skill SET is_enabled=false WHERE is_test_fixture' | Out-Null
  function Invoke-TestApi([string]$Path,[string]$Method='GET',$Body=$null,$Token=$null){
    $taskHeaders=@{'X-HeroChess-Capabilities'='army-v2';'X-HeroChess-Client-Version'='2.0.0'}
    if($Token){$taskHeaders.Authorization='Bearer '+$Token}
    $taskArgs=@{Uri=$taskApi+'/api/v1'+$Path;Method=$Method;Headers=$taskHeaders;ContentType='application/json'}
    if($null -ne $Body){$taskArgs.Body=($Body|ConvertTo-Json -Depth 30)}
    try{Invoke-RestMethod @taskArgs}catch{
      $taskFailure=$_.ErrorDetails.Message
      if(!$taskFailure -and $_.Exception.Response){$taskReader=New-Object System.IO.StreamReader($_.Exception.Response.GetResponseStream());try{$taskFailure=$taskReader.ReadToEnd()}finally{$taskReader.Dispose()}}
      throw ('Local test API '+$Method+' '+$Path+': '+$taskFailure)
    }
  }
  foreach($taskEmail in @('web-admin@herochess.local','player1@herochess.local','player2@herochess.local')){
    $taskCredentials=@{email=$taskEmail;password='HeroTest2026!'}
    $taskAccountCount=& $taskDocker exec $taskContainer psql -U postgres -d postgres -t -A -c ("SELECT count(*) FROM hero_chess.user_account WHERE lower(email)='"+$taskEmail+"'")
    if($LASTEXITCODE -ne 0){throw 'Could not check local fixture accounts.'}
    if([int]$taskAccountCount -eq 0){Invoke-TestApi '/auth/register' 'POST' $taskCredentials | Out-Null}
  }
  $taskAdmin=(Invoke-TestApi '/auth/login?useCookies=false' 'POST' @{email='web-admin@herochess.local';password='HeroTest2026!'}).accessToken
  if(!(Invoke-TestApi '/game-release')){
    $taskDraft=Invoke-TestApi '/admin/game-releases' 'POST' @{version='web-test-army-v2'} $taskAdmin
    $taskDraft=Invoke-TestApi ('/admin/game-releases/'+$taskDraft.release.id) 'PUT' @{expectedRevision=$taskDraft.revision;configuration=$taskDraft.release.configuration;parameterPolicy=$taskDraft.parameterPolicy;changelogTitle='Army v2 local test';changelogBody='Isolated local test: 6-20 pieces, 50 SP, configurable deployment. No production data.';minClientVersion='2.0.0'} $taskAdmin
    Invoke-TestApi ('/admin/game-releases/'+$taskDraft.release.id+'/publish') 'POST' @{expectedRevision=$taskDraft.revision} $taskAdmin | Out-Null
  }
  $taskCodes=Invoke-TestApi '/admin/gift-codes?query=WEBTEST100' 'GET' $null $taskAdmin
  if(!($taskCodes.items | Where-Object { $_.code -eq 'WEBTEST100' })){
    Invoke-TestApi '/admin/gift-codes' 'POST' @{code='WEBTEST100';rewardKind='coin';rewardQuantity=100;maxPerPlayer=1;isActive=$true;reason='Isolated local frontend test';audience='all';usageMode='per_player'} $taskAdmin | Out-Null
  }
  @{pid=$taskServer.Id;url=$taskApi+'/react/';container=$taskContainer}|ConvertTo-Json|Set-Content (Join-Path $taskOutput 'session.json')
  Write-Host ('Ready: '+$taskApi+'/react/')
  Write-Host 'Players: player1@herochess.local / player2@herochess.local'
  Write-Host 'Local password: HeroTest2026!  |  Admin: web-admin@herochess.local'
  Write-Host 'Open two browser profiles for Ranked/Custom. Build an army and save ready first.'
  Write-Host 'Ctrl+C stops this API. Docker volume keeps only this local test data.'
  while(!$taskServer.HasExited){Start-Sleep -Seconds 1}
}
finally {
  if($taskServer -and !$taskServer.HasExited){& taskkill /PID $taskServer.Id /T /F | Out-Null}
  Pop-Location
}
