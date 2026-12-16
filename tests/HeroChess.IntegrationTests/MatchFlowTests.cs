// Vai trò file: Phần chính của partial class MatchFlowTests; các file regression bổ sung test vào cùng class, chia sẻ helper và fixture.
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Net.WebSockets;
using System.Text;
using System.Text.Json;
using HeroChess.Api.Data;
using HeroChess.Contracts;
using HeroChess.Api.Services;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace HeroChess.IntegrationTests;

public sealed partial class MatchFlowTests : IClassFixture<HeroChessFactory>
{
    internal static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    private readonly HeroChessFactory _factory;
    // MatchFlowTests: Nhận factory để tạo request scope và các client test.
    public MatchFlowTests(HeroChessFactory factory) => _factory = factory;

    [Fact]
    public async Task Team_skill_commits_one_action_and_ends_turn()
    {
        var human = await CreatePlayerWithLineup();
        var catalog = (await human.Client.GetFromJsonAsync<CatalogDto>("/api/v1/catalog", Json))!;
        Assert.Contains(catalog.Traits, trait => trait.ImplementationKey == "tran_hung_dao_tuong.coc");
        Assert.Contains(catalog.Heroes, hero => hero.Trait?.ImplementationKey == "quang_trung.special_move");
        var skill = catalog.TeamSkills.Single(x => x.ImplementationKey == "thanh");
        Assert.False(string.IsNullOrWhiteSpace(skill.Description));
        var otherSkills = human.Lineup.Skills.Where(s => s.SkillId != skill.Id).Select((s, i) => new LineupSkillInput(i + 2, s.SkillId)).ToArray();
        var updated = await Post<LineupDto>(human.Client, $"/api/v1/lineups/{human.Lineup.Id}",
            new SaveLineupRequest(human.Lineup.Name, catalog.Ruleset.Id, human.Lineup.Entries,
                [new LineupSkillInput(1, skill.Id), .. otherSkills], human.Lineup.Revision), HttpMethod.Put);
        var ticket = await Post<MatchmakingTicketDto>(human.Client, "/api/v1/matchmaking/tickets", new CreateMatchmakingTicketRequest("bot"));
        var matchId = ticket.MatchId!.Value;
        await Post<MatchSelectionDto>(human.Client, $"/api/v1/matches/{matchId}/selection", new SelectLineupRequest(updated.Id, updated.Revision), HttpMethod.Put);
        await human.Client.PostAsync($"/api/v1/matches/{matchId}/confirm", null);
        var initial = (await human.Client.GetFromJsonAsync<MatchStateDto>($"/api/v1/matches/{matchId}/state", Json))!;
        Assert.True(initial.State.GetProperty("publicRiverStakes").GetBoolean());
        var pieceId = initial.State.GetProperty("pieces")[0].GetProperty("pieceId").GetGuid();
        Assert.Empty((await human.Client.GetFromJsonAsync<LegalMoveDto[]>($"/api/v1/matches/{matchId}/hero-actions?pieceId={pieceId}", Json))!);
        using (var blocked = await human.Client.PostAsJsonAsync($"/api/v1/matches/{matchId}/commands",
            new MatchCommandRequest(Guid.NewGuid(), 0, JsonSerializer.SerializeToElement(new { type = "hero_active", pieceId, skillCode = "quang_trung.special_move", target = new { } }, Json)), Json))
        {
            Assert.Equal(HttpStatusCode.UnprocessableEntity, blocked.StatusCode);
            Assert.Equal("HERO_SKILL_NOT_AVAILABLE", (await blocked.Content.ReadFromJsonAsync<ApiError>(Json))!.Code);
        }
        var action = JsonSerializer.SerializeToElement(new { type = "team_skill", slot = 1, target = new { position = new { x = 4, y = 2 } } }, Json);
        var request = new MatchCommandRequest(Guid.NewGuid(), 0, action);

        var accepted = await Post<MatchCommandResultDto>(human.Client, $"/api/v1/matches/{matchId}/commands", request);

        Assert.Equal(1, accepted.SequenceNo);
        Assert.Equal(1, accepted.Snapshot.CountedActions);
        Assert.Equal("black", accepted.Snapshot.SideToMove);
        Assert.Equal(skill.CooldownTurns!.Value, accepted.Snapshot.State.GetProperty("skillStates").GetProperty("red")[0].GetProperty("cooldownRemaining").GetInt32());
        Assert.True((await Post<MatchCommandResultDto>(human.Client, $"/api/v1/matches/{matchId}/commands", request)).Duplicate);

        var state = accepted.Snapshot;
        for (var i = 0; i < 100 && state.SideToMove != "red"; i++)
        {
            await Task.Delay(50);
            state = (await human.Client.GetFromJsonAsync<MatchStateDto>($"/api/v1/matches/{matchId}/state", Json))!;
        }
        Assert.Equal("red", state.SideToMove);
        await Post<MatchCommandResultDto>(human.Client, $"/api/v1/matches/{matchId}/commands",
            new MatchCommandRequest(Guid.NewGuid(), state.Version, JsonSerializer.SerializeToElement(new { type = "resign" }, Json)));
        var page = (await human.Client.GetFromJsonAsync<ReplayAnalysisPage>($"/api/v1/matches/{matchId}/replay/analysis?limit=1", Json))!;
        var reviewed = Assert.Single(page.Entries);
        Assert.Equal(1, reviewed.SequenceNo);
        Assert.NotNull(reviewed.Analysis);
        Assert.True(JsonElement.DeepEquals(action, reviewed.Analysis.Played.Variation[0].Action));
    }

