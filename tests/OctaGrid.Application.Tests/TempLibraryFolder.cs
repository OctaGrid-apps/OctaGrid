using OctaGrid.Application.Agents;
using OctaGrid.Application.Library;
using OctaGrid.Application.PrintHistory;
using OctaGrid.Application.Secrets;
using OctaGrid.Application.Services;
using OctaGrid.Data;

namespace OctaGrid.Application.Tests;

/// <summary>A library store in a folder of its own, deleted afterwards.</summary>
internal sealed class TempLibraryFolder : IDisposable
{
    private readonly DirectoryInfo _folder = Directory.CreateTempSubdirectory("octagrid-library-");

    public TempLibraryFolder()
    {
        Store = new FolderLibraryFileStore(_folder.FullName);
    }

    public FolderLibraryFileStore Store { get; }

    /// <summary>Everything stored or left in staging.</summary>
    public IReadOnlyList<string> Files() => Directory.GetFiles(_folder.FullName, "*", SearchOption.AllDirectories);

    /// <param name="printers">What sends to printers; by default one whose link records and answers nothing useful.</param>
    public LibraryService Service(
        OctaGridContext context, ILibraryFileStore? store = null, ILibraryLimits? limits = null, PrinterCommandsService? printers = null) =>
        new(context, TestAccess.For(context), store ?? Store, limits ?? new DefaultLibraryLimits(), printers ?? NoPrinters(context), new PrintStartRecords(context));

    public void Dispose() => _folder.Delete(recursive: true);

    private static PrinterCommandsService NoPrinters(OctaGridContext context) =>
        new(
            TestAccess.For(context),
            new PrinterRouting(context, TestAccess.For(context)),
            new PrinterSecretStore(context, new AesGcmSecretProtector(new FixedKeySource())),
            new RecordingAgentLink(),
            new AgentConnectors(new RecordingAgentLink()),
            new PrintStartRecords(context));

    private sealed class FixedKeySource : ISecretKeySource
    {
        public byte[] GetOrCreateKey() => Enumerable.Range(1, AesGcmSecretProtector.KeySize).Select(i => (byte)i).ToArray();
    }
}
