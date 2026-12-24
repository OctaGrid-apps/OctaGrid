using FluentValidation;
using OctaGrid.Extensions.Models;

namespace OctaGrid.Application.Validation;

/// <summary>The connection a user tests before saving it.</summary>
internal sealed record ConnectionTest(string ConnectorId, IReadOnlyDictionary<string, string> Settings);

internal sealed class ConnectionTestValidator : AbstractValidator<ConnectionTest>
{
    // The entered secrets come together with the settings.
    private const int MaxValues = 2 * PrinterProfileLimits.MaxValues;

    public ConnectionTestValidator()
    {
        RuleFor(x => x.ConnectorId).Must(ExtensionId.IsValid).WithMessage("The connector id must look like 'publisher.name'.");
        RuleFor(x => x.Settings).Cascade(CascadeMode.Stop)
            .NotNull()
            .Must(s => PrinterProfileLimits.AreBounded(s, MaxValues)).WithMessage("The settings are too many or too long.");
    }
}
