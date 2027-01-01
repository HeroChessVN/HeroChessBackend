using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using HeroChess.Api.Data;
using HeroChess.Contracts;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace HeroChess.IntegrationTests;

public sealed partial class ShopAdminTests
{
    [Theory]
    [InlineData("board")]
    [InlineData("piece")]
    public async Task Cosmetic_purchase_checks_confirmed_price_before_debit_and_preserves_retries(string kind)
    {
        await using var factory = new HeroChessFactory();
        var shop = new ShopAdminTests(factory);
        using var player = await shop.Register();
        using var admin = await shop.Register(factory.DevelopmentAdminEmail);
        var me = (await player.GetFromJsonAsync<MeDto>("/api/v1/me", Json))!;
        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        async Task<JsonElement> Offer() =>
            (await player.GetFromJsonAsync<JsonElement>($"/api/v1/{kind}-cosmetics", Json))
                .GetProperty("items").EnumerateArray().Single(x => x.GetProperty("code").GetString() == "son-mai");
        var original = await Offer();
        var id = original.GetProperty("id").GetGuid();
        async Task SetPrice(string price) => (await admin.PatchAsJsonAsync($"/api/v1/admin/{kind}-cosmetics/{id}/price",
            new UpdatePriceRequest(price, "price change during checkout"), Json)).EnsureSuccessStatusCode();
        async Task<HttpResponseMessage> Buy(string? price, Guid key)
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, $"/api/v1/shop/{kind}-cosmetics/{id}/purchase");
            request.Headers.Add("Idempotency-Key", key.ToString());
            if (price != null) request.Content = JsonContent.Create(new { expectedCoinPrice = price });
            return await player.SendAsync(request);
        }
        var ledger = db.CoinTransactions.Where(x => x.PlayerId == me.PlayerId &&
            (x.BoardCosmeticId == id || x.PieceCosmeticId == id));
        try
        {
            await SetPrice("500");
            var confirmed = (await Offer()).GetProperty("coinPrice").GetString();
            Assert.Equal("500", confirmed);
            foreach (var price in new[] { "800", "300", "1200", "0", "800" })
            {
                await SetPrice(price);
                var response = await Buy(confirmed, Guid.NewGuid());
                var error = await response.Content.ReadFromJsonAsync<JsonElement>();
                Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
                Assert.Equal("COSMETIC_PRICE_CHANGED", error.GetProperty("code").GetString());
                Assert.Equal(price, error.GetProperty("details").GetProperty("price").GetString());
                confirmed = price;
            }
            foreach (var invalid in new string?[] { null, "-1", "1.5", "9223372036854775808" })
                Assert.Equal(HttpStatusCode.BadRequest, (await Buy(invalid, Guid.NewGuid())).StatusCode);
            Assert.Equal(me.CoinBalance, (await player.GetFromJsonAsync<MeDto>("/api/v1/me", Json))!.CoinBalance);
            Assert.False((await Offer()).GetProperty("isOwned").GetBoolean());
            Assert.False(await ledger.AnyAsync());

            var key = Guid.NewGuid();
            var bought = await Buy(confirmed, key);
            bought.EnsureSuccessStatusCode();
            await SetPrice("900");
            var retry = await Buy(confirmed, key);
            retry.EnsureSuccessStatusCode();
            Assert.Equal(await bought.Content.ReadAsStringAsync(), await retry.Content.ReadAsStringAsync());
            Assert.Equal("200", (await player.GetFromJsonAsync<MeDto>("/api/v1/me", Json))!.CoinBalance);
            Assert.True((await Offer()).GetProperty("isOwned").GetBoolean());
            Assert.Equal(-800, (await ledger.SingleAsync()).Amount);
        }
        finally { await SetPrice(original.GetProperty("coinPrice").GetString()!); }
    }

    [Theory]
    [InlineData("board")]
    [InlineData("piece")]
    public async Task Admin_cosmetic_prices_validate_audit_and_apply_to_purchases(string kind)
    {
        var player = await Register();
        // A separate admin factory avoids re-registering an existing fixture admin account.
        await using var adminFactory = new HeroChessFactory();
        var admin = await new ShopAdminTests(adminFactory).Register(adminFactory.DevelopmentAdminEmail);
        const string catalogUrl = "/api/v1/admin/shop/cosmetics";
        Assert.Equal(HttpStatusCode.Forbidden, (await player.GetAsync(catalogUrl)).StatusCode);
        var items = (await admin.GetFromJsonAsync<AdminShopCosmeticDto[]>(catalogUrl, Json))!;
        Assert.Contains(items, x => x.Kind == "board");
        Assert.Contains(items, x => x.Kind == "piece");

        await using var scope = _factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var id = Guid.NewGuid();
        var code = $"test-price-{id:N}";
        if (kind == "board") db.BoardCosmetics.Add(new() { Id = id, Code = code, Name = code, CoinPrice = 123, IsEnabled = true });
        else db.PieceCosmetics.Add(new() { Id = id, Code = code, Name = code, CoinPrice = 123, IsEnabled = true });
        await db.SaveChangesAsync();
        var priceUrl = $"/api/v1/admin/{kind}-cosmetics/{id}/price";
        var entityType = $"{kind}_cosmetic";
        var request = new UpdatePriceRequest("321", "  Review shop price  ");
        Assert.Equal(HttpStatusCode.Forbidden, (await player.PatchAsJsonAsync(priceUrl, request, Json)).StatusCode);
        foreach (var invalid in new[] { "-1", "1.5", "1e3", "9223372036854775808", "" })
            Assert.Equal(HttpStatusCode.BadRequest, (await admin.PatchAsJsonAsync(priceUrl, new UpdatePriceRequest(invalid, "test"), Json)).StatusCode);
        foreach (var reason in new[] { "", new string('x', 501) })
            Assert.Equal(HttpStatusCode.BadRequest, (await admin.PatchAsJsonAsync(priceUrl, new UpdatePriceRequest("321", reason), Json)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await admin.PatchAsJsonAsync($"/api/v1/admin/{kind}-cosmetics/{Guid.NewGuid()}/price", request, Json)).StatusCode);
        Assert.False(await db.AdminAuditLogs.AnyAsync(x => x.EntityType == entityType && x.EntityId == id.ToString()));

        (await admin.PatchAsJsonAsync(priceUrl, request, Json)).EnsureSuccessStatusCode();
        items = (await admin.GetFromJsonAsync<AdminShopCosmeticDto[]>(catalogUrl, Json))!;
        Assert.Equal("321", items.Single(x => x.Id == id && x.Kind == kind).CoinPrice);
        var audit = await db.AdminAuditLogs.AsNoTracking().SingleAsync(x => x.EntityType == entityType && x.EntityId == id.ToString());
        Assert.Equal("price.update", audit.Action);
        Assert.Equal("123", audit.BeforeData!.RootElement.GetProperty("coinPrice").GetString());
        Assert.Equal("321", audit.AfterData!.RootElement.GetProperty("coinPrice").GetString());
        Assert.Equal("Review shop price", audit.Reason);
        var adminProfile = (await admin.GetFromJsonAsync<MeDto>("/api/v1/me", Json))!;
        Assert.Equal(adminProfile.UserId, audit.ActorUserId);

        using var purchase = new HttpRequestMessage(HttpMethod.Post, $"/api/v1/shop/{kind}-cosmetics/{id}/purchase");
        purchase.Content = JsonContent.Create(new { expectedCoinPrice = "321" });
        purchase.Headers.Add("Idempotency-Key", Guid.NewGuid().ToString());
        var bought = await player.SendAsync(purchase);
        bought.EnsureSuccessStatusCode();
        var receipt = await bought.Content.ReadFromJsonAsync<JsonElement>(Json);
        Assert.Equal("321", receipt.GetProperty("charged").GetString());
        Assert.Equal("679", receipt.GetProperty("coinBalance").GetString());
        (await admin.PatchAsJsonAsync(priceUrl, new UpdatePriceRequest("0", "Free promotion"), Json)).EnsureSuccessStatusCode();

        var defaultItem = items.Single(x => x.Kind == kind && x.Code == "mac-dinh");
        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await admin.PatchAsJsonAsync(
            $"/api/v1/admin/{kind}-cosmetics/{defaultItem.Id}/price", request, Json)).StatusCode);
        items = (await admin.GetFromJsonAsync<AdminShopCosmeticDto[]>(catalogUrl, Json))!;
        Assert.Equal("0", items.Single(x => x.Id == defaultItem.Id && x.Kind == kind).CoinPrice);

        // The admin catalog must also include disabled cosmetics, unlike the player catalog.
        if (kind == "board") (await db.BoardCosmetics.SingleAsync(x => x.Id == id)).IsEnabled = false;
        else (await db.PieceCosmetics.SingleAsync(x => x.Id == id)).IsEnabled = false;
        await db.SaveChangesAsync();
        items = (await admin.GetFromJsonAsync<AdminShopCosmeticDto[]>(catalogUrl, Json))!;
        Assert.False(items.Single(x => x.Id == id && x.Kind == kind).IsEnabled);

        var permissions = await db.AdminPermissions.SingleOrDefaultAsync(x => x.AdminUserId == adminProfile.UserId);
        if (permissions is null)
        {
            permissions = new AdminPermission { AdminUserId = adminProfile.UserId };
            db.AdminPermissions.Add(permissions);
        }
        permissions.Permissions = ["read"];
        permissions.UpdatedAt = DateTimeOffset.UtcNow;
        await db.SaveChangesAsync();
        Assert.Equal(HttpStatusCode.Forbidden, (await admin.GetAsync(catalogUrl)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await admin.PatchAsJsonAsync(priceUrl, request, Json)).StatusCode);
        permissions.Permissions = ["shop"];
        await db.SaveChangesAsync();
        Assert.Equal(HttpStatusCode.OK, (await admin.GetAsync(catalogUrl)).StatusCode);
        (await admin.PatchAsJsonAsync(priceUrl, new UpdatePriceRequest("0", "Shop permission confirmed"), Json)).EnsureSuccessStatusCode();
    }
}
