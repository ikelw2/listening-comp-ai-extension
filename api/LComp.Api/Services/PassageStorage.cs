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

    public async Task SaveUploadAsync(Guid passageId, Stream audio, CaptureUploadRecord record, CancellationToken ct)
    {
        var id = passageId.ToString("D");
        var audioPath = Path.Combine(_root, $"{id}.webm");
        var recordPath = Path.Combine(_root, $"{id}.upload.json");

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
}
