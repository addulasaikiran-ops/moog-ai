using System.Diagnostics;
using System.Net.WebSockets;
using System.Text;
using System.Text.Json;
using Moog.CloudTerminal.Agent;

if (!OperatingSystem.IsWindows())
{
    Console.WriteLine("SKIP: ConPTY smoke test requires Windows.");
    return 0;
}

var workspace = Path.Combine(Path.GetTempPath(), "moog-conpty-smoke", Guid.NewGuid().ToString("N"));
Directory.CreateDirectory(workspace);

await VerifyShellAsync("cmd", "echo MOOG_CMD_OK\r\n", "MOOG_CMD_OK", workspace);
await VerifyShellAsync("powershell", "Write-Output 'MOOG_PS_OK'\r\n", "MOOG_PS_OK", workspace);
await VerifyAgentWebSocketAsync(workspace);

Console.WriteLine("PASS: CMD, PowerShell, authenticated WebSocket, and single-session guard.");
return 0;

static async Task VerifyShellAsync(string shell, string command, string expected, string workspace)
{
    await using var session = new ConPtySession(workspace);
    await session.StartAsync(shell, 100, 30);
    session.Resize(110, 32);
    // Wait for the shell/console host to attach before sending a complete Enter sequence.
    await Task.Delay(1500);
    await session.WriteInputAsync(Encoding.UTF8.GetBytes(command));

    var output = new StringBuilder();
    var buffer = new byte[4096];
    using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(20));

    try
    {
        while (!output.ToString().Contains(expected, StringComparison.OrdinalIgnoreCase))
        {
            var count = await session.ReadOutputAsync(buffer, timeout.Token);
            if (count == 0) break;
            output.Append(Encoding.UTF8.GetString(buffer, 0, count));
        }
    }
    catch (OperationCanceledException) when (timeout.IsCancellationRequested)
    {
        throw new TimeoutException($"{shell} did not produce '{expected}' within 20 seconds. Captured: {EscapeForDiagnostics(output.ToString())}");
    }

    if (!output.ToString().Contains(expected, StringComparison.OrdinalIgnoreCase))
        throw new InvalidOperationException($"{shell} did not return expected output '{expected}'. Captured: {EscapeForDiagnostics(output.ToString())}");
}

static async Task VerifyAgentWebSocketAsync(string workspace)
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
    start.Environment["MOOG_WORKSPACE_ROOT"] = Path.Combine(workspace, "agent-workspaces");

    using var process = Process.Start(start) ?? throw new InvalidOperationException("Could not start the Windows execution agent.");
    var stdout = new StringBuilder();
    var stderr = new StringBuilder();
    process.OutputDataReceived += (_, e) => { if (e.Data is not null) stdout.AppendLine(e.Data); };
    process.ErrorDataReceived += (_, e) => { if (e.Data is not null) stderr.AppendLine(e.Data); };
    process.BeginOutputReadLine();
    process.BeginErrorReadLine();

    try
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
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

        using (var rejected = new ClientWebSocket())
        {
            rejected.Options.SetRequestHeader("Authorization", "Bearer invalid-token");
            try
            {
                await rejected.ConnectAsync(new Uri("ws://127.0.0.1:7081/terminal"), timeout.Token);
                throw new InvalidOperationException("Agent accepted an invalid bearer token.");
            }
            catch (WebSocketException) { }
        }

        using var socket = new ClientWebSocket();
        socket.Options.SetRequestHeader("Authorization", $"Bearer {token}");
        await socket.ConnectAsync(new Uri("ws://127.0.0.1:7081/terminal"), timeout.Token);
        await SendAsync(socket, new { type = "session.create", shell = "cmd", columns = 100, rows = 30 }, timeout.Token);
        var ready = await ReceiveJsonAsync(socket, timeout.Token);
        if (ready.RootElement.GetProperty("type").GetString() != "session.ready")
            throw new InvalidOperationException("Agent did not send session.ready.");

        using (var second = new ClientWebSocket())
        {
            second.Options.SetRequestHeader("Authorization", $"Bearer {token}");
            try
            {
                await second.ConnectAsync(new Uri("ws://127.0.0.1:7081/terminal"), timeout.Token);
                throw new InvalidOperationException("Agent accepted a second concurrent prototype session.");
            }
            catch (WebSocketException) { }
        }

        await SendAsync(socket, new { type = "terminal.input", data = "ver\r" }, timeout.Token);
        var received = new StringBuilder();
        while (!received.ToString().Contains("Microsoft Windows", StringComparison.OrdinalIgnoreCase))
        {
            var frame = await ReceiveJsonAsync(socket, timeout.Token);
            var type = frame.RootElement.GetProperty("type").GetString();
            if (type == "terminal.output")
            {
                var encoded = frame.RootElement.GetProperty("data").GetString() ?? "";
                received.Append(Encoding.UTF8.GetString(Convert.FromBase64String(encoded)));
            }
            else if (type == "session.error")
            {
                throw new InvalidOperationException(frame.RootElement.GetProperty("message").GetString());
            }
        }

        await SendAsync(socket, new { type = "session.close" }, timeout.Token);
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

static string EscapeForDiagnostics(string value) =>
    value.Replace("\u001b", "<ESC>", StringComparison.Ordinal)
         .Replace("\r", "<CR>", StringComparison.Ordinal)
         .Replace("\n", "<LF>\n", StringComparison.Ordinal);
