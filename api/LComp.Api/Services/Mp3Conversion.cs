using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.Threading.Channels;
using Microsoft.Extensions.Options;

namespace LComp.Api.Services;

/// <summary>Passage ids waiting for a background step. The upload endpoint adds to it; one service drains it.</summary>
public abstract class PassageQueue
{
    private readonly Channel<Guid> _channel = Channel.CreateUnbounded<Guid>(new UnboundedChannelOptions { SingleReader = true });

    public void Enqueue(Guid passageId) => _channel.Writer.TryWrite(passageId);

    public IAsyncEnumerable<Guid> ReadAllAsync(CancellationToken ct) => _channel.Reader.ReadAllAsync(ct);
}

public sealed class Mp3ConversionQueue : PassageQueue;

/// <summary>
/// PLAN.md Step 0.8: converts each uploaded {id}.webm to {id}.mp3 with ffmpeg,
/// keeping only the crop range when one was given. One file at a time.
/// </summary>
public sealed class Mp3ConversionService(
    Mp3ConversionQueue queue,
    IPassageStorage storage,
    IOptions<AudioOptions> options,
    ILogger<Mp3ConversionService> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        // Pick up uploads left unconverted by a previous run, including failed ones,
        // so restarting the API retries them (e.g. after installing ffmpeg).
        foreach (var id in storage.ListMissing(PassageFiles.Mp3))
        {
            queue.Enqueue(id);
        }

        await foreach (var id in queue.ReadAllAsync(stoppingToken))
        {
            try
            {
                await ConvertAsync(id, stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                logger.LogError(ex, "MP3 conversion failed for passage {PassageId}", id);
                await File.WriteAllTextAsync(storage.FilePath(id, PassageFiles.Mp3Error), ex.Message, CancellationToken.None);
            }
        }
    }

    private async Task ConvertAsync(Guid id, CancellationToken stoppingToken)
    {
        var webm = storage.FilePath(id, PassageFiles.Webm);
        var mp3 = storage.FilePath(id, PassageFiles.Mp3);
        var partial = mp3 + ".part";
        if (File.Exists(mp3) || !File.Exists(webm)) return;
        File.Delete(storage.FilePath(id, PassageFiles.Mp3Error));

        var record = await storage.ReadUploadAsync(id, stoppingToken);
        var o = options.Value;

        var args = new List<string> { "-hide_banner", "-nostdin", "-loglevel", "error", "-y" };
        if (record?.CropStartMs is int start && record.CropEndMs is int end)
        {
            // -ss before -i seeks the input; with re-encoding the cut is sample-accurate.
            args.AddRange(["-ss", Seconds(start), "-i", webm, "-t", Seconds(end - start)]);
        }
        else
        {
            args.AddRange(["-i", webm]);
        }
        args.AddRange(["-vn", "-c:a", "libmp3lame", "-b:a", o.Mp3Bitrate, "-f", "mp3", partial]);

        var started = Stopwatch.StartNew();
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(stoppingToken);
        timeout.CancelAfter(o.ConversionTimeout);
        int exitCode;
        string stderr;
        try
        {
            (exitCode, stderr) = await RunAsync(o.FfmpegPath, args, timeout.Token);
        }
        catch (OperationCanceledException) when (!stoppingToken.IsCancellationRequested)
        {
            File.Delete(partial);
            throw new TimeoutException($"ffmpeg took longer than {o.ConversionTimeout} and was stopped.");
        }
        if (exitCode != 0)
        {
            File.Delete(partial);
            throw new InvalidOperationException($"ffmpeg exited with code {exitCode}: {stderr.Trim()}");
        }

        // Write under a temporary name, then rename, so a half-written MP3 never looks finished.
        File.Move(partial, mp3, overwrite: true);
        logger.LogInformation(
            "Wrote {Mp3} ({Bytes} bytes, crop {CropStartMs}-{CropEndMs} ms) in {ElapsedMs} ms",
            Path.GetFileName(mp3), new FileInfo(mp3).Length, record?.CropStartMs, record?.CropEndMs, started.ElapsedMilliseconds);
    }

    internal static string Seconds(int ms) => (ms / 1000.0).ToString("0.###", CultureInfo.InvariantCulture);

    /// <summary>Runs ffmpeg (or any exe) and returns its exit code and error output. Also used by <see cref="Transcription"/>.</summary>
    internal static async Task<(int ExitCode, string Stderr)> RunAsync(string exe, IEnumerable<string> args, CancellationToken ct)
    {
        var psi = new ProcessStartInfo(exe)
        {
            RedirectStandardError = true,
            RedirectStandardOutput = true,
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        foreach (var a in args) psi.ArgumentList.Add(a);

        using var process = new Process { StartInfo = psi };
        try
        {
            process.Start();
        }
        catch (Win32Exception ex)
        {
            throw new InvalidOperationException(
                $"Couldn't start ffmpeg ('{exe}'). Install it (winget install ffmpeg) or set Audio:FfmpegPath, then restart the API. {ex.Message}", ex);
        }

        var stderr = process.StandardError.ReadToEndAsync(ct);
        var stdout = process.StandardOutput.ReadToEndAsync(ct);
        try
        {
            await process.WaitForExitAsync(ct);
        }
        catch (OperationCanceledException)
        {
            process.Kill(entireProcessTree: true);
            throw;
        }
        await stdout;
        return (process.ExitCode, await stderr);
    }
}
