using System.Runtime.InteropServices;
using NAudio.SoundFile;
using NAudio.Wave;
using Xunit;

namespace Avero.Tests;

public sealed class SoundFileReaderIntegrationTests
{
    [Fact]
    public void BundledLibsndfile_OpensAndDecodesWaveAudio()
    {
        var path = CreateWaveFixture();
        try
        {
            using var reader = new SoundFileReader(path);
            Assert.Equal(48_000, reader.WaveFormat.SampleRate);
            Assert.Equal(2, reader.WaveFormat.Channels);
            Assert.True(reader.TotalTime >= TimeSpan.FromMilliseconds(90));

            var decoded = new byte[4_096];
            Assert.True(reader.Read(decoded, 0, decoded.Length) > 0);
        }
        finally
        {
            TryDelete(path);
        }
    }

    [Theory]
    [InlineData(SoundFileMajorFormat.Aiff, ".aiff")]
    [InlineData(SoundFileMajorFormat.Flac, ".flac")]
    [InlineData(SoundFileMajorFormat.OggVorbis, ".ogg")]
    [InlineData(SoundFileMajorFormat.Opus, ".opus")]
    [InlineData(SoundFileMajorFormat.Mp3, ".mp3")]
    public void BundledLibsndfile_EncodesAndDecodesCompressedFormats(
        SoundFileMajorFormat format, string extension)
    {
        var sourcePath = CreateWaveFixture();
        var encodedPath = Path.Combine(Path.GetTempPath(), $"avero-playback-{Guid.NewGuid():N}{extension}");
        try
        {
            using (var source = new WaveFileReader(sourcePath))
                SoundFileWriter.CreateSoundFile(encodedPath, source, format, new SoundFileWriterOptions());

            using var reader = new SoundFileReader(encodedPath);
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
        var path = Path.Combine(Path.GetTempPath(), $"avero-playback-{Guid.NewGuid():N}.wav");
        var samples = Enumerable.Repeat(0.125f, 96_000).ToArray();
        var bytes = MemoryMarshal.AsBytes(samples.AsSpan()).ToArray();
        using (var writer = new WaveFileWriter(path, WaveFormat.CreateIeeeFloatWaveFormat(48_000, 2)))
            writer.Write(bytes, 0, bytes.Length);
        return path;
    }

    private static void TryDelete(string path)
    {
        try { File.Delete(path); } catch { }
    }
}
