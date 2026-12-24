using System.Text.Json;
using OctaGrid.Protocol.AgentLink;
using OctaGrid.Protocol.Messaging;

namespace OctaGrid.Protocol.Tests;

/// <summary>
/// The wire contract is serialized from source-generated metadata, which is what works trimmed and ahead-of-time
/// compiled (WebAssembly). This project runs with reflection-based serialization switched off, so every test here and
/// in the agent message tests proves its types under source generation, polymorphic <c>$type</c> included.
/// </summary>
public sealed class ProtocolJsonTests
{
    private static readonly JsonSerializerOptions Json = ProtocolJson.Options;

    private static IEnumerable<Type> ContractTypes() =>
        typeof(ProtocolJson).Assembly.GetExportedTypes()
            .Where(t => t is not { IsAbstract: true, IsSealed: true }
                && !t.IsInterface
                && !t.IsGenericTypeDefinition
                && !typeof(Exception).IsAssignableFrom(t)
                // Not sent: it follows from a notification's type.
                && t != typeof(AgentNotificationChannel)
                // Not sent: they stand for a message this version cannot read.
                && t != typeof(UnknownAgentRequest) && t != typeof(UnknownAgentNotification));

    private static IEnumerable<Type> ClientDtoTypes() =>
        ContractTypes().Where(t => t is { IsEnum: false, IsAbstract: false }
            && t.Namespace?.StartsWith(typeof(AgentRequest).Namespace!, StringComparison.Ordinal) != true
            && !typeof(AgentNotification).IsAssignableFrom(t));

    [Fact]
    public void Reflection_based_serialization_is_off_in_these_tests()
    {
        Assert.False(JsonSerializer.IsReflectionEnabledByDefault);
    }

    [Fact]
    public void Every_type_of_the_contract_has_generated_metadata()
    {
        var missing = ContractTypes().Where(t => !Json.TryGetTypeInfo(t, out _)).Select(t => t.FullName);

        Assert.Empty(missing);
    }

    [Fact]
    public void A_type_outside_the_contract_is_refused_not_serialized_by_reflection()
    {
        Assert.Throws<NotSupportedException>(() => JsonSerializer.Serialize(new Uri("https://example.com"), Json));
    }

    [Fact]
    public void There_is_a_sample_of_every_client_dto()
    {
        Assert.Equal(
            ClientDtoTypes().OrderBy(t => t.FullName, StringComparer.Ordinal),
            ClientDtoSamples.All.Select(s => s.GetType()).OrderBy(t => t.FullName, StringComparer.Ordinal));
    }

    [Fact]
    public void Every_client_dto_survives_json()
    {
        foreach (var sample in ClientDtoSamples.All)
        {
            var json = JsonSerializer.Serialize(sample, sample.GetType(), Json);
            var back = JsonSerializer.Deserialize(json, sample.GetType(), Json);

            Assert.IsType(sample.GetType(), back);
            // Records with collections do not compare by content, so the JSON is compared instead.
            Assert.Equal(json, JsonSerializer.Serialize(back, sample.GetType(), Json));
        }
    }

    [Fact]
    public void An_entity_change_is_written_in_camel_case()
    {
        var change = new EntityChanged(
            EntityTypes.Printer,
            Guid.Parse("00000000-0000-0000-0000-000000000001"),
            7,
            ChangeKind.Deleted,
            Guid.Parse("00000000-0000-0000-0000-000000000002"));

        var json = JsonSerializer.Serialize(change, Json);

        Assert.Equal(
            """{"entityType":"printer","entityId":"00000000-0000-0000-0000-000000000001","version":7,"kind":"Deleted","workspaceId":"00000000-0000-0000-0000-000000000002"}""",
            json);
    }
}
