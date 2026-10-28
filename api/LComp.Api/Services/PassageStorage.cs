using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Unicode;
using LComp.Api.Models;
using Microsoft.Extensions.Options;

namespace LComp.Api.Services;

public interface IPassageStorage
{
    /// <summary>Saves {id}.webm and {id}.upload.json for a new passage.</summary>
    Task SaveUploadAsync(Guid passageId, Stream audio, CaptureUploadRecord record, CancellationToken ct);

    Task<CaptureUploadRecord?> ReadUploadAsync(Guid passageId, CancellationToken ct);

    /// <summary>Full path of one of the passage's files, e.g. FilePath(id, ".mp3").</summary>
    string FilePath(Guid passageId, string suffix);

    /// <summary>Passages that have a recording but no MP3 yet.</summary>
    IEnumerable<Guid> ListWithoutMp3();
}

public static class PassageFiles
{
    public const string Webm = ".webm";
    public const string Upload = ".upload.json";
    public const string Mp3 = ".mp3";
    /// <summary>Written instead of the MP3 when ffmpeg fails; holds the error.</summary>
    public const string Mp3Error = ".mp3.error.txt";
}

public sealed class FilePassageStorage : IPassageStorage
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = true,
        // Keep Cyrillic readable in the file instead of \uXXXX escapes.
        Encoder = JavaScriptEncoder.Create(UnicodeRanges.All),
    };

    private readonly string _root;

    public FilePassageStorage(IOptions<StorageOptions> options, IHostEnvironment env)
    {
        _root = Path.GetFullPath(options.Value.Root, env.ContentRootPath);
        Directory.CreateDirectory(_root);
    }

    public string FilePath(Guid passageId, string suffix) => Path.Combine(_root, $"{passageId:D}{suffix}");

    public async Task SaveUploadAsync(Guid passageId, Stream audio, CaptureUploadRecord record, CancellationToken ct)
    {
        var audioPath = FilePath(passageId, PassageFiles.Webm);
        var recordPath = FilePath(passageId, PassageFiles.Upload);

        try
        {
            await using (var file = new FileStream(audioPath, FileMode.CreateNew, FileAccess.Write, FileShare.None, 81920, useAsync: true))
            {
                await audio.CopyToAsync(file, ct);
            }

            await using (var file = new FileStream(recordPath, FileMode.CreateNew, FileAccess.Write, FileShare.None, 4096, useAsync: true))
            {
                await JsonSerializer.SerializeAsync(file, record, JsonOptions, ct);
            }
        }
        catch
        {
            // Don't leave half a passage behind.
            File.Delete(audioPath);
            File.Delete(recordPath);
            throw;
        }
    }

    public async Task<CaptureUploadRecord?> ReadUploadAsync(Guid passageId, CancellationToken ct)
    {
        var path = FilePath(passageId, PassageFiles.Upload);
        if (!File.Exists(path)) return null;
        await using var file = File.OpenRead(path);
        return await JsonSerializer.DeserializeAsync<CaptureUploadRecord>(file, JsonOptions, ct);
    }

    public IEnumerable<Guid> ListWithoutMp3()
    {
        foreach (var webm in Directory.EnumerateFiles(_root, "*" + PassageFiles.Webm))
        {
            if (Guid.TryParse(Path.GetFileNameWithoutExtension(webm), out var id) && !File.Exists(FilePath(id, PassageFiles.Mp3)))
            {
                yield return id;
            }
        }
    }
}
