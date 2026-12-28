using HeroChess.Api.Data;
using HeroChess.Api.Services;
using HeroChess.Api.Infrastructure;
using HeroChess.Contracts;
using Microsoft.Extensions.Options;
using HeroChess.Rules.Skills;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata;
using Npgsql;
using Xunit;

namespace HeroChess.IntegrationTests;

public sealed partial class UserMigrationTests
{
    [Fact]
    public async Task DraftUpgradesLamSonWithoutImportingOrRewritingPublishedSkills()
    {
        await WithLegacyDatabase(async (connection, connectionString) =>
        {
            await Execute(connection, "DROP SCHEMA hero_chess CASCADE; DROP SCHEMA identity CASCADE");
            await SqlFile(connection, "00_install_fresh_database.sql");
            await using var db = new AppDbContext(new DbContextOptionsBuilder<AppDbContext>().UseNpgsql(connectionString).Options);
            var old = await ReleaseBalance.CaptureAsync(db, default);
            var lam = old.Skills.Single(s => s.ImplementationKey == FactionSkillHandler.Forecast);
            lam.Parameters = GameJson.Document(new { });
            lam.MaxUses = null;
            lam.CooldownTurns = 15;
            var other = old.Skills.First(s => s.Id != lam.Id);
            other.Description = "Frozen description";
            var release = new GameRelease { Id = Guid.NewGuid(), RulesetId = (await db.Rulesets.SingleAsync(r => r.IsActive)).Id,
                Version = "old-forecast", RuntimeConfig = GameJson.Document(new GameplayConfiguration()),
                ParameterPolicy = GameJson.Document(GameplayParameterDefaults.Create()), BalanceSnapshot = GameJson.Document(old),
                Status = "published", PublishedAt = DateTimeOffset.UtcNow, CreatedAt = DateTimeOffset.UtcNow };
            db.GameReleases.Add(release);
            await db.SaveChangesAsync();
            var service = new GameReleaseService(db, new AdminAuditWriter(db, TimeProvider.System), TimeProvider.System,
                new MatchConnectionHub(), new CommandSkillRegistry(Array.Empty<ICommandSkillHandler>()));
            var actor = Guid.NewGuid();
            await db.Database.ExecuteSqlInterpolatedAsync($"INSERT INTO hero_chess.user_account(id,display_name,is_guest) VALUES ({actor},'Release tester',false)");
            var draft = await service.CreateAsync(actor, new("support-test"), default);
            Assert.True(draft.LamSon is { SupportTurns: 5, CooldownTurns: 15, MaxUses: 3, Error: null });
            var copy = await service.BalanceAsync(draft.Release.Id, default);
            Assert.Equal(other.Description, copy.Skills.Single(s => s.Id == other.Id).Description);
            Assert.False((await service.BalanceAsync(release.Id, default)).Skills.Single(s => s.Id == lam.Id)
                .Parameters.RootElement.TryGetProperty("supportTurns", out _));
            var skill = copy.Skills.Single(s => s.Id == lam.Id);
            skill.Parameters = GameJson.Document(new { supportTurns = "5" });
            Assert.Contains("LAM_SON:supportTurns", GameReleaseService.ValidateBalance(copy, 2));
            skill.Parameters = GameJson.Document(new { supportTurns = 4 });
            skill.MaxUses = 11;
            Assert.Contains("LAM_SON:maxUses", GameReleaseService.ValidateBalance(copy, 2));
            skill.MaxUses = 2;
            skill.CooldownTurns = 4;
            Assert.Contains("LAM_SON:cooldownTurns", GameReleaseService.ValidateBalance(copy, 2));
        });
    }

