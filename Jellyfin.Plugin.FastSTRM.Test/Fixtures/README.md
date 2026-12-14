# ISO test fixture

`bluray-fixture.iso` is a synthetic UDF 2.60 image used by `IsoImageTests`. It contains:

- a two-second H.264 video and AAC audio MPEG-TS clip at `BDMV/STREAM/00000.M2TS`;
- a small synthetic `BDMV/PLAYLIST/00000.MPLS` declaring one video and one English audio stream, a 60-second duration, and one chapter at 30 seconds.

It was generated with ffmpeg's `testsrc`/`sine` sources and pycdlib 1.23; no copyrighted disc content is included. Regenerate it with any UDF writer as long as the playlist and clip names stay the same.
