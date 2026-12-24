using FluentValidation;
using OctaGrid.Protocol.Printers;

namespace OctaGrid.Application.Validation;

/// <summary>
/// The files whose details are asked for at once. Bounded, because the agent reads each of them from the printer.
/// </summary>
public class FileDetailsRequestValidator : AbstractValidator<IReadOnlyList<string>>
{
    public FileDetailsRequestValidator()
    {
        RuleFor(x => x)
            .NotEmpty()
            .Must(x => x.Count <= PrinterFileNameRules.MaxFiles)
            .WithMessage($"Ask for at most {PrinterFileNameRules.MaxFiles} files at once.")
            .OverridePropertyName("fileNames");
        RuleForEach(x => x)
            .Must(PrinterFileNameRules.IsValid)
            .WithMessage("This is not the name of a file on the printer.")
            .OverridePropertyName("fileNames");
    }
}
