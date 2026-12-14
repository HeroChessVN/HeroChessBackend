using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using HeroChess.Api.Data;
using HeroChess.Api.Infrastructure;
using HeroChess.Contracts;
using HeroChess.Rules.Skills;
using Microsoft.EntityFrameworkCore;

namespace HeroChess.Api.Services;

public sealed partial class AdminCatalogService
{
    private static string Revision(object item) =>
        Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(item, GameJson.Options)));

    /// <summary>Tra cứu cả nội dung đang soạn và SP trong phiên bản người chơi đang dùng.</summary>
    public async Task<object> WorkshopAsync(CancellationToken ct)
    {
        var characters = await db.HistoricalCharacters.AsNoTracking().OrderBy(c => c.Name).ToArrayAsync(ct);
        var traits = await db.HeroTraits.AsNoTracking().OrderBy(t => t.Name).ToArrayAsync(ct);
        var heroes = await db.Heroes.AsNoTracking().Include(h => h.Trait).Where(h => !h.IsTestFixture && !h.Code.StartsWith("dev-"))
            .OrderBy(h => h.Name).ToArrayAsync(ct);
        var active = await ReleaseBalance.PublishedAsync(db, ct);
        var live = active?.Heroes.Where(h => h.IsEnabled).ToDictionary(h => h.Id);
        var maximum = await HeroSpMaximumAsync(ct);
        return new
        {
            characters, maximum, templates = HeroBalance.Templates, baseSp = HeroBalance.Base,
            traits = traits.Select(t => new { t.Id, t.Code, t.Name, t.Description, t.ImplementationKey, t.Parameters, revision = Revision(t),
                heroId = heroes.FirstOrDefault(h => h.TraitId == t.Id)?.Id,
                estimate = HeroBalance.Estimate(HeroBalance.Templates.FirstOrDefault(m => m.Key == t.ImplementationKey)?.ClassCode ?? "", t.ImplementationKey, t.Parameters.RootElement, maximum) }),
            heroes = heroes.Select(h => new { h.Id, h.Name, h.ClassCode, h.CharacterId, h.TraitId, h.SetupPoints, h.IsEnabled,
                hasModel = AdminHeroModels.HasModel(h.Name, h.AssetKey), publishedSp = live?.GetValueOrDefault(h.Id)?.SetupPoints,
                estimate = HeroBalance.Estimate(h.ClassCode, h.Trait?.ImplementationKey, h.Trait?.Parameters.RootElement, maximum) })
        };
    }

    /// <summary>Tạo hoặc sửa tiểu sử chung. Mã định danh không đổi sau khi tạo.</summary>
    public async Task<Guid> SaveCharacterAsync(Guid actor, Guid? id, CharacterEdit request, CancellationToken ct)
    {
        var reason = AdminValidation.RequireReason(request.Reason);
        var name = AdminValidation.RequireName(request.Name);
        var code = AdminValidation.RequireCode(request.Code);
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var row = id == null ? new HistoricalCharacter { Id = Guid.NewGuid(), Code = code }
            : await db.HistoricalCharacters.FromSqlInterpolated($"SELECT * FROM hero_chess.historical_character WHERE id={id.Value} FOR UPDATE")
                .SingleOrDefaultAsync(ct) ?? throw new ApiException(404,"CHARACTER_NOT_FOUND","Character not found.");
        if (!string.Equals(row.Code, code, StringComparison.OrdinalIgnoreCase))
            throw new ApiException(400,"CHARACTER_CODE_IMMUTABLE","Character code cannot change.");
        if (await db.HistoricalCharacters.AnyAsync(c => c.Id != row.Id && (c.Code.ToUpper() == code || c.Name.ToUpper() == name.ToUpper()), ct))
            throw new ApiException(409,"CHARACTER_EXISTS","Character name or code already exists.");
        var before = id == null ? null : GameJson.Document(row);
        row.Name = name;
        row.Description = EmptyToNull(request.Description);
        if (id == null) db.HistoricalCharacters.Add(row);
        audit.Write(actor, id == null ? "character.create" : "character.update", "historical_character", row.Id.ToString(), before, row, reason);
        await SaveContentAsync(ct);
        await tx.CommitAsync(ct);
        return row.Id;
    }

    /// <summary>Tạo định nghĩa độc lập theo mẫu. Chỉ các tham số đã khai báo mới được phép thay đổi.</summary>
    public async Task<Guid> SaveTraitAsync(Guid actor, Guid? id, TraitEdit request, CancellationToken ct)
    {
        var reason = AdminValidation.RequireReason(request.Reason);
        var code = AdminValidation.RequireCode(request.Code);
        var name = AdminValidation.RequireName(request.Name);
        var template = HeroBalance.Templates.SingleOrDefault(t => t.Key == request.ImplementationKey)
            ?? throw new ApiException(422, "UNSUPPORTED_HERO_TRAIT", "Choose a supported mechanism.");
        if (request.Values == null || request.Values.Count != template.Fields.Length ||
            template.Fields.Any(f => !request.Values.TryGetValue(f.Key, out var n) || n < f.Min || n > f.Max))
            throw new ApiException(422, "HERO_PARAMETERS", "Supply exactly the supported integer fields within their limits.");
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var row = id == null ? new HeroTrait { Id = Guid.NewGuid(), Code = code, Kind = template.Kind, ImplementationKey = template.Key }
            : await db.HeroTraits.FromSqlInterpolated($"SELECT * FROM hero_chess.hero_trait WHERE id={id.Value} FOR UPDATE")
                .SingleOrDefaultAsync(ct) ?? throw new ApiException(404, "TRAIT_NOT_FOUND", "Trait not found.");
        if (id != null && request.Revision != Revision(row))
            throw new ApiException(409, "STALE_REVISION", "Reload the latest trait before editing.");
        if (!string.Equals(row.Code, code, StringComparison.OrdinalIgnoreCase) || row.ImplementationKey != template.Key)
            throw new ApiException(400, "TRAIT_IMMUTABLE", "Duplicate this trait to change its code or mechanism.");
        if (await db.HeroTraits.AnyAsync(t => t.Id != row.Id && t.Code.ToUpper() == code, ct))
            throw new ApiException(409, "TRAIT_CODE_EXISTS", "Trait code already exists.");
        var before = id == null ? null : GameJson.Document(row);
        var parameters = JsonNode.Parse(row.Parameters.RootElement.GetRawText())!.AsObject();
        foreach (var (field, number) in request.Values) parameters[field] = number;
        var previous = row.Parameters;
        row.Parameters = GameJson.Document(parameters);
        if (!SkillTiming.ValidHero(template.Key, row.Parameters.RootElement))
            throw new ApiException(422, "HERO_TIMING", "Check cooldown and duration. General shield needs cooldown greater than duration.");
        row.Name = name;
        row.Description = EmptyToNull(request.Description);
        if (id == null) db.HeroTraits.Add(row);
        else await RepriceTraitAsync(actor, row, previous, reason, ct);
        audit.Write(actor, id == null ? "trait.create" : "trait.update", "hero_trait", row.Id.ToString(), before, row, reason);
        await SaveContentAsync(ct);
        await tx.CommitAsync(ct);
        return row.Id;
    }

    /// <summary>Không xóa dữ liệu còn được Hero hoặc snapshot phiên bản tham chiếu.</summary>
    public async Task RemoveContentAsync(Guid actor, Guid id, bool trait, string reason, CancellationToken ct)
    {
        var text = AdminValidation.RequireReason(reason);
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        object row = trait
            ? await db.HeroTraits.FromSqlInterpolated($"SELECT * FROM hero_chess.hero_trait WHERE id={id} FOR UPDATE")
                .SingleOrDefaultAsync(ct) ?? throw new ApiException(404, "TRAIT_NOT_FOUND", "Trait not found.")
            : await db.HistoricalCharacters.FromSqlInterpolated($"SELECT * FROM hero_chess.historical_character WHERE id={id} FOR UPDATE")
                .SingleOrDefaultAsync(ct) ?? throw new ApiException(404, "CHARACTER_NOT_FOUND", "Character not found.");
        var field = trait ? "traitId" : "characterId";
        if (await db.Heroes.AnyAsync(h => (trait ? h.TraitId : h.CharacterId) == id, ct) ||
            await db.Database.SqlQuery<bool>($"SELECT EXISTS (SELECT 1 FROM hero_chess.game_release r, jsonb_array_elements(r.balance_snapshot->'heroes') h WHERE h->>{field}={id.ToString()}) AS \"Value\"").SingleAsync(ct))
            throw new ApiException(409, "CONTENT_IN_USE", "A hero or version still references this record.");
        db.Remove(row);
        audit.Write(actor, trait ? "trait.delete" : "character.delete", trait ? "hero_trait" : "historical_character", id.ToString(), before: row, reason: text);
        await SaveContentAsync(ct);
        await tx.CommitAsync(ct);
    }

    private async Task SaveContentAsync(CancellationToken ct)
    {
        try { await db.SaveChangesAsync(ct); }
        catch (DbUpdateException e) when (e.InnerException is Npgsql.PostgresException { SqlState: "23505" or "23503" })
        {
            throw new ApiException(409, "CONTENT_CONFLICT", "The identifier or assignment is unavailable. Reload the catalog.");
        }
    }

    // Cả màn hình Trait và màn hình thời lượng đều có thể làm thay đổi điểm.
    private async Task RepriceTraitAsync(Guid actor, HeroTrait trait, JsonDocument previous, string reason, CancellationToken ct)
    {
        var template = HeroBalance.Templates.SingleOrDefault(t => t.Key == trait.ImplementationKey);
        if (template == null || !template.Fields.Any(f =>
                (SkillTiming.Positive(previous.RootElement, f.Key, out var old) ? old : f.DefaultValue) !=
                (SkillTiming.Positive(trait.Parameters.RootElement, f.Key, out var next) ? next : f.DefaultValue))) return;

        // Form Hero khóa Hero trước Trait. Không chờ khóa theo thứ tự ngược lại.
        Hero? hero;
        try
        {
            hero = await db.Heroes.FromSqlInterpolated($"SELECT * FROM hero_chess.hero WHERE trait_id={trait.Id} FOR UPDATE NOWAIT")
                .SingleOrDefaultAsync(ct);
        }
        catch (Npgsql.PostgresException e) when (e.SqlState == Npgsql.PostgresErrorCodes.LockNotAvailable)
        {
            throw new ApiException(409, "STALE_REVISION", "This hero is being edited. Reload and try again.");
        }
        if (hero == null) return;
        var before = hero.SetupPoints;
        hero.SetupPoints = HeroBalance.Price(hero.ClassCode, trait, await HeroSpMaximumAsync(ct));
        if (before != hero.SetupPoints)
            audit.Write(actor, "hero.sp.trait", "hero", hero.Id.ToString(), new { setupPoints = before },
                new { hero.SetupPoints, hero.TraitId }, reason);
    }

    private async Task<HeroTrait?> CheckTraitAsync(Hero hero, CancellationToken ct)
    {
        if (hero.TraitId is not Guid id) return null;
        var trait = await db.HeroTraits.FromSqlInterpolated($"SELECT * FROM hero_chess.hero_trait WHERE id={id} FOR UPDATE")
            .SingleOrDefaultAsync(ct) ?? throw new ApiException(422, "TRAIT_NOT_FOUND", "The trait does not exist.");
        if (!HeroBalance.Templates.Any(t => t.Key == trait.ImplementationKey && t.Kind == trait.Kind && t.ClassCode == hero.ClassCode))
            throw new ApiException(422, "HERO_TRAIT_CLASS", "Choose a trait for this class.");
        if (await db.Heroes.AnyAsync(h => h.Id != hero.Id && h.TraitId == id, ct))
            throw new ApiException(409, "TRAIT_IN_USE", "Duplicate the trait to use it on another hero.");
        return trait;
    }
}
