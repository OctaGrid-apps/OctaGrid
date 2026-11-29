# Plan: role permissions

Status: all four steps built. Steps 1 and 2 are committed; 3 and 4 are uncommitted. Not yet checked in the running app, and the list pages (printers, agents, workspaces, dashboards) have no headless test of their own. Closes the permissions part of finding M4 in [ARCHITECTURE-REVIEW.md](ARCHITECTURE-REVIEW.md).

## Goal

Restrict actions and features by workspace role, so that changing what a role may do is a one-line edit in one file and never touches services, contracts or views.

## Where we are

- `Role` (Owner, Admin, Reader) is stored on `WorkspaceMember` and never checked. `ValidateUserAccess` tests membership only, at 17 places in `Application/Services`; `ValidateAgentAccess` (9 places) builds on it, and `WorkspacesService.Update` has its own inline membership check.
- The UI gets `WorkspaceSummaryResponse.UserRole` as a string and does nothing with it.
- Local mode has one implicit user who owns the one workspace. Roles only matter in Remote mode, but the checks must run in both.

## Design

### 1. Code asks for a permission, never for a role

A permission names something a user can do. Services, contracts and views only ever mention permissions. Roles appear in exactly one place: the table that maps a role to its permissions.

`OctaGrid.Protocol/Permissions/Permission.cs`, an enum sent as its name. New values are added at the end (additive).

| Permission | Covers |
|---|---|
| `View` | Read the workspace, printers, telemetry, file lists, thumbnails, events and console output. No separate console permission, as already decided. |
| `ControlPrint` | Start, pause, resume, stop. |
| `ManageFiles` | Upload and delete printer files. |
| `SendCommands` | Console commands; later custom commands. Still needs Expert mode on the client. |
| `ManagePrinters` | Create, edit, enable, delete, assign to an agent, test a connection. |
| `ManageDashboards` | Create, edit, delete, set default. |
| `ManageAgents` | Create and rename agents; later pairing and revoking. |
| `ManageExtensions` | Install, approve, enable, uninstall, developer folder. |
| `ManageWorkspace` | Rename; later delete. |
| `ManageMembers` | Invite, remove, change roles. No service yet; reserved so the table is complete. |

### 2. One table decides what a role may do

`OctaGrid.Application/Authorization/RolePermissions.cs`:

```csharp
internal static class RolePermissions
{
    private static readonly Permission[] Reader = [Permission.View];

    private static readonly Permission[] Operator = [.. Reader, Permission.ControlPrint, Permission.ManageFiles];

    private static readonly Permission[] Admin =
    [
        .. Operator,
        Permission.SendCommands,
        Permission.ManagePrinters, Permission.ManageDashboards,
        Permission.ManageAgents, Permission.ManageExtensions,
    ];

    private static readonly Permission[] Owner = [.. Admin, Permission.ManageWorkspace, Permission.ManageMembers];
}
```

To change a role's privileges, edit this file. To add a role (for example an Operator who may print but not configure), add an enum value and one array. Nothing else changes.

The table sits behind `IPermissionPolicy` (`IReadOnlySet<Permission> For(Role role)`). The default implementation reads the table. If per-workspace custom roles are ever wanted, a data-backed implementation replaces it without touching a service. That implementation is not part of this plan.

### 3. One check, inside the service

`WorkspaceAccess` (scoped, in `Application/Authorization`) replaces both helpers:

```csharp
Task Require(Guid userId, Guid workspaceId, Permission permission, CancellationToken cancellationToken);
Task RequireForAgent(Guid userId, Guid agentId, Permission permission, CancellationToken cancellationToken);
```

It loads the member's role in one query, asks the policy and throws. Two outcomes:

- **Not a member:** unchanged, `AuthenticationException`.
- **Member without the permission:** new `ForbiddenException` in `Extensions.Models/Exceptions`, with its own `TypeUri` so the future server maps it to `403`. Additive.

Every existing call site names the permission it needs:

