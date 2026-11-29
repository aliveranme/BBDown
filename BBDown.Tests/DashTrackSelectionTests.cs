using BBDown.Core.Entity;
using static BBDown.Core.Entity.Entity;

namespace BBDown.Tests;

public class DashTrackSelectionTests
{
    [Fact]
    public void ResolveUsesTheSameTracksAfterOrderAndMediaUrlsChange()
    {
        var initial = new ParsedResult
        {
            VideoTracks = [VideoTrack("AVC", 2000, "initial"), VideoTrack("HEVC", 1500, "initial")],
            AudioTracks = [AudioTrack("30280", 192, "initial"), AudioTrack("30232", 128, "initial")]
        };
        var selection = new DashTrackSelection(initial, videoIndex: 1, audioIndex: 1);
        var retried = new ParsedResult
        {
            VideoTracks = [VideoTrack("HEVC", 1800, "retry"), VideoTrack("AVC", 2000, "retry"), VideoTrack("HEVC", 1500, "retry")],
            AudioTracks = [AudioTrack("30232", 128, "retry"), AudioTrack("30280", 192, "retry")]
        };
        retried.VideoTracks[2].dur++;
        retried.AudioTracks[0].dur++;

        var (videoIndex, audioIndex) = selection.Resolve(retried);

        Assert.Equal("https://media.example/retry/hevc-1500.m4s", retried.VideoTracks[videoIndex].baseUrl);
        Assert.Equal("https://media.example/retry/30232.m4s", retried.AudioTracks[audioIndex].baseUrl);
        Assert.Equal(1, selection.DubbingAudioIndex);
    }

    [Fact]
    public void ResolveAllowsBandwidthChangesForUnambiguousTracks()
    {
        var initial = new ParsedResult
        {
            VideoTracks = [VideoTrack("HEVC", 1500, "initial")],
            AudioTracks = [AudioTrack("30232", 128, "initial")]
        };
        var selection = new DashTrackSelection(initial, videoIndex: 0, audioIndex: 0);
        var retried = new ParsedResult
        {
            VideoTracks = [VideoTrack("AVC", 1800, "retry"), VideoTrack("HEVC", 1600, "retry")],
            AudioTracks = [AudioTrack("30280", 192, "retry"), AudioTrack("30232", 130, "retry")]
        };

        Assert.Equal((1, 1), selection.Resolve(retried));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void ResolveDoesNotGuessBetweenBitrateVariants(bool initiallyAmbiguous)
    {
        var initial = new ParsedResult { VideoTracks = [VideoTrack("HEVC", 1500, "initial")] };
        var retried = new ParsedResult { VideoTracks = [VideoTrack("HEVC", 1800, "retry")] };
        var ambiguousTracks = initiallyAmbiguous ? initial.VideoTracks : retried.VideoTracks;
        ambiguousTracks.Add(VideoTrack("HEVC", 2000, "other"));
        var selection = new DashTrackSelection(initial, videoIndex: 0, audioIndex: 0);

        var exception = Assert.Throws<InvalidOperationException>(() => selection.Resolve(retried));

        Assert.Contains("视频流", exception.Message);
    }

    [Theory]
    [InlineData(true, "视频流")]
    [InlineData(false, "音频流")]
    public void ResolveDoesNotSubstituteWhenASelectedTrackDisappears(bool removeVideo, string missingTrack)
    {
        var selectedVideo = VideoTrack("HEVC", 1500, "initial");
        var selectedAudio = AudioTrack("30232", 128, "initial");
        var initial = new ParsedResult { VideoTracks = [selectedVideo], AudioTracks = [selectedAudio] };
        var selection = new DashTrackSelection(initial, videoIndex: 0, audioIndex: 0);
        var retried = new ParsedResult
        {
            VideoTracks = [removeVideo ? VideoTrack("AVC", 1500, "retry") : selectedVideo],
            AudioTracks = [removeVideo ? selectedAudio : AudioTrack("30280", 192, "retry")]
        };

        var exception = Assert.Throws<InvalidOperationException>(() => selection.Resolve(retried));

        Assert.Contains(missingTrack, exception.Message);
    }

    [Fact]
    public void ResolveSupportsAnAudioOnlySelection()
    {
        var audio = AudioTrack("30232", 128, "initial");
        var selection = new DashTrackSelection(new ParsedResult { AudioTracks = [audio] }, videoIndex: 0, audioIndex: 0);
        var retried = new ParsedResult
        {
            AudioTracks = [AudioTrack("30280", 192, "retry"), AudioTrack("30232", 128, "retry")]
        };

        Assert.Equal((0, 1), selection.Resolve(retried));
    }

    private static Video VideoTrack(string codec, long bandwidth, string attempt) => new()
    {
        id = "80",
        dfn = "1080P 高清",
        codecs = codec,
        res = "1920x1080",
        fps = "30",
        bandwidth = bandwidth,
        dur = 100,
        baseUrl = $"https://media.example/{attempt}/{codec.ToLowerInvariant()}-{bandwidth}.m4s"
    };

    private static Audio AudioTrack(string id, long bandwidth, string attempt) => new()
    {
        id = id,
        dfn = id,
        codecs = "M4A",
        bandwidth = bandwidth,
        dur = 100,
        baseUrl = $"https://media.example/{attempt}/{id}.m4s"
    };
}
