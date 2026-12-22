using System.Globalization;
using System.Text;
using OctaGrid.Extensions.Models;
using Serilog.Events;
using Serilog.Formatting;
using Serilog.Formatting.Display;

namespace OctaGrid.Client.Desktop.Services;

/// <summary>
/// Writes a log record so that only a real record starts at the beginning of a line. Messages, logger names and
/// exceptions can hold text from a printer or an extension, which could otherwise add lines that read as records.
/// The first line holds the message, with line breaks and control characters written as escapes. The lines of an
/// exception follow, each behind a marker.
/// </summary>
internal sealed class LogRecordFormatter : ITextFormatter
{
    private const string ExceptionLineMarker = "  | ";

    private readonly MessageTemplateTextFormatter _firstLine = new(
        "[{Timestamp:yyyy-MM-dd HH:mm:ss.fff zzz} {Level:u3}] [{SourceContext}] {Message:lj}", CultureInfo.InvariantCulture);

    public void Format(LogEvent logEvent, TextWriter output)
    {
        using var firstLine = new StringWriter(CultureInfo.InvariantCulture);
        _firstLine.Format(logEvent, firstLine);
        output.WriteLine(Escape(firstLine.ToString()));

        if (logEvent.Exception is not { } exception)
        {
            return;
        }

        var text = exception.ToString().Replace("\r\n", "\n", StringComparison.Ordinal).TrimEnd('\n');
        foreach (var line in text.Split('\n'))
        {
            output.Write(ExceptionLineMarker);
            output.WriteLine(Escape(line));
        }
    }

    private static string Escape(string text)
    {
        if (!text.Any(MustEscape))
        {
            return text;
        }

        var builder = new StringBuilder(text.Length + 16);
        foreach (var c in text)
        {
            _ = c switch
            {
                '\n' => builder.Append("\\n"),
                '\r' => builder.Append("\\r"),
                _ when MustEscape(c) => builder.Append(CultureInfo.InvariantCulture, $"\\u{(int)c:X4}"),
                _ => builder.Append(c),
            };
        }

        return builder.ToString();
    }

    private static bool MustEscape(char c) => c != '\t' && ConsoleCommandRules.IsLineBreakOrControl(c);
}
