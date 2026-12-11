$ErrorActionPreference='Stop'
$taskRepo=(Resolve-Path (Join-Path $PSScriptRoot '..')).Path
$taskSessionFile=Join-Path $taskRepo 'artifacts/web-test-local/session.json'
if(Test-Path -LiteralPath $taskSessionFile){
  $taskSession=Get-Content -LiteralPath $taskSessionFile|ConvertFrom-Json
  $taskProcess=Get-CimInstance Win32_Process -Filter ('ProcessId='+[int]$taskSession.pid)
  # Check command identity, not just a possibly reused PID from an old run.
  if($taskProcess){
    $taskOrigin=([uri]$taskSession.url).GetLeftPart([System.UriPartial]::Authority)
    if($taskProcess.CommandLine -notlike '*HeroChess.Api/HeroChess.Api.csproj*' -or $taskProcess.CommandLine -notlike ('*'+$taskOrigin+'*')){throw 'PID belongs to another process; refusing to stop it.'}
    & taskkill /PID $taskSession.pid /T /F
  }
}
$taskDocker=(Get-Command docker -ErrorAction SilentlyContinue).Source
if(!$taskDocker){$taskDocker='C:/Program Files/Docker/Docker/resources/bin/docker.exe'}
$taskExists=& $taskDocker ps -a --filter name=^/herochess-web-test$ --format '{{.Names}}'
if($taskExists){
  $taskInfo=(& $taskDocker inspect herochess-web-test|ConvertFrom-Json)[0]
  if($taskInfo.Config.Labels.'com.herochess.purpose' -ne 'web-test'){throw 'Database container is not owned by this runner.'}
  & $taskDocker stop herochess-web-test | Out-Null
}
Write-Host 'Local API/database stopped. Test data remains in the Docker volume.'
