// Vai trò file: Kiểm thử module Admin: phân quyền, ban/mở khoá, điều chỉnh ví, cấp/thu hero, shop và gift code.
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using HeroChess.Api.Data;
using HeroChess.Api.Services;
using HeroChess.Contracts;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace HeroChess.IntegrationTests;

public sealed partial class AdminModuleTests : IClassFixture<HeroChessFactory>
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    private readonly HeroChessFactory _factory;

    // AdminModuleTests: Nhận factory dùng chung môi trường test.
    public AdminModuleTests(HeroChessFactory factory) => _factory = factory;

    [Fact]
    // Admin_api_requires_admin_role_and_player_cannot_reach_admin_endpoints: Kiểm tra 403 cho player và 401 cho ẩn danh.
    public async Task Admin_api_requires_admin_role_and_player_cannot_reach_admin_endpoints()
    {
        var anonymous = _factory.CreateClient();
        Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.GetAsync("/api/v1/admin/stats")).StatusCode);

        var player = await Register();
        Assert.Equal(HttpStatusCode.Forbidden, (await player.GetAsync("/api/v1/admin/stats")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await player.GetAsync("/api/v1/admin/players")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await player.GetAsync("/api/v1/admin/gift-codes")).StatusCode);
        var admin = await AdminClient();
        var publicProfile = $"/api/v1/players/{Guid.NewGuid()}";
        foreach (var suffix in new[] { "", "/matches", $"/matches/{Guid.NewGuid()}", $"/matches/{Guid.NewGuid()}/replay" })
            Assert.Equal(HttpStatusCode.Forbidden, (await admin.GetAsync(publicProfile + suffix)).StatusCode);
    }

    [Fact]
    public async Task Audit_group_filters_all_pages_and_preserves_action_filter()
    {
        using var admin = await AdminClient();
        var actor = (await admin.GetFromJsonAsync<MeDto>("/api/v1/me", Json))!.UserId;
        var entity = Guid.NewGuid().ToString("D");
        await using (var scope = _factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var now = DateTimeOffset.UtcNow;
            var entries = new[] {
                ("skill.update", "team_skill"), ("skill.timing.update", "hero_trait"),
                ("hero.create", "hero"), ("hero.price.update", "hero"),
                ("player.coins.adjust", "player"), ("giftcode.create", "gift_code")
            };
            db.AdminAuditLogs.AddRange(entries.Select((entry, index) => new AdminAuditLog {
                Id = Guid.NewGuid(), ActorUserId = actor, EntityId = entity, EntityType = entry.Item2,
                Action = entry.Item1, CreatedAt = now.AddSeconds(index)
            }));
            await db.SaveChangesAsync();
        }

        var url = $"/api/v1/admin/audit?entityId={entity}";
        var first = (await admin.GetFromJsonAsync<AdminAuditPageDto>(url + "&group=skill&limit=1", Json))!;
        Assert.Equal("skill.timing.update", Assert.Single(first.Items).Action);
        Assert.NotNull(first.NextCursor);
        var second = (await admin.GetFromJsonAsync<AdminAuditPageDto>(
            url + "&group=skill&limit=1&cursor=" + Uri.EscapeDataString(first.NextCursor!), Json))!;
        Assert.Equal("skill.update", Assert.Single(second.Items).Action);
        Assert.Null(second.NextCursor);
        foreach (var (group, action) in new[] { ("hero", "hero.create"), ("shop", "hero.price.update"),
                     ("coin", "player.coins.adjust"), ("giftcode", "giftcode.create") })
        {
            var page = (await admin.GetFromJsonAsync<AdminAuditPageDto>(url + $"&group={group}", Json))!;
            Assert.Equal(action, Assert.Single(page.Items).Action);
        }
        var exact = (await admin.GetFromJsonAsync<AdminAuditPageDto>(url + "&group=skill&action=skill.update", Json))!;
        Assert.Equal("skill.update", Assert.Single(exact.Items).Action);
        Assert.Equal(HttpStatusCode.BadRequest, (await admin.GetAsync(url + "&group=invalid")).StatusCode);
    }

    [Fact]
    // Admin_can_list_players_ban_and_unban_with_audit_reason: Kiểm tra ban chặn đăng nhập, mở khoá và audit ghi lý do.
    public async Task Admin_can_list_players_ban_and_unban_with_audit_reason()
    {
        var admin = await AdminClient();
        var target = await Register($"ban-{Guid.NewGuid():N}@hero.local");
        var me = await target.GetFromJsonAsync<MeDto>("/api/v1/me", Json);
        var playerId = me!.PlayerId!.Value;

        var list = await admin.GetFromJsonAsync<AdminPlayerPageDto>($"/api/v1/admin/players?query={targetEmail}", Json);
        Assert.NotNull(list);
        Assert.Contains(list.Items, x => x.Id == playerId);

        var ban = await admin.PatchAsJsonAsync($"/api/v1/admin/players/{playerId}/status",
            new AdminPlayerStatusRequest("disabled", "integration ban"), Json);
        Assert.Equal(HttpStatusCode.OK, ban.StatusCode);

        // Tài khoản bị khoá không đăng nhập được nữa (policy đọc status trực tiếp từ DB).
        var relogin = await _factory.CreateClient().PostAsJsonAsync("/api/v1/auth/login?useCookies=false",
            new { email = targetEmail, password = targetPassword }, Json);
        Assert.Equal(HttpStatusCode.Unauthorized, relogin.StatusCode);

        var missingReason = await admin.PatchAsJsonAsync($"/api/v1/admin/players/{playerId}/status",
            new AdminPlayerStatusRequest("disabled", "  "), Json);
        Assert.Equal(HttpStatusCode.BadRequest, missingReason.StatusCode);

        var unban = await admin.PatchAsJsonAsync($"/api/v1/admin/players/{playerId}/status",
            new AdminPlayerStatusRequest("active", "integration unban"), Json);
        Assert.Equal(HttpStatusCode.OK, unban.StatusCode);

        var audit = await admin.GetFromJsonAsync<AdminAuditPageDto>("/api/v1/admin/audit?entityType=player&limit=20", Json);
        Assert.Contains(audit!.Items, x => x.EntityId == playerId.ToString("D") && x.Action == "player.ban" && x.Reason == "integration ban");
        Assert.Contains(audit.Items, x => x.EntityId == playerId.ToString("D") && x.Action == "player.unban");
    }

    [Fact]
    // Admin_can_adjust_wallet_and_grant_then_revoke_only_admin_granted_heroes: Kiểm tra số dư, ledger và quy tắc thu hồi hero.
    public async Task Admin_can_adjust_wallet_and_grant_then_revoke_only_admin_granted_heroes()
    {
        var admin = await AdminClient();
        var target = await Register($"wallet-{Guid.NewGuid():N}@hero.local");
        var me = await target.GetFromJsonAsync<MeDto>("/api/v1/me", Json);
        var playerId = me!.PlayerId!.Value;
        var catalog = await target.GetFromJsonAsync<CatalogDto>("/api/v1/catalog", Json);
        var hero = catalog!.Heroes.First(x => !x.IsOwned);

        var adjust = await admin.PostAsJsonAsync($"/api/v1/admin/players/{playerId}/coins",
            new AdminCoinAdjustmentRequest("250", "integration credit"), Json);
        Assert.Equal(HttpStatusCode.OK, adjust.StatusCode);
        var adjusted = await adjust.Content.ReadFromJsonAsync<AdminCoinAdjustmentDto>(Json);
        Assert.Equal("250", adjusted!.Amount);
        var overflow = await admin.PostAsJsonAsync($"/api/v1/admin/players/{playerId}/coins",
            new AdminCoinAdjustmentRequest(long.MaxValue.ToString(), "overflow"), Json);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, overflow.StatusCode);
        Assert.Contains("COIN_BALANCE_OVERFLOW", await overflow.Content.ReadAsStringAsync());

        var zero = await admin.PostAsJsonAsync($"/api/v1/admin/players/{playerId}/coins",
            new AdminCoinAdjustmentRequest("0", "integration zero"), Json);
        Assert.Equal(HttpStatusCode.BadRequest, zero.StatusCode);

        var grant = await admin.PostAsJsonAsync($"/api/v1/admin/players/{playerId}/heroes",
            new AdminGrantHeroRequest(hero.Id, "integration grant"), Json);
        Assert.Equal(HttpStatusCode.OK, grant.StatusCode);

        var duplicate = await admin.PostAsJsonAsync($"/api/v1/admin/players/{playerId}/heroes",
            new AdminGrantHeroRequest(hero.Id, "integration grant again"), Json);
        Assert.Equal(HttpStatusCode.Conflict, duplicate.StatusCode);

        // Hero mua bằng coin không được admin thu hồi.
        var owned = await target.GetFromJsonAsync<IReadOnlyList<AdminOwnedHeroDto>>("/api/v1/shop/owned", Json);
        var purchased = owned!.First(x => x.AcquiredVia is "starter" or "test");
        var revokePurchased = await admin.DeleteAsync($"/api/v1/admin/players/{playerId}/heroes/{purchased.HeroId}?reason=integration revoke");
        Assert.Equal(HttpStatusCode.Conflict, revokePurchased.StatusCode);

        var revoke = await admin.DeleteAsync($"/api/v1/admin/players/{playerId}/heroes/{hero.Id}?reason=integration revoke");
        Assert.Equal(HttpStatusCode.OK, revoke.StatusCode);
    }

    [Fact]
    // Admin_shop_update_changes_price_and_availability_and_batch_reports_errors: Kiểm tra đổi giá, tắt bán và đổi giá hàng loạt.
    public async Task Admin_shop_update_changes_price_and_availability_and_batch_reports_errors()
    {
        var admin = await AdminClient();
        var catalog = await admin.GetFromJsonAsync<AdminHeroPageDto>("/api/v1/admin/heroes?limit=5", Json);
        var hero = catalog!.Items.First();

        var update = await admin.PatchAsJsonAsync($"/api/v1/admin/shop/heroes/{hero.Id}",
            new AdminShopUpdateRequest("777", false, "integration shop"), Json);
        Assert.Equal(HttpStatusCode.OK, update.StatusCode);
        var updated = await update.Content.ReadFromJsonAsync<AdminHeroDto>(Json);
        Assert.Equal("777", updated!.CoinPrice);
        Assert.False(updated.IsInShop);

        var duplicate = new AdminBatchPriceItem(hero.Id, "100");
        foreach (var items in new[] { new[] { duplicate, duplicate }, new AdminBatchPriceItem[] { null! } })
            Assert.Equal(HttpStatusCode.BadRequest, (await admin.PatchAsJsonAsync("/api/v1/admin/shop/prices",
                new AdminBatchPriceRequest(items, "invalid batch"), Json)).StatusCode);
        var batch = await admin.PatchAsJsonAsync("/api/v1/admin/shop/prices", new AdminBatchPriceRequest(
            [new AdminBatchPriceItem(hero.Id, "888"), new AdminBatchPriceItem(Guid.NewGuid(), "999")], "integration batch"), Json);
        Assert.Equal(HttpStatusCode.OK, batch.StatusCode);
        var batchResult = await batch.Content.ReadFromJsonAsync<AdminBatchPriceResultDto>(Json);
        Assert.True(batchResult!.Results[0].Succeeded);
        Assert.False(batchResult.Results[1].Succeeded);
        Assert.Equal("HERO_NOT_FOUND", batchResult.Results[1].ErrorCode);

        var invalid = await admin.PatchAsJsonAsync("/api/v1/admin/shop/prices", new AdminBatchPriceRequest(
            [new AdminBatchPriceItem(hero.Id, "not-a-number")], "integration batch"), Json);
        Assert.Equal(HttpStatusCode.OK, invalid.StatusCode);
        var invalidResult = (await invalid.Content.ReadFromJsonAsync<AdminBatchPriceResultDto>(Json))!;
        Assert.False(invalidResult.Results[0].Succeeded);
        Assert.Equal("INVALID_COIN_PRICE", invalidResult.Results[0].ErrorCode);
    }

    [Fact]
    // Gift_code_redemption_is_atomic_and_rejects_duplicate_and_expired: Kiểm tra quy đổi đúng một lần, chặn trùng và chặn mã hết hạn.
    public async Task Gift_code_redemption_is_atomic_and_rejects_duplicate_and_expired()
    {
        var admin = await AdminClient();
        var player = await Register($"gift-{Guid.NewGuid():N}@hero.local");
        var code = $"GIFT{Guid.NewGuid():N}"[..20].ToUpperInvariant();

        var created = await admin.PostAsJsonAsync("/api/v1/admin/gift-codes", new AdminGiftCodeUpsertRequest(code,
            "coin", 500, null, null, DateTimeOffset.UtcNow.AddMinutes(-1).ToOffset(TimeSpan.FromHours(7)), DateTimeOffset.UtcNow.AddDays(1).ToOffset(TimeSpan.FromHours(7)), 1, 1, true, "integration gift"), Json);
        Assert.Equal(HttpStatusCode.OK, created.StatusCode);
        var gift = await created.Content.ReadFromJsonAsync<AdminGiftCodeDto>(Json);
        Assert.Equal(1, gift!.MaxRedemptions);

        var me = await player.GetFromJsonAsync<MeDto>("/api/v1/me", Json);
        var playerId = me!.PlayerId!.Value;

        // Chỉ 1 lượt quy đổi: request chạy song song phải có đúng một lần thành công.
        var concurrent = await Task.WhenAll(Redeem(player, code), Redeem(player, code));
        Assert.Single(concurrent, x => x.StatusCode == HttpStatusCode.OK);
        Assert.Contains(concurrent, x => x.StatusCode == HttpStatusCode.Conflict);

        var duplicate = await Redeem(player, code);
        Assert.Equal(HttpStatusCode.Conflict, duplicate.StatusCode);

        await using (var scope = _factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            Assert.Equal(1, await db.GiftCodeRedemptions.CountAsync(x => x.GiftCodeId == gift.Id));
        }

        var exhausted = await Redeem(player, code);
        Assert.Equal(HttpStatusCode.Conflict, exhausted.StatusCode);

        // Mã hết hạn bị từ chối.
        var expired = await admin.PostAsJsonAsync("/api/v1/admin/gift-codes", new AdminGiftCodeUpsertRequest($"EXP{Guid.NewGuid():N}"[..20].ToUpperInvariant(),
            "coin", 100, null, null, DateTimeOffset.UtcNow.AddDays(-2), DateTimeOffset.UtcNow.AddDays(-1), 5, 1, true, "expired"), Json);
        Assert.Equal(HttpStatusCode.OK, expired.StatusCode);
        var expiredCode = await expired.Content.ReadFromJsonAsync<AdminGiftCodeDto>(Json);
        var expiredRedeem = await Redeem(player, expiredCode!.Code);
        Assert.Equal(HttpStatusCode.Conflict, expiredRedeem.StatusCode);
    }

    [Fact]
    // Admin_permissions_restrict_endpoints_but_keep_admin_readable: Kiểm tra quyền fine-grained chặn endpoint ghi.
    public async Task Admin_permissions_restrict_endpoints_but_keep_admin_readable()
    {
        var admin = await AdminClient();
        var me = await admin.GetFromJsonAsync<MeDto>("/api/v1/me", Json);
        var adminId = me!.UserId;

        var restrictedEmail = $"limited-{Guid.NewGuid():N}@hero.local";
        var restrictedPassword = $"A1!{Guid.NewGuid():N}";
        var created = await admin.PostAsJsonAsync("/api/v1/admin/accounts", new AdminCreateAccountRequest(restrictedEmail,
            "Limited Admin", restrictedPassword, [AdminPermissions.Read]), Json);
        Assert.Equal(HttpStatusCode.OK, created.StatusCode);
        var limited = await created.Content.ReadFromJsonAsync<AdminAccountDto>(Json);

        foreach (var grants in new[] { Array.Empty<string>(), new[] { "*", "read" } })
            Assert.Equal(HttpStatusCode.BadRequest, (await admin.PutAsJsonAsync($"/api/v1/admin/accounts/{limited!.Id}/permissions",
                new AdminUpdatePermissionsRequest(grants), Json)).StatusCode);
        var limitedClient = await Login(restrictedEmail, restrictedPassword);
        Assert.Equal(HttpStatusCode.OK, (await limitedClient.GetAsync("/api/v1/admin/stats")).StatusCode);
        var denied = await limitedClient.GetAsync("/api/v1/admin/players");
        Assert.Equal(HttpStatusCode.Forbidden, denied.StatusCode);
        var deniedGift = await limitedClient.PostAsJsonAsync("/api/v1/admin/gift-codes", new AdminGiftCodeUpsertRequest(null,
            "coin", 1, null, null, null, null, 1, 1, true, "should be denied"), Json);
        Assert.Equal(HttpStatusCode.Forbidden, deniedGift.StatusCode);

        var permissions = await admin.PutAsJsonAsync($"/api/v1/admin/accounts/{limited!.Id}/permissions",
            new AdminUpdatePermissionsRequest([AdminPermissions.Read, AdminPermissions.GiftCode]), Json);
        Assert.Equal(HttpStatusCode.OK, permissions.StatusCode);

        var nowAllowed = await limitedClient.PostAsJsonAsync("/api/v1/admin/gift-codes", new AdminGiftCodeUpsertRequest(null,
            "coin", 1, null, null, null, null, 1, 1, true, "now allowed"), Json);
        Assert.Equal(HttpStatusCode.OK, nowAllowed.StatusCode);

        (await admin.PutAsJsonAsync($"/api/v1/admin/accounts/{limited.Id}/permissions",
            new AdminUpdatePermissionsRequest([AdminPermissions.Hero]), Json)).EnsureSuccessStatusCode();
        const string heroes = "/api/v1/admin/heroes";
        var draft = new AdminHeroUpsertRequest(null, "Draft", "SOLDIER", null, null, false, false, false,
            null, null, null, "Permission test");
        Assert.Equal(HttpStatusCode.Forbidden, (await limitedClient.PostAsJsonAsync(heroes, draft with { CoinPrice = "0" }, Json)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await limitedClient.PostAsJsonAsync(heroes, draft with { IsInShop = true }, Json)).StatusCode);
        var saved = await limitedClient.PostAsJsonAsync(heroes, draft, Json);
        saved.EnsureSuccessStatusCode();
        var hidden = (await saved.Content.ReadFromJsonAsync<AdminHeroDto>(Json))!;
        Assert.False(hidden.IsInShop);
        Assert.Equal("0", hidden.CoinPrice);
        var path = $"{heroes}/{hidden.Id}";
        Assert.Equal(HttpStatusCode.Forbidden, (await limitedClient.PatchAsJsonAsync(path, new { coinPrice = "5" }, Json)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await limitedClient.PatchAsJsonAsync(path, new { isInShop = true }, Json)).StatusCode);
        (await limitedClient.PatchAsJsonAsync(path, new { name = "Updated draft", reason = "Permission test" }, Json)).EnsureSuccessStatusCode();

        // Cấp lại toàn quyền và dọn dẹp tài khoản hạn chế.
        await admin.PutAsJsonAsync($"/api/v1/admin/accounts/{limited.Id}/permissions",
            new AdminUpdatePermissionsRequest([AdminPermissions.Wildcard]), Json);
        Assert.NotEqual(Guid.Empty, adminId);
    }

    [Fact]
    // Admin_paginated_catalog_endpoints_support_next_cursor: Trang 2 của endpoint phân trang theo mã phải trả 200 (không 500 do query không dịch được).
    public async Task Admin_paginated_catalog_endpoints_support_next_cursor()
    {
        var admin = await AdminClient();
        // /admin/heroes trả mã ở cấp gốc; /admin/shop/heroes bọc trong `hero`.
        foreach (var (path, selector) in new[]
        {
            ("/api/v1/admin/heroes?limit=5", "$.items[*].code"),
            ("/api/v1/admin/shop/heroes?limit=5", "$.items[*].hero.code")
        })
        {
            var first = await admin.GetStringAsync(path);
            using var firstDoc = JsonDocument.Parse(first);
            var firstCodes = firstDoc.RootElement.GetProperty("items").EnumerateArray()
                .Select(x => selector.Contains(".hero.") ? x.GetProperty("hero").GetProperty("code").GetString() : x.GetProperty("code").GetString())
                .ToArray();
            Assert.NotEmpty(firstCodes);
            var cursor = firstDoc.RootElement.GetProperty("nextCursor").GetString();
            if (cursor is null) continue;

            using var secondDoc = JsonDocument.Parse(await admin.GetStringAsync($"{path}&cursor={Uri.EscapeDataString(cursor)}"));
            var secondCodes = secondDoc.RootElement.GetProperty("items").EnumerateArray()
                .Select(x => selector.Contains(".hero.") ? x.GetProperty("hero").GetProperty("code").GetString() : x.GetProperty("code").GetString())
                .ToArray();
            Assert.NotEmpty(secondCodes);
            // Trang sau không lặp lại mã của trang trước.
            Assert.Empty(secondCodes.Intersect(firstCodes));
        }
    }

    [Theory]
    [InlineData("ranked")]
    [InlineData("bot")]
    public async Task Analytics_http_uses_Vietnam_completion_day_for_history_trends_and_leaders(string mode)
    {
        using var admin = await AdminClient();
        await using var scope = _factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var start = new DateTimeOffset(2098, 12, 21, 16, 58, 0, TimeSpan.Zero);
        var player = new Player { DisplayName = "HTTP analytics", CreatedAt = start };
        var match = new GameMatch { Id = Guid.NewGuid(), Mode = mode, Status = "completed",
            RulesetId = await db.Rulesets.Where(r => r.IsActive).Select(r => r.Id).SingleAsync(),
            CreatedAt = start, StartedAt = start, EndedAt = start.AddMinutes(10), Result = "red_win", EndReason = "checkmate" };
        var hero = await db.Heroes.FirstAsync(h => !h.IsTestFixture && !h.Code.StartsWith("dev-") && h.ClassCode != "SOLDIER");
        var skill = await db.TeamSkills.SingleAsync(s => s.Code == "khien");
        var other = new Player { DisplayName = "HTTP opponent", CreatedAt = start };
        db.Players.AddRange(player, other);
        db.Matches.Add(match);
        try
        {
            foreach (var side in new[] { "red", "black" })
            {
                var bot = mode == "bot" && side == "black";
                db.MatchParticipants.Add(new MatchParticipant { MatchId = match.Id, Side = side, ParticipantType = bot ? "bot" : "human",
                    PlayerId = bot ? null : side == "red" ? player.Id : other.Id,
                    BotConfig = bot ? JsonSerializer.SerializeToDocument(BotConfiguration.Upgraded("hard"), Json) : null,
                    LineupSnapshot = side == "red" ? JsonSerializer.SerializeToDocument(new {
                        pieces = new[] { new { heroId = hero.Id } }, skills = new[] { new { slotNo = 1, skillId = skill.Id } }
                    }) : JsonDocument.Parse("{}") });
            }
            await db.SaveChangesAsync();
            const string root = "/api/v1/admin/analytics/";
            const string range = "from=2098-12-21T17:00:00Z&to=2098-12-21T17:08:00Z";
            var page = await admin.GetFromJsonAsync<AdminMatchPageDto>("/api/v1/admin/matches?" + range, Json);
            Assert.Equal("2098-12-22", Assert.Single(page!.Trend!).Day);
            var stats = await admin.GetFromJsonAsync<AdminStatsDto>("/api/v1/admin/stats?" + range, Json);
            Assert.Equal(1, stats!.CompletedMatches);
            if (mode == "bot")
            {
                var url = root + "balance/bot/matches?" + range + "&outcome=win&difficulty=";
                var games = await admin.GetFromJsonAsync<JsonElement>(url + "hard", Json);
                var game = Assert.Single(games.GetProperty("items").EnumerateArray());
                Assert.Equal("hard", game.GetProperty("difficulty").GetString());
                Assert.Equal(start, game.GetProperty("createdAt").GetDateTimeOffset());
                Assert.Equal("2098-12-22", games.GetProperty("botTrend")[0].GetProperty("day").GetString());
                var easy = await admin.GetFromJsonAsync<JsonElement>(url + "easy", Json);
                Assert.Equal(0, easy.GetProperty("total").GetInt32());
                return;
            }
            var balance = await admin.GetFromJsonAsync<AdminBalanceAnalyticsDto>(root + "balance?" + range + "&includeTeamTrend=true&includeHeroTrend=true", Json);
            Assert.Equal(1, balance!.MatchCount);
            Assert.Equal("2098-12-22", Assert.Single(balance.TeamTrend!).Day);
            Assert.Equal(1, balance.TeamTrend![0].Equipped[skill.Id].Wins);
            Assert.Equal("2098-12-22", Assert.Single(balance.HeroTrend!).Day);
            foreach (var (path, trend) in new[] {
                ("ranked/matches", "rankedTrend"), ($"heroes/{hero.Id}/matches", "trend"),
                ($"players/{player.Id}/matches", "playerTrend"), ($"teams/matches?skillId={skill.Id}&equipped=true", "trend") })
            {
                var history = await admin.GetFromJsonAsync<JsonElement>(root + "balance/" + path + (path.Contains('?') ? "&" : "?") + range, Json);
                Assert.Equal(1, history.GetProperty("total").GetInt32());
                Assert.Equal("2098-12-22", history.GetProperty(trend)[0].GetProperty("day").GetString());
                var item = history.GetProperty("items")[0];
                Assert.Equal(start, item.GetProperty("createdAt").GetDateTimeOffset());
                Assert.Equal(match.EndedAt, item.GetProperty("endedAt").GetDateTimeOffset());
            }
            var winners = await admin.GetFromJsonAsync<JsonElement>(root + "balance/players/comparison?" + range + "&mode=ranked&outcome=win", Json);
            Assert.Equal(player.Id, Assert.Single(winners.EnumerateArray()).GetProperty("id").GetGuid());
            var comparison = root + "balance/players/comparison?" + range;
            var first = await admin.GetFromJsonAsync<JsonElement>(comparison + "&limit=1", Json);
            var second = await admin.GetFromJsonAsync<JsonElement>(comparison + "&limit=1&offset=1", Json);
            Assert.NotEqual(Assert.Single(first.EnumerateArray()).GetProperty("id").GetGuid(),
                Assert.Single(second.EnumerateArray()).GetProperty("id").GetGuid());
            var found = await admin.GetFromJsonAsync<JsonElement>(comparison + "&player=OPPONENT", Json);
            Assert.Equal(other.Id, Assert.Single(found.EnumerateArray()).GetProperty("id").GetGuid());
            var both = await admin.GetFromJsonAsync<JsonElement>(comparison + $"&player={player.Uid},opponent", Json);
            Assert.Equal(2, both.GetArrayLength());
            foreach (var invalid in new[] { "limit=0", "limit=101", "offset=-1", "player=" + new string('a', 101) })
                Assert.Equal(HttpStatusCode.BadRequest, (await admin.GetAsync(comparison + "&" + invalid)).StatusCode);
            var leaders = await admin.GetFromJsonAsync<JsonElement>(root + "leaders?" + range + "&metric=wins", Json);
            Assert.Equal(player.Id, Assert.Single(leaders.EnumerateArray()).GetProperty("entityId").GetGuid());
            Assert.Empty((await admin.GetFromJsonAsync<JsonElement>(root + "balance/bot/matches?" + range, Json)).GetProperty("items").EnumerateArray());
            Assert.Equal(HttpStatusCode.BadRequest, (await admin.GetAsync(root + "balance/players/comparison?outcome=invalid")).StatusCode);
        }
        finally
        {
            await using var cleanup = await db.Database.BeginTransactionAsync();
            await db.MatchParticipants.Where(p => p.MatchId == match.Id).ExecuteDeleteAsync();
            await db.Matches.Where(m => m.Id == match.Id).ExecuteDeleteAsync();
            await db.Players.Where(p => p.Id == player.Id || p.Id == other.Id).ExecuteDeleteAsync();
            await cleanup.CommitAsync();
        }
    }

    [Fact]
    // Admin_can_read_catalog_matches_rulesets_and_analytics: Kiểm tra các endpoint đọc trả dữ liệu thật.
    public async Task Admin_can_read_catalog_matches_rulesets_and_analytics()
    {
        var admin = await AdminClient();
        var heroes = await admin.GetFromJsonAsync<AdminHeroPageDto>("/api/v1/admin/heroes?limit=5", Json);
        Assert.NotNull(heroes);
        Assert.NotEmpty(heroes.Items);

        var skills = await admin.GetFromJsonAsync<IReadOnlyList<AdminSkillDto>>("/api/v1/admin/skills", Json);
        Assert.NotNull(skills);
        foreach (var uses in new[] { 0, 32768 })
            Assert.Equal(HttpStatusCode.BadRequest, (await admin.PatchAsJsonAsync($"/api/v1/admin/skills/{skills.First().Id}",
                new AdminSkillUpdateRequest(null, null, null, uses, null, "invalid uses"), Json)).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await admin.GetAsync("/api/v1/admin/matches?from=2026-12-02&to=2026-12-01")).StatusCode);
        (await admin.GetAsync("/api/v1/admin/matches?from=2026-01-01T00:00:00%2B07:00")).EnsureSuccessStatusCode();

        var factions = await admin.GetFromJsonAsync<IReadOnlyList<AdminFactionDto>>("/api/v1/admin/factions", Json);
        Assert.NotNull(factions);

        var rulesets = await admin.GetFromJsonAsync<IReadOnlyList<AdminRulesetDto>>("/api/v1/admin/rulesets", Json);
        Assert.NotNull(rulesets);
        Assert.NotEmpty(rulesets);

        var stats = await admin.GetFromJsonAsync<AdminStatsDto>("/api/v1/admin/stats", Json);
        Assert.True(stats!.TotalHeroes > 0);

        // Analytics phải trả empty state trung thực khi chưa có trận kết thúc.
        var balance = await admin.GetFromJsonAsync<AdminBalanceAnalyticsDto>("/api/v1/admin/analytics/balance?mode=ranked", Json);
        Assert.NotNull(balance);
        Assert.Equal("ranked", balance.Mode);

        var bot = await admin.GetFromJsonAsync<AdminBotAnalyticsDto>("/api/v1/admin/analytics/bot", Json);
        Assert.NotNull(bot);

        var matches = await admin.GetFromJsonAsync<AdminMatchPageDto>("/api/v1/admin/matches?limit=5", Json);
        Assert.NotNull(matches);
    }

    [Fact]
    // Admin_player_detail_returns_empty_or_latest_fifty_matches_for_only_the_requested_player: Bắt lỗi dịch SQL và kiểm giới hạn, thứ tự, phạm vi lịch sử.
    public async Task Admin_player_detail_returns_empty_or_latest_fifty_matches_for_only_the_requested_player()
    {
        var admin = await AdminClient();
        var target = await Register();
        var playerId = (await target.GetFromJsonAsync<MeDto>("/api/v1/me", Json))!.PlayerId!.Value;
        var path = $"/api/v1/admin/players/{playerId}";
        var emptyResponse = await admin.GetAsync(path);
        Assert.Equal(HttpStatusCode.OK, emptyResponse.StatusCode);
        var empty = (await emptyResponse.Content.ReadFromJsonAsync<AdminPlayerDetailDto>(Json))!;
        Assert.Equal(playerId, empty.Player.Id);
        Assert.Empty(empty.Matches);
        Assert.NotEmpty(empty.Heroes);

        var opponent = await Register();
        var opponentId = (await opponent.GetFromJsonAsync<MeDto>("/api/v1/me", Json))!.PlayerId!.Value;
        var unrelatedOpponent = await Register();
        var unrelatedOpponentId = (await unrelatedOpponent.GetFromJsonAsync<MeDto>("/api/v1/me", Json))!.PlayerId!.Value;
        Guid[] expected;
        await using (var scope = _factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var rulesetId = await db.Rulesets.Where(x => x.IsActive).Select(x => x.Id).SingleAsync();
            var at = DateTimeOffset.UtcNow.AddDays(-2);
            var matches = Enumerable.Range(0, 52).Select(i => FinishedMatch(at.AddMinutes(i))).ToArray();
            foreach (var match in matches)
            {
                match.Participants.Add(new MatchParticipant { MatchId = match.Id, Side = "red", PlayerId = playerId });
                match.Participants.Add(new MatchParticipant { MatchId = match.Id, Side = "black", PlayerId = opponentId });
            }
            var unrelated = FinishedMatch(at.AddDays(1));
            unrelated.Participants.Add(new MatchParticipant { MatchId = unrelated.Id, Side = "red", PlayerId = opponentId });
            unrelated.Participants.Add(new MatchParticipant { MatchId = unrelated.Id, Side = "black", PlayerId = unrelatedOpponentId });
            db.Matches.AddRange(matches);
            db.Matches.Add(unrelated);
            await db.SaveChangesAsync();
            expected = matches.OrderByDescending(x => x.CreatedAt).Take(50).Select(x => x.Id).ToArray();

            GameMatch FinishedMatch(DateTimeOffset created) => new()
            {
                Id = Guid.NewGuid(), RulesetId = rulesetId, Mode = "ranked", Status = "completed",
                Result = "red_win", EndReason = "resign", CreatedAt = created,
                StartedAt = created, EndedAt = created.AddSeconds(1), SettledAt = created.AddSeconds(2)
            };
        }

        var response = await admin.GetAsync(path);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var detail = (await response.Content.ReadFromJsonAsync<AdminPlayerDetailDto>(Json))!;
        Assert.Equal(expected, detail.Matches.Select(x => x.MatchId));
        Assert.Equal(HttpStatusCode.NotFound, (await admin.GetAsync($"/api/v1/admin/players/{Guid.NewGuid()}")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await target.GetAsync(path)).StatusCode);
    }

    private string targetEmail = string.Empty;
    private string targetPassword = string.Empty;

    [Fact]
    // Admin_hero_setup_points_follows_db_rule_non_general_requires_one: Chặn regression lỗi 500 khi tạo hero lớp khác GENERAL với setupPoints = 0.
    public async Task Admin_hero_setup_points_follows_db_rule_non_general_requires_one()
    {
        var admin = await AdminClient();

        var invalid = await admin.PostAsJsonAsync("/api/v1/admin/heroes",
            new AdminHeroUpsertRequest(null, "Regres Setup 0", "ADVISOR", 0, "0", true, false, false, null, null, null, "regression"), Json);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, invalid.StatusCode);
        Assert.Contains("INVALID_SETUP_POINTS", await invalid.Content.ReadAsStringAsync());

        var valid = await admin.PostAsJsonAsync("/api/v1/admin/heroes",
            new AdminHeroUpsertRequest(null, "Regres Setup 1", "ADVISOR", 1, "0", false, false, false, null, null, null, "regression",
                (await admin.GetFromJsonAsync<AdminHeroOptionsDto>("/api/v1/admin/hero-options", Json))!.Characters[0].Id), Json);
        Assert.Equal(HttpStatusCode.OK, valid.StatusCode);
        var created = await valid.Content.ReadFromJsonAsync<AdminHeroDto>(Json);
        Assert.Equal(1, created!.SetupPoints);

        // GENERAL được phép có 0 điểm setup.
        var general = await admin.PostAsJsonAsync("/api/v1/admin/heroes",
            new AdminHeroUpsertRequest(null, "Regres General 0", "GENERAL", 0, "0", false, false, false, null, null, null, "regression",
                (await admin.GetFromJsonAsync<AdminHeroOptionsDto>("/api/v1/admin/hero-options", Json))!.Characters[0].Id), Json);
        Assert.Equal(HttpStatusCode.OK, general.StatusCode);
    }

    // Register: Tạo tài khoản người chơi và gắn bearer token; nhớ email/mật khẩu để kiểm tra ban.
    private async Task<HttpClient> Register(string? email = null)
    {
        var client = _factory.CreateClient();
        targetEmail = email ?? $"adminmod-{Guid.NewGuid():N}@hero.local";
        targetPassword = $"A1!{Guid.NewGuid():N}";
        var response = await client.PostAsJsonAsync("/api/v1/auth/register", new { email = targetEmail, password = targetPassword });
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var login = await (await client.PostAsJsonAsync("/api/v1/auth/login?useCookies=false",
            new { email = targetEmail, password = targetPassword })).Content.ReadFromJsonAsync<TokenResponse>(Json);
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", login!.AccessToken);
        return client;
    }

    // AdminClient: Đăng nhập tài khoản admin development của fixture.
    private async Task<HttpClient> AdminClient()
    {
        var client = _factory.CreateClient();
        var password = $"A1!{Guid.NewGuid():N}";
        var register = await client.PostAsJsonAsync("/api/v1/auth/register",
            new { email = _factory.DevelopmentAdminEmail, password });
        if (register.StatusCode == HttpStatusCode.BadRequest)
        {
            // Tài khoản admin đã tồn tại từ test trước: đặt lại mật khẩu rồi đăng nhập.
            await using var scope = _factory.Services.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var account = await db.Users.SingleAsync(x => x.NormalizedEmail == _factory.DevelopmentAdminEmail.ToUpperInvariant());
            var hasher = new Microsoft.AspNetCore.Identity.PasswordHasher<User>();
            account.PasswordHash = hasher.HashPassword(account, password);
            account.SecurityStamp = Guid.NewGuid().ToString("N");
            await db.SaveChangesAsync();
        }
        var login = await (await client.PostAsJsonAsync("/api/v1/auth/login?useCookies=false",
            new { email = _factory.DevelopmentAdminEmail, password })).Content.ReadFromJsonAsync<TokenResponse>(Json);
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", login!.AccessToken);
        return client;
    }

    // Login: Đăng nhập bằng email/mật khẩu cho tài khoản đã tạo.
    private async Task<HttpClient> Login(string email, string password)
    {
        var client = _factory.CreateClient();
        var response = await client.PostAsJsonAsync("/api/v1/auth/login?useCookies=false", new { email, password });
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var login = await response.Content.ReadFromJsonAsync<TokenResponse>(Json);
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", login!.AccessToken);
        return client;
    }

    // Redeem: POST quy đổi gift code.
    private static Task<HttpResponseMessage> Redeem(HttpClient client, string code) =>
        client.PostAsJsonAsync("/api/v1/gift-codes/redeem", new RedeemGiftCodeRequest(code), Json);

    private sealed record TokenResponse(string TokenType, string AccessToken, long ExpiresIn, string RefreshToken);
}
