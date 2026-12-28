using System;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Threading;
using System.Threading.Tasks;
using FastSTRM.Common;
using FastSTRM.Configuration;

namespace FastSTRM.Probing;

internal static class StreamHttpTransport
{
    internal static readonly TimeSpan ConnectTimeout = TimeSpan.FromSeconds(10);

    internal static void ConfigureHandler(SocketsHttpHandler handler)
    {
        handler.AutomaticDecompression = DecompressionMethods.None;
        // Shared handlers must not retain a server session cookie across playback
        // identities. Endpoints that truly need a cookie scope it per operation.
        handler.UseCookies = false;
        handler.ConnectTimeout = ConnectTimeout;
        handler.PooledConnectionLifetime = TimeSpan.FromMinutes(5);
        handler.ConnectCallback = ConnectCheckedAsync;
    }

    internal static SocketsHttpHandler CreateHandler(bool allowAutoRedirect, int maxAutomaticRedirections)
    {
        var handler = new SocketsHttpHandler
        {
            AllowAutoRedirect = allowAutoRedirect,
            MaxAutomaticRedirections = Math.Max(1, maxAutomaticRedirections)
        };

        ConfigureHandler(handler);
        return handler;
    }

    internal static bool IsHttpScheme(Uri uri)
        => string.Equals(uri.Scheme, Uri.UriSchemeHttp, StringComparison.OrdinalIgnoreCase)
           || string.Equals(uri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase);

    internal static bool AllowPrivateNetworkTargets()
        => Plugin.Instance?.Configuration?.AllowPrivateNetworkTargets
           ?? PluginConfiguration.DefaultAllowPrivateNetworkTargets;

    internal static async Task<bool> IsTargetAllowedAsync(
        Uri uri,
        bool allowPrivate,
        CancellationToken cancellationToken)
    {
        var literal = StreamTargetPolicy.EvaluateLiteralHost(uri.DnsSafeHost, allowPrivate);
        if (literal is not null)
        {
            return literal.Value;
        }

        var host = uri.DnsSafeHost;
        try
        {
            var addresses = await Dns.GetHostAddressesAsync(host, cancellationToken).ConfigureAwait(false);
            return addresses.Length > 0
                   && addresses.All(address => StreamTargetPolicy.IsAllowed(address, allowPrivate));
        }
        catch (Exception)
        {
            return false;
        }
    }

    private static async ValueTask<Stream> ConnectCheckedAsync(
        SocketsHttpConnectionContext context,
        CancellationToken cancellationToken)
    {
        var host = context.DnsEndPoint.Host;
        var port = context.DnsEndPoint.Port;
        var allowPrivate = AllowPrivateNetworkTargets();

        using var connectCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        connectCts.CancelAfter(ConnectTimeout);

        IPAddress[] addresses;
        if (IPAddress.TryParse(host.Trim('[', ']'), out var literal))
        {
            addresses = new[] { literal };
        }
        else
        {
            addresses = await Dns.GetHostAddressesAsync(host, connectCts.Token).ConfigureAwait(false);
        }

        var candidates = addresses
            .Where(address => StreamTargetPolicy.IsAllowed(address, allowPrivate))
            .OrderBy(address => address.AddressFamily == AddressFamily.InterNetwork ? 0 : 1)
            .ToArray();

        if (candidates.Length == 0)
        {
            throw new HttpRequestException(
                $"FastSTRM: refusing to connect to {host}:{port}; its address is not an allowed stream target");
        }

        Exception? lastError = null;
        foreach (var candidate in candidates)
        {
            var target = candidate.IsIPv4MappedToIPv6 ? candidate.MapToIPv4() : candidate;
            var socket = new Socket(target.AddressFamily, SocketType.Stream, ProtocolType.Tcp) { NoDelay = true };
            try
            {
                await socket.ConnectAsync(new IPEndPoint(target, port), connectCts.Token).ConfigureAwait(false);
                return new NetworkStream(socket, ownsSocket: true);
            }
            catch (Exception ex)
            {
                socket.Dispose();
                lastError = ex;

                if (connectCts.IsCancellationRequested)
                {
                    throw;
                }
            }
        }

        throw new HttpRequestException($"FastSTRM: unable to connect to {host}:{port}", lastError);
    }
}
