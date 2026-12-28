using System;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Threading;
using System.Threading.Tasks;
using FastSTRM.Probing.Iso;
using Xunit;

namespace FastSTRM.Test;

public class IsoImageTests
{
    private static string FixturePath
        => Path.Combine(AppContext.BaseDirectory, "Fixtures", "bluray-fixture.iso");

    [Fact]
    public void Reader_FindsPlaylistClipsStreamsAndChapters()
    {
        using var source = new FileIsoByteSource(FixturePath);
        using var image = IsoImageReader.Open(source, preferredDurationSeconds: null, CancellationToken.None);

        Assert.Equal("00000.MPLS", image.Playlist.Name);
        Assert.Equal(60, image.Playlist.TotalLengthSeconds, 3);
        Assert.Equal(1, image.Playlist.VideoStreamCount);
        Assert.Equal(1, image.Playlist.AudioStreamCount);
        Assert.Equal("eng", image.Playlist.Streams.Single(stream => stream.IsAudio).Language);
        Assert.Single(image.ClipPaths);
        Assert.EndsWith("00000.M2TS", image.ClipPaths[0], StringComparison.OrdinalIgnoreCase);
        Assert.Single(image.Playlist.Chapters);
        Assert.Equal(30, image.Playlist.Chapters[0], 3);
    }

    [Fact]
    public void SampleBuilder_ProducesBoundedTsPackets()
    {
        using var source = new FileIsoByteSource(FixturePath);
        using var image = IsoImageReader.Open(source, null, CancellationToken.None);
        var directory = Path.Combine(Path.GetTempPath(), "faststrm-iso-test-" + Guid.NewGuid().ToString("N"));
        try
        {
            var sample = IsoProbeSampleBuilder.Build(image, directory, 5 * 1024 * 1024, CancellationToken.None);
            var info = new FileInfo(sample);
            Assert.True(info.Length > 0);
            Assert.True(info.Length <= 5 * 1024 * 1024);
            Assert.Equal(0, info.Length % 192);
        }
        finally
        {
            try
            {
                Directory.Delete(directory, recursive: true);
            }
            catch (Exception)
            {
            }
        }
    }

    [Fact]
    public void HttpSource_ProducesTheSameBlurayStructureAsTheLocalFile()
    {
        var data = File.ReadAllBytes(FixturePath);
        var handler = new RangeHandler(data) { MaxResponseBytes = 8192 };
        using var client = new HttpClient(handler);
        using var source = new HttpIsoSource(
            new Uri("http://127.0.0.1/bluray-fixture.iso"),
            client,
            allowPrivate: true,
            blockSize: 16 * 1024,
            maxBytes: 1024 * 1024,
            maxRequests: 512,
            requestTimeout: TimeSpan.FromSeconds(5));

        using var image = IsoImageReader.Open(source, null, CancellationToken.None);

        Assert.Equal("00000.MPLS", image.Playlist.Name);
        Assert.Equal(60, image.Playlist.TotalLengthSeconds, 3);
        Assert.Single(image.ClipPaths);
        Assert.True(handler.RequestCount > 1);
        Assert.True(source.BytesRead > 0);
    }

    [Fact]
    public void HttpSource_RejectsAServerThatIgnoresRange()
    {
        var data = Enumerable.Repeat((byte)7, 65536).ToArray();
        var handler = new RangeHandler(data) { IgnoreRange = true };
        using var client = new HttpClient(handler);

        var error = Assert.Throws<IsoProbeException>(() => new HttpIsoSource(
            new Uri("http://127.0.0.1/image.iso"),
            client,
            allowPrivate: true,
            blockSize: 16 * 1024,
            maxBytes: 1024 * 1024,
            maxRequests: 64,
            requestTimeout: TimeSpan.FromSeconds(5)));

        Assert.Equal(IsoProbeStatus.RangeUnsupported, error.Status);
    }

