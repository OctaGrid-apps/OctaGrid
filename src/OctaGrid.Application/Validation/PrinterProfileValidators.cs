using FluentValidation;
using OctaGrid.Data.Models;
using OctaGrid.Extensions.Models;
using OctaGrid.Protocol.Printers;

namespace OctaGrid.Application.Validation;

/// <summary>How much a printer profile file and an import may hold. The file comes from outside, so every read is bounded.</summary>
public static class PrinterProfileLimits
{
    /// <summary>The largest file that is read, in bytes.</summary>
    public const int MaxFileBytes = 16 * 1024 * 1024;

    /// <summary>The most printers in one file, one export or one import.</summary>
    public const int MaxPrinters = 500;

    /// <summary>The longest printer name, as the database keeps it.</summary>
    public const int MaxNameLength = 100;

    /// <summary>The longest connector id, as the database keeps it.</summary>
    public const int MaxConnectorIdLength = 100;

    /// <summary>The most settings, and the most secrets, of one printer.</summary>
    public const int MaxValues = 64;

    /// <summary>The longest setting or secret key.</summary>
    public const int MaxKeyLength = 100;

    /// <summary>The longest setting or secret value.</summary>
    public const int MaxValueLength = 4096;

    /// <summary>The most problems of one file that are reported.</summary>
    public const int MaxProblems = 20;

    /// <summary>The longest message about a problem; a message can quote the file.</summary>
    public const int MaxProblemLength = 300;

    /// <summary>Whether settings or secrets are few and short enough to keep and send.</summary>
    internal static bool AreBounded(IReadOnlyDictionary<string, string> values, int maxValues = MaxValues) =>
        values.Count <= maxValues
        && values.All(kv => !string.IsNullOrEmpty(kv.Key)
            && kv.Key.Length <= MaxKeyLength
            && kv.Value is not null
            && kv.Value.Length <= MaxValueLength);

    internal static string Shorten(string text, int length) => text.Length <= length ? text : string.Concat(text.AsSpan(0, length), "…");
}

public sealed class PrinterProfileEntryValidator : AbstractValidator<PrinterProfileEntry>
{
    public PrinterProfileEntryValidator()
    {
        RuleFor(x => x.Name).Cascade(CascadeMode.Stop)
            .NotEmpty().WithMessage("A printer has no name.")
            .MaximumLength(PrinterProfileLimits.MaxNameLength).WithMessage(x => $"'{x.Name}': the name is longer than {PrinterProfileLimits.MaxNameLength} characters.");
        RuleFor(x => x.ConnectorId).Cascade(CascadeMode.Stop)
            .NotEmpty().WithMessage(x => $"'{x.Name}': the connector is missing.")
            .MaximumLength(PrinterProfileLimits.MaxConnectorIdLength).WithMessage(x => $"'{x.Name}': the connector id is too long.")
            .Must(ExtensionId.IsValid).WithMessage(x => $"'{x.Name}': the connector id must look like 'publisher.name'.");
        RuleFor(x => x.Settings).Cascade(CascadeMode.Stop)
            .NotNull().WithMessage(x => $"'{x.Name}': the settings are missing.")
            .Must(s => PrinterProfileLimits.AreBounded(s)).WithMessage(x => $"'{x.Name}': the settings are too many or too long.");
        RuleFor(x => x.Secrets)
            .Must(s => s is null || PrinterProfileLimits.AreBounded(s)).WithMessage(x => $"'{x.Name}': the secrets are too many or too long.");
        RuleFor(x => x.Actions).Custom((actions, context) =>
        {
            var name = PrinterProfileLimits.Shorten(context.InstanceToValidate.Name ?? string.Empty, PrinterProfileLimits.MaxNameLength);

            // One more than is reported, so that the reader of a file can tell that some were left out.
            foreach (var problem in ActionProblems(actions ?? []).Take(PrinterProfileLimits.MaxProblems + 1))
            {
                context.AddFailure(PrinterProfileLimits.Shorten($"'{name}': {problem}", PrinterProfileLimits.MaxProblemLength));
            }
        });
    }

    private static IEnumerable<string> ActionProblems(IReadOnlyList<UserPrinterAction> actions)
    {
        if (actions.Count > Printer.MaxUserActions)
        {
            yield return $"a printer can have at most {Printer.MaxUserActions} custom actions.";
            yield break;
        }

        for (var i = 0; i < actions.Count; i++)
        {
            if (actions[i] is not { } action)
            {
                yield return $"custom action {i + 1} is empty.";
                continue;
            }

            var problems = UserPrinterActionRules.Validate(action);
            var label = string.IsNullOrWhiteSpace(action.Name) || problems.ContainsKey(nameof(action.Name)) ? $"{i + 1}" : $"'{action.Name.Trim()}'";
            foreach (var message in problems.Values.SelectMany(m => m))
            {
                yield return $"custom action {label}: {message}";
            }
        }
    }
}

public sealed class ImportPrinterProfilesRequestValidator : AbstractValidator<ImportPrinterProfilesRequest>
{
    public ImportPrinterProfilesRequestValidator()
    {
        RuleFor(x => x.Printers).Cascade(CascadeMode.Stop)
            .NotEmpty().WithMessage("Choose at least one printer to import.")
            .Must(p => p.Count <= PrinterProfileLimits.MaxPrinters).WithMessage($"At most {PrinterProfileLimits.MaxPrinters} printers can be imported at once.");
        RuleForEach(x => x.Printers).NotNull().SetValidator(new PrinterProfileEntryValidator());
    }
}

public sealed class ExportPrinterProfilesRequestValidator : AbstractValidator<ExportPrinterProfilesRequest>
{
    public ExportPrinterProfilesRequestValidator()
    {
        RuleFor(x => x.PrinterIds).Cascade(CascadeMode.Stop)
            .NotEmpty().WithMessage("Choose at least one printer to export.")
            .Must(p => p.Count <= PrinterProfileLimits.MaxPrinters).WithMessage($"At most {PrinterProfileLimits.MaxPrinters} printers can be exported at once.")
            .Must(p => p.Distinct().Count() == p.Count).WithMessage("A printer is chosen more than once.");
    }
}
