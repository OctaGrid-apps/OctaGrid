using System.Text.Json;
using System.Text.Json.Nodes;
using OctaGrid.Extensions.Models;
using OctaGrid.Extensions.Models.Exceptions;
using OctaGrid.Protocol.AgentLink;
using OctaGrid.Protocol.AgentLink.Notifications;
using OctaGrid.Protocol.AgentLink.Requests;
using OctaGrid.Protocol.Agents;
using OctaGrid.Protocol.Dashboards;
using OctaGrid.Protocol.Extensions;
using OctaGrid.Protocol.Library;
using OctaGrid.Protocol.Messaging;
using OctaGrid.Protocol.Permissions;
using OctaGrid.Protocol.Printers;
using OctaGrid.Protocol.PrintHistory;
using OctaGrid.Protocol.Workspaces;

namespace OctaGrid.Protocol.Tests;

/// <summary>
/// Client, backend and agent are updated separately, so one side may send an enum value the other does not know. It must
/// neither fail the whole message nor be read as something less careful than what was sent.
/// </summary>
public sealed class WireEnumTests
{
    private static readonly JsonSerializerOptions Json = ProtocolJson.Options;

    /// <summary>What an unknown value of each enum of the contract is read as; null when it is refused.</summary>
    private static readonly Dictionary<Type, Enum?> Fallbacks = new()
    {
        [typeof(AgentConnectionState)] = AgentConnectionState.Offline,
        [typeof(AgentHelloStatus)] = AgentHelloStatus.AgentUpdateRequired,
        [typeof(AgentLifecycleState)] = AgentLifecycleState.Unknown,
        [typeof(ChangeKind)] = ChangeKind.Upserted,
        [typeof(ConnectorCapabilities)] = ConnectorCapabilities.None,
        [typeof(DashboardType)] = DashboardType.List,
        [typeof(ExtensionSource)] = ExtensionSource.UserFolder,
        [typeof(ExtensionState)] = ExtensionState.Failed,
        [typeof(LibraryFileFormat)] = LibraryFileFormat.ProjectThreeMf,
        [typeof(Permission)] = null,
        [typeof(PrinterActionDanger)] = PrinterActionDanger.High,
        [typeof(PrinterActionKind)] = PrinterActionKind.Button,
        [typeof(PrinterActionSource)] = PrinterActionSource.Discovered,
        [typeof(PrinterSeverity)] = PrinterSeverity.Error,
        [typeof(PrintOutcome)] = PrintOutcome.Unknown,
        [typeof(PrintRepeatSource)] = PrintRepeatSource.None,
        [typeof(PrintRepeatUnavailable)] = PrintRepeatUnavailable.PrinterOffline,
        [typeof(SettingFieldType)] = SettingFieldType.Unknown,
        [typeof(TemperatureRole)] = TemperatureRole.Other,
        [typeof(UniversalPrinterState)] = UniversalPrinterState.Offline,
    };

    private static SortedSet<string> EnumsOfTheContract()
    {
        var seen = new HashSet<Type>();
        var enums = new SortedSet<string>(StringComparer.Ordinal);
        foreach (var type in typeof(ProtocolJson).Assembly.GetExportedTypes())
        {
            Visit(type);
        }

        return enums;

        void Visit(Type type)
        {
            type = Nullable.GetUnderlyingType(type) ?? type;
            if (type.IsGenericTypeDefinition || !seen.Add(type) || !Json.TryGetTypeInfo(type, out var info))
            {
                return;
            }

            if (type.IsEnum)
            {
                // Not sent: it follows from a notification's type.
                if (type != typeof(AgentNotificationChannel))
                {
                    enums.Add(type.Name);
                }

                return;
            }

            foreach (var property in info.Properties.Where(p => p.Get is not null || p.Set is not null))
            {
                Visit(property.PropertyType);
            }

            foreach (var element in new[] { info.ElementType, info.KeyType }.OfType<Type>())
            {
                Visit(element);
            }
        }
    }

    [Fact]
    public void Every_enum_of_the_contract_has_a_decided_fallback()
    {
        Assert.Equal(EnumsOfTheContract(), Fallbacks.Keys.Select(t => t.Name).Order(StringComparer.Ordinal));
    }

