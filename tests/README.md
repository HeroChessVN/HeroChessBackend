# Test execution

Run account-creating checks only against a disposable local environment. Do not use production credentials or a production database.

## Backend

Use PostgreSQL 18 and set `HERO_CHESS_TEST_DB` to the disposable database connection string before running the API project. The API fixture bootstraps that database and creates test accounts.

```powershell
dotnet test tests/HeroChess.Rules.Tests/HeroChess.Rules.Tests.csproj
dotnet test tests/HeroChess.IntegrationTests/HeroChess.IntegrationTests.csproj
```

The API test project contains both pure policy/algorithm tests and API/database integration tests. Its project total is not an integration-only count. `BusinessPolicyUnitTests` covers Elo, rewards, the action-limit result and configurable faction eligibility without a database.

`SupportedSkillRegistryTests` checks the application's actual registry: Thành, Rào, Khiên, Bạch Đằng Trận Pháp, Lam Sơn Quân Lược and Hịch Xuất Quân. Retired skill keys must be rejected without changing state or starting cooldown. Generic snapshot tests use synthetic `test.area` codes to verify serialization and lifecycle infrastructure; these are not catalog skills. Earlier design proposals are retained under `docs/archive/retired-command-skills/`.

### GitHub Actions CI

`.github/workflows/backend-ci.yml` runs on pushes to `master` or `ci/**`, pull requests targeting `master`, and manual **Actions → Backend CI → Run workflow** runs. It restores and builds the backend solution in Release, then runs both test projects above. The API/policy suite still runs if the Rules suite fails after a successful build; any failed test step makes the job fail.

Each run creates its own PostgreSQL 18 service with test-only credentials. The fixture installs the schema and test data; migration tests may create additional disposable databases on that service. No production database, Azure credentials or SMTP credentials are used. The service is discarded after the job.

Open the run's **Build and test backend** job for execution logs. Download **backend-tests-<commit>-<attempt>** under **Artifacts** for:

- `rules/rules.trx` and `rules/rules.html`: individual Rules test results.
- `api/api.trx` and `api/api.html`: individual API, policy and algorithm test results.
- `frontend.xml` contains Node JUnit cases from `frontend/src/*.test.js` and `tests/web/*.test.mjs`.
- `by-rule.csv` indexes tests by rule. `workbook-links.csv` cross-references Report 5 scenarios with Rules and API test methods and selects the board, piece or support branch for ADMI_018, ADMI_019, SHOP_012, SHOP_013 and BOTM_013. See [version boundaries and evidence](../docs/implementation/ci-rule-mapping-vi.md).
- `summary.md` and `test-cases.csv` contain suite totals, feature/test names, known BR links, outcomes, durations in seconds, SHA, run URL and source files. Empty BR cells require manual mapping. Local runs with uncommitted changes are labelled.
- `rules/**/*.cobertura.xml` and `api/**/*.cobertura.xml` measure .NET line coverage per assembly in each run. Overlapping assemblies must not be added together. Use the rates in the summary independently.
- The Army v2 search benchmark runs separately on every build. Enable `run_benchmarks` on manual dispatch for all seven benchmarks, including six extended evaluations. Keep performance evidence separate from functional totals.
- After successful functional tests and benchmark, every run starts a local API on a separate disposable database. Inspect the four logs in `smoke/` for HTTP, WebSocket, ranking history and mixed load.
- `run.md`: tested commit, workflow-run URL, attempt and UTC timestamp.
- `dotnet-info.txt`: SDK/runtime and runner environment details.

Reports are uploaded even when a test fails, provided the runner reaches the upload step. Artifacts are retained for 90 days subject to repository policy; download the submission evidence before it expires. For pull requests, the tested commit is normally GitHub's merge commit, recorded in `run.md`.

Use the run URL and tested commit as evidence in the test workbook. Match automated runner cases to the workbook scenarios before reporting an automation percentage; parameterized instances and feature scenarios are different counts. The frontend suite runs Node tests, with no Unity client or browser interaction. The Azure workflow is callable only from a workflow. Backend CI calls it after the tests job succeeds on a push to master or a manual master run with `deploy` selected. Manual runs default to testing only. Coverage requires 85% lines and 75% branches for Rules in the Rules suite and Api in the API suite. Missing coverage fails the job. Configure the CI job as a required check in GitHub branch protection/rulesets to block pull-request merges when tests fail; restrict direct pushes to master.

For measured production-assembly coverage, use the installed Microsoft collector:

```powershell
dotnet test tests/HeroChess.Rules.Tests/HeroChess.Rules.Tests.csproj --settings tests/coverage.runsettings --collect 'Code Coverage' --results-directory artifacts/coverage/rules
```

Use the same settings for the API project with a disposable database. The filter includes Rules, API and Contracts assemblies and excludes test assemblies. Report each assembly's line and branch rates separately from test pass rates. Coverage of an individual skill handler is not whole-system coverage.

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
