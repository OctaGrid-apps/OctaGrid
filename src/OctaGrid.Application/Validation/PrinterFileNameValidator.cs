using FluentValidation;

namespace OctaGrid.Application.Validation;

/// <summary>The name of a file on a printer, as its file list names it. The connector checks what it can reach.</summary>
public class PrinterFileNameValidator : AbstractValidator<string>
{
    public PrinterFileNameValidator()
    {
        RuleFor(x => x)
            .NotEmpty()
            .MaximumLength(1024)
            .OverridePropertyName("fileName");
    }
}
