using System.Text;
using Microsoft.EntityFrameworkCore;
using OctaGrid.Extensions.Models;
using OctaGrid.Extensions.Models.Exceptions;
using OctaGrid.Protocol.Printers;

namespace OctaGrid.Application.Tests;

/// <summary>Exports printers to a file, reads it back and imports it, against a real (in-memory) SQLite database.</summary>
public sealed class PrinterProfileFilesServiceTests : IDisposable
{
    private const string Connector = "octagrid.bambu-mqtt";
    private const string AccessCode = "12345678";

    private static readonly ConnectorDescriptor Bambu = new(
        Connector,
        "Bambu Lab",
        "1.0.0",
        "OctaGrid",
        ConnectorCapabilities.None,
        [
            new SettingField("url", "Address"),
            new SettingField("serialNumber", "Serial number", Required: false),
            new SettingField("accessCode", "Access code", Secret: true),
        ],
        []);

    private readonly AgentLinkFixture _fixture = new();

    public PrinterProfileFilesServiceTests() => _fixture.Link.Connectors.Add(Bambu);

    private static CancellationToken None => CancellationToken.None;

    public void Dispose() => _fixture.Dispose();

    [Fact]
    public async Task Export_leaves_secrets_out_unless_asked_and_the_file_imports_again_with_the_secrets_entered()
    {
        var printer = await CreatePrinter("X1C");

        var withoutSecrets = await Export(new ExportPrinterProfilesRequest([printer.Id]));
        Assert.DoesNotContain(AccessCode, Encoding.UTF8.GetString(withoutSecrets));

        var file = await Read(withoutSecrets);
        var entry = Assert.Single(file.Printers);
        Assert.Equal(PrinterProfilesFile.CurrentVersion, file.Version);
        Assert.Equal(("X1C", Connector, "192.168.1.5"), (entry.Name, entry.ConnectorId, entry.Settings["url"]));
        Assert.True(entry.Secrets is null or { Count: 0 });

        var created = await Import(entry with { Name = "X1C copy", Secrets = new Dictionary<string, string> { ["accessCode"] = "87654321" } });

        var copy = Assert.Single(created);
        Assert.Equal(("X1C copy", _fixture.AgentId), (copy.Name, copy.AgentId));
        Assert.Equal(["accessCode"], copy.SecretKeys);
        await using var context = _fixture.NewContext();
        var saved = await _fixture.Secrets(context).ReadSavedAsync(copy.Id, Connector, None);
        Assert.Equal("87654321", saved.Values["accessCode"]);
    }

    [Fact]
    public async Task Export_with_secrets_writes_them_and_they_import_as_they_are()
    {
        var printer = await CreatePrinter("X1C");

        var file = await Read(await Export(new ExportPrinterProfilesRequest([printer.Id], IncludeSecrets: true)));

        var entry = Assert.Single(file.Printers);
        Assert.Equal(AccessCode, entry.Secrets!["accessCode"]);
        var copy = Assert.Single(await Import(entry with { Name = "Restored" }));
        await using var context = _fixture.NewContext();
        Assert.Equal(AccessCode, (await _fixture.Secrets(context).ReadSavedAsync(copy.Id, Connector, None)).Values["accessCode"]);
    }

    [Fact]
    public async Task Export_of_a_printer_in_another_workspace_is_not_found()
    {
        await using var context = _fixture.NewContext();

        await Assert.ThrowsAsync<NotFoundException>(() =>
            _fixture.ProfileFiles(context).Export(_fixture.UserId, _fixture.WorkspaceId, new ExportPrinterProfilesRequest([Guid.NewGuid()]), Stream.Null, None));
    }

    [Theory]
    [InlineData("not json at all")]
    [InlineData("""{"printers":[]}""")]
    [InlineData("""{"format":"something.else","version":1,"exportedAt":"2026-01-01T00:00:00Z","printers":[]}""")]
    [InlineData("""{"format":"octagrid.printer-profiles","version":2,"exportedAt":"2026-01-01T00:00:00Z","printers":[]}""")]
    [InlineData("""{"format":"octagrid.printer-profiles","version":1,"exportedAt":"2026-01-01T00:00:00Z","printers":[]}""")]
    [InlineData("""{"format":"octagrid.printer-profiles","version":1,"exportedAt":"2026-01-01T00:00:00Z","printers":[{"name":"","connectorId":"octagrid.bambu-mqtt","settings":{}}]}""")]
    [InlineData("""{"format":"octagrid.printer-profiles","version":1,"exportedAt":"2026-01-01T00:00:00Z","printers":[{"name":"X1C","connectorId":"bad id","settings":{}}]}""")]
    public async Task A_file_that_is_not_a_valid_profile_file_is_refused(string content)
    {
        await Assert.ThrowsAsync<ValidationException>(() => Read(Encoding.UTF8.GetBytes(content)));
    }

    [Fact]
    public async Task A_file_larger_than_the_limit_is_refused()
    {
        var huge = new byte[Validation.PrinterProfileLimits.MaxFileBytes + 1];

        var thrown = await Assert.ThrowsAsync<ValidationException>(() => Read(huge));

        Assert.Contains("too large", thrown.Message);
    }

    [Fact]
    public async Task A_file_from_a_newer_version_says_to_update()
    {
        var newer = Encoding.UTF8.GetBytes("""{"format":"octagrid.printer-profiles","version":99,"exportedAt":"2026-01-01T00:00:00Z","printers":[]}""");

        var thrown = await Assert.ThrowsAsync<ValidationException>(() => Read(newer));

        Assert.Contains("newer version", thrown.Message);
    }

