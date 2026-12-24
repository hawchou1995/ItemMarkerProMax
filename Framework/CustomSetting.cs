using System.Reflection;
using System.Text.Json;
using System.Text.Json.Serialization;
using UnityEngine;

namespace Hikaria.ItemMarker.Framework;

// Framework adaptation: replaces Hikaria.Core's CustomSetting<T> / SColor / Color conversions.
// Same contract: a named JSON file under Settings/ next to the assembly supplies the value.
internal sealed class CustomSetting<T>
{
    public CustomSetting(string name, T fallback)
    {
        string path = Path.Combine(Path.GetDirectoryName(Assembly.GetExecutingAssembly().Location) ?? string.Empty, "Settings", name + ".json");
        try
        {
            var options = new JsonSerializerOptions { IncludeFields = true, PropertyNameCaseInsensitive = true };
            options.Converters.Add(new JsonStringEnumConverter());
            Value = File.Exists(path) ? JsonSerializer.Deserialize<T>(File.ReadAllText(path), options) : fallback;
            Value ??= fallback;
        }
        catch (Exception ex)
        {
            Logs.LogWarning($"Invalid settings file {name}.json; using defaults: {ex.Message}");
            Value = fallback;
        }
    }

    public T Value { get; }
}

/// <summary>Serialized colour: the archived JSON stores plain R/G/B/A fields.</summary>
public struct SColor
{
    public float R { get; set; }
    public float G { get; set; }
    public float B { get; set; }
    public float A { get; set; }

    public Color ToUnityColor() => new(R, G, B, A);
}

public static class SColorExtensions
{
    public static SColor ToSColor(this Color color) => new() { R = color.r, G = color.g, B = color.b, A = color.a };
}
