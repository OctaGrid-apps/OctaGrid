using FluentValidation;
using OctaGrid.Protocol.Printers;

namespace OctaGrid.Application.Validation;

/// <summary>The name of a file on a printer, as its file list names it. The connector checks what it can reach.</summary>
public class PrinterFileNameValidator : AbstractValidator<string>
{
    public PrinterFileNameValidator()
    {
        RuleFor(x => x)
            .Must(PrinterFileNameRules.IsValid)
            .WithMessage("This is not the name of a file on the printer.")
            .OverridePropertyName("fileName");
    }
}
