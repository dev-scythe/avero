using Xunit;
using Avero.Services;

namespace Avero.Tests;

public sealed class PlaybackDecoderPolicyTests
{
    [Theory]
    [InlineData(".opus")]
    [InlineData(".ogg")]
    [InlineData(".flac")]
    [InlineData(".mp3")]
    [InlineData(".wav")]
    [InlineData(".aiff")]
    public void BroadFormatSet_PrefersLibsndfile(string extension)
    {
        var decoders = PlaybackDecoderPolicy.GetPreferredDecoders(extension);

        Assert.Equal(PlaybackDecoderKind.Libsndfile, decoders[0]);
        Assert.Contains(PlaybackDecoderKind.MediaFoundation, decoders);
    }

    [Theory]
    [InlineData(".m4a")]
    [InlineData(".aac")]
    [InlineData(".wma")]
    [InlineData(".asf")]
    public void WindowsSpecificFormats_PreferMediaFoundation(string extension)
    {
        var decoders = PlaybackDecoderPolicy.GetPreferredDecoders(extension);

        Assert.Equal(PlaybackDecoderKind.MediaFoundation, decoders[0]);
        Assert.Equal(PlaybackDecoderKind.Libsndfile, decoders[1]);
    }

    [Theory]
    [InlineData(".OPUS")]
    [InlineData(" .FlAc ")]
    public void ExtensionMatching_IsCaseAndWhitespaceInsensitive(string extension)
    {
        var decoders = PlaybackDecoderPolicy.GetPreferredDecoders(extension);

        Assert.Equal(PlaybackDecoderKind.Libsndfile, decoders[0]);
    }

    [Fact]
    public void UnknownExtension_UsesBothDecodersWithoutFailingPolicyLookup()
    {
        var decoders = PlaybackDecoderPolicy.GetPreferredDecoders(".unknown");

        Assert.Equal(2, decoders.Count);
        Assert.Equal(PlaybackDecoderKind.Libsndfile, decoders[0]);
        Assert.Equal(PlaybackDecoderKind.MediaFoundation, decoders[1]);
    }
}
