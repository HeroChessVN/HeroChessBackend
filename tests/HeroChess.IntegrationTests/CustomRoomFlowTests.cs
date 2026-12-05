using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using HeroChess.Api.Data;
using HeroChess.Api.Services;
using HeroChess.Contracts;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace HeroChess.IntegrationTests;

public sealed partial class MatchFlowTests
{
    [Fact]
    public async Task Expired_room_releases_both_members_after_selection_and_respects_a_fresh_heartbeat()
    {
        const string rooms = "/api/v1/matchmaking/rooms";
        var owner = await CreatePlayerWithLineup();
        var guest = await CreatePlayerWithLineup();
        var room = await Post<CustomRoomDto>(owner.Client, rooms, new { });
        var path = $"{rooms}/{room.RoomId}";
        await Post<CustomRoomDto>(guest.Client, rooms + "/join", new JoinCustomRoomRequest(room.Code));
        var selection = await Post<CustomRoomDto>(owner.Client, path + "/start", new { });

        await using var scope = _factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var matchmaking = scope.ServiceProvider.GetRequiredService<MatchmakingService>();
        var host = db.CustomRoomMembers.Where(x => x.RoomId == room.RoomId && x.Seat == 1);
        var now = DateTimeOffset.UtcNow;
        await host.ExecuteUpdateAsync(set => set.SetProperty(x => x.LastSeenAt, now.AddSeconds(-91)));
        await matchmaking.CloseExpiredRoomsAsync(now, CancellationToken.None);
        Assert.Equal(selection.MatchId, (await guest.Client.GetFromJsonAsync<CustomRoomDto>(path, Json))!.MatchId);

        Assert.Equal(HttpStatusCode.NoContent, (await owner.Client.PostAsync(path + "/presence", null)).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await guest.Client.DeleteAsync($"/api/v1/matches/{selection.MatchId}/selection")).StatusCode);
        await matchmaking.CloseExpiredRoomsAsync(now, CancellationToken.None);
        Assert.True((await guest.Client.GetFromJsonAsync<CustomRoomDto>(path, Json))!.OwnerOnline);

