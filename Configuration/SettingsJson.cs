using System.Drawing;
using System.IO;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.Json.Serialization.Metadata;

namespace VisionFlow.Configuration;

internal static class SettingsJson
{
    private static readonly JsonSerializerOptions Options = CreateOptions();

    private static JsonSerializerOptions CreateOptions()
    {
        var resolver = new DefaultJsonTypeInfoResolver();
        resolver.Modifiers.Add(ActionJsonConverter.Configure);
        resolver.Modifiers.Add(info =>
        {
            if (info.Type == typeof(Rectangle) || info.Type == typeof(Point))
                for (int i = info.Properties.Count - 1; i >= 0; i--)
                {
                    var field = info.Properties[i];
                    if (field.PropertyType != typeof(int) || field.Set == null) info.Properties.RemoveAt(i);
                    else field.IsRequired = true;
                }
        });
        return new()
        {
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
            TypeInfoResolver = resolver,
            Converters = { new JsonStringEnumConverter(allowIntegerValues: false) },
            WriteIndented = true,
            MaxDepth = 256,
            AllowDuplicateProperties = false,
            AllowOutOfOrderMetadataProperties = true,
            RespectNullableAnnotations = true,
            RespectRequiredConstructorParameters = true,
            UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow
        };
    }

    public static byte[] Serialize<T>(T settings) where T : class
    {
        SettingsValidator.Validate(settings);
        return JsonSerializer.SerializeToUtf8Bytes(settings, Options);
    }

    public static T Deserialize<T>(ReadOnlySpan<byte> data) where T : class
    {
        if (data.StartsWith(Encoding.UTF8.Preamble)) data = data[Encoding.UTF8.Preamble.Length..];
        _ = new UTF8Encoding(false, true).GetCharCount(data);
        var value = JsonSerializer.Deserialize<T>(data, Options) ?? throw new InvalidDataException("빈 설정입니다.");
        SettingsValidator.Validate(value);
        return value;
    }
}
