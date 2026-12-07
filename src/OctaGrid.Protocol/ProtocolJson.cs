using System.Text.Json;
using System.Text.Json.Serialization.Metadata;

namespace OctaGrid.Protocol;

/// <summary>
/// The JSON the app's wire contract is written in: web defaults (camelCase names, case-insensitive reading) and
/// source-generated metadata, so serializing needs no reflection and works trimmed and ahead-of-time compiled
/// (WebAssembly). Every transport that sends <c>OctaGrid.Protocol</c> types uses it.
/// </summary>
public static class ProtocolJson
{
    /// <summary>
    /// Read-only options that serialize every type of the wire contract and nothing else: a type that is not part of
    /// the contract throws <see cref="NotSupportedException"/> instead of silently falling back to reflection.
    /// </summary>
    public static JsonSerializerOptions Options => ProtocolJsonContext.Default.Options;

    /// <summary>
    /// The metadata of the wire contract's types, for a host that builds its own options, such as a SignalR or
    /// ASP.NET Core host that adds it to its resolver chain.
    /// </summary>
    public static IJsonTypeInfoResolver TypeInfoResolver => ProtocolJsonContext.Default;
}
