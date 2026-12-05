using System.Diagnostics;
using System.Threading.Channels;

namespace HeroChess.Api.Services;

/// <summary>
/// Một công việc bot gồm MatchId, version cần xử lý và timestamp enqueue phục vụ bỏ việc cũ/đo độ trễ queue.
/// </summary>
public sealed record BotWorkItem(Guid MatchId, int Version, long EnqueuedAt);

// Pending includes in-flight jobs. A failed TryWrite must release its dedup key for maintenance retry.
public sealed class BotWorkQueue
{
    private readonly Channel<BotWorkItem> _channel;
    private readonly object _gate = new();
    private readonly HashSet<(Guid, int)> _pending = new();
    private readonly HashSet<(Guid, int)> _inFlight = new();
    private readonly Dictionary<Guid, int> _runningMatches = new();
    private int _waiting;
    public int Waiting { get { lock (_gate) return _waiting; } }
    public int InFlight { get { lock (_gate) return _inFlight.Count; } }

    /// <summary>
    /// Tạo Channel có sức chứa từ 1 đến 4.096 và bộ theo dõi công việc; capacity sai bị từ chối trước khi nhận job bot.
    /// </summary>
    public BotWorkQueue(int capacity)
    {
        if (capacity is < 1 or > 4096) throw new ArgumentOutOfRangeException(nameof(capacity));
        _channel = Channel.CreateBounded<BotWorkItem>(new BoundedChannelOptions(capacity)
        { SingleReader = false, FullMode = BoundedChannelFullMode.Wait });
    }

    // Schedule: Thử enqueue match/version và gộp job trùng; nếu đầy thì thả key để maintenance có thể lên lịch lại.
    public bool Schedule(Guid matchId, int version)
    {
        lock (_gate)
        {
            var key = (matchId, version);
            if (!_pending.Add(key)) { Count("deduplicated"); return false; }
            if (!_channel.Writer.TryWrite(new(matchId, version, Stopwatch.GetTimestamp())))
            { _pending.Remove(key); Count("full"); return false; }
            _waiting++;
            BotTelemetry.Waiting.Add(1);
            Count("accepted");
            return true;
        }
    }

    // TakeAsync: Lấy job từ Channel và chuyển bộ đếm từ waiting sang in-flight cho worker và metric.
    public async ValueTask<BotWorkItem> TakeAsync(CancellationToken ct)
    {
        var item = await _channel.Reader.ReadAsync(ct);
        lock (_gate)
        {
            _waiting--;
            _inFlight.Add((item.MatchId, item.Version));
            BotTelemetry.Waiting.Add(-1);
            BotTelemetry.InFlight.Add(1);
        }
        BotTelemetry.QueueWait.Record(Stopwatch.GetElapsedTime(item.EnqueuedAt).TotalSeconds);
        return item;
    }

    // A newer version can arrive while an older search finishes. Maintenance retries skipped versions from DB.
    public bool TryBegin(BotWorkItem item)
    {
        lock (_gate)
            return _inFlight.Contains((item.MatchId, item.Version)) && _runningMatches.TryAdd(item.MatchId, item.Version);
    }

    // Complete: Dọn pending, in-flight và quyền chạy trận sau mỗi job, kể cả stale hoặc lỗi, để lần retry không bị khóa nhầm.
    public void Complete(BotWorkItem item)
    {
        lock (_gate)
        {
            if (!_inFlight.Remove((item.MatchId, item.Version))) return;
            if (_runningMatches.TryGetValue(item.MatchId, out var version) && version == item.Version)
                _runningMatches.Remove(item.MatchId);
            _pending.Remove((item.MatchId, item.Version));
            BotTelemetry.InFlight.Add(-1);
        }
    }

    // Stop: Bỏ hàng đợi đang chờ nhưng KHÔNG đóng channel.
    // Đóng channel vĩnh viễn làm worker đã restart không đọc được nữa, nên lượt bot sau đó mất tín hiệu.
    public void Stop()
    {
        lock (_gate)
        {
            while (_channel.Reader.TryRead(out var item)) _pending.Remove((item.MatchId, item.Version));
            BotTelemetry.Waiting.Add(-_waiting);
            _waiting = 0;
        }
    }

    // Count: Ghi metric kết quả enqueue theo nhãn cố định, không tạo nhãn riêng cho từng player hay trận.
    private static void Count(string result) => BotTelemetry.Scheduled.Add(1, new KeyValuePair<string, object?>("result", result));
}
