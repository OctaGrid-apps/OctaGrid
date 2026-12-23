using System.Globalization;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using OctaGrid.Application.Agents;
using OctaGrid.Application.Authorization;
using OctaGrid.Application.Secrets;
using OctaGrid.Application.Validation;
using OctaGrid.Data;
using OctaGrid.Data.Models;
using OctaGrid.Extensions.Models;
using OctaGrid.Extensions.Models.Exceptions;
using OctaGrid.Protocol;
using OctaGrid.Protocol.AgentLink.Requests;
using OctaGrid.Protocol.Permissions;
using OctaGrid.Protocol.Printers;

namespace OctaGrid.Application.Services;

/// <summary>
/// Exports printers to a <see cref="PrinterProfilesFile"/>, reads such a file and creates printers from it, for backups,
/// moving to another install and sharing a setup.
/// </summary>
public sealed class PrinterProfileFilesService
{
    private const string FileField = "file";

    private static readonly ExportPrinterProfilesRequestValidator ExportValidator = new();
    private static readonly ImportPrinterProfilesRequestValidator ImportValidator = new();
    private static readonly PrinterProfileEntryValidator EntryValidator = new();

    // People open these files, so they are indented.
    private static readonly JsonSerializerOptions WriteOptions = new(ProtocolJson.Options) { WriteIndented = true };

    private readonly WorkspaceAccess _access;
    private readonly OctaGridContext _context;
    private readonly DeclaredSecrets _declaredSecrets;
    private readonly IAgentLink _link;
    private readonly ILogger<PrinterProfileFilesService> _logger;
    private readonly PrinterRouting _routing;
    private readonly PrinterSecretStore _secrets;
    private readonly TimeProvider _time;

    public PrinterProfileFilesService(
        OctaGridContext context,
        WorkspaceAccess access,
        PrinterRouting routing,
        PrinterSecretStore secrets,
        DeclaredSecrets declaredSecrets,
        IAgentLink link,
        ILogger<PrinterProfileFilesService>? logger = null,
        TimeProvider? time = null)
    {
        _context = context;
        _access = access;
        _routing = routing;
        _secrets = secrets;
        _declaredSecrets = declaredSecrets;
        _link = link;
        _logger = logger ?? NullLogger<PrinterProfileFilesService>.Instance;
        _time = time ?? TimeProvider.System;
    }

    /// <summary>
    /// Writes the chosen printers of a workspace to <paramref name="destination"/>. Their secrets are written, in plain
    /// text, only when <see cref="ExportPrinterProfilesRequest.IncludeSecrets"/> asks for them, and the actions users wrote
    /// for them only when <see cref="ExportPrinterProfilesRequest.IncludeActions"/> does. Nothing is written when it fails
    /// before the file is complete.
    /// </summary>
    /// <exception cref="ValidationException">The file would be larger than an import reads.</exception>
    /// <exception cref="NotFoundException">A printer is not in the workspace.</exception>
    public async Task Export(Guid userId, Guid workspaceId, ExportPrinterProfilesRequest request, Stream destination, CancellationToken cancellationToken)
    {
        await _access.Require(userId, workspaceId, Permission.ManagePrinters, cancellationToken);
        if (request.IncludeSecrets)
        {
            await _access.Require(userId, workspaceId, Permission.ExportPrinterSecrets, cancellationToken);
        }

        if (request.IncludeActions)
        {
            await _access.Require(userId, workspaceId, Permission.SendCommands, cancellationToken);
        }

        ExportValidator.ValidateOrThrow(request);

        var ids = request.PrinterIds;
        var printers = await _context.Printers
            .AsNoTracking()
            .Where(p => p.WorkspaceId == workspaceId && ids.Contains(p.Id))
            .ToDictionaryAsync(p => p.Id, cancellationToken);

        var entries = new List<PrinterProfileEntry>(ids.Count);
        foreach (var id in ids)
        {
            var printer = printers.GetValueOrDefault(id) ?? throw new NotFoundException(nameof(Printer), id);
            var secrets = request.IncludeSecrets ? _secrets.Read(printer.Id, printer.ProtectedSecrets) : PrinterSecrets.None;
            entries.Add(new PrinterProfileEntry(
                printer.Name,
                printer.ConnectorId,
                printer.Settings,
                secrets.IsEmpty ? null : secrets.Values,
                printer.Enabled,
                request.IncludeActions && printer.UserActions.Count > 0 ? printer.UserActions.OrderBy(a => a.Position).Select(ToFile).ToList() : null));
        }

        var file = new PrinterProfilesFile(PrinterProfilesFile.FormatName, PrinterProfilesFile.CurrentVersion, _time.GetUtcNow(), entries);
        using var content = new MemoryStream();
        await JsonSerializer.SerializeAsync(content, file, WriteOptions, cancellationToken);
        if (content.Length > PrinterProfileLimits.MaxFileBytes)
        {
            throw new ValidationException(nameof(request.PrinterIds), "The file would be too large to import again. Export fewer printers at once.");
        }

        content.Position = 0;
        await content.CopyToAsync(destination, cancellationToken);

        _logger.LogInformation("Exported {PrinterCount} printer(s) from workspace {WorkspaceId} by user {UserId}, IncludeSecrets={IncludeSecrets}, IncludeActions={IncludeActions}",
            entries.Count, workspaceId, userId, request.IncludeSecrets, request.IncludeActions);
    }

