// Vai trò file: Điểm vào ứng dụng, tương tự main + cấu hình Spring Boot: đăng ký DI, middleware, endpoint và các worker nền.
using HeroChess.Api.Auth;
using HeroChess.Api.Data;
using HeroChess.Api.Data.Bootstrap;
using HeroChess.Api.Infrastructure;
using HeroChess.Api.Services;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.HttpOverrides;
using System.Net;
using Microsoft.EntityFrameworkCore;
using Microsoft.OpenApi;

// Top-level statements: compiler sinh Main; builder gom cấu hình, logging và DI trước khi tạo app.
var builder = WebApplication.CreateBuilder(args);
builder.Logging.ClearProviders();
builder.Logging.AddConsole();
builder.Logging.AddDebug();

builder.Services.AddControllers(o => o.Filters.Add<GameplayClientCompatibility>());
builder.Services.AddEndpointsApiExplorer();
// Swagger Development có Bearer scheme để test protected API trực tiếp sau khi login.
builder.Services.AddSwaggerGen(options =>
{
    options.AddSecurityDefinition("Bearer", new OpenApiSecurityScheme
    {
        Type = SecuritySchemeType.Http,
        Scheme = "bearer",
        BearerFormat = "Bearer",
        Description = "Dán accessToken nhận từ POST /api/v1/auth/login."
    });
    options.AddSecurityRequirement(document => new OpenApiSecurityRequirement
    {
        [new OpenApiSecuritySchemeReference("Bearer", document, null)] = []
    });
});
builder.Services.AddAuthorization(AccountPolicies.Configure);
builder.Services.AddScoped<Microsoft.AspNetCore.Authorization.IAuthorizationHandler, AccountAuthorizationHandler>();
builder.Services.AddHttpContextAccessor();
builder.Services.AddOptions<TrafficLimitsOptions>().Bind(builder.Configuration.GetSection("TrafficLimits"))
    .Validate(o => o.IsValid(), "TrafficLimits must have positive bounded quotas, automatic replenishment and no waiting queues.")
    .ValidateOnStart();
builder.Services.AddSingleton<TrafficLimits>();
builder.Services.Configure<ForwardedHeadersOptions>(options =>
{
    options.ForwardedHeaders = ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto;
    options.ForwardLimit = 1;
    foreach (var proxy in builder.Configuration.GetSection("ReverseProxy:KnownProxies").Get<string[]>() ?? [])
        options.KnownProxies.Add(IPAddress.Parse(proxy));
});

var connectionString = builder.Configuration.GetConnectionString("DefaultConnection");
if (string.IsNullOrWhiteSpace(connectionString))
    throw new InvalidOperationException("Missing ConnectionStrings:DefaultConnection. Set it with .NET User Secrets or an environment variable.");
// Scoped DbContext: mỗi request/scope có unit of work riêng; không chia sẻ context giữa thread.
builder.Services.AddDbContext<AppDbContext>(options => options.UseNpgsql(connectionString));
builder.Services.Configure<DatabaseBootstrapOptions>(builder.Configuration.GetSection("DatabaseBootstrap"));
builder.Services.Configure<OnboardingOptions>(builder.Configuration.GetSection("Onboarding"));
builder.Services.AddOptions<AccountEmailOptions>().Bind(builder.Configuration.GetSection("AccountEmail"))
    .Validate(o => o.IsValid(), "AccountEmail requires SMTP credentials, an HTTPS public origin and a confirmation rollout timestamp.")
    .ValidateOnStart();
builder.Services.AddSingleton<AccountEmailFilter>();
builder.Services.AddHostedService<DatabaseBootstrapHostedService>();

