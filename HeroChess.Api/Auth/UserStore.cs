// Vai trò file: Adapter giữa ASP.NET Identity và các bảng EF tự map. Identity xử lý mật khẩu/token; store lưu user và khởi tạo dữ liệu game.
using HeroChess.Api.Data;
using HeroChess.Api.Services;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace HeroChess.Api.Auth;

/// <summary>
/// Nối ASP.NET Core Identity với entity User và EF Core: lưu tài khoản, hash mật khẩu, email, stamp và dữ liệu
/// onboarding.
/// </summary>
public sealed class UserStore(AppDbContext db, IHostEnvironment environment, IOptions<OnboardingOptions> options, LineupService lineups) :
    IUserPasswordStore<User>, IUserEmailStore<User>, IUserSecurityStampStore<User>, IUserLockoutStore<User>
{
    // CreateAsync: Lưu đúng một subtype User. Chỉ Player được onboarding ví/rating/hero; tất cả trong một transaction.
    public async Task<IdentityResult> CreateAsync(User user, CancellationToken cancellationToken)
    {
        await using var transaction = db.Database.CurrentTransaction is null
            ? await db.Database.BeginTransactionAsync(cancellationToken) : null;
        // Chọn subtype: Admin nếu caller đã truyền Admin (đường cấp admin qua UserManager) hoặc email nằm trong danh sách dev.
        // Public register không cho client tự chọn admin vì tầng HTTP luôn tạo Player.
        var now = DateTimeOffset.UtcNow;
        // Giữ DisplayName do caller đặt (đường tạo admin); nếu rỗng thì suy ra từ email.
        var displayName = string.IsNullOrWhiteSpace(user.DisplayName)
            ? (user.Email ?? user.UserName ?? "Player").Split('@')[0].Trim()
            : user.DisplayName.Trim();
        if (displayName.Length == 0) displayName = "Player";
        if (displayName.Length > 80) displayName = displayName[..80];
        var isDevelopmentAdmin = environment.IsDevelopment() && user.Email is not null &&
            options.Value.DevelopmentAdminEmails.Contains(user.Email, StringComparer.OrdinalIgnoreCase);
        User account = user is Admin || isDevelopmentAdmin ? new Admin() : new Player { IsGuest = false };
        account.Id = user.Id; account.UserName = user.UserName; account.NormalizedUserName = user.NormalizedUserName;
        account.Email = user.Email; account.NormalizedEmail = user.NormalizedEmail; account.PasswordHash = user.PasswordHash;
        account.EmailConfirmed = user.EmailConfirmed;
        account.SecurityStamp = user.SecurityStamp; account.DisplayName = displayName;
        account.CreatedAt = now; account.UpdatedAt = now;
        db.Users.Add(account);
        db.AuthIdentities.Add(new AuthIdentity { Id = Guid.NewGuid(), UserId = user.Id, Provider = "aspnet_identity", Subject = user.Id.ToString("D") });
        // Admin không có hồ sơ kinh tế/gameplay. Dữ liệu legacy nếu có được migration giữ để bảo toàn lịch sử.
        if (account is Player)
        {
            var startingCoins = Math.Max(0, environment.IsDevelopment()
                ? options.Value.DevelopmentStartingCoins ?? options.Value.StartingCoins : options.Value.StartingCoins);
            db.Wallets.Add(new PlayerWallet { PlayerId = user.Id, Balance = startingCoins });
            db.Ratings.Add(new PlayerRating { PlayerId = user.Id, Elo = options.Value.StartingElo });
    
            await db.Database.ExecuteSqlRawAsync("SELECT pg_advisory_xact_lock_shared(hashtext('hero_chess_release_publish'))", cancellationToken);
            var heroIds = await (await ReleaseBalance.AvailableAsync(db, cancellationToken))
                .Where(x => x.IsEnabled && (x.IsStarter || (environment.IsDevelopment() && options.Value.GrantDevelopmentFixtureHeroes && x.IsTestFixture)))
                .Select(x => x.Id).ToListAsync(cancellationToken);
            foreach (var heroId in heroIds)
                db.PlayerHeroes.Add(new PlayerHero { PlayerId = user.Id, HeroId = heroId, AcquiredVia = environment.IsDevelopment() ? "test" : "starter", AcquiredAt = now });
            if (startingCoins > 0)
                db.CoinTransactions.Add(new CoinTransaction { Id = Guid.NewGuid(), PlayerId = user.Id, IdempotencyKey = "onboarding:starter",
                    Kind = "starter", Amount = startingCoins, BalanceAfter = startingCoins, CreatedAt = now });
    
        }

        try
        {
            await db.SaveChangesAsync(cancellationToken);
            if (account is Player && await StarterArmy.CurrentAsync(db, cancellationToken) is {} starter)
                await lineups.CreateAsync(user.Id, starter, cancellationToken);
            if (transaction is not null) await transaction.CommitAsync(cancellationToken);
            return IdentityResult.Success;
        }
        catch (DbUpdateException)
        {
            if (transaction is not null) await transaction.RollbackAsync(cancellationToken);
            return IdentityResult.Failed(new IdentityError { Code = "CREATE_FAILED", Description = "The account could not be created." });
        }
    }

    // UpdateAsync: Lưu user đã đổi; chuyển lỗi optimistic concurrency thành lỗi Identity.
    public async Task<IdentityResult> UpdateAsync(User user, CancellationToken cancellationToken)
    {
        db.Users.Update(user);
        try { await db.SaveChangesAsync(cancellationToken); return IdentityResult.Success; }
        catch (DbUpdateConcurrencyException) { return IdentityResult.Failed(new IdentityError { Code = "CONCURRENCY_FAILURE", Description = "The account changed during the request." }); }
    }

    // DeleteAsync: Xóa user; báo bị chặn nếu dữ liệu liên quan không cho xóa.
    public async Task<IdentityResult> DeleteAsync(User user, CancellationToken cancellationToken)
    {
        db.Users.Remove(user);
        try { await db.SaveChangesAsync(cancellationToken); return IdentityResult.Success; }
        catch (DbUpdateException) { return IdentityResult.Failed(new IdentityError { Code = "DELETE_BLOCKED", Description = "The account cannot be deleted while game data references it." }); }
    }

    // FindByIdAsync: Parse ID sang Guid rồi tìm user; ID sai trả null.
    public Task<User?> FindByIdAsync(string userId, CancellationToken cancellationToken) =>
        Guid.TryParse(userId, out var id) ? db.Users.SingleOrDefaultAsync(x => x.Id == id, cancellationToken) : Task.FromResult<User?>(null);
    // FindByNameAsync: Tìm user theo username đã được Identity chuẩn hóa.
    public Task<User?> FindByNameAsync(string normalizedUserName, CancellationToken cancellationToken) =>
        db.Users.SingleOrDefaultAsync(x => x.NormalizedUserName == normalizedUserName, cancellationToken);
    // FindByEmailAsync: Tìm user theo email đã chuẩn hóa.
    public Task<User?> FindByEmailAsync(string normalizedEmail, CancellationToken cancellationToken) =>
        db.Users.SingleOrDefaultAsync(x => x.NormalizedEmail == normalizedEmail, cancellationToken);
    // GetUserIdAsync: Trả ID dạng chuỗi mà Identity yêu cầu.
    public Task<string> GetUserIdAsync(User user, CancellationToken cancellationToken) => Task.FromResult(user.Id.ToString("D"));
    // GetUserNameAsync: Đọc username trong object user.
    public Task<string?> GetUserNameAsync(User user, CancellationToken cancellationToken) => Task.FromResult(user.UserName);
    // SetUserNameAsync: Đổi username trong object; chưa tự SaveChanges.
    public Task SetUserNameAsync(User user, string? userName, CancellationToken cancellationToken) { user.UserName = userName; return Task.CompletedTask; }
    // GetNormalizedUserNameAsync: Đọc username chuẩn hóa dùng khi tìm kiếm.
    public Task<string?> GetNormalizedUserNameAsync(User user, CancellationToken cancellationToken) => Task.FromResult(user.NormalizedUserName);
    // SetNormalizedUserNameAsync: Gán username chuẩn hóa; lưu DB khi Identity gọi UpdateAsync.
    public Task SetNormalizedUserNameAsync(User user, string? normalizedName, CancellationToken cancellationToken) { user.NormalizedUserName = normalizedName; return Task.CompletedTask; }
    // SetPasswordHashAsync: Nhận hash do Identity tạo; không nhận mật khẩu thô và không tự hash.
    public Task SetPasswordHashAsync(User user, string? passwordHash, CancellationToken cancellationToken) { user.PasswordHash = passwordHash; return Task.CompletedTask; }
    // GetPasswordHashAsync: Trả hash đã lưu để Identity kiểm tra mật khẩu.
    public Task<string?> GetPasswordHashAsync(User user, CancellationToken cancellationToken) => Task.FromResult(user.PasswordHash);
    // HasPasswordAsync: Cho biết user đã có password hash hay chưa.
    public Task<bool> HasPasswordAsync(User user, CancellationToken cancellationToken) => Task.FromResult(user.PasswordHash is not null);
    // SetEmailAsync: Gán email và dùng email làm username.
    public Task SetEmailAsync(User user, string? email, CancellationToken cancellationToken) { user.Email = email; user.UserName = email; return Task.CompletedTask; }
    // GetEmailAsync: Đọc email hiện tại.
    public Task<string?> GetEmailAsync(User user, CancellationToken cancellationToken) => Task.FromResult(user.Email);
    // GetEmailConfirmedAsync: Đọc cờ xác minh email cho Identity khi xét đăng nhập hoặc cấp mã khôi phục.
    public Task<bool> GetEmailConfirmedAsync(User user, CancellationToken cancellationToken) => Task.FromResult(user.EmailConfirmed);
    // SetEmailConfirmedAsync: Gán cờ xác minh trong object user; Identity gọi UpdateAsync để lưu thay đổi xuống DB.
    public Task SetEmailConfirmedAsync(User user, bool confirmed, CancellationToken cancellationToken)
    {
        user.EmailConfirmed = confirmed;
        return Task.CompletedTask;
    }
    // GetNormalizedEmailAsync: Đọc email chuẩn hóa.
    public Task<string?> GetNormalizedEmailAsync(User user, CancellationToken cancellationToken) => Task.FromResult(user.NormalizedEmail);
    // SetNormalizedEmailAsync: Đồng bộ email và username chuẩn hóa cho luồng đăng nhập bằng email.
    public Task SetNormalizedEmailAsync(User user, string? normalizedEmail, CancellationToken cancellationToken) { user.NormalizedEmail = normalizedEmail; user.NormalizedUserName = normalizedEmail; return Task.CompletedTask; }
    // SetSecurityStampAsync: Gán stamp để Identity nhận biết thông tin bảo mật đã thay đổi.
    public Task SetSecurityStampAsync(User user, string stamp, CancellationToken cancellationToken) { user.SecurityStamp = stamp; return Task.CompletedTask; }
    // GetSecurityStampAsync: Đọc stamp hiện tại của user.
    public Task<string?> GetSecurityStampAsync(User user, CancellationToken cancellationToken) => Task.FromResult<string?>(user.SecurityStamp);

    // Lockout dùng cột status: tài khoản bị admin ban (status='disabled') không được đăng nhập.
    // Đây là chặn duy nhất cho luồng login — AccountPolicies chỉ chặn API, không chặn đăng nhập.
    public Task<DateTimeOffset?> GetLockoutEndDateAsync(User user, CancellationToken cancellationToken) =>
        Task.FromResult(user.Status == "disabled" ? DateTimeOffset.MaxValue : (DateTimeOffset?)null);
    // SetLockoutEndDateAsync: Adapter Identity hiện không lưu thời hạn khóa đăng nhập; việc khóa tài khoản dùng status, không có bộ đếm lockout tự động ở đây.
    public Task SetLockoutEndDateAsync(User user, DateTimeOffset? lockoutEnd, CancellationToken cancellationToken) => Task.CompletedTask;
    // IncrementAccessFailedCountAsync: Adapter hiện trả 0 và không lưu số lần sai mật khẩu; bảo vệ tần suất đăng nhập nằm ở TrafficLimitsMiddleware.
    public Task<int> IncrementAccessFailedCountAsync(User user, CancellationToken cancellationToken) => Task.FromResult(0);
    // ResetAccessFailedCountAsync: Callback tương thích Identity, hiện không có bộ đếm thất bại để reset trong schema tài khoản.
    public Task ResetAccessFailedCountAsync(User user, CancellationToken cancellationToken) => Task.CompletedTask;
    // GetAccessFailedCountAsync: Trả 0 theo adapter hiện tại; không được dùng giá trị này để khẳng định hệ thống đã đếm số lần đăng nhập sai.
    public Task<int> GetAccessFailedCountAsync(User user, CancellationToken cancellationToken) => Task.FromResult(0);
    // GetLockoutEnabledAsync: Cho Identity coi tài khoản disabled là bị khóa; phối hợp với GetLockoutEndDateAsync chặn login.
    public Task<bool> GetLockoutEnabledAsync(User user, CancellationToken cancellationToken) => Task.FromResult(user.Status == "disabled");
    // SetLockoutEnabledAsync: Callback tương thích Identity không thay status; admin thay trạng thái tài khoản qua service quản trị.
    public Task SetLockoutEnabledAsync(User user, bool lockoutEnabled, CancellationToken cancellationToken) => Task.CompletedTask;

    // Dispose: Không tự dispose DbContext: container DI quản lý vòng đời của dependency này.
    public void Dispose() { }
}
