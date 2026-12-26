using System.IO.Compression;
using System.Text;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using OctaGrid.Application.Library;
using OctaGrid.Application.Services;
using OctaGrid.Data;
using OctaGrid.Data.Events;
using OctaGrid.Data.Sqlite;
using OctaGrid.Extensions.Models.Exceptions;
using OctaGrid.Protocol.Library;
using SkiaSharp;

namespace OctaGrid.Application.Tests;

/// <summary>Runs the library service against a real (in-memory) SQLite database and a folder of its own.</summary>
public sealed class LibraryServiceTests : IAsyncLifetime
{
    private static readonly byte[] Png = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A];

    private readonly SqliteConnection _connection = new("DataSource=:memory:");
    private readonly TempLibraryFolder _folder = new();
    private readonly Guid _userId = Guid.NewGuid();
    private readonly Guid _workspaceId = Guid.NewGuid();
    private readonly Guid _otherWorkspaceId = Guid.NewGuid();
    private Guid _rootId;

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync()
    {
        _connection.Open();
        await using (var context = NewContext())
        {
            await context.Database.EnsureCreatedAsync(Token);
            context.Users.Add(TestData.User(_userId, "Test", "test@example.com"));
            context.Workspaces.Add(TestData.Workspace(_workspaceId, "Test workspace", _userId));
            context.Workspaces.Add(TestData.Workspace(_otherWorkspaceId, "Other workspace", _userId));
            await context.SaveChangesAsync(Token);
        }

        _rootId = (await Get()).RootFolderId;
    }

    public ValueTask DisposeAsync()
    {
        _connection.Dispose();
        _folder.Dispose();
        return ValueTask.CompletedTask;
    }

    private OctaGridContext NewContext() =>
        new(new DbContextOptionsBuilder<OctaGridContext>().UseOctaGridSqlite(_connection).Options);

    // Each call has its own context, as each request has its own scope.
    private async Task<T> Run<T>(Func<LibraryService, Task<T>> call, ILibraryFileStore? store = null, ILibraryLimits? limits = null)
    {
        await using var context = NewContext();
        return await call(_folder.Service(context, store, limits));
    }

    private Task<bool> Run(Func<LibraryService, Task> call) => Run(async service =>
    {
        await call(service);
        return true;
    });

    private Task<LibraryResponse> Get(Guid? workspaceId = null) =>
        Run(s => s.GetLibrary(_userId, workspaceId ?? _workspaceId, Token));

    private Task<LibraryFileResponse> Add(
        string name, byte[]? content = null, Guid? folderId = null, ILibraryFileStore? store = null, ILibraryLimits? limits = null) =>
        Run(s => s.AddFile(_userId, folderId ?? _rootId, new MemoryStream(content ?? "G28\n"u8.ToArray()), name, Token), store, limits);

    private Task<LibraryFolderResponse> Folder(string name, Guid? parentId = null) =>
        Run(s => s.CreateFolder(_userId, parentId ?? _rootId, name, Token));

    private static byte[] ThreeMf(params (string Name, byte[] Content)[] entries)
    {
        using var buffer = new MemoryStream();
        using (var archive = new ZipArchive(buffer, ZipArchiveMode.Create, leaveOpen: true))
        {
            foreach (var (name, content) in entries)
            {
                using var entry = archive.CreateEntry(name).Open();
                entry.Write(content);
            }
        }

        return buffer.ToArray();
    }

    private static byte[] SlicedThreeMf() => ThreeMf(
        ("Metadata/plate_1.gcode", "G28\n"u8.ToArray()),
        ("Metadata/plate_1.png", Png),
        ("Metadata/slice_info.config", Encoding.UTF8.GetBytes(
            """
            <config>
              <plate>
                <metadata key="index" value="1" />
                <metadata key="prediction" value="600" />
                <metadata key="weight" value="12.5" />
                <filament id="1" type="PLA" color="#FF0000" used_g="12.5" />
              </plate>
            </config>
            """)));

    [Fact]
    public async Task GetLibrary_creates_one_library_with_a_top_folder()
    {
        var library = await Get();

        Assert.Equal(_rootId, library.RootFolderId);
        Assert.Equal(_rootId, Assert.Single(library.Folders).Id);
        await using var context = NewContext();
        Assert.Equal(1, await context.Libraries.CountAsync(l => l.WorkspaceId == _workspaceId, Token));
    }

    [Fact]
    public async Task AddFile_keeps_the_content_and_what_a_sliced_file_records()
    {
        var content = SlicedThreeMf();

        var added = await Add("cube.gcode.3mf", content);

        var listed = Assert.Single((await Get()).Files);
        Assert.Equal(added.Id, listed.Id);
        Assert.Equal(LibraryFileFormat.SlicedThreeMf, listed.Format);
        Assert.Equal(content.Length, listed.SizeBytes);
        Assert.Equal("PLA", listed.MaterialType);
        var plate = Assert.Single(listed.Plates);
        Assert.Equal(600, plate.EstimatedTimeSeconds);
        Assert.Equal("PLA", Assert.Single(plate.Filaments!).Type);
        Assert.True(listed.HasThumbnail);

        var thumbnail = await Run(s => s.GetThumbnail(_userId, added.Id, Token));
        Assert.Equal("image/png", thumbnail!.ContentType);
        Assert.Equal(Png, thumbnail.Data);

        await using var stored = await Run(s => s.OpenFile(_userId, added.Id, Token));
        using var read = new MemoryStream();
        await stored.CopyToAsync(read, Token);
        Assert.Equal(content, read.ToArray());
    }

    [Fact]
    public async Task AddFile_keeps_what_the_slicer_wrote_into_gcode()
    {
        var content = Encoding.UTF8.GetBytes(
            $"; thumbnail begin 32x32 {Png.Length}\n; {Convert.ToBase64String(Png)}\n; thumbnail end\nG28\n"
            + $"; filament_type = {new string('x', 500)}\n; estimated printing time (normal mode) = 2h 48m 30s\n");

        var added = await Add("cube.gcode", content);

        Assert.Equal(LibraryFileFormat.Gcode, added.Format);
        Assert.Equal(10110, added.EstimatedTimeSeconds);
        Assert.Equal(200, added.MaterialType!.Length);
        var thumbnail = await Run(s => s.GetThumbnail(_userId, added.Id, Token));
        Assert.Equal(Png, thumbnail!.Data);
    }

    [Fact]
    public async Task AddFile_keeps_a_large_thumbnail_as_a_smaller_picture()
    {
        var picture = TempPictureFolder.Png(1024, 768);

        var added = await Add("cube.3mf", ThreeMf(("3D/3dmodel.model", "<model />"u8.ToArray()), ("Metadata/plate_1.png", picture)));

        var thumbnail = await Run(s => s.GetThumbnail(_userId, added.Id, Token));
        Assert.Equal("image/webp", thumbnail!.ContentType);
        Assert.True(thumbnail.Data.Length < picture.Length);
        using var image = SKBitmap.Decode(thumbnail.Data);
        Assert.Equal((512, 384), (image.Width, image.Height));
    }

    [Fact]
    public async Task AddFile_accepts_a_project_without_gcode_as_not_printable()
    {
        var added = await Add("cube.3mf", ThreeMf(("3D/3dmodel.model", "<model />"u8.ToArray())));

        Assert.Equal(LibraryFileFormat.ProjectThreeMf, added.Format);
        Assert.False(added.HasThumbnail);
    }

    [Fact]
    public async Task AddFile_keeps_a_bounded_part_of_what_a_file_lists()
    {
        var filaments = string.Concat(Enumerable.Range(1, 100).Select(i => $"<filament id=\"{i}\" type=\"{new string('x', 500)}\"/>"));
        var plates = string.Concat(Enumerable.Range(1, 200).Select(i => $"<plate><metadata key=\"index\" value=\"{i}\"/>{filaments}</plate>"));

        var added = await Add("big.gcode.3mf", ThreeMf(("Metadata/slice_info.config", Encoding.UTF8.GetBytes($"<config>{plates}</config>"))));

        Assert.Equal(100, added.Plates.Count);
        Assert.Equal(32, added.Plates[0].Filaments!.Count);
        Assert.Equal(32, added.Plates[0].Filaments![0].Type.Length);
        Assert.Equal(200, added.MaterialType!.Length);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData(".gcode")]
    [InlineData("cube.stl")]
    [InlineData("../cube.gcode")]
    [InlineData("a\\cube.gcode")]
    [InlineData("cube\n.gcode")]
    [InlineData("cube\u2028.gcode")]
    public async Task AddFile_refuses_a_name_the_library_does_not_keep(string name)
    {
        await Assert.ThrowsAsync<ValidationException>(() => Add(name));

        Assert.Empty(_folder.Files());
    }

    [Theory]
    [InlineData("cube.gcode", new byte[0])]
    [InlineData("cube.gcode", new byte[] { 0x47, 0x00, 0x38 })]
    [InlineData("cube.3mf", new byte[] { 1, 2, 3 })]
    public async Task AddFile_refuses_content_that_is_not_what_the_name_says_and_leaves_nothing(string name, byte[] content)
    {
        await Assert.ThrowsAsync<ValidationException>(() => Add(name, content));

        Assert.Empty(_folder.Files());
        Assert.Empty((await Get()).Files);
    }

    [Fact]
    public async Task AddFile_numbers_a_name_in_use_whatever_the_letter_case()
    {
        await Add("Cube.gcode.3mf", SlicedThreeMf());

        var second = await Add("cube.gcode.3mf", SlicedThreeMf());
        var third = await Add("cube.gcode.3mf", SlicedThreeMf());
        var elsewhere = await Add("cube.gcode.3mf", SlicedThreeMf(), (await Folder("Parts")).Id);

        Assert.Equal("cube (2).gcode.3mf", second.Name);
        Assert.Equal("cube (3).gcode.3mf", third.Name);
        Assert.Equal("cube.gcode.3mf", elsewhere.Name);
    }

    [Fact]
    public async Task AddFile_cuts_a_longest_name_to_fit_its_number()
    {
        var name = new string('a', 194) + ".gcode";
        await Add(name);

        var second = await Add(name);

        Assert.Equal(200, second.Name.Length);
        Assert.EndsWith(" (2).gcode", second.Name, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(3L, null)]
    [InlineData(100L, 7L)]
    public async Task AddFile_over_a_limit_is_refused_and_leaves_nothing_new(long maxFile, long? maxTotal)
    {
        await Add("first.gcode", "G28\n"u8.ToArray());
        var before = _folder.Files();

        await Assert.ThrowsAsync<ValidationException>(() => Add("second.gcode", limits: new Limits(maxFile, maxTotal)));

        Assert.Equal(before, _folder.Files());
    }

    [Fact]
    public async Task AddFile_that_fails_after_storing_the_content_removes_it()
    {
        var store = new FailingSecondCommit(_folder.Store);

        await Assert.ThrowsAsync<StorageUnavailableException>(() => Add("cube.gcode.3mf", SlicedThreeMf(), store: store));

        Assert.Empty(_folder.Files());
        Assert.Empty((await Get()).Files);
    }

    [Fact]
    public async Task DeleteFile_removes_the_content_after_the_save_however_often_it_is_delivered()
    {
        var file = await Add("cube.gcode.3mf", SlicedThreeMf());

        await Run(s => s.DeleteFile(_userId, file.Id, Token));

        Assert.Empty((await Get()).Files);
        var remover = new LibraryContentRemover(_folder.Store, new LibraryContentRetries(StoreScopes(_folder.Store)));
        var deleted = new LibraryFileDeleted(file.Id, _workspaceId);
        await remover.HandleAsync(deleted, Token);
        await remover.HandleAsync(deleted, Token);
        Assert.Empty(_folder.Files());
    }

    [Fact]
    public async Task A_content_delete_that_fails_does_not_fail_the_event_and_is_tried_again()
    {
        var file = await Add("cube.gcode.3mf", SlicedThreeMf());
        await Run(s => s.DeleteFile(_userId, file.Id, Token));
        var store = new UnavailableStore(_folder.Store) { Down = true };
        var retries = new LibraryContentRetries(StoreScopes(store));
        var remover = new LibraryContentRemover(store, retries);

        await remover.HandleAsync(new LibraryFileDeleted(file.Id, _workspaceId), Token);

        Assert.Equal(2, retries.PendingCount);
        Assert.NotEmpty(_folder.Files());
        Assert.Equal(2, await retries.RetryPendingAsync(Token));

        store.Down = false;

        Assert.Equal(0, await retries.RetryPendingAsync(Token));
        Assert.Empty(_folder.Files());
    }

    private static IServiceScopeFactory StoreScopes(ILibraryFileStore store) =>
        new ServiceCollection().AddSingleton(store).BuildServiceProvider().GetRequiredService<IServiceScopeFactory>();

    [Theory]
    [InlineData("", "Enter a name.")]
    [InlineData("   ", "Enter a name.")]
    [InlineData("a/b.gcode", "slashes")]
    [InlineData("a\nb.gcode", "control characters")]
    [InlineData("cube.stl", "Only .gcode and .3mf")]
    [InlineData(".gcode", "before its extension")]
    public async Task AddFile_says_why_a_name_is_refused(string name, string reason)
    {
        var error = await Assert.ThrowsAsync<ValidationException>(() => Add(name));

        Assert.Contains(reason, error.Message, StringComparison.Ordinal);
        Assert.Equal(["name"], error.Errors.Keys);
    }

    [Fact]
    public async Task RenameFile_renames_and_a_change_to_the_old_version_conflicts()
    {
        var file = await Add("cube.gcode");

        var renamed = await Run(s => s.RenameFile(_userId, file.Id, "Cube.gcode", file.Version, Token));

        Assert.Equal("Cube.gcode", renamed.Name);
        await Assert.ThrowsAsync<ConflictException>(() => Run(s => s.RenameFile(_userId, file.Id, "other.gcode", file.Version, Token)));
    }

    [Theory]
    [InlineData("cube.3mf")]
    [InlineData("taken.gcode")]
    public async Task RenameFile_refuses_another_extension_and_a_name_in_use(string name)
    {
        await Add("taken.gcode");
        var file = await Add("cube.gcode");

        await Assert.ThrowsAsync<ValidationException>(() => Run(s => s.RenameFile(_userId, file.Id, name, file.Version, Token)));
    }

    [Fact]
    public async Task MoveFile_numbers_the_name_when_the_destination_has_it()
    {
        var parts = await Folder("Parts");
        await Add("cube.gcode", folderId: parts.Id);
        var file = await Add("cube.gcode");

        var moved = await Run(s => s.MoveFile(_userId, file.Id, parts.Id, file.Version, Token));

        Assert.Equal(parts.Id, moved.FolderId);
        Assert.Equal("cube (2).gcode", moved.Name);
    }

    [Fact]
    public async Task Nothing_moves_into_the_library_of_another_workspace()
    {
        var file = await Add("cube.gcode");
        var folder = await Folder("Parts");
        var otherRoot = (await Get(_otherWorkspaceId)).RootFolderId;

        await Assert.ThrowsAsync<NotFoundException>(() => Run(s => s.MoveFile(_userId, file.Id, otherRoot, file.Version, Token)));
        await Assert.ThrowsAsync<NotFoundException>(() => Run(s => s.MoveFolder(_userId, folder.Id, otherRoot, Token)));
    }

    [Theory]
    [InlineData("parts")]
    [InlineData("")]
    [InlineData("a/b")]
    [InlineData("..")]
    public async Task CreateFolder_refuses_a_name_in_use_or_not_allowed(string name)
    {
        await Folder("Parts");

        await Assert.ThrowsAsync<ValidationException>(() => Folder(name));
    }

    [Fact]
    public async Task Folders_cannot_be_nested_too_deep_or_moved_into_themselves()
    {
        var top = await Folder("1");
        var deepest = top;
        for (var depth = 2; depth <= Data.Models.Library.MaxDepth; depth++)
        {
            deepest = await Folder($"{depth}", deepest.Id);
        }

        var other = await Folder("Other");
        await Folder("Child", other.Id);

        await Assert.ThrowsAsync<ValidationException>(() => Folder("Too deep", deepest.Id));
        await Assert.ThrowsAsync<ValidationException>(() => Run(s => s.MoveFolder(_userId, other.Id, deepest.Id, Token)));
        await Assert.ThrowsAsync<ValidationException>(() => Run(s => s.MoveFolder(_userId, top.Id, deepest.Id, Token)));
    }

    [Theory]
    [InlineData("rename")]
    [InlineData("move")]
    [InlineData("delete")]
    public async Task The_top_folder_cannot_be_changed(string change)
    {
        var parts = await Folder("Parts");

        await Assert.ThrowsAsync<ValidationException>(() => Run(s => change switch
        {
            "rename" => s.RenameFolder(_userId, _rootId, "Top", Token),
            "move" => s.MoveFolder(_userId, _rootId, parts.Id, Token),
            _ => s.DeleteFolder(_userId, _rootId, Token),
        }));
    }

    [Fact]
    public async Task Two_moves_made_at_the_same_time_cannot_form_a_cycle()
    {
        var first = await Folder("First");
        var second = await Folder("Second");
        await using var one = NewContext();
        await using var two = NewContext();
        var libraryOne = await one.Libraries.Include(l => l.Folders).SingleAsync(l => l.WorkspaceId == _workspaceId, Token);
        var libraryTwo = await two.Libraries.Include(l => l.Folders).SingleAsync(l => l.WorkspaceId == _workspaceId, Token);
        libraryOne.MoveFolder(first.Id, second.Id);
        libraryTwo.MoveFolder(second.Id, first.Id);

        await one.SaveChangesAsync(Token);

        await Assert.ThrowsAsync<ConflictException>(() => two.SaveChangesAsync(Token));
    }

    [Fact]
    public async Task DeleteFolder_removes_everything_in_it_and_records_each_file()
    {
        var parts = await Folder("Parts");
        var nested = await Folder("Nested", parts.Id);
        await Add("a.gcode", folderId: parts.Id);
        await Add("b.gcode", folderId: nested.Id);
        var kept = await Add("kept.gcode");

        await Run(s => s.DeleteFolder(_userId, parts.Id, Token));

        var library = await Get();
        Assert.Equal(_rootId, Assert.Single(library.Folders).Id);
        Assert.Equal(kept.Id, Assert.Single(library.Files).Id);
        await using var context = NewContext();
        var events = await context.OutboxMessages.Select(m => m.Type).ToListAsync(Token);
        Assert.Equal(2, events.Count(t => t == "library-file.deleted"));
    }

    private sealed class Limits : ILibraryLimits
    {
        private readonly LibraryLimits _limits;

        public Limits(long maxFile, long? maxTotal)
        {
            _limits = new LibraryLimits(maxFile, maxTotal);
        }

        public Task<LibraryLimits> ForWorkspaceAsync(Guid workspaceId, CancellationToken cancellationToken) => Task.FromResult(_limits);
    }

    private sealed class UnavailableStore : ILibraryFileStore
    {
        private readonly ILibraryFileStore _inner;

        public UnavailableStore(ILibraryFileStore inner)
        {
            _inner = inner;
        }

        public bool Down { get; set; }

        public Task<StagedFile> StageAsync(Stream content, long maxBytes, CancellationToken cancellationToken) =>
            _inner.StageAsync(content, maxBytes, cancellationToken);

        public Task CommitAsync(StagedFile staged, LibraryFileKey key, CancellationToken cancellationToken) =>
            _inner.CommitAsync(staged, key, cancellationToken);

        public Task<Stream> OpenReadAsync(LibraryFileKey key, CancellationToken cancellationToken) => _inner.OpenReadAsync(key, cancellationToken);

        public Task DeleteAsync(LibraryFileKey key, CancellationToken cancellationToken) =>
            Down ? throw new StorageUnavailableException("The disk is gone.") : _inner.DeleteAsync(key, cancellationToken);
    }

    private sealed class FailingSecondCommit : ILibraryFileStore
    {
        private readonly ILibraryFileStore _inner;
        private int _commits;

        public FailingSecondCommit(ILibraryFileStore inner)
        {
            _inner = inner;
        }

        public Task<StagedFile> StageAsync(Stream content, long maxBytes, CancellationToken cancellationToken) =>
            _inner.StageAsync(content, maxBytes, cancellationToken);

        public Task CommitAsync(StagedFile staged, LibraryFileKey key, CancellationToken cancellationToken) =>
            ++_commits == 2
                ? throw new StorageUnavailableException("Full.")
                : _inner.CommitAsync(staged, key, cancellationToken);

        public Task<Stream> OpenReadAsync(LibraryFileKey key, CancellationToken cancellationToken) => _inner.OpenReadAsync(key, cancellationToken);

        public Task DeleteAsync(LibraryFileKey key, CancellationToken cancellationToken) => _inner.DeleteAsync(key, cancellationToken);
    }
}
