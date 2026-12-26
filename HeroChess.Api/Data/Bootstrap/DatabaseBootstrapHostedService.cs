// Vai trò file: Worker startup chạy SQL theo thứ tự, dùng advisory lock để tránh hai tiến trình bootstrap đồng thời.
using System.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Npgsql;

namespace HeroChess.Api.Data.Bootstrap;

/// <summary>
/// Worker startup kiểm schema, lấy advisory lock rồi chạy các SQL bootstrap theo thứ tự và điều kiện; bảo vệ
/// production khỏi seed fixture.
/// </summary>
public sealed class DatabaseBootstrapHostedService(IServiceProvider services, IHostEnvironment environment,
    IOptions<DatabaseBootstrapOptions> options, ILogger<DatabaseBootstrapHostedService> logger) : IHostedService
{
    // StartAsync: Kiểm tra các bảng nền bắt buộc trước khi nâng cấp schema và seed catalog.
    // Safety: dev fixtures bị từ chối nếu kết nối trỏ tới production database.
    public async Task StartAsync(CancellationToken cancellationToken)
    {
        if (!options.Value.Enabled) { logger.LogInformation("Database bootstrap is disabled."); return; }
        await using var scope = services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        // A session advisory lock must not survive on an idle pooled connection, including failed startup.
        await using var connection = new NpgsqlConnection(new NpgsqlConnectionStringBuilder(db.Database.GetConnectionString()) { Pooling = false }.ConnectionString);
        await connection.OpenAsync(cancellationToken);
        await using (var advisoryLock = connection.CreateCommand())
        {
            advisoryLock.CommandText = "SELECT pg_advisory_lock(hashtext('hero_chess_bootstrap'))";
            await advisoryLock.ExecuteScalarAsync(cancellationToken);
        }
        // Safety: từ chối dev fixtures nếu đang kết nối production DB.
        if (options.Value.SeedDevelopmentFixtures && options.Value.IsProductionDatabase)
        {
            logger.LogError(
                "Development fixture bootstrap refused: the configured database is marked as production. " +
                "SeedDevelopmentFixtures=true is not allowed against a production database. " +
                "To use dev fixtures, set IsProductionDatabase=false in the configuration or use a local/test database connection.");
            throw new InvalidOperationException(
                "Development fixtures are disabled: the current database is marked as production. " +
                "Use a local or test PostgreSQL database for development fixture bootstrapping.");
        }
        var createdDatabase = false;
        await using (var check = connection.CreateCommand())
        {
            check.CommandText = "SELECT to_regnamespace('hero_chess') IS NOT NULL";
            var exists = (bool)(await check.ExecuteScalarAsync(cancellationToken) ?? false);
            if (!exists)
            {
                await ExecuteFile(connection, Path.Combine(AppContext.BaseDirectory, "Database", "01_schema.sql"), cancellationToken);
                createdDatabase = true;
            }
            else
            {
                check.CommandText = """
                    WITH tables AS (
                        SELECT table_name::text AS name FROM information_schema.tables
                        WHERE table_schema = 'hero_chess' AND table_type = 'BASE TABLE'
                    ), missing AS (
                        SELECT unnest(ARRAY[
                            'auth_identity', 'player_wallet', 'player_rating', 'ruleset', 'chess_class', 'lineup_slot',
                            'historical_character', 'hero_trait', 'hero', 'faction', 'hero_faction', 'team_skill', 'cosmetic',
                            'player_hero', 'player_cosmetic', 'lineup', 'lineup_entry', 'lineup_skill', 'game_match',
                            'match_participant', 'match_state', 'match_action', 'coin_transaction', 'admin_audit_log'
                        ]) AS name
                        EXCEPT SELECT name FROM tables
                    )
                    SELECT string_agg(name, ', ' ORDER BY name) FROM (
                        SELECT name FROM missing
                        UNION ALL
                        SELECT 'exactly one of player or user_account'
                        WHERE (SELECT count(*) FROM tables WHERE name IN ('player', 'user_account')) <> 1
                    ) AS incompatible
                    """;
                if (await check.ExecuteScalarAsync(cancellationToken) is string missing)
                    throw new InvalidOperationException($"Existing hero_chess schema is missing required tables or has an incompatible account layout ({missing}). Refusing to modify it.");
            }
        }
        // 04 chỉ dành schema cũ/chưa có user_account; không tạo lại bảng credential đã hợp nhất.
        await using (var accountCheck = connection.CreateCommand())
        {
            accountCheck.CommandText = "SELECT to_regclass('hero_chess.user_account') IS NOT NULL";
            if (!(bool)(await accountCheck.ExecuteScalarAsync(cancellationToken) ?? false))
                await ExecuteFile(connection, Path.Combine(AppContext.BaseDirectory, "Database", "04_identity_schema.sql"), cancellationToken);
        }
        await ExecuteFile(connection, Path.Combine(AppContext.BaseDirectory, "Database", "05_app_extensions.sql"), cancellationToken);
        await ExecuteFile(connection, Path.Combine(AppContext.BaseDirectory, "Database", "06_user_inheritance.sql"), cancellationToken);
        await ExecuteFile(connection, Path.Combine(AppContext.BaseDirectory, "Database", "26_player_uid.sql"), cancellationToken);
        await ExecuteFile(connection, Path.Combine(AppContext.BaseDirectory, "Database", "28_admin_accounts.sql"), cancellationToken);
        await ExecuteFile(connection, Path.Combine(AppContext.BaseDirectory, "Database", "29_player_login_history.sql"), cancellationToken);
        await ExecuteFile(connection, Path.Combine(AppContext.BaseDirectory, "Database", "30_player_online_session.sql"), cancellationToken);
        await ExecuteFile(connection, Path.Combine(AppContext.BaseDirectory, "Database", "07_exclusive_hero_traits.sql"), cancellationToken);
        await ExecuteFile(connection, Path.Combine(AppContext.BaseDirectory, "Database", "02_seed_catalog.sql"), cancellationToken);
        await ExecuteFile(connection, Path.Combine(AppContext.BaseDirectory, "Database", "24_hero_biographies.sql"), cancellationToken);
        await ExecuteFile(connection, Path.Combine(AppContext.BaseDirectory, "Database", "08_step6_skills.sql"), cancellationToken);
        await ExecuteFile(connection, Path.Combine(AppContext.BaseDirectory, "Database", "09_hero_movement_fixes.sql"), cancellationToken);
        await ExecuteFile(connection, Path.Combine(AppContext.BaseDirectory, "Database", "10_player_profile.sql"), cancellationToken);
        await ExecuteFile(connection, Path.Combine(AppContext.BaseDirectory, "Database", "22_player_description.sql"), cancellationToken);
        await ExecuteFile(connection, Path.Combine(AppContext.BaseDirectory, "Database", "11_email_confirmation.sql"), cancellationToken);
        await ExecuteFile(connection, Path.Combine(AppContext.BaseDirectory, "Database", "12_custom_rooms.sql"), cancellationToken);
        await ExecuteFile(connection, Path.Combine(AppContext.BaseDirectory, "Database", "13_admin_module.sql"), cancellationToken);
        await ExecuteFile(connection, Path.Combine(AppContext.BaseDirectory, "Database", "27_gift_code_audience.sql"), cancellationToken);
        await ExecuteFile(connection, Path.Combine(AppContext.BaseDirectory, "Database", "17_board_cosmetics.sql"), cancellationToken);
        await ExecuteFile(connection, Path.Combine(AppContext.BaseDirectory, "Database", "21_piece_cosmetics.sql"), cancellationToken);
        await ExecuteFile(connection, Path.Combine(AppContext.BaseDirectory, "Database", "22_forecast_review.sql"), cancellationToken);
        await ExecuteFile(connection, Path.Combine(AppContext.BaseDirectory, "Database", "30_replay_analysis.sql"), cancellationToken);
        // Existing catalogues require an explicit rollout, never a startup reprice/delete.
        if (createdDatabase)
        {
            await ExecuteFile(connection, Path.Combine(AppContext.BaseDirectory, "Database", "13_hero_factions.sql"), cancellationToken);
            await ExecuteFile(connection, Path.Combine(AppContext.BaseDirectory, "Database", "20_hero_catalog_and_starters.sql"), cancellationToken);
            await ExecuteFile(connection, Path.Combine(AppContext.BaseDirectory, "Database", "16_faction_skills.sql"), cancellationToken);
            await ExecuteFile(connection, Path.Combine(AppContext.BaseDirectory, "Database", "23_skill_timers.sql"), cancellationToken);
        }
        // 18 is a one-time manual patch; startup must preserve DB-configured faction thresholds.
        if (environment.IsDevelopment() && options.Value.SeedDevelopmentFixtures)
            await ExecuteFile(connection, Path.Combine(AppContext.BaseDirectory, "Database", "03_seed_dev_only.sql"), cancellationToken);
        await ExecuteFile(connection, Path.Combine(AppContext.BaseDirectory, "Database", "29_game_release_prepare.sql"), cancellationToken);
        await ExecuteFile(connection, Path.Combine(AppContext.BaseDirectory, "Database", "31_super_admin.sql"), cancellationToken);
        logger.LogInformation("Database bootstrap completed.");
    }

    // StopAsync: Không có tác vụ nền cần dọn riêng khi ứng dụng tắt.
    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    // ExecuteFile: Đọc file SQL đã copy ra output, chạy trên connection với timeout 120 giây.
    private static async Task ExecuteFile(System.Data.Common.DbConnection connection, string path, CancellationToken cancellationToken)
    {
        if (!File.Exists(path)) throw new FileNotFoundException("Database bootstrap file was not copied to output.", path);
        await using var command = connection.CreateCommand();
        command.CommandText = await File.ReadAllTextAsync(path, cancellationToken);
        command.CommandType = CommandType.Text;
        command.CommandTimeout = 120;
        await command.ExecuteNonQueryAsync(cancellationToken);
    }
}
