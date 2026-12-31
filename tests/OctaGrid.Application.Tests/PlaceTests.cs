using OctaGrid.Data.Events;
using OctaGrid.Data.Models;
using OctaGrid.Extensions.Models.Exceptions;

namespace OctaGrid.Application.Tests;

/// <summary>The rules a place keeps: its rows, and at most one printer in each of their positions.</summary>
public sealed class PlaceTests
{
    private static readonly Guid WorkspaceId = Guid.NewGuid();
    private static readonly Guid PrinterId = Guid.NewGuid();
    private static readonly Guid OtherPrinterId = Guid.NewGuid();

    private static Place Rack(params int[] rows) => Place.Create(WorkspaceId, "Rack", PlaceKind.Rack, rows);

    private static PlaceRow Row(Place place, int order) => place.Rows.Single(r => r.Order == order);

    private static PlaceRowShape Shape(PlaceRow row) => new(row.Id, row.Positions);

    [Fact]
    public void A_new_place_has_its_rows_in_the_given_order_and_no_printers()
    {
        var place = Rack(3, 1, 2);

        Assert.Equal([3, 1, 2], place.Rows.OrderBy(r => r.Order).Select(r => r.Positions));
        Assert.Equal([0, 1, 2], place.Rows.Select(r => r.Order).Order());
        Assert.Empty(place.Printers);
        Assert.Single(place.DomainEvents.OfType<PlaceChanged>());
    }

    [Theory]
    [InlineData(new int[0])]
    [InlineData(new[] { 0 })]
    [InlineData(new[] { 2, -1 })]
    public void A_place_needs_a_row_and_each_row_a_position(int[] rows) =>
        Assert.Throws<ValidationException>(() => Rack(rows));

    [Fact]
    public void A_printer_is_put_in_an_empty_position_only()
    {
        var place = Rack(2);
        var row = Row(place, 0).Id;

        place.Put(PrinterId, row, 2);

        Assert.Equal(PrinterId, place.PrinterAt(row, 2));
        Assert.Null(place.PrinterAt(row, 1));
        Assert.Throws<ValidationException>(() => place.Put(OtherPrinterId, row, 2));
        Assert.Equal(PrinterId, Assert.Single(place.Printers).PrinterId);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    [InlineData(3)]
    public void A_position_the_row_does_not_have_is_refused(int position)
    {
        var place = Rack(2);

        Assert.Throws<ValidationException>(() => place.Put(PrinterId, Row(place, 0).Id, position));
        Assert.Empty(place.Printers);
    }

    [Fact]
    public void A_row_of_another_place_is_not_found()
    {
        var place = Rack(2);
        var other = Rack(2);

        Assert.Throws<NotFoundException>(() => place.Put(PrinterId, Row(other, 0).Id, 1));
        Assert.Throws<NotFoundException>(() => place.Change("Rack", [Shape(Row(other, 0))]));
    }

    [Fact]
    public void Taking_a_printer_returns_where_it_was_and_frees_the_position()
    {
        var place = Rack(2);
        var row = Row(place, 0).Id;
        place.Put(PrinterId, row, 2);

        var left = place.Take(PrinterId);

        Assert.Equal((row, 2), (left.RowId, left.Position));
        Assert.Empty(place.Printers);
        Assert.Throws<NotFoundException>(() => place.Take(PrinterId));
    }

    [Fact]
    public void Reordered_rows_keep_their_ids_and_printers()
    {
        var place = Rack(1, 2);
        var (top, bottom) = (Row(place, 0), Row(place, 1));
        place.Put(PrinterId, top.Id, 1);

        place.Change("Shelves", [Shape(bottom), Shape(top)]);

        Assert.Equal("Shelves", place.Name);
        Assert.Equal((1, 0), (top.Order, bottom.Order));
        Assert.Equal(PrinterId, place.PrinterAt(top.Id, 1));
    }

    [Fact]
    public void A_change_that_would_leave_a_printer_without_its_position_changes_nothing()
    {
        var place = Rack(2, 2);
        var (top, bottom) = (Row(place, 0), Row(place, 1));
        place.Put(PrinterId, top.Id, 2);
        place.Put(OtherPrinterId, bottom.Id, 1);

        Assert.Equal([PrinterId], place.PrintersWithoutPositionIn([new(top.Id, 1), Shape(bottom)]));
        Assert.Equal([OtherPrinterId], place.PrintersWithoutPositionIn([Shape(top)]));
        Assert.Throws<ValidationException>(() => place.Change("Changed", [new(top.Id, 1), Shape(bottom)]));
        Assert.Throws<ValidationException>(() => place.Change("Changed", [Shape(top)]));

        Assert.Equal("Rack", place.Name);
        Assert.Equal([2, 2], place.Rows.Select(r => r.Positions));
    }

    [Fact]
    public void A_row_cannot_be_listed_twice()
    {
        var place = Rack(2);

        Assert.Throws<ValidationException>(() => place.Change("Rack", [Shape(Row(place, 0)), Shape(Row(place, 0))]));
        Assert.Single(place.Rows);
    }

    [Fact]
    public void Several_changes_before_a_save_are_one_change_of_the_place()
    {
        var place = Rack(2);
        var row = Row(place, 0).Id;
        place.Put(PrinterId, row, 1);
        place.Take(PrinterId);
        place.Put(PrinterId, row, 2);

        Assert.Single(place.DomainEvents);
    }
}
