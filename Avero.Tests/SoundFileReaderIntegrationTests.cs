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
        var path = Path.Combine(Path.GetTempPath(), $"avero-playback-{Guid.NewGuid():N}.wav");
        try
        {
            var samples = Enumerable.Repeat(0.125f, 9_600).ToArray();
            var bytes = MemoryMarshal.AsBytes(samples.AsSpan()).ToArray();

            using (var writer = new WaveFileWriter(path, WaveFormat.CreateIeeeFloatWaveFormat(48_000, 2)))
                writer.Write(bytes, 0, bytes.Length);

            using var reader = new SoundFileReader(path);
            Assert.Equal(48_000, reader.WaveFormat.SampleRate);
            Assert.Equal(2, reader.WaveFormat.Channels);
            Assert.True(reader.TotalTime >= TimeSpan.FromMilliseconds(90));

            var decoded = new byte[4_096];
            Assert.True(reader.Read(decoded, 0, decoded.Length) > 0);
        }
        finally
        {
            try { File.Delete(path); } catch { }
        }
    }
}
