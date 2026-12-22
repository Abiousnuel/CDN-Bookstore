
using BookHaven.Data;
using BookHaven.Models;
using BookHaven.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Rendering;
using Microsoft.EntityFrameworkCore;

namespace BookHaven.Controllers
{
    [Authorize(Roles = "Admin")]
    public class AdminController : Controller
    {
        private readonly ApplicationDbContext _context;
        private readonly StorageService _storage;
        private readonly ILogger<AdminController> _logger;

        private const long MaxImageSize = 5 * 1024 * 1024;
        private const long MaxPdfSize = 50 * 1024 * 1024;
        private const long MaxRequestSize = 60 * 1024 * 1024;

        private readonly string[] _allowedImageExtensions =
        {
            ".jpg", ".jpeg", ".png", ".webp"
        };

        public AdminController(
            ApplicationDbContext context,
            StorageService storage,
            ILogger<AdminController> logger)
        {
            _context = context;
            _storage = storage;
            _logger = logger;
        }

        // ADMIN DASHBOARD
        public async Task<IActionResult> Index()
        {
            ViewBag.TotalBooks =
                await _context.Books.CountAsync();

            ViewBag.TotalCategories =
                await _context.Categories.CountAsync();

            ViewBag.ActiveBooks =
                await _context.Books.CountAsync(b => b.IsActive);

            ViewBag.TotalOrders =
                await _context.Orders.CountAsync();

            var books = await _context.Books
                .Include(b => b.Category)
                .OrderByDescending(b => b.DateAdded)
                .ToListAsync();

            return View(books);
        }

