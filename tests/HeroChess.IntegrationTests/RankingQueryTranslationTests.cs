// Query translation check only; no connection is opened.
using HeroChess.Api.Data;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace HeroChess.IntegrationTests;

public sealed class RankingQueryTranslationTests
{
    private static AppDbContext Context()
    {
        var options = new DbContextOptionsBuilder<AppDbContext>()
            .UseNpgsql("Host=localhost;Port=5432;Database=hero_chess;Username=hero_chess;Password=none")
            .Options;
        return new AppDbContext(options);
    }

    [Fact]
    public void Ranking_keyset_translates_uuid_comparison_and_stable_ordering()
    {
        using var db = Context();
        var id = Guid.NewGuid();
        var lines = new List<string>();
        lines.Add("== CompareTo ==");
        lines.Add(db.Ratings.Where(x => x.PlayerId.CompareTo(id) < 0).ToQueryString());
        lines.Add("== OrderBy PlayerId ==");
        lines.Add(db.Ratings.OrderBy(x => x.PlayerId).ToQueryString());
        lines.Add("== OrderBy Elo desc, PlayerId ==");
        lines.Add(db.Ratings.OrderByDescending(x => x.Elo).ThenBy(x => x.PlayerId).ToQueryString());
        lines.Add("== Ranking keyset page ==");
        lines.Add((from rating in db.Ratings.AsNoTracking()
            join player in db.Players.AsNoTracking() on rating.PlayerId equals player.Id
            where rating.Elo < 1000 || (rating.Elo == 1000 && rating.PlayerId.CompareTo(id) > 0)
            orderby rating.Elo descending, rating.PlayerId
            select new { rating.PlayerId, player.DisplayName, rating.Elo, rating.GamesPlayed, rating.Wins, rating.Draws, rating.Losses }).Take(51).ToQueryString());
        lines.Add("== Rank count ==");
        lines.Add(db.Ratings.Where(x => x.Elo > 1000 || (x.Elo == 1000 && x.PlayerId.CompareTo(id) < 0)).ToQueryString());
        Assert.Contains("player_id <", lines[1]);
        Assert.Contains("ORDER BY", lines[3]);
        Assert.Contains("elo DESC", lines[5]);
        Assert.Contains("player_id >", lines[7]);
        Assert.Contains("LIMIT", lines[7]);
        Assert.Contains("player_id <", lines[9]);
    }
}
