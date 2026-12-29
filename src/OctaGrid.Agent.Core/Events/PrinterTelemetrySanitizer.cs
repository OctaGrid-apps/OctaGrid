using OctaGrid.Extensions.Models;

namespace OctaGrid.Agent.Core.Events;

/// <summary>
/// Holds a connector's snapshot to <see cref="PrinterTelemetryLimits"/> before the host uses it. Extensions are not
/// trusted, so this also copes with what the types forbid: null lists and entries, and enum values that do not exist.
/// It is the single place snapshots are cleaned, so the events recorded, the history stored and the state sent on are
/// all made from the same snapshot.
/// </summary>
public sealed class PrinterTelemetrySanitizer
{
    private const string Ellipsis = "…";
    private const int MaxFilamentUnits = 32;
    private const int MaxSlotsPerUnit = 16;

    public PrinterTelemetrySanitizer(PrinterTelemetryLimits? limits = null)
    {
        Limits = limits ?? new PrinterTelemetryLimits();
    }

    /// <summary>The limits applied.</summary>
    public PrinterTelemetryLimits Limits { get; }

    /// <summary>
    /// Returns the snapshot held to the limits.
    /// <list type="bullet">
    /// <item>Conditions: at most <see cref="PrinterTelemetryLimits.MaxConditions"/> (the most serious kept), each with a
    /// trimmed, length-limited code and message, one per code; entries without text are dropped, and
    /// <see cref="PrinterCondition.Since"/> is cleared, because only the host sets it. An identity to trust or a suggested
    /// address that is too long or has control characters becomes null.</item>
    /// <item>Tools: entries without an id, with an id that is too long, or repeating an earlier id or index are dropped,
    /// as is a negative index; at most <see cref="PrinterTelemetryLimits.MaxTools"/>.</item>
    /// <item>Temperatures: entries without an id, with an id that is too long, or repeating an earlier id are dropped;
    /// a value that is not a finite number becomes null, an unknown role becomes <see cref="TemperatureRole.Other"/>,
    /// and a tool id that matches no kept tool becomes null; at most <see cref="PrinterTelemetryLimits.MaxTemperatures"/>.</item>
    /// <item>Filament units: entries without a name or slot list are dropped, as are slots that are null or have a
    /// number below 1; at most 32 units of 16 slots, texts length-limited, and a colour that is not six hex digits
    /// becomes null.</item>
    /// </list>
    /// All four lists are always copied into lists of the host's own, so a connector that changes its lists after sending
    /// cannot change what was sent. Returns the same instance only when all four are empty.
    /// </summary>
    public PrinterTelemetry Sanitize(PrinterTelemetry telemetry)
    {
        ArgumentNullException.ThrowIfNull(telemetry);

        var hasConditions = telemetry.Conditions is not { Count: 0 };
        var hasTools = telemetry.Tools is not { Count: 0 };
        var hasTemperatures = telemetry.Temperatures is not { Count: 0 };
        var hasFilaments = telemetry.FilamentUnits is not { Count: 0 };
        if (!hasConditions && !hasTools && !hasTemperatures && !hasFilaments)
        {
            return telemetry;
        }

        var conditions = !hasConditions ? []
            : IsClean(telemetry.Conditions) ? [.. telemetry.Conditions]
            : CleanConditions(telemetry.Conditions);
        var tools = hasTools ? CleanTools(telemetry.Tools) : [];
        var temperatures = hasTemperatures ? CleanTemperatures(telemetry.Temperatures, tools) : [];
        var filaments = hasFilaments ? CleanFilaments(telemetry.FilamentUnits) : [];
        return telemetry with { Conditions = conditions, Tools = tools, Temperatures = temperatures, FilamentUnits = filaments };
    }

    private FilamentUnit[] CleanFilaments(IReadOnlyList<FilamentUnit>? units) =>
    [
        .. (units ?? [])
            .Where(u => u?.Slots is not null && !string.IsNullOrWhiteSpace(u.Name))
            .Take(MaxFilamentUnits)
            .Select(u => new FilamentUnit(
                CleanName(u.Name)!,
                [
                    .. u.Slots.Where(s => s is { Number: > 0 }).Take(MaxSlotsPerUnit).Select(s => s with
                    {
                        Type = CleanName(s.Type),
                        Color = s.Color is { Length: 6 } color && color.All(char.IsAsciiHexDigit) ? color : null,
                    }),
                ])),
    ];

