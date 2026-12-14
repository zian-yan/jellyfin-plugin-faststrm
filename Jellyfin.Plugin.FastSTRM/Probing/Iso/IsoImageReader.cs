using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using DiscUtils.Udf;

namespace FastSTRM.Probing.Iso;

internal sealed class IsoImage : IDisposable
{
    private readonly UdfReader _fileSystem;

    private readonly IsoSourceStream _sourceStream;

    internal IsoImage(UdfReader fileSystem, IsoSourceStream sourceStream, BlurayPlaylist playlist, IReadOnlyList<string> clipPaths)
    {
        _fileSystem = fileSystem;
        _sourceStream = sourceStream;
        Playlist = playlist;
        ClipPaths = clipPaths;
    }

    internal BlurayPlaylist Playlist { get; }

    internal IReadOnlyList<string> ClipPaths { get; }

    internal Stream OpenClip(string path) => _fileSystem.OpenFile(path, FileMode.Open, FileAccess.Read);

    public void Dispose()
    {
        try
        {
            _fileSystem.Dispose();
        }
        finally
        {
            _sourceStream.Dispose();
        }
    }
}

/// <summary>
/// Reads the UDF file system and the BDMV playlists out of an ISO image. Only Blu-ray
/// structure is understood; anything else is reported as an unsupported image.
/// </summary>
internal static class IsoImageReader
{
    private const int MaxPlaylistCount = 128;

    private const int MaxPlaylistBytes = 1024 * 1024;

    private const int MaxClipCount = 128;

    private const double MovieMinSeconds = 20 * 60;

    private const double MovieMaxSeconds = 4 * 60 * 60;

    private const double DurationToleranceSeconds = 3;

    internal static IsoImage Open(
        IIsoByteSource source,
        double? preferredDurationSeconds,
        CancellationToken cancellationToken)
    {
        var stream = new IsoSourceStream(source, cancellationToken);
        UdfReader? fileSystem = null;
        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            stream.Position = 0;
            if (!UdfReader.Detect(stream))
            {
                throw new IsoProbeException(IsoProbeStatus.UnsupportedImage, "The image does not contain a UDF file system.");
            }

            stream.Position = 0;
            fileSystem = new UdfReader(stream, 2048);
            var playlistDirectory = FindPlaylistDirectory(fileSystem);
            if (playlistDirectory is null)
            {
                throw new IsoProbeException(IsoProbeStatus.UnsupportedImage, "The image has no BDMV/PLAYLIST directory.");
            }

            BlurayPlaylist? best = null;
            var playlistFiles = fileSystem
                .GetFiles(playlistDirectory, "*.mpls", SearchOption.TopDirectoryOnly)
                .OrderBy(path => path, StringComparer.OrdinalIgnoreCase)
                .Take(MaxPlaylistCount)
                .ToArray();

            if (playlistFiles.Length == 0)
            {
                throw new IsoProbeException(IsoProbeStatus.UnsupportedImage, "The image has no Blu-ray playlists.");
            }

            foreach (var playlistPath in playlistFiles)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var bytes = ReadFileCapped(fileSystem, playlistPath, MaxPlaylistBytes);
                var playlist = BlurayMplsParser.Parse(GetFileName(playlistPath), bytes);
                if (playlist is not null && IsBetterPlaylist(playlist, best, preferredDurationSeconds))
                {
                    best = playlist;
                }
            }

            if (best is null)
            {
                throw new IsoProbeException(IsoProbeStatus.UnsupportedImage, "No readable Blu-ray playlist was found.");
            }

            var streamDirectory = FindStreamDirectory(fileSystem, playlistDirectory);
            if (streamDirectory is null)
            {
                throw new IsoProbeException(IsoProbeStatus.UnsupportedImage, "The image has no BDMV/STREAM directory.");
            }