    [Fact]
    public void Every_enum_value_travels_as_its_name()
    {
        foreach (var type in Fallbacks.Keys)
        {
            foreach (var value in Enum.GetValuesAsUnderlyingType(type).Cast<object>().Select(v => Enum.ToObject(type, v)))
            {
                var json = JsonSerializer.Serialize(value, type, Json);

                Assert.Equal($"\"{value}\"", json);
                Assert.Equal(value, JsonSerializer.Deserialize(json, type, Json));
                Assert.Equal(value, JsonSerializer.Deserialize(json.ToLowerInvariant(), type, Json));
            }
        }
    }

    [Fact]
    public void A_value_written_as_its_number_by_an_earlier_version_is_still_read()
    {
        foreach (var type in Fallbacks.Keys)
        {
            foreach (var number in Enum.GetValuesAsUnderlyingType(type).Cast<object>())
            {
                Assert.Equal(Enum.ToObject(type, number), JsonSerializer.Deserialize($"{number}", type, Json));
            }
        }
    }

    [Theory]
    [InlineData("\"FromTheFuture\"")]
    [InlineData("\"\"")]
    [InlineData("\"4096\"")]
    [InlineData("4096")]
    [InlineData("-1.5")]
    [InlineData("99999999999999999999")]
    public void An_unknown_value_is_read_as_the_fallback_or_refused(string json)
    {
        foreach (var (type, fallback) in Fallbacks)
        {
            if (fallback is null)
            {
                Assert.Throws<JsonException>(() => JsonSerializer.Deserialize(json, type, Json));
            }
            else
            {
                Assert.Equal(fallback, JsonSerializer.Deserialize(json, type, Json));
            }
        }
    }

    private enum ByteSized : byte
    {
        Zero,
    }

    private enum LongSized : long
    {
        Zero,
    }

    [Flags]
    private enum UnsignedFlags : ulong
    {
        None = 0,
        Highest = 1UL << 63,
    }

    [Fact]
    public void An_enum_that_is_not_stored_as_an_int_is_refused_up_front()
    {
        Assert.Throws<NotSupportedException>(() => new WireEnumConverter<ByteSized>());
        Assert.Throws<NotSupportedException>(() => new WireEnumConverter<LongSized>());
        Assert.Throws<NotSupportedException>(() => new WireEnumConverter<UnsignedFlags>());
        Assert.Throws<NotSupportedException>(() => new WireEnumListConverter<ByteSized>());
        Assert.Throws<NotSupportedException>(() => new WireEnumListConverter<LongSized>());
        Assert.Throws<NotSupportedException>(() => new WireEnumListConverter<UnsignedFlags>());
    }

    [Fact]
    public void Two_names_are_not_combined_into_another_value()
    {
        Assert.Equal(UniversalPrinterState.Offline, JsonSerializer.Deserialize<UniversalPrinterState>("\"Idle, Preparing\"", Json));
    }

    [Theory]
    [InlineData("true")]
    [InlineData("{}")]
    [InlineData("null")]
    public void Something_that_is_not_an_enum_value_is_refused(string json)
    {
        Assert.Throws<JsonException>(() => JsonSerializer.Deserialize<UniversalPrinterState>(json, Json));
    }

    [Theory]
    [InlineData("\"PrintControl, Teleport, Files\"")]
    [InlineData("4099")]
    public void Unknown_capabilities_are_dropped_and_the_known_ones_kept(string json)
    {
        Assert.Equal(
            ConnectorCapabilities.PrintControl | ConnectorCapabilities.Files,
            JsonSerializer.Deserialize<ConnectorCapabilities>(json, Json));
    }

    [Fact]
    public void A_capability_only_an_extension_knows_does_not_hide_the_known_ones()
    {
        const ConnectorCapabilities known = ConnectorCapabilities.PrintControl | ConnectorCapabilities.Files;

        var json = JsonSerializer.Serialize(known | (ConnectorCapabilities)(1 << 20), Json);

        Assert.Equal("\"PrintControl, Files\"", json);
        Assert.Equal(known, JsonSerializer.Deserialize<ConnectorCapabilities>(json, Json));
    }

    [Fact]
    public void A_message_with_an_unknown_state_is_read_with_the_rest_of_its_content()
    {
        var sample = AgentMessageSamples.Notifications.OfType<PrinterStateChanged>().Single();
        var node = JsonSerializer.SerializeToNode<AgentNotification>(sample, Json)!;
        node["current"] = "Levitating";

        var back = Assert.IsType<PrinterStateChanged>(node.Deserialize<AgentNotification>(Json));

        Assert.Equal(UniversalPrinterState.Offline, back.Current);
        Assert.Equal(sample.PrinterId, back.PrinterId);
        Assert.Equal(sample.OccurredAt, back.OccurredAt);
    }

