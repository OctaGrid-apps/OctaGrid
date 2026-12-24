using System.ComponentModel;

namespace OctaGrid.Client.Tests;

internal static class Signals
{
    /// <summary>Waits, on the UI thread, until the condition holds. It is looked at again after each property change of the source.</summary>
    public static async Task Until(INotifyPropertyChanged source, Func<bool> condition)
    {
        var met = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        source.PropertyChanged += Check;
        try
        {
            Check(source, new PropertyChangedEventArgs(null));
            await met.Task.WaitAsync(TimeSpan.FromSeconds(30), TestContext.Current.CancellationToken);
        }
        finally
        {
            source.PropertyChanged -= Check;
        }

        void Check(object? sender, PropertyChangedEventArgs e)
        {
            if (condition())
            {
                met.TrySetResult();
            }
        }
    }
}
