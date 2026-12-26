using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using HeroChess.Api.Data;
using HeroChess.Api.Infrastructure;
using HeroChess.Api.Services;
using HeroChess.Contracts;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace HeroChess.IntegrationTests;

public sealed partial class UserMigrationTests
{
    [Theory]
    [InlineData("ranked")]
    [InlineData("custom")]
    public void FirstTurnKeepsColorsAndUsesStrictThreshold(string mode)
    {
        for (int gap = 0; gap <= 6; gap++)
        {
            Assert.Equal(gap > 3 ? "Black" : "Red", MatchSelectionService.FirstTurn(mode, 50, 50 - gap).ToString());
            Assert.Equal("Red", MatchSelectionService.FirstTurn(mode, 50 - gap, 50).ToString());
        }
        Assert.Equal("Red", MatchSelectionService.FirstTurn("bot", 50, 30).ToString());
    }

    [Fact]
    public async Task ArmyV2HttpFlowPinsSelectingReleaseAndSettlesDifferentArmies()
    {
        await WithLegacyDatabase(async (connection, connectionString) =>
        {
            await Execute(connection, "DROP SCHEMA hero_chess CASCADE; DROP SCHEMA identity CASCADE");
            var previous = Environment.GetEnvironmentVariable("HERO_CHESS_TEST_DB");
            Environment.SetEnvironmentVariable("HERO_CHESS_TEST_DB", connectionString);
            try
            {
                await using var factory = new HeroChessFactory();
                var json = new JsonSerializerOptions(JsonSerializerDefaults.Web);
                async Task<T> Send<T>(HttpClient client, HttpMethod method, string url, object? body = null)
                {
                    using var request = new HttpRequestMessage(method, "/api/v1" + url);
                    if (body is not null) request.Content = JsonContent.Create(body, options: json);
                    using var response = await client.SendAsync(request);
                    Assert.True(response.IsSuccessStatusCode, url + ": " + await response.Content.ReadAsStringAsync());
                    return (await response.Content.ReadFromJsonAsync<T>(json))!;
                }
                async Task<HttpClient> Account(string email)
                {
                    var client = factory.CreateClient(); var password = "A1!" + Guid.NewGuid().ToString("N");
                    using var register = await client.PostAsJsonAsync("/api/v1/auth/register", new { email, password });
                    register.EnsureSuccessStatusCode();
                    var auth = await Send<JsonElement>(client, HttpMethod.Post, "/auth/login?useCookies=false", new { email, password });
                    client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", auth.GetProperty("accessToken").GetString());
                    return client;
                }
                using var rootClient = factory.CreateClient(new() { AllowAutoRedirect = false });
                foreach (var path in new[] { "/", "/index.html" })
                {
                    using var redirect = await rootClient.GetAsync(path + "?demo=1");
                    Assert.Equal(HttpStatusCode.Redirect, redirect.StatusCode);
                    Assert.Equal("/react/?demo=1", redirect.Headers.Location?.OriginalString);
                }
                var admin = await Account(factory.DevelopmentAdminEmail);
                var first = await Account("first-" + Guid.NewGuid().ToString("N") + "@hero.local");
                var second = await Account("second-" + Guid.NewGuid().ToString("N") + "@hero.local");
                var observer = await Account("observer-" + Guid.NewGuid().ToString("N") + "@hero.local");
                using var denied = await first.PostAsJsonAsync("/api/v1/admin/game-releases", new CreateGameReleaseRequest("forbidden"));
                Assert.Equal(HttpStatusCode.Forbidden, denied.StatusCode);
                // Test fixture skills deliberately have no handlers; they must not be published as live content.
                await using (var scope = factory.Services.CreateAsyncScope())
                    await scope.ServiceProvider.GetRequiredService<AppDbContext>().TeamSkills.Where(x => x.IsTestFixture)
                        .ExecuteUpdateAsync(x => x.SetProperty(s => s.IsEnabled, false));
                // 03_seed_dev_only đánh dấu Trần Bình Trọng là fixture để test Trait. Khôi phục trạng thái sản phẩm.
                await Execute(connection, "UPDATE hero_chess.hero SET is_test_fixture=false WHERE code='tran-binh-trong-elephant'");
                var draft = await Send<AdminGameReleaseDto>(admin, HttpMethod.Post, "/admin/game-releases", new CreateGameReleaseRequest("http-v2"));
                var update = new UpdateGameReleaseRequest(draft.Revision, new(), GameplayParameterDefaults.Create(), "Army v3", "Deployment test", "2.0.0");
                using var invalid = await admin.PutAsJsonAsync("/api/v1/admin/game-releases/" + draft.Release.Id, update with { Configuration = new() { SetupBudget = 1000000 } });
                Assert.Equal(HttpStatusCode.UnprocessableEntity, invalid.StatusCode);
                var validation = await invalid.Content.ReadFromJsonAsync<JsonElement>(json);
                Assert.True(validation.GetProperty("details").TryGetProperty("setupBudget", out _));
                using var unsafeRules = await admin.PutAsJsonAsync("/api/v1/admin/game-releases/" + draft.Release.Id,
                    update with { Configuration = new() { MinArmyPieces = 8, MinMajorAndSupportPieces = 0, SetupBudget = 60 } });
                Assert.Equal(HttpStatusCode.UnprocessableEntity, unsafeRules.StatusCode);
                var saves = await Task.WhenAll(admin.PutAsJsonAsync("/api/v1/admin/game-releases/" + draft.Release.Id, update), admin.PutAsJsonAsync("/api/v1/admin/game-releases/" + draft.Release.Id, update));
                Assert.Single(saves, x => x.StatusCode == HttpStatusCode.OK); Assert.Single(saves, x => x.StatusCode == HttpStatusCode.Conflict);
                foreach (var response in saves) response.Dispose();
                draft = (await Send<AdminGameReleaseDto[]>(admin, HttpMethod.Get, "/admin/game-releases")).Single();
                var published = await Send<AdminGameReleaseDto>(admin, HttpMethod.Post, "/admin/game-releases/" + draft.Release.Id + "/publish", new PublishGameReleaseRequest(draft.Revision));
                using var oldClient = await first.PostAsJsonAsync("/api/v1/lineups", new { name = "Old client", rulesetId = published.Release.RulesetId, entries = Array.Empty<object>(), skills = Array.Empty<object>() });
                Assert.Equal((HttpStatusCode)426, oldClient.StatusCode);
                foreach (var client in new[] { first, second, observer })
                {
                    client.DefaultRequestHeaders.Add("X-HeroChess-Capabilities", "army-v2");
                    client.DefaultRequestHeaders.Add("X-HeroChess-Client-Version", "2.0.0");
                }
                using var newcomer = await Account("starter-" + Guid.NewGuid().ToString("N") + "@hero.local");
                newcomer.DefaultRequestHeaders.Add("X-HeroChess-Capabilities", "army-v2");
                newcomer.DefaultRequestHeaders.Add("X-HeroChess-Client-Version", "3.0.0");
                var starter = Assert.Single(await Send<LineupDto[]>(newcomer, HttpMethod.Get, "/lineups"));
                Assert.True(starter.IsValid);
                Assert.Equal(16, starter.Entries.Count);
                Assert.Equal(3, starter.Skills.Count);
                Assert.Equal(45, starter.TotalSp);
                var catalog = await Send<CatalogDto>(first, HttpMethod.Get, "/catalog");
                foreach (var code in new[] { "tran-binh-trong-elephant", "le-lai-advisor", "ly-van-buu-horse" }) Assert.True(catalog.Heroes.Single(h => h.Code == code).IsOwned);
                Assert.Equal(3, catalog.Ruleset.Config.GetProperty("armyDeploymentVersion").GetInt32());
                Assert.Equal(2, catalog.ArmyVersion);
                Assert.Equal(10, catalog.Ruleset.Config.GetProperty("minArmyPieces").GetInt32());
                Assert.Equal(2, catalog.Ruleset.Config.GetProperty("minMajorAndSupportPieces").GetInt32());
                var staged = await Send<AdminHeroDto>(admin, HttpMethod.Post, "/admin/heroes",
                    new AdminHeroUpsertRequest(null, "Lê Lai", "ADVISOR", 2, "200", true, true, true, "lelai", null, null,
                        "Check release boundary", (await Send<AdminHeroOptionsDto>(admin, HttpMethod.Get, "/admin/hero-options")).Characters.First().Id));
                await using (var workshopScope = factory.Services.CreateAsyncScope())
                {
                    var context = workshopScope.ServiceProvider.GetRequiredService<AppDbContext>();
                    Assert.False(await (await ReleaseBalance.AvailableAsync(context, default)).AnyAsync(h => h.Id == staged.Id));
                }
                Assert.DoesNotContain((await Send<CatalogDto>(first, HttpMethod.Get, "/catalog")).Heroes, h => h.Id == staged.Id);
                Assert.Empty(catalog.Slots);
                Assert.All(catalog.Classes, c => Assert.Null(c.RequiredCount));
                var soldiers = catalog.Classes.Single(c => c.Code == "SOLDIER");
                Assert.Equal(3, soldiers.MinCount);
                Assert.Equal(9, soldiers.MaxCount);
                HeroDto Hero(string code) => catalog.Heroes.Single(x => x.Code == code);
                using var removeSoldier = await admin.PatchAsJsonAsync("/api/v1/admin/heroes/" + Hero("linh-nha-tran-soldier").Id,
                    new { isStarter = false, reason = "Test last starter soldier" });
                Assert.Equal(HttpStatusCode.UnprocessableEntity, removeSoldier.StatusCode);
                Assert.Contains("INVALID_STARTER_ARMY", await removeSoldier.Content.ReadAsStringAsync());

                var samples = new List<GameMatch>();
                async Task CheckFaction(string key, int sp, List<LineupEntryInput> pieces)
                {
                    string[] keys = ["khien", "rao", key];
                    var commands = keys.Select((k,i) => new LineupSkillInput(i+1,
                        catalog.TeamSkills.Single(s => s.ImplementationKey == k).Id)).ToArray();
                    var team = await Send<LineupDto>(newcomer, HttpMethod.Post, "/lineups",
                        new SaveLineupRequest(key, starter.RulesetId, pieces, commands));
                    Assert.Equal(sp, team.TotalSp);
                    var ticket = await Send<MatchmakingTicketDto>(newcomer, HttpMethod.Post, "/matchmaking/tickets", new CreateMatchmakingTicketRequest("bot", "easy"));
                    var url = "/matches/" + ticket.MatchId;
                    await Send<MatchSelectionDto>(newcomer, HttpMethod.Put, url + "/selection", new SelectLineupRequest(team.Id, team.Revision));
                    await Send<MatchSelectionDto>(newcomer, HttpMethod.Post, url + "/confirm");
                    var snapshot = await Send<MatchStateDto>(newcomer, HttpMethod.Get, url + "/state");
                    Assert.Equal("active", snapshot.Status);
                    Assert.Contains(key, snapshot.State.GetRawText());
                    if (Environment.GetEnvironmentVariable("HERO_CHESS_BOT_EVALUATION") == "1")
                    {
                        await using var sampleScope = factory.Services.CreateAsyncScope();
                        samples.Add(await sampleScope.ServiceProvider.GetRequiredService<AppDbContext>().Matches
                            .AsNoTracking().Include(m => m.State).Include(m => m.Participants).SingleAsync(m => m.Id == ticket.MatchId));
                    }
                    await Send<MatchCommandResultDto>(newcomer, HttpMethod.Post, url + "/commands",
                        new MatchCommandRequest(Guid.NewGuid(), snapshot.Version, JsonSerializer.SerializeToElement(new { type = "resign" }, json)));
                }
                await CheckFaction("bach_dang_tran_phap", 48, [..starter.Entries, new(17, Hero("tran-binh-trong-elephant").Id, null, 3, 2)]);
                await CheckFaction("lam_son_quan_luoc", 46, starter.Entries.Select(e => e.SlotNo == 4
                    ? e with { HeroId = Hero("le-lai-advisor").Id } : e).ToList());
                await CheckFaction("hich_xuat_quan", 47, starter.Entries.Select(e => e.SlotNo switch
                {
                    5 => e with { HeroId = Hero("nguyen-nhac-general").Id },
                    16 => new(16, Hero("ly-van-buu-horse").Id, null, 5, 2),
                    _ => e
                }).ToList());
                if (samples.Count > 0)
                {
                    await using var benchmark = factory.Services.CreateAsyncScope();
                    var dispatcher = benchmark.ServiceProvider.GetRequiredService<HeroChess.Rules.Skills.CommandSkillDispatcher>();
                    BotUpgradeEvaluationTests.CompareStarters(samples, new BotEngine(dispatcher));
                }
                var entries = new List<LineupEntryInput> {
                    new(1, Hero("dev-slot-5").Id, null, 4, 0), new(2, Hero("dev-slot-4").Id, null, 3, 0), new(3, Hero("dev-slot-6").Id, null, 5, 0),
                    new(4, Hero("dev-slot-12").Id, null, 4, 3), new(5, Hero("dev-slot-12").Id, null, 0, 3), new(6, Hero("dev-slot-12").Id, null, 8, 3),
                    new(7, Hero("dev-slot-3").Id, null, 2, 2), new(8, Hero("dev-slot-7").Id, null, 6, 0),
                    new(9, Hero("dev-slot-2").Id, null, 1, 0), new(10, Hero("dev-slot-8").Id, null, 7, 2) };
                var skills = catalog.TeamSkills.Where(x => x.FactionId is null).Take(3).Select((x, i) => new LineupSkillInput(i + 1, x.Id)).ToArray();
                var input = new SaveLineupRequest("Ten pieces", catalog.Ruleset.Id, entries, skills);
                var incomplete = await Send<LineupDto>(first, HttpMethod.Post, "/lineups", input with { IsDraft = true, Entries = entries.Take(2).ToArray(), Skills = [] });
                Assert.True(incomplete.IsDraft); Assert.False(incomplete.IsValid);
                Assert.Empty(incomplete.ValidationErrors);
                using var guards = await first.PostAsJsonAsync("/api/v1/lineups", input with { Entries = entries.Take(3).ToArray() });
                Assert.Equal(HttpStatusCode.UnprocessableEntity, guards.StatusCode);
                var errors = (await guards.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("details").EnumerateArray()
                    .Select(e => e.GetProperty("code").GetString()).ToArray();
                Assert.Contains("ENTRY_COUNT", errors);
                Assert.Contains("MAJOR_SUPPORT_COUNT", errors);
                Assert.Contains("CLASS_COUNT_SOLDIER", errors);
                using var admission = await first.PostAsJsonAsync("/api/v1/matchmaking/tickets", new CreateMatchmakingTicketRequest("ranked"));
                Assert.Equal(HttpStatusCode.UnprocessableEntity, admission.StatusCode);
                using var center = await first.PostAsJsonAsync("/api/v1/lineups", input with
                {
                    Entries = entries.Append(new(11, Hero("dev-slot-1").Id, null, 4, 1)).ToArray()
                });
                Assert.Equal(HttpStatusCode.UnprocessableEntity, center.StatusCode);
                var centerError = Assert.Single((await center.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("details").EnumerateArray());
                Assert.Equal("PALACE_CENTER_OCCUPIED", centerError.GetProperty("code").GetString());
                Assert.Equal(11, centerError.GetProperty("slotNo").GetInt32());
                using var collision = await first.PostAsJsonAsync("/api/v1/lineups", input with { Entries = entries.Select(x => x.SlotNo == 6 ? x with { StartX = 4 } : x).ToArray() });
                Assert.Equal(HttpStatusCode.UnprocessableEntity, collision.StatusCode);
                using var oldRow = await first.PostAsJsonAsync("/api/v1/lineups", input with { Entries = entries.Select(x => x.SlotNo >= 4 ? x with { StartY = 2 } : x).ToArray() });
                Assert.Equal(HttpStatusCode.UnprocessableEntity, oldRow.StatusCode);
                var firstArmy = await Send<LineupDto>(first, HttpMethod.Post, "/lineups", input);
                Assert.True(firstArmy.IsValid); Assert.Equal(2, firstArmy.ArmyVersion);
                // Dữ liệu cũ trong DB phải dùng được ngay, không yêu cầu người chơi lưu lại.
                await Execute(connection, $"UPDATE hero_chess.lineup_entry SET start_y=2 WHERE lineup_id='{firstArmy.Id}' AND class_code='SOLDIER'");
                var loaded = (await Send<LineupDto[]>(first, HttpMethod.Get, "/lineups")).Single(x => x.Id == firstArmy.Id);
                Assert.True(loaded.IsValid);
                Assert.Equal(3, loaded.Entries.Count(e => e.StartY == 3));
                Assert.Equal(firstArmy.Revision, loaded.Revision);
                var secondArmy = await Send<LineupDto>(second, HttpMethod.Post, "/lineups", input with { Name = "Eleven pieces", Entries = entries.Append(new(11, Hero("dev-slot-1").Id, null, 0, 1)).ToArray() });
                // Equal color histories: queue the heavier army first so it gets red.
                Assert.True(secondArmy.TotalSp - firstArmy.TotalSp > 3);
                await Send<MatchmakingTicketDto>(second, HttpMethod.Post, "/matchmaking/tickets", new CreateMatchmakingTicketRequest("ranked"));
                var pair = await Send<MatchmakingTicketDto>(first, HttpMethod.Post, "/matchmaking/tickets", new CreateMatchmakingTicketRequest("ranked"));
                var matchId = pair.MatchId!.Value;
                await Send<MatchSelectionDto>(first, HttpMethod.Put, "/matches/" + matchId + "/selection", new SelectLineupRequest(firstArmy.Id, firstArmy.Revision));
                await Send<MatchSelectionDto>(second, HttpMethod.Put, "/matches/" + matchId + "/selection", new SelectLineupRequest(secondArmy.Id, secondArmy.Revision));
                using var outside = await observer.GetAsync("/api/v1/catalog?matchId=" + matchId);
                Assert.Equal(HttpStatusCode.NotFound, outside.StatusCode);
                await Send<LineupDto>(observer, HttpMethod.Post, "/lineups", input);
                var waiting = await Send<MatchmakingTicketDto>(observer, HttpMethod.Post, "/matchmaking/tickets", new CreateMatchmakingTicketRequest("ranked"));
                Assert.Equal("waiting", waiting.Status);
                // Publish while selecting: the old match and client version continue to work.
                var next = await Send<AdminGameReleaseDto>(admin, HttpMethod.Post, "/admin/game-releases", new CreateGameReleaseRequest("http-v3"));
                next = await Send<AdminGameReleaseDto>(admin, HttpMethod.Put, "/admin/game-releases/" + next.Release.Id,
                    new UpdateGameReleaseRequest(next.Revision, new() { TurnSeconds = 60, SelectionSeconds = 60, MaxHorses = 5, MaxSoldiers = 8 }, GameplayParameterDefaults.Create(), "Next release", "Frozen match test", "3.0.0"));
                await Send<AdminGameReleaseDto>(admin, HttpMethod.Post, "/admin/game-releases/" + next.Release.Id + "/publish", new PublishGameReleaseRequest(next.Revision));
                await factory.Services.GetRequiredService<MatchmakingService>().SweepTicketsAsync(default);
                var cancelledTicket = await Send<MatchmakingTicketDto>(observer, HttpMethod.Get, "/matchmaking/tickets/" + waiting.TicketId);
                Assert.Equal("release_changed", cancelledTicket.Status);
                var pinned = await Send<CatalogDto>(first, HttpMethod.Get, "/catalog?matchId=" + matchId);
                Assert.Equal(published.Release.RulesetId, pinned.Ruleset.Id); Assert.Equal(90, pinned.Ruleset.TurnSeconds);
                var available = await Send<LineupDto[]>(first, HttpMethod.Get, "/lineups?matchId=" + matchId);
                Assert.True(available.Single(x => x.Id == firstArmy.Id).IsValid);
                // Mô phỏng snapshot cũ bị lỗi sau khi bên thứ nhất khóa. Client không được tự đặt Xe trong cung địch.
                await Send<MatchSelectionDto>(first, HttpMethod.Post, "/matches/" + matchId + "/confirm");
                await using (var scope = factory.Services.CreateAsyncScope())
                {
                    var context = scope.ServiceProvider.GetRequiredService<AppDbContext>();
                    var locked = await context.MatchParticipants.SingleAsync(p => p.MatchId == matchId && p.ConfirmedAt != null);
                    var frozen = GameJson.Read<FrozenLineup>(locked.LineupSnapshot);
                    locked.LineupSnapshot = GameJson.Document(frozen with { Pieces = frozen.Pieces.Select(p => p.SlotNo == 7
                        ? p with { ClassCode = "ROOK", StartX = 4, StartY = 8 } : p).ToArray() });
                    await context.SaveChangesAsync();
                }
                using var badOpening = await second.PostAsync("/api/v1/matches/" + matchId + "/confirm", null);
                Assert.Equal(HttpStatusCode.UnprocessableEntity, badOpening.StatusCode);
                Assert.Contains("INVALID_OPENING", await badOpening.Content.ReadAsStringAsync());
                var retry = await Send<MatchSelectionDto>(first, HttpMethod.Put, "/matches/" + matchId + "/selection", new SelectLineupRequest(firstArmy.Id, firstArmy.Revision));
                Assert.All(retry.Sides, s => Assert.False(s.Confirmed));
                Assert.Null(retry.Sides.Single(s => !s.IsSelf).SelectedLineup);
                await Send<MatchSelectionDto>(first, HttpMethod.Post, "/matches/" + matchId + "/confirm");
                await Send<MatchSelectionDto>(second, HttpMethod.Post, "/matches/" + matchId + "/confirm");
                var state = await Send<MatchStateDto>(first, HttpMethod.Get, "/matches/" + matchId + "/state");
                Assert.Equal("black", state.SideToMove);
                Assert.Equal("active", state.Status); Assert.Equal(21, state.State.GetProperty("pieces").GetArrayLength());
                var pieces = state.State.GetProperty("pieces").EnumerateArray().ToArray();
                Assert.Equal(3, pieces.Count(x => x.GetProperty("position").GetProperty("y").GetInt32() == 3));
                Assert.Equal(3, pieces.Count(x => x.GetProperty("position").GetProperty("y").GetInt32() == 6));
                Assert.Equal(21, pieces.Select(x => x.GetProperty("pieceId").GetGuid()).Distinct().Count());
                using var blockedNew = await first.PostAsJsonAsync("/api/v1/matchmaking/tickets", new CreateMatchmakingTicketRequest("ranked"));
                Assert.Equal((HttpStatusCode)426, blockedNew.StatusCode);
                var ended = await Send<MatchCommandResultDto>(second, HttpMethod.Post, "/matches/" + matchId + "/commands",
                    new MatchCommandRequest(Guid.NewGuid(), state.Version, JsonSerializer.SerializeToElement(new { type = "resign" }, json)));
                Assert.Equal("completed", ended.Snapshot.Status);
                var stats = await Send<AdminBalanceAnalyticsDto>(admin, HttpMethod.Get, "/admin/analytics/balance?mode=ranked");
                Assert.Equal(0, stats.FirstMoveAdvantage.SampleSize);
                var history = await Send<MatchDetailDto>(first, HttpMethod.Get, "/matches/" + matchId);
                Assert.All(history.Sides.Where(x => x.ParticipantType == "human"), x => Assert.NotEmpty(x.Lineup.Entries));
                await using var check = factory.Services.CreateAsyncScope();
                var row = await check.ServiceProvider.GetRequiredService<AppDbContext>().Matches.SingleAsync(x => x.Id == matchId);
                Assert.NotNull(row.SettledAt);
                Assert.Equal("draw", GameJson.Read<RulesetSnapshot>(row.RulesetSnapshot).ActionLimitPolicy);
                Assert.Equal(90, GameJson.Read<RulesetSnapshot>(row.RulesetSnapshot).TurnSeconds);
                foreach (var client in new[] { first, second }) { client.DefaultRequestHeaders.Remove("X-HeroChess-Client-Version"); client.DefaultRequestHeaders.Add("X-HeroChess-Client-Version", "3.0.0"); }
                var updatedCatalog = await Send<CatalogDto>(first, HttpMethod.Get, "/catalog");
                Assert.Equal(6, pinned.Classes.Single(c => c.Code == "HORSE").MaxCount);
                Assert.Equal(5, updatedCatalog.Classes.Single(c => c.Code == "HORSE").MaxCount);
                Assert.Equal(8, updatedCatalog.Classes.Single(c => c.Code == "SOLDIER").MaxCount);
                var stale = (await Send<LineupDto[]>(first, HttpMethod.Get, "/lineups")).Single(l => l.Id == firstArmy.Id);
                Assert.Equal("RULESET_UNAVAILABLE", Assert.Single(stale.ValidationErrors).Code);
                Assert.Equal(firstArmy.TotalSp, stale.TotalSp);
                Assert.False(stale.IsValid);
                using var overwrite = await first.PutAsJsonAsync("/api/v1/lineups/" + firstArmy.Id,
                    input with { RulesetId = next.Release.RulesetId, ExpectedRevision = firstArmy.Revision });
                Assert.Equal(HttpStatusCode.Conflict, overwrite.StatusCode);
                Assert.Equal("RULESET_MISMATCH", (await overwrite.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("code").GetString());
                async Task<LineupDto> CopyReady(HttpClient client, LineupDto source)
                {
                    var copy = await Send<LineupDto>(client, HttpMethod.Post, "/lineups/" + source.Id + "/copy-to-current");
                    Assert.True(copy.IsDraft);
                    return await Send<LineupDto>(client, HttpMethod.Put, "/lineups/" + copy.Id,
                        new SaveLineupRequest(copy.Name, copy.RulesetId, copy.Entries, copy.Skills, copy.Revision));
                }
                firstArmy = await CopyReady(first, firstArmy); secondArmy = await CopyReady(second, secondArmy);
                var botTicket = await Send<MatchmakingTicketDto>(first, HttpMethod.Post, "/matchmaking/tickets", new CreateMatchmakingTicketRequest("bot", "hard"));
                var botId = botTicket.MatchId!.Value;
                await Send<MatchSelectionDto>(first, HttpMethod.Put, "/matches/" + botId + "/selection", new SelectLineupRequest(firstArmy.Id, firstArmy.Revision));
                await Send<MatchSelectionDto>(first, HttpMethod.Post, "/matches/" + botId + "/confirm");
                var mirrored = await Send<MatchStateDto>(first, HttpMethod.Get, "/matches/" + botId + "/state");
                Assert.Equal(20, mirrored.State.GetProperty("pieces").GetArrayLength());
                await Send<MatchCommandResultDto>(first, HttpMethod.Post, "/matches/" + botId + "/commands",
                    new MatchCommandRequest(Guid.NewGuid(), mirrored.Version, JsonSerializer.SerializeToElement(new { type = "resign" }, json)));
                Assert.Equal("red", mirrored.SideToMove);
                var hostArmy = await Send<LineupDto>(first, HttpMethod.Post, "/lineups", input with
                {
                    Name = "Heavy host", RulesetId = next.Release.RulesetId,
                    Entries = secondArmy.Entries.Append(new(12, Hero("dev-slot-9").Id, null, 8, 1)).ToArray()
                });
                Assert.True(hostArmy.TotalSp - secondArmy.TotalSp > 3);
                const string rooms = "/matchmaking/rooms";
                var room = await Send<CustomRoomDto>(first, HttpMethod.Post, rooms, new { });
                await Send<CustomRoomDto>(second, HttpMethod.Post, rooms + "/join", new JoinCustomRoomRequest(room.Code));
                var roomPath = rooms + "/" + room.RoomId;
                room = await Send<CustomRoomDto>(first, HttpMethod.Post, roomPath + "/start");
                var customId = room.MatchId!.Value;
                await Send<MatchSelectionDto>(first, HttpMethod.Put, "/matches/" + customId + "/selection", new SelectLineupRequest(hostArmy.Id, hostArmy.Revision));
                await Send<MatchSelectionDto>(second, HttpMethod.Put, "/matches/" + customId + "/selection", new SelectLineupRequest(secondArmy.Id, secondArmy.Revision));
                await Send<MatchSelectionDto>(first, HttpMethod.Post, "/matches/" + customId + "/confirm");
                await Send<MatchSelectionDto>(second, HttpMethod.Post, "/matches/" + customId + "/confirm");
                var customState = await Send<MatchStateDto>(second, HttpMethod.Get, "/matches/" + customId + "/state");
                Assert.Equal("black", customState.SideToMove);
                Assert.Equal("black", customState.State.GetProperty("sideToMove").GetString());
                Assert.Equal("black", (await Send<MatchStateDto>(first, HttpMethod.Get, "/matches/" + customId + "/state")).SideToMove);
                Assert.True(customState.DeadlineAt > customState.ServerNow);
                var move = (await Send<LegalMoveDto[]>(second, HttpMethod.Get, "/matches/" + customId + "/legal-actions")).First();
                var played = await Send<MatchCommandResultDto>(second, HttpMethod.Post, "/matches/" + customId + "/commands",
                    new MatchCommandRequest(Guid.NewGuid(), customState.Version, GameJson.Element(new
                    { type = "move", pieceId = move.PieceId, to = new { x = move.ToX, y = move.ToY } })));
                Assert.Equal("red", played.Snapshot.SideToMove);
                await Send<MatchCommandResultDto>(second, HttpMethod.Post, "/matches/" + customId + "/commands",
                    new MatchCommandRequest(Guid.NewGuid(), played.Snapshot.Version, JsonSerializer.SerializeToElement(new { type = "resign" }, json)));
                var replay = await Send<ReplayPageDto>(first, HttpMethod.Get, "/matches/" + customId + "/replay");
                var inspect = "/admin/matches/" + customId;
                var detail = await Send<AdminMatchDetailDto>(admin, HttpMethod.Get, inspect);
                Assert.Equal(customId, detail.Match.Id);
                Assert.Equal(2, detail.Lineups.Count);
                Assert.True(detail.HasReplay);
                var actions = await Send<AdminMatchActionDto[]>(admin, HttpMethod.Get, inspect + "/actions?afterSequence=0&limit=1");
                Assert.Equal(1, Assert.Single(actions).SequenceNo);
                foreach (var endpoint in new[] { inspect, inspect + "/actions" })
                    Assert.Equal(HttpStatusCode.Forbidden, (await first.GetAsync("/api/v1" + endpoint)).StatusCode);
                Assert.Equal("black", replay.Entries[0].StateAfter.GetProperty("sideToMove").GetString());
                Assert.Equal("black", replay.Entries[1].ActorSide);
                var third = await Send<AdminGameReleaseDto>(admin, HttpMethod.Post, "/admin/game-releases", new CreateGameReleaseRequest("http-v4"));
                Assert.Equal("3.0.0", third.Release.MinClientVersion);
                third = await Send<AdminGameReleaseDto>(admin, HttpMethod.Put, "/admin/game-releases/" + third.Release.Id,
                    new UpdateGameReleaseRequest(third.Revision, next.Release.Configuration with { TurnSeconds = 30, SetupBudget = 40 }, GameplayParameterDefaults.Create(), "Rematch", "Current release required", "3.0.0"));
                await Send<AdminGameReleaseDto>(admin, HttpMethod.Post, "/admin/game-releases/" + third.Release.Id + "/publish", new PublishGameReleaseRequest(third.Revision));
                var rematchInput = new RematchCustomRoomRequest(customId, Guid.NewGuid());
                using var needsCurrent = await first.PostAsJsonAsync("/api/v1" + roomPath + "/rematch", rematchInput);
                Assert.Equal(HttpStatusCode.UnprocessableEntity, needsCurrent.StatusCode);
                await CopyReady(first, firstArmy); await CopyReady(second, secondArmy);
                var rematch = await Send<CustomRoomDto>(first, HttpMethod.Post, roomPath + "/rematch", rematchInput);
                var newRules = await check.ServiceProvider.GetRequiredService<AppDbContext>().Matches.AsNoTracking().SingleAsync(x => x.Id == rematch.MatchId);
                Assert.Equal(third.Release.RulesetId, newRules.RulesetId);
                Assert.Equal(30, GameJson.Read<RulesetSnapshot>(newRules.RulesetSnapshot).TurnSeconds);

                using var lowBudget = await Account("budget-" + Guid.NewGuid().ToString("N") + "@hero.local");
                lowBudget.DefaultRequestHeaders.Add("X-HeroChess-Capabilities", "army-v2");
                lowBudget.DefaultRequestHeaders.Add("X-HeroChess-Client-Version", "3.0.0");
                var alternative = Assert.Single(await Send<LineupDto[]>(lowBudget, HttpMethod.Get, "/lineups"));
                Assert.True(alternative.IsValid);
                Assert.InRange(alternative.TotalSp, 1, 40);
                Assert.InRange(alternative.Entries.Count, 10, 20);
            }
            finally
            {
                Environment.SetEnvironmentVariable("HERO_CHESS_TEST_DB", previous);
                Environment.SetEnvironmentVariable("ConnectionStrings__DefaultConnection", previous);
            }
        });
    }
}
