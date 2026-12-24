namespace OctaGrid.Client.Services;

/// <summary>
/// Reads again after change notices, which can come by the thousand (one for each print of a cleared history): one read
/// at a time, and one more for everything that changed during it or shortly after. Used from the UI thread only.
/// </summary>
internal sealed class ChangeReload
{
    private static readonly TimeSpan Pause = TimeSpan.FromMilliseconds(500);

    private readonly Func<Task> _reload;
    private readonly TimeProvider _time;
    private bool _changed;
    private bool _reloading;
    private bool _stopped;

    public ChangeReload(Func<Task> reload, TimeProvider time)
    {
        _reload = reload;
        _time = time;
    }

    /// <summary>Forgets the changes that still wait and ignores later ones.</summary>
    public void Stop() => _stopped = true;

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
            while (_changed && !_stopped)
            {
                _changed = false;
                await _reload();
                await Task.Delay(Pause, _time);
            }
        }
        finally
        {
            _reloading = false;
        }
    }
}