| Service | Methods | Permission |
|---|---|---|
| `PrintersService` | `GetPrinter`, `GetPrintersList` | `View` |
| `PrintersService` | `Create`, `Update`, `UpdateIdentity`, `SetEnabled`, `Delete`, `AddSavedSecrets` | `ManagePrinters` |
| `PrinterCommandsService` | `GetFiles`, `GetThumbnail`, `GetConsole`, `GetEvents`, `RequestState` | `View` |
| `PrinterCommandsService` | `StartPrint`, `PausePrint`, `ResumePrint`, `StopPrint` | `ControlPrint` |
| `PrinterCommandsService` | `UploadFile`, `DeleteFile` | `ManageFiles` |
| `PrinterCommandsService` | `SendConsoleCommand` | `SendCommands` |
| `PrinterCommandsService` | `TestConnection` | `ManagePrinters` |
| `DashboardsService` | `GetList` | `View` |
| `DashboardsService` | `Create`, `Update`, `SetDefault`, `Delete` | `ManageDashboards` |
| `AgentsService` | `GetList` | `View` |
| `AgentsService` | `Create`, `Update` | `ManageAgents` |
| `AgentsService` | `AssignPrinter` | `ManagePrinters` |
| `ExtensionsService` | `GetList`, `GetDeveloperFolder` | `View` |
| `ExtensionsService` | everything else | `ManageExtensions` |
| `WorkspacesService` | `Update` | `ManageWorkspace` |

`PrinterCommandsService` authorizes through `PrintersService.GetAgentId` today, which checks membership only. `GetAgentId` and `GetAgentIds` take the permission as an argument.

The agent is not involved. It has no user identity, and since M9 every user request passes through an `Application` service before it reaches the link.

### 4. The client is told what the user may do

- `WorkspaceResponse` and `WorkspaceSummaryResponse` get `IReadOnlyList<Permission>? Permissions = null` (additive). The server fills it from the same policy, so the client never maps roles itself.
- `Client` gets a small `WorkspacePermissions` service holding the set for the selected workspace, refreshed on workspace change and on `EntityChanged` for the workspace.
- ViewModels use it in `CanExecute` and in visibility. The rule already agreed for the printer page applies everywhere: hide what the user may not do, do not show it disabled.
- Console input needs `SendCommands` and Expert mode. The server checks only the permission and never trusts the toggle.
- The client check is for presentation only. The service check is the one that counts.

### 5. Local mode

The implicit user is the workspace Owner, so every check passes and nothing is hidden. Same services, same code path, no `if (local)` anywhere.

## Steps

Each is one PR and leaves the app working.

1. **Model and policy (done, uncommitted on `feat/role-permissions`).** `Permission`, `ForbiddenException`, `IPermissionPolicy`, `RolePermissions`. Tests: the table as data (role by permission), and that every role includes `View`.
2. **Enforce (done, uncommitted on `feat/role-permissions`).** `WorkspaceAccess`; replace the 26 helper calls and the inline check in `WorkspacesService.Update` using the table above; remove `ValidateUserAccess` and `ValidateAgentAccess`. Tests: per service, a Reader is refused each write and allowed each read; the existing non-member tests stay.
3. **Expose (done, uncommitted on `feat/role-permissions`).** `Permissions` on the workspace responses, `WorkspacePermissions` in the client, design-time data updated.
4. **Gate the UI (done, uncommitted on `feat/role-permissions`).** Commands and visibility on printers, dashboards, files, console, extensions and settings. Headless tests with a Reader's permission set.

No entity changes, so `InitialCreate` is not regenerated.

## Decisions

- **`SendCommands` for Admin:** yes (decided 2026-11-16).
- **Operator role:** added now, with `View`, `ControlPrint` and `ManageFiles` (decided 2026-11-16).
- **Admin and Owner:** Admin has everything except `ManageWorkspace` and `ManageMembers`. Proposed, not explicitly confirmed.

## Out of scope

- The account entity and billing limits (the other half of M4).
- Member management screens and invitations.
- An audit trail for sent commands; it belongs with the event stream (C4).
- Custom roles per workspace.
