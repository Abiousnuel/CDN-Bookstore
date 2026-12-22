
using System.Text;
using System.Threading.Channels;
using BookHaven.Models;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.WebUtilities;

namespace BookHaven.Services
{
    public class PasswordResetEmailService : BackgroundService
    {
        private readonly IServiceScopeFactory _scopeFactory;
        private readonly IConfiguration _configuration;
        private readonly IWebHostEnvironment _environment;
        private readonly ILogger<PasswordResetEmailService> _logger;

        private readonly Channel<string> _queue =
            Channel.CreateBounded<string>(
                new BoundedChannelOptions(100)
                {
                    SingleReader = true,
                    SingleWriter = false,
                    FullMode = BoundedChannelFullMode.Wait
                });

        public PasswordResetEmailService(
            IServiceScopeFactory scopeFactory,
            IConfiguration configuration,
            IWebHostEnvironment environment,
            ILogger<PasswordResetEmailService> logger)
        {
            _scopeFactory = scopeFactory;
            _configuration = configuration;
            _environment = environment;
            _logger = logger;
        }

        // QUEUE PASSWORD RESET REQUEST
        public void QueueRequest(string email)
        {
            if (!_queue.Writer.TryWrite(email))
            {
                _logger.LogWarning(
                    "Password reset email queue is full.");
            }
        }

        // PROCESS EMAIL REQUESTS IN BACKGROUND
        protected override async Task ExecuteAsync(
            CancellationToken stoppingToken)
        {
            await foreach (var email in
                _queue.Reader.ReadAllAsync(stoppingToken))
            {
                try
                {
                    await ProcessRequestAsync(
                        email, stoppingToken);
                }
                catch (Exception) when (
                    stoppingToken.IsCancellationRequested)
                {
                    break;
                }
                catch (Exception ex)
                {
                    _logger.LogWarning(
                        "Password reset email failed: {ErrorType}",
                        ex.GetType().Name);
                }
            }
        }

        private async Task ProcessRequestAsync(
            string email,
            CancellationToken cancellationToken)
        {
            using var scope = _scopeFactory.CreateScope();

            var userManager = scope.ServiceProvider
                .GetRequiredService<UserManager<ApplicationUser>>();

            var emailService = scope.ServiceProvider
                .GetRequiredService<EmailService>();

            var user = await userManager.FindByEmailAsync(email);

            // ONLY ALLOW VERIFIED EMAIL ADDRESSES
            if (user == null ||
                !user.EmailConfirmed ||
                string.IsNullOrWhiteSpace(user.Email))
            {
                return;
            }

            // VALIDATE THE TRUSTED WEBSITE ADDRESS
            var configuredUrl =
                _configuration["App:PublicBaseUrl"];

            if (!Uri.TryCreate(
                    configuredUrl,
                    UriKind.Absolute,
                    out var baseUri) ||
                !string.IsNullOrEmpty(baseUri.UserInfo) ||
                !string.IsNullOrEmpty(baseUri.Query) ||
                !string.IsNullOrEmpty(baseUri.Fragment))
            {
                throw new InvalidOperationException(
                    "Invalid public website URL.");
            }

            if (baseUri.Scheme != Uri.UriSchemeHttps &&
                !(_environment.IsDevelopment() &&
                  baseUri.IsLoopback &&
                  baseUri.Scheme == Uri.UriSchemeHttp))
            {
                throw new InvalidOperationException(
                    "Password reset links require HTTPS in production.");
            }

            var now = DateTime.UtcNow;

            // 60-SECOND REQUEST COOLDOWN
            if (user.PasswordResetLastRequestedAtUtc.HasValue &&
                now - user.PasswordResetLastRequestedAtUtc.Value
                    < TimeSpan.FromSeconds(60))
            {
                return;
            }

            // 24-HOUR SEND WINDOW
            if (!user.PasswordResetWindowStartedAtUtc.HasValue ||
                now - user.PasswordResetWindowStartedAtUtc.Value
                    >= TimeSpan.FromHours(24))
            {
                user.PasswordResetWindowStartedAtUtc = now;
                user.PasswordResetRequestCount = 0;
            }

            // MAXIMUM FIVE REQUESTS PER DAY
            if (user.PasswordResetRequestCount >= 5)
            {
                return;
            }

            user.PasswordResetLastRequestedAtUtc = now;
            user.PasswordResetRequestCount++;

            var updateResult = await userManager.UpdateAsync(user);

            if (!updateResult.Succeeded)
            {
                return;
            }

            // GENERATE ASP.NET IDENTITY RESET TOKEN
            var token =
                await userManager.GeneratePasswordResetTokenAsync(user);

            var encodedToken = WebEncoders.Base64UrlEncode(
                Encoding.UTF8.GetBytes(token));

            var resetPage = new Uri(
                baseUri,
                "/Account/ResetPassword");

            var resetLink = QueryHelpers.AddQueryString(
                resetPage.AbsoluteUri,
                new Dictionary<string, string?>
                {
                    ["userId"] = user.Id,
                    ["code"] = encodedToken
                });

            // PASSWORD RESET EMAIL
            var message = $"""
                Christ Dominion Network

                We received a request to reset your account password.

                To create a new password, open the link below:

                {resetLink}

                This link expires in one hour.

                If you did not request a password reset,
                please ignore this email.

                Do not share this link with anyone.

                Christ Dominion Network
                Read. Learn. Grow.
                """;

            await emailService.SendEmailAsync(
                user.Email,
                "Reset Your CDN Password",
                message,
                cancellationToken);
        }
    }
}
