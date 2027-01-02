using System.Globalization;
using System.Threading.Channels;
using CommunityToolkit.Mvvm.Messaging;
using OctaGrid.Client.Contracts;
using OctaGrid.Client.Converters;
using OctaGrid.Client.DesignTime;
using OctaGrid.Client.Models;
using OctaGrid.Client.Services;
using OctaGrid.Client.ViewModels;
using OctaGrid.Extensions.Models;
using OctaGrid.Extensions.Models.Exceptions;
using OctaGrid.Protocol.Library;
using OctaGrid.Protocol.Messaging;
using OctaGrid.Protocol.Permissions;

namespace OctaGrid.Client.Tests;

/// <summary>What the Library page shows, and what happens when files are added, moved and fail.</summary>
public class LibraryViewModelTests
{
    private readonly FakeLibrary _library = new();
    private readonly PrinterPageTabsTests.RecordingNotifications _notifications = new();
    private readonly ApplicationState _state = new(new InMemorySettingsStore(new ClientSettings()))
    {
        SelectedWorkspace = new Workspace { Id = Guid.NewGuid(), Name = "Test" },
    };

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private async Task<LibraryViewModel> Loaded()
    {
        var page = new LibraryViewModel(_library, _state, new ByteArrayImageCache(), _notifications);
        await page.LoadDataCommand.ExecuteAsync(null);
        return page;
    }

    private static LibraryUpload Upload(string name, params string[] folders) =>
        new(name, () => Task.FromResult<Stream>(new MemoryStream([1]))) { Folders = folders };

    [Fact]
    public async Task The_page_shows_the_open_folder_and_the_way_back()
    {
        var parts = _library.AddFolder("Parts");
        _library.AddFile("top.gcode");
        _library.AddFile("inside.gcode", parts);
        var page = await Loaded();

        Assert.Equal("Parts", Assert.Single(page.Folders).Name);
        Assert.Equal("top.gcode", Assert.Single(page.Files).Name);

        page.OpenFolderCommand.Execute(page.Folders[0]);

        Assert.Equal("inside.gcode", Assert.Single(page.Files).Name);
        Assert.Equal(["Library", "Parts"], page.Breadcrumbs.Select(c => c.Name));

        page.GoToFolderCommand.Execute(page.Breadcrumbs[0]);

        Assert.Equal("top.gcode", Assert.Single(page.Files).Name);
    }

    [Fact]
    public async Task Search_looks_in_every_folder_and_says_where_each_result_is()
    {
        var parts = _library.AddFolder("Parts");
        _library.AddFile("Bracket.gcode", parts);
        _library.AddFile("top.gcode");
        var page = await Loaded();

        page.SearchText = "bracket";

        Assert.Empty(page.Folders);
        Assert.Equal("Library / Parts", Assert.Single(page.Files).Location);
    }

    [Fact]
    public async Task Thumbnails_load_a_few_at_a_time_from_the_top()
    {
        AddFilesWithThumbnails(8);
        var page = await Loaded();
        var requests = _library.ThumbnailRequests.Reader;

        Assert.Equal(6, requests.Count);
        var first = new List<FakeLibrary.ThumbnailRequest>();
        while (requests.TryRead(out var request))
        {
            first.Add(request);
        }

        Assert.Equal(page.Files.Take(6).Select(f => f.File.Id), first.Select(r => r.FileId));

        first[1].Answer.SetResult(new PrintThumbnail("image/webp", [1, 2, 3]));
        var seventh = await requests.ReadAsync(Token);

        Assert.Equal([1, 2, 3], page.Files[1].ThumbnailData);
        Assert.Equal(page.Files[6].File.Id, seventh.FileId);

        first[0].Answer.SetException(new InvalidOperationException());
        var eighth = await requests.ReadAsync(Token);

        Assert.Equal(page.Files[7].File.Id, eighth.FileId);
        Assert.Empty(page.Files[0].ThumbnailData);
    }

    [Fact]
    public async Task Opening_a_folder_stops_loading_the_thumbnails_of_the_one_left()
    {
        AddFilesWithThumbnails(8);
        _library.AddFolder("Parts");
        var page = await Loaded();
        var loading = page.ThumbnailsLoading;

        page.OpenFolderCommand.Execute(page.Folders[0]);
        await loading;

        Assert.Equal(6, _library.ThumbnailRequests.Reader.Count);
    }

