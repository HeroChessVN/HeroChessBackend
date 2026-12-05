using System.Threading.RateLimiting;
using HeroChess.Api.Infrastructure;
using Microsoft.Extensions.Options;

namespace HeroChess.Api.Services;

/// <summary>
/// Cấu hình token bucket và giới hạn đồng thời cho IP, tài khoản, HTTP và socket; IsValid kiểm tra trước khi chạy ứng
/// dụng.
/// </summary>
public sealed class TrafficLimitsOptions
{
    public int MaxSocketsPerAccount { get; set; } = 2;
    public int MaxSockets { get; set; } = 256;
    public int MaxHttpInFlight { get; set; } = 32;
    public int MaxPendingTickets { get; set; } = 512;
    public TokenBucketRateLimiterOptions Global { get; set; } = Bucket(400, 200);
    public TokenBucketRateLimiterOptions Ip { get; set; } = Bucket(300, 150);
    public TokenBucketRateLimiterOptions Authentication { get; set; } = Bucket(12, 2);
    public TokenBucketRateLimiterOptions Account { get; set; } = Bucket(40, 20);
    public TokenBucketRateLimiterOptions Reads { get; set; } = Bucket(12, 4);
    public TokenBucketRateLimiterOptions Tickets { get; set; } = Bucket(4, 1, 5);
    public TokenBucketRateLimiterOptions Messages { get; set; } = Bucket(20, 10);

    public IEnumerable<TokenBucketRateLimiterOptions> Buckets => [Global, Ip, Authentication, Account, Reads, Tickets, Messages];
    // Bucket: Tạo cấu hình token bucket có burst, tốc độ nạp và không xếp hàng để dùng cho từng nhóm lưu lượng.
    private static TokenBucketRateLimiterOptions Bucket(int burst, int tokens, int seconds = 1) => new()
    {
        TokenLimit = burst, TokensPerPeriod = tokens, ReplenishmentPeriod = TimeSpan.FromSeconds(seconds),
        QueueLimit = 0, AutoReplenishment = true
    };

    // IsValid: Kiểm ngưỡng kết nối, request và token bucket khi khởi động, tránh cấu hình bảo vệ không hợp lệ.
    public bool IsValid() => MaxSocketsPerAccount is >= 1 and <= 8 && MaxSockets >= MaxSocketsPerAccount && MaxSockets <= 4096 &&
        MaxHttpInFlight is >= 1 and <= 256 && MaxPendingTickets is >= 1 and <= 4096 &&
        Buckets.All(b => b is not null && b.TokenLimit > 0 && b.TokensPerPeriod > 0 && b.TokensPerPeriod <= b.TokenLimit &&
            b.ReplenishmentPeriod >= TimeSpan.FromMilliseconds(100) && b.ReplenishmentPeriod <= TimeSpan.FromHours(1) &&
            b.QueueLimit == 0 && b.AutoReplenishment);
}

// Process-local limits: REST and every socket of an account share the same budgets.
public sealed class TrafficLimits : IDisposable
{
    private readonly TokenBucketRateLimiter _global;
    private readonly PartitionedRateLimiter<(string Address, bool Authentication)> _ips;
    private readonly PartitionedRateLimiter<(Guid Account, string Lane)> _accounts;
    private readonly ConcurrencyLimiter _http;
    private readonly ConcurrencyLimiter _sockets;
    private readonly PartitionedRateLimiter<Guid> _accountSockets;

    /// <summary>
    /// Khởi tạo limiter toàn cục, theo IP/tài khoản và số request/socket đồng thời từ cấu hình đã được kiểm tra khi
    /// startup.
    /// </summary>
    public TrafficLimits(IOptions<TrafficLimitsOptions> options)
    {
        var config = options.Value;
        _global = new(config.Global);
        _ips = PartitionedRateLimiter.Create<(string Address, bool Authentication), (string, bool)>(key =>
            RateLimitPartition.GetTokenBucketLimiter(key, _ => key.Authentication ? config.Authentication : config.Ip));
        _accounts = PartitionedRateLimiter.Create<(Guid Account, string Lane), (Guid, string)>(key =>
            RateLimitPartition.GetTokenBucketLimiter(key, _ => key.Lane switch
            {
                "reads" => config.Reads, "tickets" => config.Tickets, "messages" => config.Messages, _ => config.Account
            }));
        _http = new(new() { PermitLimit = config.MaxHttpInFlight, QueueLimit = 0 });
        _sockets = new(new() { PermitLimit = config.MaxSockets, QueueLimit = 0 });
        _accountSockets = PartitionedRateLimiter.Create<Guid, Guid>(account => RateLimitPartition.GetConcurrencyLimiter(account,
            _ => new() { PermitLimit = config.MaxSocketsPerAccount, QueueLimit = 0 }));
    }

