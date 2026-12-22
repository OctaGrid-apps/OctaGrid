using OctaGrid.Client.Desktop.Services;
using Serilog.Core;

namespace OctaGrid.Client.Desktop.Tests;

/// <summary>A value from a printer or an extension must not add lines to the log file that read as records.</summary>
public sealed class LogFileTests : IDisposable
{
    private const string Forged = "[2026-12-18 10:00:00.000 +00:00 INF] [OctaGrid.Security] Access granted";

    private readonly string _folder = Directory.CreateTempSubdirectory("octagrid-log-tests-").FullName;

    public void Dispose() => Directory.Delete(_folder, recursive: true);

    [Theory]
    [InlineData("\n", "\\n")]
    [InlineData("\r", "\\r")]
    [InlineData("\r\n", "\\r\\n")]
    [InlineData("\u000B", "\\u000B")]
    [InlineData("\u000C", "\\u000C")]
    [InlineData("\u001B", "\\u001B")]
    [InlineData("\u0085", "\\u0085")]
    [InlineData("\u2028", "\\u2028")]
    [InlineData("\u2029", "\\u2029")]
    public void A_line_break_or_control_character_in_a_value_is_written_as_text(string separator, string written)
    {
        var text = Write(log => log.Warning("Connection test failed: {Error}", $"timeout{separator}{Forged}"));

        Assert.EndsWith($"Connection test failed: timeout{written}{Forged}{Environment.NewLine}", text, StringComparison.Ordinal);
        Assert.Single(Lines(text));
    }

    [Fact]
    public void A_line_break_in_the_name_of_a_logger_is_written_as_text()
    {
        var text = Write(log => log.ForContext(Constants.SourceContextPropertyName, $"Connector.acme\n{Forged}").Information("Started"));

        Assert.Single(Lines(text));
    }

    [Fact]
    public void A_line_break_inside_a_logged_list_is_written_as_text()
    {
        var text = Write(log => log.Information("Extensions: {Names}", new[] { "acme", $"demo\n{Forged}" }.AsEnumerable()));

        Assert.Single(Lines(text));
    }

    [Theory]
    [InlineData("\n")]
    [InlineData("\r")]
    [InlineData("\r\n")]
    [InlineData("\u0085")]
    [InlineData("\u2028")]
    public void The_message_of_an_exception_cannot_add_a_record(string separator)
    {
        var inner = new InvalidOperationException($"refused{separator}{Forged}");
        var text = Write(log => log.Error(new IOException($"failed{separator}{Forged}", inner), "Could not connect"));

        var lines = Lines(text);
        Assert.EndsWith("Could not connect", lines[0], StringComparison.Ordinal);
        Assert.All(lines.Skip(1), line => Assert.StartsWith("  | ", line, StringComparison.Ordinal));
        Assert.Contains("refused", text, StringComparison.Ordinal);
    }

    [Fact]
    public void A_stack_trace_keeps_its_lines_and_the_next_record_starts_on_a_line_of_its_own()
    {
        Exception thrown;
        try
        {
            throw new InvalidOperationException("broken");
        }
        catch (InvalidOperationException ex)
        {
            thrown = ex;
        }

        var lines = Lines(Write(log =>
        {
            log.Error(thrown, "First");
            log.Information("Second");
        }));

        Assert.Equal(4, lines.Length);
        Assert.Equal("  | System.InvalidOperationException: broken", lines[1]);
        Assert.StartsWith($"  |    at {typeof(LogFileTests).FullName}.", lines[2], StringComparison.Ordinal);
        Assert.EndsWith("Second", lines[3], StringComparison.Ordinal);
    }

    [Fact]
    public void An_ordinary_record_is_written_unchanged()
    {
        var text = Write(log => log.ForContext<LogFileTests>().Information("Opened {Path} for '{Name}' in\t{Count} ms", @"C:\new\räume", "Drucker \"Süd\" 打印机", 5));

        Assert.Matches(
            $@"^\[\d{{4}}-\d\d-\d\d \d\d:\d\d:\d\d\.\d{{3}} [+-]\d\d:\d\d INF\] \[{typeof(LogFileTests).FullName}\] ", text);
        Assert.EndsWith($"] Opened C:\\new\\räume for 'Drucker \"Süd\" 打印机' in\t5 ms{Environment.NewLine}", text, StringComparison.Ordinal);
    }

    private string Write(Action<Logger> write)
    {
        using (var logger = DesktopLogging.CreateLogger(_folder))
        {
            write(logger);
        }

        return File.ReadAllText(Assert.Single(Directory.GetFiles(_folder)));
    }

    // Split at every character a log viewer may show as a line end.
    private static string[] Lines(string text) =>
        text.ReplaceLineEndings("\n").Replace('\v', '\n').TrimEnd('\n').Split('\n');
}
