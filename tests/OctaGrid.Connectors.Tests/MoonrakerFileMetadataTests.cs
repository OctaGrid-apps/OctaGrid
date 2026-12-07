using System.IO.Pipelines;
using OctaGrid.Connectors.Moonraker;
using StreamJsonRpc;

namespace OctaGrid.Connectors.Tests;

public class MoonrakerFileMetadataTests
{
    // Moonraker answers "Metadata not available" for a file it has no metadata for; StreamJsonRpc reports that error as
    // an unknown method, not as a failed call.
    [Fact]
    public async Task Metadata_that_Moonraker_does_not_have_is_left_empty()
    {
        var toServer = new Pipe();
        var toClient = new Pipe();
        using var server = new JsonRpc(new HeaderDelimitedMessageHandler(toClient.Writer.AsStream(), toServer.Reader.AsStream(), new SystemTextJsonFormatter()), new object());
        server.StartListening();
        using var client = new JsonRpc(new HeaderDelimitedMessageHandler(toServer.Writer.AsStream(), toClient.Reader.AsStream(), new SystemTextJsonFormatter()));
        client.StartListening();

        var read = await MoonrakerFileClient.GetFileMetadataAsync(client, "new.gcode", TestContext.Current.CancellationToken);

        Assert.Null(read.FileName);
    }
}