            var clipPaths = new List<string>();
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var clipName in best.ClipFileNames)
            {
                if (clipPaths.Count >= MaxClipCount)
                {
                    break;
                }

                var candidate = CombineFileSystemPath(streamDirectory, clipName);
                if (!seen.Add(candidate))
                {
                    continue;
                }

                try
                {
                    if (fileSystem.FileExists(candidate))
                    {
                        clipPaths.Add(candidate);
                    }
                }
                catch (Exception)
                {
                    // A playlist may reference an optional angle or a file not present in this release.
                }
            }

            if (clipPaths.Count == 0)
            {
                throw new IsoProbeException(IsoProbeStatus.UnsupportedImage, "The main playlist does not resolve to any clip in this image.");
            }

            return new IsoImage(fileSystem, stream, best, clipPaths);
        }
        catch (IsoProbeException)
        {
            fileSystem?.Dispose();
            stream.Dispose();
            throw;
        }
        catch (OperationCanceledException)
        {
            fileSystem?.Dispose();
            stream.Dispose();
            throw;
        }
        catch (Exception ex)
        {
            fileSystem?.Dispose();
            stream.Dispose();
            throw new IsoProbeException(IsoProbeStatus.InvalidData, "The ISO structure could not be read: " + ex.Message);
        }
    }

    private static string? FindPlaylistDirectory(DiscUtils.DiscFileSystem fileSystem)
    {
        var candidates = new List<string>
        {
            "BDMV/PLAYLIST",
            "/BDMV/PLAYLIST",
            "BDMV\\PLAYLIST",
            "\\BDMV\\PLAYLIST",
            "PLAYLIST",
            "/PLAYLIST"
        };

        try
        {
            foreach (var directory in fileSystem.GetDirectories(@"\", "*", SearchOption.TopDirectoryOnly))
            {
                var trimmed = directory.TrimEnd('\\', '/');
                candidates.Add(trimmed + "/BDMV/PLAYLIST");
                candidates.Add(trimmed + "\\BDMV\\PLAYLIST");
            }
        }
        catch (Exception)
        {
            // The root may not enumerate cleanly on unusual UDF images; the known paths still apply.
        }

        foreach (var candidate in candidates)
        {
            try
            {
                if (fileSystem.DirectoryExists(candidate))
                {
                    return candidate;
                }
            }
            catch (Exception)
            {
                // Try the next path spelling.
            }
        }

        return null;
    }

    private static string? FindStreamDirectory(DiscUtils.DiscFileSystem fileSystem, string playlistDirectory)
    {
        var normalized = playlistDirectory.Replace('\\', '/').TrimEnd('/');
        var bdmv = normalized.EndsWith("/PLAYLIST", StringComparison.OrdinalIgnoreCase)
            ? normalized[..^"/PLAYLIST".Length]
            : normalized;
        var separator = playlistDirectory.Contains('\\', StringComparison.Ordinal) ? "\\" : "/";
        var candidate = bdmv.Replace("/", separator) + separator + "STREAM";
        try
        {
            return fileSystem.DirectoryExists(candidate) ? candidate : null;
        }
        catch (Exception)
        {
            return null;
        }
    }

    private static byte[] ReadFileCapped(DiscUtils.DiscFileSystem fileSystem, string path, int maxBytes)
    {
        var length = fileSystem.GetFileLength(path);
        if (length < 0 || length > maxBytes)
        {
            throw new IsoProbeException(IsoProbeStatus.InvalidData, "A Blu-ray playlist is larger than the allowed size.");
        }

        using var input = fileSystem.OpenFile(path, FileMode.Open, FileAccess.Read);
        var buffer = new byte[(int)length];
        var total = 0;
        while (total < buffer.Length)
        {
            var read = input.Read(buffer, total, buffer.Length - total);
            if (read <= 0)
            {
                throw new IsoProbeException(IsoProbeStatus.InvalidData, "A Blu-ray playlist ended early.");
            }

            total += read;
        }

        return buffer;
    }

    private static bool IsBetterPlaylist(BlurayPlaylist candidate, BlurayPlaylist? current, double? preferredDurationSeconds)
    {
        if (current is null)
        {
            return true;
        }

        if (preferredDurationSeconds.HasValue)
        {
            var candidateDelta = Math.Abs(candidate.TotalLengthSeconds - preferredDurationSeconds.Value);
            var currentDelta = Math.Abs(current.TotalLengthSeconds - preferredDurationSeconds.Value);
            if (Math.Abs(candidateDelta - currentDelta) > DurationToleranceSeconds)
            {
                return candidateDelta < currentDelta;
            }
        }

        var candidateMovie = IsMovie(candidate);
        var currentMovie = IsMovie(current);
        if (candidateMovie != currentMovie)
        {
            return candidateMovie;
        }

        var candidateScore = StreamScore(candidate);
        var currentScore = StreamScore(current);
        if (candidateScore != currentScore)
        {
            return candidateScore > currentScore;
        }

        if (Math.Abs(candidate.TotalLengthSeconds - current.TotalLengthSeconds) > DurationToleranceSeconds)
        {
            return candidate.TotalLengthSeconds > current.TotalLengthSeconds;
        }

        return string.Compare(candidate.Name, current.Name, StringComparison.OrdinalIgnoreCase) < 0;
    }

    private static bool IsMovie(BlurayPlaylist playlist)
        => playlist.TotalLengthSeconds >= MovieMinSeconds && playlist.TotalLengthSeconds <= MovieMaxSeconds;

    private static int StreamScore(BlurayPlaylist playlist)
        => playlist.SubtitleStreamCount * 100 + playlist.AudioStreamCount * 10 + playlist.VideoStreamCount;

    private static string CombineFileSystemPath(string directory, string fileName)
    {
        var separator = directory.Contains('\\', StringComparison.Ordinal) ? "\\" : "/";
        return directory.TrimEnd('\\', '/') + separator + fileName;
    }

    private static string GetFileName(string path)
    {
        var separator = path.LastIndexOfAny(new[] { '/', '\\' });
        return separator >= 0 ? path[(separator + 1)..] : path;
    }
}
