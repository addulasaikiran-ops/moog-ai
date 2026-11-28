# MOOG Cloud Terminal — Windows Server test requirements

This is a preparation checklist only. No server has been provisioned, purchased, or deployed.

## Recommended test host

- **OS:** Windows Server 2022 or Windows Server 2025, fully patched, Desktop Experience installation.
- **ConPTY baseline:** Windows Server 2019 is the documented minimum; 2022/2025 are preferred test targets.
- **Runtime:** .NET 10 LTS runtime for the framework-dependent agent build. Keep the host and runtime on current monthly security patches.
- **Prototype capacity:** one active terminal session only (the current Phase 1 guard). A reasonable lab starting point is 2–4 vCPU, 8 GB RAM, 80 GB OS disk, plus a separate durable workspace disk sized for the expected data. This is a starting estimate, not a production sizing guarantee.
- **License:** use a properly licensed Windows Server installation or a cloud image whose licensing terms cover the intended use. Confirm any required Windows Server CALs with the licensing provider before multi-user use.

## Identity and permissions

- Create a dedicated local or domain service identity for the agent; it must not be a member of local Administrators.
- Grant only the right required to run the agent as a service (if installed as a service).
- Deny interactive/RDP logon for the service identity unless a documented diagnostic exception is approved.
- Give the service identity Modify access only to its designated workspace directory.
- Keep workspace data on durable storage with backup and restore tested.
- Do not run the agent as LocalSystem, a domain administrator, or a personal administrator account.
- Record `whoami /all` and the agent process identity during acceptance testing.

## Network and host controls

- Keep the agent bound to `127.0.0.1:7081`; do not expose port 7081 publicly or to the LAN.
- Do not expose RDP (3389) to the public internet. Use a private VPN, cloud bastion, or tightly restricted management network.
- Put any browser-facing application gateway in front of the agent; browsers cannot attach arbitrary Authorization headers to native WebSocket handshakes.
- Use a long random `MOOG_AGENT_TOKEN` from a secret store/environment configuration. Never commit it or print it in logs.
- Apply outbound network restrictions appropriate to the test; do not assume shell commands are safe.
- Enable Windows Defender/endpoint protection, host firewall, security updates, and centralized event collection where available.

## Acceptance test sequence

Run these only after the CI smoke tests pass and the host is approved for testing.

1. **Host baseline:** confirm OS build, latest updates, .NET 10 runtime, clock sync, disk health, and firewall profile.
2. **Least privilege:** verify the agent service identity is not an administrator; capture `whoami /all` from the agent and a shell.
3. **CMD:** execute a harmless marker command and verify its output reaches the client.
4. **PowerShell 5.1:** verify `$PSVersionTable.PSVersion`, `Get-Location`, and a marker output.
5. **Terminal I/O:** verify input, output, resize, Unicode, long output, Ctrl+C, session close, and process exit reporting.
6. **WebSocket auth:** valid token accepted; missing/invalid token rejected; oversized/invalid messages rejected.
7. **Session guard:** first session accepted; second concurrent session rejected; first session remains usable; closing it allows a new session.
8. **Workspace ACL:** the service identity can write in its own workspace but cannot read/write protected paths or another user's workspace.
9. **Persistence:** workspace files survive agent restart and host reboot; active shell processes are expected to terminate on reboot in Phase 1.
10. **Recovery and logs:** confirm clean agent restart, no secrets in logs, and no public listener.

## Sign-off evidence

Collect the Windows Server version/build, .NET runtime version, service identity and group membership, workspace ACL listing, firewall/listener output, CI run URL, and pass/fail evidence for every acceptance test. Redact hostnames, public IPs, usernames, and secrets before sharing logs.

## Explicitly out of scope

No server purchase, cloud subscription, VM creation, firewall change, public exposure, production deployment, multi-user identity brokering, or PR merge is authorized by this checklist. Those actions require separate approval.