// Identity cung cấp register/login/refresh và bearer token; UserStore là adapter lưu trữ tùy chỉnh.
builder.Services.AddIdentityApiEndpoints<User>(options =>
{
    options.User.RequireUniqueEmail = true;
    options.SignIn.RequireConfirmedEmail = false;
    options.SignIn.RequireConfirmedAccount = builder.Configuration.GetValue<bool>("AccountEmail:Enabled");
    options.Password.RequiredLength = 8;
    options.Password.RequireNonAlphanumeric = false;
}).AddDefaultTokenProviders();
builder.Services.Configure<DataProtectionTokenProviderOptions>(o => o.TokenLifespan = TimeSpan.FromMinutes(30));
builder.Services.AddScoped<IUserConfirmation<User>, AccountEmailConfirmation>();
builder.Services.AddTransient<IEmailSender<User>, AccountEmailSender>();
builder.Services.AddScoped<IUserStore<User>, UserStore>();
builder.Services.AddScoped<SignInManager<User>, SingleSessionSignInManager>();
builder.Services.AddScoped<IUserClaimsPrincipalFactory<User>, UserClaimsPrincipalFactory>();
builder.Services.AddScoped<ICurrentUser, CurrentUser>();
builder.Services.AddScoped<PlayerProfileService>();
builder.Services.AddSingleton<HeroNameLookup>();
builder.Services.AddScoped<LineupValidator>();
builder.Services.AddScoped<LineupService>();
builder.Services.AddScoped<GameReleaseService>();
builder.Services.Configure<MatchmakingOptions>(builder.Configuration.GetSection("Matchmaking"));
var matchRuntime = builder.Configuration.GetSection("MatchRuntime");
builder.Services.AddOptions<MatchRuntimeOptions>().Bind(matchRuntime)
    .PostConfigure(o =>
    {
        if (matchRuntime.GetSection(nameof(o.UpgradedBotDifficulties)).Get<string[]>() is null)
            o.UpgradedBotDifficulties = ["easy", "medium", "hard"];
    })
    .Validate(o => o.BotWorkerCount is 1 or 2, "MatchRuntime:BotWorkerCount must be 1 or 2.")
    .Validate(o => o.UpgradedBotDifficulties is not null && o.UpgradedBotDifficulties.All(x => x is "easy" or "medium" or "hard"),
        "MatchRuntime:UpgradedBotDifficulties only accepts easy, medium, hard.")
    .Validate(o => o.BotQueueCapacity is >= 1 and <= 4096, "MatchRuntime:BotQueueCapacity must be between 1 and 4096.")
    .ValidateOnStart();
builder.Services.AddBotObservability(builder.Configuration);
// Singleton sống cùng process. Các worker dùng IServiceScopeFactory để lấy service scoped cho từng công việc.
builder.Services.AddSingleton(TimeProvider.System);
builder.Services.AddSingleton<MatchLockRegistry>();
builder.Services.AddSingleton<CatalogVersionService>();
builder.Services.AddSingleton<MatchmakingService>();
builder.Services.AddSingleton<WsTicketService>();
builder.Services.AddSingleton<MatchConnectionHub>();
builder.Services.AddSingleton<BotTurnScheduler>();
builder.Services.AddSingleton<RewardPolicy>();
builder.Services.AddSingleton<RatingPolicy>();
builder.Services.AddScoped<MatchSelectionService>();
builder.Services.AddScoped<MatchSelectionLifetime>();
builder.Services.AddScoped<MatchReadService>();
builder.Services.AddSingleton<HeroChess.Rules.Skills.CommandSkillRegistry>(sp =>
    new HeroChess.Rules.Skills.CommandSkillRegistry(new HeroChess.Rules.Skills.ICommandSkillHandler[]
    {
        new HeroChess.Rules.Skills.FactionSkillHandler(HeroChess.Rules.Skills.FactionSkillHandler.Trap),
        new HeroChess.Rules.Skills.FactionSkillHandler(HeroChess.Rules.Skills.FactionSkillHandler.Forecast),
        new HeroChess.Rules.Skills.FactionSkillHandler(HeroChess.Rules.Skills.FactionSkillHandler.Rally),
        // Step 6: Thành and Rào Command Skills
        new HeroChess.Rules.Skills.ThanhHandler(),
        new HeroChess.Rules.Skills.RaoHandler(),
        new HeroChess.Rules.Skills.KhienHandler(),
    }));
builder.Services.AddScoped<HeroChess.Rules.Skills.CommandSkillDispatcher>();
builder.Services.AddScoped<MatchCommandService>();
builder.Services.AddScoped<SettlementService>();
builder.Services.AddScoped<MatchHistoryService>();
builder.Services.AddScoped<RankingService>();
builder.Services.AddScoped<ShopService>();
builder.Services.AddScoped<BoardCosmeticService>();
builder.Services.AddScoped<PieceCosmeticService>();
builder.Services.AddScoped<AdminService>();
builder.Services.AddScoped<AdminAuditWriter>();
builder.Services.AddScoped<AdminCatalogService>();
builder.Services.AddScoped<AdminShopService>();
builder.Services.AddScoped<AdminPlayerService>();
builder.Services.AddScoped<AdminMatchService>();
builder.Services.AddScoped<AdminAnalyticsService>();
builder.Services.AddScoped<AdminGiftCodeService>();
builder.Services.AddScoped<AdminAccountService>();
builder.Services.AddScoped<ShopCatalogService>();
// Worker startup phục hồi trận; các BackgroundService sau đó theo dõi bot, timeout và việc cần retry.
builder.Services.AddHostedService<MatchRecoveryHostedService>();
builder.Services.AddHostedService(sp => sp.GetRequiredService<BotTurnScheduler>());
builder.Services.AddHostedService<MatchTimeoutHostedService>();
builder.Services.AddSingleton<MatchMaintenanceHostedService>();
builder.Services.AddHostedService(sp => sp.GetRequiredService<MatchMaintenanceHostedService>());

