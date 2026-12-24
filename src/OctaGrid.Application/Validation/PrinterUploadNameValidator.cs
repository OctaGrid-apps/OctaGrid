using FluentValidation;
using OctaGrid.Protocol.Printers;

namespace OctaGrid.Application.Validation;

/// <summary>The name a new file gets on a printer.</summary>
public class PrinterUploadNameValidator : AbstractValidator<string>
{
    public PrinterUploadNameValidator()
    {
        RuleFor(x => x)
            .Must(PrinterFileNameRules.IsValidForUpload)
            .WithMessage($"A file name has at most {PrinterFileNameRules.MaxLength} characters on one line, without slashes.")
            .OverridePropertyName("fileName");
    }
}
