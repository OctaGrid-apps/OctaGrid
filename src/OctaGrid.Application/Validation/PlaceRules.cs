using FluentValidation;
using OctaGrid.Protocol.Places;

namespace OctaGrid.Application.Validation;

internal static class PlaceRules
{
    public static IRuleBuilderOptions<T, string> PlaceName<T>(this IRuleBuilder<T, string> rule) =>
        rule.NotEmpty().MaximumLength(PlaceLimits.MaxNameLength);

    public static IRuleBuilderOptions<T, int> Positions<T>(this IRuleBuilder<T, int> rule) =>
        rule.InclusiveBetween(1, PlaceLimits.MaxPositions).WithMessage($"A row can have 1 to {PlaceLimits.MaxPositions} positions.");

    public static IRuleBuilderOptions<T, IReadOnlyList<TRow>> Rows<T, TRow>(this IRuleBuilder<T, IReadOnlyList<TRow>> rule) =>
        rule.NotNull().Must(rows => rows is { Count: >= 1 and <= PlaceLimits.MaxRows }).WithMessage($"A place can have 1 to {PlaceLimits.MaxRows} rows.");
}
