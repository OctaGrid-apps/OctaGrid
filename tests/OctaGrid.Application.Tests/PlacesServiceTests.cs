using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using OctaGrid.Application.Services;
using OctaGrid.Data;
using OctaGrid.Data.Models;
using OctaGrid.Extensions.Models.Exceptions;
using OctaGrid.Protocol.Places;
using PlaceKind = OctaGrid.Protocol.Places.PlaceKind;

namespace OctaGrid.Application.Tests;

/// <summary>Places and which printer is where, against the real schema and its unique indexes.</summary>
public sealed class PlacesServiceTests : IDisposable
{
    private static readonly CancellationToken None = CancellationToken.None;

    private readonly AgentLinkFixture _fixture = new();

    public void Dispose() => _fixture.Dispose();

    [Theory]
    [InlineData(PlaceKind.Table)]
    [InlineData(PlaceKind.Floor)]
    [InlineData(PlaceKind.Rack)]
    public async Task A_created_place_is_listed_with_its_rows_in_order(PlaceKind kind)
    {
        var created = await Create("  Bench  ", kind, 3, 1, 2);

        var listed = Assert.Single(await List());

        Assert.Equal((created.Id, "Bench", kind, created.Version), (listed.Id, listed.Name, listed.Kind, listed.Version));
        Assert.Equal([3, 1, 2], listed.Rows.Select(r => r.Positions));
        Assert.Equal(created.Rows, listed.Rows);
        Assert.Empty(listed.Printers);
    }

    [Fact]
    public async Task Places_are_listed_by_name_with_numbers_in_natural_order()
    {
        await Create("Rack 10");
        await Create("rack 2");
        await Create("Bench");

        Assert.Equal(["Bench", "rack 2", "Rack 10"], (await List()).Select(p => p.Name));
    }

    [Fact]
    public async Task A_name_is_taken_whatever_its_case_and_surrounding_spaces()
    {
        await Create("Rack");
        var other = await Create("Bench");

        await Assert.ThrowsAsync<ValidationException>(() => Create("  rACK "));
        await Assert.ThrowsAsync<ValidationException>(() => Update(other, " RACK ", Keep(other)));

        Assert.Equal(["Bench", "Rack"], (await List()).Select(p => p.Name));
    }

    [Fact]
    public async Task A_place_can_change_the_case_of_its_own_name()
    {
        var place = await Create("rack");

        var updated = await Update(place, " Rack ", Keep(place));

        Assert.Equal("Rack", updated.Name);
    }

    [Fact]
    public async Task Another_workspace_can_use_the_same_name()
    {
        await Create("Rack");
        var otherWorkspace = AddWorkspace();

        await Run(s => s.Create(_fixture.UserId, otherWorkspace, new CreatePlaceRequest("Rack", PlaceKind.Rack, [1]), None));

        Assert.Single(await List());
    }

    [Theory]
    [InlineData(1, 1)]
    [InlineData(PlaceLimits.MaxRows, PlaceLimits.MaxPositions)]
    public async Task The_smallest_and_largest_places_are_accepted(int rows, int positions)
    {
        var created = await Create("Bench", PlaceKind.Table, Enumerable.Repeat(positions, rows).ToArray());
        var updated = await Update(created, new string('n', PlaceLimits.MaxNameLength), Keep(created));

        Assert.Equal(Enumerable.Repeat(positions, rows), updated.Rows.Select(r => r.Positions));
        Assert.Equal(PlaceLimits.MaxNameLength, updated.Name.Length);
    }

    public static TheoryData<string, int[]> Invalid => new()
    {
        { "", [1] },
        { "   ", [1] },
        { new string('n', PlaceLimits.MaxNameLength + 1), [1] },
        { "Bench", [] },
        { "Bench", Enumerable.Repeat(1, PlaceLimits.MaxRows + 1).ToArray() },
        { "Bench", [0] },
        { "Bench", [PlaceLimits.MaxPositions + 1] },
        { "Bench", [1, 0] },
    };

    [Theory]
    [MemberData(nameof(Invalid))]
    public async Task A_place_outside_the_limits_is_neither_created_nor_changed_to(string name, int[] rows)
    {
        var existing = await Create("Existing");

        await Assert.ThrowsAsync<ValidationException>(() => Create(name, PlaceKind.Table, rows));
        await Assert.ThrowsAsync<ValidationException>(() => Update(existing, name, rows.Select(r => new PlaceRowRequest(null, r)).ToArray()));

        var unchanged = Assert.Single(await List());
        Assert.Equal(("Existing", existing.Version), (unchanged.Name, unchanged.Version));
        Assert.Equal(existing.Rows, unchanged.Rows);
    }

