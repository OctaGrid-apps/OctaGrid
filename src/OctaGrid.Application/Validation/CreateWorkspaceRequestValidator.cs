using FluentValidation;
using OctaGrid.Protocol.Workspaces;

namespace OctaGrid.Application.Validation;

public class CreateWorkspaceRequestValidator : AbstractValidator<CreateWorkspaceRequest>
{
    public CreateWorkspaceRequestValidator()
    {
        RuleFor(x => x.Name).NotEmpty().MaximumLength(100);
    }
}