    [Fact]
    public async Task PublishingReleaseIsAtomicBlocksLegacyMatchesAndPreservesOldBalance()
    {
        await WithLegacyDatabase(async (connection, connectionString) =>
        {
            await Execute(connection, "DROP SCHEMA hero_chess CASCADE; DROP SCHEMA identity CASCADE");
            await SqlFile(connection, "00_install_fresh_database.sql");
            // Seed dev biến Trần Bình Trọng thành Hero thử nghiệm. Giữ nguyên catalog phát hành.
            await Execute(connection, """
                INSERT INTO hero_chess.user_account(id,display_name,is_guest) VALUES
                    ('50000000-0000-4000-8000-000000000001','Existing player',false);
                INSERT INTO hero_chess.player_hero(player_id,hero_id,acquired_via)
                    SELECT '50000000-0000-4000-8000-000000000001',id,'purchase'
                    FROM hero_chess.hero WHERE code='le-lai-advisor';
                """);
            await using var db = new AppDbContext(new DbContextOptionsBuilder<AppDbContext>().UseNpgsql(connectionString).Options);
            var actor = Guid.Parse("50000000-0000-4000-8000-000000000001");
            var registry = new CommandSkillRegistry(new ICommandSkillHandler[] { new ThanhHandler(), new RaoHandler(), new KhienHandler(),
                new FactionSkillHandler(FactionSkillHandler.Trap), new FactionSkillHandler(FactionSkillHandler.Forecast), new FactionSkillHandler(FactionSkillHandler.Rally) });
            var service = new GameReleaseService(db, new AdminAuditWriter(db, TimeProvider.System), TimeProvider.System, new MatchConnectionHub(), registry);
            var draft = await service.CreateAsync(actor, new("publish-test"), default);
            draft = await service.UpdateAsync(actor, draft.Release.Id, new(draft.Revision, new(), GameplayParameterDefaults.Create(), "Army v3", "Test release", "2.0.0"), default);
            var preview = await service.BalanceAsync(draft.Release.Id, default);
            var rook = preview.Heroes.First(h => !h.IsTestFixture && h.ClassCode == "ROOK" && h.TraitId == null);
            var special = preview.Heroes.Where(h => h.Code is "ly-thuong-kiet-rook" or "pham-ngu-lao-rook").ToArray();
            Assert.Equal(2, special.Length);
            Assert.All(special, h => Assert.Equal(9, h.SetupPoints));
            Assert.Equal(8, rook.SetupPoints);
            Assert.Equal(7, await db.Heroes.Where(h => h.Id == rook.Id).Select(h => h.SetupPoints).SingleAsync());
            var draftHero = draft.Heroes.Single(h => h.Id == rook.Id);
            var missingReason = await Assert.ThrowsAsync<ApiException>(() => service.HeroSpAsync(actor, draft.Release.Id, draftHero.Id,
                new(draft.Revision, 8), default));
            Assert.Equal("REASON_REQUIRED", missingReason.Code);
            draft = await service.HeroSpAsync(actor, draft.Release.Id, draftHero.Id, new(draft.Revision, 8, "Confirm base rook price"), default);
            Assert.Equal(8, draft.Heroes.Single(h => h.Id == draftHero.Id).SetupPoints);
            var legacy = new GameMatch { Id = Guid.NewGuid(), Mode = "bot", RulesetId = await db.Rulesets.Where(x => x.IsActive).Select(x => x.Id).SingleAsync(), CreatedAt = DateTimeOffset.UtcNow };
            db.Matches.Add(legacy); await db.SaveChangesAsync();
            var blocked = await Assert.ThrowsAsync<ApiException>(() => service.PublishAsync(actor, draft.Release.Id, new(draft.Revision), default));
            Assert.Equal("CUTOVER_MATCHES_REMAIN", blocked.Code);
            db.ChangeTracker.Clear(); await db.Matches.Where(x => x.Id == legacy.Id).ExecuteDeleteAsync();
            var soldiers = db.Heroes.Where(h => h.Code == "linh-nha-tran-soldier");
            await soldiers.ExecuteUpdateAsync(s => s.SetProperty(h => h.IsStarter, false));
            var missing = await Assert.ThrowsAsync<ApiException>(() => service.PublishAsync(actor, draft.Release.Id, new(draft.Revision), default));
            Assert.Equal("INVALID_STARTER_ARMY", missing.Code);
            Assert.Equal(13, await db.Heroes.CountAsync(h => h.IsStarter && !h.IsTestFixture));
            db.ChangeTracker.Clear();
            await soldiers.ExecuteUpdateAsync(s => s.SetProperty(h => h.IsStarter, true));
            var published = await service.PublishAsync(actor, draft.Release.Id, new(draft.Revision), default);
            Assert.Equal(17, await db.Heroes.CountAsync(h => h.IsStarter && !h.IsTestFixture));
            Assert.Equal(17, await db.PlayerHeroes.CountAsync(h => h.PlayerId == actor));
            Assert.Single(await db.PlayerHeroes.Where(h => h.PlayerId == actor && h.AcquiredVia == "purchase").ToArrayAsync());
            Assert.Equal("published", published.Status);
            Assert.Equal(1, await db.Rulesets.CountAsync(x => x.IsActive));
            Assert.Equal(published.Release.RulesetId, await db.Rulesets.Where(x => x.IsActive).Select(x => x.Id).SingleAsync());
            Assert.Equal(published.Release.Id, (await service.CurrentAsync(default))!.Id);
            Assert.Equal(8, await db.Heroes.Where(h => h.Id == rook.Id).Select(h => h.SetupPoints).SingleAsync());
            Assert.Equal(8, await db.ChessClasses.Where(c => c.Code == "ROOK").Select(c => c.BaseSp).SingleAsync());
            foreach (var unit in special)
                Assert.Equal(9, await db.Heroes.Where(h => h.Id == unit.Id).Select(h => h.SetupPoints).SingleAsync());
            var frozen = await service.BalanceAsync(published.Release.Id, default);
            var hero = frozen.Heroes.First(x => x.IsEnabled && !x.IsTestFixture);
            var oldSp = hero.SetupPoints;
            await db.Heroes.Where(x => x.Id == hero.Id).ExecuteUpdateAsync(x => x.SetProperty(h => h.SetupPoints, (short)(oldSp + 1)));
            Assert.Equal(oldSp, (await service.BalanceAsync(published.Release.Id, default)).Heroes.Single(x => x.Id == hero.Id).SetupPoints);
            var immutable = await Assert.ThrowsAsync<ApiException>(() => service.HeroSpAsync(actor, published.Release.Id, hero.Id, new(published.Revision, oldSp), default));
            Assert.Equal("RELEASE_IMMUTABLE", immutable.Code);

            db.ChangeTracker.Clear();
            var second = await service.CreateAsync(actor, new("price-test"), default);
            Assert.True(second.LamSon is { SupportTurns: 5, CooldownTurns: 15, MaxUses: 3, Error: null });
            var oldBalance = await service.BalanceAsync(second.Release.Id, default);
            var lam = oldBalance.Skills.Single(s => s.ImplementationKey == FactionSkillHandler.Forecast);
            lam.Parameters = GameJson.Document(new { });
            lam.MaxUses = null;
            var snapshot = GameJson.Document(oldBalance);
            await db.GameReleases.Where(r => r.Id == second.Release.Id).ExecuteUpdateAsync(s => s.SetProperty(r => r.BalanceSnapshot, snapshot));
            db.ChangeTracker.Clear();
            var edit = new UpdateGameReleaseRequest(second.Revision, new(), GameplayParameterDefaults.Create(), "Price", "Review", "2.0.0");
            Assert.Equal("INVALID_LAM_SON", (await Assert.ThrowsAsync<ApiException>(() => service.UpdateAsync(actor, second.Release.Id, edit, default))).Code);
            db.ChangeTracker.Clear();
            Assert.Equal("RELEASE_NOT_READY", (await Assert.ThrowsAsync<ApiException>(() => service.PublishAsync(actor, second.Release.Id, new(second.Revision), default))).Code);
            db.ChangeTracker.Clear();
            second = await service.UpdateAsync(actor, second.Release.Id, edit with { UpgradeLamSon = true }, default);
            Assert.True(second.LamSon is { SupportTurns: 5, CooldownTurns: 15, MaxUses: 3, Error: null });
            Assert.Equal(oldBalance.Heroes.Select(h => (int)h.SetupPoints), second.Heroes.Select(h => h.SetupPoints));
            var conflict = await Assert.ThrowsAsync<ApiException>(() => service.PublishAsync(actor, second.Release.Id, new(second.Revision), default));
            Assert.Equal("SP_CATALOG_CHANGED", conflict.Code);
            Assert.Equal(oldSp + 1, await db.Heroes.Where(x => x.Id == hero.Id).Select(x => x.SetupPoints).SingleAsync());
            Assert.Equal(published.Release.Id, (await service.CurrentAsync(default))!.Id);
            db.ChangeTracker.Clear();
            second = await service.ImportCatalogAsync(actor, second.Release.Id, second.Revision, default);
            second = await service.HeroSpAsync(actor, second.Release.Id, special[0].Id, new(second.Revision, 8, "Override trait"), default);
            await service.PublishAsync(actor, second.Release.Id, new(second.Revision), default);
            Assert.Equal(8, await db.Heroes.Where(h => h.Id == special[0].Id).Select(h => h.SetupPoints).SingleAsync());
            var third = await service.CreateAsync(actor, new("price-copy"), default);
            third = await service.ImportCatalogAsync(actor, third.Release.Id, third.Revision, default);
            Assert.Equal(8, third.Heroes.Single(h => h.Id == special[0].Id).SetupPoints);
            Assert.Equal(9, (await service.BalanceAsync(published.Release.Id, default)).Heroes.Single(h => h.Id == special[0].Id).SetupPoints);
        });
    }

