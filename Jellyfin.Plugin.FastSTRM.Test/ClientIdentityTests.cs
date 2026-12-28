using System.Linq;
using FastSTRM.AccessControl;
using Microsoft.AspNetCore.Http;
using Xunit;

namespace FastSTRM.Test;

public class ClientIdentityTests
{
    [Fact]
    public void Collect_ReadsClientHeaderAuthorizationAndUserAgent()
    {
        var headers = new HeaderDictionary
        {
            ["X-Emby-Client"] = "Jellyfin Web",
            ["Authorization"] = "MediaBrowser Client=\"Infuse\", Token=\"secret-token\"",
            ["User-Agent"] = "Mozilla/5.0"
        };

        var clients = ClientIdentity.Collect(headers);

        Assert.Contains("Jellyfin Web", clients);
        Assert.Contains("Infuse", clients);
        Assert.Contains("Mozilla/5.0", clients);
        Assert.DoesNotContain("secret-token", clients);
    }

    [Fact]
    public void Collect_ReadsEscapedQuotesAndIgnoresMalformedHeaders()
    {
        var headers = new HeaderDictionary
        {
            ["X-Emby-Authorization"] = "MediaBrowser Client=\"My \\\"TV\\\"\", Token=\"secret\"",
            ["X-MediaBrowser-Authorization"] = "garbage without parameters",
            ["User-Agent"] = "   "
        };

        var clients = ClientIdentity.Collect(headers);

        Assert.Equal(new[] { "My \"TV\"" }, clients.ToArray());
    }

    [Fact]
    public void Collect_ReturnsEmptyWhenNoClientIdentityIsPresent()
    {
        var headers = new HeaderDictionary
        {
            ["Authorization"] = "MediaBrowser Token=\"secret-token\""
        };

        Assert.Empty(ClientIdentity.Collect(headers));
    }

    [Fact]
    public void PlaybackDescribeClient_ReadsAuthorizationClientWhenHeaderIsAbsent()
    {
        var headers = new HeaderDictionary
        {
            ["X-Emby-Authorization"] = "MediaBrowser Client=\"Jellyfin Web\", Token=\"secret-token\"",
            ["User-Agent"] = "Mozilla/5.0"
        };

        Assert.Equal("Jellyfin Web", FastSTRM.Playback.LiveTvDirectPlay.DescribeClient(headers));
    }
}
