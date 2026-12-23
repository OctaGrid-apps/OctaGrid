using System.IO.Pipelines;
using System.Text.Json;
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
        var read = await ReadAsync(new object());

        Assert.Null(read.FileName);
    }

    [Theory]
    [InlineData("1e999")]
    [InlineData("-1e999")]
    [InlineData("1e300")]
    [InlineData("-1e300")]
    public async Task An_estimated_time_no_duration_can_hold_is_left_out_and_the_rest_is_kept(string seconds)
    {
        var read = await ReadAsync(new MetadataServer($$"""{"size":2048,"filament_type":"PLA","estimated_time":{{seconds}}}"""));

        Assert.Null(read.EstimatedTimeSeconds);
        Assert.Equal(("new.gcode", 2048L, "PLA"), (read.FileName, read.FileSize, read.MaterialType));
    }

    [Fact]
    public async Task An_ordinary_estimated_time_is_read()
    {
        var read = await ReadAsync(new MetadataServer("""{"estimated_time":5400.5}"""));

        Assert.Equal(5400.5, read.EstimatedTimeSeconds);
    }

    private static async Task<MoonrakerFileClient.FileMetadataResult> ReadAsync(object target)
    {
        var toServer = new Pipe();
        var toClient = new Pipe();
        using var server = new JsonRpc(new HeaderDelimitedMessageHandler(toClient.Writer.AsStream(), toServer.Reader.AsStream(), new SystemTextJsonFormatter()), target);
        server.StartListening();
        using var client = new JsonRpc(new HeaderDelimitedMessageHandler(toServer.Writer.AsStream(), toClient.Reader.AsStream(), new SystemTextJsonFormatter()));
        client.StartListening();

        return await MoonrakerFileClient.GetFileMetadataAsync(client, "new.gcode", TestContext.Current.CancellationToken);
    }

    private sealed class MetadataServer
    {
        private readonly string _metadata;

        public MetadataServer(string metadata) => _metadata = metadata;

        [JsonRpcMethod("server.files.metadata", UseSingleObjectParameterDeserialization = true)]
        public JsonElement Metadata(JsonElement file) => JsonElement.Parse(_metadata);
    }
}