    [Theory]
    [InlineData("Printer")]
    [InlineData(" printer ")]
    public async Task Import_refuses_a_name_already_in_the_workspace_and_creates_nothing(string name)
    {
        await CreatePrinter("Printer");

        var thrown = await Assert.ThrowsAsync<ValidationException>(() => Import(Entry(name), Entry("Other")));

        Assert.Contains("already in the workspace", thrown.Message);
        Assert.Equal(1, await PrinterCount());
    }

    [Fact]
    public async Task Import_refuses_two_printers_with_the_same_name()
    {
        var thrown = await Assert.ThrowsAsync<ValidationException>(() => Import(Entry("Same"), Entry("same")));

        Assert.Contains("two printers have this name", thrown.Message);
        Assert.Equal(0, await PrinterCount());
    }

    [Fact]
    public async Task Import_refuses_a_connector_the_agent_does_not_have()
    {
        var thrown = await Assert.ThrowsAsync<ValidationException>(() =>
            Import(new PrinterProfileEntry("Voron", "acme.unknown", new Dictionary<string, string>())));

        Assert.Contains("'acme.unknown' is not installed", thrown.Message);
        Assert.Equal(0, await PrinterCount());
    }

    [Theory]
    [InlineData("url", null, "Address is required")]
    [InlineData("accessCode", null, "Access code is required")]
    [InlineData("color", "red", "has no setting 'color'")]
    public async Task Import_checks_each_printer_against_its_connector(string key, string? value, string expected)
    {
        var settings = new Dictionary<string, string> { ["url"] = "192.168.1.9" };
        var secrets = new Dictionary<string, string> { ["accessCode"] = AccessCode };
        if (value is null)
        {
            settings.Remove(key);
            secrets.Remove(key);
        }
        else
        {
            settings[key] = value;
        }

        var thrown = await Assert.ThrowsAsync<ValidationException>(() => Import(new PrinterProfileEntry("X1C", Connector, settings, secrets)));

        Assert.Contains(expected, thrown.Message);
    }

    [Fact]
    public async Task Import_names_every_problem_with_its_printer()
    {
        var thrown = await Assert.ThrowsAsync<ValidationException>(() =>
            Import(Entry("First") with { Secrets = null }, new PrinterProfileEntry("Second", "acme.unknown", new Dictionary<string, string>())));

        var messages = thrown.Failures.Values.SelectMany(m => m).ToList();
        Assert.Contains(messages, m => m.StartsWith("'First':", StringComparison.Ordinal));
        Assert.Contains(messages, m => m.StartsWith("'Second':", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Import_into_a_workspace_with_several_agents_needs_one_chosen()
    {
        var second = _fixture.AddAgent();

        var thrown = await Assert.ThrowsAsync<ValidationException>(() => Import(Entry("X1C")));

        Assert.Contains("Choose the agent", thrown.Message);
        Assert.Empty(_fixture.Link.Sent);

        await using var context = _fixture.NewContext();
        var created = await _fixture.ProfileFiles(context).Import(_fixture.UserId, _fixture.WorkspaceId, new ImportPrinterProfilesRequest([Entry("X1C")], second), None);
        Assert.Equal(second, Assert.Single(created).AgentId);
    }

    [Fact]
    public async Task Import_fails_when_the_agent_cannot_describe_its_connectors()
    {
        _fixture.Link.Unreachable.Add(_fixture.AgentId);

        await Assert.ThrowsAsync<AgentUnavailableException>(() => Import(Entry("X1C")));

        Assert.Equal(0, await PrinterCount());
    }

    private static PrinterProfileEntry Entry(string name) =>
        new(name, Connector, new Dictionary<string, string> { ["url"] = "192.168.1.9" }, new Dictionary<string, string> { ["accessCode"] = AccessCode });

    private async Task<PrinterResponse> CreatePrinter(string name)
    {
        await using var context = _fixture.NewContext();
        return await _fixture.Printers(context).Create(
            _fixture.UserId,
            _fixture.WorkspaceId,
            new CreatePrinterRequest(name, Connector, new Dictionary<string, string> { ["url"] = "192.168.1.5" }, new Dictionary<string, string> { ["accessCode"] = AccessCode }),
            None);
    }

    private async Task<byte[]> Export(ExportPrinterProfilesRequest request)
    {
        await using var context = _fixture.NewContext();
        using var destination = new MemoryStream();
        await _fixture.ProfileFiles(context).Export(_fixture.UserId, _fixture.WorkspaceId, request, destination, None);
        return destination.ToArray();
    }

    private async Task<PrinterProfilesFile> Read(byte[] content)
    {
        await using var context = _fixture.NewContext();
        return await _fixture.ProfileFiles(context).ReadFile(_fixture.UserId, _fixture.WorkspaceId, new MemoryStream(content), None);
    }

    private async Task<IReadOnlyList<PrinterResponse>> Import(params PrinterProfileEntry[] entries)
    {
        await using var context = _fixture.NewContext();
        return await _fixture.ProfileFiles(context).Import(_fixture.UserId, _fixture.WorkspaceId, new ImportPrinterProfilesRequest(entries), None);
    }

    private async Task<int> PrinterCount()
    {
        await using var context = _fixture.NewContext();
        return await context.Printers.CountAsync(None);
    }
}
