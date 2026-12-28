using System;
using System.Collections.Generic;
using System.Linq;
using FastSTRM.Common;
using FastSTRM.Configuration;
using FastSTRM.IntroOutro;
using FastSTRM.Playback;
using FastSTRM.Probing;
using Jellyfin.Data;
using Jellyfin.Database.Implementations.Entities;
using Jellyfin.Database.Implementations.Enums;
using MediaBrowser.Controller.Library;
using MediaBrowser.Model.Entities;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace FastSTRM.Api;

[ApiController]
[Route("FastStrm")]
[Authorize(Policy = "RequiresElevation")]
public class FastStrmController : ControllerBase
{
    private readonly ProbeService _probeService;
    private readonly PlaybackPolicyResolver _policyResolver;
    private readonly IUserManager _userManager;
    private readonly ILibraryManager _libraryManager;
    private readonly IIntroOutroCleanupService _introOutroCleanupService;

    public FastStrmController(
        ProbeService probeService,
        PlaybackPolicyResolver policyResolver,
        IUserManager userManager,
        ILibraryManager libraryManager,
        IIntroOutroCleanupService introOutroCleanupService)
    {
        _probeService = probeService;
        _policyResolver = policyResolver;
        _userManager = userManager;
        _libraryManager = libraryManager;
        _introOutroCleanupService = introOutroCleanupService;
    }

    [HttpGet("Summary")]
    public ActionResult GetSummary([FromQuery] bool refresh = false)
    {
        var (total, probed, unprobed, sizeMissing) = _probeService.GetSummary(refresh);

        var global = _policyResolver.GlobalPolicy;
        var configuration = Plugin.Instance?.Configuration ?? new PluginConfiguration();

        return Ok(new
        {
            Total = total,
            Probed = probed,
            Unprobed = unprobed,
            SizeMissing = sizeMissing,
            SkipProbeForUnprobedStrm = global.SkipProbe,
            EnableBackgroundProbeForUnprobedStrm = global.EnableBackgroundProbe,
            BackgroundProbeDelaySeconds = global.BackgroundProbeDelaySeconds,
            CancelBackgroundProbeOnPlaybackStop = global.CancelBackgroundProbeOnPlaybackStop,
            RemoteSizeTimeoutSeconds = configuration.GetRemoteSizeTimeoutSeconds(),
            AllowPrivateNetworkTargets = configuration.AllowPrivateNetworkTargets,
            ProbeIntervalMs = configuration.GetProbeIntervalMs(),
            ProbeBatchSize = configuration.GetProbeBatchSize(),
            ProbeBatchPauseSeconds = configuration.GetProbeBatchPauseSeconds()
        });
    }

    [HttpGet("PlaybackPolicy")]
    public ActionResult GetPlaybackPolicies([FromQuery] Guid? userId)
    {
        var configured = _policyResolver.GetConfiguredPolicies();

        var users = new List<object>();
        var knownUserIds = new HashSet<Guid>();

        foreach (var user in _userManager.GetUsers())
        {
            knownUserIds.Add(user.Id);

            if (userId.HasValue && userId.Value != user.Id)
            {
                continue;
            }

            users.Add(BuildUserPolicyView(user));
        }

        var orphans = configured
            .Where(policy => !knownUserIds.Contains(policy.UserId))
            .Select(policy => new
            {
                policy.UserId,
                policy.Mode,
                policy.BackgroundProbeDelaySeconds
            })
            .ToList();

        return Ok(new
        {
            Global = ToPolicyView(_policyResolver.GlobalPolicy),
            Users = users,
            Orphans = orphans,
            PoliciesTruncated = _policyResolver.PoliciesTruncated
        });
    }

    [HttpGet("PlaybackPolicy/Effective")]
    public ActionResult GetEffectivePlaybackPolicy([FromQuery] Guid? userId)
        => Ok(ToPolicyView(_policyResolver.Resolve(userId)));

    [HttpPost("Probe/Start")]
    public ActionResult StartProbe([FromQuery] string mode = ProbeService.IncrementalMode)
    {
        if (!ProbeService.TryParseMode(mode, out var normalizedMode))
        {
            return BadRequest(new
            {
                Message = $"Unsupported mode '{LogSafe.Sanitize(mode, 32)}'. Use '{ProbeService.IncrementalMode}' "
                          + $"or '{ProbeService.FullMode}'."
            });
        }

        return _probeService.StartProbe(normalizedMode)
            ? NoContent()
            : Conflict(new { Message = "A probe task is already running or still stopping." });
    }

    [HttpPost("Probe/Stop")]
    public ActionResult StopProbe()
    {
        _probeService.StopProbe();
        return NoContent();
    }

    [HttpPost("StreamInfo/Clear")]
    public ActionResult ClearStreamInfo()
        => _probeService.StartClearStreamInfo()
            ? Accepted()
            : Conflict(new { Message = "A probe or cleanup task is already running or still stopping." });

    [HttpGet("Probe/Status")]
    public ActionResult GetProbeStatus()
    {
        var (state, processed, total, currentItem) = _probeService.GetStatus();

        return Ok(new
        {
            State = state,
            Processed = processed,
            Total = total,
            CurrentItem = currentItem
        });
    }

    [Authorize(Policy = "RequiresElevation")]
    [HttpGet("SeriesProbe/Status")]
    [HttpGet("DetailProbe/Status")]
    public ActionResult GetSeriesProbeStatus([FromQuery] Guid seriesId = default, [FromQuery] Guid itemId = default)
    {
        if (!IsAdministratorRequest())
        {
            return Forbid();
        }

        var targetId = itemId != Guid.Empty ? itemId : seriesId;
        var status = _probeService.GetSeriesProbeStatus(targetId);
        if (status is null)
        {
            return NotFound(new { Message = "The selected series or movie was not found." });
        }

        return Ok(status);
    }

