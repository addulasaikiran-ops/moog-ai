using System.Diagnostics;
using System.Net.WebSockets;
using System.Text;
using System.Text.Json;
using Moog.CloudTerminal.Agent;

if (!OperatingSystem.IsWindows())
{
    Console.WriteLine("SKIP: ConPTY tests require Windows.");
    return 0;
}

var root = Path.Combine(Path.GetTempPath(), "moog-conpty-tests", Guid.NewGuid().ToString("N"));
Directory.CreateDirectory(root);

await VerifyShellMatrixAsync(root);
await VerifyWorkspaceIsolationAsync(root);
await VerifyAgentProtocolAsync(root);

Console.WriteLine("PASS: shell execution, Unicode/long output, resize, Ctrl+C, workspace separation, WebSocket lifecycle, authentication, invalid messages, and concurrency.");
Console.WriteLine("HOST GATE: NTFS ACL enforcement under a dedicated non-admin Windows Server identity must still be verified on the target server.");
return 0;

static async Task VerifyShellMatrixAsync(string root)
{
    await VerifyCommandAsync("cmd", "echo MOOG_CMD_OK\r", "MOOG_CMD_OK", root);
    await VerifyCommandAsync("powershell", "if ($PSVersionTable.PSVersion.ToString() -ne '5.1') { throw 'Expected Windows PowerShell 5.1' }; Write-Output 'MOOG_PS51_OK'\r", "MOOG_PS51_OK", root);

    await VerifyCommandAsync(
        "powershell",
        "[Console]::OutputEncoding = [System.Text.UTF8Encoding]::new(); Write-Output 'MOOG_UNICODE_世界_నమస్కారం'\r",
        "MOOG_UNICODE_世界_నమస్కారం",
        root);

    await VerifyCommandAsync(
        "powershell",
        "1..250 | ForEach-Object { Write-Output ('MOOG_LONG_' + $_) }\r",
        "MOOG_LONG_250",
        root,
        TimeSpan.FromSeconds(30));

    await using (var resized = await StartShellAsync("powershell", Path.Combine(root, "resize")))
    {
        resized.Resize(110, 32);
        await resized.WriteInputAsync(Encoding.UTF8.GetBytes(
            "Write-Output ('MOOG_RESIZE_' + $Host.UI.RawUI.WindowSize.Width + 'x' + $Host.UI.RawUI.WindowSize.Height)\r"));
        await ReadUntilAsync(resized, "MOOG_RESIZE_110x32", TimeSpan.FromSeconds(15));
    }

    await using (var interrupted = await StartShellAsync("powershell", Path.Combine(root, "ctrl-c")))
    {
        await interrupted.WriteInputAsync(Encoding.UTF8.GetBytes("Start-Sleep -Seconds 30\r"));
        await Task.Delay(700);
        await interrupted.WriteInputAsync(new byte[] { 0x03 });
        await Task.Delay(500);
        await interrupted.WriteInputAsync(Encoding.UTF8.GetBytes("Write-Output 'MOOG_CTRL_C_OK'\r"));
        await ReadUntilAsync(interrupted, "MOOG_CTRL_C_OK", TimeSpan.FromSeconds(15));
    }
}

static async Task VerifyCommandAsync(string shell, string command, string expected, string root, TimeSpan? timeout = null)
{
    await using var session = await StartShellAsync(shell, Path.Combine(root, Guid.NewGuid().ToString("N")));
    await session.WriteInputAsync(Encoding.UTF8.GetBytes(command));
    await ReadUntilAsync(session, expected, timeout ?? TimeSpan.FromSeconds(20));
}

static async Task<ConPtySession> StartShellAsync(string shell, string workspace)
{
    var session = new ConPtySession(workspace);
    await session.StartAsync(shell, 100, 30);
    await Task.Delay(400);
    return session;
}

