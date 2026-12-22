
using Microsoft.AspNetCore.Identity;
using System.ComponentModel.DataAnnotations;

namespace BookHaven.Models
{
    public class ApplicationUser : IdentityUser
    {
        public string FullName { get; set; } = string.Empty;

        public DateTime DateRegistered { get; set; } = DateTime.UtcNow;

        // Email verification requirement
        public bool RequiresEmailVerification { get; set; }

        // Registration OTP
        [MaxLength(64)]
        public string? EmailOtpHash { get; set; }

        public DateTime? EmailOtpExpiresAtUtc { get; set; }

        public DateTime? EmailOtpLastSentAtUtc { get; set; }

        public int EmailOtpFailedAttempts { get; set; }

        // OTP resend rate limiting
        public DateTime? EmailOtpSendWindowStartedAtUtc { get; set; }

        public int EmailOtpSendCount { get; set; }

        // Password recovery rate limiting
        public DateTime? PasswordResetLastRequestedAtUtc { get; set; }

        public DateTime? PasswordResetWindowStartedAtUtc { get; set; }

        public int PasswordResetRequestCount { get; set; }

        // Shopping cart
        public ICollection<CartItem> CartItems { get; set; }
            = new List<CartItem>();

        // Customer orders
        public ICollection<Order> Orders { get; set; }
            = new List<Order>();
    }
}