    [Theory]
    [InlineData("thanh")]
    [InlineData("rao")]
    public async Task Occupied_structure_target_rejects_without_blocking_next_command(string implementationKey)
    {
        var human = await CreatePlayerWithLineup();
        var catalog = (await human.Client.GetFromJsonAsync<CatalogDto>("/api/v1/catalog", Json))!;
        var skill = catalog.TeamSkills.Single(x => x.ImplementationKey == implementationKey);
        var updated = await Post<LineupDto>(human.Client, $"/api/v1/lineups/{human.Lineup.Id}",
            new SaveLineupRequest(human.Lineup.Name, catalog.Ruleset.Id, human.Lineup.Entries,
                [new LineupSkillInput(1, skill.Id), .. human.Lineup.Skills.Where(s => s.SkillId != skill.Id).Select((s, i) => new LineupSkillInput(i + 2, s.SkillId))], human.Lineup.Revision), HttpMethod.Put);
        var ticket = await Post<MatchmakingTicketDto>(human.Client, "/api/v1/matchmaking/tickets", new CreateMatchmakingTicketRequest("bot"));
        var matchId = ticket.MatchId!.Value;
        await Post<MatchSelectionDto>(human.Client, $"/api/v1/matches/{matchId}/selection", new SelectLineupRequest(updated.Id, updated.Revision), HttpMethod.Put);
        await human.Client.PostAsync($"/api/v1/matches/{matchId}/confirm", null);

        var blocked = new MatchCommandRequest(Guid.NewGuid(), 0, JsonSerializer.SerializeToElement(
            new { type = "team_skill", slot = 1, target = new { position = new { x = 0, y = 0 } } }, Json));
        using var rejected = await human.Client.PostAsJsonAsync($"/api/v1/matches/{matchId}/commands", blocked, Json);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, rejected.StatusCode);
        Assert.Equal("CELL_OCCUPIED", (await rejected.Content.ReadFromJsonAsync<ApiError>(Json))!.Code);
        var unchanged = (await human.Client.GetFromJsonAsync<MatchStateDto>($"/api/v1/matches/{matchId}/state", Json))!;
        Assert.Equal(0, unchanged.Version);

