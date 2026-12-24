using FluentValidation;
using OctaGrid.Extensions.Models;

namespace OctaGrid.Application.Validation;

/// <summary>
/// A request to run a printer action. Only the shape is checked here; the agent checks the values against the action
/// (<see cref="PrinterActionRules"/>), because only the printer's connector knows it.
/// </summary>
public class PrinterActionRunValidator : AbstractValidator<PrinterActionRun>
{
    /// <summary>The most values one run may carry.</summary>
    public const int MaxArguments = 32;

    public PrinterActionRunValidator()
    {
        RuleFor(x => x.ActionId)
            .NotEmpty()
            .MaximumLength(PrinterActionRules.MaxIdLength)
            .WithMessage("Choose one of the printer's actions.");
        RuleFor(x => x.Arguments).Cascade(CascadeMode.Stop)
            .NotNull()
            .Must(a => a.Count <= MaxArguments)
            .WithMessage($"Send at most {MaxArguments} values.");
        RuleForEach(x => x.Arguments)
            .Must(a => a.Key.Length is > 0 and <= 64 && a.Value is not null && a.Value.Length <= PrinterActionRules.MaxValueLength)
            .WithMessage("A value is too long.")
            .OverridePropertyName("arguments");
    }
}
