using OctaGrid.Client.Services;

namespace OctaGrid.Client.Tests;

/// <summary>
/// A request to show the window is kept until the app subscribes, so starting OctaGrid again while it is still starting
/// is not lost.
/// </summary>
public class AppActivationTests
{
    [Fact]
    public void A_request_made_before_anyone_listens_reaches_the_first_listener()
    {
        var activation = new AppActivation();
        activation.RequestShow();

        var shown = 0;
        activation.ShowRequested += (_, _) => shown++;

        Assert.Equal(1, shown);
    }

    [Fact]
    public void Each_request_made_while_listening_is_raised_once()
    {
        var activation = new AppActivation();
        var shown = 0;
        activation.ShowRequested += (_, _) => shown++;

        activation.RequestShow();
        activation.RequestShow();

        Assert.Equal(2, shown);
    }

    [Fact]
    public void Without_a_request_a_new_listener_hears_nothing()
    {
        var activation = new AppActivation();
        var shown = 0;

        activation.ShowRequested += (_, _) => shown++;

        Assert.Equal(0, shown);
    }
}
