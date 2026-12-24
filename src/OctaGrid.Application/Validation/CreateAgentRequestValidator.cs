using FluentValidation;
using OctaGrid.Protocol.Agents;

namespace OctaGrid.Application.Validation;

public class CreateAgentRequestValidator : AbstractValidator<CreateAgentRequest>
{
    public CreateAgentRequestValidator()
    {
        RuleFor(x => x.Name).NotEmpty().MaximumLength(100);
    }
}
