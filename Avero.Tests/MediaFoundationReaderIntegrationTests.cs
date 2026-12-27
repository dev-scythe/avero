using System.Runtime.InteropServices;
using NAudio.MediaFoundation;
using NAudio.Wave;
using Xunit;

namespace Avero.Tests;

public sealed class MediaFoundationReaderIntegrationTests
{
    [Theory]
    [InlineData("aac", ".mp4")]
    [InlineData("wma", ".wma")]
    public void MediaFoundation_EncodesAndDecodesWindowsFormats(string codec, string extension)
    {
        var sourcePath = CreateWaveFixture();
        var encodedPath = Path.Combine(Path.GetTempPath(), $"avero-mf-{Guid.NewGuid():N}{extension}");
        try
        {
            var subtype = codec == "aac"
                ? AudioSubtypes.MFAudioFormat_AAC
                : AudioSubtypes.MFAudioFormat_WMAudioV8;
            var bitrates = MediaFoundationEncoder.GetEncodeBitrates(subtype, 48_000, 2);
            if (codec == "aac")
                Assert.NotEmpty(bitrates);
            else if (bitrates.Length == 0)
                return;

            using (var source = new WaveFileReader(sourcePath))
            {
                if (codec == "aac")
                    MediaFoundationEncoder.EncodeToAac(source, encodedPath, bitrates[0]);
                else
                    MediaFoundationEncoder.EncodeToWma(source, encodedPath, bitrates[0]);
            }

            using var reader = new MediaFoundationReader(encodedPath);
            Assert.True(reader.TotalTime >= TimeSpan.FromMilliseconds(90));
            var decoded = new byte[4_096];
            Assert.True(reader.Read(decoded, 0, decoded.Length) > 0);
        }
        finally
        {
            TryDelete(sourcePath);
            TryDelete(encodedPath);
        }
    }

    private static string CreateWaveFixture()
    {
        var path = Path.Combine(Path.GetTempPath(), $"avero-mf-{Guid.NewGuid():N}.wav");
        var samples = Enumerable.Repeat((short)4_096, 96_000).ToArray();
        var bytes = MemoryMarshal.AsBytes(samples.AsSpan()).ToArray();
        using (var writer = new WaveFileWriter(path, new WaveFormat(48_000, 16, 2)))
            writer.Write(bytes, 0, bytes.Length);
        return path;
    }

    private static void TryDelete(string path)
    {
        try { File.Delete(path); } catch { }
    }
}
