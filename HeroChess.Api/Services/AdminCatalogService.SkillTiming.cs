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

/// <summary>
/// Phần quản trị timer của AdminCatalogService: đọc trường được sửa, kiểm revision/tham số và ghi audit cập nhật.
/// </summary>
public sealed partial class AdminCatalogService
{
    // ListSkillTimingsAsync: Liệt kê các timer đang hỗ trợ chỉnh của command/faction skill và Hero trait cho AdminWeb.
    public async Task<IReadOnlyList<AdminSkillTimingDto>> ListSkillTimingsAsync(CancellationToken ct)
    {
        var factions = await db.Factions.AsNoTracking().ToDictionaryAsync(f => f.Id, f => f.Code, ct);
        var heroes = await db.Heroes.AsNoTracking().Where(h => h.TraitId != null && !h.Code.StartsWith("dev-"))
            .Select(h => new { h.TraitId, h.Name }).ToListAsync(ct);
        var skills = await db.TeamSkills.AsNoTracking().Where(s => !s.IsTestFixture && !s.Code.StartsWith("dev-"))
            .OrderBy(s => s.Name).ToListAsync(ct);
        var traits = await db.HeroTraits.AsNoTracking().OrderBy(t => t.Name).ToListAsync(ct);
        return skills.Select(s => TimingDto(s.Id, "team", s.Code, s.Name, s.ImplementationKey, s.Parameters,
                s.CooldownTurns, s.FactionId.HasValue ? factions.GetValueOrDefault(s.FactionId.Value) : null, [], s.MaxUses))
            .Concat(traits.Select(t => TimingDto(t.Id, "hero", t.Code, t.Name, t.ImplementationKey, t.Parameters, null, null,
                heroes.Where(h => h.TraitId == t.Id).Select(h => h.Name).Distinct().OrderBy(n => n).ToArray()))).ToArray();
    }

    // UpdateSkillTimingAsync: Khóa catalog skill, so revision, kiểm timer và ghi audit; chỉ sửa catalog, giữ snapshot trận cũ.
    public async Task<AdminSkillTimingDto> UpdateSkillTimingAsync(Guid actorId, string kind, Guid id,
        AdminSkillTimingUpdateRequest request, CancellationToken ct)
    {
        if (kind is not ("team" or "hero")) throw new ApiException(400, "INVALID_SKILL_KIND", "Use team or hero.");
        if (string.IsNullOrWhiteSpace(request.Reason) || request.Reason.Length > 500 || request.Values is null || request.Values.Count == 0)
            throw new ApiException(400, "INVALID_SKILL_TIMING", "Provide changed timer values and a reason of at most 500 characters.");
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        TeamSkill? skill = null; HeroTrait? trait = null;
        if (kind == "team") skill = await db.TeamSkills.FromSqlInterpolated($"SELECT * FROM hero_chess.team_skill WHERE id={id} FOR UPDATE").SingleOrDefaultAsync(ct);
        else trait = await db.HeroTraits.FromSqlInterpolated($"SELECT * FROM hero_chess.hero_trait WHERE id={id} FOR UPDATE").SingleOrDefaultAsync(ct);
        if (skill is null && trait is null) throw new ApiException(404, "SKILL_NOT_FOUND", "The skill was not found.");
        var key = skill?.ImplementationKey ?? trait!.ImplementationKey;
        var parameters = skill?.Parameters ?? trait!.Parameters;
        var before = TimingDto(id, kind, skill?.Code ?? trait!.Code, skill?.Name ?? trait!.Name, key, parameters, skill?.CooldownTurns, null, [], skill?.MaxUses);
        if (request.Revision != before.Revision) throw new ApiException(409, "SKILL_TIMING_CHANGED", "This skill changed. Reload before saving.");
        var rules = await db.Rulesets.AsNoTracking().Where(r => r.IsActive).Select(r => r.Config).SingleAsync(ct);
        if (SkillTiming.Version(rules.RootElement) != 2) throw new ApiException(409, "SKILL_TIMING_VERSION_REQUIRED", "Enable skill timing version 2 before tuning timers.");
        var values = JsonNode.Parse(parameters.RootElement.GetRawText()) as JsonObject
            ?? throw new ApiException(400, "INVALID_SKILL_CONFIG", "Skill parameters must be an object.");
        var cooldown = skill?.CooldownTurns ?? 0;
        foreach (var (field, value) in request.Values)
        {
            var timer = before.Timers.SingleOrDefault(t => t.Key == field);
            if (timer is null || value < timer.Min || value > timer.Max)
                throw new ApiException(400, "INVALID_SKILL_TIMING", "A timer is unsupported or outside its permitted range.");
            if (kind == "team" && field == "cooldownTurns") cooldown = (short)value;
            else if (field == "maxUses") skill!.MaxUses = (short)value;
            else values[field] = value;
        }
        var changed = JsonDocument.Parse(values.ToJsonString());
        if (!(kind == "team" ? SkillTiming.ValidCommand(key, cooldown, changed.RootElement) : SkillTiming.ValidHero(key, changed.RootElement)))
            throw new ApiException(400, "INVALID_SKILL_CONFIG", key == FactionSkillHandler.Forecast ? "Lam Son cooldown must exceed support duration." : "Invalid timers. Tran Thu Do requires duration >= 2 and cooldown > duration.");
        if (skill is not null) { skill.CooldownTurns = (short)cooldown; skill.Parameters = changed; }
        else
        {
            trait!.Parameters = changed;
            await RepriceTraitAsync(actorId, trait, parameters, request.Reason.Trim(), ct);
        }
        if (skill != null && key == FactionSkillHandler.Forecast && ReleaseBalance.LamSonError(skill) is { } badTimer)
            throw new ApiException(422, "INVALID_LAM_SON", $"Lam Sơn cần sửa {badTimer}.");
        if (skill != null && key == FactionSkillHandler.Forecast && !parameters.RootElement.TryGetProperty("supportTurns", out _))
            skill.Description = ReleaseBalance.LamSonDescription;
        var after = TimingDto(id, kind, before.Code, before.Name, key, changed, skill?.CooldownTurns, null, [], skill?.MaxUses);
        audit.Write(actorId, "skill.timing.update", kind == "team" ? "team_skill" : "hero_trait", id.ToString("D"),
            new { before.Timers, before.Revision }, new { after.Timers, after.Revision }, request.Reason.Trim());
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return (await ListSkillTimingsAsync(ct)).Single(s => s.Kind == kind && s.Id == id);
    }

