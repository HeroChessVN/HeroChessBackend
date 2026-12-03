using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using HeroChess.Contracts;
using Xunit;

namespace HeroChess.IntegrationTests;

public sealed class SingleSessionTests(HeroChessFactory factory) : IClassFixture<HeroChessFactory>
{
    private sealed record TokenResponse(string AccessToken, string RefreshToken);
    [Fact]
    public async Task New_login_revokes_old_http_refresh_and_socket_but_refresh_keeps_current_session()
    {
        using var first = factory.CreateClient();
        using var second = factory.CreateClient();
        var credentials = new { email = $"session-{Guid.NewGuid():N}@hero.local", password = "Start1234" };
        (await first.PostAsJsonAsync("/api/v1/auth/register", credentials)).EnsureSuccessStatusCode();
        var a = await Login(first);
        var oldTicket = await (await first.PostAsync("/api/v1/ws-ticket", null)).Content.ReadFromJsonAsync<WsTicketDto>();
        using var socket = await factory.Server.CreateWebSocketClient().ConnectAsync(
            new Uri("ws://localhost/ws/v1?ticket=" + oldTicket!.Ticket), CancellationToken.None);
        Assert.Equal(HttpStatusCode.Unauthorized, (await second.PostAsJsonAsync("/api/v1/auth/login?useCookies=false",
            new { credentials.email, password = "wrong-password" })).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await first.GetAsync("/api/v1/me")).StatusCode);
        var b = await Login(second);
        var rejected = await first.GetAsync("/api/v1/me");
        Assert.Equal(HttpStatusCode.Unauthorized, rejected.StatusCode);
        Assert.Contains("SESSION_REPLACED", await rejected.Content.ReadAsStringAsync());
        Assert.Equal(HttpStatusCode.Unauthorized, (await first.PostAsJsonAsync("/api/v1/auth/refresh", new { refreshToken = a.RefreshToken })).StatusCode);
        var bytes = JsonSerializer.SerializeToUtf8Bytes(new { type = "match.subscribe", requestId = "old-session", payload = new { matchId = Guid.NewGuid() } });
        await socket.SendAsync(bytes, System.Net.WebSockets.WebSocketMessageType.Text, true, CancellationToken.None);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        var buffer = new byte[8192];
        var received = await socket.ReceiveAsync(new ArraySegment<byte>(buffer), timeout.Token);
        Assert.Contains("SESSION_REPLACED", System.Text.Encoding.UTF8.GetString(buffer, 0, received.Count));
        var refreshed = await second.PostAsJsonAsync("/api/v1/auth/refresh", new { refreshToken = b.RefreshToken });
        refreshed.EnsureSuccessStatusCode();
        var current = (await refreshed.Content.ReadFromJsonAsync<TokenResponse>())!;
        second.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", current.AccessToken);
        Assert.Equal(HttpStatusCode.OK, (await second.GetAsync("/api/v1/me")).StatusCode);

        async Task<TokenResponse> Login(HttpClient client)
        {
            var response = await client.PostAsJsonAsync("/api/v1/auth/login?useCookies=false", credentials);
            response.EnsureSuccessStatusCode();
            var tokens = (await response.Content.ReadFromJsonAsync<TokenResponse>())!;
            client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", tokens.AccessToken);
            return tokens;
        }
    }
}
