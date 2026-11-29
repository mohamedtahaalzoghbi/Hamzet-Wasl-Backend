using System.Net.WebSockets;
using System.Security.Claims;
using System.Text;
using System.Text.Json;
using HamzetWasl.Application.Common;
using HamzetWasl.Application.Interfaces;

namespace HamzetWasl.Api.Realtime;

/// <summary>
/// WS /ws/conversations/{requestId}?access_token=JWT. Only the two accepted parties get in (the same check as
/// GET /conversations/{requestId}). The server sends { type: "message", data } for each new message and accepts
/// { text_body } frames from the client. Closes with 1008 when the caller may not join.
/// </summary>
public static class ConversationSocket
{
    public static void MapConversationSocket(this WebApplication app)
    {
        app.Map("/ws/conversations/{requestId:guid}", async (HttpContext http, Guid requestId, IHelpService help) =>
        {
            if (!http.WebSockets.IsWebSocketRequest)
            {
                http.Response.StatusCode = StatusCodes.Status400BadRequest;
                return;
            }

            var raw = http.User.FindFirstValue(ClaimTypes.NameIdentifier) ?? http.User.FindFirstValue("sub");
            if (http.User.Identity?.IsAuthenticated != true || !Guid.TryParse(raw, out var userId))
            {
                http.Response.StatusCode = StatusCodes.Status401Unauthorized;
                return;
            }

            IReadOnlyList<Application.Contracts.Help.HelpMessageDto> initial;
            try
            {
                initial = await help.GetMessagesAsync(userId, requestId, http.RequestAborted);
            }
            catch (AppException)
            {
                using var denied = await http.WebSockets.AcceptWebSocketAsync();
                await denied.CloseAsync(WebSocketCloseStatus.PolicyViolation, "forbidden", CancellationToken.None);
                return;
            }

            using var socket = await http.WebSockets.AcceptWebSocketAsync();
            // F-07: at most 2 open sockets per user.
            if (!SocketLimits.Shared.TryOpen(userId))
            {
                await socket.CloseAsync(WebSocketCloseStatus.PolicyViolation, "too many connections", CancellationToken.None);
                return;
            }

            var ct = http.RequestAborted;
            var seen = initial.Select(m => m.MessageId).ToHashSet();
            var options = new JsonSerializerOptions(JsonSerializerDefaults.Web);

            var gate = new SemaphoreSlim(1, 1);
            async Task Push(object payload)
            {
                await gate.WaitAsync(ct);
                try
                {
                    await socket.SendAsync(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(payload, options)),
                        WebSocketMessageType.Text, true, ct);
                }
                finally { gate.Release(); }
            }

            await Push(new { type = "history", data = initial });

            // New messages (from the other party, or sent over REST) are pushed by a short poll.
            var pump = Task.Run(async () =>
            {
                while (!ct.IsCancellationRequested && socket.State == WebSocketState.Open)
                {
                    try
                    {
                        await Task.Delay(5000, ct);
                        foreach (var m in await help.GetMessagesAsync(userId, requestId, ct))
                            if (seen.Add(m.MessageId)) await Push(new { type = "message", data = m });
                    }
                    catch (AppException) { return; }
                    catch (OperationCanceledException) { return; }
                    catch (WebSocketException) { return; }
                }
            }, ct);

            var buffer = new byte[8192];
            try
            {
                while (socket.State == WebSocketState.Open)
                {
                    var sb = new StringBuilder();
                    var total = 0;
                    WebSocketReceiveResult r;
                    do
                    {
                        r = await socket.ReceiveAsync(buffer, ct);
                        if (r.MessageType == WebSocketMessageType.Close) break;
                        total += r.Count;
                        if (total > SocketLimits.MaxMessageBytes) break;
                        sb.Append(Encoding.UTF8.GetString(buffer, 0, r.Count));
                    } while (!r.EndOfMessage);
                    if (r.MessageType == WebSocketMessageType.Close) break;
                    if (total > SocketLimits.MaxMessageBytes)
                    {
                        await socket.CloseAsync(WebSocketCloseStatus.MessageTooBig, "message too big", CancellationToken.None);
                        break;
                    }

                    if (!SocketLimits.Shared.AllowMessage(userId, DateTime.UtcNow))
                    {
                        await Push(new { type = "error", message = "rate limit" });
                        continue;
                    }

                    try
                    {
                        using var doc = JsonDocument.Parse(sb.ToString());
                        var text = doc.RootElement.TryGetProperty("text_body", out var t) ? t.GetString() : null;
                        if (string.IsNullOrWhiteSpace(text)) { await Push(new { type = "error", message = "text_body is required" }); continue; }
                        var sent = await help.SendMessageAsync(userId, requestId, text, ct);
                        seen.Add(sent.MessageId);
                        await Push(new { type = "message", data = sent });
                    }
                    catch (JsonException) { await Push(new { type = "error", message = "invalid json" }); }
                    catch (AppException ex) { await Push(new { type = "error", message = ex.Message }); }
                }
            }
            catch (OperationCanceledException) { }
            catch (WebSocketException) { }
            finally
            {
                SocketLimits.Shared.Close(userId);
                if (socket.State is WebSocketState.Open or WebSocketState.CloseReceived)
                    await socket.CloseAsync(WebSocketCloseStatus.NormalClosure, "bye", CancellationToken.None);
            }
        }).ExcludeFromDescription();
    }
}
