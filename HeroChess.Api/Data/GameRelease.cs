using System.Text.Json;

namespace HeroChess.Api.Data;

/// <summary>Bản luật/cân bằng độc lập; bản đã phát hành bất biến, ruleset.is_active chọn bản hiện hành.</summary>
public sealed class GameRelease
{
    public Guid Id { get; set; }
    public string Version { get; set; } = "";
    public int Revision { get; set; } = 1;
    public Guid RulesetId { get; set; }
    public string Status { get; set; } = "draft";
    public JsonDocument RuntimeConfig { get; set; } = JsonDocument.Parse("{}");
    public JsonDocument ParameterPolicy { get; set; } = JsonDocument.Parse("{}");
    public JsonDocument BalanceSnapshot { get; set; } = JsonDocument.Parse("{}");
    public string ChangelogTitle { get; set; } = "";
    public string ChangelogBody { get; set; } = "";
    public int SchemaVersion { get; set; } = 2;
    public string MinClientVersion { get; set; } = "2.0.0";
    public Guid? CreatedBy { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public Guid? PublishedBy { get; set; }
    public DateTimeOffset? PublishedAt { get; set; }
}