    [Theory]
    [InlineData(2)]
    [InlineData(3)]
    public async Task CopyPreservesOverBudgetLegacyArmyAsUnreadyDraft(int deployment)
    {
        await WithLegacyDatabase(async (connection, connectionString) =>
        {
            await Execute(connection, "DROP SCHEMA hero_chess CASCADE; DROP SCHEMA identity CASCADE");
            await SqlFile(connection, "00_install_fresh_database.sql");
            await SqlFile(connection, "03_seed_dev_only.sql");
            await using var db = new AppDbContext(new DbContextOptionsBuilder<AppDbContext>().UseNpgsql(connectionString).Options);
            var sourceId = Guid.Parse("80000000-0000-4000-8000-000000000001");
            var player = Guid.Parse("50000000-0000-4000-8000-000000000001");
            var balance = await ReleaseBalance.CaptureAsync(db, default);
            await db.Rulesets.ExecuteUpdateAsync(x => x.SetProperty(r => r.IsActive, false));
            var rules = new Ruleset { Id = Guid.NewGuid(), Code = "copy-test", Name = "Copy test", IsActive = true,
                Config = GameJson.Document(new { armyDeploymentVersion = deployment }),
                SetupBudget = 40, TurnSeconds = 90, ActionLimit = 150 };
            db.Rulesets.Add(rules);
            db.GameReleases.Add(new GameRelease { Id = Guid.NewGuid(), RulesetId = rules.Id, Version = "copy-test",
                RuntimeConfig = GameJson.Document(new GameplayConfiguration { SetupBudget = 40 }),
                ParameterPolicy = GameJson.Document(GameplayParameterDefaults.Create()), BalanceSnapshot = GameJson.Document(balance),
                Status = "published", PublishedAt = DateTimeOffset.UtcNow, CreatedAt = DateTimeOffset.UtcNow });
            await db.SaveChangesAsync();
            var service = new LineupService(db, new LineupValidator(db, Options.Create(new MatchRuntimeOptions())));
            var copy = await service.CopyToCurrentAsync(player, sourceId, default);
            Assert.True(copy.IsDraft); Assert.False(copy.IsValid); Assert.NotEqual(sourceId, copy.Id);
            Assert.Equal(16, copy.Entries.Count); Assert.Equal(3, copy.Skills.Count);
            Assert.Single(copy.ValidationErrors, e => e.Code == "SP_BUDGET_EXCEEDED");
            Assert.Equal(16, copy.Entries.Count(e => e.StartX != null));
            Assert.Equal(5, copy.Entries.Count(e => e.StartY == 3));
            Assert.False((await db.Lineups.SingleAsync(x => x.Id == sourceId)).IsDraft);
        });
    }