    /// <summary>
    /// Reads a printer profile file and checks its layout and the shape of every printer in it. Creates nothing; what it
    /// returns is shown to the user, who chooses what to import.
    /// </summary>
    /// <param name="content">The file, read from its current position to the end. The caller disposes it.</param>
    /// <exception cref="ValidationException">The file is not a printer profile file, is too large, was written by a newer
    /// version, or holds a printer that is not valid.</exception>
    public async Task<PrinterProfilesFile> ReadFile(Guid userId, Guid workspaceId, Stream content, CancellationToken cancellationToken)
    {
        await _access.Require(userId, workspaceId, Permission.ManagePrinters, cancellationToken);

        var bytes = await ReadBoundedAsync(content, cancellationToken);
        PrinterProfilesFile? file;
        try
        {
            file = JsonSerializer.Deserialize<PrinterProfilesFile>(bytes, ProtocolJson.Options);
        }
        catch (JsonException)
        {
            throw NotAProfileFile();
        }

        // Required members are not enforced by the reader, so a file that left them out has nulls here.
        if (file is null || file.Printers is null || !string.Equals(file.Format, PrinterProfilesFile.FormatName, StringComparison.Ordinal) || file.Version < 1)
        {
            throw NotAProfileFile();
        }

        if (file.Version > PrinterProfilesFile.CurrentVersion)
        {
            throw new ValidationException(FileField, "The file was made by a newer version of OctaGrid. Update OctaGrid to import it.");
        }

        if (file.Printers.Count == 0)
        {
            throw new ValidationException(FileField, "The file holds no printers.");
        }

        if (file.Printers.Count > PrinterProfileLimits.MaxPrinters)
        {
            throw new ValidationException(FileField, $"The file holds more than {PrinterProfileLimits.MaxPrinters} printers.");
        }

        var problems = new Problems();
        for (var i = 0; i < file.Printers.Count; i++)
        {
            if (file.Printers[i] is not { } entry)
            {
                problems.Add(i, "A printer in the file is empty.");
                continue;
            }

            foreach (var error in EntryValidator.Validate(entry).Errors)
            {
                problems.Add(i, error.ErrorMessage);
            }
        }

        problems.ThrowIfAny();
        return file;
    }

