
using System.ComponentModel.DataAnnotations;

namespace BookHaven.Models
{
    public enum SupportCategory
    {
        Payment,
        Download,
        Account,
        BookEnquiry,
        General
    }

    public enum SupportStatus
    {
        Open,
        InProgress,
        Resolved,
        Closed
    }

    public class SupportTicket
    {
        public int Id { get; set; }

        [Required]
        [MaxLength(50)]
        public string TicketNumber { get; set; } =
            string.Empty;

        public string? UserId { get; set; }

        public ApplicationUser? User { get; set; }

        [Required]
        [MaxLength(150)]
        public string CustomerName { get; set; } =
            string.Empty;

        [Required]
        [EmailAddress]
        [MaxLength(254)]
        public string Email { get; set; } =
            string.Empty;

        [Required]
        [MaxLength(200)]
        public string Subject { get; set; } =
            string.Empty;

        public SupportCategory Category { get; set; }

        public SupportStatus Status { get; set; } =
            SupportStatus.Open;

        public DateTime DateCreated { get; set; } =
            DateTime.UtcNow;

        public DateTime DateUpdated { get; set; } =
            DateTime.UtcNow;

        public ICollection<SupportTicketMessage> Messages
            { get; set; } = new List<SupportTicketMessage>();
    }
}