    private void AddFilesWithThumbnails(int count)
    {
        for (var i = 0; i < count; i++)
        {
            _library.AddFile($"{i}.gcode");
            _library.Files[i] = _library.Files[i] with { HasThumbnail = true };
        }
    }

    [Fact]
    public async Task A_sliced_file_shows_how_long_it_prints()
    {
        var file = _library.AddFile("a.gcode.3mf");
        _library.Files[0] = file with { MaterialType = "PLA", EstimatedTimeSeconds = 5400 };
        var page = await Loaded();
        var time = (string)SecondsToReadableTimeConverter.Instance.Convert(5400, typeof(string), null, CultureInfo.CurrentCulture)!;

        Assert.Equal($"PLA • {time}", Assert.Single(page.Files).DetailsText);
    }

    [Fact]
    public async Task A_load_that_fails_is_shown_and_can_be_tried_again()
    {
        _library.LoadFailure = new StorageUnavailableException("The disk is gone.");
        var page = await Loaded();

        Assert.Equal("The disk is gone.", page.ErrorMessage);
        Assert.False(page.IsEmpty);

        _library.LoadFailure = null;
        await page.LoadDataCommand.ExecuteAsync(null);

        Assert.False(page.HasError);
        Assert.True(page.IsEmpty);
    }

    [Fact]
    public async Task One_file_that_cannot_be_added_does_not_stop_the_others()
    {
        _library.Refused["bad.gcode"] = new ValidationException("file", "The file is empty.");
        var page = await Loaded();

        await page.AddFilesCommand.ExecuteAsync(new LibraryAddRequest([Upload("a.gcode"), Upload("bad.gcode"), Upload("b.gcode")]) { Skipped = 2, TooDeep = 1 });

        Assert.Equal(["a.gcode", "b.gcode"], page.Files.Select(f => f.Name));
        Assert.Equal("bad.gcode: The file is empty.", page.AddProblems[0]);
        Assert.Contains("left out: 2", page.AddProblems[1], StringComparison.Ordinal);
        Assert.Contains("deeper", page.AddProblems[2], StringComparison.Ordinal);
        Assert.Equal("2 files added.", Assert.Single(_notifications.Successes).Message);
        Assert.False(page.IsAdding);
    }

    [Fact]
    public async Task A_dropped_folder_is_recreated_and_an_existing_one_is_used()
    {
        var parts = _library.AddFolder("Parts");
        var page = await Loaded();

        await page.AddFilesCommand.ExecuteAsync(new LibraryAddRequest(
            [Upload("a.gcode", "parts"), Upload("b.gcode", "parts", "Small"), Upload("c.gcode", "parts", "Small")]));

        var small = Assert.Single(_library.Folders, f => f.Name == "Small");
        Assert.Equal(parts, small.ParentId);
        Assert.Equal(3, _library.Folders.Count);
        Assert.Equal([parts, small.Id, small.Id], _library.Files.Select(f => f.FolderId));
    }

    [Fact]
    public async Task Cancelling_stops_the_rest_and_shows_what_was_added()
    {
        var page = await Loaded();
        _library.AfterAdd = () => page.AddFilesCancelCommand.Execute(null);

        await page.AddFilesCommand.ExecuteAsync(new LibraryAddRequest([Upload("a.gcode"), Upload("b.gcode")]));

        Assert.Equal("a.gcode", Assert.Single(page.Files).Name);
        Assert.False(page.IsAdding);
    }

    [Fact]
    public async Task Files_dropped_while_others_are_added_are_refused()
    {
        var stored = new TaskCompletionSource();
        _library.BeforeAdd = () => stored.Task;
        var page = await Loaded();
        var first = page.AddAsync(new LibraryAddRequest([Upload("a.gcode"), Upload("b.gcode")]));

        await page.AddAsync(new LibraryAddRequest([Upload("c.gcode")]));
        stored.SetResult();
        await first;

        Assert.Equal(["a.gcode", "b.gcode"], _library.Files.Select(f => f.Name));
        Assert.Single(_notifications.Infos);
    }

