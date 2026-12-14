using System.IO.Compression;

if (args.Length != 2)
{
    Console.Error.WriteLine("Usage: FastSTRM.EmbedTool <source-assembly> <destination-resource>");
    return 2;
}

try
{
    byte[] compressedBytes;
    using (var input = File.OpenRead(args[0]))
    using (var buffer = new MemoryStream())
    {
        using (var brotli = new BrotliStream(buffer, CompressionLevel.SmallestSize, leaveOpen: true))
        {
            input.CopyTo(brotli);
        }

        compressedBytes = buffer.ToArray();
    }

    var destination = Path.GetDirectoryName(args[1]);
    if (!string.IsNullOrEmpty(destination))
    {
        Directory.CreateDirectory(destination);
    }

    // Keep the timestamp stable when the compressed content did not change so that
    // incremental builds do not see the embedded resource as modified.
    if (!File.Exists(args[1]) || !File.ReadAllBytes(args[1]).AsSpan().SequenceEqual(compressedBytes))
    {
        File.WriteAllBytes(args[1], compressedBytes);
    }

    return 0;
}
catch (Exception exception)
{
    Console.Error.WriteLine(exception.Message);
    return 1;
}
