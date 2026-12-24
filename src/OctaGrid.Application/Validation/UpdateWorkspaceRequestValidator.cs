using FluentValidation;
using OctaGrid.Protocol.Workspaces;

namespace OctaGrid.Application.Validation;

public class UpdateWorkspaceRequestValidator : AbstractValidator<UpdateWorkspaceRequest>
{
    public UpdateWorkspaceRequestValidator()
    {
        RuleFor(x => x.Name).NotEmpty().MaximumLength(100);
    }
}
