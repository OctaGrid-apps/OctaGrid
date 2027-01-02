using System.Net;
using System.Net.Sockets;
using System.Text;
using OctaGrid.Application.Secrets;
using OctaGrid.Client.Desktop.Services;
using OctaGrid.Client.Models;
using OctaGrid.Client.Services;

namespace OctaGrid.Client.Desktop.Tests;

public sealed class SlicerReceiverTests : IDisposable
{
    private readonly string _folder = Path.Combine(Path.GetTempPath(), "octagrid-tests", Guid.NewGuid().ToString("N"));

    public void Dispose() => Directory.Delete(_folder, recursive: true);

    [Fact(Timeout = 10_000)]
    public async Task Turning_it_on_makes_a_key_that_is_stored_encrypted_and_a_taken_port_is_reported()
    {
        // Another program on the port, so the test serves nothing itself.
        using var other = new TcpListener(IPAddress.Loopback, 0);
        other.Start();
        var port = ((IPEndPoint)other.LocalEndpoint).Port;
        var settings = new InMemorySettingsStore(new ClientSettings { SlicerPort = port });
        var receiver = new SlicerReceiver(new SlicerInbox(_folder), settings, new AesGcmSecretProtector(new FixedKey()));
        var failed = new TaskCompletionSource<SlicerReceiverStatus>(TaskCreationOptions.RunContinuationsAsynchronously);
        receiver.StatusChanged += (_, _) =>
        {
            if (receiver.Status.Error is not null)
            {
                failed.TrySetResult(receiver.Status);
            }
        };
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        var running = receiver.StartAsync(stop.Token);
        Assert.Null(settings.ClientSettings.ProtectedSlicerApiKey);

        await settings.UpdateAsync(s => s with { ReceiveSlicerFiles = true }, stop.Token);
        var status = await failed.Task.WaitAsync(stop.Token);

        Assert.Null(status.Address);
        Assert.Contains(port.ToString(System.Globalization.CultureInfo.InvariantCulture), status.Error);
        Assert.Equal(32, status.ApiKey?.Length);
        Assert.DoesNotContain(status.ApiKey!, settings.ClientSettings.ProtectedSlicerApiKey);

        await stop.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => running);
    }

    [Fact(Timeout = 10_000)]
    public async Task A_new_key_during_an_upload_ends_the_upload_and_listening_goes_on()
    {
        var token = TestContext.Current.CancellationToken;
        var port = FreePort();
        var settings = new InMemorySettingsStore(new ClientSettings { SlicerPort = port, ReceiveSlicerFiles = true });
        var receiver = new SlicerReceiver(new SlicerInbox(_folder), settings, new AesGcmSecretProtector(new FixedKey()));
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(token);
        var listening = NextKey(receiver, previous: null);
        var running = receiver.StartAsync(stop.Token);
        var key = await listening.WaitAsync(token);

        using var slicer = new TcpClient();
        await slicer.ConnectAsync(IPAddress.Loopback, port, token);
        using var uploadStored = new FileSystemWatcher(_folder, "*.part");
        var storing = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        uploadStored.Created += (_, _) => storing.TrySetResult();
        uploadStored.EnableRaisingEvents = true;
        // Half of what it announces, and enough to fill the buffers on the way.
        await slicer.GetStream().WriteAsync(
            Encoding.ASCII.GetBytes(
                $"POST /api/files/local HTTP/1.1\r\nHost: 127.0.0.1:{port}\r\nX-Api-Key: {key}\r\nContent-Type: multipart/form-data; boundary=b\r\nContent-Length: 100000\r\n\r\n"
                + "--b\r\nContent-Disposition: form-data; name=\"file\"; filename=\"part.gcode\"\r\n\r\n"
                + new string('G', 50_000)),
            token);
        await storing.Task.WaitAsync(token);

        var renewed = NextKey(receiver, key);
        await receiver.RenewApiKeyAsync(token);
        var first = await Task.WhenAny(renewed, running);

        Assert.Same(renewed, first);
        using var client = new HttpClient();
        using var request = new HttpRequestMessage(HttpMethod.Get, $"{receiver.Status.Address}/api/version");
        request.Headers.Add("X-Api-Key", await renewed);
        using var response = await client.SendAsync(request, token);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Empty(Directory.GetFiles(_folder));

        await stop.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => running);
    }

    [Fact(Timeout = 10_000)]
    public async Task The_first_key_is_saved_on_the_thread_the_app_changes_settings_on()
    {
        var token = TestContext.Current.CancellationToken;
        var settings = new InMemorySettingsStore(new ClientSettings { SlicerPort = FreePort(), ReceiveSlicerFiles = true });
        var receiver = new SlicerReceiver(new SlicerInbox(_folder), settings, new AesGcmSecretProtector(new FixedKey()));
        var ui = new MarkedContext();
        SynchronizationContext? raisedOn = null;
        settings.SettingsChanged += (_, _) => raisedOn = SynchronizationContext.Current;
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(token);
        var listening = NextKey(receiver, previous: null);

        Task? running = null;
        ui.Send(_ => running = receiver.StartAsync(stop.Token), null);
        await listening.WaitAsync(token);

        Assert.Same(ui, raisedOn);
        await stop.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => running!);
    }

    private static int FreePort()
    {
        using var probe = new TcpListener(IPAddress.Loopback, 0);
        probe.Start();
        return ((IPEndPoint)probe.LocalEndpoint).Port;
    }

    /// <summary>The key once the receiver listens with another one than <paramref name="previous"/>.</summary>
    private static Task<string> NextKey(SlicerReceiver receiver, string? previous)
    {
        var next = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        receiver.StatusChanged += (_, _) =>
        {
            if (receiver.Status is { Address: not null, ApiKey: { } key } && key != previous)
            {
                next.TrySetResult(key);
            }
        };
        return next.Task;
    }

    /// <summary>Stands in for the UI thread's context: what runs through it can tell.</summary>
    private sealed class MarkedContext : SynchronizationContext
    {
        public override void Post(SendOrPostCallback d, object? state) => ThreadPool.QueueUserWorkItem(_ => Send(d, state));

        public override void Send(SendOrPostCallback d, object? state)
        {
            var previous = Current;
            SetSynchronizationContext(this);
            try
            {
                d(state);
            }
            finally
            {
                SetSynchronizationContext(previous);
            }
        }
    }

    private sealed class FixedKey : ISecretKeySource
    {
        public byte[] GetOrCreateKey() => new byte[AesGcmSecretProtector.KeySize];
    }
}