    [Fact]
    public void HttpSource_DoesNotReportAnHtmlPageAsRangeUnsupported()
    {
        var handler = new RangeHandler(new byte[65536]) { ReturnHtml = true };
        using var client = new HttpClient(handler);

        var error = Assert.Throws<IsoProbeException>(() => new HttpIsoSource(
            new Uri("http://127.0.0.1/image.iso"),
            client,
            allowPrivate: true,
            blockSize: 16 * 1024,
            maxBytes: 1024 * 1024,
            maxRequests: 64,
            requestTimeout: TimeSpan.FromSeconds(5)));

        Assert.Equal(IsoProbeStatus.InvalidData, error.Status);
    }

    [Fact]
    public void HttpSource_ProbesWithMoreThanASingleByteRange()
    {
        var data = Enumerable.Range(0, 65536).Select(value => (byte)(value % 251)).ToArray();
        var handler = new RangeHandler(data) { Return200ForOneByteRange = true };
        using var client = new HttpClient(handler);
        using var source = new HttpIsoSource(
            new Uri("http://127.0.0.1/image.iso"),
            client,
            allowPrivate: true,
            blockSize: 16 * 1024,
            maxBytes: 1024 * 1024,
            maxRequests: 64,
            requestTimeout: TimeSpan.FromSeconds(5));

        var buffer = new byte[1024];
        source.ReadExactly(0, buffer, CancellationToken.None);

        Assert.Equal(data.AsSpan(0, 1024).ToArray(), buffer);
    }

    [Fact]
    public void HttpSource_PrefersAStableETagOverAnUnreliableLastModified()
    {
        var data = Enumerable.Range(0, 65536).Select(value => (byte)(value % 251)).ToArray();
        var handler = new RangeHandler(data) { VaryLastModified = true };
        using var client = new HttpClient(handler);
        using var source = new HttpIsoSource(
            new Uri("http://127.0.0.1/image.iso"),
            client,
            allowPrivate: true,
            blockSize: 16 * 1024,
            maxBytes: 1024 * 1024,
            maxRequests: 64,
            requestTimeout: TimeSpan.FromSeconds(5));

        var buffer = new byte[1024];
        source.ReadExactly(0, buffer, CancellationToken.None);

        Assert.Equal(data.AsSpan(0, 1024).ToArray(), buffer);
    }

    [Fact]
    public void HttpSource_RefusesAPrivateTargetWhenNotAllowed()
    {
        var handler = new RangeHandler(new byte[65536]);
        using var client = new HttpClient(handler);

        var error = Assert.Throws<IsoProbeException>(() => new HttpIsoSource(
            new Uri("http://127.0.0.1/image.iso"),
            client,
            allowPrivate: false,
            blockSize: 16 * 1024,
            maxBytes: 1024 * 1024,
            maxRequests: 64,
            requestTimeout: TimeSpan.FromSeconds(5)));

        Assert.Equal(IsoProbeStatus.ForbiddenTarget, error.Status);
        Assert.Equal(0, handler.RequestCount);
    }

    [Fact]
    public void HttpSource_RejectsAnEtagChangeBetweenBlocks()
    {
        var data = Enumerable.Repeat((byte)7, 65536).ToArray();
        var handler = new RangeHandler(data);
        using var client = new HttpClient(handler);
        using var source = new HttpIsoSource(
            new Uri("http://127.0.0.1/image.iso"),
            client,
            allowPrivate: true,
            blockSize: 16 * 1024,
            maxBytes: 1024 * 1024,
            maxRequests: 64,
            requestTimeout: TimeSpan.FromSeconds(5));

        handler.ETag = "\"second\"";
        var buffer = new byte[16];
        var error = Assert.Throws<IsoProbeException>(() => source.ReadExactly(32 * 1024, buffer, CancellationToken.None));

        Assert.Equal(IsoProbeStatus.ContentChanged, error.Status);
    }

    [Fact]
    public void HttpSource_StopsAtTheDownloadBudget()
    {
        var data = Enumerable.Repeat((byte)7, 1024 * 1024).ToArray();
        var handler = new RangeHandler(data);
        using var client = new HttpClient(handler);
        using var source = new HttpIsoSource(
            new Uri("http://127.0.0.1/image.iso"),
            client,
            allowPrivate: true,
            blockSize: 16 * 1024,
            maxBytes: 32 * 1024,
            maxRequests: 64,
            requestTimeout: TimeSpan.FromSeconds(5));

        var buffer = new byte[48 * 1024];
        var error = Assert.Throws<IsoProbeException>(() => source.ReadExactly(0, buffer, CancellationToken.None));

        Assert.Equal(IsoProbeStatus.BudgetExceeded, error.Status);
    }