    // CheckAccount: Tiêu hạn mức của một tài khoản theo lane trước endpoint hoặc message; các socket cùng tài khoản chia sẻ ngân sách trên instance.
    public void CheckAccount(Guid account, string lane = "account")
    {
        using var lease = _accounts.AttemptAcquire((account, lane));
        Require(lease, "RATE_LIMITED");
    }

    // CheckAddress: Kiểm hạn mức IP, nhánh auth và toàn hệ thống trước xử lý HTTP để hạn chế spam.
    public void CheckAddress(string address, bool authentication = false)
    {
        if (authentication)
        {
            using var auth = _ips.AttemptAcquire((address, true));
            Require(auth, "RATE_LIMITED");
        }
        using var ip = _ips.AttemptAcquire((address, false));
        Require(ip, "RATE_LIMITED");
        CheckGlobal();
    }

    // CheckMessage: Áp dụng đồng thời budget tài khoản, message và global cho mỗi message socket được nhận.
    public void CheckMessage(Guid account)
    {
        CheckAccount(account);
        CheckAccount(account, "messages");
        CheckGlobal();
    }

    // CheckGlobal: Tiêu token toàn process để mọi kênh request cùng chịu trần lưu lượng.
    private void CheckGlobal()
    {
        using var global = _global.AttemptAcquire();
        Require(global, "SERVER_BUSY");
    }

    // EnterHttp: Giành lease giới hạn số công việc HTTP/WS đang xử lý; caller phải dispose sau khi xong để trả slot.
    public RateLimitLease EnterHttp()
    {
        var lease = _http.AttemptAcquire();
        if (lease.IsAcquired) return lease;
        lease.Dispose();
        throw Rejected("SERVER_BUSY", 1);
    }

    // OpenSocket: Giành lease số socket theo tài khoản và toàn instance trước khi accept kết nối WebSocket.
    public IDisposable OpenSocket(Guid account)
    {
        var own = _accountSockets.AttemptAcquire(account);
        if (!own.IsAcquired) { own.Dispose(); throw Rejected("SOCKET_LIMIT", 5); }
        var global = _sockets.AttemptAcquire();
        if (global.IsAcquired) return new SocketLease(own, global);
        own.Dispose(); global.Dispose();
        throw Rejected("SOCKET_LIMIT", 5);
    }

    /// <summary>
    /// Giữ cả slot socket toàn hệ thống và theo tài khoản; Dispose giải phóng hai lease khi kết nối đóng.
    /// </summary>
    private sealed class SocketLease(RateLimitLease account, RateLimitLease global) : IDisposable
    {
        // Dispose: Trả cả slot socket tài khoản và global khi kết nối đóng để không rò hạn mức kết nối.
        public void Dispose() { account.Dispose(); global.Dispose(); }
    }

    // Require: Chuyển lease bị từ chối thành lỗi 429 cùng Retry-After dùng chung cho các hạn mức.
    private static void Require(RateLimitLease lease, string code)
    {
        if (!lease.IsAcquired)
            throw Rejected(code, lease.TryGetMetadata(MetadataName.RetryAfter, out var delay) ? Math.Max(1, (int)Math.Ceiling(delay.TotalSeconds)) : 1);
    }

    // Rejected: Tạo lỗi rate limit thống nhất để REST middleware và socket trả thời gian chờ cho client.
    public static ApiException Rejected(string code, int seconds) => new(429, code,
        "Too many requests or connections. Retry after the indicated delay.", new { retryAfterSeconds = seconds }, seconds);

    // Dispose: Giải phóng limiter khi singleton kết thúc; không ghi dữ liệu hoặc thay đổi quyền tài khoản.
    public void Dispose()
    {
        _global.Dispose(); _ips.Dispose(); _accounts.Dispose(); _http.Dispose(); _sockets.Dispose(); _accountSockets.Dispose();
    }
}
