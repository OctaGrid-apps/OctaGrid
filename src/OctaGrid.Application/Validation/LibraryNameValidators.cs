using FluentValidation;
using OctaGrid.Application.Library;
using OctaGrid.Extensions.Models;

namespace OctaGrid.Application.Validation;

/// <summary>
/// The name of a library file, as the user typed it: spaces around it do not count. Only .gcode and .3mf files are kept,
/// and the name needs something before the extension.
/// </summary>
public sealed class LibraryFileNameValidator : AbstractValidator<string>
{
    public LibraryFileNameValidator()
    {
        RuleFor(name => (name ?? string.Empty).Trim())
            .Cascade(CascadeMode.Stop)
            .MustBeAName(LibraryNames.MaxFileLength)
            .Must(name => LibraryNames.ExtensionOf(name).Length > 0)
            .WithMessage("Only .gcode and .3mf files can be kept in the library.")
            .Must(name => LibraryNames.ExtensionOf(name).Length < name.Length)
            .WithMessage("The file needs a name before its extension.")
            .OverridePropertyName("name");
    }
}

/// <summary>The name of a library folder, as the user typed it: spaces around it do not count.</summary>
public sealed class LibraryFolderNameValidator : AbstractValidator<string>
{
    public LibraryFolderNameValidator()
    {
        RuleFor(name => (name ?? string.Empty).Trim())
            .Cascade(CascadeMode.Stop)
            .MustBeAName(LibraryNames.MaxFolderLength)
            .OverridePropertyName("name");
    }
}

internal static class LibraryNameRules
{
    /// <summary>What every name needs: it is there, is not too long, and cannot be mistaken for a path.</summary>
    public static IRuleBuilderOptions<T, string> MustBeAName<T>(this IRuleBuilder<T, string> rule, int maxLength) => rule
        .Must(name => name.Length > 0 && name is not "." and not "..")
        .WithMessage("Enter a name.")
        .Must(name => name.Length <= maxLength)
        .WithMessage($"The name may be at most {maxLength} characters long.")
        .Must(name => name.IndexOfAny(['/', '\\']) < 0 && !name.Any(ConsoleCommandRules.IsLineBreakOrControl))
        .WithMessage("The name cannot contain slashes or control characters.");
}
