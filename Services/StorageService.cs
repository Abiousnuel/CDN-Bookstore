
using Amazon.Runtime;
using Amazon.S3;
using Amazon.S3.Model;

namespace BookHaven.Services
{
    public class StorageService : IDisposable
    {
        private readonly AmazonS3Client _client;
        private readonly string _projectUrl;
        private readonly string _prefix;

        private const string CoverBucket = "book-covers";
        private const string PdfBucket = "book-pdfs";

        public StorageService(
            IConfiguration configuration,
            IWebHostEnvironment environment)
        {
            string GetSetting(string name)
            {
                var value = configuration[$"Supabase:{name}"];

                if (string.IsNullOrWhiteSpace(value))
                {
                    throw new InvalidOperationException(
                        $"Supabase setting {name} is missing.");
                }

                return value.Trim();
            }

            var endpoint = GetSetting("Endpoint");
            var region = GetSetting("Region");
            var accessKey = GetSetting("AccessKeyId");
            var secretKey = GetSetting("SecretAccessKey");

            _projectUrl = GetSetting("ProjectUrl").TrimEnd('/');
            _prefix = GetSetting("ObjectPrefix");

            var expectedPrefix = environment.IsDevelopment()
                ? "dev"
                : "prod";

            if (_prefix != expectedPrefix)
            {
                throw new InvalidOperationException(
                    "Invalid storage environment prefix.");
            }

            if (!Uri.TryCreate(endpoint, UriKind.Absolute,
                    out var endpointUri) ||
                endpointUri.Scheme != Uri.UriSchemeHttps ||
                !endpointUri.Host.EndsWith(
                    ".supabase.co",
                    StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidOperationException(
                    "Invalid Supabase storage endpoint.");
            }

            if (!Uri.TryCreate(_projectUrl, UriKind.Absolute,
                    out var projectUri) ||
                projectUri.Scheme != Uri.UriSchemeHttps ||
                !projectUri.Host.EndsWith(
                    ".supabase.co",
                    StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidOperationException(
                    "Invalid Supabase project URL.");
            }

            var config = new AmazonS3Config
            {
                ServiceURL = endpoint,
                AuthenticationRegion = region,
                ForcePathStyle = true,

                RequestChecksumCalculation =
                    RequestChecksumCalculation.WHEN_REQUIRED,

                ResponseChecksumValidation =
                    ResponseChecksumValidation.WHEN_REQUIRED
            };

            _client = new AmazonS3Client(
                accessKey,
                secretKey,
                config);
        }

        // UPLOAD BOOK COVER IMAGE
        public async Task<string> UploadCoverAsync(
            IFormFile file,
            CancellationToken cancellationToken = default)
        {
            if (file.Length <= 0 ||
                file.Length > 5 * 1024 * 1024)
            {
                throw new ArgumentException(
                    "Book cover must not exceed 5 MB.");
            }

            var extension = Path.GetExtension(file.FileName)
                .ToLowerInvariant();

            var contentType = extension switch
            {
                ".jpg" => "image/jpeg",
                ".jpeg" => "image/jpeg",
                ".png" => "image/png",
                ".webp" => "image/webp",

                _ => throw new ArgumentException(
                    "Unsupported cover image format.")
            };

            var fileName =
                $"{Guid.NewGuid():N}{extension}";

            await UploadAsync(
                file,
                CoverBucket,
                fileName,
                contentType,
                cancellationToken);

            return $"{_projectUrl}/storage/v1/object/public/" +
                   $"{CoverBucket}/{_prefix}/{fileName}";
        }

        // UPLOAD PRIVATE PDF
        public async Task<string> UploadPdfAsync(
            IFormFile file,
            CancellationToken cancellationToken = default)
        {
            if (file.Length <= 0 ||
                file.Length > 50 * 1024 * 1024)
            {
                throw new ArgumentException(
                    "PDF must not exceed 50 MB.");
            }

            if (!string.Equals(
                    Path.GetExtension(file.FileName),
                    ".pdf",
                    StringComparison.OrdinalIgnoreCase))
            {
                throw new ArgumentException(
                    "Only PDF files are allowed.");
            }

            var fileName = $"{Guid.NewGuid():N}.pdf";

            await UploadAsync(
                file,
                PdfBucket,
                fileName,
                "application/pdf",
                cancellationToken);

            // STORE THE FILE NAME, NOT A PUBLIC URL
            return fileName;
        }

        // COMMON UPLOAD METHOD
        private async Task UploadAsync(
            IFormFile file,
            string bucket,
            string fileName,
            string contentType,
            CancellationToken cancellationToken)
        {
            await using var stream = file.OpenReadStream();

            var request = new PutObjectRequest
            {
                BucketName = bucket,
                Key = $"{_prefix}/{fileName}",
                InputStream = stream,
                ContentType = contentType,
                UseChunkEncoding = false,
                AutoCloseStream = false
            };

            await _client.PutObjectAsync(
                request,
                cancellationToken);
        }

        // RETRIEVE PRIVATE PDF
        public async Task<GetObjectResponse> GetPdfAsync(
            string fileName,
            CancellationToken cancellationToken = default)
        {
            if (string.IsNullOrWhiteSpace(fileName) ||
                fileName.Contains('/') ||
                fileName.Contains('\\') ||
                fileName != Path.GetFileName(fileName) ||
                !fileName.EndsWith(
                    ".pdf",
                    StringComparison.OrdinalIgnoreCase))
            {
                throw new ArgumentException(
                    "Invalid PDF file name.");
            }

            var request = new GetObjectRequest
            {
                BucketName = PdfBucket,
                Key = $"{_prefix}/{fileName}"
            };

            return await _client.GetObjectAsync(
                request,
                cancellationToken);
        }

        public void Dispose()
        {
            _client.Dispose();
        }
    }
}
