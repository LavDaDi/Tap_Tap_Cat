using System;
using System.IO;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using NAudio.Wave;
using Whisper.net;
using Whisper.net.Ggml;

namespace TapTapCat;

internal sealed class AssistantVoice(string root)
{
    private string ModelPath => Path.Combine(root, "ggml-base.bin");
    internal bool IsReady => File.Exists(ModelPath);

    internal async Task PrepareAsync(CancellationToken cancellation)
    {
        if (IsReady)
            return;
        using var source = await WhisperGgmlDownloader.Default.GetGgmlModelAsync(GgmlType.Base, cancellationToken: cancellation);
        string temporary = ModelPath + ".tmp";
        try
        {
            await using (var output = File.Create(temporary))
                await source.CopyToAsync(output, cancellation);
            File.Move(temporary, ModelPath);
        }
        finally
        {
            if (File.Exists(temporary))
                File.Delete(temporary);
        }
    }

    internal async Task<string> RecordAsync(Func<bool> isHeld, Action recordingEnded, CancellationToken cancellation)
    {
        if (!IsReady)
            throw new InvalidOperationException("Сначала загрузи модель диктовки в подключениях.");
        using var input = new WaveIn { WaveFormat = new WaveFormat(16000, 16, 1), BufferMilliseconds = 40 };
        using var audio = new MemoryStream();
        using var wave = new WaveFileWriter(audio, input.WaveFormat);
        var stopped = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        input.DataAvailable += (_, e) => wave.Write(e.Buffer, 0, e.BytesRecorded);
        input.RecordingStopped += (_, e) =>
        {
            if (e.Exception is null)
                stopped.TrySetResult();
            else
                stopped.TrySetException(e.Exception);
        };
        input.StartRecording();
        try
        {
            var until = DateTimeOffset.UtcNow.AddMinutes(1);
            while (isHeld() && !stopped.Task.IsCompleted && DateTimeOffset.UtcNow < until)
                await Task.Delay(30, cancellation);
        }
        finally
        {
            input.StopRecording();
            await stopped.Task.WaitAsync(TimeSpan.FromSeconds(4));
        }
        wave.Dispose();
        byte[] bytes = audio.ToArray();
        recordingEnded();
        if (bytes.Length < 5000)
            return "";
        using var samples = new MemoryStream(bytes, writable: false);
        return await TranscribeAsync(samples, cancellation);
    }

    internal Task<string> TranscribeAsync(Stream samples, CancellationToken cancellation) =>
        Task.Run(async () =>
        {
            using var factory = WhisperFactory.FromPath(ModelPath);
            using var processor = factory.CreateBuilder().WithLanguage("auto").Build();
            var text = new StringBuilder();
            await foreach (var segment in processor.ProcessAsync(samples, cancellation))
                text.Append(segment.Text);
            return text.ToString();
        }, cancellation);
}
