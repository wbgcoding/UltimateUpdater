using System.IO;
using static UltimateUpdater.Services.Security.TrustedBinary;

namespace UltimateUpdater.Tests;

/// <summary>A catalog lookup that fails for a reason of its own is retried; a file that is not signed stays refused.</summary>
public class TrustedBinaryRetryTests
{
    private static SignCheck Signed => new(SignVerdict.Signed, "catalog");
    private static SignCheck Busy => new(SignVerdict.Transient, "catalog lookup 0x15");
    private static SignCheck Unsigned => new(SignVerdict.NotSigned, "not signed");

    private static (bool Result, string? Refusal, int Attempts, List<int> Pauses) Run(params SignCheck[] sequence)
    {
        var attempts = 0;
        var pauses = new List<int>();
        var result = SignedWithRetry(
            () => sequence[Math.Min(attempts++, sequence.Length - 1)],
            pauses.Add,
            out var refusal);
        return (result, refusal, attempts, pauses);
    }

    [Fact]
    public void A_transient_failure_followed_by_a_good_verification_is_signed()
    {
        var (result, _, attempts, pauses) = Run(Busy, Busy, Signed);

        Assert.True(result);
        Assert.Equal(3, attempts);
        Assert.Equal([1, 2], pauses);
    }

    [Fact]
    public void A_transient_failure_that_never_clears_is_refused_after_the_last_attempt_with_its_code()
    {
        var (result, refusal, attempts, pauses) = Run(Busy);

        Assert.False(result);
        Assert.Equal(MaxAttempts, attempts);
        Assert.Equal(MaxAttempts - 1, pauses.Count);
        Assert.Contains("0x15", refusal);
        Assert.Contains($"attempt {MaxAttempts} of {MaxAttempts}", refusal);
    }

    [Fact]
    public void A_file_that_is_not_signed_is_refused_at_once_without_a_retry()
    {
        var (result, refusal, attempts, pauses) = Run(Unsigned);

        Assert.False(result);
        Assert.Equal(1, attempts);
        Assert.Empty(pauses);
        Assert.Equal("not signed", refusal);
    }

    [Fact]
    public void An_attempt_that_throws_an_io_error_counts_as_transient_and_a_missing_api_does_not()
    {
        var calls = 0;
        Assert.True(SignedWithRetry(
            () => ++calls == 1 ? throw new IOException("sharing violation") : Signed, _ => { }, out _));
        Assert.Equal(2, calls);

        calls = 0;
        Assert.False(SignedWithRetry(() => { calls++; throw new DllNotFoundException(); }, _ => { }, out var refusal));
        Assert.Equal(1, calls);
        Assert.Equal(nameof(DllNotFoundException), refusal);
    }

    [Fact]
    public void A_busy_catalog_wins_over_the_embedded_answer_of_a_file_that_has_none()
    {
        // Dism.exe is catalog-signed only, so its embedded check says "no signature" on every attempt.
        var check = CheckOnce(() => Busy, () => new SignCheck(SignVerdict.NotSigned, "embedded 0x800B0100"));

        Assert.Equal(SignVerdict.Transient, check.Verdict);
    }

    [Fact]
    public void Not_in_any_catalog_and_no_embedded_signature_is_not_signed()
    {
        var check = CheckOnce(
            () => new SignCheck(SignVerdict.NotSigned, "in no catalog"),
            () => new SignCheck(SignVerdict.NotSigned, "embedded 0x800B0100"));

        Assert.Equal(SignVerdict.NotSigned, check.Verdict);
    }

    [Fact]
    public void Either_form_verifying_is_signed()
    {
        Assert.Equal(SignVerdict.Signed, CheckOnce(() => Signed, () => throw new InvalidOperationException()).Verdict);
        Assert.Equal(SignVerdict.Signed, CheckOnce(() => Busy, () => new SignCheck(SignVerdict.Signed, "embedded")).Verdict);
    }

    [Theory]
    [InlineData(0x800B0100u, "NotSigned")] // TRUST_E_NOSIGNATURE
    [InlineData(0x800B0109u, "NotSigned")] // CERT_E_UNTRUSTEDROOT
    [InlineData(0x80096010u, "NotSigned")] // TRUST_E_BAD_DIGEST
    [InlineData(0x80092003u, "Transient")] // CRYPT_E_FILE_ERROR
    [InlineData(0x00000020u, "Transient")] // sharing violation
    [InlineData(0x000000AAu, "Transient")] // busy
    [InlineData(0x00000000u, "Signed")]
    public void A_trust_result_is_classified_by_what_it_says_about_the_file(uint code, string expected) =>
        Assert.Equal(expected, FromTrustCode(unchecked((int)code), "x").Verdict.ToString());

    [Fact]
    public void A_planted_file_stays_refused_through_the_real_check()
    {
        var path = Path.Combine(Path.GetTempPath(), "uu-unsigned-" + Guid.NewGuid().ToString("N") + ".exe");
        File.WriteAllBytes(path, [0x4D, 0x5A, 0x00, 0x00]);
        try
        {
            Assert.False(IsSigned(path, null, out var refusal));
            Assert.False(string.IsNullOrEmpty(refusal));
        }
        finally
        {
            File.Delete(path);
        }
    }
}
