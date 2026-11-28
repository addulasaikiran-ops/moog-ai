using System.Text;
using Moog.CloudTerminal.Agent;

if (!OperatingSystem.IsWindows())
{
    Console.WriteLine("SKIP: ConPTY smoke test requires Windows.");
    return 0;
}

var workspace = Path.Combine(Path.GetTempPath(), "moog-conpty-smoke", Guid.NewGuid().ToString("N"));
await using var session = new ConPtySession(workspace);
await session.StartAsync("cmd", 100, 30);

await session.WriteInputAsync(Encoding.UTF8.GetBytes("echo MOOG_CONPTY_SMOKE_OK\r"));
var output = new StringBuilder();
var buffer = new byte[4096];
using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));

while (!output.ToString().Contains("MOOG_CONPTY_SMOKE_OK", StringComparison.Ordinal))
{
    var count = await session.ReadOutputAsync(buffer, timeout.Token);
    if (count == 0) break;
    output.Append(Encoding.UTF8.GetString(buffer, 0, count));
}

if (!output.ToString().Contains("MOOG_CONPTY_SMOKE_OK", StringComparison.Ordinal))
    throw new InvalidOperationException("CMD did not return the expected ConPTY output.");

Console.WriteLine("PASS: CMD executed through Windows ConPTY.");
return 0;
