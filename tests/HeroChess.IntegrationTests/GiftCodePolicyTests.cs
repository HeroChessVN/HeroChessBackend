using System.Net;
using System.Net.Http.Json;
using HeroChess.Api.Data;
using HeroChess.Contracts;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace HeroChess.IntegrationTests;

public sealed partial class AdminModuleTests
{
    [Fact]
    public async Task Gift_bundle_grants_only_unowned_heroes_and_coins_and_preserves_empty_claims()
    {
        var admin = await AdminClient();
        var a = await Register($"gift-ba-{Guid.NewGuid():N}@hero.local");
        var b = await Register($"gift-bb-{Guid.NewGuid():N}@hero.local");
        var am = (await a.GetFromJsonAsync<MeDto>("/api/v1/me", Json))!;
        var bm = (await b.GetFromJsonAsync<MeDto>("/api/v1/me", Json))!;
        Guid[] heroIds;
        await using (var scope = _factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            heroIds = await db.Heroes.Where(h => h.IsEnabled && !h.IsTestFixture && !h.Code.StartsWith("dev-") &&
                !db.PlayerHeroes.Any(o => (o.PlayerId == am.PlayerId || o.PlayerId == bm.PlayerId) && o.HeroId == h.Id))
                .OrderBy(h => h.Id).Select(h => h.Id).Take(2).ToArrayAsync();
            Assert.Equal(2, heroIds.Length);
            db.PlayerHeroes.Add(new PlayerHero { PlayerId = am.PlayerId!.Value, HeroId = heroIds[0], AcquiredVia = "admin", AcquiredAt = DateTimeOffset.UtcNow });
            await db.SaveChangesAsync();
        }
        var request = new AdminGiftCodeUpsertRequest(null, "bundle", 1, null, null, null, null, null, 1, true,
            "bundle test", CoinAmount: 200, RewardHeroIds: [heroIds[0], heroIds[1], heroIds[0]]);
        var response = await admin.PostAsJsonAsync("/api/v1/admin/gift-codes", request, Json);
        response.EnsureSuccessStatusCode();
        var gift = (await response.Content.ReadFromJsonAsync<AdminGiftCodeDto>(Json))!;
        Assert.Equal(2, gift.Rewards!.Heroes.Count);
        var claim = await Redeem(a, gift.Code); claim.EnsureSuccessStatusCode();
        var receipt = (await claim.Content.ReadFromJsonAsync<RedeemGiftCodeDto>(Json))!;
        Assert.Equal(200, receipt.Rewards!.CoinAmount);
        Assert.Equal(heroIds[1], Assert.Single(receipt.Rewards.Heroes).HeroId);
        Assert.Equal(heroIds[0], Assert.Single(receipt.Rewards.SkippedHeroIds!));
        Assert.Equal(long.Parse(am.CoinBalance!) + 200, long.Parse(receipt.CoinBalance!));
        var history = (await admin.GetFromJsonAsync<AdminGiftCodeRedemptionPageDto>($"/api/v1/admin/gift-codes/{gift.Id}/redemptions", Json))!;
        Assert.Equal(heroIds[1], Assert.Single(Assert.Single(history.Items).Rewards!.Heroes).HeroId);
        Assert.Equal(HttpStatusCode.Conflict, (await Redeem(a, gift.Code)).StatusCode);

        response = await admin.PostAsJsonAsync("/api/v1/admin/gift-codes", request with { CoinAmount = 0, UsageMode = "single_use" }, Json);
        response.EnsureSuccessStatusCode();
        var once = (await response.Content.ReadFromJsonAsync<AdminGiftCodeDto>(Json))!;
        var empty = await Redeem(a, once.Code);
        Assert.Equal(HttpStatusCode.Conflict, empty.StatusCode);
        Assert.Contains("NO_REWARDS_AVAILABLE", await empty.Content.ReadAsStringAsync());
        Assert.Equal(0, (await admin.GetFromJsonAsync<AdminGiftCodeDto>($"/api/v1/admin/gift-codes/{once.Id}", Json))!.RedemptionCount);
        claim = await Redeem(b, once.Code); claim.EnsureSuccessStatusCode();
        Assert.Equal(2, (await claim.Content.ReadFromJsonAsync<RedeemGiftCodeDto>(Json))!.Rewards!.Heroes.Count);
        Assert.Equal(bm.CoinBalance, (await b.GetFromJsonAsync<MeDto>("/api/v1/me", Json))!.CoinBalance);
        response = await admin.PostAsJsonAsync("/api/v1/admin/gift-codes", request with { CoinAmount = 0, RewardHeroIds = [] }, Json);
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);

