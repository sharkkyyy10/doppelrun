namespace Doppelrun.Core.Tests;

public sealed class HashingTests
{
    [Fact]
    public void Sha256_of_empty_string_matches_the_known_vector()
    {
        Assert.Equal("e3b0c44298fc1c149afbf4c8996fb92427ae41e4649b934ca495991b7852b855", Hashing.Sha256Hex(""));
    }
}