    /// <summary>
    /// Creates printers from profiles, all of them or none. Each profile is checked against its connector as the printers'
    /// agent describes it: the connector must be there, every value must be one it declares, and every required one must
    /// be given. Only a workspace with no agent yet skips that check; its printers wait for one to be assigned, and a user who
    /// may not read secrets cannot import any there (<see cref="DeclaredSecrets"/>). The actions a profile holds are created
    /// with its printer, under new ids.
    /// </summary>
    /// <exception cref="ForbiddenException">The user may not manage printers, or a profile holds actions and the user may
    /// not send commands.</exception>
    /// <exception cref="ValidationException">A name is taken or given twice, a profile does not suit its connector, the
    /// workspace has several agents and none was chosen, or secrets cannot be checked.</exception>
    /// <exception cref="AgentUnavailableException">The agent cannot be reached to describe its connectors.</exception>
    public async Task<IReadOnlyList<PrinterResponse>> Import(Guid userId, Guid workspaceId, ImportPrinterProfilesRequest request, CancellationToken cancellationToken)
    {
        await _access.Require(userId, workspaceId, Permission.ManagePrinters, cancellationToken);
        ImportValidator.ValidateOrThrow(request);
        if (request.Printers.Any(p => p.Actions is { Count: > 0 }))
        {
            await _access.Require(userId, workspaceId, Permission.SendCommands, cancellationToken);
        }

        var agent = await _routing.AgentForNewPrinter(workspaceId, request.AgentId, cancellationToken);
        if (agent is not null && agent.WorkspaceId != workspaceId)
        {
            throw new ValidationException(nameof(request.AgentId), "The agent is in another workspace.");
        }

        // Without an agent the profiles cannot be checked against a connector; that is only allowed while the workspace
        // has none to check them with.
        if (agent is null && await _context.Agents.AnyAsync(a => a.WorkspaceId == workspaceId, cancellationToken))
        {
            throw new ValidationException(nameof(request.AgentId), "Choose the agent that connects to the printers.");
        }

        if (agent is null)
        {
            foreach (var entry in request.Printers)
            {
                await _declaredSecrets.Require(userId, workspaceId, agentId: null, entry.ConnectorId, entry.Secrets, cancellationToken);
            }
        }

        var connectors = agent is null
            ? null
            : (await _link.SendAsync(agent.Id, new GetConnectorsRequest(), cancellationToken)).Connectors;

        var existing = (await _context.Printers
                .AsNoTracking()
                .Where(p => p.WorkspaceId == workspaceId)
                .Select(p => p.Name)
                .ToListAsync(cancellationToken))
            .Select(n => n.Trim())
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        var named = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        var problems = new Problems();
        for (var i = 0; i < request.Printers.Count; i++)
        {
            var entry = request.Printers[i];
            var name = entry.Name.Trim();
            if (existing.Contains(name))
            {
                problems.Add(i, $"'{name}': a printer with this name is already in the workspace.");
            }
            else if (!named.Add(name))
            {
                problems.Add(i, $"'{name}': two printers have this name.");
            }

            if (connectors is not null)
            {
                var connector = connectors.FirstOrDefault(c => string.Equals(c.Id, entry.ConnectorId, StringComparison.OrdinalIgnoreCase));
                foreach (var problem in ConnectorProblems(entry, name, connector))
                {
                    problems.Add(i, problem);
                }
            }
        }

        problems.ThrowIfAny();

        var printers = new List<(Printer Printer, PrinterSecrets Secrets)>(request.Printers.Count);
        foreach (var entry in request.Printers)
        {
            var printer = Printer.Create(workspaceId, entry.Name.Trim(), entry.ConnectorId, entry.Settings, entry.Enabled, agent);
            var secrets = PrinterSecrets.None.With(entry.Secrets);
            _secrets.Write(printer, secrets);
            foreach (var action in entry.Actions ?? [])
            {
                PrinterActionSettingsService.SaveTo(printer, action with { Id = Guid.Empty });
            }

            printers.Add((printer, secrets));
        }

        // One save: the printers, with their secrets, are created together or not at all.
        await _context.Printers.AddRangeAsync(printers.Select(p => p.Printer), cancellationToken);
        await _context.SaveChangesAsync(cancellationToken);

        _logger.LogInformation("Imported {PrinterCount} printer(s) with {ActionCount} action(s) for agent {AgentId} into workspace {WorkspaceId} by user {UserId}",
            printers.Count, printers.Sum(p => p.Printer.UserActions.Count), agent?.Id, workspaceId, userId);

        return printers
            .Select(p => new PrinterResponse(
                p.Printer.Id, p.Printer.Name, p.Printer.ConnectorId, p.Printer.Settings, p.Secrets.Keys, p.Printer.Enabled,
                p.Printer.Version, p.Printer.AgentId, p.Printer.Status?.State))
            .ToList();
    }

