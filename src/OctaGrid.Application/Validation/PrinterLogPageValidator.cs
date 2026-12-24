using FluentValidation;

namespace OctaGrid.Application.Validation;

/// <summary>A request for a page of a printer's console or events.</summary>
internal sealed record PrinterLogPage(long? AfterSequence, int Limit);

internal sealed class PrinterLogPageValidator : AbstractValidator<PrinterLogPage>
{
    /// <summary>The most entries of one page.</summary>
    public const int MaxLimit = 500;

    public PrinterLogPageValidator()
    {
        RuleFor(x => x.AfterSequence).GreaterThanOrEqualTo(0);
        RuleFor(x => x.Limit).InclusiveBetween(1, MaxLimit);
    }
}
