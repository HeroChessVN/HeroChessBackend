// Vai trò file: Tạo fingerprint nội dung để phát hiện catalog thay đổi giữa lúc ghép trận và confirm.
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using HeroChess.Api.Data;
using Microsoft.EntityFrameworkCore;

namespace HeroChess.Api.Services;

/// <summary>
/// Tạo fingerprint SHA-256 từ nội dung ảnh hưởng gameplay để phát hiện catalog đổi giữa lúc tìm trận và xác nhận đội
/// hình.
/// </summary>
public sealed class CatalogVersionService
{
    // ComputeAsync: Đọc các trường hero/skill còn dùng trong trận, sắp xếp ổn định, serialize và hash SHA-256.
    public async Task<string> ComputeAsync(AppDbContext db, CancellationToken ct, bool includeHeroTraits = true)
    {
        var enabled = db.Heroes.AsNoTracking().Where(x => x.IsEnabled).OrderBy(x => x.Id);
        object heroes = includeHeroTraits ? await enabled
            .Select(x => new { x.Id, x.ClassCode, x.SetupPoints, x.AssetKey, x.TraitId,
                TraitKind = x.Trait == null ? null : x.Trait.Kind,
                TraitKey = x.Trait == null ? null : x.Trait.ImplementationKey,
                TraitParameters = x.Trait == null ? null : x.Trait.Parameters }).ToArrayAsync(ct) :
            await enabled.Select(x => new { x.Id, x.ClassCode, x.SetupPoints, x.AssetKey }).ToArrayAsync(ct);
        var skills = await db.TeamSkills.AsNoTracking().Where(x => x.IsEnabled).OrderBy(x => x.Id)
            .Select(x => new { x.Id, x.ImplementationKey, x.Parameters, x.Eligibility, x.MaxUses, x.CooldownTurns }).ToArrayAsync(ct);
        var activeRules = await db.Rulesets.AsNoTracking().Where(x => x.IsActive).OrderBy(x => x.Id)
            .Select(x => new { x.Id, x.Config }).ToArrayAsync(ct);
        var timing = activeRules.Select(x => new { x.Id, version = Rules.Skills.SkillTiming.Version(x.Config.RootElement) });
        var bytes = Encoding.UTF8.GetBytes(JsonSerializer.Serialize(new { heroes, skills, timing }, Infrastructure.GameJson.Options));
        return "sha256:" + Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();
    }
}
