using System.Buffers.Binary;
using System.Diagnostics;
using OggVorbisEncoder;

namespace Jatotrainer.Core.Audio;

internal static class VorbisExport
{
    public static async Task EncodeAsync(string ffmpeg, string source, string destination, CancellationToken ct)
    {
        var settings = new ProcessStartInfo(ffmpeg)
        {
            UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true,
            RedirectStandardError = true
        };
        foreach (var arg in new[] { "-nostdin", "-v", "error", "-i", source, "-map", "0:a:0",
            "-vn", "-ac", "2", "-ar", "44100", "-f", "s16le", "pipe:1" })
            settings.ArgumentList.Add(arg);
        using var process = Process.Start(settings) ?? throw new IOException("Cannot start FFmpeg.");
        var errors = process.StandardError.ReadToEndAsync(ct);
        try
        {
            using var output = File.Create(destination);
            var info = VorbisInfo.InitVariableBitRate(2, 44100, 0.4f);
            var stream = new OggStream(Random.Shared.Next());
            void FlushPages(bool force)
            {
                while (stream.PageOut(out var page, force))
                {
                    output.Write(page.Header);
                    output.Write(page.Body);
                }
            }
            stream.PacketIn(HeaderPacketBuilder.BuildInfoPacket(info));
            stream.PacketIn(HeaderPacketBuilder.BuildCommentsPacket(new Comments()));
            stream.PacketIn(HeaderPacketBuilder.BuildBooksPacket(info));
            FlushPages(true);

            var state = ProcessingState.Create(info);
            const int frames = 4096;
            var bytes = new byte[frames * 4];
            float[][] channels = [new float[frames], new float[frames]];
            // Version 1.2.2 consumes half a long block as encoder preroll.
            state.WriteData(channels, 1024, 0);
            long total = 0;
            while (true)
            {
                int count = await process.StandardOutput.BaseStream.ReadAtLeastAsync(bytes, bytes.Length, false, ct);
                if (count % 4 != 0) throw new IOException("Incomplete stereo audio frame.");
                for (int i = 0; i < count / 4; i++)
                {
                    channels[0][i] = BinaryPrimitives.ReadInt16LittleEndian(bytes.AsSpan(i * 4)) / 32768f;
                    channels[1][i] = BinaryPrimitives.ReadInt16LittleEndian(bytes.AsSpan(i * 4 + 2)) / 32768f;
                }
                total += count / 4;
                if (count > 0) state.WriteData(channels, count / 4, 0);
                if (count < bytes.Length) state.WriteEndOfStream();
                while (state.PacketOut(out var packet))
                {
                    stream.PacketIn(packet);
                    FlushPages(false);
                }
                if (count < bytes.Length) break;
            }
            FlushPages(true);
            await process.WaitForExitAsync(ct);
            var message = await errors;
            if (process.ExitCode != 0 || total == 0 || !stream.Finished)
                throw new IOException("Could not encode OGG. " + message.Trim());
        }
        finally
        {
            if (!process.HasExited) process.Kill();
        }
    }
}
