using System.Text;
using Moog.CloudTerminal.Agent;

if (!OperatingSystem.IsWindows())
{
    Console.WriteLine("SKIP: ConPTY smoke test requires Windows.");
    return 0;
}

var workspace = Path.Combine(Path.GetTempPath(), "moog-conpty-smoke", Guid.NewGuid().ToString("N"));
Directory.CreateDirectory(workspace);

await VerifyShellAsync("cmd", "ver\r", "Microsoft Windows", workspace);
await VerifyShellAsync("powershell", "Get-Location\r", workspace, workspace);

Console.WriteLine("PASS: CMD and Windows PowerShell executed through ConPTY.");
return 0;

static async Task VerifyShellAsync(string shell, string command, string expected, string workspace)
{
    await using var session = new ConPtySession(workspace);
    await session.StartAsync(shell, 100, 30);
    session.Resize(110, 32);
    await session.WriteInputAsync(Encoding.UTF8.GetBytes(command));

    var output = new StringBuilder();
    var buffer = new byte[4096];
    using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(20));

    while (!output.ToString().Contains(expected, StringComparison.OrdinalIgnoreCase))
    {
        var count = await session.ReadOutputAsync(buffer, timeout.Token);
        if (count == 0) break;
        output.Append(Encoding.UTF8.GetString(buffer, 0, count));
    }

    if (!output.ToString().Contains(expected, StringComparison.OrdinalIgnoreCase))
        throw new InvalidOperationException($"{shell} did not return expected output '{expected}'. Captured: {output}");
}
