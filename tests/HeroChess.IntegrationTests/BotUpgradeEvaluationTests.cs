using System.Diagnostics;
using System.Text.Json;
using HeroChess.Api.Infrastructure;
using HeroChess.Api.Services;
using HeroChess.Rules;
using HeroChess.Rules.Skills;
using Xunit;

namespace HeroChess.IntegrationTests;

// Long-running evaluation is explicit and reported as skipped by ordinary CI.
public sealed class BotEvaluationAttribute : FactAttribute
{
    public BotEvaluationAttribute()
    {
        if (Environment.GetEnvironmentVariable("HERO_CHESS_BOT_EVALUATION") != "1")
            Skip = "Set HERO_CHESS_BOT_EVALUATION=1 to run bot strength/latency evaluation.";
    }
}

public sealed class BotUpgradeEvaluationTests
{
    [Trait("Category", "Benchmark")]
    [BotEvaluation]
    public void Measure_latency_and_paired_self_play()
    {
        var lineups = BotDifficultyTests.Lineups();
        var rules = BotDifficultyTests.Rules() with { ActionLimitPolicy = "draw" };
        var latency = new List<object>();
        foreach (var level in new[] { "easy", "medium", "hard" })
        {
            var engine = new BotEngine(new HeroChess.Rules.Skills.CommandSkillDispatcher(
                new HeroChess.Rules.Skills.CommandSkillRegistry([])));
            var config = BotConfiguration.Upgraded(level);
            foreach (var fixture in new[] { 0, 1, 2 })
            {
                var state = fixture == 0 ? BotUpgradeTests.Trade() : fixture == 1 ?
                    BotPositionalTests.Opening(Side.Red) : Maximum();
                var samples = new List<double>();
                var depths = new int[4];
                var nodes = new List<int>();
                for (var i = 0; i < 55; i++)
                {
                    var clock = Stopwatch.StartNew();
                    var result = engine.Choose(Guid.Empty, state, config, rules, lineups, default);
                    var milliseconds = clock.Elapsed.TotalMilliseconds;
                    Assert.NotNull(result.Action);
                    Assert.NotNull(engine.Simulate(state, result.Action.Value, rules, lineups));
                    Assert.InRange(result.Nodes, 0, config.Limits.Nodes);
                    if (i < 5) continue;
                    samples.Add(milliseconds);
                    depths[result.CompletedDepth]++;
                    nodes.Add(result.Nodes);
                }
                samples.Sort();
                latency.Add(new { level, fixture, samples = samples.Count, p50 = samples[24], p95 = samples[47], depths, maxNodes = nodes.Max() });
            }
        }
        Write("latency", latency);
        if (Environment.GetEnvironmentVariable("HERO_CHESS_BOT_EVALUATION_LATENCY_ONLY") == "1") return;
        var matches = new List<object>();
        var realClock = Environment.GetEnvironmentVariable("HERO_CHESS_BOT_EVALUATION_REAL_CLOCK") == "1";
        var compareBudgets = Environment.GetEnvironmentVariable("HERO_CHESS_BOT_EVALUATION_COMPARE_BUDGETS") == "1";
        var hard400 = BotConfiguration.Upgraded("hard");
        if (compareBudgets) hard400 = hard400 with { SearchProfileVersion = "bounded-v3" };
        var hard200 = hard400 with { SearchProfileVersion = "bounded-v2" };
        var profiles = new[] {
            (BotConfiguration.Upgraded("medium"), BotConfiguration.Upgraded("easy")),
            (hard400, BotConfiguration.Upgraded("medium")),
            (hard400, BotConfiguration.ForRequest("bot", "hard")) };
        if (compareBudgets)
            profiles = [
                (hard200, BotConfiguration.Upgraded("medium")),
                (hard400, BotConfiguration.Upgraded("medium")),
                (hard200, BotConfiguration.ForRequest("bot", "hard")),
                (hard400, BotConfiguration.ForRequest("bot", "hard")),
                (hard400, hard200)];
        if (Environment.GetEnvironmentVariable("HERO_CHESS_BOT_EVALUATION_COMPARE_SEARCH") == "1")
        {
            var latest = BotConfiguration.Upgraded("hard");
            profiles = [(latest, latest with { SearchProfileVersion = "bounded-v3" })];
        }
        // Warm both search implementations before timing can influence a real-clock game.
        foreach (var profile in profiles.SelectMany(p => new[] { p.Item1, p.Item2 }).Distinct())
            for (var i = 0; i < 5; i++)
                BotDifficultyTests.Engine(TimeProvider.System).Choose(Guid.Empty, BotUpgradeTests.Trade(), profile, rules, lineups, default);
        foreach (var (challenger, opponent) in profiles)
        {
            var pair = Environment.GetEnvironmentVariable("HERO_CHESS_BOT_EVALUATION_PAIR");
            if (pair is not null && pair != challenger.Difficulty) continue;
            var seeds = int.TryParse(Environment.GetEnvironmentVariable("HERO_CHESS_BOT_EVALUATION_SEEDS"), out var requested)
                ? Math.Clamp(requested, 1, 1000) : 30;
            Parallel.ForEach(Enumerable.Range(0, seeds),
                new ParallelOptions { MaxDegreeOfParallelism = Math.Min(4, Environment.ProcessorCount) }, seed =>
            {
                var engine = BotDifficultyTests.Engine(realClock ? TimeProvider.System : null);
                var initial = Sample(seed, engine, rules, lineups);
                for (var swap = 0; swap < 2; swap++)
                {
                    var game = Play(initial, seed, swap, engine, rules, lineups, challenger, opponent);
                    lock (matches)
                    {
                        matches.Add(game);
                        Write("self-play", matches); // retain completed games if an evaluation is interrupted
                    }
                }
            });
        }
    }