    [Fact]
    public async Task A_second_download_does_not_stop_the_first()
    {
        _library.AddFile("a.gcode");
        _library.AddFile("b.gcode");
        var page = await Loaded();
        var chosen = new TaskCompletionSource<Stream>();
        var first = new MemoryStream();
        var second = new MemoryStream();
        var downloading = page.SaveCopyCommand.ExecuteAsync(new LibrarySaveRequest(page.Files[0], () => chosen.Task));

        await page.SaveCopyCommand.ExecuteAsync(new LibrarySaveRequest(page.Files[1], () => Task.FromResult<Stream>(second)));
        chosen.SetResult(first);
        await downloading;

        Assert.Equal<byte>([1], first.ToArray());
        Assert.Equal<byte>([1], second.ToArray());
        Assert.Equal(2, _notifications.Successes.Count);
    }

    [Theory]
    [InlineData(typeof(OperationCanceledException), 0)]
    [InlineData(typeof(IOException), 1)]
    public async Task A_copy_that_stops_before_it_is_whole_removes_the_unfinished_file(Type stop, int errors)
    {
        _library.AddFile("a.gcode");
        var page = await Loaded();
        var removed = false;
        var target = new StoppingStream((Exception)Activator.CreateInstance(stop)!);

        await page.SaveCopyCommand.ExecuteAsync(new LibrarySaveRequest(page.Files[0], () => Task.FromResult<Stream>(target), () =>
        {
            removed = true;
            return Task.CompletedTask;
        }));

        Assert.True(removed);
        Assert.Equal(errors, _notifications.Errors.Count);
        Assert.Empty(_notifications.Successes);
    }

    [Fact]
    public async Task A_copy_that_is_whole_is_kept()
    {
        _library.AddFile("a.gcode");
        var page = await Loaded();
        var removed = false;

        await page.SaveCopyCommand.ExecuteAsync(new LibrarySaveRequest(page.Files[0], () => Task.FromResult<Stream>(new MemoryStream()), () =>
        {
            removed = true;
            return Task.CompletedTask;
        }));

        Assert.False(removed);
        Assert.Single(_notifications.Successes);
    }

    private sealed class StoppingStream : MemoryStream
    {
        private readonly Exception _stop;

        public StoppingStream(Exception stop)
        {
            _stop = stop;
        }

