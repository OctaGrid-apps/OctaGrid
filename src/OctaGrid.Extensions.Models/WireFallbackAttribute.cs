namespace OctaGrid.Extensions.Models;

/// <summary>
/// Marks the enum value that <see cref="WireEnumConverter{TEnum}"/> reads in place of one this version does not know. Put
/// it on one value: the one that is safe to act on when the real value is unknown.
/// </summary>
[AttributeUsage(AttributeTargets.Field)]
public sealed class WireFallbackAttribute : Attribute;
