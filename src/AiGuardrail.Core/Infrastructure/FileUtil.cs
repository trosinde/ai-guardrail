using System.Text;

namespace AiGuardrail.Core.Infrastructure;

public static class FileUtil
{
    private static readonly UTF8Encoding Utf8NoBom = new(encoderShouldEmitUTF8Identifier: false);

    /// <summary>Writes to a temp file next to the target and moves it over the target atomically.</summary>
    public static void WriteAllTextAtomic(string path, string content)
    {
        WriteAllBytesAtomic(path, Utf8NoBom.GetBytes(content));
    }

    public static void WriteAllBytesAtomic(string path, byte[] content)
    {
        var dir = Path.GetDirectoryName(path)!;
        Directory.CreateDirectory(dir);
        var tmp = Path.Combine(dir, $".{Path.GetFileName(path)}.{Guid.NewGuid():N}.tmp");
        try
        {
            using (var fs = new FileStream(tmp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                fs.Write(content);
                fs.Flush(flushToDisk: true);
            }

            File.Move(tmp, path, overwrite: true);
        }
        finally
        {
            if (File.Exists(tmp))
            {
                File.Delete(tmp);
            }
        }
    }
}