        public override ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default) =>
            throw _stop;
    }

    [Fact]
    public async Task A_change_that_fails_is_reported_and_the_library_is_read_again()
    {
        _library.AddFile("a.gcode");
        var page = await Loaded();
        var file = page.Files[0];
        _library.ChangeFailure = new ConflictException();
        _library.AddFile("added elsewhere.gcode");

        await page.RenameFileAsync(file, "b.gcode", Token);

        Assert.Equal("File not renamed", Assert.Single(_notifications.Errors).Title);
        Assert.Equal(2, page.Files.Count);
    }

    [Fact]
    public async Task Many_changes_during_a_read_are_followed_by_one_more_read() =>
        await HeadlessUi.RunAsync(async () =>
        {
            var page = await Loaded();
            var reads = _library.Loads;
            var answer = _library.HoldLoads();

            for (var i = 0; i < 20; i++)
            {
                WeakReferenceMessenger.Default.Send(new LibraryEntityChanged(
                    new EntityChanged(EntityTypes.LibraryFile, Guid.NewGuid(), 1, ChangeKind.Deleted, _state.SelectedWorkspace!.Id)));
            }

            Assert.Equal(reads + 1, _library.Loads);
            _library.AddFile("added meanwhile.gcode");
            answer.SetResult();
            await Signals.Until(page, () => page.Files.Count == 1);

            Assert.Equal(reads + 2, _library.Loads);
        });

    [Fact]
    public async Task A_change_during_the_first_read_is_shown() =>
        await HeadlessUi.RunAsync(async () =>
        {
            var page = new LibraryViewModel(_library, _state, new ByteArrayImageCache(), _notifications);
            var answer = _library.HoldLoads();
            var loading = page.LoadDataCommand.ExecuteAsync(null);

            _library.AddFile("added meanwhile.gcode");
            WeakReferenceMessenger.Default.Send(new LibraryEntityChanged(
                new EntityChanged(EntityTypes.LibraryFile, Guid.NewGuid(), 1, ChangeKind.Upserted, _state.SelectedWorkspace!.Id)));
            answer.SetResult();
            await loading;
            await Signals.Until(page, () => !page.IsLoading);

            Assert.Equal("added meanwhile.gcode", Assert.Single(page.Files).Name);
        });

    [Fact]
    public async Task A_second_move_does_not_cancel_the_first() =>
        await HeadlessUi.RunAsync(async () =>
        {
            var parts = _library.AddFolder("Parts");
            _library.AddFile("a.gcode");
            _library.AddFile("b.gcode");
            var page = await Loaded();
            var release = new Queue<TaskCompletionSource>([new(), new()]);
            var (releaseFirst, releaseSecond) = (release.First(), release.Last());
            _library.BeforeMove = () => release.Dequeue().Task;

            var first = page.MoveCommand.ExecuteAsync(new LibraryMoveRequest(page.Files[0], parts));
            var second = page.MoveCommand.ExecuteAsync(new LibraryMoveRequest(page.Files[1], parts));
            // One after the other: without the UI thread both would go on at the same time.
            releaseFirst.SetResult();
            await first;
            releaseSecond.SetResult();
            await second;

            Assert.Equal(2, _library.Moves);
        });

    [Fact]
    public async Task Dropping_something_where_it_already_is_changes_nothing()
    {
        var parts = _library.AddFolder("Parts");
        _library.AddFile("a.gcode");
        var page = await Loaded();

        await page.MoveCommand.ExecuteAsync(new LibraryMoveRequest(page.Files[0], _library.RootId));
        await page.MoveCommand.ExecuteAsync(new LibraryMoveRequest(page.Folders[0], parts));
        await page.MoveCommand.ExecuteAsync(new LibraryMoveRequest(page.Folders[0], _library.RootId));

        Assert.Equal(0, _library.Moves);

        await page.MoveCommand.ExecuteAsync(new LibraryMoveRequest(page.Files[0], parts));

        Assert.Equal(1, _library.Moves);
    }

    [Fact]
    public async Task Deleting_a_folder_says_how_much_is_in_it()
    {
        var parts = _library.AddFolder("Parts");
        var small = _library.AddFolder("Small", parts);
        _library.AddFile("a.gcode", parts);
        _library.AddFile("b.gcode", small);
        _library.AddFile("outside.gcode");
        var page = await Loaded();

        var question = page.DeleteFolderQuestion(page.Folders[0]);

        Assert.Contains("files: 2, folders: 1", question, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(null, true)]
    [InlineData(Permission.ManageFiles, true)]
    [InlineData(Permission.View, false)]
    public async Task The_library_is_offered_only_to_those_who_may_manage_files(Permission? granted, bool shown)
    {
        await HeadlessUi.RunAsync(async () =>
        {
            var main = DesignData.Main;
            await main.LoadDataCommand.ExecuteAsync(null);
            var state = main.AppStateService;
            var before = state.SelectedWorkspace;

            state.SelectedWorkspace = new Workspace
            {
                Id = Guid.NewGuid(),
                Name = "Test",
                Permissions = granted is { } permission ? [permission] : null,
            };

            Assert.Equal(shown, main.IsLibraryVisible);
            state.SelectedWorkspace = before;
        });
    }

    internal sealed class FakeLibrary : ILibraryClient
    {
        private Task _loads = Task.CompletedTask;
        private long _version;

        public FakeLibrary()
        {
            Folders.Add(new LibraryFolderResponse(RootId, null, string.Empty));
        }

        public Guid RootId { get; } = Guid.NewGuid();

        public List<LibraryFolderResponse> Folders { get; } = [];

        public List<LibraryFileResponse> Files { get; } = [];

        public Dictionary<string, Exception> Refused { get; } = [];

        public Exception? LoadFailure { get; set; }

        public Exception? ChangeFailure { get; set; }

        public Func<Task>? BeforeAdd { get; set; }

        public Action? AfterAdd { get; set; }

        public Func<Task>? BeforeMove { get; set; }

        public int Moves { get; private set; }

        public int Loads { get; private set; }

        /// <summary>Makes reads of the library answer only once the returned source completes.</summary>
        public TaskCompletionSource HoldLoads()
        {
            var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            _loads = release.Task;
            return release;
        }

        public Guid AddFolder(string name, Guid? parent = null)
        {
            var folder = new LibraryFolderResponse(Guid.NewGuid(), parent ?? RootId, name);
            Folders.Add(folder);
            return folder.Id;
        }

        public LibraryFileResponse AddFile(string name, Guid? folder = null)
        {
            var file = new LibraryFileResponse(Guid.NewGuid(), folder ?? RootId, name, LibraryFileFormat.Gcode, 1, DateTimeOffset.UtcNow, ++_version);
            Files.Add(file);
            return file;
        }

        public Task<bool> IsAvailableAsync(CancellationToken cancellationToken) => Task.FromResult(true);

        public async Task<LibraryResponse> GetLibraryAsync(Guid workspaceId, CancellationToken cancellationToken)
        {
            Loads++;
            var library = new LibraryResponse(RootId, [.. Folders], [.. Files], Files.Count);
            await _loads;
            return LoadFailure is { } failure ? throw failure : library;
        }

        public async Task<LibraryFileResponse> AddFileAsync(Guid folderId, Stream content, string fileName, CancellationToken cancellationToken)
        {
            if (BeforeAdd is { } wait)
            {
                await wait();
            }

            cancellationToken.ThrowIfCancellationRequested();
            if (Refused.TryGetValue(fileName, out var failure))
            {
                throw failure;
            }

            var added = AddFile(fileName, folderId);
            AfterAdd?.Invoke();
            return added;
        }

        public Task<LibraryFileResponse> RenameFileAsync(Guid fileId, string name, long version, CancellationToken cancellationToken) =>
            ChangeFailure is { } failure ? Task.FromException<LibraryFileResponse>(failure) : Task.FromResult(Files[0] with { Name = name });

        public async Task<LibraryFileResponse> MoveFileAsync(Guid fileId, Guid folderId, long version, CancellationToken cancellationToken)
        {
            if (BeforeMove is { } wait)
            {
                await wait();
            }

            cancellationToken.ThrowIfCancellationRequested();
            Moves++;
            return Files[0] with { FolderId = folderId };
        }

        public List<(Guid FileId, Guid PrinterId, bool Overwrite)> Sent { get; } = [];

        public Exception? SendFailure { get; set; }

        public Action? AfterSend { get; set; }

        /// <summary>Refuses a send that may not overwrite.</summary>
        public bool PrinterHasFile { get; set; }

        public Task SendToPrinterAsync(Guid fileId, Guid printerId, bool overwrite, CancellationToken cancellationToken)
        {
            if (SendFailure is { } failure)
            {
                return Task.FromException(failure);
            }

            if (PrinterHasFile && !overwrite)
            {
                return Task.FromException(FileExistsException.Named(Files.Single(f => f.Id == fileId).Name));
            }

            Sent.Add((fileId, printerId, overwrite));
            AfterSend?.Invoke();
            return Task.CompletedTask;
        }

        public Task DeleteFileAsync(Guid fileId, CancellationToken cancellationToken) => Task.CompletedTask;

        public Task<Stream> OpenFileAsync(Guid fileId, CancellationToken cancellationToken) => Task.FromResult<Stream>(new MemoryStream([1]));

        public Channel<ThumbnailRequest> ThumbnailRequests { get; } = Channel.CreateUnbounded<ThumbnailRequest>();

        public Task<PrintThumbnail?> GetThumbnailAsync(Guid fileId, CancellationToken cancellationToken)
        {
            var request = new ThumbnailRequest(fileId, new TaskCompletionSource<PrintThumbnail?>());
            ThumbnailRequests.Writer.TryWrite(request);
            return request.Answer.Task.WaitAsync(cancellationToken);
        }

        public sealed record ThumbnailRequest(Guid FileId, TaskCompletionSource<PrintThumbnail?> Answer);

        public Task<LibraryFolderResponse> CreateFolderAsync(Guid parentFolderId, string name, CancellationToken cancellationToken)
        {
            var id = AddFolder(name, parentFolderId);
            return Task.FromResult(Folders.Single(f => f.Id == id));
        }

        public Task RenameFolderAsync(Guid folderId, string name, CancellationToken cancellationToken) => Task.CompletedTask;

        public Task MoveFolderAsync(Guid folderId, Guid parentFolderId, CancellationToken cancellationToken)
        {
            Moves++;
            return Task.CompletedTask;
        }

        public Task DeleteFolderAsync(Guid folderId, CancellationToken cancellationToken) => Task.CompletedTask;
    }
}
