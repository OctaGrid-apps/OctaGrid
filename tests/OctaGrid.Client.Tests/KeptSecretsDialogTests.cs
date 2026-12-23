using OctaGrid.Client.Controls.Dialogs;
using OctaGrid.Client.Models;
using OctaGrid.Client.Services;
using OctaGrid.Client.ViewModels;
using OctaGrid.Extensions.Models;
using OctaGrid.Protocol.Permissions;

namespace OctaGrid.Client.Tests;

/// <summary>
/// The edit dialog says which saved secrets the backend wants again before it closes, so what the user typed is not lost.
/// </summary>
[Collection(UiCollection.Name)]
public class KeptSecretsDialogTests
{
    private static readonly Permission[] Admin = [Permission.View, Permission.ManagePrinters];
    private static readonly Permission[] Owner = [.. Admin, Permission.ExportPrinterSecrets];

    private static EditPrinterViewModel Dialog(Permission[] granted, params string[] undeclaredSecrets)
    {
        var commands = new PrinterPageTabsTests.FakeCommands();
        commands.ConnectorList.Clear();
        commands.ConnectorList.Add(new ConnectorDescriptor("acme.two", "Two", "1.0.0", "Acme", ConnectorCapabilities.None,
        [
            new SettingField("url", "Address", SettingFieldType.Url),
            new SettingField("key", "Key", Required: false, Secret: true),
            new SettingField("token", "Token", Required: false, Secret: true),
            new SettingField("extra", "Extra", Required: false, Secret: true),
            new SettingField("tls", "Use TLS", SettingFieldType.Boolean, Required: false),
            new SettingField("mode", "Mode", DefaultValue: "fast"),
        ]));
        var state = new ApplicationState(new InMemorySettingsStore())
        {
            SelectedWorkspace = new Workspace { Id = Guid.NewGuid(), Name = "Lab", Permissions = granted },
        };
        var printer = new Printer
        {
            Id = Guid.NewGuid(),
            Name = "My printer",
            ConnectorId = "acme.two",
            Settings = new Dictionary<string, string> { ["url"] = " 10.0.0.2 ", ["gone"] = "x" },
            SavedSecretKeys = ["key", "token", .. undeclaredSecrets],
        };
        return new EditPrinterViewModel(
            new PrinterViewModel(printer), Guid.NewGuid(), commands, commands.Catalog(), permissions: new WorkspacePermissions(state));
    }

    private static SettingFieldViewModel Field(EditPrinterViewModel dialog, string key) => dialog.Item.Fields.Single(f => f.Key == key);

    private static async Task<bool> Closes(EditPrinterViewModel dialog)
    {
        var closed = new TaskCompletionSource<object?>();
        new OverlayDialog(closed).SetValue(DialogManager.RegisterProperty, dialog);
        dialog.ConfirmCommand.Execute(null);
        return closed.Task.IsCompleted && await closed.Task is Printer;
    }

    private static void EnterKeyAndRemoveToken(EditPrinterViewModel dialog)
    {
        Field(dialog, "key").Value = "typed";
        Field(dialog, "token").ToggleRemoveSavedValueCommand.Execute(null);
    }

    [Theory]
    [InlineData("url", "10.0.0.9")]
    [InlineData("extra", "a secret not saved before")]
    public async Task A_changed_connection_asks_for_the_secrets_that_would_be_kept(string field, string value)
    {
        await HeadlessUi.RunAsync(async () =>
        {
            var dialog = Dialog(Admin);
            Field(dialog, field).Value = value;
            Field(dialog, "key").Value = "typed";

            Assert.False(await Closes(dialog));
            Assert.False(Field(dialog, "key").HasError);
            Assert.True(Field(dialog, "token").HasError);

            Field(dialog, "token").ToggleRemoveSavedValueCommand.Execute(null);
            Assert.True(await Closes(dialog));
        });
    }

    [Fact]
    public async Task Changing_one_secret_asks_for_the_others()
    {
        await HeadlessUi.RunAsync(async () =>
        {
            var dialog = Dialog(Admin);
            Field(dialog, "key").Value = "typed";

            Assert.False(await Closes(dialog));
            Assert.True(Field(dialog, "token").HasError);
        });
    }