    [Fact]
    public void HttpSource_RefreshesAnExpiredSignedUrlOnce()
    {
        var data = Enumerable.Range(0, 65536).Select(value => (byte)(value % 251)).ToArray();
        var handler = new ExpiringSignedHandler(data);
        using var client = new HttpClient(handler);
        using var source = new HttpIsoSource(
            new Uri("http://127.0.0.1/image.iso"),
            client,
            allowPrivate: true,
            blockSize: 16 * 1024,
            maxBytes: 1024 * 1024,
            maxRequests: 64,
            requestTimeout: TimeSpan.FromSeconds(5));

        var buffer = new byte[4096];
        source.ReadExactly(32 * 1024, buffer, CancellationToken.None);

        Assert.Equal(data.AsSpan(32 * 1024, 4096).ToArray(), buffer);
        Assert.True(handler.Refreshed);
    }

    [Fact]
    public void Merger_UsesFfprobeTechnicalsAndPlaylistPresentation()
    {
        var playlist = new BlurayPlaylist { TotalLengthSeconds = 7200 };
        playlist.Streams.Add(new BlurayPlaylistStream
        {
            Codec = "h264",
            IsVideo = true
        });
        playlist.Streams.Add(new BlurayPlaylistStream
        {
            Codec = "truehd",
            Language = "eng",
            IsAudio = true
        });
        playlist.Streams.Add(new BlurayPlaylistStream
        {
            Codec = "pgs",
            Language = "chi",
            IsSubtitle = true
        });
        playlist.AudioStreamCount = 1;
        playlist.Chapters.Add(600);

        var detected = new[]
        {
            new IsoProbeStream(new MediaBrowser.Model.Entities.MediaStream { Type = MediaBrowser.Model.Entities.MediaStreamType.Video, Codec = "h264", Width = 1920 }, null),
            new IsoProbeStream(new MediaBrowser.Model.Entities.MediaStream { Type = MediaBrowser.Model.Entities.MediaStreamType.Audio, Codec = "truehd", Language = "eng" }, null),
            new IsoProbeStream(new MediaBrowser.Model.Entities.MediaStream { Type = MediaBrowser.Model.Entities.MediaStreamType.Audio, Codec = "ac3", Language = "eng" }, null)
        };

        var merged = IsoMetadataMerger.Merge(detected, playlist);

        Assert.Equal(7200, merged.Runtime.TotalSeconds);
        Assert.Equal(3, merged.Streams.Count);
        Assert.Single(merged.Streams, stream => stream.Type == MediaBrowser.Model.Entities.MediaStreamType.Audio);
        Assert.Contains(merged.Streams, stream => stream.Type == MediaBrowser.Model.Entities.MediaStreamType.Subtitle && stream.Language == "chi");
        Assert.Equal(1920, merged.Streams.Single(stream => stream.Type == MediaBrowser.Model.Entities.MediaStreamType.Video).Width);
        Assert.Equal(new[] { 600d }, merged.ChapterSeconds);
    }

