// Vai trò file: EF Core unit of work, gần với EntityManager: DbSet là cửa truy vấn bảng; OnModelCreating map model vào schema SQL có sẵn.
using Microsoft.EntityFrameworkCore;

namespace HeroChess.Api.Data;

/// <summary>
/// Đơn vị truy cập PostgreSQL của EF Core: khai báo DbSet và ánh xạ entity, tên bảng/cột, khóa và quan hệ; service
/// quyết định transaction.
/// </summary>
public sealed class AppDbContext(DbContextOptions<AppDbContext> options) : DbContext(options)
{
    public DbSet<User> Users => Set<User>();
    public DbSet<Player> Players => Set<Player>();
    public DbSet<Admin> Admins => Set<Admin>();
    public DbSet<AuthIdentity> AuthIdentities => Set<AuthIdentity>();
    public DbSet<PlayerWallet> Wallets => Set<PlayerWallet>();
    public DbSet<PlayerRating> Ratings => Set<PlayerRating>();
    public DbSet<GameRelease> GameReleases => Set<GameRelease>();
    public DbSet<Ruleset> Rulesets => Set<Ruleset>();
    public DbSet<ChessClass> ChessClasses => Set<ChessClass>();
    public DbSet<LineupSlot> LineupSlots => Set<LineupSlot>();
    public DbSet<HistoricalCharacter> HistoricalCharacters => Set<HistoricalCharacter>();
    public DbSet<HeroTrait> HeroTraits => Set<HeroTrait>();
    public DbSet<Hero> Heroes => Set<Hero>();
    public DbSet<Faction> Factions => Set<Faction>();
    public DbSet<HeroFaction> HeroFactions => Set<HeroFaction>();
    public DbSet<TeamSkill> TeamSkills => Set<TeamSkill>();
    public DbSet<Cosmetic> Cosmetics => Set<Cosmetic>();
    public DbSet<BoardCosmetic> BoardCosmetics => Set<BoardCosmetic>();
    public DbSet<PlayerBoardCosmetic> PlayerBoardCosmetics => Set<PlayerBoardCosmetic>();
    public DbSet<PlayerBoardLoadout> PlayerBoardLoadouts => Set<PlayerBoardLoadout>();
    public DbSet<PieceCosmetic> PieceCosmetics => Set<PieceCosmetic>();
    public DbSet<PlayerPieceCosmetic> PlayerPieceCosmetics => Set<PlayerPieceCosmetic>();
    public DbSet<PlayerPieceLoadout> PlayerPieceLoadouts => Set<PlayerPieceLoadout>();
    public DbSet<PlayerHero> PlayerHeroes => Set<PlayerHero>();
    public DbSet<PlayerCosmetic> PlayerCosmetics => Set<PlayerCosmetic>();
    public DbSet<SavedLineup> Lineups => Set<SavedLineup>();
    public DbSet<SavedLineupEntry> LineupEntries => Set<SavedLineupEntry>();
    public DbSet<SavedLineupSkill> LineupSkills => Set<SavedLineupSkill>();
    public DbSet<GameMatch> Matches => Set<GameMatch>();
    public DbSet<CustomRoom> CustomRooms => Set<CustomRoom>();
    public DbSet<CustomRoomMember> CustomRoomMembers => Set<CustomRoomMember>();
    public DbSet<CustomRoomRematch> CustomRoomRematches => Set<CustomRoomRematch>();
    public DbSet<MatchParticipant> MatchParticipants => Set<MatchParticipant>();
    public DbSet<MatchState> MatchStates => Set<MatchState>();
    public DbSet<MatchAction> MatchActions => Set<MatchAction>();
    public DbSet<CoinTransaction> CoinTransactions => Set<CoinTransaction>();
    public DbSet<AdminAuditLog> AdminAuditLogs => Set<AdminAuditLog>();
    public DbSet<AdminPermission> AdminPermissions => Set<AdminPermission>();
    public DbSet<GiftCode> GiftCodes => Set<GiftCode>();
    public DbSet<GiftCodeRedemption> GiftCodeRedemptions => Set<GiftCodeRedemption>();
    public DbSet<GiftCodeRecipient> GiftCodeRecipients => Set<GiftCodeRecipient>();
    public DbSet<GiftCodeRewardHero> GiftCodeRewardHeroes => Set<GiftCodeRewardHero>();