    [Fact]
    public async Task The_request_to_enter_a_secret_again_goes_away_once_it_is_resolved()
    {
        await HeadlessUi.RunAsync(async () =>
        {
            var dialog = Dialog(Admin);
            Field(dialog, "url").Value = "10.0.0.9";
            Assert.False(await Closes(dialog));

            Field(dialog, "token").ToggleRemoveSavedValueCommand.Execute(null);
            Assert.False(Field(dialog, "token").HasError);
            Assert.True(Field(dialog, "key").HasError);

            Field(dialog, "token").ToggleRemoveSavedValueCommand.Execute(null);
            Field(dialog, "url").Value = "10.0.0.8";
            Assert.True(Field(dialog, "key").HasError);

            Field(dialog, "url").Value = "10.0.0.2";
            Assert.False(Field(dialog, "key").HasError);
        });
    }

    [Fact]
    public async Task Settings_the_connector_added_or_dropped_are_only_sent_with_a_change_of_the_user()
    {
        await HeadlessUi.RunAsync(async () =>
        {
            // Saved before the connector declared "tls" and "mode", and while it still declared "gone".
            var renamed = Dialog(Admin);
            renamed.Item.Name = "Renamed";
            Assert.Equal(["url", "gone"], renamed.Item.ToPrinter().Settings.Keys);
            Assert.Equal(["url", "gone"], renamed.Item.CollectSettings().Keys);
            Assert.True(await Closes(renamed));

            var moved = Dialog(Admin);
            Field(moved, "url").Value = "10.0.0.9";
            EnterKeyAndRemoveToken(moved);
            Assert.Equal(["url", "tls", "mode"], moved.Item.ToPrinter().Settings.Keys);
            Assert.Equal("fast", moved.Item.CollectSettings()["mode"]);

            var toggled = Dialog(Admin);
            Field(toggled, "tls").BoolValue = true;
            Assert.False(await Closes(toggled));

            Assert.Equal(["url", "tls", "mode"], Dialog(Owner).Item.ToPrinter().Settings.Keys);
        });
    }

    [Fact]
    public void A_saved_secret_that_became_a_setting_is_removed_with_a_changed_connection()
    {
        var dialog = Dialog(Admin, "mode");
        Assert.Empty(dialog.Item.ToPrinter().Secrets);

        Field(dialog, "url").Value = "10.0.0.9";
        EnterKeyAndRemoveToken(dialog);
        var printer = dialog.Item.ToPrinter();

        Assert.False(dialog.Item.AskForKeptSecretsAgain());
        Assert.Equal("", printer.Secrets["mode"]);
        Assert.Equal("fast", printer.Settings["mode"]);
        Assert.Equal("fast", dialog.Item.CollectSettings()["mode"]);
    }

    [Fact]
    public void A_saved_secret_the_connector_no_longer_declares_is_removed_with_a_changed_connection()
    {
        var dialog = Dialog(Admin, "old");
        Assert.Empty(dialog.Item.ToPrinter().Secrets);
        Assert.False(dialog.Item.HasRemovalNotice);

        Field(dialog, "url").Value = "10.0.0.9";
        Assert.Contains("old", dialog.Item.RemovalNotice);
        Assert.DoesNotContain("token", dialog.Item.RemovalNotice);
        EnterKeyAndRemoveToken(dialog);

        Assert.False(dialog.Item.AskForKeptSecretsAgain());
        Assert.Equal(new Dictionary<string, string> { ["key"] = "typed", ["token"] = "", ["old"] = "" }, dialog.Item.ToPrinter().Secrets);
        Assert.Equal("", dialog.Item.CollectSettings()["old"]);

        var owner = Dialog(Owner, "old");
        Field(owner, "url").Value = "10.0.0.9";
        Assert.False(owner.Item.HasRemovalNotice);
        Assert.Empty(owner.Item.ToPrinter().Secrets);
    }

    [Fact]
    public void The_notice_about_removed_secrets_goes_away_when_the_change_is_undone()
    {
        var dialog = Dialog(Admin, "old");
        Field(dialog, "url").Value = "10.0.0.9";
        Assert.True(dialog.Item.HasRemovalNotice);

        Field(dialog, "url").Value = "10.0.0.2";
        Assert.False(dialog.Item.HasRemovalNotice);
        Assert.Empty(dialog.Item.ToPrinter().Secrets);
    }

    [Fact]
    public async Task An_unchanged_connection_keeps_the_saved_secrets()
    {
        await HeadlessUi.RunAsync(async () =>
        {
            var dialog = Dialog(Admin);
            dialog.Item.Name = "Renamed";

            Assert.True(await Closes(dialog));
        });
    }

    [Fact]
    public async Task A_user_who_may_read_the_secrets_is_not_asked_again()
    {
        await HeadlessUi.RunAsync(async () =>
        {
            var dialog = Dialog(Owner);
            Field(dialog, "url").Value = "10.0.0.9";

            Assert.True(await Closes(dialog));
        });
    }
}
