using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;

namespace FastSTRM.Probing.Iso;

internal static class BlurayMplsParser
{
    private const int MaxClips = 512;

    private const int MaxStreams = 256;

    private const int MaxChapters = 2048;

    internal static BlurayPlaylist? Parse(string playlistName, byte[] data)
    {
        try
        {
            if (data is null || data.Length < 64)
            {
                return null;
            }

            var cursor = new Cursor(data);
            var fileType = cursor.ReadAscii(8);
            if (!string.Equals(fileType, "MPLS0100", StringComparison.Ordinal)
                && !string.Equals(fileType, "MPLS0200", StringComparison.Ordinal)
                && !string.Equals(fileType, "MPLS0300", StringComparison.Ordinal))
            {
                return null;
            }

            var playlistOffset = cursor.ReadInt32();
            var chapterOffset = cursor.ReadInt32();
            cursor.Skip(4);

            if (playlistOffset < 0 || playlistOffset >= data.Length)
            {
                return null;
            }

            cursor.Position = playlistOffset;
            cursor.Skip(4);
            cursor.Skip(2);
            var clipCount = cursor.ReadUInt16();
            cursor.Skip(2);
            if (clipCount <= 0 || clipCount > MaxClips)
            {
                return null;
            }

            var result = new BlurayPlaylist { Name = playlistName };
            var streams = new Dictionary<int, BlurayPlaylistStream>();
            var clipTimings = new List<ClipTiming>(clipCount);
            var streamOrder = 0;

            for (var clipIndex = 0; clipIndex < clipCount; clipIndex++)
            {
                var blockStart = cursor.Position;
                var blockLength = cursor.ReadUInt16();
                if (blockLength < 20 || cursor.Position + blockLength - 2 > data.Length)
                {
                    return null;
                }

                var clipName = cursor.ReadAscii(5);
                var clipType = cursor.ReadAscii(4);
                cursor.Skip(1);
                var multiAngle = (cursor.ReadByte() >> 4) & 1;
                cursor.Skip(1);

                if (IsSafeClipName(clipName) && IsSafeClipType(clipType))
                {
                    result.ClipFileNames.Add(clipName + "." + clipType.ToLowerInvariant());
                }

                var timeIn = NormalizeTimestamp(cursor.ReadInt32()) / 45000d;
                var timeOut = NormalizeTimestamp(cursor.ReadInt32()) / 45000d;
                var length = Math.Max(0, timeOut - timeIn);
                clipTimings.Add(new ClipTiming(timeIn, result.TotalLengthSeconds, length));
                result.TotalLengthSeconds += length;

                cursor.Skip(12);

                if (multiAngle > 0)
                {
                    var angleCount = cursor.ReadByte();
                    cursor.Skip(1);
                    if (angleCount < 1 || angleCount > 32)
                    {
                        return null;
                    }

                    for (var angle = 1; angle < angleCount; angle++)
                    {
                        cursor.Skip(5 + 4 + 1);
                    }
                }

                cursor.Skip(2); // STN table length
                cursor.Skip(2); // reserved
                var primaryVideoStreams = cursor.ReadByte();
                var primaryAudioStreams = cursor.ReadByte();
                var primaryGraphicsStreams = cursor.ReadByte();
                var secondaryGraphicsStreams = cursor.ReadByte();
                var primaryInteractiveStreams = cursor.ReadByte();
                var secondaryAudioStreams = cursor.ReadByte();
                var secondaryVideoStreams = cursor.ReadByte();
                var dolbyVisionStreams = cursor.ReadByte();
                cursor.Skip(4);

                ReadStreams(cursor, primaryVideoStreams, streams, ref streamOrder, collect: true);
                ReadStreams(cursor, primaryAudioStreams, streams, ref streamOrder, collect: true);
                ReadStreams(cursor, primaryGraphicsStreams, streams, ref streamOrder, collect: true);
                ReadStreams(cursor, secondaryGraphicsStreams, streams, ref streamOrder, collect: false);
                ReadStreams(cursor, primaryInteractiveStreams, streams, ref streamOrder, collect: false);
                ReadStreams(cursor, secondaryAudioStreams, streams, ref streamOrder, collect: false);
                ReadStreams(cursor, secondaryVideoStreams, streams, ref streamOrder, collect: false);
                ReadStreams(cursor, dolbyVisionStreams, streams, ref streamOrder, collect: false);

                cursor.Position = blockStart + blockLength + 2;
                if (cursor.Position > data.Length)
                {
                    return null;
                }
            }

            if (chapterOffset > 0 && chapterOffset + 6 <= data.Length)
            {
                cursor.Position = chapterOffset + 4;
                var chapterCount = cursor.ReadUInt16();
                if (chapterCount > MaxChapters)
                {
                    chapterCount = MaxChapters;
                }

                for (var i = 0; i < chapterCount; i++)
                {
                    if (cursor.Position + 14 > data.Length)
                    {
                        break;
                    }

                    var entryStart = cursor.Position;
                    var entryType = data[entryStart + 1];
                    var clipIndex = BinaryPrimitives.ReadUInt16BigEndian(data.AsSpan(entryStart + 2, 2));
                    var chapterTimestamp = NormalizeTimestamp(unchecked((int)BinaryPrimitives.ReadUInt32BigEndian(data.AsSpan(entryStart + 4, 4))));
                    if (entryType == 1 && clipIndex < clipTimings.Count)
                    {
                        var relative = chapterTimestamp / 45000d - clipTimings[clipIndex].TimeIn
                                       + clipTimings[clipIndex].RelativeTimeIn;
                        if (relative >= 0 && result.TotalLengthSeconds - relative > 1)
                        {
                            result.Chapters.Add(relative);
                        }
                    }

                    cursor.Position = entryStart + 14;
                }
            }

            result.Streams.AddRange(streams.Values.OrderBy(stream => stream.Order));
            result.VideoStreamCount = result.Streams.Count(stream => stream.IsVideo);
            result.AudioStreamCount = result.Streams.Count(stream => stream.IsAudio);
            result.SubtitleStreamCount = result.Streams.Count(stream => stream.IsSubtitle);
            return result;
        }
        catch (InvalidDataException)
        {
            return null;
        }
    }

