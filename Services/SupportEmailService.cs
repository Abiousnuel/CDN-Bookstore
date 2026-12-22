
using BookHaven.Models;

namespace BookHaven.Services
{
    public class SupportEmailService
    {
        private readonly EmailService _emailService;
        private readonly IConfiguration _configuration;
        private readonly ILogger<SupportEmailService> _logger;

        public SupportEmailService(
            EmailService emailService,
            IConfiguration configuration,
            ILogger<SupportEmailService> logger)
        {
            _emailService = emailService;
            _configuration = configuration;
            _logger = logger;
        }

        // NOTIFY ADMIN ABOUT A NEW SUPPORT TICKET
        public async Task NotifyNewTicketAsync(
            SupportTicket ticket,
            bool customerEmailVerified,
            CancellationToken cancellationToken = default)
        {
            var supportEmail =
                _configuration["Support:Email"];

            if (!string.IsNullOrWhiteSpace(supportEmail))
            {
                var adminSubject =
                    $"New Support Ticket - {ticket.TicketNumber}";

                var adminMessage = $"""
                    A new customer support request has been submitted.

                    Ticket: {ticket.TicketNumber}
                    Category: {ticket.Category}
                    Subject: {ticket.Subject}
                    Status: {ticket.Status}

                    Please log in to the CDN Administrator Dashboard
                    to review the ticket and respond.

                    Christ Dominion Network
                    """;

                await SendSafelyAsync(
                    supportEmail,
                    adminSubject,
                    adminMessage,
                    ticket.Id,
                    cancellationToken);
            }
            else
            {
                _logger.LogWarning(
                    "Support email configuration is missing.");
            }

            // Only send automatic confirmation emails
            // to customers with verified email addresses.
            if (customerEmailVerified)
            {
                var customerSubject =
                    $"Support Request Received - {ticket.TicketNumber}";

                var customerMessage = $"""
                    Hello {ticket.CustomerName},

                    Thank you for contacting Christ Dominion Network.

                    Your support request has been received.

                    Ticket Number: {ticket.TicketNumber}
                    Subject: {ticket.Subject}
                    Status: Open

                    Our support team will review your request.

                    You can track your ticket through the
                    Customer Support Centre on our website.

                    Kind regards,
                    CDN Support Team
                    """;

                await SendSafelyAsync(
                    ticket.Email,
                    customerSubject,
                    customerMessage,
                    ticket.Id,
                    cancellationToken);
            }
        }

        // NOTIFY CUSTOMER ABOUT AN ADMIN REPLY
        public async Task NotifyReplyAsync(
            SupportTicket ticket,
            string reply,
            CancellationToken cancellationToken = default)
        {
            var supportEmail =
                _configuration["Support:Email"];

            var subject =
                $"Support Ticket Update - {ticket.TicketNumber}";

            var message = $"""
                Hello {ticket.CustomerName},

                Our support team has responded to your request.

                Ticket Number: {ticket.TicketNumber}
                Subject: {ticket.Subject}
                Status: {ticket.Status}

                Response:
                {reply}

                If you need further assistance, contact us at:
                {supportEmail}

                Kind regards,
                CDN Support Team
                Christ Dominion Network
                """;

            await SendSafelyAsync(
                ticket.Email,
                subject,
                message,
                ticket.Id,
                cancellationToken);
        }

        // NOTIFY ADMIN ABOUT A CUSTOMER REPLY
        public async Task NotifyCustomerReplyAsync(
            SupportTicket ticket,
            CancellationToken cancellationToken = default)
        {
            var supportEmail =
                _configuration["Support:Email"];

            if (string.IsNullOrWhiteSpace(supportEmail))
                return;

            var subject =
                $"Customer Replied - {ticket.TicketNumber}";

            var message = $"""
                A customer has replied to an existing support ticket.

                Ticket Number: {ticket.TicketNumber}
                Subject: {ticket.Subject}
                Status: {ticket.Status}

                Log in to the administrator dashboard
                to read and respond to the message.

                Christ Dominion Network
                """;

            await SendSafelyAsync(
                supportEmail,
                subject,
                message,
                ticket.Id,
                cancellationToken);
        }

        // SEND EMAIL WITHOUT BREAKING THE TICKET SYSTEM
        private async Task SendSafelyAsync(
            string recipient,
            string subject,
            string message,
            int ticketId,
            CancellationToken cancellationToken)
        {
            try
            {
                using var timeout =
                    CancellationTokenSource.CreateLinkedTokenSource(
                        cancellationToken);

                timeout.CancelAfter(TimeSpan.FromSeconds(10));

                await _emailService.SendEmailAsync(
                    recipient,
                    subject,
                    message,
                    timeout.Token);
            }
            catch (Exception ex)
            {
                _logger.LogWarning(
                    "Support email delivery failed for ticket {TicketId}: {ErrorType}",
                    ticketId,
                    ex.GetType().Name);
            }
        }
    }
}