    [Fact]
    public async Task CopyMovesOnlyPlacedV2SoldiersAndPreservesOriginal()
    {
        await WithLegacyDatabase(async (connection, connectionString) =>
        {
            await Execute(connection, "DROP SCHEMA hero_chess CASCADE; DROP SCHEMA identity CASCADE");
            await SqlFile(connection, "00_install_fresh_database.sql");
            await SqlFile(connection, "03_seed_dev_only.sql");
            await using var db = new AppDbContext(new DbContextOptionsBuilder<AppDbContext>().UseNpgsql(connectionString).Options);
            var source = await db.Lineups.Include(x => x.Entries).SingleAsync(x => x.Id == Guid.Parse("80000000-0000-4000-8000-000000000001"));
            var old = await db.Rulesets.SingleAsync(x => x.Id == source.RulesetId);
            old.Config = GameJson.Document(new { armyDeploymentVersion = 2 });
            var effective = LineupValidator.CurrentConfig(old.Config.RootElement);
            Assert.Equal(3, effective.GetProperty("armyDeploymentVersion").GetInt32());
            Assert.Equal(2, old.Config.RootElement.GetProperty("armyDeploymentVersion").GetInt32());
            old.IsActive = false;
            source.IsDraft = true;
            await db.SaveChangesAsync();
            var entries = source.Entries.OrderBy(x => x.SlotNo).ToArray();
            var slots = await db.LineupSlots.ToDictionaryAsync(x => x.SlotNo);
            foreach (var e in entries)
            {
                e.StartX = slots[e.SlotNo].StartX;
                e.StartY = e.ClassCode == "SOLDIER" ? (short)2 : slots[e.SlotNo].StartY;
            }
            var unplaced = entries.Last(x => x.ClassCode == "SOLDIER");
            unplaced.StartX = unplaced.StartY = null;
            var rules = new Ruleset { Id = Guid.NewGuid(), Code = "four-rows", Name = "Four rows", IsActive = true,
                Config = GameJson.Document(new { armyDeploymentVersion = 3 }), SetupBudget = 50, TurnSeconds = 90, ActionLimit = 150 };
            db.Rulesets.Add(rules);
            db.GameReleases.Add(new GameRelease { Id = Guid.NewGuid(), RulesetId = rules.Id, Version = "four-rows",
                RuntimeConfig = GameJson.Document(new GameplayConfiguration()),
                ParameterPolicy = GameJson.Document(GameplayParameterDefaults.Create()), BalanceSnapshot = GameJson.Document(await ReleaseBalance.CaptureAsync(db, default)),
                Status = "published", PublishedAt = DateTimeOffset.UtcNow, CreatedAt = DateTimeOffset.UtcNow });
            await db.SaveChangesAsync();
            var service = new LineupService(db, new LineupValidator(db, Options.Create(new MatchRuntimeOptions())));
            var copy = await service.CopyToCurrentAsync(source.PlayerId, source.Id, default);
            Assert.True(copy.IsDraft);
            Assert.Equal(entries.Length, copy.Entries.Count);
            foreach (var (original, moved) in entries.Zip(copy.Entries))
            {
                Assert.Equal((int?)original.StartX, moved.StartX);
                Assert.Equal(original.ClassCode == "SOLDIER" && original.StartY == 2 ? 3 : (int?)original.StartY, moved.StartY);
            }
            Assert.Equal(4, await db.Lineups.AsNoTracking().Where(x => x.Id == source.Id).SelectMany(x => x.Entries)
                .CountAsync(x => x.ClassCode == "SOLDIER" && x.StartY == 2));
        });
    }

