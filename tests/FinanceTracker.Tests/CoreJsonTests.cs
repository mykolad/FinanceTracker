using System.Reflection;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.Json.Serialization.Metadata;
using FinanceTracker.Categorization;
using FinanceTracker.Storage;

namespace FinanceTracker.Tests;

/// <summary>The JSON code made at build time has to do exactly what the one that .NET makes at run time did: what is stored and what
/// other PCs read stays the same.</summary>
public class CoreJsonTests
{
    public static IEnumerable<object[]> Types() => typeof(CoreJson).GetCustomAttributesData()
        .Where(a => a.AttributeType == typeof(JsonSerializableAttribute))
        .Select(a => new[] { a.ConstructorArguments[0].Value! });

    [Theory, MemberData(nameof(Types))]
    public void MissingValuesGetTheSameDefaults(Type type)
    {
        foreach (var options in new[] { Workspace.Json, ConfigJson.Options })
        {
            var atRunTime = new JsonSerializerOptions(options) { TypeInfoResolver = new DefaultJsonTypeInfoResolver() };
            foreach (var json in Sparse(type, atRunTime))
                Assert.Equal(Again(json, type, atRunTime, atRunTime), Again(json, type, options, atRunTime));
        }
    }

    /// <summary>Written by both ways, from what the run-time way reads.</summary>
    [Theory, MemberData(nameof(Types))]
    public void TheSameTextIsWritten(Type type)
    {
        foreach (var options in new[] { Workspace.Json, ConfigJson.Options })
        {
            var atRunTime = new JsonSerializerOptions(options) { TypeInfoResolver = new DefaultJsonTypeInfoResolver() };
            foreach (var json in Sparse(type, atRunTime))
                Assert.Equal(Again(json, type, atRunTime, atRunTime), Again(json, type, atRunTime, options));
        }
    }

    private static string Again(string json, Type type, JsonSerializerOptions read, JsonSerializerOptions write)
    {
        try
        {
            return JsonSerializer.Serialize(JsonSerializer.Deserialize(json, type, read), type, write);
        }
        catch (Exception e) when (e is JsonException or NullReferenceException or NotSupportedException)
        {
            return "can't be read";
        }
    }

    /// <summary>The least that can be read, then each of its values added one at a time, and something this version doesn't know.</summary>
    private static IEnumerable<string> Sparse(Type type, JsonSerializerOptions options)
    {
        if (options.GetTypeInfo(type) is not { Kind: JsonTypeInfoKind.Object } info)
            return [.. new[] { "null", "[]", "{}", "true", "1.5", "\"a\"", "[\"a\",null]", "[{}]", "[{\"amount\":-1.50}]", "{\"a\":\"b\"}", "{\"a\":[\"b\"]}", "{\"a\":{}}" }];
        var required = info.Properties.Where(p => p.IsRequired).Select(Sample).ToList();
        string Of(params IEnumerable<string> values) => "{" + string.Join(",", required.Concat(values).Distinct()) + "}";
        return [Of(), Of("\"later\":{\"b\":1}"), .. info.Properties.Where(p => !p.IsExtensionData).Select(p => Of(Sample(p))),
            Of(info.Properties.Where(p => !p.IsExtensionData).Select(Sample))];
    }

    private static string Sample(JsonPropertyInfo property)
    {
        var type = Nullable.GetUnderlyingType(property.PropertyType) ?? property.PropertyType;
        return $"\"{property.Name}\":" + (type == typeof(string) ? "\"a\"" : type == typeof(char) ? "\"|\"" : type == typeof(bool) ? "true" : type == typeof(DateOnly) ? "\"2026-01-31\""
            : type.IsEnum ? "1" : type.IsPrimitive || type == typeof(decimal) ? "3"
            : type.GetInterface(nameof(System.Collections.IDictionary)) is not null ? "{}" : type.IsAssignableTo(typeof(System.Collections.IEnumerable)) ? "[]" : "{}");
    }
}
