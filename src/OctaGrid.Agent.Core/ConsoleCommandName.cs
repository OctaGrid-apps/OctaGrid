using System.Text.RegularExpressions;

namespace OctaGrid.Agent.Core;

/// <summary>
/// The part of a console command that may be logged. The arguments can hold a secret (a Wi-Fi password in M587, for
/// example), and G-code does not need a space before them.
/// </summary>
internal static partial class ConsoleCommandName
{
    private const string Unrecognized = "(unrecognized)";

    // Longer words are more likely a pasted key than a command. Macro names are limited to the same length.
    private const int MaxLength = 64;

    /// <summary>
    /// Returns the G-code word (M587) or macro name (SET_PIN) that <paramref name="command"/> starts with, without a line
    /// number, or a fixed text when it starts with neither.
    /// </summary>
    public static string ForLog(string command)
    {
        var name = CommandPattern().Match(command).Groups["name"];
        return name is { Success: true, Length: <= MaxLength } ? name.Value : Unrecognized;
    }

    [GeneratedRegex(@"^(?:[Nn][0-9]+\s*)?(?<name>[A-Za-z][0-9]+(?:\.[0-9]+)?|[A-Za-z_][A-Za-z0-9_]*)", RegexOptions.CultureInvariant)]
    private static partial Regex CommandPattern();
}