    private PrinterTool[] CleanTools(IReadOnlyList<PrinterTool>? tools)
    {
        var cleaned = new List<PrinterTool>();
        var ids = new HashSet<string>(StringComparer.Ordinal);
        var indexes = new HashSet<int>();
        foreach (var tool in tools ?? [])
        {
            if (tool is null || !IsUsableId(tool.Id) || tool.Index < 0 || !ids.Add(tool.Id) || !indexes.Add(tool.Index))
            {
                continue;
            }

            cleaned.Add(tool with
            {
                Name = CleanName(tool.Name),
                NozzleDiameter = tool.NozzleDiameter is { } diameter && double.IsFinite(diameter) && diameter > 0 ? diameter : null
            });
            if (cleaned.Count == Limits.MaxTools)
            {
                break;
            }
        }

        return [.. cleaned];
    }

    private TemperatureSensor[] CleanTemperatures(IReadOnlyList<TemperatureSensor>? temperatures, PrinterTool[] tools)
    {
        var cleaned = new List<TemperatureSensor>();
        var ids = new HashSet<string>(StringComparer.Ordinal);
        foreach (var sensor in temperatures ?? [])
        {
            if (sensor is null || !IsUsableId(sensor.Id) || !ids.Add(sensor.Id))
            {
                continue;
            }

            cleaned.Add(sensor with
            {
                Role = Enum.IsDefined(sensor.Role) ? sensor.Role : TemperatureRole.Other,
                Current = Finite(sensor.Current),
                Target = Finite(sensor.Target),
                Name = CleanName(sensor.Name),
                ToolId = sensor.ToolId is { } toolId && Array.Exists(tools, t => t.Id == toolId) ? toolId : null
            });
            if (cleaned.Count == Limits.MaxTemperatures)
            {
                break;
            }
        }

        return [.. cleaned];
    }

    private PrinterCondition[] CleanConditions(IReadOnlyList<PrinterCondition>? conditions)
    {
        var cleaned = new List<PrinterCondition>();
        var codes = new HashSet<string>(StringComparer.Ordinal);
        foreach (var condition in (conditions ?? []).Where(IsUsable).OrderByDescending(c => c.Severity))
        {
            var code = Limit(condition.Code.Trim(), Limits.MaxCodeLength);
            if (!codes.Add(code))
            {
                continue;
            }

            cleaned.Add(condition with
            {
                Code = code,
                Message = Limit(condition.Message.Trim(), Limits.MaxMessageLength),
                Since = null,
                IdentityToTrust = IsUsableIdentity(condition.IdentityToTrust) ? condition.IdentityToTrust : null,
                SuggestedAddress = IsUsableIdentity(condition.SuggestedAddress) ? condition.SuggestedAddress : null,
            });
            if (cleaned.Count == Limits.MaxConditions)
            {
                break;
            }
        }

        return [.. cleaned];
    }

    // Conditions that already fit are copied, not rebuilt.
    private bool IsClean(IReadOnlyList<PrinterCondition>? conditions)
    {
        if (conditions is null || conditions.Count > Limits.MaxConditions)
        {
            return false;
        }

        for (var i = 0; i < conditions.Count; i++)
        {
            var condition = conditions[i];
            if (!IsUsable(condition)
                || condition.Since is not null
                || !IsUsableIdentity(condition.IdentityToTrust)
                || !IsUsableIdentity(condition.SuggestedAddress)
                || !IsTidy(condition.Code, Limits.MaxCodeLength)
                || !IsTidy(condition.Message, Limits.MaxMessageLength))
            {
                return false;
            }

            for (var earlier = 0; earlier < i; earlier++)
            {
                if (conditions[earlier].Code == condition.Code)
                {
                    return false;
                }
            }
        }

        return true;
    }

    private static bool IsUsable(PrinterCondition? condition) =>
        condition is not null && !string.IsNullOrWhiteSpace(condition.Code) && !string.IsNullOrWhiteSpace(condition.Message);

    private bool IsUsableIdentity(string? identity) =>
        identity is null
        || (!string.IsNullOrWhiteSpace(identity) && IsTidy(identity, Limits.MaxIdentityLength) && !identity.Any(char.IsControl));

    private static bool IsTidy(string text, int maxLength) =>
        text.Length <= maxLength && !char.IsWhiteSpace(text[0]) && !char.IsWhiteSpace(text[^1]);

    // Ids are compared as they are, so one with surrounding spaces is refused rather than trimmed into another id.
    private bool IsUsableId(string? id) =>
        !string.IsNullOrWhiteSpace(id) && id.Length <= Limits.MaxIdLength && IsTidy(id, Limits.MaxIdLength);

    private string? CleanName(string? name) =>
        string.IsNullOrWhiteSpace(name) ? null : Limit(name.Trim(), Limits.MaxNameLength);

    private static double? Finite(double? value) => value is { } v && double.IsFinite(v) ? v : null;

    private static string Limit(string text, int maxLength) =>
        text.Length <= maxLength ? text : string.Concat(text.AsSpan(0, Math.Max(0, maxLength - Ellipsis.Length)), Ellipsis);
}
