using System.Net;
using System.Net.Http.Json;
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
        purchase.Headers.Add("Idempotency-Key", Guid.NewGuid().ToString());
        var bought = await player.SendAsync(purchase);
        bought.EnsureSuccessStatusCode();
        var receipt = await bought.Content.ReadFromJsonAsync<System.Text.Json.JsonElement>(Json);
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
