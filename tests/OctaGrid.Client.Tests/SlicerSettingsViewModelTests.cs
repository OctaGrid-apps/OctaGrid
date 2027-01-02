using OctaGrid.Client.Models;
using OctaGrid.Client.Services;
using OctaGrid.Client.ViewModels;

namespace OctaGrid.Client.Tests;

public class SlicerSettingsViewModelTests
{
    private readonly InMemorySettingsStore _store = new(new ClientSettings());

    [Fact]
    public void It_is_off_until_the_user_turns_it_on()
    {
        var page = new SlicerSettingsViewModel(_store, new FakeReceiver());
        Assert.False(page.IsEnabled);

        page.IsEnabled = true;

        Assert.True(_store.ClientSettings.ReceiveSlicerFiles);
    }

    [Theory]
    [InlineData("80")]
    [InlineData("65536")]
    [InlineData("50 58")]
    [InlineData("")]
    public void A_port_that_cannot_be_used_is_not_saved(string port)
    {
        var page = new SlicerSettingsViewModel(_store, new FakeReceiver()) { Port = port };

        Assert.NotNull(page.PortError);
        Assert.Equal(5058, _store.ClientSettings.SlicerPort);
    }

    [Fact]
    public void A_valid_port_is_saved_and_clears_the_error()
    {
        var page = new SlicerSettingsViewModel(_store, new FakeReceiver()) { Port = "80" };

        page.Port = "5100";

        Assert.Null(page.PortError);
        Assert.Equal(5100, _store.ClientSettings.SlicerPort);
    }

    [Fact]
    public void Without_a_receiver_there_is_nothing_to_set() =>
        Assert.False(new SlicerSettingsViewModel(_store).IsSupported);

    [Fact]
    public void A_status_never_prints_its_key()
    {
        var status = new SlicerReceiverStatus { Address = "http://127.0.0.1:5058", ApiKey = "secret" };

        Assert.DoesNotContain("secret", status.ToString());
    }

    private sealed class FakeReceiver : ISlicerReceiver
    {
        public event EventHandler? StatusChanged
        {
            add { }
            remove { }
        }

        public SlicerReceiverStatus Status => SlicerReceiverStatus.Off;

        public Task RenewApiKeyAsync(CancellationToken cancellationToken) => Task.CompletedTask;
    }
}
