# MOOG Cloud Terminal — Project Plan

**Repository:** https://github.com/addulasaikiran-ops/moog-ai  
**Default branch:** `main`  
**Status:** Planning only; implementation has not been authorized.

## Product goal

Provide browser access to real Windows CMD and PowerShell sessions hosted in the cloud, with persistent per-user workspaces and secure session reconnection.

## Decisions

- Shared Windows Server host; continuously running for the prototype.
- One-user prototype first; multi-user only after isolation and licensing validation.
- Real Windows execution through a C#/.NET broker and ConPTY.
- Next.js/React/TypeScript + xterm.js browser client.
- Authenticated WebSockets for terminal I/O.
- Persistent NTFS storage with per-user ACLs.
- PostgreSQL for metadata; Redis for coordination if required.

## Phase gates

1. **Windows execution engine:** one authenticated browser user can run real CMD and PowerShell commands through ConPTY.
2. **Frontend:** custom MOOG terminal UI operates the real execution engine.
3. **Persistent workspaces:** user files remain isolated and survive reconnect/logout/host restart.
4. **Session lifecycle:** create, close, resize, reconnect, and recovery behavior are verified.
5. **Multi-user isolation:** distinct non-admin identities, quotas, egress controls, and cross-user isolation tests.
6. **Production readiness:** security review, licensing confirmation, backups, monitoring, load/failure testing, and separately approved deployment.

## Cross-cutting requirements

- Never trust a client-supplied user identity, workspace path, or authorization scope.
- Never expose public RDP.
- Use non-admin Windows identities and restrictive NTFS ACLs.
- ConPTY is not an isolation boundary; broker/process security is required.
- Apply session, CPU, memory, process, and storage limits before multi-user launch.
- Audit execution/session activity and protect backups and secrets.
- Distinguish browser reconnect from host reboot: running shells may be lost on host restart, while durable files must remain.

## Approval and change control

No application code, dependency installation, infrastructure provisioning, builds, tests, or deployments without explicit approval for that activity and scope. Complete and report one phase at a time. Do not merge PRs or deploy without explicit approval.

## Current status

All six phases are **Not started**. This document records the plan only; it is not evidence that any phase has been implemented or tested.
