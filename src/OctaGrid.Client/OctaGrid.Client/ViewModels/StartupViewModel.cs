using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using OctaGrid.Client.Contracts;
using OctaGrid.Extensions.Models.Exceptions;

namespace OctaGrid.Client.ViewModels;

/// <summary>
/// What the main window shows while the client mode gets ready (<see cref="IClientStartup"/>): a loading state, then
/// either <see cref="Ready"/> or an error the user can retry from.
/// </summary>
public partial class StartupViewModel : ViewModelBase
{
    private readonly ILogger<StartupViewModel> _logger;
    private readonly IReadOnlyList<IClientStartup> _steps;

    public StartupViewModel(IEnumerable<IClientStartup> steps, ILogger<StartupViewModel>? logger = null)
    {
        _steps = steps.ToList();
        _logger = logger ?? NullLogger<StartupViewModel>.Instance;
    }

    /// <summary>Raised once every step finished; the UI may call the backend from then on.</summary>
    public event EventHandler? Ready;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasError))]
    public partial string? Error { get; private set; }

    public bool HasError => Error is not null;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(RetryCommand))]
    public partial bool IsBusy { get; private set; }

    /// <summary>Runs every startup step; on failure shows <see cref="Error"/> instead of throwing.</summary>
    public async Task StartAsync(CancellationToken cancellationToken)
    {
        IsBusy = true;
        Error = null;
        try
        {
            foreach (var step in _steps)
            {
                await step.PrepareAsync(cancellationToken);
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            return;
        }
        catch (AppException ex)
        {
            _logger.LogError(ex, "Startup failed");
            Error = ex.Message;
            return;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Startup failed unexpectedly");
            Error = $"OctaGrid could not open its data: {ex.Message}";
            return;
        }
        finally
        {
            IsBusy = false;
        }

        Ready?.Invoke(this, EventArgs.Empty);
    }

    [RelayCommand(CanExecute = nameof(CanRetry))]
    private Task Retry(CancellationToken cancellationToken) => StartAsync(cancellationToken);

    private bool CanRetry() => !IsBusy;
}
