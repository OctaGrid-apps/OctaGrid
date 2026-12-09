using OctaGrid.Agent.Core.Connectors;
using OctaGrid.Extensions.Abstractions;
using OctaGrid.Extensions.Models;
using OctaGrid.Extensions.Models.Exceptions;

namespace OctaGrid.Agent.Core.Tests;

/// <summary>
/// What a print job's file says, for the history: found by its name or the job name the printer reports, with the
/// printed plate's planned values, or the file's when the file is the print.
/// </summary>
public sealed class PrintJobDetailsTests : IAsyncDisposable
{
    private const string Id = "test.files";
    private static readonly CancellationToken Ct = CancellationToken.None;
    private static readonly DateTimeOffset Modified = new(2026, 12, 9, 10, 0, 0, TimeSpan.Zero);

    private readonly PrinterProfile _profile = new(Guid.NewGuid(), Id, new Dictionary<string, string>());
    private PrinterOrchestrator? _orchestrator;

    public async ValueTask DisposeAsync()
    {
        if (_orchestrator is not null)
        {
            await _orchestrator.DisposeAsync();
        }
    }

    [Fact]
    public async Task A_job_named_after_its_project_gets_the_details_of_its_only_plate()
    {
        var orchestrator = await Start(new FilesSession(
            [new PrintMetadata("Benchy.gcode.3mf", 2048, null, null, null, Modified, DetailsPending: true)],
            details: name => new PrintMetadata(name, 2048, "PLA", 0.4, 4000, Modified, 15),
            plates: [new PrintPlate(1, EstimatedTimeSeconds: 3600, FilamentWeightGrams: 12.5, Filaments: [new PlateFilament("PLA", "FF0000"), new PlateFilament("PLA", "00FF00")])]));

        var details = await orchestrator.GetPrintJobDetailsAsync(_profile.PrinterId, "Benchy", plate: null, Ct);

        Assert.NotNull(details);
        Assert.Equal(("Benchy.gcode.3mf", 2048L, (DateTimeOffset?)Modified), (details.FileName, details.FileSize, details.ModifiedAt));
        Assert.Equal((3600d, 12.5d), (details.EstimatedTimeSeconds, details.FilamentWeightGrams));
        Assert.Equal("PLA", details.MaterialType);
        Assert.Equal(["FF0000", "00FF00"], details.Colors);
    }

    [Theory]
    [InlineData(2, 1800d, 6d, "PETG")]
    [InlineData(null, null, null, "PLA, PETG")]
    public async Task A_file_with_several_plates_gives_planned_values_only_for_the_plate_printed(
        int? plate, double? expectedTime, double? expectedWeight, string expectedMaterial)
    {
        var orchestrator = await Start(new FilesSession(
            [new PrintMetadata("parts.gcode.3mf", 4096, "PLA, PETG", 0.4, 5400, Modified, 18)],
            plates:
            [
                new PrintPlate(1, EstimatedTimeSeconds: 3600, FilamentWeightGrams: 12, Filaments: [new PlateFilament("PLA", "FFFFFF")]),
                new PrintPlate(2, EstimatedTimeSeconds: 1800, FilamentWeightGrams: 6, Filaments: [new PlateFilament("PETG", "000000")]),
            ]));

        var details = await orchestrator.GetPrintJobDetailsAsync(_profile.PrinterId, "parts.gcode.3mf", plate, Ct);

        Assert.NotNull(details);
        Assert.Equal((expectedTime, expectedWeight), (details.EstimatedTimeSeconds, details.FilamentWeightGrams));
        Assert.Equal(expectedMaterial, details.MaterialType);
    }

    [Fact]
    public async Task A_file_without_plates_gives_the_files_planned_values_and_length()
    {
        var orchestrator = await Start(new FilesSession(
            [new PrintMetadata("cube.gcode", 512, "PETG", 0.4, 1200, Modified, 8) { FilamentLengthMm = 2700 }]));

        var details = await orchestrator.GetPrintJobDetailsAsync(_profile.PrinterId, "cube.gcode", plate: null, Ct);

        Assert.NotNull(details);
        Assert.Equal((1200d, 8d, 2700d), (details.EstimatedTimeSeconds, details.FilamentWeightGrams, details.FilamentLengthMm));
        Assert.Equal("PETG", details.MaterialType);
        Assert.Empty(details.Colors);
    }