    // TimingDto: Tạo trường timer và revision từ cấu hình hiện tại để form admin chỉ cho sửa tham số handler hỗ trợ.
    private static AdminSkillTimingDto TimingDto(Guid id, string kind, string code, string name, string key,
        JsonDocument parameters, short? cooldown, string? faction, IReadOnlyList<string> heroes, short? maxUses = null)
    {
        var fields = new List<AdminSkillTimerDto>();
        var team = kind == "team";
        if (team && key is SkillKeys.Thanh or SkillKeys.Rao or SkillKeys.Khien or FactionSkillHandler.Trap or FactionSkillHandler.Forecast or FactionSkillHandler.Rally ||
            !team && key is SkillKeys.QuangTrungSpecialMove or SkillKeys.ThDTuongCoc or SkillKeys.LeLaiSwapGeneral or SkillKeys.TranThuDoGeneralShield)
            Add("cooldownTurns", "Hồi chiêu");
        if (team && key is SkillKeys.Thanh or SkillKeys.Rao or SkillKeys.Khien or FactionSkillHandler.Trap or FactionSkillHandler.Rally ||
            !team && key is SkillKeys.ThDTuongCoc or SkillKeys.TranThuDoGeneralShield)
            Add("durationTurns", "Thời gian tồn tại");
        if (team && key == FactionSkillHandler.Trap) Add("rootDurationTurns", "Thời gian khóa chân");
        if (team && key == FactionSkillHandler.Forecast)
        {
            Add("supportTurns", "Hiệu lực tính cả lượt kích hoạt");
            fields.Add(new("maxUses", "Số lần sử dụng mỗi trận", maxUses, 1, 10));
        }
        var revision = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes($"{key}|{cooldown}|{maxUses}|{parameters.RootElement.GetRawText()}")));
        return new(id, kind, code, name, faction, heroes, fields, revision,
            key == FactionSkillHandler.Forecast ? "Hồi chiêu phải dài hơn hiệu lực. Sau khi dùng chỉ được đi quân. Nhập catalog vào nháp và phát hành để áp dụng." :
            key == SkillKeys.TranThuDoGeneralShield ? "Khiên tồn tại ít nhất 2 lượt; hồi chiêu phải lớn hơn thời gian tồn tại." : null);

        // Thêm mô tả một trường timer vào form chỉnh sửa, lấy giá trị từ cooldown/tham số và giới hạn riêng của loại skill.
        void Add(string field, string label)
        {
            int? value = team && field == "cooldownTurns" ? cooldown :
                SkillTiming.Positive(parameters.RootElement, field, out var number) ? number : null;
            fields.Add(new(field, label, value, key == SkillKeys.TranThuDoGeneralShield && field == "durationTurns" ? 2 : 1, field == "supportTurns" ? 15 : short.MaxValue));
        }
    }
}