    [Fact]
    public async Task A_missing_row_is_refused()
    {
        var place = await Create("Bench");

        await Assert.ThrowsAsync<ValidationException>(() => Update(place, "Bench", new PlaceRowRequest(null, 1), null!));
    }

    [Fact]
    public async Task An_undefined_kind_is_refused()
    {
        await Assert.ThrowsAsync<ValidationException>(() => Create("Bench", (PlaceKind)99, 1));

        Assert.Empty(await List());
    }

    [Fact]
    public async Task A_workspace_holds_only_so_many_places()
    {
        await using (var context = _fixture.NewContext())
        {
            for (var i = 0; i < PlaceLimits.MaxPlaces - 1; i++)
            {
                context.Places.Add(Place.Create(_fixture.WorkspaceId, $"Place {i}", Data.Models.PlaceKind.Table, [1]));
            }

            await context.SaveChangesAsync(None);
        }

        await Create("Last");
        await Assert.ThrowsAsync<ValidationException>(() => Create("One too many"));

        Assert.Equal(PlaceLimits.MaxPlaces, (await List()).Count);
        var otherWorkspace = AddWorkspace();
        await Run(s => s.Create(_fixture.UserId, otherWorkspace, new CreatePlaceRequest("First", PlaceKind.Table, [1]), None));
    }

    [Fact]
    public async Task A_printer_is_put_in_an_empty_position()
    {
        var place = await Create("Bench", PlaceKind.Table, 2);
        var printer = AddPrinter("A");

        await Put(printer, place, 0, 2);

        var after = await Get(place);
        Assert.Equal(new PlacedPrinterResponse(printer, place.Rows[0].Id, 2), Assert.Single(after.Printers));
        Assert.Equal(place.Version + 1, after.Version);
    }

    [Theory]
    [InlineData(0, 2)]
    [InlineData(1, 1)]
    public async Task A_printer_moves_to_another_position_of_its_place(int row, int position)
    {
        var place = await Create("Bench", PlaceKind.Table, 2, 2);
        var printer = AddPrinter("A");
        await Put(printer, place, 0, 1);
        var before = await Get(place);

        await Put(printer, place, row, position);

        var after = await Get(place);
        Assert.Equal(new PlacedPrinterResponse(printer, place.Rows[row].Id, position), Assert.Single(after.Printers));
        Assert.Equal(before.Version + 1, after.Version);
    }

