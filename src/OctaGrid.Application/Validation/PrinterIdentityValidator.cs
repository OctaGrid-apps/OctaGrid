using FluentValidation;

namespace OctaGrid.Application.Validation;

/// <summary>An identity the user trusts, as a printer's condition carries it. The connector checks that it is the one that waits.</summary>
public class PrinterIdentityValidator : AbstractValidator<string>
{
    public PrinterIdentityValidator()
    {
        RuleFor(x => x)
            .NotEmpty()
            .MaximumLength(128)
            .OverridePropertyName("identity");
    }
}
