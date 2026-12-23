using System;
using System.Linq;
using System.Threading.Tasks;
using FastSTRM.IntroOutro;
using FastSTRM.Web;
using Jellyfin.Database.Implementations.Enums;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Entities.Movies;
using MediaBrowser.Controller.Entities.TV;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.MediaSegments;
using MediaBrowser.Model.Configuration;
using MediaBrowser.Model.MediaSegments;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace FastSTRM.Api;

[ApiController]
[Route("FastStrm/Web")]
[Authorize]
public class WebCardController : ControllerBase
{
    private const string UserIdClaimType = "Jellyfin-UserId";

    private static readonly MediaSegmentType[] IntroOutroSegmentTypes =
    [
        MediaSegmentType.Intro,
        MediaSegmentType.Recap,
        MediaSegmentType.Preview,
        MediaSegmentType.Commercial,
        MediaSegmentType.Outro
    ];

    private readonly ILibraryManager _libraryManager;
    private readonly IMediaSegmentManager _segmentManager;

    public WebCardController(ILibraryManager libraryManager, IMediaSegmentManager segmentManager)
    {
        _libraryManager = libraryManager;
        _segmentManager = segmentManager;
    }

    [HttpGet("introOutroCard.js")]
    [AllowAnonymous]
    public ContentResult GetIntroOutroCardScript()
    {
        Response.Headers["Cache-Control"] = "no-cache, no-store, must-revalidate";
        return Content(WebDetailCardAssets.ScriptContent, "text/javascript; charset=utf-8");
    }

    [HttpGet("embyLaunchPotplayer.js")]
    [AllowAnonymous]
    public ContentResult GetExternalPlayersScript()
    {
        Response.Headers["Cache-Control"] = "no-cache, no-store, must-revalidate";
        return Content(WebDetailCardAssets.ExternalPlayersScriptContent, "text/javascript; charset=utf-8");
    }

    [HttpGet("seriesProbeCard.js")]
    [AllowAnonymous]
    public ContentResult GetSeriesProbeCardScript()
    {
        Response.Headers["Cache-Control"] = "no-cache, no-store, must-revalidate";
        return Content(WebDetailCardAssets.SeriesProbeScriptContent, "text/javascript; charset=utf-8");
    }

    [HttpGet("segments/{itemId:guid}")]
    public async Task<ActionResult> GetIntroOutroSegments(Guid itemId)
    {
        var userId = Guid.TryParse(User.FindFirst(UserIdClaimType)?.Value, out var parsedUserId)
            ? parsedUserId
            : Guid.Empty;
        if (userId == Guid.Empty)
        {
            return Forbid();
        }

        var item = _libraryManager.GetItemById<BaseItem>(itemId, userId);
        if (item is null)
        {
            return NotFound();
        }

        if (item is not (Movie or Episode))
        {
            return Ok(Array.Empty<MediaSegmentDto>());
        }

        var disabledProviders = _segmentManager
            .GetSupportedProviders(item)
            .Select(provider => provider.Name)
            .Where(name => !string.Equals(
                name,
                IntroOutroSegmentProvider.ProviderName,
                StringComparison.OrdinalIgnoreCase))
            .ToArray();

        var libraryOptions = new LibraryOptions
        {
            DisabledMediaSegmentProviders = disabledProviders,
            MediaSegmentProviderOrder = [IntroOutroSegmentProvider.ProviderName]
        };

        var segments = await _segmentManager.GetSegmentsAsync(
                item,
                IntroOutroSegmentTypes,
                libraryOptions)
            .ConfigureAwait(false);

        Response.Headers["Cache-Control"] = "no-store";
        return Ok(segments.ToArray());
    }
}