static async Task<string> ReadUntilAsync(ConPtySession session, string expected, TimeSpan duration)
{
    var output = new StringBuilder();
    var buffer = new byte[8192];
    using var timeout = new CancellationTokenSource(duration);
    try
    {
        while (!output.ToString().Contains(expected, StringComparison.Ordinal))
        {
            var count = await session.ReadOutputAsync(buffer, timeout.Token);
            if (count == 0) break;
            output.Append(Encoding.UTF8.GetString(buffer, 0, count));
        }
    }
    catch (OperationCanceledException) when (timeout.IsCancellationRequested)
    {
        throw new TimeoutException($"Expected '{expected}' was not observed. Captured: {Escape(output.ToString())}");
    }

    if (!output.ToString().Contains(expected, StringComparison.Ordinal))
        throw new InvalidOperationException($"Expected '{expected}' was not observed. Captured: {Escape(output.ToString())}");
    return output.ToString();
}

static async Task VerifyWorkspaceIsolationAsync(string root)
{
    var firstRoot = Path.Combine(root, "workspace-a");
    var secondRoot = Path.Combine(root, "workspace-b");
    await using (var first = await StartShellAsync("cmd", firstRoot))
    {
        await first.WriteInputAsync(Encoding.UTF8.GetBytes("echo WORKSPACE_A>isolation.txt & echo MOOG_WORKSPACE_A_WRITTEN\r"));
        await ReadUntilAsync(first, "MOOG_WORKSPACE_A_WRITTEN", TimeSpan.FromSeconds(15));
    }

    await using (var second = await StartShellAsync("cmd", secondRoot))
    {
        await second.WriteInputAsync(Encoding.UTF8.GetBytes("echo WORKSPACE_B>isolation.txt & echo MOOG_WORKSPACE_B_WRITTEN\r"));
        await ReadUntilAsync(second, "MOOG_WORKSPACE_B_WRITTEN", TimeSpan.FromSeconds(15));
    }

    var firstValue = (await File.ReadAllTextAsync(Path.Combine(firstRoot, "isolation.txt"))).Trim();
    var secondValue = (await File.ReadAllTextAsync(Path.Combine(secondRoot, "isolation.txt"))).Trim();
    if (firstValue != "WORKSPACE_A" || secondValue != "WORKSPACE_B")
        throw new InvalidOperationException("Workspace roots were not isolated as expected.");
}

static async Task VerifyAgentProtocolAsync(string root)
{
    const string token = "moog-phase-one-integration-token-0123456789";
    var start = new ProcessStartInfo("dotnet")
    {
        WorkingDirectory = Directory.GetCurrentDirectory(),
        RedirectStandardOutput = true,
        RedirectStandardError = true,
        UseShellExecute = false,
        CreateNoWindow = true
    };
    start.ArgumentList.Add("run");
    start.ArgumentList.Add("--project");
    start.ArgumentList.Add("src/Moog.CloudTerminal.Agent/Moog.CloudTerminal.Agent.csproj");
    start.ArgumentList.Add("--configuration");
    start.ArgumentList.Add("Release");
    start.ArgumentList.Add("--no-build");
    start.Environment["MOOG_AGENT_TOKEN"] = token;
    start.Environment["MOOG_WORKSPACE_ROOT"] = Path.Combine(root, "agent-workspaces");

    using var process = Process.Start(start) ?? throw new InvalidOperationException("Could not start the Windows execution agent.");
    var stdout = new StringBuilder();
    var stderr = new StringBuilder();
    process.OutputDataReceived += (_, e) => { if (e.Data is not null) stdout.AppendLine(e.Data); };
    process.ErrorDataReceived += (_, e) => { if (e.Data is not null) stderr.AppendLine(e.Data); };
    process.BeginOutputReadLine();
    process.BeginErrorReadLine();

    try
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        using var http = new HttpClient();
        var healthy = false;
        while (!timeout.IsCancellationRequested)
        {
            if (process.HasExited)
                throw new InvalidOperationException($"Agent exited early. stdout: {stdout} stderr: {stderr}");
            try
            {
                using var response = await http.GetAsync("http://127.0.0.1:7081/health", timeout.Token);
                if (response.IsSuccessStatusCode) { healthy = true; break; }
            }
            catch (HttpRequestException) { }
            await Task.Delay(250, timeout.Token);
        }
        if (!healthy) throw new TimeoutException($"Agent health endpoint did not become ready. stderr: {stderr}");

        await VerifyRejectedHandshakeAsync("Bearer invalid-token", "Agent accepted an invalid bearer token.");
        await VerifyRejectedHandshakeAsync("", "Agent accepted a connection without a bearer token.");
        await VerifyInvalidProtocolAsync(token);
        await VerifyInvalidBinaryFrameAsync(token);
        await VerifyOversizedMessageAsync(token);
        await VerifyDoubleCreateRejectedAsync(token);
        await VerifyConcurrentSessionRejectedAsync(token);
        await VerifyWebSocketInputAndExitAsync(token);
        await VerifyWebSocketCloseAsync(token);
    }
    finally
    {
        if (!process.HasExited)
        {
            process.Kill(entireProcessTree: true);
            await process.WaitForExitAsync();
        }
    }
}

