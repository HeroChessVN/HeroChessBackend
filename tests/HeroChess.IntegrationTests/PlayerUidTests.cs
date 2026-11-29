using HeroChess.Api.Data;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using System.Text.Json;
using HeroChess.Contracts;
using Microsoft.EntityFrameworkCore.Metadata;
using Xunit;

namespace HeroChess.IntegrationTests;

public sealed class PlayerUidContractTests
{
    [Fact]
    public void Uid_is_server_generated_read_only_and_serialized_as_a_string()
    {
        using var db = new AppDbContext(new DbContextOptionsBuilder<AppDbContext>()
            .UseNpgsql("Host=localhost;Database=unused").Options);
        var property = db.Model.FindEntityType(typeof(User))!.FindProperty(nameof(User.Uid))!;
        Assert.Equal(ValueGenerated.OnAdd, property.ValueGenerated);
        Assert.Equal(PropertySaveBehavior.Ignore, property.GetAfterSaveBehavior());
        Assert.Contains(db.Model.FindEntityType(typeof(User))!.GetIndexes(),
            index => index.IsUnique && index.Properties.Contains(property));
        var dto = new PlayerProfileDto(Guid.NewGuid(), "Player", 1000, null, null, null, "K7M2X9A4P6Q8");
        var json = JsonSerializer.SerializeToElement(dto, new JsonSerializerOptions(JsonSerializerDefaults.Web));
        Assert.Equal(JsonValueKind.String, json.GetProperty("uid").ValueKind);
        Assert.Equal("K7M2X9A4P6Q8", json.GetProperty("uid").GetString());
    }
}

public sealed partial class UserMigrationTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Public_uid_backfills_preserves_ids_and_is_generated_for_new_accounts(bool legacyNumericUid)
    {
        await WithLegacyDatabase(async (connection, connectionString) =>
        {
            await SqlFile(connection, "06_user_inheritance.sql");
            await SqlFile(connection, "11_email_confirmation.sql");
            await SqlFile(connection, "22_player_description.sql");
            var id = Guid.NewGuid();
            await using (var seed = new NpgsqlCommand("INSERT INTO hero_chess.user_account(id,display_name,role,is_guest) VALUES (@id,'Existing','player',false)", connection))
            {
                seed.Parameters.AddWithValue("id", id);
                await seed.ExecuteNonQueryAsync();
            }
            if (legacyNumericUid)
            {
                await using var legacy = new NpgsqlCommand("ALTER TABLE hero_chess.user_account ADD COLUMN uid bigint GENERATED ALWAYS AS IDENTITY (START WITH 10000001); CREATE UNIQUE INDEX uq_user_account_uid ON hero_chess.user_account(uid)", connection);
                await legacy.ExecuteNonQueryAsync();
            }
            await SqlFile(connection, "26_player_uid.sql");
            await using var db = new AppDbContext(new DbContextOptionsBuilder<AppDbContext>().UseNpgsql(connectionString).Options);
            var existing = await db.Players.SingleAsync(x => x.Id == id);
            Assert.Matches("^[A-Z0-9]{12}$", existing.Uid);
            var uid = existing.Uid;
            await SqlFile(connection, "26_player_uid.sql");
            await db.Entry(existing).ReloadAsync();
            Assert.Equal(uid, existing.Uid);
            var added = new Player { DisplayName = "New" };
            db.Players.Add(added);
            await db.SaveChangesAsync();
            Assert.Matches("^[A-Z0-9]{12}$", added.Uid);
            Assert.NotEqual(uid, added.Uid);
            existing.DisplayName = "Renamed";
            db.Users.Update(existing);
            await db.SaveChangesAsync();
            await db.Entry(existing).ReloadAsync();
            Assert.Equal(uid, existing.Uid);
            Assert.Equal(id, existing.Id);
            await using var mutate = new NpgsqlCommand("UPDATE hero_chess.user_account SET uid='AAAAAAAAAAAA' WHERE id=@id", connection);
            mutate.Parameters.AddWithValue("id", id);
            Assert.Equal("P0001", (await Assert.ThrowsAsync<PostgresException>(() => mutate.ExecuteNonQueryAsync())).SqlState);

            var generated = await Task.WhenAll(Enumerable.Range(0, 24).Select(async i =>
            {
                await using var context = new AppDbContext(new DbContextOptionsBuilder<AppDbContext>().UseNpgsql(connectionString).Options);
                var player = new Player { DisplayName = "Concurrent " + i };
                context.Players.Add(player);
                await context.SaveChangesAsync();
                Assert.Matches("^[A-Z0-9]{12}$", player.Uid);
                return player.Uid;
            }));
            Assert.Equal(24, generated.Distinct().Count());
            Assert.DoesNotContain(uid, generated);
            Assert.DoesNotContain(added.Uid, generated);
        });
    }
}
