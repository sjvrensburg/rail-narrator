using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.Json.Serialization.Metadata;

namespace RailNarrator.Infrastructure;

/// <summary>
/// JSON options for the caches on disk: the extraction snapshots, the plans and the speech assets'
/// metadata.
/// </summary>
/// <remarks>
/// <para>
/// The Domain's records carry computed properties (<c>PageRect.Width</c>, <c>MidX</c>, <c>Area</c>,
/// <c>TextRange.End</c>, a plan's <c>ModelGeneratedSegments</c>…), which the serialiser writes by
/// default and never reads back: there is nothing to set. They made the files about twice the size
/// they need to be. A property with no setter and no constructor parameter of its own is therefore not
/// written. The Domain stays free of serialiser attributes; the rule lives here.
/// </para>
/// <para>
/// Reading is unchanged: a property the type does not take is skipped by default, so a file written
/// before this rule, with the computed values in it, reads as it did. No cache key changes, because
/// the same values are read back either way.
/// </para>
/// </remarks>
public static class CacheJson
{
    /// <summary>Options for a cache file, with <paramref name="converters"/> added.</summary>
    public static JsonSerializerOptions Options(params JsonConverter[] converters)
    {
        var options = new JsonSerializerOptions
        {
            WriteIndented = false,
            TypeInfoResolver = new DefaultJsonTypeInfoResolver { Modifiers = { DropComputedProperties } },
        };
        foreach (var converter in converters) options.Converters.Add(converter);
        return options;
    }

    /// <summary>Removes every property that deserialisation could not give back.</summary>
    public static void DropComputedProperties(JsonTypeInfo typeInfo)
    {
        ArgumentNullException.ThrowIfNull(typeInfo);
        if (typeInfo.Kind != JsonTypeInfoKind.Object) return;
        for (int i = typeInfo.Properties.Count - 1; i >= 0; i--)
        {
            var property = typeInfo.Properties[i];
            if (property.Set is null && property.AssociatedParameter is null)
                typeInfo.Properties.RemoveAt(i);
        }
    }
}
