using FluentValidation;
using OctaGrid.Protocol.Places;

namespace OctaGrid.Application.Validation;

public class CreatePlaceRequestValidator : AbstractValidator<CreatePlaceRequest>
{
    public CreatePlaceRequestValidator()
    {
        RuleFor(x => x.Name).PlaceName();
        RuleFor(x => x.Kind).IsInEnum();
        RuleFor(x => x.RowPositions).Rows();
        RuleForEach(x => x.RowPositions).Positions();
    }
}