        await host.ExecuteUpdateAsync(set => set.SetProperty(x => x.LastSeenAt, now.AddSeconds(-91)));
        await matchmaking.CloseExpiredRoomsAsync(now, CancellationToken.None);
        Assert.Equal(HttpStatusCode.NoContent, (await owner.Client.GetAsync(rooms + "/current")).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await guest.Client.GetAsync(rooms + "/current")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await guest.Client.PostAsJsonAsync(rooms + "/join", new JoinCustomRoomRequest(room.Code), Json)).StatusCode);
        var ticket = await Post<MatchmakingTicketDto>(guest.Client, "/api/v1/matchmaking/tickets", new CreateMatchmakingTicketRequest("ranked"));
        Assert.Equal("waiting", ticket.Status);
        await guest.Client.DeleteAsync($"/api/v1/matchmaking/tickets/{ticket.TicketId}");
    }

    [Fact]
    public async Task Custom_room_exposes_current_public_profiles_to_both_members()
    {
        const string rooms = "/api/v1/matchmaking/rooms";
        var host = await CreatePlayerWithLineup();
        var guest = await CreatePlayerWithLineup();
        var hostProfile = await Post<MeDto>(host.Client, "/api/v1/me",
            new UpdateProfileRequest("Chủ phòng", "leloi", "khung-vang"), HttpMethod.Patch);
        var guestProfile = await Post<MeDto>(guest.Client, "/api/v1/me",
            new UpdateProfileRequest("Khách vào phòng", "lelai", "khung-rong"), HttpMethod.Patch);
        var created = await Post<CustomRoomDto>(host.Client, rooms, new { });
        var initial = Assert.Single(created.Members);
        Assert.True(initial.IsSelf && initial.IsOwner);
        Assert.Equal(hostProfile.UserId, initial.Player.PlayerId);

        var joined = await Post<CustomRoomDto>(guest.Client, rooms + "/join", new JoinCustomRoomRequest(created.Code));
        Assert.Equal("ready", joined.Status);
        Assert.Null(joined.MatchId);
        Assert.Equal(2, joined.Members.Count);
        var seenHost = Assert.Single(joined.Members, member => !member.IsSelf);
        Assert.True(seenHost.IsOwner);
        Assert.Equal((hostProfile.UserId, "Chủ phòng", "leloi", "khung-vang"),
            (seenHost.Player.PlayerId, seenHost.Player.DisplayName, seenHost.Player.AvatarName, seenHost.Player.FrameName));
        var hostView = (await host.Client.GetFromJsonAsync<CustomRoomDto>(rooms + "/current", Json))!;
        var seenGuest = Assert.Single(hostView.Members, member => !member.IsSelf);
        Assert.False(seenGuest.IsOwner);
        Assert.Equal((guestProfile.UserId, "Khách vào phòng", "lelai", "khung-rong"),
            (seenGuest.Player.PlayerId, seenGuest.Player.DisplayName, seenGuest.Player.AvatarName, seenGuest.Player.FrameName));

        await Post<MeDto>(guest.Client, "/api/v1/me", new UpdateProfileRequest(DisplayName: "Tên mới"), HttpMethod.Patch);
        using var form = new MultipartFormDataContent();
        var file = new ByteArrayContent([0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A]);
        file.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue("image/png");
        form.Add(file, "file", "avatar.png");
        using var upload = await guest.Client.PostAsync("/api/v1/me/avatar", form);
        Assert.Equal(HttpStatusCode.OK, upload.StatusCode);
        var uploaded = (await upload.Content.ReadFromJsonAsync<MeDto>(Json))!;
        hostView = (await host.Client.GetFromJsonAsync<CustomRoomDto>(rooms + "/current", Json))!;
        seenGuest = Assert.Single(hostView.Members, member => !member.IsSelf);
        Assert.Equal("Tên mới", seenGuest.Player.DisplayName);
        Assert.Equal(uploaded.AvatarName, seenGuest.Player.AvatarName);
        Assert.Equal(uploaded.AvatarUrl, seenGuest.Player.AvatarUrl);

        await host.Client.PostAsJsonAsync($"{rooms}/{created.RoomId}/leave", new LeaveCustomRoomRequest("leave_room"), Json);
        var transferred = (await guest.Client.GetFromJsonAsync<CustomRoomDto>(rooms + "/current", Json))!;
        var remaining = Assert.Single(transferred.Members);
        Assert.True(remaining.IsSelf && remaining.IsOwner);
        Assert.Equal(guestProfile.UserId, remaining.Player.PlayerId);
    }

    [Fact]
    public async Task Custom_room_keeps_its_code_after_transfer_and_closes_when_new_owner_ends_session()
    {
        const string rooms = "/api/v1/matchmaking/rooms";
        var owner = await CreatePlayerWithLineup();
        var guest = await CreatePlayerWithLineup();
        var outsider = await CreatePlayerWithLineup();
        var ownerId = (await owner.Client.GetFromJsonAsync<MeDto>("/api/v1/me", Json))!.UserId;
        Assert.Equal(HttpStatusCode.NoContent, (await owner.Client.DeleteAsync(
            $"/api/v1/lineups/{owner.Lineup.Id}?expectedRevision={owner.Lineup.Revision}")).StatusCode);
        foreach (var mode in new[] { "ranked", "bot" })
            await AssertLineupRequired(owner.Client, "/api/v1/matchmaking/tickets", new CreateMatchmakingTicketRequest(mode), ownerId);

        // Người chờ ghép có thể xóa đội hình sau khi vào hàng; tạo trận phải kiểm lại cả hai bên.
        var queued = await Post<MatchmakingTicketDto>(guest.Client, "/api/v1/matchmaking/tickets", new CreateMatchmakingTicketRequest("ranked"));
        Assert.Equal(HttpStatusCode.NoContent, (await guest.Client.DeleteAsync(
            $"/api/v1/lineups/{guest.Lineup.Id}?expectedRevision={guest.Lineup.Revision}")).StatusCode);
        var guestId = (await guest.Client.GetFromJsonAsync<MeDto>("/api/v1/me", Json))!.UserId;
        await AssertLineupRequired(outsider.Client, "/api/v1/matchmaking/tickets", new CreateMatchmakingTicketRequest("ranked"), guestId);
        Assert.Equal(HttpStatusCode.NotFound, (await guest.Client.GetAsync($"/api/v1/matchmaking/tickets/{queued.TicketId}")).StatusCode);
        guest = (guest.Client, await Post<LineupDto>(guest.Client, "/api/v1/lineups",
            new SaveLineupRequest(guest.Lineup.Name, guest.Lineup.RulesetId, guest.Lineup.Entries, guest.Lineup.Skills)));

        Assert.Equal(HttpStatusCode.OK, (await owner.Client.GetAsync("/health/ready")).StatusCode);
        var room = await Post<CustomRoomDto>(owner.Client, rooms, new { });
        var path = $"{rooms}/{room.RoomId}";
        Assert.Equal(("waiting", 1, 2, true), (room.Status, room.MemberCount, room.Capacity, room.IsOwner));
        Assert.Equal(8, room.Code.Length);
        Assert.Equal(HttpStatusCode.Conflict, (await owner.Client.PostAsync($"{path}/start", null)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await outsider.Client.GetAsync(path)).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await owner.Client.PostAsJsonAsync("/api/v1/matchmaking/tickets",
            new CreateMatchmakingTicketRequest("bot"), Json)).StatusCode);

        var joins = await Task.WhenAll(new[] { guest.Client, outsider.Client }.Select(async client =>
            (Client: client, Response: await client.PostAsJsonAsync($"{rooms}/join", new JoinCustomRoomRequest(room.Code.ToLowerInvariant()), Json))));
        var winner = Assert.Single(joins, x => x.Response.StatusCode == HttpStatusCode.OK);
        Assert.Single(joins, x => x.Response.StatusCode == HttpStatusCode.Conflict);
        var joined = (await winner.Response.Content.ReadFromJsonAsync<CustomRoomDto>(Json))!;
        Assert.Equal(("ready", 2), (joined.Status, joined.MemberCount));
        Assert.Null(joined.MatchId);
        Assert.Equal(HttpStatusCode.Forbidden, (await winner.Client.PostAsync($"{path}/start", null)).StatusCode);
        await AssertLineupRequired(owner.Client, $"{path}/start", new { }, ownerId);
        Assert.Null((await owner.Client.GetFromJsonAsync<CustomRoomDto>(path, Json))!.MatchId);
        var restored = await Post<LineupDto>(owner.Client, "/api/v1/lineups",
            new SaveLineupRequest(owner.Lineup.Name, owner.Lineup.RulesetId, owner.Lineup.Entries, owner.Lineup.Skills));
        owner = (owner.Client, restored);

        var opponent = winner.Client == guest.Client ? guest : outsider;
        var opponentId = (await opponent.Client.GetFromJsonAsync<MeDto>("/api/v1/me", Json))!.UserId;
        await using (var scope = _factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            await db.LineupEntries.Where(x => x.LineupId == opponent.Lineup.Id && x.SlotNo == 1).ExecuteDeleteAsync();
            await db.Lineups.Where(x => x.Id == opponent.Lineup.Id)
                .ExecuteUpdateAsync(set => set.SetProperty(x => x.UpdatedAt, DateTimeOffset.UtcNow.AddMinutes(1)));
        }
        await AssertLineupRequired(owner.Client, $"{path}/start", new { }, opponentId);
        Assert.Null((await owner.Client.GetFromJsonAsync<CustomRoomDto>(path, Json))!.MatchId);
        // Một đội hỏng mới hơn không được che mất đội hợp lệ khác của cùng player.
        await Post<LineupDto>(opponent.Client, "/api/v1/lineups",
            new SaveLineupRequest("Replacement", opponent.Lineup.RulesetId, opponent.Lineup.Entries, opponent.Lineup.Skills));
        var started = await Post<CustomRoomDto>(owner.Client, $"{path}/start", new { });
        Assert.Equal("selecting", started.Status);
        Assert.NotNull(started.MatchId);
        Assert.Equal(started.MatchId, (await Post<CustomRoomDto>(owner.Client, $"{path}/start", new { })).MatchId);
        joined = (await winner.Client.GetFromJsonAsync<CustomRoomDto>(path, Json))!;
        Assert.Equal(joined.MatchId, (await Post<CustomRoomDto>(winner.Client, $"{rooms}/join", new JoinCustomRoomRequest(room.Code))).MatchId);
        Assert.Equal(HttpStatusCode.NoContent, (await winner.Client.PostAsJsonAsync($"{path}/leave",
            new LeaveCustomRoomRequest("leave_room"), Json)).StatusCode);
        var waiting = (await owner.Client.GetFromJsonAsync<CustomRoomDto>(path, Json))!;
        Assert.Equal((room.Code, "waiting", 1), (waiting.Code, waiting.Status, waiting.MemberCount));
        await Post<CustomRoomDto>(winner.Client, $"{rooms}/join", new JoinCustomRoomRequest(room.Code));

        Assert.Equal(HttpStatusCode.NoContent, (await owner.Client.PostAsJsonAsync($"{path}/leave",
            new LeaveCustomRoomRequest("leave_room"), Json)).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await owner.Client.GetAsync($"{rooms}/current")).StatusCode);
        var transferred = (await winner.Client.GetFromJsonAsync<CustomRoomDto>($"{rooms}/current", Json))!;
        Assert.Equal((room.RoomId, room.Code, "waiting", 1, true), (transferred.RoomId, transferred.Code, transferred.Status, transferred.MemberCount, transferred.IsOwner));
        Assert.Equal(HttpStatusCode.NoContent, (await winner.Client.PostAsJsonAsync($"{path}/leave",
            new LeaveCustomRoomRequest("end_session"), Json)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await owner.Client.PostAsJsonAsync($"{rooms}/join",
            new JoinCustomRoomRequest(room.Code), Json)).StatusCode);
    }

    [Fact]
    public async Task Custom_match_leaves_ratings_and_coins_unchanged_and_rematch_is_idempotent()
    {
        const string rooms = "/api/v1/matchmaking/rooms";
        var host = await CreatePlayerWithLineup();
        var guest = await CreatePlayerWithLineup();
        var hostBefore = (await host.Client.GetFromJsonAsync<MeDto>("/api/v1/me", Json))!;
        var guestBefore = (await guest.Client.GetFromJsonAsync<MeDto>("/api/v1/me", Json))!;
        var ratingBefore = (await host.Client.GetFromJsonAsync<MyRankingDto>("/api/v1/ranking/me", Json))!;
        var room = await Post<CustomRoomDto>(host.Client, rooms, new { });
        var joined = await Post<CustomRoomDto>(guest.Client, $"{rooms}/join", new JoinCustomRoomRequest(room.Code));
        Assert.Null(joined.MatchId);
        var started = await Post<CustomRoomDto>(host.Client, $"{rooms}/{room.RoomId}/start", new { });
        var matchId = started.MatchId!.Value;
        foreach (var player in new[] { host, guest })
        {
            await Post<MatchSelectionDto>(player.Client, $"/api/v1/matches/{matchId}/selection",
                new SelectLineupRequest(player.Lineup.Id, player.Lineup.Revision), HttpMethod.Put);
            using var confirmed = await player.Client.PostAsync($"/api/v1/matches/{matchId}/confirm", null);
            confirmed.EnsureSuccessStatusCode();
        }
        await Post<MatchCommandResultDto>(guest.Client, $"/api/v1/matches/{matchId}/commands",
            new MatchCommandRequest(Guid.NewGuid(), 0, JsonSerializer.SerializeToElement(new { type = "resign" }, Json)));
        var hostAfter = (await host.Client.GetFromJsonAsync<MeDto>("/api/v1/me", Json))!;
        var guestAfter = (await guest.Client.GetFromJsonAsync<MeDto>("/api/v1/me", Json))!;
        Assert.Equal((hostBefore.Elo, hostBefore.CoinBalance), (hostAfter.Elo, hostAfter.CoinBalance));
        Assert.Equal((guestBefore.Elo, guestBefore.CoinBalance), (guestAfter.Elo, guestAfter.CoinBalance));
        Assert.Equal(ratingBefore, await host.Client.GetFromJsonAsync<MyRankingDto>("/api/v1/ranking/me", Json));

        var request = new RematchCustomRoomRequest(matchId, Guid.NewGuid());
        var path = $"{rooms}/{room.RoomId}/rematch";
        Assert.Equal(HttpStatusCode.NoContent, (await host.Client.DeleteAsync(
            $"/api/v1/lineups/{host.Lineup.Id}?expectedRevision={host.Lineup.Revision}")).StatusCode);
        await AssertLineupRequired(host.Client, path, request, hostBefore.UserId);
        Assert.Null((await host.Client.GetFromJsonAsync<CustomRoomDto>($"{rooms}/{room.RoomId}", Json))!.MatchId);
        var restored = await Post<LineupDto>(host.Client, "/api/v1/lineups",
            new SaveLineupRequest(host.Lineup.Name, host.Lineup.RulesetId, host.Lineup.Entries, host.Lineup.Skills));
        host = (host.Client, restored);
        await using (var scope = _factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var heroId = guest.Lineup.Entries[0].HeroId;
            var ownership = await db.PlayerHeroes.AsNoTracking().SingleAsync(x => x.PlayerId == guestBefore.UserId && x.HeroId == heroId);
            await db.PlayerHeroes.Where(x => x.PlayerId == guestBefore.UserId && x.HeroId == heroId).ExecuteDeleteAsync();
            await AssertLineupRequired(host.Client, path, request, guestBefore.UserId);
            db.PlayerHeroes.Add(ownership);
            await db.SaveChangesAsync();
        }
        var rematch = await Post<CustomRoomDto>(host.Client, path, request);
        Assert.NotEqual(matchId, rematch.MatchId);
        Assert.Equal(room.Code, rematch.Code);
        Assert.Equal(HttpStatusCode.NoContent, (await host.Client.DeleteAsync(
            $"/api/v1/lineups/{host.Lineup.Id}?expectedRevision={host.Lineup.Revision}")).StatusCode);
        // Retry trả trận đã tạo, kể cả khi đội hình nguồn vừa bị xóa; confirm vẫn kiểm lại dữ liệu như trước.
        Assert.Equal(rematch.MatchId, (await Post<CustomRoomDto>(host.Client, path, request)).MatchId);
        Assert.True((await guest.Client.DeleteAsync($"/api/v1/matches/{rematch.MatchId}/selection")).IsSuccessStatusCode);
        var delayedRetry = await Post<CustomRoomDto>(host.Client, path, request);
        Assert.Null(delayedRetry.MatchId);
        Assert.Equal(rematch.MatchId, delayedRetry.LastMatchId);
        Assert.Equal(HttpStatusCode.NoContent, (await host.Client.PostAsJsonAsync($"{rooms}/{room.RoomId}/leave",
            new LeaveCustomRoomRequest("end_session"), Json)).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await guest.Client.GetAsync($"{rooms}/current")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await guest.Client.PostAsJsonAsync($"{rooms}/join",
            new JoinCustomRoomRequest(room.Code), Json)).StatusCode);
    }

    // AssertLineupRequired: Kiểm lỗi admission có đúng HTTP/code/player bị chặn; không chỉ dựa vào thông báo hiển thị.
    private static async Task AssertLineupRequired(HttpClient client, string path, object body, Guid playerId)
    {
        using var rejected = await client.PostAsJsonAsync(path, body, Json);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, rejected.StatusCode);
        var error = (await rejected.Content.ReadFromJsonAsync<ApiError>(Json))!;
        Assert.Equal("VALID_LINEUP_REQUIRED", error.Code);
        Assert.Equal(playerId, Assert.IsType<JsonElement>(error.Details).GetProperty("playerId").GetGuid());
    }
}
