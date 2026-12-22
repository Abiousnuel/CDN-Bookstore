
using BookHaven.Data;
using BookHaven.Models;
using BookHaven.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace BookHaven.Controllers
{
    [Authorize]
    public class CartController : Controller
    {
        private readonly ApplicationDbContext _context;
        private readonly UserManager<ApplicationUser> _userManager;
        private readonly PaystackService _paystack;
        private readonly ILogger<CartController> _logger;
        private readonly IConfiguration _configuration;
        private readonly IWebHostEnvironment _environment;

        public CartController(
            ApplicationDbContext context,
            UserManager<ApplicationUser> userManager,
            PaystackService paystack,
            ILogger<CartController> logger,
            IConfiguration configuration,
            IWebHostEnvironment environment)
        {
            _context = context;
            _userManager = userManager;
            _paystack = paystack;
            _logger = logger;
            _configuration = configuration;
            _environment = environment;
        }

        // DISPLAY SHOPPING CART
        [HttpGet]
        public IActionResult Index()
        {
            return View();
        }

        // CHECKOUT
        [HttpPost]
        [Authorize]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> Checkout(
            [FromBody] CheckoutRequest request)
        {
            // Validate shopping cart
            if (request?.Items == null ||
                request.Items.Count == 0)
            {
                return BadRequest(new
                {
                    message = "Your shopping cart is empty."
                });
            }

            if (request.Items.Any(i =>
                i == null ||
                i.BookId <= 0 ||
                i.Quantity < 1 ||
                i.Quantity > 20))
            {
                return BadRequest(new
                {
                    message =
                        "Your cart contains invalid quantities or books."
                });
            }

            // Get the authenticated customer
            var user = await _userManager.GetUserAsync(User);

            if (user == null ||
                string.IsNullOrWhiteSpace(user.Email))
            {
                return Unauthorized(new
                {
                    message = "Please log in before checkout."
                });
            }

            // Combine duplicate books
            var groupedItems = request.Items
                .GroupBy(i => i.BookId)
                .Select(g => new CheckoutItem
                {
                    BookId = g.Key,
                    Quantity = g.Sum(i => i.Quantity)
                })
                .ToList();

            if (groupedItems.Any(i => i.Quantity > 20))
            {
                return BadRequest(new
                {
                    message = "Maximum quantity per book is 20."
                });
            }

            // Retrieve active books from the database
            var bookIds = groupedItems
                .Select(i => i.BookId)
                .ToList();

            var books = await _context.Books
                .Where(b =>
                    bookIds.Contains(b.Id) &&
                    b.IsActive)
                .ToListAsync();

            if (books.Count != bookIds.Count)
            {
                return BadRequest(new
                {
                    message =
                        "One or more books are unavailable. Please refresh your cart."
                });
            }

            // Calculate the total using database prices
            decimal total = 0;

            foreach (var item in groupedItems)
            {
                var book = books.First(
                    b => b.Id == item.BookId);

                total += book.Price * item.Quantity;
            }

            if (total <= 0)
            {
                return BadRequest(new
                {
                    message = "Invalid order amount."
                });
            }

            // CONFIGURE PAYMENT CALLBACK URL
            var publicBaseUrl =
                _configuration["App:PublicBaseUrl"];

            if (!Uri.TryCreate(
                    publicBaseUrl,
                    UriKind.Absolute,
                    out var baseUri) ||
                (baseUri.Scheme != Uri.UriSchemeHttps &&
                 !(_environment.IsDevelopment() &&
                   baseUri.Scheme == Uri.UriSchemeHttp)))
            {
                _logger.LogError(
                    "Invalid payment callback base URL configuration.");

                return StatusCode(500, new
                {
                    message =
                        "Checkout is temporarily unavailable."
                });
            }

            var redirectUrl = new Uri(
                baseUri,
                "/Payment/Confirm"
            ).AbsoluteUri;

            // Generate unique order and payment references
            var orderNumber =
                "CDN-" + Guid.NewGuid()
                    .ToString("N")
                    .ToUpperInvariant();

            var paymentReference =
                "CDNPAY-" + Guid.NewGuid()
                    .ToString("N")
                    .ToUpperInvariant();

            // Create pending order
            var order = new Order
            {
                OrderNumber = orderNumber,
                UserId = user.Id,
                TotalAmount = total,
                Status = OrderStatus.Pending,
                DateCreated = DateTime.UtcNow,

                Items = groupedItems.Select(item =>
                {
                    var book = books.First(
                        b => b.Id == item.BookId);

                    return new OrderItem
                    {
                        BookId = book.Id,
                        BookTitle = book.Title,
                        UnitPrice = book.Price,
                        Quantity = item.Quantity
                    };
                }).ToList()
            };

            _context.Orders.Add(order);

            await _context.SaveChangesAsync();

            try
            {
                _logger.LogInformation(
                    "Paystack callback URL: {CallbackUrl}",
                    redirectUrl);

                // Initialize Paystack transaction
                var payment =
                    await _paystack.InitializeTransactionAsync(
                        total,
                        user.Email,
                        paymentReference,
                        redirectUrl
                    );

                if (payment.Reference != paymentReference)
                {
                    throw new InvalidOperationException(
                        "Paystack returned an unexpected payment reference.");
                }

                // Save pending payment transaction
                var transaction = new PaymentTransaction
                {
                    OrderId = order.Id,
                    Reference = paymentReference,
                    Provider = "Paystack",
                    Amount = total,
                    Status = "Pending",
                    DateCreated = DateTime.UtcNow
                };

                _context.PaymentTransactions.Add(transaction);

                await _context.SaveChangesAsync();

                // Redirect customer to Paystack checkout
                return Ok(new
                {
                    checkoutUrl = payment.AuthorizationUrl
                });
            }
            catch (Exception ex)
            {
                _logger.LogError(
                    "Paystack checkout failed for order {OrderNumber}: {ErrorType}",
                    order.OrderNumber,
                    ex.GetType().Name);

                order.Status = OrderStatus.Failed;

                await _context.SaveChangesAsync();

                return StatusCode(502, new
                {
                    message =
                        "We could not start your payment. Please try again."
                });
            }
        }
    }

    // CHECKOUT REQUEST MODEL
    public class CheckoutRequest
    {
        public List<CheckoutItem> Items { get; set; } = new();
    }

    // CHECKOUT ITEM MODEL
    public class CheckoutItem
    {
        public int BookId { get; set; }

        public int Quantity { get; set; }
    }
}
