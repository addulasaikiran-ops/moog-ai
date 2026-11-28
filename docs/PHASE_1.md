# Phase 1 — Windows Execution Engine

## Scope implemented in this phase

The Phase 1 prototype contains:

- A Windows-only .NET 8 execution agent.
- A ConPTY-backed shell process implementation.
- CMD and Windows PowerShell 5.1 launch modes.
- An authenticated WebSocket endpoint for a controlled client.
- A one-active-session prototype limit.
- A fixed \`user-001\` workspace derived by the agent; clients cannot choose an identity or filesystem path.
- Protocol messages for create, input, resize, close, output, ready, exit, and error.
- A Windows GitHub Actions workflow that builds the agent and runs a ConPTY smoke test for CMD and PowerShell.

## Runtime configuration

Set these environment variables before starting the agent:

- \`MOOG_AGENT_TOKEN\`: random secret with at least 32 UTF-8 bytes.
- \`MOOG_WORKSPACE_ROOT\`: absolute path to the workspace root, for example \`D:\\MOOG-DATA\`.

The prototype uses \`D:\\MOOG-DATA\\user-001\` as the workspace. The agent binds only to \`127.0.0.1:7081\`; it is not designed to be exposed directly to the public internet.

Run from a Windows machine with .NET 8 installed:

\`\`\`powershell
$env:MOOG_AGENT_TOKEN = "<generate-a-random-secret-of-at-least-32-bytes>"
$env:MOOG_WORKSPACE_ROOT = "D:\\MOOG-DATA"
dotnet run --project .\\src\\Moog.CloudTerminal.Agent\\Moog.CloudTerminal.Agent.csproj
\`\`\`

A controlled WebSocket client connects to \`ws://127.0.0.1:7081/terminal\` and supplies \`Authorization: Bearer <token>\` during the WebSocket handshake. Browser clients cannot set arbitrary WebSocket headers; a trusted application gateway will authenticate the browser and connect to this loopback-only agent in a later integration step.

## Protocol

Client messages are JSON text frames:

- \`{"type":"session.create","shell":"cmd","columns":120,"rows":30}\`
- \`{"type":"session.create","shell":"powershell","columns":120,"rows":30}\`
- \`{"type":"terminal.input","data":"ver\\\\r"}\`
- \`{"type":"terminal.resize","columns":140,"rows":40}\`
- \`{"type":"session.close"}\`

Server messages:

- \`session.ready\` — includes the shell process ID.
- \`terminal.output\` — base64-encoded terminal bytes in \`data\`.
- \`session.exited\`
- \`session.error\`

The current prototype accepts text protocol frames up to 16 KiB, limits input payloads to 8 KiB, and validates terminal dimensions. The one-session semaphore returns HTTP 429 when another session is already connected.

## Security and operational limitations

This is a controlled one-user prototype, not a public multi-tenant terminal service.

- The agent binds to loopback only and uses a bearer token. Keep the token out of source control and logs.
- Run the agent as a dedicated, non-administrator Windows account. Configure NTFS ACLs on the workspace so only that identity and approved administrators can access it.
- Do not expose port 7081 or RDP publicly.
- The prototype launches shells under the agent's Windows identity. Per-user Windows identity provisioning, resource quotas, network egress restrictions, Job Object containment, and hardened multi-user brokering remain later security work.
- The current WebSocket session ends when the browser/client disconnects; reconnectable detached sessions are Phase 4.
- Host reboot terminates running shells. Workspace persistence depends on durable storage.
- The endpoint uses a bearer header, so a trusted backend gateway is required before browser integration.
- This prototype has not been security-reviewed and must not be exposed to untrusted users.

## Verification

GitHub Actions runs on \`windows-latest\` and is configured to:

1. Restore and build the .NET agent.
2. Build the ConPTY smoke test.
3. Execute \`ver\` in CMD and \`Get-Location\` in Windows PowerShell through ConPTY.
4. Verify terminal resizing.

A green GitHub Actions run verifies behavior on Microsoft's hosted Windows runner. It does not prove deployment or operation on the user's own Windows Server. Final Phase 1 sign-off still requires a controlled run on the intended licensed Windows Server host.

## Phase 1 completion gate

- [ ] Windows build passes.
- [ ] CMD ConPTY smoke test passes.
- [ ] Windows PowerShell ConPTY smoke test passes.
- [ ] Authenticated WebSocket protocol is verified end-to-end.
- [ ] Invalid token is rejected and a second concurrent prototype session is rejected.
- [ ] The agent is run under a dedicated non-admin account on the intended Windows Server.
- [ ] Real command execution is verified from a controlled client on that host.
