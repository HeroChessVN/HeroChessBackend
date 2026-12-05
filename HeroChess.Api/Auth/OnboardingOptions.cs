// Vai trò file: Cấu hình lúc đăng ký: Elo đầu, coin và danh sách admin/hero fixture dành cho Development.
namespace HeroChess.Api.Auth;

/// <summary>
/// Cấu hình Elo/Xu khởi tạo và quyền cấp Hero fixture hoặc admin trong môi trường Development khi tạo tài khoản.
/// </summary>
public sealed class OnboardingOptions
{
    public bool GrantDevelopmentFixtureHeroes { get; set; }
    public int StartingElo { get; set; } = 1000;
    public long StartingCoins { get; set; } = 1000;
    public long? DevelopmentStartingCoins { get; set; }
    public string[] DevelopmentAdminEmails { get; set; } = Array.Empty<string>();
}
