using System.Text.Json;
using Mixr.Core;

namespace Mixr.Windows;

internal sealed class JsonFile<T>(string path, T empty)
{
    public T Read()
    {
        try
        {
            return JsonSerializer.Deserialize<T>(File.ReadAllText(path), Wire.Options) ?? empty;
        }
        catch (Exception e) when (e is FileNotFoundException or DirectoryNotFoundException)
        {
            return empty;
        }
        catch (JsonException e)
        {
            Log.Write($"{path} could not be read and was set aside: {e.Message}");
            File.Move(path, path + ".bad", overwrite: true);
            return empty;
        }
    }

    public void Write(T value)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var temporary = path + ".new";
        using (var file = File.Create(temporary))
        {
            JsonSerializer.Serialize(file, value, Wire.Options);
            file.Flush(flushToDisk: true);
        }

        File.Move(temporary, path, overwrite: true);
    }
}
