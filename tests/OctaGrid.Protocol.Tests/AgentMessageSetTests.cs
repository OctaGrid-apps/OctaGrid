using System.Reflection;
using System.Text.Json;
using System.Text.Json.Serialization;
using OctaGrid.Protocol.AgentLink;
using OctaGrid.Protocol.AgentLink.Replies;
using OctaGrid.Protocol.AgentLink.Requests;
using OctaGrid.Testing;

namespace OctaGrid.Protocol.Tests;

/// <summary>
/// The agent messages are a wire contract between parts that are updated separately. These tests hold the
/// contract still: every message has a wire name, the names do not change, and every message survives JSON.
/// </summary>
public sealed class AgentMessageSetTests
{
    private static readonly JsonSerializerOptions Json = AgentWire.Json;
    private static readonly Guid AgentId = Guid.Parse("00000000-0000-0000-0000-00000000aaaa");
    private static readonly Guid CorrelationId = Guid.Parse("00000000-0000-0000-0000-00000000cccc");

    private static List<Type> ConcreteTypes(Type baseType) =>
        baseType.Assembly.GetTypes()
            .Where(t => t is { IsAbstract: false, IsClass: true } && baseType.IsAssignableFrom(t)
                // Stand-ins for a message this version cannot read; they are never sent.
                && t != typeof(UnknownAgentRequest) && t != typeof(UnknownAgentNotification))
            .OrderBy(t => t.Name, StringComparer.Ordinal)
            .ToList();

    private static Dictionary<Type, string> WireNames(Type baseType) =>
        baseType.GetCustomAttributes<JsonDerivedTypeAttribute>()
            .ToDictionary(a => a.DerivedType, a => (string)a.TypeDiscriminator!);

    public static TheoryData<Type> MessageBases() => [typeof(AgentRequest), typeof(AgentReply), typeof(AgentNotification)];

    [Theory]
    [MemberData(nameof(MessageBases))]
    public void Every_message_type_has_a_wire_name(Type baseType)
    {
        var named = WireNames(baseType).Keys.OrderBy(t => t.Name, StringComparer.Ordinal);

        Assert.Equal(ConcreteTypes(baseType), named);
    }

    [Theory]
    [MemberData(nameof(MessageBases))]
    public void Wire_names_are_unique(Type baseType)
    {
        var names = WireNames(baseType).Values.ToList();

        Assert.Equal(names.Count, names.Distinct(StringComparer.Ordinal).Count());
    }

    [Fact]
    public void The_wire_names_of_requests_do_not_change()
    {
        string[] expected =
        [
            "actions.get", "actions.run-confirmed", "camera.frame", "camera.get", "connection.test", "connectors.get", "console.get", "console.send", "download.abort", "download.chunk", "events.get",
            "extensions.approve", "extensions.dev-folder.get", "extensions.dev-folder.reload", "extensions.dev-folder.set",
            "extensions.get", "extensions.install", "extensions.set-enabled", "extensions.uninstall",
            "filament.edit", "filament.extrude", "files.delete", "files.details", "files.download", "files.find", "files.list", "files.store", "files.thumbnail", "motion.home", "motion.move",
            "print.details", "print.pause", "print.picture", "print.plan", "print.resume", "print.start", "print.stop",
            "printers.discover", "printers.trust-identity", "profiles.apply", "request.cancel", "telemetry.backfill", "telemetry.watch", "temperature.set", "upload.abort", "upload.begin", "upload.chunk",
        ];

        Assert.Equal(expected, WireNames(typeof(AgentRequest)).Values.Order(StringComparer.Ordinal));
    }

    [Fact]
    public void The_wire_names_of_replies_do_not_change()
    {
        string[] expected =
        [
            "ack", "actions", "backfill", "camera", "camera-frame", "connection-test", "connectors", "console", "dev-folder", "discovered-printers", "download-chunk", "download-started", "events",
            "extension-change", "extensions", "file", "files", "print-details", "print-plan", "thumbnail", "upload-started",
        ];

        Assert.Equal(expected, WireNames(typeof(AgentReply)).Values.Order(StringComparer.Ordinal));
    }

    [Fact]
    public void The_wire_names_of_notifications_do_not_change()
    {
        string[] expected = ["connectors-changed", "console-line", "printer-actions-changed", "printer-actions-offered", "printer-event", "printer-state", "telemetry"];

        Assert.Equal(expected, WireNames(typeof(AgentNotification)).Values.Order(StringComparer.Ordinal));
    }

    [Fact]
    public void Every_request_names_a_concrete_reply()
    {
        foreach (var request in ConcreteTypes(typeof(AgentRequest)))
        {
            var typed = request.BaseType;
            Assert.True(
                typed is { IsGenericType: true } && typed.GetGenericTypeDefinition() == typeof(AgentRequest<>),
                $"{request.Name} must derive from AgentRequest<TReply>.");
            Assert.False(typed!.GetGenericArguments()[0].IsAbstract, $"{request.Name} must name a concrete reply.");
        }
    }