        // A wallet overflow must roll back hero grants and leave the code unused.
        var c = await Register($"gift-bc-{Guid.NewGuid():N}@hero.local");
        var cm = (await c.GetFromJsonAsync<MeDto>("/api/v1/me", Json))!;
        await using (var scope = _factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var wallet = await db.Wallets.SingleAsync(w => w.PlayerId == cm.PlayerId);
            wallet.Balance = long.MaxValue; await db.SaveChangesAsync();
        }
        try
        {
            Assert.Equal(HttpStatusCode.UnprocessableEntity, (await Redeem(c, gift.Code)).StatusCode);
            await using var scope = _factory.Services.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            Assert.False(await db.PlayerHeroes.AnyAsync(h => h.PlayerId == cm.PlayerId && heroIds.Contains(h.HeroId)));
            Assert.False(await db.GiftCodeRedemptions.AnyAsync(r => r.PlayerId == cm.PlayerId && r.GiftCodeId == gift.Id));
        }
        finally
        {
            await using var scope = _factory.Services.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var wallet = await db.Wallets.SingleAsync(w => w.PlayerId == cm.PlayerId);
            wallet.Balance = long.Parse(cm.CoinBalance!);
            await db.SaveChangesAsync();
        }
    }

    [Fact]
    public async Task Gift_code_audience_unlimited_per_player_and_single_use_are_atomic()
    {
        var admin = await AdminClient();
        var a = await Register($"gift-a-{Guid.NewGuid():N}@hero.local");
        var b = await Register($"gift-b-{Guid.NewGuid():N}@hero.local");
        var outsider = await Register($"gift-x-{Guid.NewGuid():N}@hero.local");
        var am = (await a.GetFromJsonAsync<MeDto>("/api/v1/me", Json))!;
        var bm = (await b.GetFromJsonAsync<MeDto>("/api/v1/me", Json))!;
        var req = new AdminGiftCodeUpsertRequest($"GIFT{Guid.NewGuid():N}", "coin", 200, null, null, null, null,
            null, 1, true, "policy test", "selected", "per_player", [am.PlayerId!.Value, bm.PlayerId!.Value]);
        var response = await admin.PostAsJsonAsync("/api/v1/admin/gift-codes", req, Json);
        response.EnsureSuccessStatusCode();
        var gift = (await response.Content.ReadFromJsonAsync<AdminGiftCodeDto>(Json))!;
        Assert.Null(gift.MaxRedemptions); Assert.Null(gift.ExpiresAt); Assert.Equal(2, gift.Recipients!.Count);
        Assert.Equal(HttpStatusCode.Forbidden, (await Redeem(outsider, gift.Code)).StatusCode);
        var same = await Task.WhenAll(Redeem(a, "  " + gift.Code.ToLowerInvariant() + "  "), Redeem(a, gift.Code));
        Assert.Single(same, r => r.StatusCode == HttpStatusCode.OK);
        Assert.Single(same, r => r.StatusCode == HttpStatusCode.Conflict);
        (await Redeem(b, gift.Code)).EnsureSuccessStatusCode();
        Assert.Equal(long.Parse(am.CoinBalance!) + 200, long.Parse((await a.GetFromJsonAsync<MeDto>("/api/v1/me", Json))!.CoinBalance!));
        var picker = (await admin.GetFromJsonAsync<GiftCodePlayerPageDto>($"/api/v1/admin/gift-codes/players?query={am.Uid}&sort=uid&limit=1", Json))!;
        Assert.Equal(am.PlayerId, Assert.Single(picker.Items).PlayerId);
        Assert.Equal(am.Uid, picker.Items[0].Uid);
        var sharedName = "Gift picker " + Guid.NewGuid().ToString("N");
        (await a.PatchAsJsonAsync("/api/v1/me", new UpdateProfileRequest(DisplayName: sharedName), Json)).EnsureSuccessStatusCode();
        (await b.PatchAsJsonAsync("/api/v1/me", new UpdateProfileRequest(DisplayName: sharedName), Json)).EnsureSuccessStatusCode();
        var firstPage = (await admin.GetFromJsonAsync<GiftCodePlayerPageDto>($"/api/v1/admin/gift-codes/players?query={Uri.EscapeDataString(sharedName)}&sort=name&limit=1", Json))!;
        Assert.Equal(2, firstPage.Total); Assert.NotNull(firstPage.NextCursor);
        var secondPage = (await admin.GetFromJsonAsync<GiftCodePlayerPageDto>($"/api/v1/admin/gift-codes/players?query={Uri.EscapeDataString(sharedName)}&sort=name&limit=1&cursor={Uri.EscapeDataString(firstPage.NextCursor!)}", Json))!;
        Assert.Equal(2, secondPage.Total); Assert.Null(secondPage.NextCursor);
        Assert.NotEqual(Assert.Single(firstPage.Items).PlayerId, Assert.Single(secondPage.Items).PlayerId);
        var duplicate = await admin.PostAsJsonAsync("/api/v1/admin/gift-codes", req with { Code = gift.Code.ToLowerInvariant() }, Json);
        Assert.Equal(HttpStatusCode.Conflict, duplicate.StatusCode);

        response = await admin.PostAsJsonAsync("/api/v1/admin/gift-codes", req with {
            Code = null, Audience = "all", PlayerIds = null, UsageMode = "single_use" }, Json);
        response.EnsureSuccessStatusCode();
        var once = (await response.Content.ReadFromJsonAsync<AdminGiftCodeDto>(Json))!;
        Assert.Equal(1, once.MaxRedemptions);
        var race = await Task.WhenAll(Redeem(a, once.Code), Redeem(b, once.Code));
        Assert.Single(race, r => r.StatusCode == HttpStatusCode.OK);
        Assert.Single(race, r => r.StatusCode == HttpStatusCode.Conflict);
        var bad = await admin.PatchAsJsonAsync($"/api/v1/admin/gift-codes/{once.Id}",
            new AdminGiftCodeUpdateRequest(null, null, 2, null, "cannot reopen single-use"), Json);
        Assert.Equal(HttpStatusCode.BadRequest, bad.StatusCode);

        var timedReq = req with { Code = null, Audience = "all", PlayerIds = null, MaxRedemptions = 5, ExpiresAt = DateTimeOffset.UtcNow.AddHours(1) };
        response = await admin.PostAsJsonAsync("/api/v1/admin/gift-codes", timedReq, Json);
        response.EnsureSuccessStatusCode();
        var timed = (await response.Content.ReadFromJsonAsync<AdminGiftCodeDto>(Json))!;
        response = await admin.PatchAsJsonAsync($"/api/v1/admin/gift-codes/{timed.Id}",
            new AdminGiftCodeUpdateRequest(null, null, null, 1, "remove optional limits", true, true), Json);
        response.EnsureSuccessStatusCode();
        var cleared = (await response.Content.ReadFromJsonAsync<AdminGiftCodeDto>(Json))!;
        Assert.Null(cleared.ExpiresAt); Assert.Null(cleared.MaxRedemptions);
    }

    [Fact]
    public async Task Gift_hero_already_owned_does_not_consume_single_use_code()
    {
        var admin = await AdminClient();
        var a = await Register($"gift-ha-{Guid.NewGuid():N}@hero.local");
        var b = await Register($"gift-hb-{Guid.NewGuid():N}@hero.local");
        var am = (await a.GetFromJsonAsync<MeDto>("/api/v1/me", Json))!;
        var bm = (await b.GetFromJsonAsync<MeDto>("/api/v1/me", Json))!;
        Guid heroId;
        await using (var scope = _factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            heroId = await db.Heroes.Where(h => h.IsEnabled && !h.IsTestFixture && !h.Code.StartsWith("dev-") &&
                !db.PlayerHeroes.Any(o => (o.PlayerId == am.PlayerId || o.PlayerId == bm.PlayerId) && o.HeroId == h.Id)).Select(h => h.Id).FirstAsync();
            db.PlayerHeroes.Add(new PlayerHero { PlayerId = am.PlayerId!.Value, HeroId = heroId, AcquiredVia = "admin", AcquiredAt = DateTimeOffset.UtcNow });
            await db.SaveChangesAsync();
        }
        var request = new AdminGiftCodeUpsertRequest(null, "hero", 1, heroId, null, null, null, null, 1, true, "hero test", "all", "single_use");
        var response = await admin.PostAsJsonAsync("/api/v1/admin/gift-codes", request, Json);
        response.EnsureSuccessStatusCode();
        var gift = (await response.Content.ReadFromJsonAsync<AdminGiftCodeDto>(Json))!;
        Assert.Equal(HttpStatusCode.Conflict, (await Redeem(a, gift.Code)).StatusCode);
        Assert.Equal(0, (await admin.GetFromJsonAsync<AdminGiftCodeDto>($"/api/v1/admin/gift-codes/{gift.Id}", Json))!.RedemptionCount);
        var redeemed = await Redeem(b, gift.Code);
        redeemed.EnsureSuccessStatusCode();
        var receipt = (await redeemed.Content.ReadFromJsonAsync<RedeemGiftCodeDto>(Json))!;
        Assert.Equal(heroId, receipt.HeroId); Assert.Equal(bm.CoinBalance, receipt.CoinBalance);
        var invalid = await admin.PostAsJsonAsync("/api/v1/admin/gift-codes", request with { RewardQuantity = 2 }, Json);
        Assert.Equal(HttpStatusCode.BadRequest, invalid.StatusCode);
        invalid = await admin.PostAsJsonAsync("/api/v1/admin/gift-codes", request with { Audience = "selected", PlayerIds = [] }, Json);
        Assert.Equal(HttpStatusCode.BadRequest, invalid.StatusCode);
    }
}
