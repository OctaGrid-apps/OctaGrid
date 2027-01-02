using System.Net;
using Microsoft.Extensions.Logging;

namespace OctaGrid.Client.Desktop.Services;

/// <summary>Serves a <see cref="SlicerEndpoint"/> over HTTP on 127.0.0.1 until it is stopped.</summary>
internal sealed class SlicerListener
{
    // Requests served at once. A slow upload holds one of them.
    private const int Workers = 4;

    private readonly SlicerEndpoint _endpoint;
    private readonly HttpListener _listener;
    private readonly ILogger _logger;
    private readonly CancellationTokenSource _stopping = new();
    private readonly Task _serving;

    private SlicerListener(HttpListener listener, SlicerEndpoint endpoint, ILogger logger)
    {
        _listener = listener;
        _endpoint = endpoint;
        _logger = logger;
        _serving = Task.WhenAll(Enumerable.Range(0, Workers).Select(_ => Task.Run(ServeAsync)));
    }

    // Not "localhost": Windows listens on every network address for that name, and only on this one for the number.
    public static string AddressOf(int port) => $"http://127.0.0.1:{port}";

    /// <exception cref="HttpListenerException">The port cannot be used.</exception>
    public static SlicerListener Start(int port, SlicerEndpoint endpoint, ILogger logger)
    {
        var listener = new HttpListener { IgnoreWriteExceptions = true };
        try
        {
            listener.Prefixes.Add(AddressOf(port) + "/");
            listener.Start();
        }
        catch
        {
            listener.Close();
            throw;
        }

        return new SlicerListener(listener, endpoint, logger);
    }

    /// <summary>Ends the requests being served and frees the port.</summary>
    public async Task StopAsync()
    {
        await _stopping.CancelAsync();
        _listener.Abort();
        await _serving;
        _stopping.Dispose();
    }

    private async Task ServeAsync()
    {
        while (!_stopping.IsCancellationRequested)
        {
            HttpListenerContext context;
            try
            {
                context = await _listener.GetContextAsync();
            }
            catch (Exception ex) when (ex is HttpListenerException or ObjectDisposedException or InvalidOperationException)
            {
                if (_stopping.IsCancellationRequested || !_listener.IsListening)
                {
                    return;
                }

                // One client's broken connection; the listener goes on.
                _logger.LogDebug(ex, "A request to the slicer listener could not be read");
                continue;
            }

            await AnswerAsync(context);
        }
    }

    private async Task AnswerAsync(HttpListenerContext context)
    {
        try
        {
            var request = context.Request;
            var answer = await _endpoint.HandleAsync(
                new SlicerRequest(request.HttpMethod, request.Url?.AbsolutePath ?? string.Empty, request.UserHostName, request.InputStream)
                {
                    ApiKey = request.Headers["X-Api-Key"],
                    Origin = request.Headers["Origin"],
                    ContentType = request.ContentType,
                    ContentLength = request.ContentLength64 >= 0 ? request.ContentLength64 : null,
                },
                _stopping.Token);

            var response = context.Response;
            response.StatusCode = answer.Status;
            response.ContentType = answer.ContentType;
            response.Headers["X-Content-Type-Options"] = "nosniff";
            response.ContentLength64 = answer.Body.Length;
            await response.OutputStream.WriteAsync(answer.Body, _stopping.Token);
            response.Close();
        }
        catch (Exception ex) when (ex is HttpListenerException or ObjectDisposedException or OperationCanceledException)
        {
            _logger.LogInformation(ex, "A slicer request ended before it was answered");
            Abort(context.Response);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "A slicer request failed");
            Abort(context.Response);
        }
    }

    private static void Abort(HttpListenerResponse response)
    {
        try
        {
            response.Abort();
        }
        catch (Exception ex) when (ex is ObjectDisposedException or HttpListenerException)
        {
            // The listener was stopped, which ended the request already.
        }
    }
}
