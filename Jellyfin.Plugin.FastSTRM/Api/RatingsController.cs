using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading;
using System.Threading.Tasks;
using FastSTRM.Configuration;
using FastSTRM.Ratings.Core;
using FastSTRM.Ratings.Models;
using FastSTRM.Web;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Library;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Logging;

namespace FastSTRM.Api;

[ApiController]
[Route("Ratings")]
public class RatingsController : ControllerBase
{
    public static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        WriteIndented = false
    };

    private const string LogoResourcePrefix = "FastSTRM.Ratings.Logos.";

    private static readonly ConcurrentDictionary<string, byte[]> LogoCache = new(StringComparer.OrdinalIgnoreCase);

    private static long _lastAuthWarning;

    private static readonly Lazy<HashSet<string>> KnownLogos = new(() =>
    {
        var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var resource in typeof(Plugin).Assembly.GetManifestResourceNames())
        {
            if (resource.StartsWith(LogoResourcePrefix, StringComparison.Ordinal)
                && resource.EndsWith(".png", StringComparison.OrdinalIgnoreCase))
            {
                set.Add(resource.Substring(LogoResourcePrefix.Length, resource.Length - LogoResourcePrefix.Length - 4));
            }
        }

        return set;
    }, LazyThreadSafetyMode.ExecutionAndPublication);

    private readonly ILibraryManager _libraryManager;
    private readonly RatingAggregator _aggregator;
    private readonly RequestThrottle _throttle;
    private readonly ILogger<RatingsController> _logger;

    public RatingsController(
        ILibraryManager libraryManager,
        RatingAggregator aggregator,
        RequestThrottle throttle,
        ILogger<RatingsController> logger)
    {
        _libraryManager = libraryManager;
        _aggregator = aggregator;
        _throttle = throttle;
        _logger = logger;
    }

    internal static IReadOnlyCollection<string> EmbeddedLogoNames => KnownLogos.Value;

    [HttpGet("v1/item/{itemId:guid}")]
    [AllowAnonymous]
    public async Task<IActionResult> GetForItem(
        [FromRoute] Guid itemId,
        [FromQuery] int? season,
        [FromQuery] int? episode,
        CancellationToken cancellationToken)
    {
        var config = RatingsConfigProvider.Current;
        if (Gate(config) is { } denied)
        {
            return denied;
        }

        BaseItem? item;
        try
        {
            item = _libraryManager.GetItemById(itemId);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "[Ratings] 读取条目失败 {ItemId}", itemId);
            return StatusCode(500, new { error = "item lookup failed" });
        }

        if (item is null)
        {
            return NotFound(new { error = "item not found", itemId });
        }

        var query = RatingQueryBuilder.FromItem(item, _libraryManager, _logger, season, episode);
        var response = await _aggregator.GetAsync(query, config, cancellationToken).ConfigureAwait(false);
        return JsonBytes(response);
    }

    [HttpGet("v1/lookup")]
    [AllowAnonymous]
    public async Task<IActionResult> Lookup(
        [FromQuery] string? type,
        [FromQuery] string? tmdbId,
        [FromQuery] string? imdbId,
        [FromQuery] int? season,
        [FromQuery] int? episode,
        [FromQuery] string? title,
        [FromQuery] int? year,
        CancellationToken cancellationToken)
    {
        var config = RatingsConfigProvider.Current;
        if (Gate(config) is { } denied)
        {
            return denied;
        }

        var query = new RatingQuery
        {
            MediaType = string.Equals(type, "show", StringComparison.OrdinalIgnoreCase) ? "show" : "movie",
            TmdbId = RatingQuery.SanitizeId(tmdbId),
            ImdbId = RatingQuery.SanitizeId(imdbId),
            Season = season,
            Episode = episode,
            Title = title,
            Year = year
        };

        var response = await _aggregator.GetAsync(query, config, cancellationToken).ConfigureAwait(false);
        return JsonBytes(response);
    }

    [HttpGet("v1/config")]
    [AllowAnonymous]
    public IActionResult GetClientConfig()
    {
        var config = RatingsConfigProvider.Current;

        var dto = new ClientConfigDto
        {
            HideBuiltInRatings = config.HideBuiltInRatings,
            ShowSourceTooltip = config.ShowSourceTooltip,
            MaxRatingsPerItem = config.MaxRatingsPerItem,
            PluginVersion = typeof(Plugin).Assembly.GetName().Version?.ToString() ?? "1.0.0",
            WebInjectionActive = RatingsRuntimeState.InjectionActive,
            Sources = BuildEnabledSources(config)
        };

        return Content(JsonSerializer.Serialize(dto, JsonOptions), "application/json");
    }

    [HttpGet("v1/client.js")]
    [AllowAnonymous]
    public IActionResult GetClientScript([FromQuery] string? v = null)
    {
        var bytes = WebDetailCardAssets.RatingsScriptBytes;
        if (bytes.Length == 0)
        {
            _logger.LogError("[Ratings] 客户端脚本资源缺失");
            return NotFound("client script not packaged");
        }

        Response.Headers["Cache-Control"] = !string.IsNullOrWhiteSpace(v)
            ? "public, max-age=604800, immutable"
            : "public, max-age=300";
        return File(bytes, "application/javascript; charset=utf-8");
    }

    [HttpPost("v1/cache/clear")]
    [Authorize(Policy = "RequiresElevation")]
    public async Task<IActionResult> ClearCache(CancellationToken cancellationToken)
    {
        await _aggregator.Cache.EnsureLoadedAsync(TimeSpan.FromSeconds(2), cancellationToken).ConfigureAwait(false);
        var cleared = _aggregator.Cache.Clear();
        _aggregator.Wikidata.Clear();
        await _aggregator.Cache.FlushAsync(force: true).ConfigureAwait(false);

        return JsonBytes(new
        {
            cleared,
            remaining = _aggregator.Cache.Count
        });
    }

    [HttpGet("v1/logo/{name}")]
    [AllowAnonymous]
    public IActionResult GetLogo([FromRoute] string name)
    {
        if (string.IsNullOrWhiteSpace(name) || name.Length > 64
            || name.IndexOfAny(new[] { '/', '\\', '.', ':' }) >= 0)
        {
            return BadRequest("invalid logo name");
        }

        if (!KnownLogos.Value.Contains(name))
        {
            return NotFound("logo not found");
        }

        var bytes = LogoCache.GetOrAdd(name, key =>
        {
            var assembly = typeof(Plugin).Assembly;
            var resource = $"{LogoResourcePrefix}{key}.png";
            using var stream = assembly.GetManifestResourceStream(resource);
            if (stream is null)
            {
                return Array.Empty<byte>();
            }

            using var memory = new MemoryStream();
            stream.CopyTo(memory);
            return memory.ToArray();
        });

        if (bytes.Length == 0)
        {
            return NotFound("logo not found");
        }

        Response.Headers["Cache-Control"] = "public, max-age=604800, immutable";
        return File(bytes, "image/png");
    }

    [HttpGet("v1/health")]
    [AllowAnonymous]
    public IActionResult Health()
    {
        var config = RatingsConfigProvider.Current;
        if (Throttle(config, "|health") is { } limited)
        {
            return limited;
        }

        var authenticated = !config.RequireAuthentication || (User?.Identity?.IsAuthenticated ?? false);

        if (!authenticated)
        {
            var minimal = new
            {
                plugin = "FastSTRM.Ratings",
                version = typeof(Plugin).Assembly.GetName().Version?.ToString(),
                serverVersion = RatingsHostInfo.ServerVersion.ToString(),
                targetFramework = "net10.0",
                injectionActive = RatingsRuntimeState.InjectionActive,
                middlewareMounted = RatingsRuntimeState.MiddlewareMounted,
                indexRequests = RatingsRuntimeState.IndexRequests,
                patched = RatingsRuntimeState.Patched,
                lastIndexRequest = RatingsRuntimeState.LastIndex,
                webInjectionEnabled = config.EnableWebInjection,
                cacheEntries = _aggregator.Cache.Count,
                cachePersistent = _aggregator.Cache.Persistent,
                authenticated = false,
                hint = "登录后（或带 API Key）可查看各数据源健康度与限流统计"
            };

            return JsonBytes(minimal);
        }

        var stats = _aggregator.Cache.GetStats();
        var payload = new
        {
            plugin = "FastSTRM.Ratings",
            version = typeof(Plugin).Assembly.GetName().Version?.ToString(),
            serverVersion = RatingsHostInfo.ServerVersion.ToString(),
            targetFramework = "net10.0",
            injectionActive = RatingsRuntimeState.InjectionActive,
            middlewareMounted = RatingsRuntimeState.MiddlewareMounted,
            indexRequests = RatingsRuntimeState.IndexRequests,
            patched = RatingsRuntimeState.Patched,
            lastIndexRequest = RatingsRuntimeState.LastIndex,
            webInjectionEnabled = config.EnableWebInjection,
            cacheEntries = _aggregator.Cache.Count,
            cacheMaxEntries = _aggregator.Cache.MaxEntries,
            cacheRetentionDays = _aggregator.Cache.RetentionDays,
            cachePersistent = _aggregator.Cache.Persistent,
            cacheFile = _aggregator.Cache.FilePath is { } file ? Path.GetFileName(file) : null,
            cacheStats = new
            {
                freshHits = stats.FreshHits,
                staleHits = stats.StaleHits,
                negativeHits = stats.NegativeHits,
                misses = stats.Misses
            },
            sourcesFingerprint = config.ComputeSourcesFingerprint(),
            wikidataCacheEntries = _aggregator.Wikidata.Count,
            inFlightCount = _aggregator.InFlightCount,
            rateLimitPerMinute = config.RateLimitPerMinute,
            throttledClients = _throttle.TrackedClients,
            sources = new
            {
                mdblist = new { enabled = config.EnableMdbList, keyConfigured = !string.IsNullOrWhiteSpace(config.MdbListApiKey) },
                tmdb = new { enabled = config.EnableTmdb, keyConfigured = !string.IsNullOrWhiteSpace(config.TmdbApiKey) },
                kinopoisk = new { enabled = config.EnableKinopoisk, keyConfigured = !string.IsNullOrWhiteSpace(config.KinopoiskApiKey) },
                anilist = new { enabled = config.EnableAniList },
                douban = new { enabled = config.EnableDouban },
                allocine = new { enabled = config.EnableAllocine },
                certifications = new { enabled = config.EnableCertifications }
            },
            health = _aggregator.Health.Snapshot()
        };

        return JsonBytes(payload);
    }

    private IActionResult JsonBytes<T>(T value)
        => File(JsonSerializer.SerializeToUtf8Bytes(value, JsonOptions), "application/json; charset=utf-8");

    private static string[] BuildEnabledSources(RatingsConfiguration config)
    {
        (string Key, bool Enabled)[] all =
        {
            ("tmdb", config.EnableTmdb),
            ("mdblist", config.EnableMdbList),
            ("anilist", config.EnableAniList),
            ("kinopoisk", config.EnableKinopoisk),
            ("douban", config.EnableDouban),
            ("allocine", config.EnableAllocine),
            ("certifications", config.EnableCertifications)
        };

        return all.Where(source => source.Enabled).Select(source => source.Key).ToArray();
    }

    private bool IsAllowed(RatingsConfiguration config)
    {
        if (!config.RequireAuthentication)
        {
            return true;
        }

        var authenticated = User?.Identity?.IsAuthenticated ?? false;
        if (!authenticated)
        {
            WarnUnauthenticatedOnce();
        }

        return authenticated;
    }

    private void WarnUnauthenticatedOnce()
    {
        var now = Environment.TickCount64;
        var last = Interlocked.Read(ref _lastAuthWarning);

        if (now - last < 60_000)
        {
            return;
        }

        if (Interlocked.CompareExchange(ref _lastAuthWarning, now, last) != last)
        {
            return;
        }

        _logger.LogWarning(
            "[Ratings] 未认证请求被拒绝：{Path}（前端未携带有效 token；如不需要鉴权可在插件设置里关闭「API 需要登录态」）",
            RatingsLogText.Clean(Request.Path.ToString()));
    }

    private IActionResult? Gate(RatingsConfiguration config)
    {
        if (!IsAllowed(config))
        {
            return Unauthorized(new { error = "authentication required" });
        }

        return Throttle(config);
    }

    private IActionResult? Throttle(RatingsConfiguration config, string scope = "")
    {
        var clientKey = ClientKey() + scope;
        if (_throttle.TryAcquire(clientKey, config.RateLimitPerMinute, out var retryAfter))
        {
            return null;
        }

        Response.Headers["Retry-After"] = retryAfter.ToString(CultureInfo.InvariantCulture);
        _logger.LogWarning("[Ratings] 触发限流: {Client}（{Retry}s 后可重试）", RatingsLogText.Clean(clientKey), retryAfter);
        return StatusCode(429, new { error = "too many requests", retryAfter });
    }

    private string ClientKey()
    {
        var name = User?.Identity?.Name;
        if (!string.IsNullOrWhiteSpace(name))
        {
            return "u:" + name;
        }

        var remote = HttpContext?.Connection?.RemoteIpAddress?.ToString();
        return "ip:" + (string.IsNullOrEmpty(remote) ? "unknown" : remote);
    }
}