// Data Protection key lưu ra đĩa để token không mất khả năng đọc chỉ vì process restart.
var keyDirectory = Path.Combine(builder.Environment.ContentRootPath, "keys");
Directory.CreateDirectory(keyDirectory);
builder.Services.AddDataProtection().PersistKeysToFileSystem(new DirectoryInfo(keyDirectory)).SetApplicationName("HeroChess.Api");

var app = builder.Build();
using (var validationScope = app.Services.CreateScope())
    _ = validationScope.ServiceProvider.GetRequiredService<AppDbContext>().Model;

// Thứ tự middleware có ý nghĩa: bắt lỗi bao ngoài, xác thực trước phân quyền; WS là endpoint riêng.
app.UseMiddleware<ApiExceptionMiddleware>();
app.UseForwardedHeaders();
if (app.Environment.IsDevelopment()) { app.UseSwagger(); app.UseSwaggerUI(); }
else app.UseHttpsRedirection();
app.UseAuthentication();
app.UseMiddleware<TrafficLimitsMiddleware>();
app.UseAuthorization();
app.UseWebSockets(new WebSocketOptions { KeepAliveInterval = TimeSpan.FromSeconds(20), KeepAliveTimeout = TimeSpan.FromSeconds(20) });
app.MapGet("/", (HttpRequest request) => Results.Redirect("/react/" + request.QueryString));
app.MapGet("/index.html", (HttpRequest request) => Results.Redirect("/react/" + request.QueryString));
app.UseDefaultFiles();
app.UseStaticFiles();

// Readiness checks required gameplay and cosmetic schema before accepting traffic.
app.MapGet("/health/live", () => Results.Ok(new { status = "live" }));
app.MapGet("/health/ready", async (AppDbContext db, CancellationToken cancellationToken) =>
{
    try
    {
        var roomSchemaReady = await db.Database.SqlQueryRaw<bool>("""
            SELECT (to_regclass('hero_chess.custom_room') IS NOT NULL
                AND to_regclass('hero_chess.custom_room_member') IS NOT NULL
                AND to_regclass('hero_chess.custom_room_rematch') IS NOT NULL
                AND to_regclass('hero_chess.board_cosmetic') IS NOT NULL
                AND to_regclass('hero_chess.player_board_cosmetic') IS NOT NULL
                AND to_regclass('hero_chess.player_board_loadout') IS NOT NULL
                AND to_regclass('hero_chess.gameplay_parameter_policy') IS NOT NULL
                AND EXISTS (SELECT FROM information_schema.columns
                    WHERE table_schema='hero_chess' AND table_name='admin_permission' AND column_name='is_super_admin')
                AND to_regclass('hero_chess.piece_cosmetic') IS NOT NULL
                AND to_regclass('hero_chess.player_piece_cosmetic') IS NOT NULL
                AND to_regclass('hero_chess.player_piece_loadout') IS NOT NULL
                AND EXISTS (SELECT FROM information_schema.columns
                    WHERE table_schema='hero_chess' AND table_name='coin_transaction' AND column_name='piece_cosmetic_id')
                AND EXISTS (SELECT FROM information_schema.columns
                    WHERE table_schema='hero_chess' AND table_name='coin_transaction' AND column_name='board_cosmetic_id')) AS "Value"
            """).SingleAsync(cancellationToken);
        return roomSchemaReady
            ? Results.Ok(new { status = "ready", database = "connected" })
            : Results.Json(new { status = "not_ready", database = "schema_outdated" }, statusCode: 503);
    }
    catch
    {
        return Results.Json(new { status = "not_ready", database = "unavailable" }, statusCode: 503);
    }
});
// Gắn endpoint Identity, controller và socket vào routing; app.Run bắt đầu phục vụ.
app.MapGroup("/api/v1/auth").AddEndpointFilter((context, next) =>
    context.HttpContext.RequestServices.GetRequiredService<AccountEmailFilter>().InvokeAsync(context, next)).MapIdentityApi<User>();
app.MapControllers();
app.Map("/ws/v1", WebSocketEndpoint.HandleAsync);
app.Run();

// Expose Program cho WebApplicationFactory trong test; partial cho phép ghép với class Main do compiler sinh.
public partial class Program;
