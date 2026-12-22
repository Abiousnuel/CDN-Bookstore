
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using BookHaven.Models;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Authorization;

namespace BookHaven.Services
{
    public enum OtpSendResult
    {
        Sent,
        RateLimited,
        Unavailable,
        DeliveryFailed
    }

    public class OtpService
    {
        private readonly UserManager<ApplicationUser> _userManager;
        private readonly EmailService _emailService;
        private readonly IConfiguration _configuration;
        private readonly ILogger<OtpService> _logger;

        private const int MaxAttempts = 5;
        private const int MaxDailySends = 5;

        private static readonly TimeSpan OtpLifetime =
            TimeSpan.FromMinutes(5);

        private static readonly TimeSpan ResendCooldown =
            TimeSpan.FromSeconds(60);

        public OtpService(
            UserManager<ApplicationUser> userManager,
            EmailService emailService,
            IConfiguration configuration,
            ILogger<OtpService> logger)
        {
            _userManager = userManager;
            _emailService = emailService;
            _configuration = configuration;
            _logger = logger;
        }

        // PROTECT THE OTP
        private byte[] ComputeHash(
            ApplicationUser user,
            string code)
        {
            var configuredKey =
                _configuration["Otp:SigningKey"];

            if (string.IsNullOrWhiteSpace(configuredKey))
            {
                throw new InvalidOperationException(
                    "OTP signing key is missing.");
            }

            var key = Convert.FromBase64String(configuredKey);

            if (key.Length != 32)
            {
                throw new InvalidOperationException(
                    "Invalid OTP signing key.");
            }

            var payload = Encoding.UTF8.GetBytes(
                $"registration:{user.Id}:{user.NormalizedEmail}:{code}");

            return HMACSHA256.HashData(key, payload);
        }

        // GENERATE AND SEND OTP
        public async Task<OtpSendResult> SendRegistrationOtpAsync(
    ApplicationUser user,
    bool allowExistingAccount = false)
        {
            var email = user.Email;

            if (string.IsNullOrWhiteSpace(email) ||
    user.EmailConfirmed ||
    (!user.RequiresEmailVerification && !allowExistingAccount))
            {
                return OtpSendResult.Unavailable;
            }

            var now = DateTime.UtcNow;

            // RESEND COOLDOWN
            if (user.EmailOtpLastSentAtUtc.HasValue &&
                now - user.EmailOtpLastSentAtUtc.Value
                    < ResendCooldown)
            {
                return OtpSendResult.RateLimited;
            }

            // RESET THE DAILY SEND WINDOW
            if (!user.EmailOtpSendWindowStartedAtUtc.HasValue ||
                now - user.EmailOtpSendWindowStartedAtUtc.Value
                    >= TimeSpan.FromHours(24))
            {
                user.EmailOtpSendWindowStartedAtUtc = now;
                user.EmailOtpSendCount = 0;
            }

            if (user.EmailOtpSendCount >= MaxDailySends)
            {
                return OtpSendResult.RateLimited;
            }

            // GENERATE A SECURE 6-DIGIT CODE
            var otp = RandomNumberGenerator
                .GetInt32(0, 1000000)
                .ToString("D6", CultureInfo.InvariantCulture);

            // STORE THE HASH, NOT THE ACTUAL OTP
            user.EmailOtpHash =
                Convert.ToHexString(ComputeHash(user, otp));

            user.EmailOtpExpiresAtUtc =
                now.Add(OtpLifetime);

            user.EmailOtpLastSentAtUtc = now;

            user.EmailOtpFailedAttempts = 0;

            user.EmailOtpSendCount++;

            var result =
                await _userManager.UpdateAsync(user);

            if (!result.Succeeded)
            {
                return OtpSendResult.Unavailable;
            }

            // SEND THE OTP BY EMAIL
            try
            {
                var message = $"""
                    Welcome to Christ Dominion Network!

                    Your email verification code is:

                    {otp}

                    This code expires in 5 minutes.

                    If you did not request this code,
                    please ignore this email.

                    Do not share this code with anyone.

                    Christ Dominion Network
                    Read. Learn. Grow.
                    """;

                await _emailService.SendEmailAsync(
                    email,
                    "CDN Email Verification Code",
                    message);

                return OtpSendResult.Sent;
            }
            catch (Exception ex)
            {
                _logger.LogWarning(
                    "Registration email delivery failed: {ErrorType}",
                    ex.GetType().Name);

                return OtpSendResult.DeliveryFailed;
            }
        }

        // VERIFY REGISTRATION OTP
       public async Task<bool> VerifyRegistrationOtpAsync(
    ApplicationUser user,
    string? code,
    bool allowExistingAccount = false)
        {
            if (user.EmailConfirmed ||
                (!user.RequiresEmailVerification && !allowExistingAccount) ||
                string.IsNullOrWhiteSpace(user.EmailOtpHash) ||
                !user.EmailOtpExpiresAtUtc.HasValue)
            {
                return false;
            }

            // CHECK EXPIRATION
            if (DateTime.UtcNow >=
                user.EmailOtpExpiresAtUtc.Value)
            {
                return false;
            }

            // CHECK ATTEMPT LIMIT
            if (user.EmailOtpFailedAttempts >= MaxAttempts)
            {
                return false;
            }

            var valid = false;

            if (!string.IsNullOrWhiteSpace(code) &&
                code.Length == 6 &&
                code.All(c => c >= '0' && c <= '9'))
            {
                var submittedHash = ComputeHash(user, code);

                var storedHash =
                    Convert.FromHexString(user.EmailOtpHash);

                valid = CryptographicOperations.FixedTimeEquals(
                    submittedHash,
                    storedHash);
            }

            // HANDLE INCORRECT CODE
            if (!valid)
            {
                user.EmailOtpFailedAttempts++;

                if (user.EmailOtpFailedAttempts >= MaxAttempts)
                {
                    user.EmailOtpHash = null;
                    user.EmailOtpExpiresAtUtc = null;
                }

                await _userManager.UpdateAsync(user);

                return false;
            }

            // CONFIRM EMAIL ADDRESS
            user.EmailConfirmed = true;

            user.RequiresEmailVerification = false;

            // INVALIDATE THE USED OTP
            user.EmailOtpHash = null;
            user.EmailOtpExpiresAtUtc = null;
            user.EmailOtpFailedAttempts = 0;

            var result =
                await _userManager.UpdateAsync(user);

            return result.Succeeded;
        }
    }
}
