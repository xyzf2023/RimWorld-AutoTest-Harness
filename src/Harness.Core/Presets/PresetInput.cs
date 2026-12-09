using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.Json.Serialization.Metadata;
using RimWorldAutoTestHarness.Presets.Data;
using RimWorldAutoTestHarness.Runtime;

namespace RimWorldAutoTestHarness.Presets;

internal static class PresetInput
{
    private const int MaxBytes = 1024 * 1024;
    private const int MaxPawns = 100;
    private const int MaxMechs = 100;
    private const int MaxSupplyEntries = 512;
    private const int MaxSupplyUnits = 100_000;
    private static readonly JsonSerializerOptions SerializerOptions = new()
    {
        IncludeFields = true,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        TypeInfoResolver = new DefaultJsonTypeInfoResolver
        {
            Modifiers =
            {
                typeInfo =>
                {
                    for (int i = typeInfo.Properties.Count - 1; i >= 0; i--)
                    {
                        if (typeInfo.Properties[i].AttributeProvider is not FieldInfo)
                            typeInfo.Properties.RemoveAt(i);
                    }
                }
            }
        },
        Converters =
        {
            new NamedEnumConverter<PresetScenarioSource>(),
            new NamedEnumConverter<PresetIdeoMode>(),
            new NamedEnumConverter<PresetResearchMode>(),
            new NamedEnumConverter<MapElement>()
        }
    };

    internal static PresetRoot Load(string requestPath, HarnessRequest request)
    {
        string runDirectory = Path.GetDirectoryName(requestPath);
        if (!string.Equals(Path.TrimEndingDirectorySeparator(request.OutputDirectory), runDirectory, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("A Preset request must write to the directory containing TestRequest.json.");

        string path = Path.Combine(runDirectory, request.PresetFile);
        if ((File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0)
            throw new InvalidDataException(HarnessRequest.PresetSnapshotName + " must be a regular file in the run directory.");

        byte[] bytes;
        using (FileStream stream = File.OpenRead(path))
        {
            if (stream.Length == 0 || stream.Length > MaxBytes)
                throw new InvalidDataException(HarnessRequest.PresetSnapshotName + " must contain 1 to " + MaxBytes + " bytes.");
            bytes = new byte[(int)stream.Length];
            stream.ReadExactly(bytes);
            if (stream.ReadByte() != -1)
                throw new InvalidDataException(HarnessRequest.PresetSnapshotName + " changed during reading.");
        }

        string actualSha256 = Convert.ToHexString(SHA256.HashData(bytes));
        if (!string.Equals(actualSha256, request.PresetSha256, StringComparison.Ordinal))
            throw new InvalidDataException(HarnessRequest.PresetSnapshotName + " SHA-256 mismatch. Expected " +
                request.PresetSha256 + ", read " + actualSha256 + ".");

        // 哈希覆盖快照的原始字节，JSON 解析单独处理 UTF-8 BOM。
        ReadOnlyMemory<byte> json = bytes;
        if (bytes.AsSpan().StartsWith(new byte[] { 0xEF, 0xBB, 0xBF }))
            json = json.Slice(3);
        using JsonDocument document = JsonDocument.Parse(json, new JsonDocumentOptions { MaxDepth = 16 });
        if (document.RootElement.ValueKind != JsonValueKind.Object)
            throw new JsonException("The start preset must be a JSON object.");
        ValidateJson(document.RootElement, "$");
        var preset = document.RootElement.Deserialize<PresetRoot>(SerializerOptions);
        ValidateResourceCounts(preset);
        return preset;
    }

    private static void ValidateResourceCounts(PresetRoot preset)
    {
        if (preset.pawns.Count > MaxPawns)
            throw new InvalidDataException("pawns may contain at most " + MaxPawns + " entries.");
        if (preset.start.mechs.Any(mech => mech.count <= 0) || preset.start.mechs.Sum(mech => (long)mech.count) > MaxMechs)
            throw new InvalidDataException("start.mechs counts must be positive and total at most " + MaxMechs + ".");
        if (preset.supplies.items.Count > MaxSupplyEntries || preset.supplies.items.Any(item => item.count <= 0) ||
            preset.supplies.items.Sum(item => (long)item.count) > MaxSupplyUnits)
            throw new InvalidDataException("supplies.items may contain at most " + MaxSupplyEntries +
                " entries with positive counts totaling at most " + MaxSupplyUnits + ".");
    }

    private static void ValidateJson(JsonElement value, string path)
    {
        switch (value.ValueKind)
        {
            case JsonValueKind.Object:
                var names = new HashSet<string>(StringComparer.Ordinal);
                foreach (JsonProperty property in value.EnumerateObject())
                {
                    string childPath = path + "." + property.Name;
                    if (!names.Add(property.Name))
                        throw new JsonException("Duplicate preset field: " + childPath + ".");
                    ValidateJson(property.Value, childPath);
                }
                break;
            case JsonValueKind.Array:
                int index = 0;
                foreach (JsonElement item in value.EnumerateArray())
                    ValidateJson(item, path + "[" + index++ + "]");
                break;
            case JsonValueKind.Null:
                throw new JsonException("Preset fields and list entries cannot be null: " + path + ".");
            case JsonValueKind.Number when !value.TryGetSingle(out float number) || !float.IsFinite(number):
                throw new JsonException("Preset number is out of range: " + path + ".");
        }
    }

    private sealed class NamedEnumConverter<T> : JsonConverter<T> where T : struct, Enum
    {
        private static readonly HashSet<string> Names = new(Enum.GetNames<T>(), StringComparer.Ordinal);
        private static readonly bool IsFlags = typeof(T).IsDefined(typeof(FlagsAttribute), false);

        public override T Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
        {
            if (reader.TokenType != JsonTokenType.String)
                throw new JsonException("Expected named " + typeof(T).Name + " value.");

            string text = reader.GetString();
            string[] names = IsFlags ? text.Split(',', StringSplitOptions.TrimEntries) : new[] { text };
            var seen = new HashSet<string>(StringComparer.Ordinal);
            foreach (string name in names)
            {
                if (!Names.Contains(name) || !seen.Add(name) ||
                    (names.Length > 1 && EqualityComparer<T>.Default.Equals(Enum.Parse<T>(name), default)))
                    throw new JsonException("Invalid " + typeof(T).Name + " value: " + text + ".");
            }
            return Enum.Parse<T>(text);
        }

        public override void Write(Utf8JsonWriter writer, T value, JsonSerializerOptions options) =>
            writer.WriteStringValue(value.ToString());
    }
}
