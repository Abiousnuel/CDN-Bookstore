
using System.ComponentModel.DataAnnotations;
using System.Security.Cryptography;
using BookHaven.Models;
using BookHaven.Services;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using System.Text;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.AspNetCore.Authorization;

namespace BookHaven.Controllers
{
    public class AccountController : Controller
    {
        private readonly SignInManager<ApplicationUser> _signInManager;
        private readonly UserManager<ApplicationUser> _userManager;
        private readonly OtpService _otpService;
        private readonly PasswordResetEmailService _passwordResetEmailService;
        private readonly ITimeLimitedDataProtector _protector;
        private readonly IWebHostEnvironment _environment;

        private const string PendingCookie = "CDN.Registration";

      public AccountController(
    SignInManager<ApplicationUser> signInManager,
    UserManager<ApplicationUser> userManager,
    OtpService otpService,
    IDataProtectionProvider dataProtectionProvider,
    IWebHostEnvironment environment,
    PasswordResetEmailService passwordResetEmailService)
{
    _signInManager = signInManager;
    _userManager = userManager;
    _otpService = otpService;
    _environment = environment;
    _passwordResetEmailService = passwordResetEmailService;

    _protector = dataProtectionProvider
        .CreateProtector("CDN.RegistrationVerification")
        .ToTimeLimitedDataProtector();
}
        // REGISTRATION SESSION
        private CookieOptions RegistrationCookieOptions()
        {
            return new CookieOptions
            {
                HttpOnly = true,
                Secure = !_environment.IsDevelopment() ||
                         Request.IsHttps,
                SameSite = SameSiteMode.Strict,
                Path = "/Account",
                MaxAge = TimeSpan.FromMinutes(30),
                IsEssential = true
            };
        }

        private async Task<ApplicationUser?> GetPendingUserAsync()
        {
            if (!Request.Cookies.TryGetValue(
                PendingCookie, out var protectedValue))
            {
                return null;
            }

            string userId;

            try
            {
                userId = _protector.Unprotect(protectedValue);
            }
            catch (CryptographicException)
            {
                return null;
            }

            var user = await _userManager.FindByIdAsync(userId);

            if (user == null ||
                user.EmailConfirmed ||
                !user.RequiresEmailVerification)
            {
                return null;
            }

            return user;
        }