    [Fact]
    public async Task A_printer_moves_to_another_place()
    {
        var (source, target) = (await Create("Source"), await Create("Target"));
        var printer = AddPrinter("A");
        await Put(printer, source, 0, 1);
        var (sourceBefore, targetBefore) = (await Get(source), await Get(target));

        await Put(printer, target, 0, 1);

        var (sourceAfter, targetAfter) = (await Get(source), await Get(target));
        Assert.Empty(sourceAfter.Printers);
        Assert.Equal(printer, Assert.Single(targetAfter.Printers).PrinterId);
        Assert.Equal((sourceBefore.Version + 1, targetBefore.Version + 1), (sourceAfter.Version, targetAfter.Version));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    public async Task Two_printers_of_a_place_swap_in_one_save(int otherRow)
    {
        var place = await Create("Bench", PlaceKind.Table, 2, 2);
        var (a, b) = (AddPrinter("A"), AddPrinter("B"));
        await Put(a, place, 0, 1);
        await Put(b, place, otherRow, 2);
        var before = await Get(place);

        await Put(a, place, otherRow, 2, occupant: b);

        var after = await Get(place);
        Assert.Equal(
            [(a, place.Rows[otherRow].Id, 2), (b, place.Rows[0].Id, 1)],
            after.Printers.OrderBy(p => p.PrinterId == a ? 0 : 1).Select(p => (p.PrinterId, p.RowId, p.Position)));
        Assert.Equal(before.Version + 1, after.Version);
    }

    [Fact]
    public async Task Two_printers_of_different_places_swap_in_one_save()
    {
        var (first, second) = (await Create("First", PlaceKind.Table, 2), await Create("Second", PlaceKind.Rack, 3));
        var (a, b) = (AddPrinter("A"), AddPrinter("B"));
        await Put(a, first, 0, 2);
        await Put(b, second, 0, 3);
        var (firstBefore, secondBefore) = (await Get(first), await Get(second));

        await Put(a, second, 0, 3, occupant: b);

        var (firstAfter, secondAfter) = (await Get(first), await Get(second));
        Assert.Equal(new PlacedPrinterResponse(b, first.Rows[0].Id, 2), Assert.Single(firstAfter.Printers));
        Assert.Equal(new PlacedPrinterResponse(a, second.Rows[0].Id, 3), Assert.Single(secondAfter.Printers));
        Assert.Equal((firstBefore.Version + 1, secondBefore.Version + 1), (firstAfter.Version, secondAfter.Version));
    }

    [Fact]
    public async Task An_unplaced_printer_put_on_an_occupied_position_leaves_the_occupant_in_no_place()
    {
        var place = await Create("Bench");
        var (a, b) = (AddPrinter("A"), AddPrinter("B"));
        await Put(a, place, 0, 1);

        await Put(b, place, 0, 1, occupant: a);

        Assert.Equal(b, Assert.Single((await Get(place)).Printers).PrinterId);
        await using var context = _fixture.NewContext();
        Assert.Equal(b, (await context.PlacedPrinters.SingleAsync(None)).PrinterId);
    }

    [Fact]
    public async Task Putting_a_printer_where_it_already_is_changes_nothing()
    {
        var place = await Create("Bench");
        var printer = AddPrinter("A");
        await Put(printer, place, 0, 1);
        var before = await Get(place);
        var outbox = await OutboxCount();

        await Put(printer, place, 0, 1, occupant: printer);
        await Put(printer, place, 0, 1);

        var after = await Get(place);
        Assert.Equal(before.Version, after.Version);
        Assert.Equal(before.Printers, after.Printers);
        Assert.Equal(outbox, await OutboxCount());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_position_that_is_not_as_the_user_saw_it_is_a_conflict(bool sawAPrinter)
    {
        var (source, target) = (await Create("Source"), await Create("Target", PlaceKind.Table, 1));
        var (moved, other) = (AddPrinter("Moved"), AddPrinter("Other"));
        await Put(moved, source, 0, 1);
        if (!sawAPrinter)
        {
            await Put(other, target, 0, 1);
        }

        var before = await List();

        await Assert.ThrowsAsync<ConflictException>(() => Put(moved, target, 0, 1, occupant: sawAPrinter ? other : null));

        await AssertUnchanged(before);
    }

    [Fact]
    public async Task A_position_holding_another_printer_than_the_one_seen_is_a_conflict()
    {
        var place = await Create("Bench");
        var (moved, occupant, seen) = (AddPrinter("Moved"), AddPrinter("Occupant"), AddPrinter("Seen"));
        await Put(occupant, place, 0, 1);
        var before = await List();

        await Assert.ThrowsAsync<ConflictException>(() => Put(moved, place, 0, 1, occupant: seen));

        await AssertUnchanged(before);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    [InlineData(2)]
    public async Task A_position_out_of_range_is_refused_and_the_printer_stays(int position)
    {
        var (source, target) = (await Create("Source"), await Create("Target", PlaceKind.Table, 1));
        var printer = AddPrinter("A");
        await Put(printer, source, 0, 1);
        var before = await List();

        await Assert.ThrowsAsync<ValidationException>(() => Put(printer, target, 0, position));

        await AssertUnchanged(before);
    }

    [Fact]
    public async Task An_unknown_row_place_or_printer_is_not_found_and_nothing_changes()
    {
        var (source, target) = (await Create("Source"), await Create("Target"));
        var printer = AddPrinter("A");
        await Put(printer, source, 0, 1);
        var before = await List();

        await Assert.ThrowsAsync<NotFoundException>(() => Run(s => s.PlacePrinter(
            _fixture.UserId, printer, new PlacePrinterRequest(target.Id, source.Rows[0].Id, 1, null), None)));
        await Assert.ThrowsAsync<NotFoundException>(() => Run(s => s.PlacePrinter(
            _fixture.UserId, printer, new PlacePrinterRequest(Guid.NewGuid(), source.Rows[0].Id, 1, null), None)));
        await Assert.ThrowsAsync<NotFoundException>(() => Put(Guid.NewGuid(), target, 0, 1));
        await Assert.ThrowsAsync<NotFoundException>(() => Run(s => s.UnplacePrinter(_fixture.UserId, Guid.NewGuid(), None)));

        await AssertUnchanged(before);
    }

    [Fact]
    public async Task A_printer_cannot_be_put_in_a_place_of_another_workspace()
    {
        var otherWorkspace = AddWorkspace();
        var foreign = await Run(s => s.Create(_fixture.UserId, otherWorkspace, new CreatePlaceRequest("Foreign", PlaceKind.Table, [1]), None));
        var printer = AddPrinter("A");

        await Assert.ThrowsAsync<NotFoundException>(() => Put(printer, foreign, 0, 1));

        await using var context = _fixture.NewContext();
        Assert.Empty(await context.PlacedPrinters.ToListAsync(None));
    }

    [Fact]
    public async Task Unplacing_takes_the_printer_out_and_does_nothing_the_second_time()
    {
        var place = await Create("Bench");
        var printer = AddPrinter("A");
        await Put(printer, place, 0, 1);
        var before = await Get(place);

        await Run(s => s.UnplacePrinter(_fixture.UserId, printer, None));
        var after = await Get(place);
        await Run(s => s.UnplacePrinter(_fixture.UserId, printer, None));

        Assert.Empty(after.Printers);
        Assert.Equal(before.Version + 1, after.Version);
        Assert.Equal(after.Version, (await Get(place)).Version);
    }

    [Fact]
    public async Task An_update_made_from_an_outdated_version_is_a_conflict()
    {
        var opened = await Create("Bench");
        await Put(AddPrinter("A"), opened, 0, 1);
        var before = await List();

        await Assert.ThrowsAsync<ConflictException>(() => Update(opened, "Renamed", Keep(opened)));

        await AssertUnchanged(before);
    }

    [Fact]
    public async Task Reordering_rows_keeps_their_printers()
    {
        var place = await Create("Bench", PlaceKind.Rack, 1, 2);
        var printer = AddPrinter("A");
        await Put(printer, place, 0, 1);
        var current = await Get(place);
        var rows = Keep(current);

        var updated = await Update(current, "Bench", rows[1], rows[0]);

        var saved = await Get(place);
        Assert.Equal([place.Rows[1], place.Rows[0]], saved.Rows);
        Assert.Equal(updated.Rows, saved.Rows);
        Assert.Equal(new PlacedPrinterResponse(printer, place.Rows[0].Id, 1), Assert.Single(saved.Printers));
        Assert.Equal(current.Version + 1, saved.Version);
    }

    [Fact]
    public async Task A_place_grows_by_rows_and_positions()
    {
        var place = await Create("Bench", PlaceKind.Table, 1);
        var printer = AddPrinter("A");
        await Put(printer, place, 0, 1);
        var current = await Get(place);

        await Update(current, "Bench", new PlaceRowRequest(null, 4), new PlaceRowRequest(place.Rows[0].Id, 3));

        var saved = await Get(place);
        Assert.Equal([4, 3], saved.Rows.Select(r => r.Positions));
        Assert.Equal(place.Rows[0].Id, saved.Rows[1].Id);
        Assert.Equal(printer, Assert.Single(saved.Printers).PrinterId);
        await Put(AddPrinter("B"), saved, 0, 4);
    }

    [Fact]
    public async Task An_empty_row_can_be_removed_and_a_position_past_the_last_printer_too()
    {
        var place = await Create("Bench", PlaceKind.Table, 3, 2);
        await Put(AddPrinter("A"), place, 0, 1);
        var current = await Get(place);

        await Update(current, "Bench", new PlaceRowRequest(place.Rows[0].Id, 1));

        var saved = await Get(place);
        Assert.Equal(new PlaceRowResponse(place.Rows[0].Id, 1), Assert.Single(saved.Rows));
        Assert.Single(saved.Printers);
        await using var context = _fixture.NewContext();
        Assert.Single(await context.PlaceRows.ToListAsync(None));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Removing_an_occupied_position_is_refused_naming_the_printers(bool removeRow)
    {
        var place = await Create("Bench", PlaceKind.Table, 1, 3);
        await Put(AddPrinter("Staying"), place, 0, 1);
        await Put(AddPrinter("Voron"), place, 1, 2);
        await Put(AddPrinter("Ender"), place, 1, 3);
        var before = await List();
        var current = Assert.Single(before);
        var kept = new PlaceRowRequest(place.Rows[0].Id, 1);
        PlaceRowRequest[] rows = removeRow ? [kept] : [kept, new PlaceRowRequest(place.Rows[1].Id, 1)];

        var refused = await Assert.ThrowsAsync<ValidationException>(() => Update(current, "Renamed", rows));

        var message = string.Join(" ", refused.Errors.Values);
        Assert.Contains("Ender, Voron", message);
        Assert.DoesNotContain("Staying", message);
        await AssertUnchanged(before);
    }

    [Fact]
    public async Task An_update_with_an_unknown_row_or_a_row_listed_twice_changes_nothing()
    {
        var place = await Create("Bench");
        var before = await List();
        var row = Keep(place)[0];

        await Assert.ThrowsAsync<NotFoundException>(() => Update(place, "Renamed", row, new PlaceRowRequest(Guid.NewGuid(), 1)));
        await Assert.ThrowsAsync<ValidationException>(() => Update(place, "Renamed", row, row));

        await AssertUnchanged(before);
    }

    [Fact]
    public async Task Deleting_a_place_keeps_its_printers()
    {
        var place = await Create("Bench");
        var printer = AddPrinter("A");
        await Put(printer, place, 0, 1);

        await Run(s => s.Delete(_fixture.UserId, place.Id, None));

        Assert.Empty(await List());
        await using var context = _fixture.NewContext();
        Assert.Equal(printer, (await context.Printers.SingleAsync(None)).Id);
        Assert.Empty(await context.PlaceRows.ToListAsync(None));
        Assert.Empty(await context.PlacedPrinters.ToListAsync(None));
        await Assert.ThrowsAsync<NotFoundException>(() => Run(s => s.Delete(_fixture.UserId, place.Id, None)));
    }

    [Fact]
    public async Task Deleting_a_printer_frees_its_position_and_changes_the_places_version()
    {
        var place = await Create("Bench");
        var printer = AddPrinter("A");
        await Put(printer, place, 0, 1);
        var before = await Get(place);

        await using (var context = _fixture.NewContext())
        {
            await _fixture.Printers(context).Delete(_fixture.UserId, printer, None);
        }

        var after = await Get(place);
        Assert.Empty(after.Printers);
        Assert.Equal(before.Version + 1, after.Version);
        await Put(AddPrinter("B"), place, 0, 1);
    }

    [Fact]
    public async Task A_disabled_printer_keeps_its_position_and_is_listed()
    {
        var place = await Create("Bench");
        var printer = AddPrinter("A");
        await Put(printer, place, 0, 1);

        await using (var context = _fixture.NewContext())
        {
            await _fixture.Printers(context).SetEnabled(_fixture.UserId, printer, false, None);
        }

        Assert.Equal(printer, Assert.Single((await Get(place)).Printers).PrinterId);
    }

    [Fact]
    public async Task Of_two_printers_put_in_one_position_at_the_same_time_only_one_is_saved()
    {
        var place = await Create("Bench");
        var (first, second) = (AddPrinter("First"), AddPrinter("Second"));

        var race = Before(() => Put(first, place, 0, 1));
        await Assert.ThrowsAsync<ConflictException>(() => Run(
            s => s.PlacePrinter(_fixture.UserId, second, new PlacePrinterRequest(place.Id, place.Rows[0].Id, 1, null), None), race));

        Assert.True(race.Ran);
        Assert.Equal(first, Assert.Single((await Get(place)).Printers).PrinterId);
    }

    [Fact]
    public async Task A_printer_put_in_two_places_at_the_same_time_stands_in_only_one()
    {
        var (one, two) = (await Create("One"), await Create("Two"));
        var printer = AddPrinter("A");

        var race = Before(() => Put(printer, one, 0, 1));
        await Assert.ThrowsAsync<ConflictException>(() => Run(
            s => s.PlacePrinter(_fixture.UserId, printer, new PlacePrinterRequest(two.Id, two.Rows[0].Id, 1, null), None), race));

        Assert.True(race.Ran);
        Assert.Single((await Get(one)).Printers);
        Assert.Empty((await Get(two)).Printers);
    }

    [Fact]
    public async Task A_row_cannot_be_removed_while_a_printer_is_put_in_it()
    {
        var place = await Create("Bench", PlaceKind.Table, 1, 1);
        var printer = AddPrinter("A");

        var race = Before(() => Put(printer, place, 1, 1));
        await Assert.ThrowsAsync<ConflictException>(() => Run(
            s => s.Update(_fixture.UserId, place.Id, new UpdatePlaceRequest("Bench", [Keep(place)[0]], place.Version), None), race));

        Assert.True(race.Ran);
        var saved = await Get(place);
        Assert.Equal(place.Rows, saved.Rows);
        Assert.Equal(printer, Assert.Single(saved.Printers).PrinterId);
    }

    [Fact]
    public async Task A_printer_cannot_be_put_in_a_row_that_is_being_removed()
    {
        var place = await Create("Bench", PlaceKind.Table, 1, 1);
        var printer = AddPrinter("A");

        var race = Before(() => Update(place, "Bench", Keep(place)[0]));
        await Assert.ThrowsAsync<ConflictException>(() => Run(
            s => s.PlacePrinter(_fixture.UserId, printer, new PlacePrinterRequest(place.Id, place.Rows[1].Id, 1, null), None), race));

        Assert.True(race.Ran);
        var saved = await Get(place);
        Assert.Equal(place.Rows[0], Assert.Single(saved.Rows));
        Assert.Empty(saved.Printers);
    }

    private static BeforeFirstSave Before(Func<Task> change) => new(_ => true, change);

    private static PlaceRowRequest[] Keep(PlaceResponse place) =>
        place.Rows.Select(r => new PlaceRowRequest(r.Id, r.Positions)).ToArray();

    private async Task<T> Run<T>(Func<PlacesService, Task<T>> call, IInterceptor? interceptor = null)
    {
        await using var context = _fixture.NewContext(interceptor: interceptor);
        return await call(new PlacesService(context, TestAccess.For(context)));
    }

    private async Task Run(Func<PlacesService, Task> call, IInterceptor? interceptor = null)
    {
        await using var context = _fixture.NewContext(interceptor: interceptor);
        await call(new PlacesService(context, TestAccess.For(context)));
    }

    private Task<PlaceResponse> Create(string name, PlaceKind kind = PlaceKind.Table, params int[] rows) =>
        Run(s => s.Create(_fixture.UserId, _fixture.WorkspaceId, new CreatePlaceRequest(name, kind, rows), None));

    // A table with one row of two positions.
    private Task<PlaceResponse> Create(string name) => Create(name, PlaceKind.Table, [2]);

    private Task<PlaceResponse> Update(PlaceResponse place, string name, params PlaceRowRequest[] rows) =>
        Run(s => s.Update(_fixture.UserId, place.Id, new UpdatePlaceRequest(name, rows, place.Version), None));

    private Task Put(Guid printerId, PlaceResponse place, int row, int position, Guid? occupant = null) =>
        Run(s => s.PlacePrinter(_fixture.UserId, printerId, new PlacePrinterRequest(place.Id, place.Rows[row].Id, position, occupant), None));

    private Task<IReadOnlyList<PlaceResponse>> List() => Run(s => s.GetList(_fixture.UserId, _fixture.WorkspaceId, None));

    private async Task<PlaceResponse> Get(PlaceResponse place) => (await List()).Single(p => p.Id == place.Id);

    private async Task AssertUnchanged(IReadOnlyList<PlaceResponse> before)
    {
        static IEnumerable<string> All(IReadOnlyList<PlaceResponse> places) => places.Select(p =>
            $"{p.Id} {p.Name} v{p.Version} rows {string.Join(",", p.Rows)} printers {string.Join(",", p.Printers.OrderBy(x => x.PrinterId))}");

        Assert.Equal(All(before), All(await List()));
    }

    private async Task<int> OutboxCount()
    {
        await using var context = _fixture.NewContext();
        return await context.OutboxMessages.CountAsync(None);
    }

    private Guid AddPrinter(string name)
    {
        using var context = _fixture.NewContext();
        var printer = TestData.Printer(Guid.NewGuid(), _fixture.WorkspaceId, name);
        context.Printers.Add(printer);
        context.SaveChanges();
        return printer.Id;
    }

    // Another workspace of the same user.
    private Guid AddWorkspace()
    {
        using var context = _fixture.NewContext();
        var workspace = TestData.Workspace(Guid.NewGuid(), "Other", _fixture.UserId);
        context.Workspaces.Add(workspace);
        context.SaveChanges();
        return workspace.Id;
    }
}
