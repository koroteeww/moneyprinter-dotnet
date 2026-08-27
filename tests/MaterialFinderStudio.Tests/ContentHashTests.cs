using System.Security.Cryptography;
using Xunit;

namespace MaterialFinderStudio.Tests;

public class ContentHashTests
{
    [Fact]
    public async Task Sha256IsDeterministic()
    {
        var filePath = Path.Combine(Path.GetTempPath(), "mfs-tests", $"hash-{Guid.NewGuid():N}.bin");
        Directory.CreateDirectory(Path.GetDirectoryName(filePath)!);
        await File.WriteAllBytesAsync(filePath, new byte[] { 0x11, 0x22, 0x33, 0x44 });

        var otherFilePath = Path.Combine(Path.GetTempPath(), "mfs-tests", $"hash-{Guid.NewGuid():N}.bin");
        await File.WriteAllBytesAsync(otherFilePath, new byte[] { 0x11, 0x22, 0x33, 0x45 });

        try
        {
            string firstHash;
            await using (var fs = File.OpenRead(filePath))
                firstHash = Convert.ToHexString(await SHA256.HashDataAsync(fs, CancellationToken.None)).ToLowerInvariant();

            string secondHash;
            await using (var fs = File.OpenRead(filePath))
                secondHash = Convert.ToHexString(await SHA256.HashDataAsync(fs, CancellationToken.None)).ToLowerInvariant();

            // Same content hashed twice -> identical lowercase hex.
            Assert.Equal(firstHash, secondHash);
            Assert.Equal(64, firstHash.Length);
            Assert.Matches("^[0-9a-f]{64}$", firstHash);

            // Different content -> different hash.
            string otherHash;
            await using (var fs = File.OpenRead(otherFilePath))
                otherHash = Convert.ToHexString(await SHA256.HashDataAsync(fs, CancellationToken.None)).ToLowerInvariant();

            Assert.NotEqual(firstHash, otherHash);
        }
        finally
        {
            File.Delete(filePath);
            File.Delete(otherFilePath);
        }
    }
}