    [Fact]
    public void There_is_a_sample_of_every_message()
    {
        Assert.Equal(ConcreteTypes(typeof(AgentRequest)), SampleTypes(AgentMessageSamples.Requests));
        Assert.Equal(ConcreteTypes(typeof(AgentReply)), SampleTypes(AgentMessageSamples.Replies));
        Assert.Equal(ConcreteTypes(typeof(AgentNotification)), SampleTypes(AgentMessageSamples.Notifications));

        static IEnumerable<Type> SampleTypes(IEnumerable<object> samples) =>
            samples.Select(s => s.GetType()).OrderBy(t => t.Name, StringComparer.Ordinal);
    }

    [Fact]
    public void Confirmation_revisions_survive_the_wire_and_old_messages_do_not_invent_them()
    {
        var revision = AgentMessageSamples.ConfirmationRevision;
        var request = AgentMessageSamples.Requests.OfType<RunConfirmedPrinterActionRequest>().Single();
        var reply = AgentMessageSamples.Replies.OfType<PrinterActionsReply>().Single();
        var run = JsonSerializer.Serialize<AgentRequest>(request, Json);
        var list = JsonSerializer.Serialize<AgentReply>(reply, Json);

        Assert.Equal(revision, Assert.IsType<RunConfirmedPrinterActionRequest>(JsonSerializer.Deserialize<AgentRequest>(run, Json)).Run.ConfirmedRevision);
        Assert.Equal(revision, Assert.IsType<PrinterActionsReply>(JsonSerializer.Deserialize<AgentReply>(list, Json)).Actions[0].ConfirmationRevision);

        var previousRun = System.Text.Json.Nodes.JsonNode.Parse(run)!;
        var previousList = System.Text.Json.Nodes.JsonNode.Parse(list)!;
        Assert.True(previousList.AsObject().Remove("isComplete"));
        Assert.False(Assert.IsType<PrinterActionsReply>(previousList.Deserialize<AgentReply>(Json)).IsComplete);
        Assert.True(previousRun["run"]!.AsObject().Remove("confirmedRevision"));
        Assert.True(previousList["actions"]![0]!.AsObject().Remove("confirmationRevision"));
        Assert.Null(Assert.IsType<RunConfirmedPrinterActionRequest>(previousRun.Deserialize<AgentRequest>(Json)).Run.ConfirmedRevision);
        Assert.Null(Assert.IsType<PrinterActionsReply>(previousList.Deserialize<AgentReply>(Json)).Actions[0].ConfirmationRevision);
    }

    [Fact]
    public void Every_request_survives_json_inside_its_envelope()
    {
        foreach (var request in AgentMessageSamples.Requests)
        {
            var envelope = new AgentRequestEnvelope(AgentId, CorrelationId, request);

            var json = JsonSerializer.Serialize(envelope, Json);
            var back = JsonSerializer.Deserialize<AgentRequestEnvelope>(json, Json)!;

            Assert.Equal(AgentId, back.AgentId);
            Assert.Equal(CorrelationId, back.CorrelationId);
            Assert.IsType(request.GetType(), back.Request);
            // Records with collections do not compare by content, so the JSON is compared instead.
            Assert.Equal(json, JsonSerializer.Serialize(back, Json));
        }
    }

    [Fact]
    public void Every_reply_survives_json_inside_its_envelope()
    {
        foreach (var reply in AgentMessageSamples.Replies)
        {
            var envelope = new AgentReplyEnvelope(CorrelationId, reply);

            var json = JsonSerializer.Serialize(envelope, Json);
            var back = JsonSerializer.Deserialize<AgentReplyEnvelope>(json, Json)!;

            Assert.True(back.Succeeded);
            Assert.IsType(reply.GetType(), back.Reply);
            Assert.Equal(json, JsonSerializer.Serialize(back, Json));
        }
    }

    [Fact]
    public void Every_notification_survives_json_inside_its_envelope()
    {
        foreach (var notification in AgentMessageSamples.Notifications)
        {
            var envelope = new AgentNotificationEnvelope(AgentId, notification);

            var json = JsonSerializer.Serialize(envelope, Json);
            var back = JsonSerializer.Deserialize<AgentNotificationEnvelope>(json, Json)!;

            Assert.Equal(AgentId, back.AgentId);
            Assert.IsType(notification.GetType(), back.Notification);
            Assert.Equal(json, JsonSerializer.Serialize(back, Json));
        }
    }

    [Fact]
    public void A_failed_request_is_answered_with_an_error_and_no_reply()
    {
        var envelope = new AgentReplyEnvelope(
            CorrelationId,
            Reply: null,
            new AgentError("/errors/validation", "Validation Error", "Unknown command.", new Dictionary<string, string> { ["command"] = "Unknown command." }));

        var back = JsonSerializer.Deserialize<AgentReplyEnvelope>(JsonSerializer.Serialize(envelope, Json), Json)!;

        Assert.False(back.Succeeded);
        Assert.Null(back.Reply);
        Assert.Equal("/errors/validation", back.Error!.TypeUri);
        Assert.Equal("Unknown command.", back.Error.Errors!["command"]);
    }