        private async Task<IActionResult> BeginVerificationAsync(
            ApplicationUser user)
        {
            var protectedValue = _protector.Protect(
                user.Id, TimeSpan.FromMinutes(30));

            Response.Cookies.Append(
                PendingCookie,
                protectedValue,
                RegistrationCookieOptions());

            var result =
                await _otpService.SendRegistrationOtpAsync(user);

            TempData["OtpMessage"] = result switch
            {
                OtpSendResult.Sent =>
                    "A verification code has been sent to your email.",

                OtpSendResult.RateLimited =>
                    "Please check your email or wait before requesting another code.",

                _ =>
                    "We could not send a code right now. Please try again later."
            };

            return RedirectToAction(nameof(VerifyOtp));
        }
            [HttpGet]
[Microsoft.AspNetCore.Authorization.AllowAnonymous]
public IActionResult AccessDenied()
{
    Response.StatusCode = 403;
    return View();
}
        // LOGIN
        [HttpGet]
        public IActionResult Login(string? returnUrl = null)
        {
            ViewBag.ReturnUrl = returnUrl;
            return View();
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        [EnableRateLimiting("AccountActions")]
        public async Task<IActionResult> Login(
            string email,
            string password,
            string? returnUrl = null)
        {
            ViewBag.ReturnUrl = returnUrl;

            if (string.IsNullOrWhiteSpace(email) ||
                string.IsNullOrWhiteSpace(password))
            {
                ModelState.AddModelError(
                    "", "Email and password are required.");

                return View();
            }

            email = email.Trim();

            var user = await _userManager.FindByEmailAsync(email);

            if (user == null)
            {
                ModelState.AddModelError(
                    "", "Invalid email or password.");

                return View();
            }

            // CHECK WHETHER REGISTRATION IS VERIFIED
            if (user.RequiresEmailVerification &&
                !user.EmailConfirmed)
            {
                var passwordResult =
                    await _signInManager.CheckPasswordSignInAsync(
                        user, password, lockoutOnFailure: true);

                if (passwordResult.Succeeded)
                {
                    return await BeginVerificationAsync(user);
                }

                ModelState.AddModelError(
                    "", "Invalid email or password, or account temporarily locked.");

                return View();
            }

            // NORMAL LOGIN FOR VERIFIED AND EXISTING USERS
            var result = await _signInManager.PasswordSignInAsync(
                user,
                password,
                isPersistent: false,
                lockoutOnFailure: true);

            if (result.Succeeded)
            {
                Response.Cookies.Delete(
                    PendingCookie,
                    new CookieOptions { Path = "/Account" });

                if (!string.IsNullOrEmpty(returnUrl) &&
                    Url.IsLocalUrl(returnUrl))
                {
                    return Redirect(returnUrl);
                }

                return RedirectToAction("Index", "Home");
            }

            ModelState.AddModelError(
                "", "Invalid email or password, or account temporarily locked.");

            return View();
        }

        // REGISTER
        [HttpGet]
        public IActionResult Register()
        {
            return View();
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        [EnableRateLimiting("AccountActions")]
        public async Task<IActionResult> Register(
            string email,
            string password,
            string confirmPassword)
        {
            if (string.IsNullOrWhiteSpace(email) ||
                string.IsNullOrWhiteSpace(password) ||
                string.IsNullOrWhiteSpace(confirmPassword))
            {
                ModelState.AddModelError(
                    "", "All fields are required.");

                return View();
            }

            email = email.Trim();

            if (email.Length > 254 ||
                !new EmailAddressAttribute().IsValid(email))
            {
                ModelState.AddModelError(
                    "", "Enter a valid email address.");

                return View();
            }

            if (password != confirmPassword)
            {
                ModelState.AddModelError(
                    "", "Passwords do not match.");

                return View();
            }

            var existingUser =
                await _userManager.FindByEmailAsync(email);

            if (existingUser != null)
            {
                ModelState.AddModelError(
                    "", "Unable to create account. If you have an account, please sign in.");

                return View();
            }

            var user = new ApplicationUser
            {
                UserName = email,
                Email = email,
                EmailConfirmed = false,
                RequiresEmailVerification = true,
                DateRegistered = DateTime.UtcNow
            };

            var result = await _userManager.CreateAsync(
                user, password);

            if (result.Succeeded)
            {
                // DO NOT SIGN IN UNTIL EMAIL IS VERIFIED
                return await BeginVerificationAsync(user);
            }

            foreach (var error in result.Errors)
            {
                ModelState.AddModelError(
                    "", error.Description);
            }

            return View();
        }

        // OTP VERIFICATION PAGE
        [HttpGet]
        public async Task<IActionResult> VerifyOtp()
        {
            var user = await GetPendingUserAsync();

            if (user == null)
            {
                return RedirectToAction(nameof(Login));
            }

            ViewBag.Email = user.Email;

            return View();
        }

        // VERIFY OTP
        [HttpPost]
        [ValidateAntiForgeryToken]
        [EnableRateLimiting("AccountActions")]
        public async Task<IActionResult> VerifyOtp(string? code)
        {
            var user = await GetPendingUserAsync();

            if (user == null)
            {
                return RedirectToAction(nameof(Login));
            }

            ViewBag.Email = user.Email;

            var verified =
                await _otpService.VerifyRegistrationOtpAsync(
                    user, code?.Trim());

            if (!verified)
            {
                ModelState.AddModelError(
                    "", "Invalid or expired verification code. Please try again or request a new code.");

                return View();
            }

            Response.Cookies.Delete(
                PendingCookie,
                new CookieOptions { Path = "/Account" });

            TempData["Success"] =
                "Email verified successfully! You can now sign in.";

            return RedirectToAction(nameof(Login));
        }

        // RESEND OTP
        [HttpPost]
        [ValidateAntiForgeryToken]
        [EnableRateLimiting("AccountActions")]
        public async Task<IActionResult> ResendOtp()
        {
            var user = await GetPendingUserAsync();

            if (user == null)
            {
                return RedirectToAction(nameof(Login));
            }

            var result =
                await _otpService.SendRegistrationOtpAsync(user);

            TempData["OtpMessage"] = result switch
            {
                OtpSendResult.Sent =>
                    "A new verification code has been sent.",

                OtpSendResult.RateLimited =>
                    "Please wait before requesting another code. The daily limit may have been reached.",

                _ =>
                    "Unable to send a code right now. Please try again later."
            };

            return RedirectToAction(nameof(VerifyOtp));
        }

        // FORGOT PASSWORD PAGE
        [HttpGet]
        public IActionResult ForgotPassword()
        {
            return View();
        }

        // REQUEST PASSWORD RESET
        [HttpPost]
        [ValidateAntiForgeryToken]
        [EnableRateLimiting("AccountActions")]
        public IActionResult ForgotPassword(string? email)
        {
            if (string.IsNullOrWhiteSpace(email) ||
                email.Length > 254 ||
                !new EmailAddressAttribute().IsValid(email.Trim()))
            {
                ModelState.AddModelError(
                    "", "Please enter a valid email address.");

                return View();
            }

            _passwordResetEmailService.QueueRequest(email.Trim());

            // SAME RESPONSE FOR ALL EMAIL ADDRESSES
            TempData["ResetMessage"] =
                "If an eligible account exists for this email, " +
                "you will receive password reset instructions.";

            return RedirectToAction(nameof(ForgotPassword));
        }

        // DECODE THE RESET TOKEN
        private bool TryDecodeResetCode(
            string? code,
            out string token)
        {
            token = string.Empty;

            if (string.IsNullOrWhiteSpace(code) ||
                code.Length > 4096)
            {
                return false;
            }

            try
            {
                token = Encoding.UTF8.GetString(
                    WebEncoders.Base64UrlDecode(code));

                return !string.IsNullOrWhiteSpace(token);
            }
            catch (FormatException)
            {
                return false;
            }
            catch (ArgumentException)
            {
                return false;
            }
        }

        // RESET PASSWORD PAGE
        [HttpGet]
        [ResponseCache(
            NoStore = true,
            Location = ResponseCacheLocation.None)]
        public IActionResult ResetPassword(
            string? userId,
            string? code)
        {
            Response.Headers["Referrer-Policy"] = "no-referrer";

            ViewBag.UserId = userId;
            ViewBag.Code = code;

            ViewBag.ResetAllowed =
                !string.IsNullOrWhiteSpace(userId) &&
                userId.Length <= 450 &&
                TryDecodeResetCode(code, out _);

            if (ViewBag.ResetAllowed != true)
            {
                ModelState.AddModelError(
                    "", "This password reset link is invalid.");
            }

            return View();
        }

        // UPDATE PASSWORD
        [HttpPost]
        [ValidateAntiForgeryToken]
        [EnableRateLimiting("AccountActions")]
        [ResponseCache(
            NoStore = true,
            Location = ResponseCacheLocation.None)]
        public async Task<IActionResult> ResetPassword(
            string? userId,
            string? code,
            string? password,
            string? confirmPassword)
        {
            Response.Headers["Referrer-Policy"] = "no-referrer";

            ViewBag.UserId = userId;
            ViewBag.Code = code;
            ViewBag.ResetAllowed = true;

            if (string.IsNullOrWhiteSpace(userId) ||
                userId.Length > 450 ||
                !TryDecodeResetCode(code, out var token))
            {
                ViewBag.ResetAllowed = false;

                ModelState.AddModelError(
                    "", "Invalid password reset link.");

                return View();
            }

            if (string.IsNullOrWhiteSpace(password) ||
                string.IsNullOrWhiteSpace(confirmPassword))
            {
                ModelState.AddModelError(
                    "", "Both password fields are required.");

                return View();
            }

            if (password != confirmPassword)
            {
                ModelState.AddModelError(
                    "", "Passwords do not match.");

                return View();
            }

            var user = await _userManager.FindByIdAsync(userId);

            if (user == null || !user.EmailConfirmed)
            {
                ViewBag.ResetAllowed = false;

                ModelState.AddModelError(
                    "", "This password reset link is invalid or expired.");

                return View();
            }

            // VERIFY TOKEN AND CHANGE PASSWORD
            var result = await _userManager.ResetPasswordAsync(
                user,
                token,
                password);

            if (result.Succeeded)
            {
                await _signInManager.SignOutAsync();

                TempData["Success"] =
                    "Your password has been reset successfully. " +
                    "You can now sign in.";

                return RedirectToAction(nameof(Login));
            }

            foreach (var error in result.Errors)
            {
                if (error.Code == "InvalidToken")
                {
                    ViewBag.ResetAllowed = false;

                    ModelState.AddModelError(
                        "", "This password reset link is invalid or expired.");
                }
                else
                {
                    ModelState.AddModelError(
                        "", error.Description);
                }
            }

            return View();
        }

        // EXISTING CUSTOMER EMAIL VERIFICATION
        [Authorize]
        [HttpGet]
        public async Task<IActionResult> VerifyExistingEmail()
        {
            var user = await _userManager.GetUserAsync(User);

            if (user == null)
            {
                return Challenge();
            }

            if (user.RequiresEmailVerification &&
                !user.EmailConfirmed)
            {
                return Forbid();
            }

            ViewBag.Email = user.Email;
            ViewBag.EmailVerified = user.EmailConfirmed;

            return View();
        }

        // SEND VERIFICATION CODE TO EXISTING CUSTOMER
        [Authorize]
        [HttpPost]
        [ValidateAntiForgeryToken]
        [EnableRateLimiting("AccountActions")]
        public async Task<IActionResult> SendExistingEmailOtp()
        {
            var user = await _userManager.GetUserAsync(User);

            if (user == null)
            {
                return Challenge();
            }

            if (user.EmailConfirmed)
            {
                return RedirectToAction(
                    nameof(VerifyExistingEmail));
            }

            if (user.RequiresEmailVerification)
            {
                return Forbid();
            }

            var result =
                await _otpService.SendRegistrationOtpAsync(
                    user,
                    allowExistingAccount: true);

            TempData["OtpMessage"] = result switch
            {
                OtpSendResult.Sent =>
                    "A verification code has been sent to your email.",

                OtpSendResult.RateLimited =>
                    "Please wait before requesting another code.",

                _ =>
                    "Unable to send a code right now. Please try again later."
            };

            return RedirectToAction(nameof(VerifyExistingEmail));
        }

        // CONFIRM EXISTING CUSTOMER EMAIL
        [Authorize]
        [HttpPost]
        [ValidateAntiForgeryToken]
        [EnableRateLimiting("AccountActions")]
        public async Task<IActionResult> VerifyExistingEmail(
            string? code)
        {
            var user = await _userManager.GetUserAsync(User);

            if (user == null)
            {
                return Challenge();
            }

            if (user.EmailConfirmed)
            {
                return RedirectToAction(
                    nameof(VerifyExistingEmail));
            }

            if (user.RequiresEmailVerification)
            {
                return Forbid();
            }

            ViewBag.Email = user.Email;
            ViewBag.EmailVerified = false;

            var verified =
                await _otpService.VerifyRegistrationOtpAsync(
                    user,
                    code?.Trim(),
                    allowExistingAccount: true);

            if (!verified)
            {
                ModelState.AddModelError(
                    "", "Invalid or expired verification code.");

                return View();
            }

            await _signInManager.RefreshSignInAsync(user);

            TempData["Success"] =
                "Your email has been verified successfully.";

            return RedirectToAction(nameof(VerifyExistingEmail));
        }


        // LOGOUT
        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> Logout()
        {
            await _signInManager.SignOutAsync();

            Response.Cookies.Delete(
                PendingCookie,
                new CookieOptions { Path = "/Account" });

            return RedirectToAction("Index", "Home");
        }
    }
}
