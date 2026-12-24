using System.Text.Json.Serialization;

namespace OctaGrid.Extensions.Models;

/// <summary>The kind of input a <see cref="SettingField"/> asks for, which decides the control the client shows.</summary>
[JsonConverter(typeof(WireEnumConverter<SettingFieldType>))]
public enum SettingFieldType
{
    /// <summary>Free text on one line.</summary>
    Text,

    /// <summary>An address, such as a printer's host name or URL.</summary>
    Url,

    /// <summary>A number.</summary>
    Number,

    /// <summary>On or off.</summary>
    Boolean,

    /// <summary>One value out of <see cref="SettingField.Choices"/>.</summary>
    Choice,

    /// <summary>
    /// A kind of input this version does not know, received from a newer agent or client. The client shows a text box for
    /// it, and an action written by a user cannot have it. A connector never declares it.
    /// </summary>
    [WireFallback]
    Unknown,
}

/// <summary>
/// Describes one setting of a connector, one start option or one parameter of a printer action. The client renders the
/// "add printer" form from these descriptions, so a new connector needs no client code.
/// </summary>
/// <param name="Key">Name under which the value is passed to the connector.</param>
/// <param name="Label">Text shown next to the input.</param>
/// <param name="Type">Kind of input.</param>
/// <param name="Required">Whether the user must provide a value.</param>
/// <param name="Secret">Whether the value is a credential: masked in the UI and stored in the credential store.</param>
/// <param name="DefaultValue">Value pre-filled in the form.</param>
/// <param name="Help">Short hint shown under the input.</param>
/// <param name="Choices">Allowed values when <paramref name="Type"/> is <see cref="SettingFieldType.Choice"/>.</param>
public sealed record SettingField(
    string Key,
    string Label,
    SettingFieldType Type = SettingFieldType.Text,
    bool Required = true,
    bool Secret = false,
    string? DefaultValue = null,
    string? Help = null,
    IReadOnlyList<string>? Choices = null)
{
    /// <summary>
    /// For a <see cref="SettingFieldType.Number"/>: the smallest value allowed. A number parameter of a printer action
    /// must declare both limits, or the agent refuses to run the action.
    /// </summary>
    public double? Minimum { get; init; }

    /// <summary>For a <see cref="SettingFieldType.Number"/>: the largest value allowed. See <see cref="Minimum"/>.</summary>
    public double? Maximum { get; init; }

    /// <summary>
    /// For an address of a printer connection: the URL schemes, such as <c>https</c>, with which the connector encrypts
    /// what it sends there. When it is set and the address has another scheme or none, the client warns that the
    /// connector's secrets are sent unencrypted. The client does not refuse the address. Null, the default, and an empty list
    /// never warn: leave it out when the connector always encrypts or does not send its secrets to this address, and say so
    /// in the <see cref="Help"/> of the secret when it never encrypts. It is ignored on a field that is itself a
    /// <see cref="Secret"/>. A parameter of an action a user writes cannot have it, not even an empty list.
    /// </summary>
    public IReadOnlyList<string>? EncryptedSchemes { get; init; }
}
