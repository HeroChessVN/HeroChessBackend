using System.Text.Json;
using HeroChess.Api.Data;
using HeroChess.Api.Infrastructure;
using HeroChess.Api.Services;
using HeroChess.Contracts;
using HeroChess.Rules.Skills;
using Microsoft.EntityFrameworkCore;

// Công cụ vận hành qua SSH/DB credential, không phải endpoint đăng nhập hoặc cấp quyền.
if (args.Length == 0 || args[0] is not ("validate" or "publish" or "migrate"))
    throw new ArgumentException("Usage: ReleaseOps validate | migrate <29_game_release_prepare.sql> | publish <version> <authorized-admin-id>");
var connection = Environment.GetEnvironmentVariable("ConnectionStrings__DefaultConnection")
    ?? throw new InvalidOperationException("Set the database connection through the environment.");
await using var db = new AppDbContext(new DbContextOptionsBuilder<AppDbContext>().UseNpgsql(connection).Options);
if (args[0] == "migrate") {
    if (args.Length != 2 || Path.GetFileName(args[1]) != "29_game_release_prepare.sql") throw new ArgumentException("Use the reviewed Army v2 migration file.");
    var sql = await File.ReadAllTextAsync(args[1]);
    await db.Database.ExecuteSqlRawAsync(sql);
    Console.WriteLine(JsonSerializer.Serialize(new { migrated = true, sha256 = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(sql))).ToLowerInvariant() }));
    return;
}
var clock = TimeProvider.System;
var registry = new CommandSkillRegistry(new ICommandSkillHandler[] {
    new FactionSkillHandler(FactionSkillHandler.Trap), new FactionSkillHandler(FactionSkillHandler.Forecast),
    new FactionSkillHandler(FactionSkillHandler.Rally), new ThanhHandler(), new RaoHandler(), new KhienHandler()
});
var ruleset = await db.Rulesets.AsNoTracking().SingleAsync(r => r.IsActive);
var balance = await ReleaseBalance.CaptureAsync(db, default);
var errors = GameReleaseService.ValidateBalance(balance, SkillTiming.Version(ruleset.Config.RootElement)).ToList();
errors.AddRange(balance.Heroes.Where(h => h.IsEnabled && (h.SetupPoints > 10 || h.SetupPoints < (h.ClassCode == "GENERAL" ? 0 : 1))).Select(h => "HERO_SP:"+h.Id));
errors.AddRange(balance.Skills.Where(s => s.IsEnabled && !registry.IsRegistered(s.ImplementationKey)).Select(s => "UNSUPPORTED_COMMAND:"+s.Id));
if (errors.Count > 0) throw new InvalidOperationException(JsonSerializer.Serialize(errors));
if (args[0] == "validate") {
    Console.WriteLine(JsonSerializer.Serialize(new { valid = true, heroes = balance.Heroes.Count(h => h.IsEnabled), skills = balance.Skills.Count(s => s.IsEnabled) }));
    return;
}
if (args.Length != 3 || !Guid.TryParse(args[2], out var actor)) throw new ArgumentException("Version and authorized Admin ID are required.");
if (!await db.Admins.AnyAsync(a => a.Id == actor && a.Status == "active")) throw new InvalidOperationException("Active Admin is required.");
var permissions = await db.AdminPermissions.AsNoTracking().SingleOrDefaultAsync(p => p.AdminUserId == actor);
if (permissions is not null && !permissions.Permissions.Contains(AdminPermissions.Wildcard) && !permissions.Permissions.Contains(AdminPermissions.Ruleset))
    throw new InvalidOperationException("Admin needs ruleset permission.");
var audit = new AdminAuditWriter(db, clock);
var service = new GameReleaseService(db, audit, clock, new MatchConnectionHub(), registry);
var existing = (await service.ListAsync(default)).SingleOrDefault(r => r.Release.Version == args[1]);
if (existing?.Status == "published") {
    if ((await service.CurrentAsync(default))?.Id != existing.Release.Id) throw new InvalidOperationException("That release is published but is not current.");
    Console.WriteLine(JsonSerializer.Serialize(existing.Release, GameJson.Options));
    return;
}
var draft = existing ?? await service.CreateAsync(actor, new(args[1]), default);
draft = await service.UpdateAsync(actor, draft.Release.Id, new(draft.Revision, draft.Release.Configuration,
    draft.ParameterPolicy, "Army Builder bất đối xứng",
    "Xây đội hình 6–20 quân trong ngân sách 50 SP; tùy chỉnh thành phần và vị trí xuất phát. Đội hình cũ được giữ lại để sao chép và bố trí theo luật mới. Trận mới hòa khi đạt 150 hành động nếu chưa có kết quả kết thúc trực tiếp. Thông số và SP được chốt theo phiên bản luật. Yêu cầu client hỗ trợ Army v2; frontend 2D đã hỗ trợ, client Unity cần cập nhật.", "2.0.0"), default);
var published = await service.PublishAsync(actor, draft.Release.Id, new(draft.Revision), default);
Console.WriteLine(JsonSerializer.Serialize(published.Release, GameJson.Options));
