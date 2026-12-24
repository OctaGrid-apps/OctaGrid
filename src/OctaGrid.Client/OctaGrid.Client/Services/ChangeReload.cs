namespace OctaGrid.Client.Services;

/// <summary>
/// Reads again after change notices, which can come by the thousand (one for each print of a cleared history): one read
/// at a time, and one more for everything that changed during it. Used from the UI thread only.
/// </summary>
internal sealed class ChangeReload
{
    private readonly Func<Task> _reload;
    private bool _changed;
    private bool _reloading;

    public ChangeReload(Func<Task> reload)
    {
        _reload = reload;
    }

    public async Task RequestAsync()
    {
        _changed = true;
        if (_reloading)
        {
            return;
        }

        _reloading = true;
        try
        {
            while (_changed)
            {
                _changed = false;
                await _reload();
            }
        }
        finally
        {
            _reloading = false;
        }
    }
}
