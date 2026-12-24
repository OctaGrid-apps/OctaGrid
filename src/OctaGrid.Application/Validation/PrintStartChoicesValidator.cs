using FluentValidation;
using OctaGrid.Extensions.Models;
using OctaGrid.Protocol.Printers;

namespace OctaGrid.Application.Validation;

/// <summary>What the user chose when starting a print, checked by <see cref="PrintStartChoicesRules"/>.</summary>
public class PrintStartChoicesValidator : AbstractValidator<PrintStartChoices>
{
    public PrintStartChoicesValidator()
    {
        RuleFor(x => x).Custom((choices, context) =>
        {
            foreach (var (field, messages) in PrintStartChoicesRules.Validate(choices))
            {
                foreach (var message in messages)
                {
                    context.AddFailure(field, message);
                }
            }
        });
    }
}