    [Fact]
    public async Task ReleaseMigrationCanRunTwicePreservesLegacyEntriesAndLocksPublishedContent()
    {
        await WithLegacyDatabase(async (connection, _) =>
        {
            await Execute(connection, "DROP SCHEMA hero_chess CASCADE; DROP SCHEMA identity CASCADE");
            await SqlFile(connection, "00_install_fresh_database.sql");
            await SqlFile(connection, "03_seed_dev_only.sql");
            var count = await Scalar(connection, "SELECT count(*) FROM hero_chess.lineup_entry");
            Assert.Equal(32L, count);
            await SqlFile(connection, "29_game_release_prepare.sql");
            await SqlFile(connection, "29_game_release_prepare.sql");
            Assert.Equal(2L, await Scalar(connection, "SELECT count(*) FROM pg_proc p JOIN pg_namespace n ON n.oid=p.pronamespace WHERE n.nspname='hero_chess' AND p.proname IN ('protect_published_release','protect_published_ruleset') AND p.proconfig @> ARRAY['search_path=pg_catalog, hero_chess']"));
            await SqlFile(connection, "03_seed_dev_only.sql");
            Assert.Equal(count, await Scalar(connection, "SELECT count(*) FROM hero_chess.lineup_entry"));
            Assert.Equal(0L, await Scalar(connection, "SELECT count(*) FROM hero_chess.lineup_entry WHERE start_x IS NULL OR start_y IS NULL"));
            Assert.Equal(0L, await Scalar(connection, "SELECT count(*) FROM pg_constraint WHERE conrelid='hero_chess.lineup_entry'::regclass AND confrelid='hero_chess.lineup_slot'::regclass"));
            await Execute(connection, """
                INSERT INTO hero_chess.game_release(version,ruleset_id,runtime_config,parameter_policy,balance_snapshot,min_client_version)
                SELECT 'migration-test',id,'{}','{}','{}','2.0.0' FROM hero_chess.ruleset WHERE is_active;
                UPDATE hero_chess.game_release SET status='published',published_at=now() WHERE version='migration-test';
                """);
            await Assert.ThrowsAsync<PostgresException>(() => Execute(connection,
                "UPDATE hero_chess.game_release SET changelog_body='mutated' WHERE version='migration-test'"));
            await Assert.ThrowsAsync<PostgresException>(() => Execute(connection,
                "UPDATE hero_chess.ruleset SET setup_budget=49 WHERE is_active"));
            await Execute(connection, "UPDATE hero_chess.ruleset SET is_active=false WHERE is_active");
            Assert.Equal(1L, await Scalar(connection, "SELECT count(*) FROM hero_chess.game_release WHERE status='published'"));
        });
    }
}

public sealed class ArmyPersistenceModelTests
{
    [Fact]
    public void EntryOrdinalUsesNewColumnWithoutRenamingLegacySlotOrSkillColumns()
    {
        using var db = new AppDbContext(new DbContextOptionsBuilder<AppDbContext>()
            .UseNpgsql("Host=localhost;Database=model_only;Username=unused").Options);
        string? Column<T>(string property) => db.Model.FindEntityType(typeof(T))!.FindProperty(property)!
            .GetColumnName(StoreObjectIdentifier.Table(db.Model.FindEntityType(typeof(T))!.GetTableName()!, "hero_chess"));
        Assert.Equal("entry_no", Column<SavedLineupEntry>(nameof(SavedLineupEntry.SlotNo)));
        Assert.Equal("slot_no", Column<LineupSlot>(nameof(LineupSlot.SlotNo)));
        Assert.Equal("slot_no", Column<SavedLineupSkill>(nameof(SavedLineupSkill.SlotNo)));
    }
}