    [Fact]
    public async Task A_file_whose_plates_cannot_be_read_gives_the_files_planned_values()
    {
        var orchestrator = await Start(new FilesSession(
            [new PrintMetadata("cube.gcode", 512, "PETG", 0.4, 1200, Modified, 8)],
            planFailure: new ValidationException("fileName", "Only .3mf files on the printer's SD card can be started.")));

        var details = await orchestrator.GetPrintJobDetailsAsync(_profile.PrinterId, "cube.gcode", plate: null, Ct);

        Assert.NotNull(details);
        Assert.Equal((1200d, 8d), (details.EstimatedTimeSeconds, details.FilamentWeightGrams));
        Assert.Equal("PETG", details.MaterialType);
    }

    [Theory]
    [InlineData("gone.gcode")]
    [InlineData("Benchy")]
    public async Task A_file_that_is_not_there_or_a_job_name_that_fits_two_files_has_no_details(string name)
    {
        var orchestrator = await Start(new FilesSession(
        [
            new PrintMetadata("Benchy.gcode.3mf", 1, null, null, null),
            new PrintMetadata("Benchy.3mf", 1, null, null, null),
        ]));

        Assert.Null(await orchestrator.GetPrintJobDetailsAsync(_profile.PrinterId, name, plate: null, Ct));
    }

    [Fact]
    public async Task The_details_of_a_printer_that_is_not_connected_cannot_be_read_now()
    {
        var orchestrator = await Start(new FilesSession([]));

        await Assert.ThrowsAsync<NotFoundException>(() => orchestrator.GetPrintJobDetailsAsync(Guid.NewGuid(), "a.gcode", plate: null, Ct));
    }

    private async Task<PrinterOrchestrator> Start(FilesSession session)
    {
        _orchestrator = new PrinterOrchestrator(
            new ConnectorRegistry().Add(new FakeConnector(Id, _ => session)), new FakeTelemetry(),
            dataRoot: Path.Combine(Path.GetTempPath(), "octagrid-tests"));
        await _orchestrator.ApplyProfilesAsync([_profile]);
        return _orchestrator;
    }

    private sealed class FilesSession : IPrinterSession, IPrintControl, IFileStorage, IFileDetails, IPrintStartOptions
    {
        private readonly Func<string, PrintMetadata?> _details;
        private readonly IReadOnlyList<PrintMetadata> _listing;
        private readonly Exception? _planFailure;
        private readonly IReadOnlyList<PrintPlate>? _plates;

        public FilesSession(
            IReadOnlyList<PrintMetadata> listing,
            Func<string, PrintMetadata?>? details = null,
            IReadOnlyList<PrintPlate>? plates = null,
            Exception? planFailure = null)
        {
            _listing = listing;
            _details = details ?? (_ => null);
            _plates = plates;
            _planFailure = planFailure;
        }

        public Task RunAsync(ITelemetrySink telemetry, CancellationToken cancellationToken) => Task.Delay(Timeout.Infinite, cancellationToken);

        public Task<ConnectionTestResult> TestConnectionAsync(CancellationToken cancellationToken) => Task.FromResult(ConnectionTestResult.Ok());

        public Task<IReadOnlyList<PrintMetadata>> ListFilesAsync(CancellationToken cancellationToken) => Task.FromResult(_listing);

        public Task<IReadOnlyList<PrintMetadata>> GetFileDetailsAsync(IReadOnlyList<string> fileNames, CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<PrintMetadata>>([.. fileNames.Select(_details).OfType<PrintMetadata>()]);

        // A connector without plates (Moonraker) has one for the whole file, without planned values of its own.
        public Task<PrintStartPlan> GetStartPlanAsync(string fileName, CancellationToken cancellationToken) =>
            _planFailure is not null
                ? Task.FromException<PrintStartPlan>(_planFailure)
                : Task.FromResult(new PrintStartPlan(fileName, _plates ?? [new PrintPlate(1)], []));

        public Task UploadFileAsync(Stream content, string fileName, CancellationToken cancellationToken) => Task.CompletedTask;

        public Task DeleteFileAsync(string fileName, CancellationToken cancellationToken) => Task.CompletedTask;

        public Task StartPrintAsync(string fileName, CancellationToken cancellationToken) => Task.CompletedTask;

        public Task StartPrintAsync(string fileName, PrintStartChoices choices, CancellationToken cancellationToken) => Task.CompletedTask;

        public Task PausePrintAsync(CancellationToken cancellationToken) => Task.CompletedTask;

        public Task ResumePrintAsync(CancellationToken cancellationToken) => Task.CompletedTask;

        public Task StopPrintAsync(CancellationToken cancellationToken) => Task.CompletedTask;

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
}
