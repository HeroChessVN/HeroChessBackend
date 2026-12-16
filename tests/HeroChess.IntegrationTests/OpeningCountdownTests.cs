using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using HeroChess.Api.Data;
using HeroChess.Contracts;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace HeroChess.IntegrationTests;

public sealed partial class MatchFlowTests
{
    [Theory]
    [InlineData("bot")]
    [InlineData("ranked")]
    [InlineData("custom")]
    public async Task Opening_countdown_holds_first_turn(string mode)
    {
        var first = await CreatePlayerWithLineup();
        bool multiplayer = mode != "bot";
        var second = multiplayer ? await CreatePlayerWithLineup() : first;
        Guid id;
        if (mode == "custom")
        {
            const string rooms = "/api/v1/matchmaking/rooms";
            var room = await Post<CustomRoomDto>(first.Client, rooms, new { });
            await Post<CustomRoomDto>(second.Client, rooms + "/join", new JoinCustomRoomRequest(room.Code));
            var started = await Post<CustomRoomDto>(first.Client, $"{rooms}/{room.RoomId}/start", new { });
            id = started.MatchId!.Value;
        }
        else
        {
            var request = new CreateMatchmakingTicketRequest(mode);
            var ticket = await Post<MatchmakingTicketDto>(first.Client, "/api/v1/matchmaking/tickets", request);
            if (multiplayer)
                ticket = await Post<MatchmakingTicketDto>(second.Client, "/api/v1/matchmaking/tickets", request);
            id = ticket.MatchId!.Value;
        }
        string path = $"/api/v1/matches/{id}";
        await Select(first, id);
        if (multiplayer) await Select(second, id);
        using var firstConfirm = await first.Client.PostAsync(path + "/confirm?waitForCountdown=true", null);
        firstConfirm.EnsureSuccessStatusCode();
        if (multiplayer)
        {
            using var secondConfirm = await second.Client.PostAsync(path + "/confirm?waitForCountdown=true", null);
            secondConfirm.EnsureSuccessStatusCode();
        }

        async Task<MatchStateDto> Read(HttpClient client) =>
            (await client.GetFromJsonAsync<MatchStateDto>(path + "/state", Json))!;
        var waiting = await Read(first.Client);
        Assert.Equal(0, waiting.Version);
        Assert.Null(waiting.DeadlineAt);
        Assert.Null(waiting.OpeningStartsAt);
        var me = (await first.Client.GetFromJsonAsync<MatchSelectionDto>(path + "/selection", Json))!;
        var red = me.Sides.Single(s => s.IsSelf).Side == "red" ? first.Client : second.Client;
        var moves = (await red.GetFromJsonAsync<LegalMoveDto[]>(path + "/legal-actions", Json))!;
        var move = moves[0];
        var command = new MatchCommandRequest(Guid.NewGuid(), 0, JsonSerializer.SerializeToElement(
            new { type = "move", move.PieceId, to = new { x = move.ToX, y = move.ToY } }, Json));
        async Task AssertHeld()
        {
            using var response = await red.PostAsJsonAsync(path + "/commands", command, Json);
            Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
            Assert.Equal("MATCH_OPENING_COUNTDOWN", (await response.Content.ReadFromJsonAsync<ApiError>(Json))!.Code);
        }
        await AssertHeld();
        using var firstReady = await first.Client.PostAsync(path + "/board-ready", null);
        Assert.Equal(HttpStatusCode.NoContent, firstReady.StatusCode);
        if (multiplayer)
        {
            Assert.Null((await Read(first.Client)).DeadlineAt);
            using var secondReady = await second.Client.PostAsync(path + "/board-ready", null);
            Assert.Equal(HttpStatusCode.NoContent, secondReady.StatusCode);
        }
        var scheduled = await Read(first.Client);
        Assert.NotNull(scheduled.OpeningStartsAt);
        Assert.True(scheduled.OpeningStartsAt > scheduled.ServerNow);
        Assert.Equal(0, scheduled.CountedActions);
        var detail = (await red.GetFromJsonAsync<MatchDetailDto>(path, Json))!;
        Assert.InRange(Math.Abs((detail.StartedAt!.Value - scheduled.OpeningStartsAt!.Value).TotalMilliseconds), 0d, 1d);
        var rule = (await first.Client.GetFromJsonAsync<CatalogDto>("/api/v1/catalog", Json))!.Ruleset;
        var duration = (scheduled.DeadlineAt!.Value - scheduled.OpeningStartsAt!.Value).TotalSeconds;
        Assert.Equal(rule.TurnSeconds, duration, precision: 4);
        using var repeat = await first.Client.PostAsync(path + "/board-ready", null);
        Assert.Equal(HttpStatusCode.NoContent, repeat.StatusCode);
        Assert.Equal(scheduled.OpeningStartsAt, (await Read(second.Client)).OpeningStartsAt);
        await AssertHeld();
        await Task.Delay(scheduled.OpeningStartsAt!.Value - scheduled.ServerNow + TimeSpan.FromMilliseconds(100));
        var accepted = await Post<MatchCommandResultDto>(red, path + "/commands", command);
        Assert.Equal(1, accepted.SequenceNo);
        Assert.Null(accepted.Snapshot.OpeningStartsAt);
    }

    [Fact]
    public async Task Opening_countdown_recovers_when_board_ready_is_missing()
    {
        var player = await CreatePlayerWithLineup();
        var ticket = await Post<MatchmakingTicketDto>(player.Client, "/api/v1/matchmaking/tickets", new CreateMatchmakingTicketRequest("bot"));
        var id = ticket.MatchId!.Value;
        await Select(player, id);
        var path = $"/api/v1/matches/{id}";
        using var confirm = await player.Client.PostAsync(path + "/confirm?waitForCountdown=true", null);
        confirm.EnsureSuccessStatusCode();

        await using (var scope = _factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var cutoff = DateTimeOffset.UtcNow.AddSeconds(-31);
            await db.Matches.Where(m => m.Id == id).ExecuteUpdateAsync(m => m.SetProperty(x => x.StartedAt, cutoff));
        }
        var limit = DateTime.UtcNow.AddSeconds(5);
        MatchStateDto state;
        do
        {
            state = (await player.Client.GetFromJsonAsync<MatchStateDto>(path + "/state", Json))!;
            if (state.OpeningStartsAt.HasValue) break;
            await Task.Delay(100);
        } while (DateTime.UtcNow < limit);
        Assert.NotNull(state.OpeningStartsAt);
        Assert.NotNull(state.DeadlineAt);
        Assert.Equal(0, state.CountedActions);
    }
}
