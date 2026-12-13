using FluentValidation;
using OctaGrid.Application.Services;
using OctaGrid.Protocol.PrintHistory;

namespace OctaGrid.Application.Validation;

public sealed class GetPrintHistoryQueryValidator : AbstractValidator<GetPrintHistoryQuery>
{
    public GetPrintHistoryQueryValidator()
    {
        RuleFor(x => x.Limit)
            .InclusiveBetween(1, GetPrintHistoryQuery.MaxLimit);

        RuleFor(x => x.PrinterIds)
            .Must(ids => ids is null || ids.Count <= GetPrintHistoryQuery.MaxPrinters)
            .WithMessage($"At most {GetPrintHistoryQuery.MaxPrinters} printers can be named.");

        RuleFor(x => x.MaterialTypes)
            .Must(materials => materials is null || materials.Count <= GetPrintHistoryQuery.MaxMaterialTypes)
            .WithMessage($"At most {GetPrintHistoryQuery.MaxMaterialTypes} materials can be named.");

        RuleForEach(x => x.MaterialTypes)
            .NotEmpty()
            .MaximumLength(GetPrintHistoryQuery.MaxMaterialTypeLength);

        RuleForEach(x => x.Outcomes)
            .IsInEnum();

        RuleFor(x => x.To)
            .GreaterThan(x => x.From)
            .When(x => x.From is not null && x.To is not null);

        RuleFor(x => x.Cursor)
            .Must(cursor => cursor is null || PrintHistoryCursor.TryParse(cursor, out _))
            .WithMessage("The cursor is not one this service gave out.");
    }
}

public sealed class DeletePrintJobsRequestValidator : AbstractValidator<DeletePrintJobsRequest>
{
    public DeletePrintJobsRequestValidator()
    {
        RuleFor(x => x.JobIds)
            .NotNull()
            .Must(ids => ids is { Count: > 0 and <= DeletePrintJobsRequest.MaxJobs })
            .WithMessage($"Name from 1 to {DeletePrintJobsRequest.MaxJobs} print jobs.");

        RuleForEach(x => x.JobIds)
            .NotEmpty();
    }
}

public sealed class GetPrintStatisticsQueryValidator : AbstractValidator<GetPrintStatisticsQuery>
{
    public GetPrintStatisticsQueryValidator()
    {
        RuleFor(x => x.PrinterIds)
            .Must(ids => ids is null || ids.Count <= GetPrintHistoryQuery.MaxPrinters)
            .WithMessage($"At most {GetPrintHistoryQuery.MaxPrinters} printers can be named.");

        RuleFor(x => x.MaterialTypes)
            .Must(materials => materials is null || materials.Count <= GetPrintHistoryQuery.MaxMaterialTypes)
            .WithMessage($"At most {GetPrintHistoryQuery.MaxMaterialTypes} materials can be named.");

        RuleForEach(x => x.MaterialTypes)
            .NotEmpty()
            .MaximumLength(GetPrintHistoryQuery.MaxMaterialTypeLength);

        RuleFor(x => x.To)
            .GreaterThan(x => x.From)
            .When(x => x.From is not null && x.To is not null);
    }
}