static async Task VerifyRejectedHandshakeAsync(string authorization, string failure)
{
    using var socket = new ClientWebSocket();
    socket.Options.SetRequestHeader("Authorization", authorization);
    try
    {
        await socket.ConnectAsync(new Uri("ws://127.0.0.1:7081/terminal"), CancellationToken.None);
        await socket.CloseAsync(WebSocketCloseStatus.NormalClosure, "unexpected acceptance", CancellationToken.None);
        throw new InvalidOperationException(failure);
    }
    catch (WebSocketException) { }
}

static async Task VerifyInvalidProtocolAsync(string token)
{
    using var socket = await ConnectAsync(token);
    await SendAsync(socket, new { type = "protocol.not-a-real-command" }, CancellationToken.None);
    using var frame = await ReceiveJsonAsync(socket, CancellationToken.None);
    if (frame.RootElement.GetProperty("type").GetString() != "session.error")
        throw new InvalidOperationException("Invalid WebSocket protocol message was not rejected.");
}

static async Task VerifyInvalidBinaryFrameAsync(string token)
{
    using var socket = await ConnectAsync(token);
    await socket.SendAsync(new byte[] { 0x01, 0x02 }, WebSocketMessageType.Binary, true, CancellationToken.None);
    using var frame = await ReceiveJsonAsync(socket, CancellationToken.None);
    if (frame.RootElement.GetProperty("type").GetString() != "session.error")
        throw new InvalidOperationException("Binary WebSocket frame was not rejected.");
}

static async Task VerifyOversizedMessageAsync(string token)
{
    using var socket = await ConnectAsync(token);
    var oversized = JsonSerializer.SerializeToUtf8Bytes(new { type = "unknown", data = new string('x', 17 * 1024) });
    await socket.SendAsync(oversized, WebSocketMessageType.Text, true, CancellationToken.None);
    using var frame = await ReceiveJsonAsync(socket, CancellationToken.None);
    if (frame.RootElement.GetProperty("type").GetString() != "session.error")
        throw new InvalidOperationException("Oversized WebSocket message was not rejected.");
}

static async Task VerifyDoubleCreateRejectedAsync(string token)
{
    using var socket = await ConnectAsync(token);
    await CreateCmdSessionAsync(socket);
    await SendAsync(socket, new { type = "session.create", shell = "cmd" }, CancellationToken.None);
    using var frame = await ReceiveJsonAsync(socket, CancellationToken.None);
    if (frame.RootElement.GetProperty("type").GetString() != "session.error")
        throw new InvalidOperationException("A second session on one WebSocket was not rejected.");
}

static async Task VerifyConcurrentSessionRejectedAsync(string token)
{
    using var first = await ConnectAsync(token);
    await CreateCmdSessionAsync(first);

    using var second = new ClientWebSocket();
    second.Options.SetRequestHeader("Authorization", $"Bearer {token}");
    try
    {
        await second.ConnectAsync(new Uri("ws://127.0.0.1:7081/terminal"), CancellationToken.None);
        await second.CloseAsync(WebSocketCloseStatus.NormalClosure, "unexpected acceptance", CancellationToken.None);
        throw new InvalidOperationException("Agent accepted a second concurrent prototype session.");
    }
    catch (WebSocketException) { }
}

