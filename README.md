# MOOG Cloud Terminal

A browser-based terminal platform that provides authenticated access to real Windows CMD and PowerShell sessions running on cloud-hosted Windows infrastructure.

> **Current status: Planning only.** No application code, infrastructure, builds, tests, installations, or deployments are authorized or performed.

## Product direction

- Browser-only access; users do not install a terminal locally.
- Real command execution on Windows Server (not simulated in the browser).
- CMD and PowerShell modes.
- Browser terminal UI built with Next.js, React, TypeScript, and xterm.js.
- Windows execution broker built with C#/.NET and Windows ConPTY.
- Shared Windows Server host, with distinct Windows identities, process sessions, and per-user filesystem permissions.
- Persistent per-user workspaces.
- Sessions remain available across browser disconnects while the host and process remain running; files persist across host restarts.
- Initial prototype: one user. Multi-user operation only after isolation, resource controls, hosting rights, and licensing are validated.

## Proposed architecture

1. **Web client:** Next.js, React, TypeScript, Tailwind CSS, xterm.js.
2. **Application API:** Node.js services for authentication integration, session orchestration, workspace metadata, and authorization.
3. **Realtime transport:** authenticated HTTPS and WebSockets for terminal input/output, resize, reconnect, and session lifecycle events.
4. **Windows execution agent:** C#/.NET service that brokers ConPTY sessions and launches approved CMD/PowerShell processes under the appropriate Windows identity.
5. **Persistence:** PostgreSQL for application/session metadata; NTFS-backed per-user workspace directories with restrictive ACLs.
6. **Coordination:** Redis where needed for transient session coordination and realtime state.
7. **Operations:** monitoring, audit logs, backups, quotas, and secure deployment configuration.

The browser must never choose its own Windows identity, workspace path, or authorization scope. The server derives these from the authenticated principal. ConPTY is a console interface, not a security boundary; process identity, ACLs, resource limits, and broker hardening provide isolation.

## Development phases

### Phase 1 — Windows execution engine
- Validate the licensed Windows Server environment for the prototype.
- Define the Windows execution agent and broker security model.
- Implement a controlled ConPTY-backed CMD and PowerShell session.
- Define and validate the authenticated WebSocket protocol.
- Demonstrate real command input/output for one test user.

**Exit criteria:** real CMD and PowerShell commands execute on Windows from a browser; session authorization is enforced; no browser-supplied identity or path is trusted.

### Phase 2 — MOOG terminal frontend
- Build the website shell and terminal layout.
- Integrate xterm.js with the realtime protocol.
- Add CMD/PowerShell selection, terminal tabs, resize handling, connection state, and accessible error states.

**Exit criteria:** the frontend can create and operate the Phase 1 terminal session reliably.

### Phase 3 — Persistent workspaces
- Create server-managed per-user workspace directories.
- Apply restrictive NTFS ACLs and safe path handling.
- Add workspace lifecycle and storage accounting.
- Verify files survive logout, reconnect, and host restart.

**Exit criteria:** a user can safely retain and retrieve their own workspace files.

### Phase 4 — Session lifecycle and reconnection
- Add create, close, resize, reconnect, and status operations.
- Associate sessions with authenticated users.
- Recover the browser connection to a still-running session.
- Define process behavior for host or agent restarts.

**Exit criteria:** reconnect works without creating duplicate shells, and lifecycle edge cases are handled.

### Phase 5 — Multi-user isolation
- Provision distinct non-admin Windows identities.
- Enforce process, CPU, memory, disk, and session quotas.
- Apply network egress restrictions and prevent cross-user filesystem/process access.
- Add abuse controls, auditing, monitoring, and operational alerting.

**Exit criteria:** independent users cannot access one another's sessions or data; isolation and quota tests pass.

### Phase 6 — Production readiness
- Complete security review and penetration testing.
- Confirm Windows hosting rights and applicable RDS/licensing requirements with the provider/Microsoft.
- Validate backups, recovery, monitoring, capacity, and incident response.
- Perform load and failure testing.
- Approve production deployment separately.

**Exit criteria:** security, licensing, operational, and capacity reviews are approved before external launch.

## Security baseline

- No shared administrator credentials or routine admin shells.
- No direct public RDP exposure.
- Authentication and authorization on every session and WebSocket operation.
- Per-user Windows identities and NTFS ACLs.
- Strict validation of terminal messages, working directories, and process arguments.
- Process containment and quotas (including Windows Job Objects where appropriate).
- Network egress policy, secrets protection, audit logging, encrypted backups, and management-plane separation.
- No unrestricted public multi-tenant command execution before a security review.

## Important lifecycle distinction

A browser disconnect should not terminate a shell that is intended to remain reconnectable. A Windows host restart can terminate running processes; persistent workspace files should remain on durable storage and be recoverable after restart. The service will not claim process continuity through a host reboot unless a later design explicitly provides it.

## Proposed repository layout

```text
apps/web/
services/api/
services/session-manager/
services/websocket-gateway/
services/windows-agent/
packages/shared-types/
packages/terminal-protocol/
windows/conpty/
windows/process-manager/
windows/workspace-manager/
database/
infrastructure/
docs/
```

## Approval policy

This repository is the project home, but a repository update is not permission to implement.

- Planning and documentation may be prepared and reviewed.
- Do not write application/source code, install software, provision infrastructure, build, test, or deploy until the user explicitly approves that activity and scope.
- Work phase-by-phase. Report completion evidence and request approval before proceeding to the next phase.
- Do not merge a pull request or deploy without explicit approval.
- Approval to plan a phase does not imply approval to code, install, build, test, or deploy.

## Current phase status

| Phase | Status |
|---|---|
| Phase 1 — Windows execution engine | Not started |
| Phase 2 — Frontend | Not started |
| Phase 3 — Persistent workspaces | Not started |
| Phase 4 — Session lifecycle | Not started |
| Phase 5 — Multi-user isolation | Not started |
| Phase 6 — Production readiness | Not started |

All phases remain pending.