    private static UserPrinterAction ToFile(PrinterUserAction action) =>
        PrinterActionSettingsService.ToDto(action) with { Id = Guid.Empty };

    private static IEnumerable<string> ConnectorProblems(PrinterProfileEntry entry, string name, ConnectorDescriptor? connector)
    {
        if (connector is null)
        {
            yield return $"'{name}': the connector '{entry.ConnectorId}' is not installed on the agent.";
            yield break;
        }

        var fields = connector.Settings.ToDictionary(f => f.Key, StringComparer.Ordinal);
        var secrets = entry.Secrets ?? new Dictionary<string, string>();

        foreach (var (key, value) in entry.Settings)
        {
            if (!fields.TryGetValue(key, out var field) || field.Secret)
            {
                yield return $"'{name}': {connector.DisplayName} has no setting '{key}'.";
            }
            else if (ValueProblem(field, value) is { } problem)
            {
                yield return $"'{name}': {field.Label} {problem}";
            }
        }

        foreach (var key in secrets.Keys)
        {
            if (!fields.TryGetValue(key, out var field) || !field.Secret)
            {
                yield return $"'{name}': {connector.DisplayName} has no secret '{key}'.";
            }
        }

        foreach (var field in connector.Settings.Where(f => f.Required && f.Type != SettingFieldType.Boolean))
        {
            var given = field.Secret ? secrets : entry.Settings;
            if (!given.TryGetValue(field.Key, out var value) || string.IsNullOrWhiteSpace(value))
            {
                yield return $"'{name}': {field.Label} is required.";
            }
        }
    }

    private static string? ValueProblem(SettingField field, string value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return null;
        }

        return field.Type switch
        {
            SettingFieldType.Number when !double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out _) => "must be a number.",
            SettingFieldType.Boolean when !bool.TryParse(value, out _) => "must be true or false.",
            SettingFieldType.Choice when field.Choices is { } choices && !choices.Contains(value) => "must be one of its options.",
            _ => null,
        };
    }

    private static async Task<byte[]> ReadBoundedAsync(Stream content, CancellationToken cancellationToken)
    {
        using var buffer = new MemoryStream();
        var chunk = new byte[81920];
        int read;
        while ((read = await content.ReadAsync(chunk, cancellationToken)) > 0)
        {
            if (buffer.Length + read > PrinterProfileLimits.MaxFileBytes)
            {
                throw new ValidationException(FileField, "The file is too large to be a printer profile file.");
            }

            buffer.Write(chunk, 0, read);
        }

        return buffer.ToArray();
    }

    private static ValidationException NotAProfileFile() =>
        new(FileField, "This is not an OctaGrid printer file, or something in it is missing or damaged.");

    /// <summary>
    /// What is wrong, by printer, each message naming it. One message is thrown as it is, so the user reads it; of very many
    /// only the first are kept.
    /// </summary>
    private sealed class Problems
    {
        private readonly Dictionary<string, List<string>> _byField = [];
        private int _count;

        public void Add(int index, string message)
        {
            _count++;
            if (_count > PrinterProfileLimits.MaxProblems)
            {
                _byField[FileField] = ["There are more problems than the ones listed."];
                return;
            }

            var field = $"Printers[{index}]";
            if (!_byField.TryGetValue(field, out var messages))
            {
                _byField[field] = messages = [];
            }

            messages.Add(PrinterProfileLimits.Shorten(message, PrinterProfileLimits.MaxProblemLength));
        }

        public void ThrowIfAny()
        {
            if (_byField.Count == 0)
            {
                return;
            }

            if (_byField.Count == 1 && _byField.First().Value is [var only])
            {
                throw new ValidationException(_byField.First().Key, only);
            }

            throw new ValidationException(_byField.ToDictionary(f => f.Key, f => (IReadOnlyList<string>)f.Value));
        }
    }
}
