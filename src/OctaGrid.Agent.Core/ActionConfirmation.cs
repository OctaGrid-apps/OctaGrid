using System.Buffers;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;
using OctaGrid.Extensions.Models;
using OctaGrid.Protocol;
using OctaGrid.Protocol.Printers;

namespace OctaGrid.Agent.Core;

internal static class ActionConfirmation
{
    // The v1 format has the parameter's type as a number, also now that the wire has it as a name.
    private static readonly JsonSerializerOptions V1Json =
        new(ProtocolJson.Options) { Converters = { new JsonNumberEnumConverter<SettingFieldType>() } };

    public static string[] TargetKeys(IReadOnlyList<SettingField> fields) =>
        fields.Where(field => field.Type == SettingFieldType.Url).Select(field => field.Key)
            .Concat(["url", "host", "serialNumber"])
            .Except(fields.Where(field => field.Secret).Select(field => field.Key), StringComparer.Ordinal)
            .Order(StringComparer.Ordinal).ToArray();

    public static string Fingerprint(PrinterProfile profile, IReadOnlyList<string> targetKeys, string? target,
        PrinterActionDescriptor action, UserPrinterAction? user)
    {
        var buffer = new ArrayBufferWriter<byte>();
        using (var writer = new Utf8JsonWriter(buffer))
        {
            writer.WriteStartArray();
            writer.WriteStringValue(profile.PrinterId);
            writer.WriteStringValue(profile.ConnectorId);
            writer.WriteStartObject();
            foreach (var key in targetKeys)
            {
                if (profile.Get(key) is { } value)
                {
                    writer.WriteString(key, value);
                }
            }

            writer.WriteEndObject();
            writer.WriteStringValue(target);
            writer.WriteStringValue(action.Id);
            writer.WriteStringValue(action.Name);
            writer.WriteStringValue(action.Description);
            writer.WriteStringValue(action.Revision);
            writer.WriteNumberValue((int)action.Kind);
            writer.WriteNumberValue((int)action.Source);
            writer.WriteNumberValue((int)action.Danger);
            writer.WriteStartArray();
            foreach (var state in action.AvailableStates.Distinct().Order())
            {
                writer.WriteNumberValue((int)state);
            }

            writer.WriteEndArray();
            JsonSerializer.Serialize(writer, action.Parameters, V1Json);
            writer.WriteStringValue(user?.Gcode);
            foreach (var choice in (user?.ChoiceValues ?? []).OrderBy(c => c.ParameterKey, StringComparer.Ordinal)
                         .ThenBy(c => c.Name, StringComparer.Ordinal))
            {
                writer.WriteStartArray();
                writer.WriteStringValue(choice.ParameterKey);
                writer.WriteStringValue(choice.Name);
                foreach (var (key, value) in choice.Values.OrderBy(pair => pair.Key, StringComparer.Ordinal))
                {
                    writer.WriteStringValue(key);
                    writer.WriteNumberValue(value);
                }

                writer.WriteEndArray();
            }

            writer.WriteEndArray();
        }

        return "v1:" + Convert.ToHexString(SHA256.HashData(buffer.WrittenSpan));
    }
}