    [Fact]
    public void Merger_AttachesLanguagesByPidWhenPlaylistAndProbeOrderDiffer()
    {
        var playlist = new BlurayPlaylist { TotalLengthSeconds = 5491 };
        playlist.Streams.Add(new BlurayPlaylistStream { Pid = 0x1100, Codec = "dtshd_ma", Language = "eng", IsAudio = true });
        playlist.Streams.Add(new BlurayPlaylistStream { Pid = 0x1102, Codec = "ac3", Language = "dan", IsAudio = true });
        playlist.Streams.Add(new BlurayPlaylistStream { Pid = 0x1101, Codec = "ac3", Language = "swe", IsAudio = true });
        playlist.AudioStreamCount = 3;

        var detected = new[]
        {
            new IsoProbeStream(new MediaBrowser.Model.Entities.MediaStream
            {
                Index = 1,
                Type = MediaBrowser.Model.Entities.MediaStreamType.Audio,
                Codec = "dts"
            }, 0x1100),
            new IsoProbeStream(new MediaBrowser.Model.Entities.MediaStream
            {
                Index = 2,
                Type = MediaBrowser.Model.Entities.MediaStreamType.Audio,
                Codec = "ac3"
            }, 0x1101),
            new IsoProbeStream(new MediaBrowser.Model.Entities.MediaStream
            {
                Index = 3,
                Type = MediaBrowser.Model.Entities.MediaStreamType.Audio,
                Codec = "ac3"
            }, 0x1102)
        };

        var merged = IsoMetadataMerger.Merge(detected, playlist);

        Assert.Equal("eng", merged.Streams[0].Language);
        Assert.Equal("swe", merged.Streams[1].Language);
        Assert.Equal("dan", merged.Streams[2].Language);
    }

    [Fact]
    public async Task FfprobeRunner_ReadsTheSampleBuiltFromTheFixture()
    {
        var ffprobe = FindFfprobe();
        if (ffprobe is null)
        {


            return;
        }

        using var source = new FileIsoByteSource(FixturePath);
        using var image = IsoImageReader.Open(source, null, CancellationToken.None);
        var directory = Path.Combine(Path.GetTempPath(), "faststrm-iso-test-" + Guid.NewGuid().ToString("N"));
        try
        {
            var sample = IsoProbeSampleBuilder.Build(image, directory, 5 * 1024 * 1024, CancellationToken.None);
            var streams = (await new FfprobeRunner(ffprobe).ProbeAsync(sample, CancellationToken.None))
                .Select(stream => stream.Stream)
                .ToArray();

            Assert.Contains(streams, stream => stream.Type == MediaBrowser.Model.Entities.MediaStreamType.Video && stream.Codec == "h264");
            Assert.Contains(streams, stream => stream.Type == MediaBrowser.Model.Entities.MediaStreamType.Audio && stream.Codec == "aac");
        }
        finally
        {
            try
            {
                Directory.Delete(directory, recursive: true);
            }
            catch (Exception)
            {
            }
        }
    }

