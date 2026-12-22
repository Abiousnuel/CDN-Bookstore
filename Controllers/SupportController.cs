
using System.ComponentModel.DataAnnotations;
using System.Security.Claims;
using BookHaven.Data;
using BookHaven.Models;
using BookHaven.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.EntityFrameworkCore;

namespace BookHaven.Controllers
{
    [ResponseCache(
        NoStore = true,
        Location = ResponseCacheLocation.None)]
    public class SupportController : Controller
    {
        private readonly ApplicationDbContext _context;
        private readonly UserManager<ApplicationUser> _userManager;
        private readonly SupportEmailService _supportEmail;

        public SupportController(
            ApplicationDbContext context,
            UserManager<ApplicationUser> userManager,
            SupportEmailService supportEmail)
        {
            _context = context;
            _userManager = userManager;
            _supportEmail = supportEmail;
        }

        // CUSTOMER SUPPORT HOME PAGE
        [HttpGet]
        [AllowAnonymous]
        public async Task<IActionResult> Index()
        {
            var user = await _userManager.GetUserAsync(User);

            var model = new SupportTicketInput
            {
                CustomerName = user?.FullName ?? "",
                Email = user?.Email ?? ""
            };

            return View(model);
        }

        // SUBMIT A SUPPORT REQUEST
        [HttpPost]
        [AllowAnonymous]
        [ValidateAntiForgeryToken]
        [EnableRateLimiting("SupportActions")]
        public async Task<IActionResult> Create(
            SupportTicketInput model)
        {
            var user = await _userManager.GetUserAsync(User);

            if (User.Identity?.IsAuthenticated == true)
            {
                if (user == null ||
                    string.IsNullOrWhiteSpace(user.Email))
                {
                    return Challenge();
                }

                // Use the authenticated customer's actual email.
                model.Email = user.Email;
                ModelState.Remove(nameof(model.Email));
            }

            if (!model.Category.HasValue ||
                !Enum.IsDefined(model.Category.Value))
            {
                ModelState.AddModelError(
                    nameof(model.Category),
                    "Please select a valid support category.");
            }

            if (!ModelState.IsValid)
            {
                return View("Index", model);
            }

            var ticketNumber =
                "CDN-SUP-" +
                Guid.NewGuid().ToString("N").ToUpperInvariant();

            var ticket = new SupportTicket
            {
                TicketNumber = ticketNumber,
                UserId = user?.Id,
                CustomerName = model.CustomerName.Trim(),
                Email = model.Email.Trim(),
                Subject = model.Subject.Trim(),
                Category = model.Category!.Value,
                Status = SupportStatus.Open,
                DateCreated = DateTime.UtcNow,
                DateUpdated = DateTime.UtcNow,

                Messages = new List<SupportTicketMessage>
                {
                    new SupportTicketMessage
                    {
                        SenderUserId = user?.Id,
                        IsStaffReply = false,
                        Message = model.Message.Trim(),
                        DateCreated = DateTime.UtcNow
                    }
                }
            };

            _context.SupportTickets.Add(ticket);

            await _context.SaveChangesAsync();

            // Send notifications after the ticket is saved.
            await _supportEmail.NotifyNewTicketAsync(
                ticket,
                user?.EmailConfirmed == true,
                HttpContext.RequestAborted);

            TempData["SupportSuccess"] =
                $"Your support request has been submitted. " +
                $"Your ticket number is {ticket.TicketNumber}.";

            if (user != null)
            {
                return RedirectToAction(
                    nameof(Details),
                    new { id = ticket.Id });
            }

            return RedirectToAction(nameof(Index));
        }

        // VIEW CUSTOMER'S OWN TICKETS
        [HttpGet]
        [Authorize]
        public async Task<IActionResult> MyTickets()
        {
            var userId = User.FindFirstValue(
                ClaimTypes.NameIdentifier);

            if (string.IsNullOrWhiteSpace(userId))
                return Challenge();

            var tickets = await _context.SupportTickets
                .AsNoTracking()
                .Where(t => t.UserId == userId)
                .OrderByDescending(t => t.DateUpdated)
                .ToListAsync();

            return View(tickets);
        }

        // VIEW A PARTICULAR TICKET
        [HttpGet]
        [Authorize]
        public async Task<IActionResult> Details(int id)
        {
            var userId = User.FindFirstValue(
                ClaimTypes.NameIdentifier);

            if (string.IsNullOrWhiteSpace(userId))
                return Challenge();

            var ticket = await _context.SupportTickets
                .AsNoTracking()
                .Include(t => t.Messages)
                .FirstOrDefaultAsync(t =>
                    t.Id == id &&
                    t.UserId == userId);

            if (ticket == null)
                return NotFound();

            return View(ticket);
        }

        // CUSTOMER REPLY
        [HttpPost]
        [Authorize]
        [ValidateAntiForgeryToken]
        [EnableRateLimiting("SupportActions")]
        public async Task<IActionResult> Reply(
            int id,
            string? message)
        {
            var userId = User.FindFirstValue(
                ClaimTypes.NameIdentifier);

            if (string.IsNullOrWhiteSpace(userId))
                return Challenge();

            var ticket = await _context.SupportTickets
                .FirstOrDefaultAsync(t =>
                    t.Id == id &&
                    t.UserId == userId);

            if (ticket == null)
                return NotFound();

            if (ticket.Status == SupportStatus.Closed)
            {
                TempData["SupportError"] =
                    "This ticket has been closed. " +
                    "Please create a new support request.";

                return RedirectToAction(
                    nameof(Details), new { id });
            }

            if (string.IsNullOrWhiteSpace(message) ||
                message.Trim().Length > 5000)
            {
                TempData["SupportError"] =
                    "Enter a message containing between " +
                    "1 and 5000 characters.";

                return RedirectToAction(
                    nameof(Details), new { id });
            }

            var reply = new SupportTicketMessage
            {
                SupportTicketId = ticket.Id,
                SenderUserId = userId,
                IsStaffReply = false,
                Message = message.Trim(),
                DateCreated = DateTime.UtcNow
            };

            _context.SupportTicketMessages.Add(reply);

            if (ticket.Status == SupportStatus.Resolved)
            {
                ticket.Status = SupportStatus.Open;
            }

            ticket.DateUpdated = DateTime.UtcNow;

            await _context.SaveChangesAsync();

            await _supportEmail.NotifyCustomerReplyAsync(
                ticket,
                HttpContext.RequestAborted);

            TempData["SupportSuccess"] =
                "Your reply has been submitted successfully.";

            return RedirectToAction(
                nameof(Details), new { id });
        }
    }

    // SUPPORT REQUEST INPUT MODEL
    public class SupportTicketInput
    {
        [Required(ErrorMessage = "Enter your name.")]
        [StringLength(150)]
        public string CustomerName { get; set; } = "";

        [Required(ErrorMessage = "Enter your email address.")]
        [EmailAddress]
        [StringLength(254)]
        public string Email { get; set; } = "";

        [Required(ErrorMessage = "Enter a subject.")]
        [StringLength(200)]
        public string Subject { get; set; } = "";

        [Required(ErrorMessage = "Select a support category.")]
        public SupportCategory? Category { get; set; }

        [Required(ErrorMessage = "Describe your issue.")]
        [StringLength(5000)]
        public string Message { get; set; } = "";
    }
}
