// Vai trò file: Endpoint nâng cấp HTTP thành socket, xác thực vé, nhận message và gọi service trong scope riêng từng message.
using System.Net.WebSockets;
using System.Text.Json;
using HeroChess.Api.Infrastructure;
using HeroChess.Contracts;
using Microsoft.Extensions.Options;
using HeroChess.Api.Data;
using Microsoft.EntityFrameworkCore;

namespace HeroChess.Api.Services;

/// <summary>
/// Điểm nhận socket gốc ASP.NET Core: kiểm origin/vé/phiên, xử lý subscribe/command và gửi ACK hoặc lỗi qua hub.
/// </summary>
public static class WebSocketEndpoint
{
    // HandleAsync: Kiểm tra Origin/ticket, giới hạn payload/tần suất; authorize trước subscribe, trả ACK duplicate và dọn connection khi ngắt.
    public static async Task HandleAsync(HttpContext context)
    {
        if (!context.WebSockets.IsWebSocketRequest) { context.Response.StatusCode = 400; return; }
        if (context.Request.Headers.Origin.Count > 0 && (context.Request.Headers.Origin.Count != 1 ||
            !Uri.TryCreate(context.Request.Headers.Origin[0], UriKind.Absolute, out var origin) ||
            !string.Equals(origin.Scheme, context.Request.Scheme, StringComparison.OrdinalIgnoreCase) ||
            !string.Equals(origin.Authority, context.Request.Host.Value, StringComparison.OrdinalIgnoreCase)))
        { context.Response.StatusCode = 403; return; }
        var token = context.Request.Query["ticket"].ToString();
        var tickets = context.RequestServices.GetRequiredService<WsTicketService>();
        if (string.IsNullOrEmpty(token) || !tickets.TryConsume(token, out var playerId, out var stamp)) { context.Response.StatusCode = 401; return; }
        var limits = context.RequestServices.GetRequiredService<TrafficLimits>();
        using var socketLease = limits.OpenSocket(playerId);
        WebSocket socket;
        using (limits.EnterHttp())
        {
            // Kiểm tra lại sau khi tiêu thụ vé; Admin/disabled không được nối socket dù có vé cũ.
            if (!await context.RequestServices.GetRequiredService<AppDbContext>().Players.AsNoTracking()
                .AnyAsync(x => x.Id == playerId && x.Status == "active" && x.SecurityStamp == stamp, context.RequestAborted))
            { context.Response.StatusCode = 403; return; }
            socket = await context.WebSockets.AcceptWebSocketAsync();
        }
        var hub = context.RequestServices.GetRequiredService<MatchConnectionHub>();
        var options = context.RequestServices.GetRequiredService<IOptions<MatchRuntimeOptions>>().Value;
        var scopes = context.RequestServices.GetRequiredService<IServiceScopeFactory>();
        var connectionId = hub.Add(socket);
        var buffer = new byte[Math.Min(8192, options.MaxWebSocketMessageBytes)];
        var connected = DateTimeOffset.UtcNow;
        var window = connected; var messages = 0;
        try
        {
            while (socket.State == WebSocketState.Open && !context.RequestAborted.IsCancellationRequested)
            {
                using var stream = new MemoryStream(); WebSocketReceiveResult result;
                do
                {
                    result = await socket.ReceiveAsync(buffer, context.RequestAborted);
                    if (result.MessageType == WebSocketMessageType.Close) return;
                    stream.Write(buffer, 0, result.Count);
                    if (stream.Length > options.MaxWebSocketMessageBytes) return;
                } while (!result.EndOfMessage);
                if (result.MessageType != WebSocketMessageType.Text) return;
                if (DateTimeOffset.UtcNow - window > TimeSpan.FromSeconds(10)) { window = DateTimeOffset.UtcNow; messages = 0; }
                if (++messages > 60) return;
                string? requestId = null; Guid? commandId = null;
                try
                {
                    using var message = JsonDocument.Parse(stream.ToArray());
                    var root = message.RootElement; var type = root.GetProperty("type").GetString();
                    if (root.TryGetProperty("requestId", out var rid)) requestId = rid.GetString();
                    var payload = root.GetProperty("payload");
                    if (type == "match.command") commandId = payload.GetProperty("commandId").GetGuid();
                    limits.CheckMessage(playerId);
                    if (type is not ("match.subscribe" or "match.command"))
                        throw new ApiException(400, "INVALID_MESSAGE_TYPE", "Unknown WebSocket message type.");
                    if (type == "match.subscribe") limits.CheckAccount(playerId, "reads");
                    using var workLease = limits.EnterHttp();
                    await using var scope = scopes.CreateAsyncScope();
                    var player = await scope.ServiceProvider.GetRequiredService<AppDbContext>().Players.AsNoTracking()
                        .Where(x => x.Id == playerId && x.Status == "active").Select(x => new { x.SecurityStamp }).SingleOrDefaultAsync(context.RequestAborted);
                    if (player is null)
                        throw new ApiException(403, "PLAYER_REQUIRED", "An active player account is required.");
                    if (player.SecurityStamp != stamp)
                        throw new ApiException(401, "SESSION_REPLACED", "Tài khoản đã đăng nhập ở phiên khác. Mỗi tài khoản chỉ được chơi trên một thiết bị tại một thời điểm. Vui lòng đăng nhập lại.");
                    if (type == "match.subscribe")
                    {
                        var matchId = payload.GetProperty("matchId").GetGuid();
                        var gate = scope.ServiceProvider.GetRequiredService<MatchLockRegistry>().For(matchId);
                        await gate.WaitAsync(context.RequestAborted);
                        try
                        {
                            var state = await scope.ServiceProvider.GetRequiredService<MatchReadService>().StateAsync(playerId, matchId, context.RequestAborted);
                            hub.Subscribe(connectionId, matchId);
                            await hub.SendAsync(connectionId, new { type = "match.state", requestId, payload = state }, context.RequestAborted);
                        }
                        finally { gate.Release(); }
                    }
                    else if (type == "match.command")
                    {
                        var matchId = payload.GetProperty("matchId").GetGuid();
                        var request = new MatchCommandRequest(commandId!.Value, payload.GetProperty("expectedVersion").GetInt32(), payload.GetProperty("action").Clone());
                        var receivedAt = DateTimeOffset.UtcNow;
                        await scope.ServiceProvider.GetRequiredService<MatchReadService>().Authorize(playerId, matchId, context.RequestAborted);
                        hub.Subscribe(connectionId, matchId);
                        var accepted = await scope.ServiceProvider.GetRequiredService<MatchCommandService>().ExecuteAsync(playerId, matchId, request, receivedAt, context.RequestAborted);
                        await hub.SendAsync(connectionId, new { type = "match.command_accepted", requestId, payload = accepted }, context.RequestAborted);
                    }
                }
                catch (ApiException error)
                {
                    await hub.SendAsync(connectionId, new { type = "match.command_rejected", requestId, payload = new { commandId, code = error.Code, message = error.Message, details = error.Details } }, context.RequestAborted);
                }
                catch (Exception error) when (error is JsonException or KeyNotFoundException or InvalidOperationException or FormatException)
                {
                    await hub.SendAsync(connectionId, new { type = "match.command_rejected", requestId, payload = new { commandId, code = "MALFORMED_MESSAGE", message = "The message is malformed." } }, context.RequestAborted);
                }
            }
        }
        catch (OperationCanceledException) { }
        catch (WebSocketException) { }
        finally
        {
            hub.Remove(connectionId);
            socket.Dispose();
            var ended = DateTimeOffset.UtcNow;
            if (ended - connected >= TimeSpan.FromSeconds(1))
            {
                // RequestAborted is normally cancelled on disconnect.
                using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(3));
                try
                {
                    var db = context.RequestServices.GetRequiredService<AppDbContext>();
                    await db.Database.ExecuteSqlInterpolatedAsync($"""
                        INSERT INTO hero_chess.player_online_session (player_id, connected_at, disconnected_at)
                        SELECT id, {connected}, {ended} FROM hero_chess.user_account
                        WHERE id = {playerId} AND role = 'player' AND NOT is_guest
                        """, timeout.Token);
                }
                catch (Exception ex) when (ex is Npgsql.NpgsqlException or OperationCanceledException or TimeoutException)
                {
                    context.RequestServices.GetRequiredService<ILoggerFactory>().CreateLogger(nameof(WebSocketEndpoint))
                        .LogWarning(ex, "Could not record online session.");
                }
            }
        }
    }
}
