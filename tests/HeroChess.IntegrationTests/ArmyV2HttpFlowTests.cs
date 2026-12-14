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
                var draft = await Send<AdminGameReleaseDto>(admin, HttpMethod.Post, "/admin/game-releases", new CreateGameReleaseRequest("http-v2"));
                var update = new UpdateGameReleaseRequest(draft.Revision, new(), GameplayParameterDefaults.Create(), "Army v3", "Deployment test", "2.0.0");
                using var invalid = await admin.PutAsJsonAsync("/api/v1/admin/game-releases/" + draft.Release.Id, update with { Configuration = new() { SetupBudget = 1000000 } });
                Assert.Equal(HttpStatusCode.UnprocessableEntity, invalid.StatusCode);
                var validation = await invalid.Content.ReadFromJsonAsync<JsonElement>(json);
                Assert.True(validation.GetProperty("details").TryGetProperty("setupBudget", out _));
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
                var catalog = await Send<CatalogDto>(first, HttpMethod.Get, "/catalog");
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
                Assert.Equal(7, soldiers.MaxCount);
                HeroDto Hero(string code) => catalog.Heroes.Single(x => x.Code == code);
                var entries = new List<LineupEntryInput> {
                    new(1, Hero("dev-slot-5").Id, null, 4, 0), new(2, Hero("dev-slot-4").Id, null, 3, 0), new(3, Hero("dev-slot-6").Id, null, 5, 0),
                    new(4, Hero("dev-slot-12").Id, null, 4, 3), new(5, Hero("dev-slot-12").Id, null, 0, 3), new(6, Hero("dev-slot-12").Id, null, 8, 3),
                    new(7, Hero("dev-slot-3").Id, null, 2, 0), new(8, Hero("dev-slot-7").Id, null, 6, 0),
                    new(9, Hero("dev-slot-2").Id, null, 1, 0), new(10, Hero("dev-slot-8").Id, null, 7, 0) };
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
                var redArmy = await Send<LineupDto>(first, HttpMethod.Post, "/lineups", input);
                Assert.True(redArmy.IsValid); Assert.Equal(2, redArmy.ArmyVersion);
                // Dữ liệu cũ trong DB phải dùng được ngay, không yêu cầu người chơi lưu lại.
                await Execute(connection, $"UPDATE hero_chess.lineup_entry SET start_y=2 WHERE lineup_id='{redArmy.Id}' AND class_code='SOLDIER'");
                var loaded = (await Send<LineupDto[]>(first, HttpMethod.Get, "/lineups")).Single(x => x.Id == redArmy.Id);
                Assert.True(loaded.IsValid);
                Assert.Equal(3, loaded.Entries.Count(e => e.StartY == 3));
                Assert.Equal(redArmy.Revision, loaded.Revision);
                var blackArmy = await Send<LineupDto>(second, HttpMethod.Post, "/lineups", input with { Name = "Eleven pieces", Entries = entries.Append(new(11, Hero("dev-slot-1").Id, null, 0, 1)).ToArray() });
                await Send<MatchmakingTicketDto>(first, HttpMethod.Post, "/matchmaking/tickets", new CreateMatchmakingTicketRequest("ranked"));
                var pair = await Send<MatchmakingTicketDto>(second, HttpMethod.Post, "/matchmaking/tickets", new CreateMatchmakingTicketRequest("ranked"));
                var matchId = pair.MatchId!.Value;
                await Send<MatchSelectionDto>(first, HttpMethod.Put, "/matches/" + matchId + "/selection", new SelectLineupRequest(redArmy.Id, redArmy.Revision));
                await Send<MatchSelectionDto>(second, HttpMethod.Put, "/matches/" + matchId + "/selection", new SelectLineupRequest(blackArmy.Id, blackArmy.Revision));
                using var outside = await observer.GetAsync("/api/v1/catalog?matchId=" + matchId);
                Assert.Equal(HttpStatusCode.NotFound, outside.StatusCode);
                await Send<LineupDto>(observer, HttpMethod.Post, "/lineups", input);
                var waiting = await Send<MatchmakingTicketDto>(observer, HttpMethod.Post, "/matchmaking/tickets", new CreateMatchmakingTicketRequest("ranked"));
                Assert.Equal("waiting", waiting.Status);
                // Publish while selecting: the old match and client version continue to work.
                var next = await Send<AdminGameReleaseDto>(admin, HttpMethod.Post, "/admin/game-releases", new CreateGameReleaseRequest("http-v3"));
                next = await Send<AdminGameReleaseDto>(admin, HttpMethod.Put, "/admin/game-releases/" + next.Release.Id,
                    new UpdateGameReleaseRequest(next.Revision, new() { TurnSeconds = 60, SelectionSeconds = 60 }, GameplayParameterDefaults.Create(), "Next release", "Frozen match test", "3.0.0"));
                await Send<AdminGameReleaseDto>(admin, HttpMethod.Post, "/admin/game-releases/" + next.Release.Id + "/publish", new PublishGameReleaseRequest(next.Revision));
                await factory.Services.GetRequiredService<MatchmakingService>().SweepTicketsAsync(default);
                var cancelledTicket = await Send<MatchmakingTicketDto>(observer, HttpMethod.Get, "/matchmaking/tickets/" + waiting.TicketId);
                Assert.Equal("release_changed", cancelledTicket.Status);
                var pinned = await Send<CatalogDto>(first, HttpMethod.Get, "/catalog?matchId=" + matchId);
                Assert.Equal(published.Release.RulesetId, pinned.Ruleset.Id); Assert.Equal(90, pinned.Ruleset.TurnSeconds);
                var available = await Send<LineupDto[]>(first, HttpMethod.Get, "/lineups?matchId=" + matchId);
                Assert.True(available.Single(x => x.Id == redArmy.Id).IsValid);
                await Send<MatchSelectionDto>(first, HttpMethod.Post, "/matches/" + matchId + "/confirm");
                await Send<MatchSelectionDto>(second, HttpMethod.Post, "/matches/" + matchId + "/confirm");
                var state = await Send<MatchStateDto>(first, HttpMethod.Get, "/matches/" + matchId + "/state");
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
                var history = await Send<MatchDetailDto>(first, HttpMethod.Get, "/matches/" + matchId);
                Assert.All(history.Sides.Where(x => x.ParticipantType == "human"), x => Assert.NotEmpty(x.Lineup.Entries));
                await using var check = factory.Services.CreateAsyncScope();
                var row = await check.ServiceProvider.GetRequiredService<AppDbContext>().Matches.SingleAsync(x => x.Id == matchId);
                Assert.NotNull(row.SettledAt);
                Assert.Equal("draw", GameJson.Read<RulesetSnapshot>(row.RulesetSnapshot).ActionLimitPolicy);
                Assert.Equal(90, GameJson.Read<RulesetSnapshot>(row.RulesetSnapshot).TurnSeconds);
                foreach (var client in new[] { first, second }) { client.DefaultRequestHeaders.Remove("X-HeroChess-Client-Version"); client.DefaultRequestHeaders.Add("X-HeroChess-Client-Version", "3.0.0"); }
                var stale = (await Send<LineupDto[]>(first, HttpMethod.Get, "/lineups")).Single(l => l.Id == redArmy.Id);
                Assert.Equal("RULESET_UNAVAILABLE", Assert.Single(stale.ValidationErrors).Code);
                Assert.Equal(redArmy.TotalSp, stale.TotalSp);
                Assert.False(stale.IsValid);
                using var overwrite = await first.PutAsJsonAsync("/api/v1/lineups/" + redArmy.Id,
                    input with { RulesetId = next.Release.RulesetId, ExpectedRevision = redArmy.Revision });
                Assert.Equal(HttpStatusCode.Conflict, overwrite.StatusCode);
                Assert.Equal("RULESET_MISMATCH", (await overwrite.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("code").GetString());
                async Task<LineupDto> CopyReady(HttpClient client, LineupDto source)
                {
                    var copy = await Send<LineupDto>(client, HttpMethod.Post, "/lineups/" + source.Id + "/copy-to-current");
                    Assert.True(copy.IsDraft);
                    return await Send<LineupDto>(client, HttpMethod.Put, "/lineups/" + copy.Id,
                        new SaveLineupRequest(copy.Name, copy.RulesetId, copy.Entries, copy.Skills, copy.Revision));
                }
                redArmy = await CopyReady(first, redArmy); blackArmy = await CopyReady(second, blackArmy);
                var botTicket = await Send<MatchmakingTicketDto>(first, HttpMethod.Post, "/matchmaking/tickets", new CreateMatchmakingTicketRequest("bot", "hard"));
                var botId = botTicket.MatchId!.Value;
                await Send<MatchSelectionDto>(first, HttpMethod.Put, "/matches/" + botId + "/selection", new SelectLineupRequest(redArmy.Id, redArmy.Revision));
                await Send<MatchSelectionDto>(first, HttpMethod.Post, "/matches/" + botId + "/confirm");
                var mirrored = await Send<MatchStateDto>(first, HttpMethod.Get, "/matches/" + botId + "/state");
                Assert.Equal(20, mirrored.State.GetProperty("pieces").GetArrayLength());
                await Send<MatchCommandResultDto>(first, HttpMethod.Post, "/matches/" + botId + "/commands",
                    new MatchCommandRequest(Guid.NewGuid(), mirrored.Version, JsonSerializer.SerializeToElement(new { type = "resign" }, json)));
                const string rooms = "/matchmaking/rooms";
                var room = await Send<CustomRoomDto>(first, HttpMethod.Post, rooms, new { });
                await Send<CustomRoomDto>(second, HttpMethod.Post, rooms + "/join", new JoinCustomRoomRequest(room.Code));
                var roomPath = rooms + "/" + room.RoomId;
                room = await Send<CustomRoomDto>(first, HttpMethod.Post, roomPath + "/start");
                var customId = room.MatchId!.Value;
                await Send<MatchSelectionDto>(first, HttpMethod.Put, "/matches/" + customId + "/selection", new SelectLineupRequest(redArmy.Id, redArmy.Revision));
                await Send<MatchSelectionDto>(second, HttpMethod.Put, "/matches/" + customId + "/selection", new SelectLineupRequest(blackArmy.Id, blackArmy.Revision));
                await Send<MatchSelectionDto>(first, HttpMethod.Post, "/matches/" + customId + "/confirm");
                await Send<MatchSelectionDto>(second, HttpMethod.Post, "/matches/" + customId + "/confirm");
                var customState = await Send<MatchStateDto>(second, HttpMethod.Get, "/matches/" + customId + "/state");
                await Send<MatchCommandResultDto>(second, HttpMethod.Post, "/matches/" + customId + "/commands",
                    new MatchCommandRequest(Guid.NewGuid(), customState.Version, JsonSerializer.SerializeToElement(new { type = "resign" }, json)));
                var third = await Send<AdminGameReleaseDto>(admin, HttpMethod.Post, "/admin/game-releases", new CreateGameReleaseRequest("http-v4"));
                third = await Send<AdminGameReleaseDto>(admin, HttpMethod.Put, "/admin/game-releases/" + third.Release.Id,
                    new UpdateGameReleaseRequest(third.Revision, next.Release.Configuration with { TurnSeconds = 30 }, GameplayParameterDefaults.Create(), "Rematch", "Current release required", "3.0.0"));
                await Send<AdminGameReleaseDto>(admin, HttpMethod.Post, "/admin/game-releases/" + third.Release.Id + "/publish", new PublishGameReleaseRequest(third.Revision));
                var rematchInput = new RematchCustomRoomRequest(customId, Guid.NewGuid());
                using var needsCurrent = await first.PostAsJsonAsync("/api/v1" + roomPath + "/rematch", rematchInput);
                Assert.Equal(HttpStatusCode.UnprocessableEntity, needsCurrent.StatusCode);
                await CopyReady(first, redArmy); await CopyReady(second, blackArmy);
                var rematch = await Send<CustomRoomDto>(first, HttpMethod.Post, roomPath + "/rematch", rematchInput);
                var newRules = await check.ServiceProvider.GetRequiredService<AppDbContext>().Matches.AsNoTracking().SingleAsync(x => x.Id == rematch.MatchId);
                Assert.Equal(third.Release.RulesetId, newRules.RulesetId);
                Assert.Equal(30, GameJson.Read<RulesetSnapshot>(newRules.RulesetSnapshot).TurnSeconds);
            }
            finally
            {
                Environment.SetEnvironmentVariable("HERO_CHESS_TEST_DB", previous);
                Environment.SetEnvironmentVariable("ConnectionStrings__DefaultConnection", previous);
            }
        });
    }
}