        var valid = new MatchCommandRequest(Guid.NewGuid(), 0, JsonSerializer.SerializeToElement(
            new { type = "team_skill", slot = 1, target = new { position = new { x = 4, y = 2 } } }, Json));
        var accepted = await Post<MatchCommandResultDto>(human.Client, $"/api/v1/matches/{matchId}/commands", valid);
        Assert.Equal(1, accepted.SequenceNo);
    }

    [Theory]
    [InlineData("thanh")]
    [InlineData("rao")]
    public async Task Structure_stacked_on_another_structure_is_rejected_by_the_server(string implementationKey)
    {
        var human = await CreatePlayerWithLineup();
        var catalog = (await human.Client.GetFromJsonAsync<CatalogDto>("/api/v1/catalog", Json))!;
        var skill = catalog.TeamSkills.Single(x => x.ImplementationKey == implementationKey);
        var other = catalog.TeamSkills.Single(x => (x.ImplementationKey is "thanh" or "rao") && x.ImplementationKey != implementationKey);
        var third = new LineupSkillInput(3, catalog.TeamSkills.Single(x => x.ImplementationKey == "khien").Id);
        var updated = await Post<LineupDto>(human.Client, $"/api/v1/lineups/{human.Lineup.Id}",
            new SaveLineupRequest(human.Lineup.Name, catalog.Ruleset.Id, human.Lineup.Entries,
                [new LineupSkillInput(1, skill.Id), new LineupSkillInput(2, other.Id), third], human.Lineup.Revision), HttpMethod.Put);
        var ticket = await Post<MatchmakingTicketDto>(human.Client, "/api/v1/matchmaking/tickets", new CreateMatchmakingTicketRequest("bot"));
        var matchId = ticket.MatchId!.Value;
        await Post<MatchSelectionDto>(human.Client, $"/api/v1/matches/{matchId}/selection", new SelectLineupRequest(updated.Id, updated.Revision), HttpMethod.Put);
        await human.Client.PostAsync($"/api/v1/matches/{matchId}/confirm", null);

        // Slot 1 places a structure on an empty cell; slot 2 then targets the very same cell.
        var placed = await Post<MatchCommandResultDto>(human.Client, $"/api/v1/matches/{matchId}/commands",
            new MatchCommandRequest(Guid.NewGuid(), 0, JsonSerializer.SerializeToElement(
                new { type = "team_skill", slot = 1, target = new { position = new { x = 4, y = 2 } } }, Json)));
        Assert.Equal(1, placed.SequenceNo);

        // The bot answers next, so wait until it is the human's turn again before sending the second command.
        var state = (await human.Client.GetFromJsonAsync<MatchStateDto>($"/api/v1/matches/{matchId}/state", Json))!;
        for (var i = 0; i < 200 && state.SideToMove != "red"; i++)
        {
            await Task.Delay(100);
            state = (await human.Client.GetFromJsonAsync<MatchStateDto>($"/api/v1/matches/{matchId}/state", Json))!;
        }
        Assert.Equal("red", state.SideToMove);
        Assert.Contains(state.State.GetProperty("obstacles").EnumerateArray(),
            obstacle => obstacle.GetProperty("position").GetProperty("x").GetInt32() == 4 &&
                        obstacle.GetProperty("position").GetProperty("y").GetInt32() == 2);

        var stacked = new MatchCommandRequest(Guid.NewGuid(), state.Version, JsonSerializer.SerializeToElement(
            new { type = "team_skill", slot = 2, target = new { position = new { x = 4, y = 2 } } }, Json));
        using var rejected = await human.Client.PostAsJsonAsync($"/api/v1/matches/{matchId}/commands", stacked, Json);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, rejected.StatusCode);
        Assert.Equal("CELL_OCCUPIED", (await rejected.Content.ReadFromJsonAsync<ApiError>(Json))!.Code);
    }

    [Fact]
    // Ranked_match_serializes_competing_commands_broadcasts_and_replays: Kiểm tra hai command cạnh tranh, phát socket, log và replay của ranked.
    public async Task Ranked_match_serializes_competing_commands_broadcasts_and_replays()
    {
        var red = await CreatePlayerWithLineup();
        var black = await CreatePlayerWithLineup();
        var redTicket = await Post<MatchmakingTicketDto>(red.Client, "/api/v1/matchmaking/tickets", new CreateMatchmakingTicketRequest("ranked"));
        Assert.Equal("waiting", redTicket.Status);
        var blackTicket = await Post<MatchmakingTicketDto>(black.Client, "/api/v1/matchmaking/tickets", new CreateMatchmakingTicketRequest("ranked"));
        Assert.Equal("matched", blackTicket.Status);
        var matchId = blackTicket.MatchId!.Value;
        redTicket = await red.Client.GetFromJsonAsync<MatchmakingTicketDto>($"/api/v1/matchmaking/tickets/{redTicket.TicketId}", Json);
        Assert.Equal(matchId, redTicket!.MatchId);

        await Select(red, matchId); await Select(black, matchId);
        var beforeReveal = await red.Client.GetFromJsonAsync<MatchSelectionDto>($"/api/v1/matches/{matchId}/selection", Json);
        // Mỗi phe đã chọn đội hình nên hiện đủ 3 skill của đội hình đã chọn.
        Assert.Equal(3, beforeReveal!.Sides.Single(x => x.IsSelf).SelectedLineup!.Skills.Count);
        Assert.Null(beforeReveal.Sides.Single(x => !x.IsSelf).SelectedLineup);
        // ownLineupId chỉ có ở phe người đang gọi API.
        Assert.Null(beforeReveal.Sides.Single(x => x.Side == "black").OwnLineupId);
        Assert.NotNull(beforeReveal.Sides.Single(x => x.Side == "red").OwnLineupId);
        // Cả hai phe đều có hồ sơ người chơi để client hiện tên, điểm, ảnh và khung.
        Assert.All(beforeReveal.Sides, side => Assert.NotNull(side.Player));
        Assert.All(beforeReveal.Sides, side => Assert.False(side.IsBot));
        Assert.Equal(0, beforeReveal.Sides.Single(x => x.Side == "red").Player!.Elo >= 0 ? 0 : 1);
        Assert.Equal(HttpStatusCode.Conflict, (await red.Client.GetAsync($"/api/v1/matches/{matchId}/replay")).StatusCode);
        var confirmations = await Task.WhenAll(red.Client.PostAsync($"/api/v1/matches/{matchId}/confirm", null), black.Client.PostAsync($"/api/v1/matches/{matchId}/confirm", null));
        Assert.All(confirmations, x => Assert.Equal(HttpStatusCode.OK, x.StatusCode));
        Assert.Equal(HttpStatusCode.NoContent, (await red.Client.DeleteAsync($"/api/v1/lineups/{red.Lineup.Id}?expectedRevision={red.Lineup.Revision}")).StatusCode);
        var observer = await CreatePlayerWithLineup();
        Assert.Equal(HttpStatusCode.NotFound, (await observer.Client.GetAsync($"/api/v1/matches/{matchId}/state")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await observer.Client.GetAsync($"/api/v1/matches/{matchId}/replay")).StatusCode);
        var analysisPath = $"/api/v1/matches/{matchId}/replay/1/analysis";
        var analysisPagePath = $"/api/v1/matches/{matchId}/replay/analysis?limit=1";
        Assert.Equal(HttpStatusCode.NotFound, (await observer.Client.GetAsync(analysisPath)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await observer.Client.GetAsync(analysisPagePath)).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await red.Client.GetAsync(analysisPath)).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await red.Client.GetAsync(analysisPagePath)).StatusCode);
        var activeHistory = await red.Client.GetFromJsonAsync<ReplayPageDto>($"/api/v1/matches/{matchId}/replay", Json);
        Assert.Equal(0, Assert.Single(activeHistory!.Entries).SequenceNo);

        using var redSocket = await Connect(red.Client);
        using var blackSocket = await Connect(black.Client);
        await Subscribe(redSocket, matchId); await Subscribe(blackSocket, matchId);
        Assert.Equal("match.state", (await Receive(redSocket)).GetProperty("type").GetString());
        Assert.Equal("match.state", (await Receive(blackSocket)).GetProperty("type").GetString());

        var state = await red.Client.GetFromJsonAsync<MatchStateDto>($"/api/v1/matches/{matchId}/state", Json);
        var legal = await red.Client.GetFromJsonAsync<LegalMoveDto[]>($"/api/v1/matches/{matchId}/legal-actions", Json);
        Assert.True(legal!.Length > 1);
        var wrongTurn = await black.Client.PostAsJsonAsync($"/api/v1/matches/{matchId}/commands", Command(state!.Version, legal[0]), Json);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, wrongTurn.StatusCode);
        var rankedUndo = new MatchCommandRequest(Guid.NewGuid(), state.Version, JsonSerializer.SerializeToElement(new { type = "undo", targetSequence = 0 }, Json));
        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await red.Client.PostAsJsonAsync($"/api/v1/matches/{matchId}/commands", rankedUndo, Json)).StatusCode);
        var first = Command(state.Version, legal[0]); var second = Command(state.Version, legal[1]);
        var attempts = await Task.WhenAll(red.Client.PostAsJsonAsync($"/api/v1/matches/{matchId}/commands", first, Json), red.Client.PostAsJsonAsync($"/api/v1/matches/{matchId}/commands", second, Json));
        Assert.Single(attempts, x => x.StatusCode == HttpStatusCode.OK);
        Assert.Single(attempts, x => x.StatusCode == HttpStatusCode.Conflict || x.StatusCode == HttpStatusCode.UnprocessableEntity);
        var acceptedIndex = Array.FindIndex(attempts, x => x.StatusCode == HttpStatusCode.OK);
        var acceptedRequest = acceptedIndex == 0 ? first : second;
        Assert.Equal("match.changed", (await Receive(redSocket)).GetProperty("type").GetString());
        Assert.Equal("match.changed", (await Receive(blackSocket)).GetProperty("type").GetString());

        var retry = await Post<MatchCommandResultDto>(red.Client, $"/api/v1/matches/{matchId}/commands", acceptedRequest);
        Assert.True(retry.Duplicate);
        Assert.Equal(1, retry.SequenceNo);
        var conflictingRetry = acceptedRequest with { Action = JsonSerializer.SerializeToElement(new { type = "resign" }, Json) };
        Assert.Equal(HttpStatusCode.Conflict, (await red.Client.PostAsJsonAsync($"/api/v1/matches/{matchId}/commands", conflictingRetry, Json)).StatusCode);
        var blackTurn = await black.Client.GetFromJsonAsync<MatchStateDto>($"/api/v1/matches/{matchId}/state", Json);
        var blackMoves = await black.Client.GetFromJsonAsync<LegalMoveDto[]>($"/api/v1/matches/{matchId}/legal-actions", Json);
        await Post<MatchCommandResultDto>(black.Client, $"/api/v1/matches/{matchId}/commands", Command(blackTurn!.Version, blackMoves![0]));
        var current = await red.Client.GetFromJsonAsync<MatchStateDto>($"/api/v1/matches/{matchId}/state", Json);
        var resign = new MatchCommandRequest(Guid.NewGuid(), current!.Version, JsonSerializer.SerializeToElement(new { type = "resign" }, Json));
        await Post<MatchCommandResultDto>(black.Client, $"/api/v1/matches/{matchId}/commands", resign);

        var replay = await red.Client.GetFromJsonAsync<ReplayPageDto>($"/api/v1/matches/{matchId}/replay?afterSequence=-1&limit=2", Json);
        Assert.Equal(new[] { 0, 1 }, replay!.Entries.Select(x => x.SequenceNo));
        Assert.NotNull(replay.NextAfterSequence);
        var replayTail = await red.Client.GetFromJsonAsync<ReplayPageDto>($"/api/v1/matches/{matchId}/replay?afterSequence={replay.NextAfterSequence}&limit=20", Json);
        Assert.Contains(replayTail!.Entries, x => x.Kind == "resign");
        // Cold RAM, mixed page. Sequence 1 has only an obsolete row, sequence 2 is already analysed.
        await using var replayScope = _factory.Services.CreateAsyncScope();
        var replayDb = replayScope.ServiceProvider.GetRequiredService<AppDbContext>();
        var profile = BotEngine.ReplayAnalysisProfile;
        var saved = new ReplayMoveOption(123, [], false, [], true);
        var cached = new ReplayMoveAnalysis(saved, saved, 3, 42, false) { CompletedDepth = 3 };
        var data = JsonSerializer.Serialize(cached, Json);
        await replayDb.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO hero_chess.match_action_analysis(match_id,sequence_no,engine_version,analysis_data)
            VALUES ({matchId},1,'obsolete',CAST({data} AS jsonb)), ({matchId},2,{profile},CAST({data} AS jsonb))
            """);
        Assert.Equal(HttpStatusCode.NotFound, (await observer.Client.GetAsync(analysisPath)).StatusCode);
        var page1 = (await red.Client.GetFromJsonAsync<ReplayAnalysisPage>(analysisPagePath, Json))!;
        var firstAnalysis = Assert.Single(page1.Entries);
        Assert.Equal(1, firstAnalysis.SequenceNo);
        Assert.Equal(1, page1.NextAfterSequence);
        Assert.NotNull(firstAnalysis.Analysis);
        var page2 = (await red.Client.GetFromJsonAsync<ReplayAnalysisPage>(analysisPagePath + "&afterSequence=1", Json))!;
        Assert.Equal(2, Assert.Single(page2.Entries).SequenceNo);
        Assert.Equal(123, page2.Entries[0].Analysis!.Played.Score);
        var shared = await black.Client.GetFromJsonAsync<ReplayAnalysisPage>($"/api/v1/matches/{matchId}/replay/analysis?limit=2", Json);
        Assert.Equal(123, shared!.Entries[1].Analysis!.Played.Score);
        var firstResult = firstAnalysis.Analysis!;
        var bytes = await replayDb.Database.SqlQuery<int>($"""
            SELECT pg_column_size(analysis_data) AS "Value" FROM hero_chess.match_action_analysis
            WHERE match_id={matchId} AND engine_version={profile} AND sequence_no=1
            """).SingleOrDefaultAsync();
        Console.WriteLine($"Replay JSONB bytes={bytes}, depth={firstResult.CompletedDepth}, exhausted={firstResult.BudgetExhausted}");
        Assert.Equal(!firstResult.BudgetExhausted && firstResult.CompletedDepth >= 2 && firstResult.ComparedOptions > 1, bytes > 0);
        Assert.Null(page2.NextAfterSequence);
        var analysis = await red.Client.GetFromJsonAsync<JsonElement>(analysisPath, Json);
        var rating = analysis.GetProperty("rating");
        Assert.True(analysis.TryGetProperty("annotation", out _));
        var scoreLoss = analysis.GetProperty("scoreLoss");
        if (rating.ValueKind == JsonValueKind.Null)
        {
            Assert.True(analysis.GetProperty("budgetExhausted").GetBoolean() || firstResult.ComparedOptions < 2);
            Assert.Equal(JsonValueKind.Null, scoreLoss.ValueKind);
        }
        else
        {
            Assert.InRange(rating.GetInt32(), 1, 5);
            Assert.Equal(Math.Max(0, analysis.GetProperty("recommended").GetProperty("score").GetInt32() -
                analysis.GetProperty("played").GetProperty("score").GetInt32()), scoreLoss.GetInt32());
        }
        Assert.True(JsonElement.DeepEquals(acceptedRequest.Action,
            analysis.GetProperty("played").GetProperty("variation")[0].GetProperty("action")));
        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await red.Client.GetAsync(
            $"/api/v1/matches/{matchId}/replay/{current.Version + 1}/analysis")).StatusCode);
        var history = await red.Client.GetFromJsonAsync<MatchPageDto>("/api/v1/matches?limit=5", Json);
        Assert.Contains(history!.Items, x => x.MatchId == matchId && x.Status == "completed");
    }

    [Fact]
    // Bot_uses_same_pipeline_and_undo_appends_without_deleting_history: Kiểm tra nước bot đi qua pipeline và undo giữ lịch sử append-only.
    public async Task Bot_uses_same_pipeline_and_undo_appends_without_deleting_history()
    {
        var human = await CreatePlayerWithLineup(preferSpecialHeroes: true);
        var ticket = await Post<MatchmakingTicketDto>(human.Client, "/api/v1/matchmaking/tickets", new CreateMatchmakingTicketRequest("bot"));
        var matchId = ticket.MatchId!.Value;
        await Select(human, matchId);
        await human.Client.PostAsync($"/api/v1/matches/{matchId}/confirm", null);
        var initial = await human.Client.GetFromJsonAsync<MatchStateDto>($"/api/v1/matches/{matchId}/state", Json);
        var legal = await human.Client.GetFromJsonAsync<LegalMoveDto[]>($"/api/v1/matches/{matchId}/legal-actions", Json);
        var legalMoves = legal ?? throw new InvalidOperationException("Legal moves response was empty.");
        Assert.NotEmpty(legalMoves);
        Assert.Contains(initial!.State.GetProperty("pieces").EnumerateArray(), x => x.GetProperty("traitKind").GetString() == "special_move");
        var selectedMove = legalMoves[0];
        var move = Command(initial.Version, selectedMove);
        var moved = await Post<MatchCommandResultDto>(human.Client, $"/api/v1/matches/{matchId}/commands", move);
        MatchStateDto afterBot = initial;
        for (var i = 0; i < 50 && afterBot.Version < 2; i++)
        {
            await Task.Delay(50);
            afterBot = (await human.Client.GetFromJsonAsync<MatchStateDto>($"/api/v1/matches/{matchId}/state", Json))!;
        }
        Assert.True(afterBot.Version >= 2);
        var undo = new MatchCommandRequest(Guid.NewGuid(), afterBot.Version, JsonSerializer.SerializeToElement(new { type = "undo", targetSequence = 0 }, Json));
        var undone = await Post<MatchCommandResultDto>(human.Client, $"/api/v1/matches/{matchId}/commands", undo);
        Assert.True(undone.SequenceNo > afterBot.Version);
        Assert.Equal("red", undone.Snapshot.SideToMove);
        Assert.Equal(initial.State.GetProperty("pieces").GetRawText(), undone.Snapshot.State.GetProperty("pieces").GetRawText());
        var resign = new MatchCommandRequest(Guid.NewGuid(), undone.Snapshot.Version, JsonSerializer.SerializeToElement(new { type = "resign" }, Json));
        await Post<MatchCommandResultDto>(human.Client, $"/api/v1/matches/{matchId}/commands", resign);
        var replay = await human.Client.GetFromJsonAsync<ReplayPageDto>($"/api/v1/matches/{matchId}/replay?afterSequence=-1&limit=100", Json);
        Assert.Contains(replay!.Entries, x => x.Kind == "undo");
        Assert.Contains(replay.Entries, x => x.SequenceNo == 1);
        Assert.Equal(replay.Entries.Count, replay.Entries.Select(x => x.SequenceNo).Distinct().Count());
    }

    [Fact]
    // Deadline_boundary_and_settlement_retries_are_idempotent: Kiểm tra ranh giới deadline và settlement không trả thưởng hai lần.
    public async Task Deadline_boundary_and_settlement_retries_are_idempotent()
    {
        var red = await CreatePlayerWithLineup(); var black = await CreatePlayerWithLineup();
        var before = await red.Client.GetFromJsonAsync<MeDto>("/api/v1/me", Json);
        var redTicket = await Post<MatchmakingTicketDto>(red.Client, "/api/v1/matchmaking/tickets", new CreateMatchmakingTicketRequest("ranked"));
        var blackTicket = await Post<MatchmakingTicketDto>(black.Client, "/api/v1/matchmaking/tickets", new CreateMatchmakingTicketRequest("ranked"));
        var matchId = blackTicket.MatchId!.Value; await Select(red, matchId); await Select(black, matchId);
        await Task.WhenAll(red.Client.PostAsync($"/api/v1/matches/{matchId}/confirm", null), black.Client.PostAsync($"/api/v1/matches/{matchId}/confirm", null));
        var state = await red.Client.GetFromJsonAsync<MatchStateDto>($"/api/v1/matches/{matchId}/state", Json);
        await using (var scope = _factory.Services.CreateAsyncScope())
        {
            var timeouts = scope.ServiceProvider.GetRequiredService<MatchCommandService>();
            Assert.False(await timeouts.TimeoutAsync(matchId, 0, state!.DeadlineAt!.Value.AddTicks(-1), CancellationToken.None));
            Assert.True(await timeouts.TimeoutAsync(matchId, 0, state.DeadlineAt.Value, CancellationToken.None));
            Assert.False(await timeouts.TimeoutAsync(matchId, 0, state.DeadlineAt.Value.AddSeconds(1), CancellationToken.None));
        }
        var timedOut = await black.Client.GetFromJsonAsync<MatchStateDto>($"/api/v1/matches/{matchId}/state", Json);
        Assert.Equal(1, timedOut!.Version); Assert.Equal(1, timedOut.CountedActions); Assert.Equal("black", timedOut.SideToMove);
        await Post<MatchCommandResultDto>(black.Client, $"/api/v1/matches/{matchId}/commands",
            new MatchCommandRequest(Guid.NewGuid(), timedOut.Version, JsonSerializer.SerializeToElement(new { type = "resign" }, Json)));
        var settledOnce = await red.Client.GetFromJsonAsync<MeDto>("/api/v1/me", Json);
        Assert.Equal((long.Parse(before!.CoinBalance!) + 10).ToString(), settledOnce!.CoinBalance);
        // RetrySettlement: Hàm local: tạo scope mới để thử settlement độc lập.
        async Task RetrySettlement()
        {
            await using var retryScope = _factory.Services.CreateAsyncScope();
            await retryScope.ServiceProvider.GetRequiredService<SettlementService>().SettleAsync(matchId, CancellationToken.None);
        }
        await Task.WhenAll(RetrySettlement(), RetrySettlement());
        var settledAgain = await red.Client.GetFromJsonAsync<MeDto>("/api/v1/me", Json);
        Assert.Equal(settledOnce.CoinBalance, settledAgain!.CoinBalance); Assert.Equal(settledOnce.Elo, settledAgain.Elo);
    }

    [Fact]
    // Ranked_color_alternates_after_a_started_match: Hai tài khoản mới, người chờ là đỏ. Sau ván đã bắt đầu, ván sau đổi phe.
    public async Task Ranked_color_alternates_after_a_started_match()
    {
        var first = await CreatePlayerWithLineup();
        var second = await CreatePlayerWithLineup();
        var firstId = (await first.Client.GetFromJsonAsync<MeDto>("/api/v1/me", Json))!.PlayerId!.Value;
        var secondId = (await second.Client.GetFromJsonAsync<MeDto>("/api/v1/me", Json))!.PlayerId!.Value;

        async Task<Guid> Queue()
        {
            var waiting = await Post<MatchmakingTicketDto>(first.Client, "/api/v1/matchmaking/tickets", new CreateMatchmakingTicketRequest("ranked"));
            Assert.Equal("waiting", waiting.Status);
            var joined = await Post<MatchmakingTicketDto>(second.Client, "/api/v1/matchmaking/tickets", new CreateMatchmakingTicketRequest("ranked"));
            return joined.MatchId!.Value;
        }

        async Task<string> SideOf(Guid matchId, Guid playerId)
        {
            var selection = await first.Client.GetFromJsonAsync<MatchSelectionDto>($"/api/v1/matches/{matchId}/selection", Json);
            return selection!.Sides.Single(x => x.Player!.PlayerId == playerId).Side;
        }

        var opened = await Queue();
        Assert.Equal("red", await SideOf(opened, firstId));
        Assert.Equal("black", await SideOf(opened, secondId));
        await Select(first, opened);
        await Select(second, opened);
        Assert.Equal(HttpStatusCode.OK, (await first.Client.PostAsync($"/api/v1/matches/{opened}/confirm", null)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await second.Client.PostAsync($"/api/v1/matches/{opened}/confirm", null)).StatusCode);
        var state = await first.Client.GetFromJsonAsync<MatchStateDto>($"/api/v1/matches/{opened}/state", Json);
        await Post<MatchCommandResultDto>(first.Client, $"/api/v1/matches/{opened}/commands",
            new MatchCommandRequest(Guid.NewGuid(), state!.Version, JsonSerializer.SerializeToElement(new { type = "resign" }, Json)));

        var rematch = await Queue();
        Assert.Equal("black", await SideOf(rematch, firstId));
        Assert.Equal("red", await SideOf(rematch, secondId));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Ranked_can_queue_again_when_a_completed_match_still_has_a_reservation(bool alreadySettled)
    {
        var first = await CreatePlayerWithLineup();
        var second = await CreatePlayerWithLineup();
        const string tickets = "/api/v1/matchmaking/tickets";
        await Post<MatchmakingTicketDto>(first.Client, tickets, new CreateMatchmakingTicketRequest("ranked"));
        var joined = await Post<MatchmakingTicketDto>(second.Client, tickets, new CreateMatchmakingTicketRequest("ranked"));
        var matchId = joined.MatchId!.Value;
        await using var scope = _factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var now = DateTimeOffset.UtcNow;
        DateTimeOffset? settledAt = alreadySettled ? now : null;
        await db.Database.ExecuteSqlInterpolatedAsync(
            $"UPDATE hero_chess.game_match SET status='completed', result='black_win', end_reason='resign', started_at={now}, ended_at={now}, settled_at={settledAt} WHERE id={matchId}");

        var queued = await Post<MatchmakingTicketDto>(first.Client, tickets, new CreateMatchmakingTicketRequest("ranked"));
        try
        {
            Assert.Equal("waiting", queued.Status);
            Assert.NotNull(await db.Matches.Where(x => x.Id == matchId).Select(x => x.SettledAt).SingleAsync());
            Assert.Equal(HttpStatusCode.Conflict, (await first.Client.PostAsJsonAsync(tickets, new CreateMatchmakingTicketRequest("ranked"), Json)).StatusCode);
        }
        finally
        {
            await first.Client.DeleteAsync($"{tickets}/{queued.TicketId}");
        }
    }

    // CreatePlayerWithLineup: Đăng ký/đăng nhập player và tạo đội hình fixture theo class; có tùy chọn special hero.
    internal async Task<(HttpClient Client, LineupDto Lineup)> CreatePlayerWithLineup(string? requestedEmail = null, bool preferSpecialHeroes = false)
    {
        var client = _factory.CreateClient(); var email = requestedEmail ?? $"match-{Guid.NewGuid():N}@hero.local"; var password = $"A1!{Guid.NewGuid():N}";
        Assert.Equal(HttpStatusCode.OK, (await client.PostAsJsonAsync("/api/v1/auth/register", new { email, password })).StatusCode);
        var login = await (await client.PostAsJsonAsync("/api/v1/auth/login?useCookies=false", new { email, password })).Content.ReadFromJsonAsync<TokenResponse>(Json);
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", login!.AccessToken);
        var catalog = await client.GetFromJsonAsync<CatalogDto>("/api/v1/catalog", Json);
        var byClass = catalog!.Heroes.Where(x => x.IsOwned).GroupBy(x => x.ClassCode).ToDictionary(x => x.Key,
            x => new Queue<HeroDto>(x.OrderBy(h => preferSpecialHeroes
                ? !new[] { "tran-binh-trong-elephant", "bui-thi-xuan-elephant", "da-tuong-elephant" }.Contains(h.Code)
                : !h.Code.StartsWith("dev-slot-", StringComparison.Ordinal)).ThenBy(h => h.Code)));
        var entries = catalog.Slots.OrderBy(x => x.SlotNo).Select(x => new LineupEntryInput(x.SlotNo, byClass[x.ClassCode].Dequeue().Id, null)).ToArray();
        var skills = catalog.TeamSkills.Where(s => s.FactionId is null && s.CooldownTurns > 0).Take(3).Select((x, i) => new LineupSkillInput(i + 1, x.Id)).ToArray();
        var lineup = await Post<LineupDto>(client, "/api/v1/lineups", new SaveLineupRequest("Match fixture", catalog.Ruleset.Id, entries, skills));
        return (client, lineup);
    }

    // Select: Gửi lựa chọn lineup/revision vào trận.
    internal static Task Select((HttpClient Client, LineupDto Lineup) player, Guid matchId) =>
        Post<MatchSelectionDto>(player.Client, $"/api/v1/matches/{matchId}/selection", new SelectLineupRequest(player.Lineup.Id, player.Lineup.Revision), HttpMethod.Put);
    // Command: Tạo commandId mới và action move từ một legal move.
    internal static MatchCommandRequest Command(int version, LegalMoveDto move) => new(Guid.NewGuid(), version,
        JsonSerializer.SerializeToElement(new { type = "move", pieceId = move.PieceId, to = new { x = move.ToX, y = move.ToY } }, Json));
    // Post: Gửi request JSON, assert thành công rồi deserialize response kiểu T.
    internal static async Task<T> Post<T>(HttpClient client, string path, object body, HttpMethod? method = null)
    {
        using var request = new HttpRequestMessage(method ?? HttpMethod.Post, path) { Content = JsonContent.Create(body, options: Json) };
        var response = await client.SendAsync(request); var text = await response.Content.ReadAsStringAsync();
        Assert.True(response.IsSuccessStatusCode, $"{response.StatusCode}: {text}");
        return JsonSerializer.Deserialize<T>(text, Json)!;
    }
    // Connect: Xin vé rồi mở socket qua TestServer.
    private async Task<WebSocket> Connect(HttpClient client)
    {
        var ticket = await Post<WsTicketDto>(client, "/api/v1/ws-ticket", new { });
        var ws = _factory.Server.CreateWebSocketClient();
        return await ws.ConnectAsync(new Uri($"ws://localhost/ws/v1?ticket={Uri.EscapeDataString(ticket.Ticket)}"), CancellationToken.None);
    }
    // Subscribe: Gửi envelope match.subscribe.
    private static Task Subscribe(WebSocket socket, Guid matchId) => socket.SendAsync(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(new { type = "match.subscribe", requestId = Guid.NewGuid().ToString(), payload = new { matchId } }, Json)), WebSocketMessageType.Text, true, CancellationToken.None);
    // Receive: Ghép các fragment socket thành một JSON message với timeout.
    private static async Task<JsonElement> Receive(WebSocket socket)
    {
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(5)); using var stream = new MemoryStream(); var buffer = new byte[8192]; WebSocketReceiveResult result;
        do { result = await socket.ReceiveAsync(buffer, cts.Token); stream.Write(buffer, 0, result.Count); } while (!result.EndOfMessage);
        using var doc = JsonDocument.Parse(stream.ToArray()); return doc.RootElement.Clone();
    }
    private sealed record TokenResponse(string TokenType, string AccessToken, long ExpiresIn, string RefreshToken);
}