    // OnModelCreating: Khai báo bảng, khóa, quan hệ và cột jsonb; đây là mapping, không phải lệnh tạo/migrate DB.
    protected override void OnModelCreating(ModelBuilder model)
    {
        model.Entity<GiftCodeRedemption>().Property(x => x.Rewards).HasColumnType("jsonb");
        model.Entity<GiftCodeRewardHero>(e =>
        {
            e.ToTable("gift_code_reward_hero", "hero_chess");
            e.HasKey(x => new { x.GiftCodeId, x.HeroId });
            e.HasOne<GiftCode>().WithMany().HasForeignKey(x => x.GiftCodeId).OnDelete(DeleteBehavior.Cascade);
            e.HasOne<Hero>().WithMany().HasForeignKey(x => x.HeroId).OnDelete(DeleteBehavior.NoAction);
        });
        model.Entity<GiftCodeRecipient>(e =>
        {
            e.ToTable("gift_code_recipient", "hero_chess");
            e.HasKey(x => new { x.GiftCodeId, x.PlayerId });
            e.HasOne<GiftCode>().WithMany().HasForeignKey(x => x.GiftCodeId).OnDelete(DeleteBehavior.Cascade);
            e.HasOne<Player>().WithMany().HasForeignKey(x => x.PlayerId).OnDelete(DeleteBehavior.Cascade);
        });
        // TPH: User/Player/Admin cùng bảng; truy vấn DbSet<Player> tự lọc role=player.
        model.Entity<User>(e =>
        {
            Table(e, "user_account");
            e.HasDiscriminator(x => x.Role).HasValue<User>("unassigned").HasValue<Player>("player").HasValue<Admin>("admin");
            e.HasIndex(x => x.NormalizedUserName).IsUnique();
            e.HasIndex(x => x.NormalizedEmail).IsUnique();
            e.Property(x => x.Uid).HasMaxLength(12).IsRequired().ValueGeneratedOnAdd();
            e.Property(x => x.Uid).Metadata.SetAfterSaveBehavior(Microsoft.EntityFrameworkCore.Metadata.PropertySaveBehavior.Ignore);
            e.HasIndex(x => x.Uid).IsUnique().HasDatabaseName("uq_user_account_uid");
        });
        model.Entity<AuthIdentity>(e => { Table(e, "auth_identity"); e.HasOne<User>().WithMany().HasForeignKey(x => x.UserId); });
        model.Entity<PlayerWallet>(e => { e.ToTable("player_wallet", "hero_chess"); e.HasKey(x => x.PlayerId); e.Property(x => x.PlayerId).HasColumnName("player_id"); e.HasOne<Player>().WithOne().HasForeignKey<PlayerWallet>(x => x.PlayerId); });
        model.Entity<PlayerRating>(e => { e.ToTable("player_rating", "hero_chess"); e.HasKey(x => x.PlayerId); e.Property(x => x.PlayerId).HasColumnName("player_id"); e.Property(x => x.GamesPlayed).HasColumnName("games_played"); e.HasOne<Player>().WithOne().HasForeignKey<PlayerRating>(x => x.PlayerId); });
        model.Entity<GameRelease>(e => {
            Table(e, "game_release");
            e.Property(x => x.RuntimeConfig).HasColumnType("jsonb");
            e.Property(x => x.ParameterPolicy).HasColumnType("jsonb");
            e.Property(x => x.BalanceSnapshot).HasColumnType("jsonb");
            e.HasOne<Ruleset>().WithOne().HasForeignKey<GameRelease>(x => x.RulesetId);
        });
        model.Entity<Ruleset>(e => { Table(e, "ruleset"); e.Property(x => x.SetupBudget).HasColumnName("setup_budget"); e.Property(x => x.TurnSeconds).HasColumnName("turn_seconds"); e.Property(x => x.ActionLimit).HasColumnName("action_limit"); e.Property(x => x.IsActive).HasColumnName("is_active"); e.Property(x => x.Config).HasColumnType("jsonb"); });
        model.Entity<ChessClass>(e => { e.ToTable("chess_class", "hero_chess"); e.HasKey(x => x.Code); e.Property(x => x.NameVi).HasColumnName("name_vi"); e.Property(x => x.BaseSp).HasColumnName("base_sp"); e.Property(x => x.RequiredCount).HasColumnName("required_count"); e.Property(x => x.BaseMovementCode).HasColumnName("base_movement_code"); });
        model.Entity<LineupSlot>(e => { e.ToTable("lineup_slot", "hero_chess"); e.HasKey(x => x.SlotNo); e.Property(x => x.SlotNo).HasColumnName("slot_no"); e.Property(x => x.ClassCode).HasColumnName("class_code"); e.Property(x => x.StartX).HasColumnName("start_x"); e.Property(x => x.StartY).HasColumnName("start_y"); });
        model.Entity<Admin>().Property(x => x.AdminDeletedAt).HasColumnName("admin_deleted_at");
        model.Entity<HistoricalCharacter>(e => Table(e, "historical_character"));
        model.Entity<HeroTrait>(e => { Table(e, "hero_trait"); e.Property(x => x.ImplementationKey).HasColumnName("implementation_key"); e.Property(x => x.Parameters).HasColumnType("jsonb"); });
        model.Entity<Hero>(e => { Table(e, "hero"); e.Property(x => x.CharacterId).HasColumnName("character_id"); e.Property(x => x.ClassCode).HasColumnName("class_code"); e.Property(x => x.TraitId).HasColumnName("trait_id"); e.Property(x => x.SetupPoints).HasColumnName("setup_points"); e.Property(x => x.CoinPrice).HasColumnName("coin_price"); e.Property(x => x.IsStarter).HasColumnName("is_starter"); e.Property(x => x.IsEnabled).HasColumnName("is_enabled"); e.Property(x => x.IsInShop).HasColumnName("is_in_shop"); e.Property(x => x.IsTestFixture).HasColumnName("is_test_fixture"); e.Property(x => x.AssetKey).HasColumnName("asset_key"); e.HasOne(x => x.Trait).WithOne().HasForeignKey<Hero>(x => x.TraitId); e.HasIndex(x => x.TraitId).IsUnique().HasDatabaseName("uq_hero_trait_id"); });
        model.Entity<Faction>(e => Table(e, "faction"));
        model.Entity<BoardCosmetic>(e => Table(e, "board_cosmetic"));
        model.Entity<PlayerBoardCosmetic>(e =>
        {
            e.ToTable("player_board_cosmetic", "hero_chess");
            e.HasKey(x => new { x.PlayerId, x.BoardCosmeticId });
            e.HasOne<Player>().WithMany().HasForeignKey(x => x.PlayerId);
            e.HasOne<BoardCosmetic>().WithMany().HasForeignKey(x => x.BoardCosmeticId);
        });
        model.Entity<PlayerBoardLoadout>(e =>
        {
            e.ToTable("player_board_loadout", "hero_chess");
            e.HasKey(x => x.PlayerId);
            e.HasOne<Player>().WithOne().HasForeignKey<PlayerBoardLoadout>(x => x.PlayerId);
            e.HasOne<BoardCosmetic>().WithMany().HasForeignKey(x => x.BoardCosmeticId);
        });
        model.Entity<PieceCosmetic>(e => Table(e, "piece_cosmetic"));
        model.Entity<PlayerPieceCosmetic>(e =>
        {
            e.ToTable("player_piece_cosmetic", "hero_chess");
            e.HasKey(x => new { x.PlayerId, x.PieceCosmeticId });
            e.HasOne<Player>().WithMany().HasForeignKey(x => x.PlayerId);
            e.HasOne<PieceCosmetic>().WithMany().HasForeignKey(x => x.PieceCosmeticId);
        });
        model.Entity<PlayerPieceLoadout>(e =>
        {
            e.ToTable("player_piece_loadout", "hero_chess");
            e.HasKey(x => x.PlayerId);
            e.HasOne<Player>().WithOne().HasForeignKey<PlayerPieceLoadout>(x => x.PlayerId);
            e.HasOne<PieceCosmetic>().WithMany().HasForeignKey(x => x.PieceCosmeticId);
        });
        model.Entity<HeroFaction>(e => { e.ToTable("hero_faction", "hero_chess"); e.HasKey(x => new { x.HeroId, x.FactionId }); e.Property(x => x.HeroId).HasColumnName("hero_id"); e.Property(x => x.FactionId).HasColumnName("faction_id"); });
        model.Entity<TeamSkill>(e => { Table(e, "team_skill"); e.Property(x => x.FactionId).HasColumnName("faction_id"); e.Property(x => x.ImplementationKey).HasColumnName("implementation_key"); e.Property(x => x.MaxUses).HasColumnName("max_uses"); e.Property(x => x.CooldownTurns).HasColumnName("cooldown_turns"); e.Property(x => x.IsEnabled).HasColumnName("is_enabled"); e.Property(x => x.IsTestFixture).HasColumnName("is_test_fixture"); e.Property(x => x.AssetKey).HasColumnName("asset_key"); e.Property(x => x.Parameters).HasColumnType("jsonb"); e.Property(x => x.Eligibility).HasColumnType("jsonb"); });
        model.Entity<Cosmetic>(e => { Table(e, "cosmetic"); e.Property(x => x.HeroId).HasColumnName("hero_id"); e.Property(x => x.CoinPrice).HasColumnName("coin_price"); e.Property(x => x.AssetKey).HasColumnName("asset_key"); e.Property(x => x.IsEnabled).HasColumnName("is_enabled"); });
        model.Entity<PlayerHero>(e => { e.ToTable("player_hero", "hero_chess"); e.HasKey(x => new { x.PlayerId, x.HeroId }); e.Property(x => x.PlayerId).HasColumnName("player_id"); e.Property(x => x.HeroId).HasColumnName("hero_id"); e.Property(x => x.AcquiredVia).HasColumnName("acquired_via"); e.Property(x => x.AcquiredAt).HasColumnName("acquired_at"); e.Property(x => x.IdempotencyKey).HasColumnName("idempotency_key"); e.HasOne<Player>().WithMany().HasForeignKey(x => x.PlayerId); e.HasOne<Hero>().WithMany().HasForeignKey(x => x.HeroId); });
        model.Entity<PlayerCosmetic>(e => { e.ToTable("player_cosmetic", "hero_chess"); e.HasKey(x => new { x.PlayerId, x.CosmeticId }); e.Property(x => x.PlayerId).HasColumnName("player_id"); e.Property(x => x.CosmeticId).HasColumnName("cosmetic_id"); e.Property(x => x.AcquiredAt).HasColumnName("acquired_at"); e.HasOne<Player>().WithMany().HasForeignKey(x => x.PlayerId); e.HasOne<Cosmetic>().WithMany().HasForeignKey(x => x.CosmeticId); });
        model.Entity<SavedLineup>(e => { Table(e, "lineup"); e.Property(x => x.PlayerId).HasColumnName("player_id"); e.Property(x => x.RulesetId).HasColumnName("ruleset_id"); e.Property(x => x.CreatedAt).HasColumnName("created_at"); e.Property(x => x.UpdatedAt).HasColumnName("updated_at"); e.HasOne<Player>().WithMany().HasForeignKey(x => x.PlayerId); e.HasOne<Ruleset>().WithMany().HasForeignKey(x => x.RulesetId); e.HasMany(x => x.Entries).WithOne().HasForeignKey(x => x.LineupId); e.HasMany(x => x.Skills).WithOne().HasForeignKey(x => x.LineupId); });
        model.Entity<SavedLineupEntry>(e => { e.ToTable("lineup_entry", "hero_chess"); e.HasKey(x => new { x.LineupId, x.SlotNo }); e.Property(x => x.LineupId).HasColumnName("lineup_id"); e.Property(x => x.SlotNo).HasColumnName("slot_no"); e.Property(x => x.ClassCode).HasColumnName("class_code"); e.Property(x => x.HeroId).HasColumnName("hero_id"); e.Property(x => x.CosmeticId).HasColumnName("cosmetic_id"); });
        model.Entity<SavedLineupSkill>(e => { e.ToTable("lineup_skill", "hero_chess"); e.HasKey(x => new { x.LineupId, x.SlotNo }); e.Property(x => x.LineupId).HasColumnName("lineup_id"); e.Property(x => x.SlotNo).HasColumnName("slot_no"); e.Property(x => x.TeamSkillId).HasColumnName("team_skill_id"); });
        model.Entity<GameMatch>(e => { Table(e, "game_match"); e.Property(x => x.RulesetId).HasColumnName("ruleset_id"); e.Property(x => x.RulesetSnapshot).HasColumnName("ruleset_snapshot").HasColumnType("jsonb"); e.Property(x => x.ContentVersion).HasColumnName("content_version"); e.Property(x => x.EndReason).HasColumnName("end_reason"); e.Property(x => x.CreatedAt).HasColumnName("created_at"); e.Property(x => x.StartedAt).HasColumnName("started_at"); e.Property(x => x.EndedAt).HasColumnName("ended_at"); e.Property(x => x.SettledAt).HasColumnName("settled_at"); e.HasMany(x => x.Participants).WithOne().HasForeignKey(x => x.MatchId); e.HasOne(x => x.State).WithOne().HasForeignKey<MatchState>(x => x.MatchId); });
        model.Entity<MatchParticipant>(e => { e.ToTable("match_participant", "hero_chess"); e.HasKey(x => new { x.MatchId, x.Side }); e.Property(x => x.MatchId).HasColumnName("match_id"); e.Property(x => x.PlayerId).HasColumnName("player_id"); e.Property(x => x.ParticipantType).HasColumnName("participant_type"); e.Property(x => x.BotConfig).HasColumnName("bot_config").HasColumnType("jsonb"); e.Property(x => x.SourceLineupId).HasColumnName("source_lineup_id"); e.Property(x => x.SourceLineupRevision).HasColumnName("source_lineup_revision"); e.Property(x => x.LineupSnapshot).HasColumnName("lineup_snapshot").HasColumnType("jsonb"); e.Property(x => x.ConfirmedAt).HasColumnName("confirmed_at"); e.Property(x => x.EloBefore).HasColumnName("elo_before"); e.Property(x => x.EloAfter).HasColumnName("elo_after"); e.Property(x => x.CoinReward).HasColumnName("coin_reward"); e.Property(x => x.Stats).HasColumnType("jsonb"); });
        model.Entity<MatchState>(e => { e.ToTable("match_state", "hero_chess"); e.HasKey(x => x.MatchId); e.Property(x => x.MatchId).HasColumnName("match_id"); e.Property(x => x.SideToMove).HasColumnName("side_to_move"); e.Property(x => x.TurnIndex).HasColumnName("turn_index"); e.Property(x => x.CountedActions).HasColumnName("counted_actions"); e.Property(x => x.TurnDeadlineAt).HasColumnName("turn_deadline_at"); e.Property(x => x.StateSchemaVersion).HasColumnName("state_schema_version"); e.Property(x => x.State).HasColumnType("jsonb"); e.Property(x => x.UpdatedAt).HasColumnName("updated_at"); });
        model.Entity<MatchAction>(e => { Table(e, "match_action"); e.Property(x => x.MatchId).HasColumnName("match_id"); e.Property(x => x.SequenceNo).HasColumnName("sequence_no"); e.Property(x => x.CommandId).HasColumnName("command_id"); e.Property(x => x.ActorSide).HasColumnName("actor_side"); e.Property(x => x.RequestPayload).HasColumnName("request_payload").HasColumnType("jsonb"); e.Property(x => x.ResolvedEvents).HasColumnName("resolved_events").HasColumnType("jsonb"); e.Property(x => x.StateAfter).HasColumnName("state_after").HasColumnType("jsonb"); e.Property(x => x.StateSchemaVersion).HasColumnName("state_schema_version"); e.Property(x => x.ReceivedAt).HasColumnName("received_at"); e.Property(x => x.CommittedAt).HasColumnName("committed_at"); });
        model.Entity<CoinTransaction>(e => { Table(e, "coin_transaction"); e.Property(x => x.PlayerId).HasColumnName("player_id"); e.Property(x => x.IdempotencyKey).HasColumnName("idempotency_key"); e.Property(x => x.BalanceAfter).HasColumnName("balance_after"); e.Property(x => x.MatchId).HasColumnName("match_id"); e.Property(x => x.MatchSide).HasColumnName("match_side"); e.Property(x => x.HeroId).HasColumnName("hero_id"); e.Property(x => x.CosmeticId).HasColumnName("cosmetic_id"); e.Property(x => x.CreatedAt).HasColumnName("created_at"); e.HasOne<PlayerWallet>().WithMany().HasForeignKey(x => x.PlayerId); });
        model.Entity<AdminAuditLog>(e => { Table(e, "admin_audit_log"); e.Property(x => x.ActorUserId).HasColumnName("actor_user_id"); e.Property(x => x.EntityType).HasColumnName("entity_type"); e.Property(x => x.EntityId).HasColumnName("entity_id"); e.Property(x => x.BeforeData).HasColumnName("before_data").HasColumnType("jsonb"); e.Property(x => x.AfterData).HasColumnName("after_data").HasColumnType("jsonb"); e.Property(x => x.CreatedAt).HasColumnName("created_at"); });
        model.Entity<AdminPermission>(e => { e.ToTable("admin_permission", "hero_chess"); e.HasKey(x => x.AdminUserId); e.Property(x => x.IsSuperAdmin).HasColumnName("is_super_admin"); e.Property(x => x.AdminUserId).HasColumnName("admin_user_id"); e.Property(x => x.Permissions).HasColumnName("permissions").HasColumnType("text[]"); e.Property(x => x.UpdatedAt).HasColumnName("updated_at"); e.Property(x => x.UpdatedBy).HasColumnName("updated_by"); });
        model.Entity<GiftCode>(e => { e.ToTable("gift_code", "hero_chess"); e.Property(x => x.Code).HasColumnName("code"); e.Property(x => x.RewardKind).HasColumnName("reward_kind"); e.Property(x => x.RewardQuantity).HasColumnName("reward_quantity"); e.Property(x => x.RewardHeroId).HasColumnName("reward_hero_id"); e.Property(x => x.RewardCosmeticId).HasColumnName("reward_cosmetic_id"); e.Property(x => x.StartsAt).HasColumnName("starts_at"); e.Property(x => x.ExpiresAt).HasColumnName("expires_at"); e.Property(x => x.MaxRedemptions).HasColumnName("max_redemptions"); e.Property(x => x.MaxPerPlayer).HasColumnName("max_per_player"); e.Property(x => x.IsActive).HasColumnName("is_active"); e.Property(x => x.CreatedBy).HasColumnName("created_by"); e.Property(x => x.CreatedAt).HasColumnName("created_at"); e.Property(x => x.UpdatedAt).HasColumnName("updated_at"); });
        model.Entity<GiftCodeRedemption>(e => { e.ToTable("gift_code_redemption", "hero_chess"); e.Property(x => x.GiftCodeId).HasColumnName("gift_code_id"); e.Property(x => x.PlayerId).HasColumnName("player_id"); e.Property(x => x.RedemptionNo).HasColumnName("redemption_no"); e.Property(x => x.RewardKind).HasColumnName("reward_kind"); e.Property(x => x.RewardQuantity).HasColumnName("reward_quantity"); e.Property(x => x.CoinBalanceAfter).HasColumnName("coin_balance_after"); e.Property(x => x.RedeemedAt).HasColumnName("redeemed_at"); });
        model.Entity<CustomRoom>(e =>
        {
            Table(e, "custom_room");
            e.Property(x => x.Code).HasMaxLength(8);
            e.HasIndex(x => x.Code).IsUnique().HasDatabaseName("uq_custom_room_code");
            e.HasOne<Player>().WithMany().HasForeignKey(x => x.OwnerId).OnDelete(DeleteBehavior.NoAction);
            e.HasOne<GameMatch>().WithMany().HasForeignKey(x => x.CurrentMatchId).OnDelete(DeleteBehavior.NoAction);
            e.HasMany(x => x.Members).WithOne().HasForeignKey(x => x.RoomId);
        });
        model.Entity<CustomRoomMember>(e =>
        {
            e.ToTable("custom_room_member", "hero_chess");
            e.HasKey(x => x.PlayerId).HasName("pk_custom_room_member");
            e.HasIndex(x => new { x.RoomId, x.Seat }).IsUnique().HasDatabaseName("uq_custom_room_member_seat");
            e.HasOne<Player>().WithMany().HasForeignKey(x => x.PlayerId).OnDelete(DeleteBehavior.NoAction);
        });
        model.Entity<CustomRoomRematch>(e =>
        {
            e.ToTable("custom_room_rematch", "hero_chess");
            e.HasKey(x => new { x.RoomId, x.RequestId }).HasName("pk_custom_room_rematch");
            e.HasIndex(x => new { x.RoomId, x.PreviousMatchId }).IsUnique().HasDatabaseName("uq_custom_room_rematch_previous");
            e.HasOne<CustomRoom>().WithMany().HasForeignKey(x => x.RoomId);
            e.HasOne<GameMatch>().WithMany().HasForeignKey(x => x.PreviousMatchId).OnDelete(DeleteBehavior.NoAction);
            e.HasOne<GameMatch>().WithMany().HasForeignKey(x => x.MatchId).OnDelete(DeleteBehavior.NoAction);
        });
        foreach (var entity in model.Model.GetEntityTypes().Where(x => x.GetSchema() == "hero_chess"))
            foreach (var property in entity.GetProperties()) property.SetColumnName(ToSnake(property.Name));
        model.Entity<SavedLineupEntry>().Property(x => x.SlotNo).HasColumnName("entry_no");
    }

    // Table: Áp dụng quy ước cho entity có khóa Id trong schema hero_chess; bảng khóa ghép được map riêng.
    private static void Table<TEntity>(Microsoft.EntityFrameworkCore.Metadata.Builders.EntityTypeBuilder<TEntity> e, string table) where TEntity : class
    {
        e.ToTable(table, "hero_chess");
        e.HasKey("Id");
        e.Property("Id").HasColumnName("id");
        foreach (var property in e.Metadata.GetProperties())
            if (property.GetColumnName() == property.Name) property.SetColumnName(ToSnake(property.Name));
    }

    // ToSnake: Đổi PascalCase sang snake_case để tên property khớp tên cột PostgreSQL.
    private static string ToSnake(string value) => string.Concat(value.Select((c, i) => i > 0 && char.IsUpper(c) ? "_" + char.ToLowerInvariant(c) : char.ToLowerInvariant(c).ToString()));
}
