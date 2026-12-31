using Avalonia.Controls;
using Avalonia.Threading;
using OctaGrid.Client.Services;
using OctaGrid.Client.ViewModels;
using OctaGrid.Extensions.Models.Exceptions;
using OctaGrid.Protocol.Places;

namespace OctaGrid.Client.Tests;

/// <summary>The form that adds a place or changes its name and rows.</summary>
[Collection(UiCollection.Name)]
public class EditPlaceTests
{
    private readonly FakePlacesClient _client = new();

    private EditPlaceViewModel Form(PlaceResponse? place = null) => new(_client, Guid.NewGuid(), place);

    private sealed class Participant : IDialogParticipant;

    /// <summary>Saves while the form is open, as in the app, and expects that this closes it.</summary>
    private static async Task SaveInDialogAsync(EditPlaceViewModel form)
    {
        var participant = new Participant();
        var opener = new Button();
        opener.SetValue(DialogManager.RegisterProperty, participant);
        var window = new Window { Content = opener, Width = 1000, Height = 800 };
        window.Show();
        Dispatcher.UIThread.RunJobs();
        var answer = participant.ShowOverlayDialogAsync("Place", form);
        Dispatcher.UIThread.RunJobs();

        await form.ConfirmCommand.ExecuteAsync(null);

        Assert.True(await answer);
        window.Close();
    }

    [Fact]
    public Task A_new_place_is_added_with_its_name_and_rows() => HeadlessUi.RunAsync(async () =>
    {
        var form = Form();
        form.Name = " Table 1 ";
        form.AddRowCommand.Execute(null);
        form.Rows[1].Positions = 2;

        await SaveInDialogAsync(form);

        var place = Assert.Single(_client.Places);
        Assert.Equal("Table 1", place.Name);
        Assert.Equal([4, 2], place.Rows.Select(r => r.Positions));
    });

    [Fact]
    public void A_new_place_starts_with_one_row_and_a_new_row_copies_the_one_above()
    {
        var form = Form();
        Assert.Equal(("Row 1", 4), (Assert.Single(form.Rows).Label, form.Rows[0].Positions));

        form.Rows[0].Positions = 7;
        form.AddRowCommand.Execute(null);

        Assert.Equal(["Row 1", "Row 2"], form.Rows.Select(r => r.Label));
        Assert.Equal(7, form.Rows[1].Positions);
    }

    [Fact]
    public Task Changed_rows_keep_their_ids_so_their_printers_stay() => HeadlessUi.RunAsync(async () =>
    {
        var place = _client.Add("Rack A", 3, 4, 5);
        var form = Form(place);

        form.Rows[2].MoveUpCommand.Execute(null);
        form.Rows[0].RemoveCommand.Execute(null);
        form.AddRowCommand.Execute(null);
        await SaveInDialogAsync(form);

        var rows = _client.Places[0].Rows;
        Assert.Equal([place.Rows[2], place.Rows[1]], rows.Take(2));
        Assert.Equal(3, rows.Count);
        Assert.DoesNotContain(rows[2].Id, place.Rows.Select(r => r.Id));
    });

    [Theory]
    [InlineData("", 4)]
    [InlineData("  ", 4)]
    [InlineData("Rack", null)]
    [InlineData("Rack", 0)]
    [InlineData("Rack", PlaceLimits.MaxPositions + 1)]
    public void A_place_without_a_name_or_with_impossible_rows_cannot_be_saved(string name, int? positions)
    {
        var form = Form();
        form.Name = "Rack";
        Assert.True(form.ConfirmCommand.CanExecute(null));

        form.Name = name;
        form.Rows[0].Positions = positions;

        Assert.False(form.ConfirmCommand.CanExecute(null));
    }

    [Fact]
    public void A_place_has_at_least_one_row_and_no_more_than_the_limit()
    {
        var form = Form();
        Assert.False(form.Rows[0].RemoveCommand.CanExecute(null));

        while (form.AddRowCommand.CanExecute(null))
        {
            form.AddRowCommand.Execute(null);
        }

        Assert.Equal(PlaceLimits.MaxRows, form.Rows.Count);
        Assert.True(form.Rows[0].RemoveCommand.CanExecute(null));
        Assert.False(form.Rows[0].MoveUpCommand.CanExecute(null));
        Assert.False(form.Rows[^1].MoveDownCommand.CanExecute(null));
    }

    [Fact]
    public async Task A_refusal_is_shown_and_keeps_what_was_typed()
    {
        var form = Form(_client.Add("Rack A", 3));
        form.Name = "Rack B";
        _client.ChangeFails = new ValidationException("Rows", "Move the printers out of row 1 first.");

        await form.ConfirmCommand.ExecuteAsync(null);
        Assert.Equal("Move the printers out of row 1 first.", form.ErrorMessage);
        Assert.Equal("Rack B", form.Name);
        Assert.True(form.CanEdit);

        _client.ChangeFails = new InvalidOperationException("internal detail");
        await form.ConfirmCommand.ExecuteAsync(null);
        Assert.Equal("The place could not be saved.", form.ErrorMessage);
    }

    [Fact]
    public void Only_a_changed_form_counts_as_changed()
    {
        var form = Form(_client.Add("Rack A", 3));
        Assert.False(((IDismissibleDialog)form).HasUnsavedChanges);

        form.Rows[0].Positions = 2;

        Assert.True(((IDismissibleDialog)form).HasUnsavedChanges);
    }
}