    [Fact]
    public void A_transfer_started_by_an_older_version_moves_one_piece_at_a_time()
    {
        var request = JsonSerializer.Deserialize<AgentRequest>("{\"$type\":\"upload.begin\",\"length\":5}", Json);
        var upload = JsonSerializer.Deserialize<AgentReply>(
            $"{{\"$type\":\"upload-started\",\"uploadId\":\"{Guid.NewGuid()}\",\"maxChunkSize\":4}}", Json);
        var download = JsonSerializer.Deserialize<AgentReply>(
            $"{{\"$type\":\"download-started\",\"downloadId\":\"{Guid.NewGuid()}\",\"length\":5}}", Json);

        Assert.Equal(1, Assert.IsType<BeginUploadRequest>(request).ChunksInFlight);
        Assert.Equal(1, Assert.IsType<UploadStartedReply>(upload).ChunksInFlight);
        Assert.Equal(1, Assert.IsType<DownloadStartedReply>(download).ChunksInFlight);
    }

    [Fact]
    public void An_unknown_request_keeps_its_envelope_so_it_can_be_answered()
    {
        var json = $$"""{"agentId":"{{AgentId}}","correlationId":"{{CorrelationId}}","request":{"$type":"print.teleport","to":{"x":[1,2]} } }""";

        var envelope = JsonSerializer.Deserialize<AgentRequestEnvelope>(json, Json)!;

        Assert.Equal(new AgentRequestEnvelope(AgentId, CorrelationId, new UnknownAgentRequest("print.teleport")), envelope);
    }

    [Fact]
    public void An_unknown_notification_keeps_its_envelope_so_it_can_be_skipped()
    {
        var json = $$"""{"notification":{"$type":"printer-smell","strength":3},"agentId":"{{AgentId}}"}""";

        var envelope = JsonSerializer.Deserialize<AgentNotificationEnvelope>(json, Json)!;

        Assert.Equal(new AgentNotificationEnvelope(AgentId, new UnknownAgentNotification("printer-smell")), envelope);
    }

    [Fact]
    public async Task An_unknown_request_is_read_from_a_stream_that_arrives_in_pieces()
    {
        var filler = new string('x', 100_000);
        var json = $$"""{"agentId":"{{AgentId}}","correlationId":"{{CorrelationId}}","request":{"$type":"print.teleport","filler":"{{filler}}"} }""";
        using var stream = new MemoryStream(System.Text.Encoding.UTF8.GetBytes(json));

        var envelope = await JsonSerializer.DeserializeAsync<AgentRequestEnvelope>(stream, Json, TestContext.Current.CancellationToken);

        Assert.Equal(new UnknownAgentRequest("print.teleport"), envelope!.Request);
    }

    [Fact]
    public void Only_the_start_of_an_unknown_wire_name_is_kept()
    {
        var json = $$"""{"agentId":"{{AgentId}}","correlationId":"{{CorrelationId}}","request":{"$type":"{{new string('a', 5000)}}"} }""";

        var envelope = JsonSerializer.Deserialize<AgentRequestEnvelope>(json, Json)!;

        Assert.Equal(new UnknownAgentRequest(new string('a', 100)), envelope.Request);
    }

    [Theory]
    [InlineData("""{"$type":"print.start","printerId":"not-an-id"}""")]
    [InlineData("""{"$type":7}""")]
    [InlineData("\"print.start\"")]
    public void A_malformed_request_is_still_rejected(string request)
    {
        var json = $$"""{"agentId":"{{AgentId}}","correlationId":"{{CorrelationId}}","request":{{request}} }""";

        Assert.Throws<JsonException>(() => JsonSerializer.Deserialize<AgentRequestEnvelope>(json, Json));
    }

    [Fact]
    public void An_unknown_message_is_never_written()
    {
        Assert.Throws<NotSupportedException>(() =>
            JsonSerializer.Serialize(new AgentRequestEnvelope(AgentId, CorrelationId, new UnknownAgentRequest("print.teleport")), Json));
        Assert.Throws<NotSupportedException>(() =>
            JsonSerializer.Serialize(new AgentNotificationEnvelope(AgentId, new UnknownAgentNotification("printer-smell")), Json));
    }

    [Fact]
    public void The_handshake_survives_json()
    {
        var hello = new AgentHello(AgentId, "1.0.24-pre-alpha", AgentProtocol.Version);
        var result = new AgentHelloResult(AgentHelloStatus.AgentUpdateRequired, AgentProtocol.Version, "Update the agent.");

        Assert.Equal(hello, JsonSerializer.Deserialize<AgentHello>(JsonSerializer.Serialize(hello, Json), Json));
        Assert.Equal(result, JsonSerializer.Deserialize<AgentHelloResult>(JsonSerializer.Serialize(result, Json), Json));
    }
}