        // CREATE BOOK
        [HttpGet]
        public async Task<IActionResult> Create()
        {
            await LoadCategories();
            return View();
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        [RequestSizeLimit(MaxRequestSize)]
        [RequestFormLimits(MultipartBodyLengthLimit = MaxRequestSize)]
        public async Task<IActionResult> Create(
            [Bind("Title,Author,Description,Price,CategoryId,ISBN")]
            Book book,
            IFormFile? coverFile,
            IFormFile? pdfFile)
        {
            await ValidateBookAsync(book);

            await ValidateCoverFileAsync(coverFile);

            await ValidatePdfFileAsync(
                pdfFile, required: true);

            if (!ModelState.IsValid)
            {
                await LoadCategories();
                return View(book);
            }

            book.DateAdded = DateTime.UtcNow;
            book.IsActive = true;

            try
            {
                // Upload cover to Supabase
                book.CoverImage = coverFile != null
                    ? await _storage.UploadCoverAsync(coverFile)
                    : "/images/books/default-cover.png";

                // Upload PDF to private Supabase storage
                book.FilePath =
                    await _storage.UploadPdfAsync(pdfFile!);
            }
            catch (Exception ex)
            {
                _logger.LogError(
                    "Book upload failed: {ErrorType}",
                    ex.GetType().Name);

                ModelState.AddModelError(
                    "",
                    "Unable to upload book files. Please try again.");

                await LoadCategories();
                return View(book);
            }

            _context.Books.Add(book);

            await _context.SaveChangesAsync();

            TempData["Success"] = "Book added successfully!";

            return RedirectToAction(nameof(Index));
        }

        // EDIT BOOK
        [HttpGet]
        public async Task<IActionResult> Edit(int id)
        {
            var book = await _context.Books.FindAsync(id);

            if (book == null)
                return NotFound();

            await LoadCategories();

            return View(book);
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        [RequestSizeLimit(MaxRequestSize)]
        [RequestFormLimits(MultipartBodyLengthLimit = MaxRequestSize)]
        public async Task<IActionResult> Edit(
            int id,
            [Bind("Id,Title,Author,Description,Price,CategoryId,ISBN")]
            Book book,
            IFormFile? coverFile,
            IFormFile? pdfFile)
        {
            if (id != book.Id)
                return NotFound();

            var existingBook =
                await _context.Books.FindAsync(id);

            if (existingBook == null)
                return NotFound();

            book.CoverImage = existingBook.CoverImage;
            book.FilePath = existingBook.FilePath;

            await ValidateBookAsync(book);

            await ValidateCoverFileAsync(coverFile);

            await ValidatePdfFileAsync(
                pdfFile, required: false);

            if (!ModelState.IsValid)
            {
                await LoadCategories();
                return View(book);
            }

            var newCover = existingBook.CoverImage;
            var newPdf = existingBook.FilePath;

            try
            {
                if (coverFile != null)
                {
                    newCover =
                        await _storage.UploadCoverAsync(coverFile);
                }

                if (pdfFile != null)
                {
                    newPdf =
                        await _storage.UploadPdfAsync(pdfFile);
                }
            }
            catch (Exception ex)
            {
                _logger.LogError(
                    "Book replacement upload failed: {ErrorType}",
                    ex.GetType().Name);

                ModelState.AddModelError(
                    "",
                    "Unable to upload the replacement files.");

                await LoadCategories();
                return View(book);
            }

            existingBook.Title = book.Title;
            existingBook.Author = book.Author;
            existingBook.Description = book.Description;
            existingBook.Price = book.Price;
            existingBook.CategoryId = book.CategoryId;
            existingBook.ISBN = book.ISBN;

            existingBook.CoverImage = newCover;
            existingBook.FilePath = newPdf;

            await _context.SaveChangesAsync();

            TempData["Success"] = "Book updated successfully!";

            return RedirectToAction(nameof(Index));
        }

        // DELETE BOOK
        [HttpGet]
        public async Task<IActionResult> Delete(int id)
        {
            var book = await _context.Books
                .Include(b => b.Category)
                .FirstOrDefaultAsync(b => b.Id == id);

            if (book == null)
                return NotFound();

            return View(book);
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> DeleteConfirmed(int id)
        {
            var book = await _context.Books.FindAsync(id);

            if (book == null)
                return NotFound();

            bool hasOrders = await _context.OrderItems
                .AnyAsync(i => i.BookId == id);

            var cartItems = await _context.CartItems
                .Where(c => c.BookId == id)
                .ToListAsync();

            _context.CartItems.RemoveRange(cartItems);

            if (hasOrders)
            {
                book.IsActive = false;

                TempData["Success"] =
                    "The book belongs to an existing order and has been deactivated.";
            }
            else
            {
                _context.Books.Remove(book);

                TempData["Success"] =
                    "Book deleted successfully!";
            }

            await _context.SaveChangesAsync();

            return RedirectToAction(nameof(Index));
        }

        // VALIDATE BOOK INFORMATION
        private async Task ValidateBookAsync(Book book)
        {
            if (string.IsNullOrWhiteSpace(book.Title))
            {
                ModelState.AddModelError(
                    "Title", "Book title is required.");
            }

            if (string.IsNullOrWhiteSpace(book.Author))
            {
                ModelState.AddModelError(
                    "Author", "Author is required.");
            }

            if (book.Price <= 0)
            {
                ModelState.AddModelError(
                    "Price", "Enter a price greater than zero.");
            }

            if (book.CategoryId <= 0 ||
                !await _context.Categories.AnyAsync(
                    c => c.Id == book.CategoryId))
            {
                ModelState.AddModelError(
                    "CategoryId", "Please select a valid category.");
            }
        }

        // VALIDATE COVER IMAGE
        private async Task ValidateCoverFileAsync(
            IFormFile? coverFile)
        {
            if (coverFile == null)
                return;

            if (coverFile.Length == 0 ||
                coverFile.Length > MaxImageSize)
            {
                ModelState.AddModelError(
                    "coverFile",
                    "Select a valid image not exceeding 5 MB.");

                return;
            }

            var extension = Path.GetExtension(
                coverFile.FileName).ToLowerInvariant();

            if (!_allowedImageExtensions.Contains(extension))
            {
                ModelState.AddModelError(
                    "coverFile",
                    "Only JPG, JPEG, PNG and WEBP images are allowed.");

                return;
            }

            var header = new byte[12];

            using var stream = coverFile.OpenReadStream();

            var count = await stream.ReadAtLeastAsync(
                header.AsMemory(), 12, false);

            bool validImage = extension switch
            {
                ".jpg" or ".jpeg" =>
                    count >= 3 &&
                    header[0] == 0xFF &&
                    header[1] == 0xD8 &&
                    header[2] == 0xFF,

                ".png" =>
                    count >= 8 &&
                    header.AsSpan(0, 8).SequenceEqual(
                        new byte[]
                        {
                            137, 80, 78, 71, 13, 10, 26, 10
                        }),

                ".webp" =>
                    count >= 12 &&
                    System.Text.Encoding.ASCII
                        .GetString(header, 0, 4) == "RIFF" &&
                    System.Text.Encoding.ASCII
                        .GetString(header, 8, 4) == "WEBP",

                _ => false
            };

            if (!validImage)
            {
                ModelState.AddModelError(
                    "coverFile",
                    "The uploaded file is not a valid image.");
            }
        }

        // VALIDATE PDF
        private async Task ValidatePdfFileAsync(
            IFormFile? pdfFile,
            bool required)
        {
            if (pdfFile == null)
            {
                if (required)
                {
                    ModelState.AddModelError(
                        "pdfFile",
                        "Please upload the book's PDF file.");
                }

                return;
            }

            if (pdfFile.Length == 0 ||
                pdfFile.Length > MaxPdfSize)
            {
                ModelState.AddModelError(
                    "pdfFile",
                    "Select a valid PDF not exceeding 50 MB.");

                return;
            }

            var extension = Path.GetExtension(
                pdfFile.FileName).ToLowerInvariant();

            if (extension != ".pdf")
            {
                ModelState.AddModelError(
                    "pdfFile", "Only PDF files are allowed.");

                return;
            }

            var signature = new byte[5];

            using var stream = pdfFile.OpenReadStream();

            var bytesRead = await stream.ReadAtLeastAsync(
                signature.AsMemory(), 5, false);

            if (bytesRead != 5 ||
                System.Text.Encoding.ASCII
                    .GetString(signature) != "%PDF-")
            {
                ModelState.AddModelError(
                    "pdfFile",
                    "The uploaded file is not a valid PDF.");
            }
        }

        // LOAD CATEGORIES
        private async Task LoadCategories()
        {
            ViewBag.Categories = new SelectList(
                await _context.Categories
                    .OrderBy(c => c.Name)
                    .ToListAsync(),
                "Id",
                "Name");
        }
    }
}
