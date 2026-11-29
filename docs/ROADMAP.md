# Roadmap

Planned work, not commitments. Nothing here is started unless marked. OctaGrid is pre-alpha; priorities and designs will change. Architecture rules live in [AGENTS.md](../AGENTS.md).

## Platform and architecture

- **Remote mode:** a separate Agent app (Windows/Linux/Docker) and an ASP.NET Core server. Client to server over SignalR, telemetry over WebRTC. Local mode must keep working.
- **Platforms:** Linux and macOS clients, and WASM (Remote mode only, since the browser has no local agent or SQLite).
- **Naming:** unify "connector" and "extension" across code, UI and docs. Changes to `Protocol` and `Extensions.Abstractions` need an explicit compatibility decision.

## Features

- **Dashboards:** sorting and more dashboard types.
- **Discovery:** scan the network for printers.
- **Printer page:** follow-ups to the first version (extended per-printer features).
- **Custom commands:** user-defined commands, Expert mode only, behind a confirmation. A command can be triggered from a dashboard card. Values sent to a printer must be validated and bounded.
- **Toasts:** do not auto-hide a notification while the pointer hovers over it.

## Metrics and challenges

- **Metrics:** prints finished, printers added, and further metrics still to be chosen.
- **Challenges:** achievements or goals built on the metrics.
- Metrics and notifications should read from the same event stream (see below).

## Notifications

Goal: users choose which events they are notified about (print finished, printer added, ...) and through which channel (email, ...).

- **External notification service.** Delivery is handled by a separate service that owns many channels (email and others). OctaGrid does not run SMTP or channel integrations itself. It emits events and the service delivers them.
- **Events:** transport-agnostic event types in `Protocol`, produced by the agent and the application layer.
- **Subscriptions:** per-user rules mapping event types to channels, stored in the application layer and enforced per workspace once the server exists.
- **Internal notifications:** move the app's own notifications (toasts, `INotificationService`) onto the same system, with in-app as one channel.
- **Local mode:** in-app notifications work offline. External channels need a configured connection to the notification service. Credentials follow the credential-store rule.
- **Open questions:** who hosts the service (OctaGrid-hosted or self-hosted), the event delivery contract, and how it fits the commercial model.

## Commercial model

Open-source app. Hosted Remote mode is paid, by printers, agents and workspaces. Self-hosted and single-printer use stay free. Billing code stays separable from the core.

## On hold

- **NuGet publishing** of the SDK packages, until the app is stable. Then revisit SDK versioning and splitting `Protocol` and `Extensions.Abstractions` into their own repository.
- **AI/MCP features inside the product:** a good later step, but not in the near term. Do not build them or add hooks for them yet.
