using System.Text.Json;

namespace DesktopOrganizer.Infrastructure.Storage;

internal static class ProfileFile
{
    internal const int SettingsBytes = 64 * 1024, DocumentBytes = 64 * 1024 * 1024;
    internal const int MaxGroups = 4096, MaxItems = 100000;
    internal static readonly JsonSerializerOptions Options = new() { AllowDuplicateProperties = false, MaxDepth = 16 };

    // Bound actual bytes, even when the file grows after it was opened.
    internal static byte[] Read(Stream source, int limit, bool groups = false)
    {
        var length = source.Length;
        if (length > limit) throw new InvalidDataException("Profile byte quota exceeded.");
        var data = new byte[checked((int)length)];
        source.ReadExactly(data);
        if (source.ReadByte() != -1) throw new IOException("Profile changed during read.");
        var span = data.AsSpan();
        if (span.StartsWith("\uFEFF"u8)) data = span[3..].ToArray();
        try { Validate(data, groups, limit); }
        catch (JsonException error) { throw new JsonException("Invalid profile document.", error); }
        return data;
    }

    private static void Validate(byte[] data, bool groups, int limit)
    {
        var reader = new Utf8JsonReader(data, new JsonReaderOptions { MaxDepth = 16 });
        Span<int> counts = stackalloc int[16];
        Span<bool> arrays = stackalloc bool[16];
        var items = 0;
        var inIcons = false;
        var tokens = 0;
        while (reader.Read())
        {
            var depth = reader.CurrentDepth;
            var kind = reader.TokenType;
            if (++tokens > 4_000_000 || reader.ValueSpan.Length > 6 * 32768)
                throw new InvalidDataException("Profile token quota exceeded.");
            if (groups && depth == 2 && kind == JsonTokenType.PropertyName) inIcons = reader.ValueTextEquals("Icons"u8);
            if (kind is JsonTokenType.EndObject or JsonTokenType.EndArray) continue;
            if (depth > 0 && arrays[depth - 1])
            {
                if (++counts[depth - 1] > (groups && depth == 1 ? MaxGroups : MaxItems) ||
                    (groups && depth == 3 && (inIcons ? ++items > MaxItems : counts[depth - 1] > 32)))
                    throw new InvalidDataException("Profile array quota exceeded.");
            }
            if (kind is JsonTokenType.StartArray or JsonTokenType.StartObject)
            {
                arrays[depth] = kind == JsonTokenType.StartArray;
                counts[depth] = 0;
            }
            if (kind == JsonTokenType.PropertyName && reader.ValueTextEquals("Version"u8) &&
                (groups || limit == SettingsBytes)) throw new InvalidDataException("Unsupported profile version.");
        }
    }

    internal static void Write(string path, Action<Stream> serialize, int limit, bool backup = false)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
        var temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        var created = false;
        try
        {
            using (var stream = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                created = true;
                serialize(stream);
                if (stream.Length > limit) throw new InvalidDataException("Profile byte quota exceeded.");
                stream.Flush(true);
            }
            for (var attempt = 0; ; attempt++)
            {
                try
                {
                    if (backup && File.Exists(path)) File.Replace(temp, path, path + ".previous");
                    else File.Move(temp, path, overwrite: !backup);
                    return;
                }
                catch (IOException error) when (Thread.CurrentThread.IsThreadPoolThread && attempt < 2 &&
                    (error.HResult & 0xFFFF) is 32 or 33) { Thread.Sleep(15 << attempt); }
            }
        }
        catch
        {
            if (created)
            {
                try { File.Delete(temp); }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException) { /* Preserve primary failure. */ }
            }
            throw;
        }
    }
}
