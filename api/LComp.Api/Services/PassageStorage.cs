using System.Text.Encodings.Web;
using System.Text.Json;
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

    /// <summary>Every passage with a recording.</summary>
    IEnumerable<Guid> ListAll();

    /// <summary>Passages that have a recording but no file with this suffix yet, e.g. ListMissing(PassageFiles.Mp3).</summary>
    IEnumerable<Guid> ListMissing(string suffix);

    /// <summary>Writes {id}.json (PLAN.md "Storage format"), replacing it whole.</summary>
    Task SavePassageAsync(PassageDocument passage, CancellationToken ct);

    Task<PassageDocument?> ReadPassageAsync(Guid passageId, CancellationToken ct);

    /// <summary>Read, change, and save {id}.json as one step, so concurrent requests can't overwrite each other.</summary>
    Task<PassageDocument> UpdatePassageAsync(Guid passageId, Func<PassageDocument, Task> change, CancellationToken ct);
}

public static class PassageFiles
{
    public const string Webm = ".webm";
    public const string Upload = ".upload.json";
    public const string Mp3 = ".mp3";
    /// <summary>Written instead of the MP3 when ffmpeg fails; holds the error.</summary>
    public const string Mp3Error = ".mp3.error.txt";
    /// <summary>The passage working copy: paragraphs, translations, analysis, questions.</summary>
    public const string Passage = ".json";
    public const string PassageError = ".json.error.txt";
}

public sealed class FilePassageStorage : IPassageStorage
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = true,
        // Keep Cyrillic and quotes readable in the file instead of \uXXXX escapes.
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    /// <summary>The passage file uses the snake_case names shown in PLAN.md.</summary>
    public static readonly JsonSerializerOptions PassageJson = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
        WriteIndented = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    private readonly string _root;

    // One writer at a time across passages: simple, and updates are rare and quick.
    // Callers make model calls before updating, not inside the change.
    private readonly SemaphoreSlim _passageLock = new(1, 1);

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

    public IEnumerable<Guid> ListAll() =>
        Directory.EnumerateFiles(_root, "*" + PassageFiles.Webm)
            .Select(f => Guid.TryParse(Path.GetFileNameWithoutExtension(f), out var id) ? id : Guid.Empty)
            .Where(id => id != Guid.Empty);

    public IEnumerable<Guid> ListMissing(string suffix)
    {
        foreach (var webm in Directory.EnumerateFiles(_root, "*" + PassageFiles.Webm))
        {
            if (Guid.TryParse(Path.GetFileNameWithoutExtension(webm), out var id) && !File.Exists(FilePath(id, suffix)))
            {
                yield return id;
            }
        }
    }

    public async Task<PassageDocument?> ReadPassageAsync(Guid passageId, CancellationToken ct)
    {
        var path = FilePath(passageId, PassageFiles.Passage);
        if (!File.Exists(path)) return null;
        await using var file = File.OpenRead(path);
        return await JsonSerializer.DeserializeAsync<PassageDocument>(file, PassageJson, ct);
    }

    public async Task<PassageDocument> UpdatePassageAsync(Guid passageId, Func<PassageDocument, Task> change, CancellationToken ct)
    {
        await _passageLock.WaitAsync(ct);
        try
        {
            var passage = await ReadPassageAsync(passageId, ct)
                ?? throw new FileNotFoundException($"{passageId:D}{PassageFiles.Passage} doesn't exist yet.");
            await change(passage);
            await SavePassageAsync(passage, ct);
            return passage;
        }
        finally
        {
            _passageLock.Release();
        }
    }

    public async Task SavePassageAsync(PassageDocument passage, CancellationToken ct)
    {
        var path = FilePath(passage.PassageId, PassageFiles.Passage);
        var partial = path + ".part";
        await using (var file = new FileStream(partial, FileMode.Create, FileAccess.Write, FileShare.None, 4096, useAsync: true))
        {
            await JsonSerializer.SerializeAsync(file, passage, PassageJson, ct);
        }
        File.Move(partial, path, overwrite: true);
    }
}
