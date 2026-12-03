# Test execution

Run account-creating checks only against a disposable local environment. Do not use production credentials or a production database.

## Backend

Use PostgreSQL 18 and set `HERO_CHESS_TEST_DB` to the disposable database connection string before running the API project. The API fixture bootstraps that database and creates test accounts.

```powershell
dotnet test tests/HeroChess.Rules.Tests/HeroChess.Rules.Tests.csproj
dotnet test tests/HeroChess.IntegrationTests/HeroChess.IntegrationTests.csproj
```

The API test project contains both pure policy/algorithm tests and API/database integration tests. Its project total is not an integration-only count. `BusinessPolicyUnitTests` covers Elo, rewards, the action-limit result and configurable faction eligibility without a database.

For measured production-assembly coverage, use the installed Microsoft collector:

```powershell
dotnet test tests/HeroChess.Rules.Tests/HeroChess.Rules.Tests.csproj --settings tests/coverage.runsettings --collect 'Code Coverage' --results-directory artifacts/coverage/rules
```

Use the same settings for the API project with a disposable database. The filter includes Rules, API and Contracts assemblies and excludes test assemblies. Report each assembly's line and branch rates separately from test pass rates. Coverage of an individual skill handler is not whole-system coverage. Retired handler compatibility tests do not make those skills current product features.

For a small repeatability check on the same disposable database:

```powershell
dotnet test tests/HeroChess.IntegrationTests/HeroChess.IntegrationTests.csproj --filter 'FullyQualifiedName~Hero_editor_requires_identity|FullyQualifiedName~Production_onboarding|FullyQualifiedName~Skill_timing_edits'
```

## Web clients

```powershell
npm --prefix frontend test
node --test tests/web/*.test.mjs
```

Run `npm test` separately in HeroChessAdminWeb. The `tests/web` harness supplies a VM DOM/socket environment; it is not a real-browser end-to-end suite.

## Unity test package

`tests/unity/EditMode` contains the test-only assembly used for the Report 5 EditMode run. Copy its four files into `Assets/HeroChess/Tests/EditMode` in the Unity project, then run EditMode tests in Unity Test Runner. It requires the project's existing Newtonsoft JSON package and Unity Test Framework. No gameplay assembly or runtime script needs modification.

The package checks the loaded `Assembly-CSharp` types through reflection because the existing runtime scripts do not have an assembly definition. It tests formation readiness, clock warnings, cooldown display, replay validation, result labels and basic movement helpers. It does not verify scene rendering or complete client workflows. The temporary package was removed from the game project after execution; its maintained copy is here.

## Native HTTP and WebSocket

Start a local Development API with a separate fixture-enabled database. Enable development fixture ownership and both Hero Trait and faction-skill feature flags. Keep it separate from the API test suite database.

```powershell
$env:HERO_CHESS_SMOKE_URL='http://127.0.0.1:5197'
node tests/live/ws-smoke.mjs
$env:SMOKE_BASE='http://127.0.0.1:5197/api/v1'
node tests/live/ranking-history-smoke.mjs
node tests/live/traffic-smoke.mjs
```

These checks create accounts and match data. The smoke scripts reuse the frontend's validated lineup helper instead of selecting catalog entries by list position.

For a bounded local load run:

```powershell
$env:LOAD_USERS='4'
$env:LOAD_SECONDS='30'
$env:LOAD_MODE='mixed'
node tests/live/capacity-smoke.mjs
```

Retain the result files before updating a report. Count parameterized runner instances separately from aggregated feature scenarios. A passing automated inventory is not a statement/branch coverage measurement or user acceptance.