    private static object Play(GameState initial, int seed, int swap, BotEngine engine, RulesetSnapshot rules,
        IReadOnlyDictionary<Side, FrozenLineup> lineups, BotConfiguration challenger, BotConfiguration opponent, string? pair = null)
    {
        var state = initial.Clone();
        var initialHash = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(
            System.Text.Encoding.UTF8.GetBytes(GameJson.Element(initial).GetRawText())));
        var observer = swap == 0 ? Side.Red : Side.Black;
        var history = new List<GameState>();
        var actions = 0;
        var challengerMs = new List<double>();
        var opponentMs = new List<double>();
        var challengerDepths = new int[4];
        var opponentDepths = new int[4];
        var challengerExhausted = 0;
        var opponentExhausted = 0;
        // Lam Sơn có thể thêm một lệnh miễn lượt. Engine quyết định hòa theo số nước được tính.
        while (state.Result is null && actions < 2 * rules.ActionLimit)
        {
            var challengerTurn = state.SideToMove == observer;
            var config = challengerTurn ? challenger : opponent;
            var timer = Stopwatch.StartNew();
            var decision = engine.Choose(new Guid(seed, 0, 0, new byte[8]), state, config, rules, lineups, default, history);
            var elapsed = timer.Elapsed.TotalMilliseconds;
            (challengerTurn ? challengerMs : opponentMs).Add(elapsed);
            (challengerTurn ? challengerDepths : opponentDepths)[decision.CompletedDepth]++;
            if (decision.BudgetExhausted) { if (challengerTurn) challengerExhausted++; else opponentExhausted++; }
            Assert.InRange(decision.Nodes, 0, config.Limits.Nodes);
            Assert.NotNull(decision.Action);
            var next = engine.Simulate(state, decision.Action!.Value, rules, lineups);
            Assert.NotNull(next);
            history.Add(state);
            if (history.Count > 8) history.RemoveAt(0);
            state = next;
            actions++;
        }
        Assert.NotNull(state.Result);
        Assert.Contains(state.Result, new[] { "red_win", "black_win", "draw" });
        if (pair != null) return new { pair, seed, swap, initialHash, actions, state.Result, state.EndReason,
            medium = challenger.StrategyVersion, exhausted = challengerExhausted + opponentExhausted };
        return new { challenger = challenger.StrategyVersion, opponent = opponent.StrategyVersion,
                challengerProfile = challenger.SearchProfileVersion, opponentProfile = opponent.SearchProfileVersion,
                challengerBudgetMs = challenger.Limits.Milliseconds, opponentBudgetMs = opponent.Limits.Milliseconds,
                seed, swap, initialHash, actions, state.Result, state.EndReason,
                challengerMs, opponentMs, challengerDepths, opponentDepths, challengerExhausted, opponentExhausted,
                points = state.Result == "draw" ? 0.5 : state.Result == (observer == Side.Red ? "red_win" : "black_win") ? 1 : 0 };
    }

    // Same SP for every composition. IDs and prices follow 02_seed_catalog.sql (basic heroes).
    private static ArmyEntry[] Army(string name, Random random, bool historical = false)
    {
        var (elephants, rooks, horses, cannons, soldiers) = name switch
        {
            "classic" => (2, 2, 2, 2, 5),
            "3R" => (2, 3, 2, 1, 4),
            "4C" => (2, 1, 1, 4, 4),
            "4H" => (1, 2, 4, 1, 5),
            "7S" => (1, 2, 2, 2, 7),
            _ => throw new ArgumentException(name)
        };
        var army = new List<ArmyEntry>();
        void Add(PieceClass type, int id, int sp, BoardPoint position)
        {
            // The soldier key is a local stand-in for linh-nha-tran-soldier.
            army.Add(new(army.Count + 1, Guid.Parse($"60000000-0000-4000-8000-{id:D12}"),
                type == PieceClass.Soldier ? null : Guid.Parse($"50000000-0000-4000-8000-{id:D12}"), type, sp, position));
        }
        Add(PieceClass.General, 16, 0, new(4, 0));
        Add(PieceClass.Advisor, 1, 1, new(3, 0));
        Add(PieceClass.Advisor, 4, 1, new(5, 0));
        var rear = Enumerable.Range(0, 18).Where(i => i is < 3 or > 5).ToArray();
        int[] guns = [1, 7, 2, 6], front = [0, 2, 6, 8, 1, 3, 5, 7];
        if (name != "classic")
        {
            random.Shuffle(rear);
            // Giữ nguyên chuỗi seed khi phát lại các thế cũ. Ván mới bỏ ô (4,1).
            if (!historical) rear = rear.Where(i => i != 13).ToArray();
            guns = Enumerable.Range(0, 9).ToArray();
            random.Shuffle(guns);
            random.Shuffle(front);
        }
        var index = 0;
        BoardPoint Rear(int x)
        {
            var i = name == "classic" ? x : rear[index++];
            return new(i % 9, i / 9);
        }
        int[] rookIds = [27, 32, 30], horseIds = [40, 43, 41, 45], cannonIds = [37, 38, 36, 39];
        for (var i = 0; i < rooks; i++) Add(PieceClass.Rook, rookIds[i], 7, Rear(i * 8));
        for (var i = 0; i < horses; i++) Add(PieceClass.Horse, horseIds[i], 4, Rear(1 + i * 6));
        for (var i = 0; i < elephants; i++) Add(PieceClass.Elephant, i == 0 ? 20 : 23, 2, Rear(2 + i * 4));
        for (var i = 0; i < cannons; i++) Add(PieceClass.Cannon, cannonIds[i], 6, new(guns[i], 2));
        Add(PieceClass.Soldier, 99, 1, new(4, 3));
        for (var i = 0; i < soldiers - 1; i++) Add(PieceClass.Soldier, 99, 1, new(front[i], 3));
        var issues = ArmyDeployment.Validate(army, 50, 10);
        if (historical) Assert.All(issues, e => Assert.Equal("PALACE_CENTER_OCCUPIED", e.Code));
        else Assert.Empty(issues);
        Assert.Equal(45, army.Sum(e => e.SetupPoints));
        return army.ToArray();
    }

    private static readonly (string A, string B)[] Pairs =
        [("classic", "3R"), ("classic", "4C"), ("3R", "4H"), ("4C", "7S"), ("3R", "3R")];

    // So 2 mức giá của cùng một Trait trên cùng thế khai cuộc, cùng seed và đổi bên.
    [Trait("Category", "Benchmark")]
    [BotEvaluation]
    public void PriceTrial()
    {
        var rules = BotDifficultyTests.Rules() with { SetupBudget = 50, ActionLimitPolicy = "draw" };
        var medium = BotConfiguration.Upgraded("medium");
        var games = new List<object>();
        foreach (var key in new[] { "rook.hoanh_soc", "rook.ly_thuong_kiet" })
        {
            var suggested = HeroBalance.Estimate("ROOK", key, null, 10)!.Suggested;
            Assert.Equal(9, suggested);
            foreach (var price in new[] { 8, suggested })
            foreach (var swap in new[] { 0, 1 })
            {
                var army = Army("classic", new Random(0)).Select(e => e with
                {
                    SetupPoints = HeroBalance.Base[e.Class.ToString().ToUpperInvariant()]
                }).ToArray();
                var left = army.ToArray();
                var slot = Array.FindIndex(left, e => e.Class == PieceClass.Rook);
                left[slot] = left[slot] with { SetupPoints = price };
                Assert.Empty(ArmyDeployment.Validate(left, 50, 10));
                var game = Deployment(left, army, swap, key);
                games.Add(Play(game, 101, swap, BotDifficultyTests.Engine(null), rules,
                    BotDifficultyTests.Lineups(), medium, medium, key + "-" + price));
            }
        }
        Write("price-trial", games, 1);
    }

    private static GameState Deployment(ArmyEntry[] a, ArmyEntry[] b, int swap, string? rookTrait = null)
    {
        var state = new GameState { SideToMove = Side.Red, SkillTimingVersion = 2, PublicRiverStakes = rookTrait != null };
        foreach (var side in new[] { Side.Red, Side.Black })
        {
            var first = (side == Side.Red) == (swap == 0);
            foreach (var e in first ? a : b)
            {
                var p = e.Position!.Value;
                var start = side == Side.Red ? p : new BoardPoint(8 - p.X, 9 - p.Y);
                var key = first && e.Class == PieceClass.Rook && p.X == 0 ? rookTrait : null;
                state.Pieces.Add(new PieceState { MovementImplementationKey = key, TraitImplementationKey = key,
                    TraitKind = key == null ? null : "special_move", PieceId = new Guid(e.EntryNo + (first ? 0 : 20), 0, 0, new byte[8]),
                    HeroId = e.HeroId, Class = e.Class, SetupPoints = e.SetupPoints, Side = side, StartPosition = start, Position = start });
            }
        }
        var rules = new XiangqiRulesEngine();
        Assert.False(rules.IsInCheck(state, Side.Red));
        Assert.False(rules.IsInCheck(state, Side.Black));
        Assert.NotEmpty(rules.GenerateLegalActions(state));
        return state;
    }

    [Fact]
    public void Balance_openings_are_valid_and_rotate_with_the_army()
    {
        foreach (var (a, b) in Pairs)
        {
            var rng = new Random(42);
            var left = Army(a, rng);
            var right = Army(b, rng);
            var first = Deployment(left, right, 0);
            var second = Deployment(left, right, 1).Pieces.ToDictionary(p => p.PieceId);
            foreach (var p in first.Pieces)
            {
                var other = second[p.PieceId];
                Assert.NotEqual(p.Side, other.Side);
                Assert.Equal(p.HeroId, other.HeroId);
                Assert.Equal(new BoardPoint(8 - p.StartPosition.X, 9 - p.StartPosition.Y), other.StartPosition);
            }
        }
    }

    // Replay the 13 first-turn mates found with ordinary moves only, then enable defensive skills.
    [Fact]
    public void Defensive_skills_keep_one_move_cannon_mates_playable()
    {
        var rules = BotDifficultyTests.Rules() with { SetupBudget = 50, ActionLimitPolicy = "draw" };
        (int Seed, int Swap, int File)[] cases =
        [
            (16,0,1), (24,0,7), (32,0,7), (40,0,1), (48,0,7), (65,0,7), (90,0,1),
            (111,0,6), (122,1,0), (124,1,2), (176,1,6), (192,0,0), (193,1,1)
        ];
        foreach (var (seed, swap, x) in cases)
        {
            var (a, b) = Pairs[seed / 50];
            var rng = new Random(seed);
            var state = Deployment(Army(a, rng, historical: true), Army(b, rng, historical: true), swap);
            var gun = state.Pieces.Single(p => p.StartPosition == new BoardPoint(x, 2));
            Assert.Equal(PieceClass.Cannon, gun.Class);
            var move = GameJson.Element(new { type = "move", pieceId = gun.PieceId, to = new { x, y = 9 } });
            var plain = BotDifficultyTests.Engine().Simulate(state, move, rules, BotDifficultyTests.Lineups());
            Assert.Equal("checkmate", plain?.EndReason);
            var (engine, equipped) = BotPositionalTests.WithSkills(state);
            var replay = engine.Simulate(state, move, rules, equipped);
            Assert.NotNull(replay);
            Assert.Null(replay.Result);
            var reply = engine.Choose(Guid.Empty, replay, BotConfiguration.Upgraded("medium"), rules, equipped, default);
            Assert.NotNull(reply.Action);
            Assert.NotNull(engine.Simulate(replay, reply.Action.Value, rules, equipped));
        }
    }

    [Trait("Category", "Benchmark")]
    [BotEvaluation]
    public void Measure_army_balance()
    {
        var medium = BotConfiguration.Upgraded("medium");
        var rules = BotDifficultyTests.Rules() with { SetupBudget = 50, ActionLimitPolicy = "draw" };
        var matches = new List<object>();
        var realClock = Environment.GetEnvironmentVariable("HERO_CHESS_BOT_EVALUATION_REAL_CLOCK") == "1";
        for (var group = 0; group < Pairs.Length; group++)
        {
            var (a, b) = Pairs[group];
            Parallel.ForEach(Enumerable.Range(group * 50, 50),
                new ParallelOptions { MaxDegreeOfParallelism = Math.Min(4, Environment.ProcessorCount) }, seed =>
            {
                var rng = new Random(seed);
                var left = Army(a, rng);
                var right = Army(b, rng);
                var engine = BotDifficultyTests.Engine(realClock ? TimeProvider.System : null);
                for (var swap = 0; swap < 2; swap++)
                {
                    var game = Play(Deployment(left, right, swap), seed, swap, engine, rules,
                        BotDifficultyTests.Lineups(), medium, medium, a + "-" + b);
                    lock (matches)
                    {
                        matches.Add(game);
                        if (matches.Count % 10 == 0) Write("army-balance", matches);
                    }
                }
            });
        }
        Assert.Equal(500, matches.Count);
    }

    // Dùng hai nửa bàn của các trận bot đối xứng để thử đúng Trait, SP và kỹ năng của mỗi phe.
    internal static void CompareStarters(List<HeroChess.Api.Data.GameMatch> matches, BotEngine engine)
    {
        var medium = BotConfiguration.Upgraded("medium");
        var games = new List<object>();
        foreach (var a in matches)
        foreach (var b in matches.Where(m => m.Id != a.Id))
        {
            var state = GameJson.Read<GameState>(a.State!.State);
            var other = GameJson.Read<GameState>(b.State!.State);
            state.Pieces.RemoveAll(p => p.Side == Side.Black);
            state.Pieces.AddRange(other.Pieces.Where(p => p.Side == Side.Black));
            state.SkillStates[Side.Black] = other.SkillStates[Side.Black];
            var teams = new Dictionary<Side, FrozenLineup>
            {
                [Side.Red] = GameJson.Read<FrozenLineup>(a.Participants.Single(p => p.Side == "red").LineupSnapshot),
                [Side.Black] = GameJson.Read<FrozenLineup>(b.Participants.Single(p => p.Side == "black").LineupSnapshot)
            };
            state.SideToMove = MatchSelectionService.FirstTurn("ranked", teams[Side.Red].TotalSp, teams[Side.Black].TotalSp);
            var pair = teams[Side.Red].Skills.Single(s => s.SlotNo == 3).ImplementationKey + " vs " +
                       teams[Side.Black].Skills.Single(s => s.SlotNo == 3).ImplementationKey;
            games.Add(Play(state, 1, 0, engine, GameJson.Read<RulesetSnapshot>(a.RulesetSnapshot), teams, medium, medium, pair));
        }
        Assert.Equal(6, games.Count);
        Write("starter-factions", games, 1);
    }

    // Isolate composition and initiative. No hero traits. The sixth horse is synthetic.
    [Trait("Category", "Benchmark")]
    [BotEvaluation]
    public void CompareArmyInitiative()
    {
        var medium = BotConfiguration.Upgraded("medium");
        var rules = BotDifficultyTests.Rules() with { SetupBudget = 50, ActionLimitPolicy = "draw" };
        var games = new List<object>();
        var classic = Army("classic", new Random(0)).Select(e => e with
            { SetupPoints = HeroBalance.Base[e.Class.ToString().ToUpperInvariant()] }).ToArray();
        foreach (var group in new[] { "6H", "6E", "8S", "9S" })
        for (int seed = 0; seed < 2; seed++)
        {
            var army = classic.ToList();
            if (group == "6H") army.RemoveAt(army.FindIndex(e => e.Class == PieceClass.Rook));
            if (group == "6E") army.RemoveAt(army.FindIndex(e => e.Class == PieceClass.Cannon));
            var type = group switch { "6H" => PieceClass.Horse, "6E" => PieceClass.Elephant, _ => PieceClass.Soldier };
            int[] ids = group switch { "6H" => [41, 44, 45, 100], "6E" => [21, 22, 19, 18], _ => [99, 99, 99, 99] };
            int[] cols = type == PieceClass.Soldier ? [1, 3, 5, 7] : [0, 2, 6, 8];
            new Random(seed).Shuffle(cols);
            for (int i = 0; i < (group == "8S" ? 3 : 4); i++)
            {
                var id = ids[i];
                army.Add(new(17 + i, Guid.Parse($"60000000-0000-4000-8000-{id:D12}"),
                    id == 99 ? null : Guid.Parse($"50000000-0000-4000-8000-{id:D12}"),
                    type, HeroBalance.Base[type.ToString().ToUpperInvariant()], new(cols[i], id == 99 ? 3 : 1 + i % 2)));
            }
            Assert.Empty(ArmyDeployment.Validate(army, 50, 10, limits: new()));
            for (int swap = 0; swap < 2; swap++)
            foreach (var useSp in new[] { false, true })
            {
                var state = Deployment(army.ToArray(), classic, swap);
                int Total(Side side) => state.Pieces.Where(p => p.Side == side).Sum(p => p.SetupPoints);
                var red = Total(Side.Red);
                var black = Total(Side.Black);
                if (useSp) state.SideToMove = MatchSelectionService.FirstTurn("ranked", red, black);
                var (engine, lineups) = BotPositionalTests.WithSkills(state);
                var owner = swap == 0 ? Side.Red : Side.Black;
                if (type == PieceClass.Soldier)
                {
                    var rally = new FrozenSkill(3, new Guid(3, 0, 0, new byte[8]), FactionSkillHandler.Rally, null, 11,
                        Parameters: JsonSerializer.SerializeToElement(new { durationTurns = 6 }));
                    lineups[owner] = lineups[owner] with { Skills = [..lineups[owner].Skills.Take(2), rally] };
                    state.SkillStates[owner][2] = new(3, rally.SkillId, null, 0, rally.ImplementationKey, Parameters: rally.Parameters, CooldownTurns: 11);
                }
                var result = Play(state, seed, swap, engine, rules, lineups, medium, medium, group);
                games.Add(new { useSp, red, black, first = state.SideToMove.ToString(), result });
                Write("army-initiative", games, 1);
            }
        }
        Assert.Equal(32, games.Count);
    }

    private static GameState Sample(int seed, BotEngine engine, RulesetSnapshot rules, IReadOnlyDictionary<Side, FrozenLineup> lineups)
    {
        var initial = seed % 2 == 0 ? BotPositionalTests.Opening(Side.Red) : Maximum();
        var serialized = GameJson.Element(initial).GetRawText();
        for (var i = 0; i < initial.Pieces.Count; i++)
            serialized = serialized.Replace(initial.Pieces[i].PieceId.ToString(), new Guid(seed * 1000 + i + 1, 0, 0, new byte[8]).ToString());
        using var initialDocument = JsonDocument.Parse(serialized);
        initial = GameJson.Read<GameState>(initialDocument);
        var random = new Random(seed);
        // Sample reachable starting positions, then play both assignments on the same board.
        for (var n = 0; n < 2 + seed % 10 && initial.Result is null; n++)
        {
            var moves = new XiangqiRulesEngine().GenerateLegalActions(initial);
            if (moves.Count == 0) break;
            var move = moves[random.Next(moves.Count)];
            initial = engine.Simulate(initial, GameJson.Element(new { type = "move", pieceId = move.PieceId,
                to = new { x = move.To.X, y = move.To.Y } }), rules, lineups)!;
        }
        return initial;
    }

    [Fact]
    public void Optional_capture_cap_keeps_the_completed_main_search()
    {
        var engine = BotDifficultyTests.Engine();
        var rules = BotDifficultyTests.Rules() with { ActionLimitPolicy = "draw" };
        var lineups = BotDifficultyTests.Lineups();
        var state = Sample(9, engine, rules, lineups);
        var hard = BotConfiguration.Upgraded("hard");
        var old = engine.Choose(Guid.Empty, state, hard with { SearchProfileVersion = "bounded-v3" }, rules, lineups, default);
        Assert.Equal("extension_nodes", old.IncompleteReason);
        var current = engine.Choose(Guid.Empty, state, hard, rules, lineups, default);
        Assert.Equal(3, current.CompletedDepth);
        Assert.Null(current.IncompleteReason);
        Assert.InRange(current.Nodes, 1, 256);
        Assert.NotNull(engine.Simulate(state, current.Action!.Value, rules, lineups));
    }

    [Trait("Category", "Benchmark")]
    [BotEvaluation]
    public void Measure_hard_cutoffs()
    {
        var engine = BotDifficultyTests.Engine(TimeProvider.System);
        var rules = BotDifficultyTests.Rules() with { ActionLimitPolicy = "draw" };
        var lineups = BotDifficultyTests.Lineups();
        var rows = new List<object>();
        var current = BotConfiguration.Upgraded("hard");
        var profiles = new[] { current with { SearchProfileVersion = "bounded-v3" }, current };
        foreach (var config in profiles)
            for (var i = 0; i < 3; i++) engine.Choose(Guid.Empty, BotUpgradeTests.Trade(), config, rules, lineups, default);
        for (var seed = 0; seed < 80; seed++)
        {
            var state = Sample(seed, engine, rules, lineups);
            if (state.Result is not null) continue;
            foreach (var config in seed % 4 < 2 ? profiles : profiles.Reverse())
            {
                var timer = Stopwatch.StartNew();
                var d = engine.Choose(Guid.Empty, state, config, rules, lineups, default);
                var ms = timer.Elapsed.TotalMilliseconds;
                Assert.NotNull(d.Action);
                Assert.NotNull(engine.Simulate(state, d.Action.Value, rules, lineups));
                Assert.InRange(d.Nodes, 1, 256);
                Assert.InRange(d.ExtensionNodes, 0, 32);
                rows.Add(new { seed, config.SearchProfileVersion, ms, d.Nodes, d.CompletedDepth, d.ExtensionNodes, d.IncompleteReason });
            }
        }
        Write("cutoffs", rows, 1);
    }

    private static GameState Maximum()
    {
        var state = AsymmetricBotTests.Position(Side.Red);
        state.Pieces.RemoveAll(p => p.Side == Side.Black);
        foreach (var piece in state.Pieces.ToArray())
            state.Pieces.Add(BotDifficultyTests.Piece(piece.Class, Side.Black, 8 - piece.Position!.Value.X,
                9 - piece.Position.Value.Y, piece.SetupPoints));
        return state;
    }

    private static void Write(string name, object data, int? workers = null)
    {
        var directory = Environment.GetEnvironmentVariable("HERO_CHESS_BOT_EVALUATION_OUT") ?? Path.Combine(Path.GetTempPath(), "herochess-bot-evaluation");
        Directory.CreateDirectory(directory);
        File.WriteAllText(Path.Combine(directory, name + ".json"), JsonSerializer.Serialize(new {
            createdAtUtc = DateTimeOffset.UtcNow, framework = Environment.Version.ToString(),
            os = Environment.OSVersion.ToString(), processors = Environment.ProcessorCount,
            realClock = Environment.GetEnvironmentVariable("HERO_CHESS_BOT_EVALUATION_REAL_CLOCK") == "1",
            workers = workers ?? Math.Min(4, Environment.ProcessorCount), data },
            new JsonSerializerOptions { WriteIndented = true }));
    }
}
