using KunciApp.Services;

namespace KunciApp.Tests;

public sealed class PasswordServiceTests
{
    [Fact]
    public void HashPassword_GeneratesUniqueSaltsAndValidHashes()
    {
        var service = new PasswordService();

        var (hash1, salt1) = service.HashPassword("Rahasia123");
        var (hash2, salt2) = service.HashPassword("Rahasia123");

        Assert.False(string.IsNullOrWhiteSpace(hash1));
        Assert.False(string.IsNullOrWhiteSpace(salt1));
        Assert.NotEqual(salt1, salt2);
        Assert.NotEqual(hash1, hash2);

        Assert.Equal(PasswordService.SaltSizeBytes, Convert.FromBase64String(salt1).Length);
        Assert.Equal(PasswordService.KeySizeBytes, Convert.FromBase64String(hash1).Length);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    public void HashPassword_ThrowsOnNullOrEmpty(string? invalid)
    {
        var service = new PasswordService();

        Assert.ThrowsAny<ArgumentException>(() => service.HashPassword(invalid!));
    }

    [Fact]
    public void VerifyPassword_ValidatesCorrectAndIncorrectPasswords()
    {
        var service = new PasswordService();
        var (hash, salt) = service.HashPassword("KunciAman!9");

        Assert.True(service.VerifyPassword("KunciAman!9", hash, salt));
        Assert.False(service.VerifyPassword("kunciaman!9", hash, salt));
        Assert.False(service.VerifyPassword("WrongPass", hash, salt));
        Assert.False(service.VerifyPassword("", hash, salt));
        Assert.False(service.VerifyPassword(null, hash, salt));
        Assert.False(service.VerifyPassword("KunciAman!9", "not-valid-base64!", salt));
        Assert.False(service.VerifyPassword("KunciAman!9", hash, "not-valid-base64!"));
        Assert.False(service.VerifyPassword("KunciAman!9", "", salt));
        Assert.False(service.VerifyPassword("KunciAman!9", hash, ""));
    }

    [Theory]
    [InlineData(null, false, PasswordStrength.Invalid)]
    [InlineData("", false, PasswordStrength.Invalid)]
    [InlineData("   ", false, PasswordStrength.Invalid)]
    [InlineData("123", false, PasswordStrength.Invalid)]
    [InlineData("abc", false, PasswordStrength.Invalid)]
    [InlineData("1234", true, PasswordStrength.Weak)]
    [InlineData("abcdef", true, PasswordStrength.Weak)]
    [InlineData("Abcd12", true, PasswordStrength.Medium)]
    [InlineData("Abcdef12", true, PasswordStrength.Medium)]
    [InlineData("Abcdef123!", true, PasswordStrength.Strong)]
    public void ValidatePassword_EnforcesMinLengthAndEvaluatesStrength(
        string? candidate,
        bool expectedValid,
        PasswordStrength expectedStrength)
    {
        var service = new PasswordService();

        PasswordValidationResult result = service.ValidatePassword(candidate);
        bool isValid = service.IsValidPassword(candidate, out string? errorMessage);

        Assert.Equal(expectedValid, result.IsValid);
        Assert.Equal(expectedValid, isValid);
        Assert.Equal(expectedStrength, result.Strength);

        if (expectedValid)
        {
            Assert.Null(result.ErrorMessage);
            Assert.Null(errorMessage);
        }
        else
        {
            Assert.False(string.IsNullOrWhiteSpace(result.ErrorMessage));
            Assert.Equal(result.ErrorMessage, errorMessage);
        }
    }

    [Fact]
    public void FailedAttemptCooldown_StartsAtThreeFailuresAndEscalatesUntilReset()
    {
        var time = new TestHelpers.MutableTimeProvider();
        var service = new PasswordService(time);
        var (hash, salt) = service.HashPassword("ParentSecret");

        // 1st and 2nd wrong attempts do not trigger cooldown
        Assert.False(service.VerifyAndTrackAttempt("wrong1", hash, salt));
        Assert.Equal(1, service.FailedAttempts);
        Assert.False(service.IsInCooldown);
        Assert.Equal(TimeSpan.Zero, service.RemainingCooldown);

        Assert.False(service.VerifyAndTrackAttempt("wrong2", hash, salt));
        Assert.Equal(2, service.FailedAttempts);
        Assert.False(service.IsInCooldown);

        // 3rd wrong attempt triggers 15-second cooldown
        Assert.False(service.VerifyAndTrackAttempt("wrong3", hash, salt));
        Assert.Equal(3, service.FailedAttempts);
        Assert.True(service.IsInCooldown);
        Assert.Equal(TimeSpan.FromSeconds(15), service.RemainingCooldown);

        // Even the correct password is rejected while in cooldown
        Assert.False(service.VerifyAndTrackAttempt("ParentSecret", hash, salt));
        Assert.Equal(3, service.FailedAttempts);
        Assert.True(service.IsInCooldown);

        // Advance partially through cooldown
        time.Advance(TimeSpan.FromSeconds(10));
        Assert.True(service.IsInCooldown);
        Assert.Equal(TimeSpan.FromSeconds(5), service.RemainingCooldown);

        // Advance past cooldown
        time.Advance(TimeSpan.FromSeconds(5));
        Assert.False(service.IsInCooldown);
        Assert.Equal(TimeSpan.Zero, service.RemainingCooldown);

        // 4th failure doubles cooldown to 30 seconds
        Assert.False(service.VerifyAndTrackAttempt("wrong4", hash, salt));
        Assert.Equal(4, service.FailedAttempts);
        Assert.True(service.IsInCooldown);
        Assert.Equal(TimeSpan.FromSeconds(30), service.RemainingCooldown);

        // Advance past 30s and verify correct password resets tracking
        time.Advance(TimeSpan.FromSeconds(31));
        Assert.True(service.VerifyAndTrackAttempt("ParentSecret", hash, salt));
        Assert.Equal(0, service.FailedAttempts);
        Assert.False(service.IsInCooldown);
        Assert.Null(service.CooldownUntil);
    }

    [Fact]
    public void RecordFailedAttempt_CapsCooldownAt300SecondsAndResetClearsState()
    {
        var time = new TestHelpers.MutableTimeProvider();
        var service = new PasswordService(time);

        TimeSpan lastDuration = TimeSpan.Zero;
        for (int i = 0; i < 10; i++)
        {
            lastDuration = service.RecordFailedAttempt();
        }

        Assert.Equal(10, service.FailedAttempts);
        Assert.Equal(TimeSpan.FromSeconds(300), lastDuration);
        Assert.True(service.IsInCooldown);

        service.ResetFailedAttempts();

        Assert.Equal(0, service.FailedAttempts);
        Assert.False(service.IsInCooldown);
        Assert.Equal(TimeSpan.Zero, service.RemainingCooldown);
        Assert.Null(service.CooldownUntil);
    }
}