    [Fact]
    public async Task FfprobeRunner_ThrowsOperationCanceledWhenTokenIsAlreadyCanceled()
    {
        using var cts = new CancellationTokenSource();
        cts.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            new FfprobeRunner("nonexistent-ffprobe").ProbeAsync("sample.m2ts", cts.Token));
    }

    [Fact]
    public async Task FfprobeRunner_ThrowsOperationCanceledWhenCanceledWhileProcessRuns()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), "faststrm-ffprobe-cancel-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDir);
        try
        {
            string scriptPath;
            if (OperatingSystem.IsWindows())
            {
                scriptPath = Path.Combine(tempDir, "fake-ffprobe.cmd");
                File.WriteAllText(scriptPath, "@echo off\r\nping -n 10 127.0.0.1 >nul\r\n");
            }
            else
            {
                scriptPath = Path.Combine(tempDir, "fake-ffprobe.sh");
                File.WriteAllText(scriptPath, "#!/bin/sh\nsleep 10\n");
                File.SetUnixFileMode(
                    scriptPath,
                    UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            }

            using var cts = new CancellationTokenSource(TimeSpan.FromMilliseconds(150));
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
                new FfprobeRunner(scriptPath).ProbeAsync("sample.m2ts", cts.Token).WaitAsync(TimeSpan.FromSeconds(5)));
        }
        finally
        {
            try
            {
                Directory.Delete(tempDir, recursive: true);
            }
            catch (Exception)
            {
            }
        }
    }

    private static string? FindFfprobe()
    {
        var name = OperatingSystem.IsWindows() ? "ffprobe.exe" : "ffprobe";
        var path = Environment.GetEnvironmentVariable("PATH") ?? string.Empty;
        foreach (var directory in path.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
        {
            try
            {
                var candidate = Path.Combine(directory, name);
                if (File.Exists(candidate))
                {
                    return candidate;
                }
            }
            catch (Exception)
            {
            }
        }

        return null;
    }

    private sealed class RangeHandler : HttpMessageHandler
    {
        private readonly byte[] _data;

        public RangeHandler(byte[] data)
        {
            _data = data;
        }

        public bool IgnoreRange { get; set; }

        public bool ReturnHtml { get; set; }

                public bool Return200ForOneByteRange { get; set; }

        public bool VaryLastModified { get; set; }

        public int MaxResponseBytes { get; set; } = int.MaxValue;

        public string ETag { get; set; } = "\"fixture\"";

        public int RequestCount { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            => Task.FromResult(SendCore(request));

        protected override HttpResponseMessage Send(HttpRequestMessage request, CancellationToken cancellationToken)
            => SendCore(request);

        private HttpResponseMessage SendCore(HttpRequestMessage request)
        {
            RequestCount++;
            if (ReturnHtml)
            {
                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent("<!doctype html><title>login</title>", System.Text.Encoding.UTF8, "text/html")
                };
            }

            if (IgnoreRange)
            {
                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new ByteArrayContent(_data)
                };
            }

            var range = request.Headers.Range?.Ranges.FirstOrDefault();
            if (range is null)
            {
                return new HttpResponseMessage(HttpStatusCode.BadRequest);
            }

            var start = range.From ?? 0;
            var end = range.To ?? _data.Length - 1;
            end = Math.Min(end, _data.Length - 1);
            end = Math.Min(end, start + MaxResponseBytes - 1);
            var length = checked((int)(end - start + 1));
            var bytes = new byte[length];
            Buffer.BlockCopy(_data, (int)start, bytes, 0, length);

            if (Return200ForOneByteRange && start == 0 && end == 0)
            {
                var oneByte = new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new ByteArrayContent(bytes)
                };
                oneByte.Headers.AcceptRanges.Add("bytes");
                return oneByte;
            }

            var response = new HttpResponseMessage(HttpStatusCode.PartialContent)
            {
                Content = new ByteArrayContent(bytes)
            };
            response.Content.Headers.ContentRange = new ContentRangeHeaderValue(start, end, _data.Length);
            response.Headers.ETag = new EntityTagHeaderValue(ETag);
            if (VaryLastModified)
            {
                response.Content.Headers.LastModified = start == 0 && end == 1023
                    ? DateTimeOffset.UtcNow
                    : new DateTimeOffset(2024, 12, 20, 15, 40, 50, TimeSpan.Zero);
            }

            return response;
        }
    }

    private sealed class ExpiringSignedHandler : HttpMessageHandler
    {
        private readonly byte[] _data;

        private int _generation;

        public ExpiringSignedHandler(byte[] data)
        {
            _data = data;
        }

        public bool Refreshed { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            => Task.FromResult(SendCore(request));

        protected override HttpResponseMessage Send(HttpRequestMessage request, CancellationToken cancellationToken)
            => SendCore(request);

        private HttpResponseMessage SendCore(HttpRequestMessage request)
        {
            var uri = request.RequestUri!;
            if (uri.AbsolutePath == "/image.iso")
            {
                _generation++;
                var redirect = new HttpResponseMessage(HttpStatusCode.Redirect);
                redirect.Headers.Location = new Uri($"/signed?token={_generation}", UriKind.Relative);
                return redirect;
            }

            var range = request.Headers.Range!.Ranges.First();
            if (uri.Query.Contains("token=1", StringComparison.Ordinal) && range.From.GetValueOrDefault() > 0)
            {
                return new HttpResponseMessage(HttpStatusCode.Forbidden);
            }

            var start = range.From!.Value;
            var end = range.To!.Value;
            var bytes = _data.AsSpan((int)start, (int)(end - start + 1)).ToArray();
            var response = new HttpResponseMessage(HttpStatusCode.PartialContent)
            {
                Content = new ByteArrayContent(bytes)
            };
            response.Content.Headers.ContentRange = new ContentRangeHeaderValue(start, end, _data.Length);
            response.Headers.ETag = new EntityTagHeaderValue("\"fixture\"");
            Refreshed = start > 0;
            return response;
        }
    }
}
