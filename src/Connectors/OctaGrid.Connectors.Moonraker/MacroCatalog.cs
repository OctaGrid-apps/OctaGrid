using OctaGrid.Extensions.Models;
using OctaGrid.Extensions.Models.Exceptions;

namespace OctaGrid.Connectors.Moonraker;

internal sealed class MacroCatalog
{
    private readonly Lock _gate = new();
    private object _generation = new();
    private volatile IReadOnlyList<PrinterActionDescriptor>? _actions;

    public IReadOnlyList<PrinterActionDescriptor> Actions => _actions ?? [];

    public bool IsComplete => _actions is not null;

    public Func<string, CancellationToken, Task> BindSender(Func<string, CancellationToken, Task> send)
    {
        object generation;
        lock (_gate)
        {
            generation = _generation;
        }

        return (line, ct) =>
        {
            lock (_gate)
            {
                if (generation != _generation)
                {
                    throw new ActionChangedException("The firmware session changed. Review the action again.");
                }

                return send(line, ct);
            }
        };
    }

    public object Invalidate()
    {
        lock (_gate)
        {
            _actions = null;
            return _generation = new object();
        }
    }

    public bool Publish(object generation, IReadOnlyList<PrinterActionDescriptor> actions)
    {
        lock (_gate)
        {
            if (_generation != generation)
            {
                return false;
            }

            _actions = actions;
            return true;
        }
    }

    public Task DispatchAsync(PrinterActionDescriptor expected, Func<Task> submit)
    {
        lock (_gate)
        {
            if (!Actions.Any(action => ReferenceEquals(action, expected)) || string.IsNullOrWhiteSpace(expected.Revision))
            {
                throw new ActionChangedException("The macro changed or could not be verified. Refresh and review it again.");
            }

            return submit();
        }
    }
}
