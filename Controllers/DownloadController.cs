
using Amazon.S3;
using BookHaven.Data;
using BookHaven.Models;
using BookHaven.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using System.Security.Claims;
using System.Net;

namespace BookHaven.Controllers
{
    [Authorize]
    public class DownloadsController : Controller
    {
        private readonly ApplicationDbContext _context;
        private readonly IWebHostEnvironment _environment;
        private readonly StorageService _storage;
        private readonly ILogger<DownloadsController> _logger;

        public DownloadsController(
            ApplicationDbContext context,
            IWebHostEnvironment environment,
            StorageService storage,
            ILogger<DownloadsController> logger)
        {
            _context = context;
            _environment = environment;
            _storage = storage;
            _logger = logger;
        }

        // DISPLAY PURCHASED BOOKS
        [HttpGet]
        [ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
        public async Task<IActionResult> Index(
            bool paymentSuccess = false)
        {
            var userId = User.FindFirstValue(
                ClaimTypes.NameIdentifier);

            if (string.IsNullOrEmpty(userId))
            {
                return Challenge();
            }

            var orders = await _context.Orders
                .Where(o =>
                    o.UserId == userId &&
                    o.Status == OrderStatus.Paid)
                .Include(o => o.Items)
                    .ThenInclude(i => i.Book)
                .ToListAsync();

            var books = orders
                .SelectMany(o => o.Items)
                .Where(i =>
                    i.Book != null &&
                    !string.IsNullOrWhiteSpace(i.Book.FilePath))
                .Select(i => i.Book!)
                .GroupBy(b => b.Id)
                .Select(g => g.First())
                .ToList();

            ViewBag.PaymentSuccess = paymentSuccess;

            ViewBag.NeedsEmailVerification =
                await _context.Users.AnyAsync(u =>
                    u.Id == userId &&
                    !u.EmailConfirmed &&
                    !u.RequiresEmailVerification);

            return View(books);
        }

        // SECURE BOOK DOWNLOAD
        [HttpGet]
        [ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
        public async Task<IActionResult> Download(int bookId)
        {
            var userId = User.FindFirstValue(
                ClaimTypes.NameIdentifier);

            if (string.IsNullOrEmpty(userId))
            {
                return Challenge();
            }

            // Confirm that the customer purchased the book
            var hasPurchased = await _context.Orders
                .AnyAsync(o =>
                    o.UserId == userId &&
                    o.Status == OrderStatus.Paid &&
                    o.Items.Any(i => i.BookId == bookId));

            if (!hasPurchased)
            {
                return Forbid();
            }

            var book = await _context.Books
                .FirstOrDefaultAsync(b => b.Id == bookId);

            if (book == null ||
                string.IsNullOrWhiteSpace(book.FilePath))
            {
                return NotFound(
                    "The book PDF is not available.");
            }

            // Validate the stored PDF filename
            var fileName = Path.GetFileName(book.FilePath);

            if (string.IsNullOrWhiteSpace(fileName) ||
                fileName != book.FilePath ||
                fileName.Contains('/') ||
                fileName.Contains('\\') ||
                !fileName.EndsWith(
                    ".pdf", StringComparison.OrdinalIgnoreCase))
            {
                return NotFound();
            }

            var safeTitle = string.Join(
                "_",
                book.Title.Split(
                    Path.GetInvalidFileNameChars()
                    .Concat(new[] { '/', '\\' })
                    .ToArray()));

            var downloadName = $"{safeTitle}.pdf";

            // SUPPORT EXISTING LOCAL PDF FILES
            var localFilePath = Path.Combine(
                _environment.ContentRootPath,
                "App_Data",
                "BookFiles",
                fileName);

            if (System.IO.File.Exists(localFilePath))
            {
                return PhysicalFile(
                    localFilePath,
                    "application/pdf",
                    downloadName);
            }

            // DOWNLOAD FROM PRIVATE SUPABASE STORAGE
            try
            {
                var response = await _storage.GetPdfAsync(
                    fileName,
                    HttpContext.RequestAborted);

                Response.RegisterForDispose(response);

                return File(
                    response.ResponseStream,
                    "application/pdf",
                    downloadName);
            }
            catch (AmazonS3Exception ex)
                when (ex.StatusCode == HttpStatusCode.NotFound ||
                      ex.ErrorCode == "NoSuchKey")
            {
                _logger.LogWarning(
                    "PDF not found for book {BookId}",
                    bookId);

                return NotFound(
                    "The book file could not be found. Please contact support.");
            }
            catch (Exception ex)
            {
                _logger.LogError(
                    "Download failed for book {BookId}: {ErrorType}",
                    bookId,
                    ex.GetType().Name);

                return StatusCode(
                    503,
                    "Your download is temporarily unavailable. Please try again.");
            }
        }
    }
}
