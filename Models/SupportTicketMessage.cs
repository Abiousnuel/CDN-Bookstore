
using System.ComponentModel.DataAnnotations;

namespace BookHaven.Models
{
    public class SupportTicketMessage
    {
        public int Id { get; set; }

        public int SupportTicketId { get; set; }

        public SupportTicket? SupportTicket { get; set; }

        public string? SenderUserId { get; set; }

        public bool IsStaffReply { get; set; }

        [Required]
        [MaxLength(5000)]
        public string Message { get; set; } =
            string.Empty;

        public DateTime DateCreated { get; set; } =
            DateTime.UtcNow;
    }
}
