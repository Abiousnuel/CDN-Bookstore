
using System.Security.Claims;
using BookHaven.Data;
using BookHaven.Models;
using BookHaven.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace BookHaven.Controllers
{
    [Authorize(Roles = "Admin")]
    [ResponseCache(
        NoStore = true,
        Location = ResponseCacheLocation.None)]
    public class AdminSupportController : Controller
    {
        private readonly ApplicationDbContext _context;
        private readonly SupportEmailService _supportEmail;

        private const int PageSize = 25;

        public AdminSupportController(
            ApplicationDbContext context,
            SupportEmailService supportEmail)
        {
            _context = context;
            _supportEmail = supportEmail;
        }

        // SUPPORT MANAGEMENT DASHBOARD
        [HttpGet]
        public async Task<IActionResult> Index(
            SupportStatus? status,
            string? search,
            int page = 1)
        {
            ViewBag.TotalTickets =
                await _context.SupportTickets.CountAsync();

            ViewBag.OpenTickets =
                await _context.SupportTickets.CountAsync(t =>
                    t.Status == SupportStatus.Open);

            ViewBag.InProgressTickets =
                await _context.SupportTickets.CountAsync(t =>
                    t.Status == SupportStatus.InProgress);

            ViewBag.ResolvedTickets =
                await _context.SupportTickets.CountAsync(t =>
                    t.Status == SupportStatus.Resolved);

            ViewBag.ClosedTickets =
                await _context.SupportTickets.CountAsync(t =>
                    t.Status == SupportStatus.Closed);

            var query = _context.SupportTickets
                .AsNoTracking()
                .AsQueryable();

            // Filter by ticket status
            if (status.HasValue &&
                Enum.IsDefined(status.Value))
            {
                query = query.Where(t =>
                    t.Status == status.Value);
            }

            // Search by ticket number, name, email or subject
            if (!string.IsNullOrWhiteSpace(search))
            {
                search = search.Trim();

                if (search.Length > 200)
                    search = search[..200];

                var term = search.ToLowerInvariant();

                query = query.Where(t =>
                    t.TicketNumber.ToLower().Contains(term) ||
                    t.CustomerName.ToLower().Contains(term) ||
                    t.Email.ToLower().Contains(term) ||
                    t.Subject.ToLower().Contains(term));
            }

            var totalResults = await query.CountAsync();

            var totalPages = Math.Max(
                1,
                (int)Math.Ceiling(
                    totalResults / (double)PageSize));

            page = Math.Clamp(page, 1, totalPages);

            ViewBag.Search = search;
            ViewBag.StatusFilter = status;
            ViewBag.CurrentPage = page;
            ViewBag.TotalPages = totalPages;

            var tickets = await query
                .OrderByDescending(t => t.DateUpdated)
                .ThenByDescending(t => t.Id)
                .Skip((page - 1) * PageSize)
                .Take(PageSize)
                .ToListAsync();

            return View(tickets);
        }

        // VIEW TICKET AND MESSAGE HISTORY
        [HttpGet]
        public async Task<IActionResult> Details(int id)
        {
            var ticket = await _context.SupportTickets
                .AsNoTracking()
                .Include(t => t.Messages)
                .FirstOrDefaultAsync(t => t.Id == id);

            if (ticket == null)
                return NotFound();

            ViewBag.CustomerEmailVerified =
                ticket.UserId != null &&
                await _context.Users.AnyAsync(u =>
                    u.Id == ticket.UserId &&
                    u.EmailConfirmed &&
                    u.Email == ticket.Email);

            return View(ticket);
        }

        // ADMIN REPLY TO CUSTOMER
        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> Reply(
            int id,
            string? message)
        {
            var adminId = User.FindFirstValue(
                ClaimTypes.NameIdentifier);

            if (string.IsNullOrWhiteSpace(adminId))
                return Challenge();

            var ticket = await _context.SupportTickets
                .FirstOrDefaultAsync(t => t.Id == id);

            if (ticket == null)
                return NotFound();

            if (ticket.Status == SupportStatus.Closed)
            {
                TempData["SupportError"] =
                    "Reopen this ticket before replying.";

                return RedirectToAction(
                    nameof(Details), new { id });
            }

            if (string.IsNullOrWhiteSpace(message) ||
                message.Trim().Length > 5000)
            {
                TempData["SupportError"] =
                    "Enter a reply containing between " +
                    "1 and 5000 characters.";

                return RedirectToAction(
                    nameof(Details), new { id });
            }

            var reply = new SupportTicketMessage
            {
                SupportTicketId = ticket.Id,
                SenderUserId = adminId,
                IsStaffReply = true,
                Message = message.Trim(),
                DateCreated = DateTime.UtcNow
            };

            _context.SupportTicketMessages.Add(reply);

            if (ticket.Status == SupportStatus.Open)
            {
                ticket.Status = SupportStatus.InProgress;
            }

            ticket.DateUpdated = DateTime.UtcNow;

            await _context.SaveChangesAsync();

            // For registered customers, make sure the
            // stored email is still their verified email.
            var canSendEmail =
                ticket.UserId == null ||
                await _context.Users.AnyAsync(u =>
                    u.Id == ticket.UserId &&
                    u.EmailConfirmed &&
                    u.Email == ticket.Email);

            if (canSendEmail)
            {
                await _supportEmail.NotifyReplyAsync(
                    ticket,
                    reply.Message,
                    HttpContext.RequestAborted);

                TempData["SupportSuccess"] =
                    "Your reply has been saved. " +
                    "Email notification has been attempted.";
            }
            else
            {
                TempData["SupportSuccess"] =
                    "Your reply has been saved. " +
                    "No email was sent because the customer's " +
                    "email address could not be verified.";
            }

            return RedirectToAction(
                nameof(Details), new { id });
        }

        // UPDATE TICKET STATUS
        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> UpdateStatus(
            int id,
            SupportStatus? status)
        {
            if (!ModelState.IsValid ||
                !status.HasValue ||
                !Enum.IsDefined(status.Value))
            {
                return BadRequest("Invalid ticket status.");
            }

            var ticket = await _context.SupportTickets
                .FirstOrDefaultAsync(t => t.Id == id);

            if (ticket == null)
                return NotFound();

            ticket.Status = status.Value;
            ticket.DateUpdated = DateTime.UtcNow;

            await _context.SaveChangesAsync();

            TempData["SupportSuccess"] =
                $"Ticket status changed to {status.Value}.";

            return RedirectToAction(
                nameof(Details), new { id });
        }
    }
}
