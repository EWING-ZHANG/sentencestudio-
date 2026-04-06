using System.Collections;
using System.Reflection;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace SentenceStudio.Services;

public static class StructuredJsonFallback
{
    public static bool RequiresJsonTextFallback(Exception exception, Type responseType)
    {
        if (responseType == typeof(string))
        {
            return false;
        }

        var details = exception.ToString();
        return details.Contains("invalid_json_schema", StringComparison.OrdinalIgnoreCase)
            || details.Contains("additionalProperties", StringComparison.OrdinalIgnoreCase)
            || details.Contains("text.format.schema", StringComparison.OrdinalIgnoreCase)
            || details.Contains("response_format", StringComparison.OrdinalIgnoreCase);
    }

    public static string BuildLooseJsonPrompt(string prompt, Type responseType)
    {
        var builder = new StringBuilder();
        if (!string.IsNullOrWhiteSpace(prompt))
        {
            builder.AppendLine(prompt.Trim());
            builder.AppendLine();
        }

        builder.AppendLine(CreateLooseJsonInstructions(responseType));
        return builder.ToString().Trim();
    }

    public static string CreateLooseJsonInstructions(Type responseType)
    {
        return string.Join(
            Environment.NewLine,
            [
                "Return only valid JSON.",
                "Do not use markdown fences.",
                "Do not add explanations before or after the JSON.",
                "Use null for missing optional values and empty arrays for missing list values.",
                "Match this JSON shape exactly:",
                BuildJsonShape(responseType)
            ]);
    }

    public static T DeserializeJsonPayload<T>(string responseText)
    {
        var result = (T?)DeserializeJsonPayload(responseText, typeof(T));
        if (result is null)
        {
            throw new InvalidOperationException($"Failed to deserialize JSON payload into {typeof(T).FullName}.");
        }

        return result;
    }

    public static object DeserializeJsonPayload(string responseText, Type responseType)
    {
        if (string.IsNullOrWhiteSpace(responseText))
        {
            throw new InvalidOperationException("AI returned an empty JSON payload.");
        }

        var json = ExtractJsonPayload(responseText, responseType);
        var result = JsonSerializer.Deserialize(json, responseType, new JsonSerializerOptions
        {
            PropertyNameCaseInsensitive = true,
            ReadCommentHandling = JsonCommentHandling.Skip,
            AllowTrailingCommas = true
        });

        return result
            ?? throw new InvalidOperationException($"Failed to deserialize JSON payload into {responseType.FullName}.");
    }

    private static string BuildJsonShape(Type responseType)
    {
        var shape = BuildJsonShapeNode(responseType, depth: 0);
        return JsonSerializer.Serialize(shape, new JsonSerializerOptions
        {
            WriteIndented = true
        });
    }

    private static object? BuildJsonShapeNode(Type type, int depth)
    {
        if (depth > 6)
        {
            return new Dictionary<string, object?>();
        }

        type = Nullable.GetUnderlyingType(type) ?? type;

        if (type == typeof(string) ||
            type == typeof(Guid) ||
            type == typeof(DateTime) ||
            type == typeof(DateTimeOffset) ||
            type == typeof(TimeSpan))
        {
            return "string";
        }

        if (type == typeof(bool))
        {
            return false;
        }

        if (type.IsEnum)
        {
            return Enum.GetNames(type).FirstOrDefault() ?? "Value";
        }

        if (IsNumericType(type))
        {
            return 0;
        }

        if (TryGetEnumerableElementType(type, out var elementType))
        {
            return new[] { BuildJsonShapeNode(elementType, depth + 1) };
        }

        if (typeof(IDictionary).IsAssignableFrom(type))
        {
            return new Dictionary<string, object?>();
        }

        var properties = type
            .GetProperties(BindingFlags.Public | BindingFlags.Instance)
            .Where(property =>
                property.CanRead &&
                property.GetIndexParameters().Length == 0 &&
                property.GetCustomAttribute<JsonIgnoreAttribute>() is null)
            .OrderBy(property => property.MetadataToken);

        var result = new Dictionary<string, object?>(StringComparer.Ordinal);
        foreach (var property in properties)
        {
            result[GetJsonPropertyName(property)] = BuildJsonShapeNode(property.PropertyType, depth + 1);
        }

        return result;
    }

    private static bool IsNumericType(Type type)
    {
        return type == typeof(byte) ||
               type == typeof(sbyte) ||
               type == typeof(short) ||
               type == typeof(ushort) ||
               type == typeof(int) ||
               type == typeof(uint) ||
               type == typeof(long) ||
               type == typeof(ulong) ||
               type == typeof(float) ||
               type == typeof(double) ||
               type == typeof(decimal);
    }

    private static bool TryGetEnumerableElementType(Type type, out Type elementType)
    {
        if (type == typeof(string))
        {
            elementType = typeof(object);
            return false;
        }

        if (type.IsArray)
        {
            elementType = type.GetElementType() ?? typeof(object);
            return true;
        }

        var enumerableType = type
            .GetInterfaces()
            .Concat([type])
            .FirstOrDefault(candidate =>
                candidate.IsGenericType &&
                candidate.GetGenericTypeDefinition() == typeof(IEnumerable<>));

        if (enumerableType is not null)
        {
            elementType = enumerableType.GetGenericArguments()[0];
            return true;
        }

        elementType = typeof(object);
        return false;
    }

    private static string GetJsonPropertyName(PropertyInfo property)
    {
        return property.GetCustomAttribute<JsonPropertyNameAttribute>()?.Name ?? property.Name;
    }

    private static string ExtractJsonPayload(string responseText, Type responseType)
    {
        var trimmed = responseText.Trim();
        if (trimmed.StartsWith("```", StringComparison.Ordinal))
        {
            var firstNewLine = trimmed.IndexOf('\n');
            if (firstNewLine >= 0)
            {
                trimmed = trimmed[(firstNewLine + 1)..];
            }

            var lastFence = trimmed.LastIndexOf("```", StringComparison.Ordinal);
            if (lastFence >= 0)
            {
                trimmed = trimmed[..lastFence];
            }

            trimmed = trimmed.Trim();
        }

        var expectsArray = TryGetEnumerableElementType(responseType, out _);
        var startCharacter = expectsArray ? '[' : '{';
        var endCharacter = expectsArray ? ']' : '}';

        var startIndex = trimmed.IndexOf(startCharacter);
        var endIndex = trimmed.LastIndexOf(endCharacter);

        if (startIndex < 0 || endIndex < startIndex)
        {
            startIndex = trimmed.IndexOf('{');
            endIndex = trimmed.LastIndexOf('}');
        }

        if (startIndex < 0 || endIndex < startIndex)
        {
            throw new InvalidOperationException("AI response did not contain a valid JSON payload.");
        }

        return trimmed[startIndex..(endIndex + 1)];
    }
}

