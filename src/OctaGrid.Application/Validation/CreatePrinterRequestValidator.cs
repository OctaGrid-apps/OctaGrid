using FluentValidation;
using OctaGrid.Extensions.Models;
using OctaGrid.Protocol.Printers;

namespace OctaGrid.Application.Validation;

public class CreatePrinterRequestValidator : AbstractValidator<CreatePrinterRequest>
{
    public CreatePrinterRequestValidator()
    {
        RuleFor(x => x.Name).NotEmpty().MaximumLength(PrinterProfileLimits.MaxNameLength);
        // Stop at the first failure: a missing id needs no message about its shape.
        RuleFor(x => x.ConnectorId).Cascade(CascadeMode.Stop).NotEmpty().Must(ExtensionId.IsValid).WithMessage("The connector id must look like 'publisher.name'.");

        // Which settings a connector needs is declared by the connector; the connector checks
        // them when it connects, so only the shape is validated here.
        RuleFor(x => x.Settings).Cascade(CascadeMode.Stop)
            .NotNull()
            .Must(s => PrinterProfileLimits.AreBounded(s)).WithMessage("The settings are too many or too long.");
        RuleFor(x => x.Secrets).Cascade(CascadeMode.Stop)
            .NotNull()
            .Must(s => PrinterProfileLimits.AreBounded(s)).WithMessage("The secrets are too many or too long.");
    }
}