    [Authorize(Policy = "RequiresElevation")]
    [HttpPost("SeriesProbe/Start")]
    [HttpPost("DetailProbe/Start")]
    public ActionResult StartSeriesProbe([FromQuery] Guid seriesId = default, [FromQuery] Guid itemId = default)
    {
        if (!IsAdministratorRequest())
        {
            return Forbid();
        }

        var targetId = itemId != Guid.Empty ? itemId : seriesId;
        var result = _probeService.StartSeriesProbe(targetId);
        return result switch
        {
            SeriesProbeStartResult.Started => Accepted(_probeService.GetSeriesProbeStatus(targetId)),
            SeriesProbeStartResult.Busy => Conflict(new
            {
                Message = "A probe or cleanup task is already running or still stopping."
            }),
            _ => NotFound(new { Message = "The selected series or movie was not found." })
        };
    }

    [HttpGet("IntroOutro/Libraries")]
    public ActionResult GetIntroOutroLibraries()
    {
        var libraries = _libraryManager
            .GetVirtualFolders()
            .Where(folder => folder.CollectionType
                is CollectionTypeOptions.movies
                or CollectionTypeOptions.tvshows
                or CollectionTypeOptions.mixed)
            .Select(folder => new
            {
                folder.Name,
                Id = Guid.TryParse(folder.ItemId, out var id) ? id : (Guid?)null
            })
            .Where(library => library.Id is not null)
            .OrderBy(library => library.Name, StringComparer.OrdinalIgnoreCase)
            .Select(library => new
            {
                Id = library.Id!.Value,
                Name = string.IsNullOrWhiteSpace(library.Name)
                    ? library.Id.Value.ToString()
                    : library.Name
            })
            .ToArray();

        return Ok(libraries);
    }

    [HttpPost("IntroOutro/Clear")]
    public ActionResult ClearIntroOutro([FromQuery] Guid libraryId)
    {
        if (libraryId == Guid.Empty)
        {
            return BadRequest(new { Message = "A library id is required." });
        }

        return _introOutroCleanupService.Start(libraryId) switch
        {
            IntroOutroCleanupStartResult.Started => Accepted(),
            IntroOutroCleanupStartResult.Busy => Conflict(new
            {
                Message = "An intro/outro fetch or cleanup is already running."
            }),
            IntroOutroCleanupStartResult.LibraryNotFound => NotFound(new
            {
                Message = "The selected media library no longer exists."
            }),
            _ => StatusCode(500)
        };
    }

    [HttpGet("IntroOutro/Clear/Status")]
    public ActionResult GetIntroOutroClearStatus()
    {
        var snapshot = _introOutroCleanupService.GetSnapshot();
        return Ok(new
        {
            snapshot.LibraryId,
            snapshot.LibraryName,
            State = snapshot.State.ToString(),
            snapshot.Total,
            snapshot.Processed,
            snapshot.ItemsCleared,
            snapshot.SegmentsCleared,
            snapshot.Failed,
            snapshot.Message
        });
    }

    private object BuildUserPolicyView(User user)
    {
        var hasEntry = _policyResolver.TryGetConfigured(user.Id, out var configured);
        var effective = _policyResolver.Resolve(user.Id);

        string? configuredMode = hasEntry ? configured?.Mode : null;

        var modeIsValid = PlaybackPolicyMode.TryNormalize(configuredMode, out var normalizedMode);
        var inheritsExplicitly = modeIsValid
                                 && string.Equals(normalizedMode, PlaybackPolicyMode.Inherit, StringComparison.Ordinal);

        return new
        {
            UserId = user.Id,
            UserName = GetUserName(user),
            HasOverride = hasEntry && modeIsValid && !inheritsExplicitly,
            ConfiguredMode = configuredMode,
            ConfiguredModeValid = hasEntry && modeIsValid,
            ConfiguredDelaySeconds = hasEntry ? configured?.BackgroundProbeDelaySeconds : null,
            Effective = ToPolicyView(effective)
        };
    }

    private static object ToPolicyView(EffectivePlaybackPolicy policy)
        => new
        {
            policy.SkipProbe,
            policy.EnableBackgroundProbe,
            policy.BackgroundProbeDelaySeconds,
            policy.CancelBackgroundProbeOnPlaybackStop,
            Mode = policy.Mode,
            policy.Source,
            policy.FallbackReason
        };

    private string GetUserName(User user)
    {
        try
        {
            var dto = _userManager.GetUserDto(user, null);
            if (!string.IsNullOrEmpty(dto?.Name))
            {
                return dto.Name;
            }
        }
        catch (Exception)
        {
        }

        return user.Id.ToString();
    }

    internal bool IsAdministratorRequest()
    {
        try
        {
            var principal = User;
            if (principal?.Identity?.IsAuthenticated != true)
            {
                return false;
            }

            // Jellyfin's authentication handler marks server API-key requests with
            // this claim and grants them administrator role for RequiresElevation.
            var apiKeyClaim = principal.FindFirst("Jellyfin-IsApiKey")?.Value;
            if (bool.TryParse(apiKeyClaim, out var isApiKey) && isApiKey)
            {
                return true;
            }

            var value = principal.FindFirst("Jellyfin-UserId")?.Value;
            if (!Guid.TryParse(value, out var userId) || userId == Guid.Empty)
            {
                return false;
            }

            var user = _userManager.GetUserById(userId);
            return user is not null && user.HasPermission(PermissionKind.IsAdministrator);
        }
        catch (Exception)
        {
            return false;
        }
    }
}
