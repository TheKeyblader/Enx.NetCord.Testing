using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using Enx.NetCord.Testing.Interactions.Http;
using NetCord.Rest;
using Xunit;

namespace Enx.NetCord.Testing.Tests.Interactions.Http;

/// <summary>
/// The key pair of a fake (ADR 0010): derived from the application ID, and accepted by the verifier a bot runs, <see cref="HttpEventValidator"/>
/// (libsodium).
/// </summary>
public sealed class InteractionSigningKeyTests
{
    private const ulong ApplicationId = 1234567890123456789;

    private const string Timestamp = "1767225600";

    private const string Body = """
        {"id":"1300000000000000001","application_id":"1234567890123456789","type":2,"token":"aW50ZXJhY3Rpb24","version":1,"guild_id":"1300000000000000002","channel_id":"1300000000000000003","locale":"fr","data":{"id":"1300000000000000004","name":"écho","type":1,"options":[{"name":"text","type":3,"value":"déjà vu 🎉"}]}}
        """;

    private static byte[] BodyBytes => Encoding.UTF8.GetBytes(Body);

    [Fact]
    public void Sign_RealisticInteraction_IsAcceptedByTheVerifierOfNetCord()
    {
        var key = InteractionSigningKey.ForApplication(ApplicationId);

        var signature = key.Sign(Timestamp, BodyBytes);

        Assert.Matches("^[0-9a-f]{128}$", signature);
        Assert.True(new HttpEventValidator(key.PublicKey).Validate(signature, Timestamp, BodyBytes));
    }

    // The highest byte of a public key is zero about once in 128, the sign bit aside: a wrong padding would show only there.
    [Theory]
    [InlineData(68, "00")]
    [InlineData(104, "80")] // The sign bit of x, set on a zero byte.
    public void PublicKey_HighestByteZero_IsPaddedAndAcceptedByTheVerifierOfNetCord(int offset, string highestByte)
    {
        var key = InteractionSigningKey.ForApplication(ApplicationId + (ulong)offset);

        Assert.Equal(64, key.PublicKey.Length);
        Assert.EndsWith(highestByte, key.PublicKey, StringComparison.Ordinal);
        Assert.True(new HttpEventValidator(key.PublicKey).Validate(key.Sign(Timestamp, BodyBytes), Timestamp, BodyBytes));
    }

    // The same for R, the first half of the signature: this timestamp gives one whose highest byte is zero.
    [Fact]
    public void Sign_HighestByteOfRZero_IsPaddedAndAcceptedByTheVerifierOfNetCord()
    {
        const string timestamp = "1767225737";
        var key = InteractionSigningKey.ForApplication(ApplicationId);

        var signature = key.Sign(timestamp, []);

        Assert.Equal(128, signature.Length);
        Assert.Equal("00", signature[62..64]);
        Assert.True(new HttpEventValidator(key.PublicKey).Validate(signature, timestamp, []));
    }

    // Many sizes of body. Some of these S have a zero highest byte; no R and no public key has one, the two tests above cover them.
    [Fact]
    public void Sign_ManyKeysAndBodies_IsAcceptedByTheVerifierOfNetCord()
    {
        for (var i = 0; i < 64; i++)
        {
            var key = InteractionSigningKey.ForApplication(ApplicationId + (ulong)i);
            var timestamp = (1767225600 + i).ToString(CultureInfo.InvariantCulture);
            var body = BodyBytes.AsSpan(0, i * 4);

            Assert.True(new HttpEventValidator(key.PublicKey).Validate(key.Sign(timestamp, body), timestamp, body), $"Signature {i}.");
        }
    }

    [Theory]
    [InlineData("body")]
    [InlineData("timestamp")]
    [InlineData("signature R")]
    [InlineData("signature S")]
    public void Sign_OneByteChanged_IsRefusedByTheVerifierOfNetCord(string changed)
    {
        var key = InteractionSigningKey.ForApplication(ApplicationId);
        var body = BodyBytes;
        var timestamp = Encoding.UTF8.GetBytes(Timestamp);
        var signature = Convert.FromHexString(key.Sign(Timestamp, body));
        var validator = new HttpEventValidator(key.PublicKey);
        Assert.True(validator.Validate(signature, timestamp, body));

        var (bytes, index) = changed switch
        {
            "body" => (body, body.Length / 2),
            "timestamp" => (timestamp, timestamp.Length - 1),
            "signature R" => (signature, 0),
            _ => (signature, 32),
        };
        bytes[index] ^= 1;

        Assert.False(validator.Validate(signature, timestamp, body));
    }

    [Fact]
    public void Sign_ForeignKey_IsWellFormedAndRefusedWithTheKeyOfTheFake()
    {
        var key = InteractionSigningKey.ForApplication(ApplicationId);
        var foreign = InteractionSigningKey.ForeignTo(ApplicationId);

        var signature = foreign.Sign(Timestamp, BodyBytes);

        Assert.NotEqual(key.PublicKey, foreign.PublicKey);
        Assert.True(new HttpEventValidator(foreign.PublicKey).Validate(signature, Timestamp, BodyBytes));
        Assert.False(new HttpEventValidator(key.PublicKey).Validate(signature, Timestamp, BodyBytes));
    }

    [Fact]
    public void ForApplication_SameId_GivesTheSameKeyAndTheSameSignature()
    {
        var first = InteractionSigningKey.ForApplication(ApplicationId);
        var second = InteractionSigningKey.ForApplication(ApplicationId);

        Assert.Matches("^[0-9a-f]{64}$", first.PublicKey);
        Assert.Equal(first.PublicKey, second.PublicKey);
        Assert.Equal(first.Sign(Timestamp, BodyBytes), second.Sign(Timestamp, BodyBytes));
        Assert.Equal(first.Sign(Timestamp, BodyBytes), first.Sign(Timestamp, BodyBytes));
    }

    [Fact]
    public void ForApplication_TwoIds_GivesTwoKeys() =>
        Assert.NotEqual(
            InteractionSigningKey.ForApplication(ApplicationId).PublicKey,
            InteractionSigningKey.ForApplication(ApplicationId + 1).PublicKey
        );

    // The formula is a promise to the users who copy the key into a configuration: a change of it is a new version.
    [Theory]
    [InlineData(false, "Enx.NetCord.Testing/ed25519/v1/1234567890123456789")]
    [InlineData(true, "Enx.NetCord.Testing/ed25519/v1/1234567890123456789/invalid")]
    public void PublicKey_ApplicationId_ComesFromTheDocumentedSeed(bool foreign, string seedText)
    {
        var key = foreign ? InteractionSigningKey.ForeignTo(ApplicationId) : InteractionSigningKey.ForApplication(ApplicationId);

        var expected = Ed25519.CreateKey(SHA256.HashData(Encoding.UTF8.GetBytes(seedText)));

        Assert.Equal(Convert.ToHexStringLower(expected.PublicKey), key.PublicKey);
    }
}
