
using System.Net.Http.Json;

namespace BookHaven.Services
{
    public class EmailService
    {
        private readonly HttpClient _httpClient;
        private readonly IConfiguration _configuration;

        private const string ApiUrl =
            "https://api.brevo.com/v3/smtp/email";

        public EmailService(
            HttpClient httpClient,
            IConfiguration configuration)
        {
            _httpClient = httpClient;
            _configuration = configuration;
        }

        public async Task SendEmailAsync(
            string recipient,
            string subject,
            string message,
            CancellationToken cancellationToken = default)
        {
            var apiKey = _configuration["Brevo:ApiKey"];

            var senderEmail =
                _configuration["Brevo:SenderEmail"];

            var senderName =
                _configuration["Brevo:SenderName"]
                ?? "Christ Dominion Network";

            if (string.IsNullOrWhiteSpace(apiKey))
            {
                throw new InvalidOperationException(
                    "Brevo API key is missing.");
            }

            if (string.IsNullOrWhiteSpace(senderEmail))
            {
                throw new InvalidOperationException(
                    "Brevo sender email is missing.");
            }

            var payload = new
            {
                sender = new
                {
                    name = senderName,
                    email = senderEmail
                },

                to = new[]
                {
                    new
                    {
                        email = recipient
                    }
                },

                subject = subject,
                textContent = message
            };

            using var request = new HttpRequestMessage(
                HttpMethod.Post,
                ApiUrl);

            request.Headers.Add("api-key", apiKey);

            request.Content = JsonContent.Create(payload);

            using var response = await _httpClient.SendAsync(
                request,
                cancellationToken);

            if (!response.IsSuccessStatusCode)
            {
                throw new HttpRequestException(
                    $"Email delivery request failed. " +
                    $"Status code: {(int)response.StatusCode}");
            }
        }
    }
}