static async Task VerifyWebSocketInputAndExitAsync(string token)
{
    using var socket = await ConnectAsync(token);
    await CreateCmdSessionAsync(socket);
    await SendAsync(socket, new { type = "terminal.resize", columns = 110, rows = 32 }, CancellationToken.None);
    await SendAsync(socket, new { type = "terminal.input", data = "echo MOOG_WS_INPUT_OK\r" }, CancellationToken.None);
    await ReadUntilOutputFrameAsync(socket, "MOOG_WS_INPUT_OK", TimeSpan.FromSeconds(20));

    await SendAsync(socket, new { type = "terminal.input", data = "exit\r" }, CancellationToken.None);
    await ReadUntilTypeAsync(socket, "session.exited", TimeSpan.FromSeconds(20));
}

static async Task VerifyWebSocketCloseAsync(string token)
{
    using var socket = await ConnectAsync(token);
    await CreateCmdSessionAsync(socket);
    await SendAsync(socket, new { type = "session.close" }, CancellationToken.None);
    var buffer = new byte[1024];
    using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
    while (true)
    {
        var result = await socket.ReceiveAsync(buffer, timeout.Token);
        if (result.MessageType == WebSocketMessageType.Close) break;
        if (result.MessageType == WebSocketMessageType.Text)
            throw new InvalidOperationException("Unexpected data frame after session.close.");
    }
}

static async Task<ClientWebSocket> ConnectAsync(string token)
{
    var socket = new ClientWebSocket();
    socket.Options.SetRequestHeader("Authorization", $"Bearer {token}");
    await socket.ConnectAsync(new Uri("ws://127.0.0.1:7081/terminal"), CancellationToken.None);
    return socket;
}

static async Task CreateCmdSessionAsync(ClientWebSocket socket)
{
    await SendAsync(socket, new { type = "session.create", shell = "cmd", columns = 100, rows = 30 }, CancellationToken.None);
    await ReadUntilTypeAsync(socket, "session.ready", TimeSpan.FromSeconds(20));
}

static async Task ReadUntilOutputFrameAsync(ClientWebSocket socket, string expected, TimeSpan duration)
{
    var output = new StringBuilder();
    using var timeout = new CancellationTokenSource(duration);
    while (!output.ToString().Contains(expected, StringComparison.Ordinal))
    {
        using var frame = await ReceiveJsonAsync(socket, timeout.Token);
        var type = frame.RootElement.GetProperty("type").GetString();
        if (type == "session.error")
            throw new InvalidOperationException(frame.RootElement.GetProperty("message").GetString());
        if (type == "terminal.output")
        {
            var encoded = frame.RootElement.GetProperty("data").GetString() ?? "";
            output.Append(Encoding.UTF8.GetString(Convert.FromBase64String(encoded)));
        }
    }
}

static async Task ReadUntilTypeAsync(ClientWebSocket socket, string expected, TimeSpan duration)
{
    using var timeout = new CancellationTokenSource(duration);
    while (true)
    {
        using var frame = await ReceiveJsonAsync(socket, timeout.Token);
        var type = frame.RootElement.GetProperty("type").GetString();
        if (type == expected) return;
        if (type == "session.error")
            throw new InvalidOperationException(frame.RootElement.GetProperty("message").GetString());
    }
}

static async Task SendAsync(ClientWebSocket socket, object message, CancellationToken cancellationToken)
{
    var bytes = JsonSerializer.SerializeToUtf8Bytes(message);
    await socket.SendAsync(bytes, WebSocketMessageType.Text, true, cancellationToken);
}

static async Task<JsonDocument> ReceiveJsonAsync(ClientWebSocket socket, CancellationToken cancellationToken)
{
    using var stream = new MemoryStream();
    var buffer = new byte[8192];
    WebSocketReceiveResult result;
    do
    {
        result = await socket.ReceiveAsync(buffer, cancellationToken);
        if (result.MessageType == WebSocketMessageType.Close)
            throw new InvalidOperationException("Agent closed the WebSocket unexpectedly.");
        stream.Write(buffer, 0, result.Count);
    } while (!result.EndOfMessage);
    return JsonDocument.Parse(stream.ToArray());
}

static string Escape(string value) =>
    value.Replace("\u001b", "<ESC>", StringComparison.Ordinal)
         .Replace("\r", "<CR>", StringComparison.Ordinal)
         .Replace("\r", "<LF>\r", StringComparison.Ordinal);