    private static void ReadStreams(
        Cursor cursor,
        int count,
        Dictionary<int, BlurayPlaylistStream> streams,
        ref int streamOrder,
        bool collect)
    {
        if (count < 0 || count > MaxStreams)
        {
            throw new InvalidDataException();
        }

        for (var i = 0; i < count; i++)
        {
            var stream = ReadStream(cursor);
            if (collect && stream is not null && streams.Count < MaxStreams)
            {
                stream.Order = streamOrder++;
                streams[stream.Pid] = stream;
            }
        }
    }

    private static BlurayPlaylistStream? ReadStream(Cursor cursor)
    {
        var entryLength = cursor.ReadByte();
        var entryStart = cursor.Position;
        var streamType = cursor.ReadByte();
        var pid = 0;
        switch (streamType)
        {
            case 1:
                pid = cursor.ReadUInt16();
                break;
            case 2:
                cursor.Skip(2);
                pid = cursor.ReadUInt16();
                break;
            case 3:
                cursor.Skip(1);
                pid = cursor.ReadUInt16();
                break;
            case 4:
                cursor.Skip(2);
                pid = cursor.ReadUInt16();
                break;
        }

        cursor.Position = entryStart + entryLength;
        var attributesLength = cursor.ReadByte();
        var attributesStart = cursor.Position;
        var codecType = cursor.ReadByte();
        BlurayPlaylistStream? stream = null;

        switch (codecType)
        {
            case 1:
            case 2:
            case 27:
            case 32:
            case 36:
            case 234:
                stream = new BlurayPlaylistStream
                {
                    Pid = pid,
                    StreamType = codecType,
                    Codec = GetCodec(codecType),
                    IsVideo = true
                };
                break;
            case 3:
            case 4:
            case 128:
            case 129:
            case 131:
            case 132:
            case 133:
            case 134:
            case 161:
            case 162:
                cursor.Skip(1);
                stream = new BlurayPlaylistStream
                {
                    Pid = pid,
                    StreamType = codecType,
                    Codec = GetCodec(codecType),
                    Language = cursor.ReadAscii(3),
                    IsAudio = true
                };
                break;
            case 144:
            case 145:
                stream = new BlurayPlaylistStream
                {
                    Pid = pid,
                    StreamType = codecType,
                    Codec = codecType == 144 ? "pgs" : "ig",
                    Language = cursor.ReadAscii(3),
                    IsSubtitle = codecType == 144
                };
                break;
            case 146:
                cursor.Skip(1);
                stream = new BlurayPlaylistStream
                {
                    Pid = pid,
                    StreamType = codecType,
                    Codec = "subtitle",
                    Language = cursor.ReadAscii(3),
                    IsSubtitle = true
                };
                break;
        }

        cursor.Position = attributesStart + attributesLength;
        return stream;
    }

    private static bool IsSafeClipName(string value)
        => value.Length == 5 && value.All(char.IsDigit);

    private static bool IsSafeClipType(string value)
        => string.Equals(value, "m2ts", StringComparison.OrdinalIgnoreCase);

    private static string GetCodec(int streamType)
        => streamType switch
        {
            1 => "mpeg1video",
            2 => "mpeg2video",
            27 => "h264",
            32 => "mvc",
            36 => "hevc",
            234 => "vc1",
            3 => "mp1",
            4 => "mp2",
            128 => "lpcm",
            129 => "ac3",
            131 => "truehd",
            132 => "eac3",
            133 => "dtshd",
            134 => "dtshd_ma",
            161 => "eac3",
            162 => "dtshd_secondary",
            144 => "pgs",
            146 => "text",
            _ => "unknown"
        };

    private static int NormalizeTimestamp(int value)
        => value < 0 ? value & 0x7FFFFFFF : value;

    private sealed class Cursor
    {
        private readonly byte[] _data;

        internal Cursor(byte[] data)
        {
            _data = data;
        }

        internal int Position { get; set; }

        internal byte ReadByte()
        {
            Ensure(1);
            return _data[Position++];
        }

        internal ushort ReadUInt16()
        {
            Ensure(2);
            var value = BinaryPrimitives.ReadUInt16BigEndian(_data.AsSpan(Position, 2));
            Position += 2;
            return value;
        }

        internal int ReadInt32()
        {
            Ensure(4);
            var value = BinaryPrimitives.ReadInt32BigEndian(_data.AsSpan(Position, 4));
            Position += 4;
            return value;
        }

        internal string ReadAscii(int count)
        {
            Ensure(count);
            var value = Encoding.ASCII.GetString(_data, Position, count);
            Position += count;
            return value;
        }

        internal void Skip(int count)
        {
            if (count < 0)
            {
                throw new InvalidDataException();
            }

            Ensure(count);
            Position += count;
        }

        private void Ensure(int count)
        {
            if (Position < 0 || count < 0 || Position > _data.Length - count)
            {
                throw new InvalidDataException();
            }
        }
    }

    private sealed record ClipTiming(double TimeIn, double RelativeTimeIn, double Length);
}
