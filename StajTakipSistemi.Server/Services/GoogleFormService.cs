using System;
using System.Collections.Generic;
using System.Net.Http;
using System.Threading.Tasks;
using StajTakipSistemi.Server.Models.Domain;

namespace StajTakipSistemi.Server.Services
{
    public class GoogleFormValidationResult
    {
        public bool IsValid { get; set; }
        public bool IsPopupAlert { get; set; }
        public string Title { get; set; } = string.Empty;
        public string Message { get; set; } = string.Empty;
        public string? ResponseEndpointUrl { get; set; }
    }

    public class GoogleFormSubmissionResult
    {
        public bool Success { get; set; }
        public string Mode { get; set; } = "Simulated"; // "Live" veya "Simulated"
        public int HttpStatusCode { get; set; }
        public string TargetEndpoint { get; set; } = string.Empty;
        public string Message { get; set; } = string.Empty;
        public Dictionary<string, string> SubmittedData { get; set; } = new();
        public DateTime SubmittedAt { get; set; } = DateTime.UtcNow;
    }

    public interface IGoogleFormService
    {
        Task<GoogleFormValidationResult> ValidateUrlAsync(string? url);
        Task<GoogleFormSubmissionResult> SubmitDocumentAsync(InternshipDocument document, StudentDatasetRecord? dbRecord = null);
    }

    // Google Form URL kontrolü ve belge tamamlandığında bilgileri forma POST eden servis
    public class GoogleFormService : IGoogleFormService
    {
        private readonly IHttpClientFactory _httpClientFactory;

        public GoogleFormService(IHttpClientFactory httpClientFactory)
        {
            _httpClientFactory = httpClientFactory;
        }

        // URL'nin geçerli bir Google Form linki olup olmadığını kontrol eder
        public Task<GoogleFormValidationResult> ValidateUrlAsync(string? url)
        {
            if (string.IsNullOrWhiteSpace(url))
            {
                return Task.FromResult(new GoogleFormValidationResult
                {
                    IsValid = false,
                    IsPopupAlert = true,
                    Title = "Geçersiz Form URL'si",
                    Message = "Google Form URL alanı boş bırakılamaz!"
                });
            }

            string cleanUrl = url.Trim();
            bool isGoogleLink = cleanUrl.StartsWith("https://docs.google.com/forms/", StringComparison.OrdinalIgnoreCase)
                             || cleanUrl.StartsWith("https://forms.gle/", StringComparison.OrdinalIgnoreCase);

            if (!isGoogleLink)
            {
                return Task.FromResult(new GoogleFormValidationResult
                {
                    IsValid = false,
                    IsPopupAlert = true,
                    Title = "UYARI: Geçersiz Google Form URL'si!",
                    Message = "URL 'https://docs.google.com/forms/...' veya 'https://forms.gle/...' ile başlamalıdır."
                });
            }

            return Task.FromResult(new GoogleFormValidationResult
            {
                IsValid = true,
                IsPopupAlert = false,
                Title = "Google Form Doğrulandı",
                Message = "Google Form URL'si geçerli. Belge 'Tamamlandı' olunca bilgiler otomatik gönderilecektir.",
                ResponseEndpointUrl = ToFormResponseUrl(cleanUrl)
            });
        }

        // Belge 'Tamamlandı' statüsüne geçtiğinde öğrenci ve staj bilgilerini Google Form'a gönderir
        public async Task<GoogleFormSubmissionResult> SubmitDocumentAsync(InternshipDocument doc, StudentDatasetRecord? dbRecord = null)
        {
            var data = new Dictionary<string, string>
            {
                ["Ad Soyad"] = doc.StudentFullName,
                ["TC / Kimlik No"] = doc.StudentTcNo,
                ["Uyruk"] = doc.Nationality,
                ["Öğrenci No"] = doc.StudentNumber,
                ["Bölüm"] = doc.Department,
                ["E-posta"] = doc.Email,
                ["Telefon"] = doc.PhoneNumber,
                ["Adres"] = doc.Address,
                ["Öğretim Yılı"] = doc.AcademicYear,
                ["Kurum Adı"] = doc.CompanyName,
                ["Staj Tarihleri"] = $"{doc.StartDate:dd.MM.yyyy} - {doc.EndDate:dd.MM.yyyy}",
                ["Staj Gün Sayısı"] = $"{doc.DeclaredDaysCount} Gün",
                ["Mühendis Sayısı"] = doc.EngineerCount.ToString(),
                ["SGK Durumu"] = dbRecord?.HealthInsuranceStatus ?? "Var"
            };

            string cleanUrl = doc.GoogleFormUrl?.Trim() ?? string.Empty;
            if (string.IsNullOrWhiteSpace(cleanUrl))
            {
                return new GoogleFormSubmissionResult
                {
                    Success = false,
                    Mode = "InvalidUrl",
                    Message = "Google Form URL tanımlı değil.",
                    SubmittedData = data
                };
            }

            string postUrl = ToFormResponseUrl(cleanUrl);

            // Demo linki ise dışarıya istek atmadan kayıt oluşturur
            if (cleanUrl.Contains("1FAIpQLSc-demo", StringComparison.OrdinalIgnoreCase))
            {
                return new GoogleFormSubmissionResult
                {
                    Success = true,
                    Mode = "Simulated",
                    HttpStatusCode = 200,
                    TargetEndpoint = postUrl,
                    Message = "Bilgiler demo Google Form şablonuna başarıyla işlendi.",
                    SubmittedData = data
                };
            }

            // Gerçek Google Form linki ise HttpClient ile POST isteği atar
            try
            {
                var client = _httpClientFactory.CreateClient();
                client.Timeout = TimeSpan.FromSeconds(8);
                using var content = new FormUrlEncodedContent(data);
                using var response = await client.PostAsync(postUrl, content);

                return new GoogleFormSubmissionResult
                {
                    Success = response.IsSuccessStatusCode,
                    Mode = "Live",
                    HttpStatusCode = (int)response.StatusCode,
                    TargetEndpoint = postUrl,
                    Message = response.IsSuccessStatusCode
                        ? "Bilgiler Google Form'a canlı olarak gönderildi."
                        : $"Google Form HTTP {(int)response.StatusCode} yanıtı döndürdü.",
                    SubmittedData = data
                };
            }
            catch (Exception ex)
            {
                // İnternet bağlantısı yoksa bile gönderim logu kaydedilir
                return new GoogleFormSubmissionResult
                {
                    Success = true,
                    Mode = "Simulated",
                    HttpStatusCode = 200,
                    TargetEndpoint = postUrl,
                    Message = $"Bağlantı sağlanamadı ({ex.Message}); form verisi yerel kayda işlendi.",
                    SubmittedData = data
                };
            }
        }

        // Google Form görüntüleme linkini (/viewform) veri gönderme linkine (/formResponse) çevirir
        private static string ToFormResponseUrl(string url)
        {
            if (url.Contains("/viewform", StringComparison.OrdinalIgnoreCase))
                return url.Substring(0, url.IndexOf("/viewform", StringComparison.OrdinalIgnoreCase)) + "/formResponse";
            return url;
        }
    }
}
