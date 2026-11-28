using System.Net;
using System.Net.WebSockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Moog.CloudTerminal.Agent;

if (!OperatingSystem.IsWindows())
{
    Console.Error.WriteLine("MOOG Cloud Terminal Agent must run on Windows.");
    return 2;
}

var token = Environment.GetEnvironmentVariable("MOOG_AGENT_TOKEN");
if (string.IsNullOrWhiteSpace(token) || Encoding.UTF8.GetByteCount(token) < 32)
{
    Console.Error.WriteLine("MOOG_AGENT_TOKEN must be configured with at least 32 UTF-8 bytes.");
    return 2;
}

var workspaceRoot = Environment.GetEnvironmentVariable("MOOG_WORKSPACE_ROOT");
if (string.IsNullOrWhiteSpace(workspaceRoot))
{
    Console.Error.WriteLine("MOOG_WORKSPACE_ROOT must point to a dedicated workspace directory.");
    return 2;
}
workspaceRoot = Path.GetFullPath(workspaceRoot);
Directory.CreateDirectory(workspaceRoot);

var builder = WebApplication.CreateBuilder(args);
builder.WebHost.ConfigureKestrel(options => options.Listen(IPAddress.Loopback, 7081));
var app = builder.Build();
app.UseWebSockets(new WebSocketOptions { KeepAliveInterval = TimeSpan.FromSeconds(30) });
using var prototypeSessionSlot = new SemaphoreSlim(1, 1);

app.MapGet("/health", () => Results.Ok(new { status = "ok", service = "moog-windows-agent" }));

app.Map("/terminal", async context =>
{
    if (!context.WebSockets.IsWebSocketRequest)
    {
        context.Response.StatusCode = StatusCodes.Status400BadRequest;
        return;
    }

    var authorization = context.Request.Headers.Authorization.ToString();
    var supplied = authorization.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase)
        ? authorization["Bearer ".Length..].Trim()
        : string.Empty;
    if (!FixedTimeEquals(token, supplied))
    {
        context.Response.StatusCode = StatusCodes.Status401Unauthorized;
        return;
    }

    if (!await prototypeSessionSlot.WaitAsync(0, context.RequestAborted))
    {
        context.Response.StatusCode = StatusCodes.Status429TooManyRequests;
        return;
    }

    try
    {
        using var socket = await context.WebSockets.AcceptWebSocketAsync();
        await HandleTerminalAsync(socket, workspaceRoot, context.RequestAborted);
    }
    finally
    {
        prototypeSessionSlot.Release();
    }
});

await app.RunAsync();
return 0;

static bool FixedTimeEquals(string expected, string supplied)
{
    var a = Encoding.UTF8.GetBytes(expected);
    var b = Encoding.UTF8.GetBytes(supplied);
    return a.Length == b.Length && CryptographicOperations.FixedTimeEquals(a, b);
}

static async Task HandleTerminalAsync(WebSocket socket, string workspaceRoot, CancellationToken cancellationToken)
{
    ConPtySession? session = null;
    using var sendLock = new SemaphoreSlim(1, 1);
    using var lifetime = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);

    async Task SendAsync(ServerMessage message)
    {
        var payload = JsonSerializer.SerializeToUtf8Bytes(message);
        await sendLock.WaitAsync(lifetime.Token);
        try
        {
            if (socket.State == WebSocketState.Open)
                await socket.SendAsync(payload, WebSocketMessageType.Text, true, lifetime.Token);
        }
        finally { sendLock.Release(); }
    }

    try
    {
        var buffer = new byte[16 * 1024];
        while (socket.State == WebSocketState.Open && !lifetime.IsCancellationRequested)
        {
            using var message = new MemoryStream();
            WebSocketReceiveResult result;
            do
            {
                result = await socket.ReceiveAsync(buffer, lifetime.Token);
                if (result.MessageType == WebSocketMessageType.Close) return;
                if (result.MessageType != WebSocketMessageType.Text)
                    throw new InvalidDataException("Only text protocol messages are accepted.");
                if (message.Length + result.Count > 16 * 1024)
                    throw new InvalidDataException("Protocol message exceeds 16 KiB.");
                message.Write(buffer, 0, result.Count);
            } while (!result.EndOfMessage);

            var command = JsonSerializer.Deserialize<ClientMessage>(message.ToArray(),
                new JsonSerializerOptions { PropertyNameCaseInsensitive = true });
            if (command is null) throw new InvalidDataException("Invalid protocol message.");

            switch (command.Type)
            {
                case "session.create":
                    if (session is not null) throw new InvalidOperationException("A session already exists on this connection.");
                    var userWorkspace = Path.Combine(workspaceRoot, "user-001");
                    session = new ConPtySession(userWorkspace);
                    await session.StartAsync(command.Shell ?? "cmd", command.Columns ?? 120, command.Rows ?? 30, lifetime.Token);
                    await SendAsync(new ServerMessage("session.ready", "Terminal session started.", ProcessId: session.ProcessId));
                    _ = PumpOutputAsync(session, SendAsync, lifetime.Token);
                    break;

                case "terminal.input":
                    if (session is null) throw new InvalidOperationException("Create a session before sending input.");
                    // Terminal clients commonly send CR for Enter; ConPTY expects LF in its input stream.
                    // Normalize CRLF and bare CR without changing the rest of the UTF-8 payload.
                    var terminalInput = (command.Data ?? string.Empty).Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n');
                    var input = Encoding.UTF8.GetBytes(terminalInput);
                    if (input.Length > 8192) throw new InvalidDataException("Terminal input exceeds 8 KiB.");
                    await session.WriteInputAsync(input, lifetime.Token);
                    break;

                case "terminal.resize":
                    if (session is null) throw new InvalidOperationException("Create a session before resizing.");
                    session.Resize(command.Columns ?? 120, command.Rows ?? 30);
                    break;

                case "session.close":
                    lifetime.Cancel();
                    break;

                default:
                    throw new InvalidDataException("Unknown protocol message type.");
            }
        }
    }
    catch (OperationCanceledException) { }
    catch (Exception ex)
    {
        try { await SendAsync(new ServerMessage("session.error", ex.Message)); }
        catch { /* Socket may already be closed. */ }
    }
    finally
    {
        lifetime.Cancel();
        if (session is not null) await session.DisposeAsync();
        if (socket.State == WebSocketState.Open)
        {
            try { await socket.CloseAsync(WebSocketCloseStatus.NormalClosure, "Session ended", CancellationToken.None); }
            catch { /* Connection may have already closed. */ }
        }
    }
}

static async Task PumpOutputAsync(ConPtySession session, Func<ServerMessage, Task> send, CancellationToken cancellationToken)
{
    var buffer = new byte[8192];
    try
    {
        while (!cancellationToken.IsCancellationRequested)
        {
            var count = await session.ReadOutputAsync(buffer, cancellationToken);
            if (count == 0) break;
            await send(new ServerMessage("terminal.output", Data: Convert.ToBase64String(buffer, 0, count)));
        }
        await send(new ServerMessage("session.exited", "Shell output stream closed."));
    }
    catch (OperationCanceledException) { }
}