    [Theory]
    [InlineData("\"Critical\"")]
    [InlineData("\"4096\"")]
    [InlineData("4096")]
    public void An_unknown_danger_never_becomes_what_a_user_may_run(string maxDanger)
    {
        var run = new PrinterActionRun("purge", new Dictionary<string, string>());
        AgentRequest[] requests =
        [
            new RunPrinterActionRequest(Guid.NewGuid(), run, PrinterActionDanger.Medium),
            new RunConfirmedPrinterActionRequest(Guid.NewGuid(), run, PrinterActionDanger.Medium),
        ];

        foreach (var request in requests)
        {
            var node = JsonSerializer.SerializeToNode(request, Json)!;
            Assert.Equal("Medium", (string?)node["maxDanger"]);
            Assert.Equal(request.GetType(), node.Deserialize<AgentRequest>(Json)!.GetType());

            node["maxDanger"] = JsonNode.Parse(maxDanger);

            Assert.Throws<JsonException>(() => node.Deserialize<AgentRequest>(Json));
        }
    }

    [Fact]
    public void An_unknown_permission_is_left_out_and_grants_nothing()
    {
        const string permissions = """["View","Teleport","ControlPrint",4096]""";

        var workspace = JsonSerializer.Deserialize<WorkspaceResponse>(
            $$"""{"id":"00000000-0000-0000-0000-000000000001","name":"Lab","version":3,"permissions":{{permissions}} }""", Json)!;
        var summary = JsonSerializer.Deserialize<WorkspaceSummaryResponse>(
            $$"""{"id":"00000000-0000-0000-0000-000000000001","name":"Lab","userRole":"Reader","permissions":{{permissions}} }""", Json)!;

        Assert.Equal([Permission.View, Permission.ControlPrint], workspace.Permissions);
        Assert.Equal([Permission.View, Permission.ControlPrint], summary.Permissions);
    }

    [Fact]
    public void An_unknown_state_never_adds_a_state_in_which_an_action_may_run()
    {
        const string states = """["Idle","Levitating",4096]""";

        var offered = JsonSerializer.Deserialize<PrinterActionDescriptor>(
            $$"""{"id":"light","name":"Light","kind":"Button","danger":"Low","availableStates":{{states}} }""", Json)!;
        var changed = JsonSerializer.Deserialize<PrinterActionOverride>(
            $$"""{"actionId":"light","availableStates":{{states}} }""", Json)!;
        var written = JsonSerializer.Deserialize<UserPrinterAction>(
            $$"""{"id":"00000000-0000-0000-0000-000000000001","name":"Heat","gcode":"M104 S200","danger":"Low","availableStates":{{states}} }""", Json)!;

        Assert.Equal([UniversalPrinterState.Idle], offered.AvailableStates);
        Assert.Equal([UniversalPrinterState.Idle], changed.AvailableStates);
        Assert.Equal([UniversalPrinterState.Idle], written.AvailableStates);
    }

    [Theory]
    [InlineData("null", true)]
    [InlineData("[]", false)]
    public void Changed_states_that_are_absent_stay_apart_from_an_empty_list(string states, bool isNull)
    {
        var changed = JsonSerializer.Deserialize<PrinterActionOverride>($$"""{"actionId":"light","availableStates":{{states}} }""", Json)!;

        Assert.Equal(isNull, changed.AvailableStates is null);
    }

    [Fact]
    public void An_action_a_user_wrote_cannot_have_a_parameter_of_an_unknown_type()
    {
        var action = JsonSerializer.Deserialize<UserPrinterAction>(
            """
            {"id":"00000000-0000-0000-0000-000000000001","name":"Heat","gcode":"M104 S{temp}","danger":"Low","availableStates":["Idle"],
             "parameters":[{"key":"temp","label":"Temperature","type":"Slider","required":true,"secret":false,"minimum":0,"maximum":250}]}
            """, Json)!;

        Assert.Contains("Parameters.temp", UserPrinterActionRules.Validate(action).Keys);
        Assert.Throws<ValidationException>(
            () => UserPrinterActionRules.Render(action, new Dictionary<string, string> { ["temp"] = "9999" }));
    }
}
