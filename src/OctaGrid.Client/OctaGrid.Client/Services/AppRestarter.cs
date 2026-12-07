namespace OctaGrid.Client.Services;

public sealed class AppRestarter : IAppRestarter
{
    public void Restart() => App.Current?.ApplicationLifetime?.Restart();
}
