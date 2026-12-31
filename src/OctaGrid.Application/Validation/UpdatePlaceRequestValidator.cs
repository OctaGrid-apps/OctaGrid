using FluentValidation;
using OctaGrid.Protocol.Places;

namespace OctaGrid.Application.Validation;

public class UpdatePlaceRequestValidator : AbstractValidator<UpdatePlaceRequest>
{
    public UpdatePlaceRequestValidator()
    {
        RuleFor(x => x.Name).PlaceName();
        RuleFor(x => x.Rows).Rows();
        RuleForEach(x => x.Rows).NotNull().ChildRules(row => row.RuleFor(r => r.Positions).Positions());
    }
}
