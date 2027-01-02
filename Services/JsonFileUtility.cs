using System.Text;
using System.Text.Json;

namespace AIUsageMonitor.Services;

public static class JsonFileUtility
{
    private static readonly Encoding Utf8 = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false);

#if MACCATALYST
    private static System.Text.Json.Serialization.Metadata.JsonTypeInfo<T> Metadata<T>(JsonSerializerOptions? options)
    {
        var context = options == null ? MacStorageJson.Default : new MacStorageJson(new JsonSerializerOptions(options));
        return context.GetTypeInfo(typeof(T)) as System.Text.Json.Serialization.Metadata.JsonTypeInfo<T>
            ?? throw new NotSupportedException($"Missing JSON metadata for {typeof(T)}");
    }

    public static T? Deserialize<T>(string json, JsonSerializerOptions? options = null) =>
        JsonSerializer.Deserialize(json, Metadata<T>(options));

    public static string Serialize<T>(T value, JsonSerializerOptions? options = null) =>
        JsonSerializer.Serialize(value, Metadata<T>(options));
#else
    public static T? Deserialize<T>(string json, JsonSerializerOptions? options = null) =>
        JsonSerializer.Deserialize<T>(json, options);

    public static string Serialize<T>(T value, JsonSerializerOptions? options = null) =>
        JsonSerializer.Serialize(value, options);
#endif

    public static Task<string> ReadTextAsync(string path) => File.ReadAllTextAsync(path, Utf8);

    public static string ReadText(string path) => File.ReadAllText(path, Utf8);

    public static async Task<T?> ReadAsync<T>(string path, JsonSerializerOptions? options = null)
    {
        var json = await ReadTextAsync(path);
        return Deserialize<T>(json, options);
    }

    public static async Task WriteAsync<T>(string path, T value, JsonSerializerOptions? options = null,
        Action<string, string>? verify = null, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        StorageLocation.RequireActiveStore();
        var json = Serialize(value, options);
        var temporaryPath = $"{path}.{Guid.NewGuid():N}.tmp";
        try
        {
            await File.WriteAllTextAsync(temporaryPath, json, Utf8, cancellationToken);
            verify?.Invoke(temporaryPath, json);
            StorageLocation.RequireActiveStore();
            // The move commits the write. Never report cancellation after it succeeds.
            cancellationToken.ThrowIfCancellationRequested();
            File.Move(temporaryPath, path, overwrite: true);
        }
        finally
        {
            if (File.Exists(temporaryPath))
                File.Delete(temporaryPath);
        }
    }

    public static T? Read<T>(string path, JsonSerializerOptions? options = null) =>
        Deserialize<T>(ReadText(path), options);

    public static void Write<T>(string path, T value, JsonSerializerOptions? options = null)
    {
        StorageLocation.RequireActiveStore();
        var temporary = $"{path}.{Guid.NewGuid():N}.tmp";
        try
        {
            File.WriteAllText(temporary, Serialize(value, options), Utf8);
            File.Move(temporary, path, overwrite: true);
        }
        finally { File.Delete(temporary); }
    }
}
