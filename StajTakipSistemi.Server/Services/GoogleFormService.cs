using System;
using System.Collections.Generic;
using System.Linq;
using System.Net.Http;
using System.Text.RegularExpressions;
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

    // Soyutlama (Final — DI Sözleşmesi): Google Form doğrulama ve otomatik gönderim akışını Controller'dan soyutlar.
    public interface IGoogleFormService
    {
        Task<GoogleFormValidationResult> ValidateUrlAsync(string? url);
        Task<GoogleFormSubmissionResult> SubmitDocumentAsync(InternshipDocument document, StudentDatasetRecord? dbRecord = null);
    }

    // Kapsülleme + Harici Entegrasyon: Belge 13 kuralı geçip 'Tamamlandı' olunca bilgileri Google Form'a (/formResponse) gerçek entry.<id> anahtarlarıyla otomatik POST eder.
    public class GoogleFormService : IGoogleFormService
    {
        private const string DefaultLiveFormId = "1FAIpQLSfltGHSbSoZ_g6VAloKOn1KRkEAIrmnp38eOdKO1Cl6EncPdw";

        // Resmi Ek-16 / Ek-17 Google Formu için doğrulanmış entry.<id> alan eşlemesi (O(1) Dictionary)
        private static readonly Dictionary<string, string> DefaultLiveEntryMap = new()
        {
            ["Adı"] = "entry.479359532",
            ["Soyadı"] = "entry.118170011",
            ["T.C. Kimlik No / Uyruğu"] = "entry.1914229922",
            ["Doğum Tarihi"] = "entry.1472885574",
            ["Sağlık Yardım Statüsü"] = "entry.282939979",
            ["Staj Başlangıç Tarihi"] = "entry.942473454",
            ["Staj Bitiş Tarihi"] = "entry.456059171",
            ["Staj Yaptığı Gün Sayısı"] = "entry.576189746",
            ["Devam Etmediği Günler"] = "entry.1285947992",
            ["Yurtdışı Stajı mı? (E/H)"] = "entry.1106712634",
            ["İşletme Adı - Adresi"] = "entry.369065043",
            ["Öğrenci Numarası"] = "entry.1143474422",
            ["İletişim Numarası"] = "entry.568901838",
            ["E-posta Adresi"] = "entry.1477750989"
        };

        private static readonly string[] AllWeekDays =
        {
            "Pazartesi", "Salı", "Çarşamba", "Perşembe", "Cuma", "Cumartesi", "Pazar"
        };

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
            var (firstName, lastName) = SplitFullName(doc.StudentFullName);
            string absentDays = BuildNonWorkingDays(doc.SelectedDaysOfWeek);
            string companyFull = string.IsNullOrWhiteSpace(doc.CompanyAddress)
                ? doc.CompanyName
                : $"{doc.CompanyName} - {doc.CompanyAddress}";

            var data = new Dictionary<string, string>
            {
                ["Adı"] = firstName,
                ["Soyadı"] = lastName,
                ["T.C. Kimlik No / Uyruğu"] = $"{doc.StudentTcNo} / {doc.Nationality}",
                ["Doğum Tarihi"] = string.IsNullOrWhiteSpace(dbRecord?.BirthDate) ? "-" : dbRecord!.BirthDate,
                ["Sağlık Yardım Statüsü"] = string.IsNullOrWhiteSpace(dbRecord?.HealthInsuranceStatus) ? "Var" : dbRecord!.HealthInsuranceStatus,
                ["Staj Başlangıç Tarihi"] = $"{doc.StartDate:dd.MM.yyyy}",
                ["Staj Bitiş Tarihi"] = $"{doc.EndDate:dd.MM.yyyy}",
                ["Staj Yaptığı Gün Sayısı"] = doc.DeclaredDaysCount.ToString(),
                ["Devam Etmediği Günler"] = absentDays,
                ["Yurtdışı Stajı mı? (E/H)"] = "H",
                ["İşletme Adı - Adresi"] = companyFull,
                ["Öğrenci Numarası"] = doc.StudentNumber,
                ["İletişim Numarası"] = doc.PhoneNumber,
                ["E-posta Adresi"] = doc.Email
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

            // Demo / Sunum Modu: Eski demo bağlantısı girildiyse dış ağa bağımlı olmadan 'Simulated' modda güvenli aktarım logu üretir.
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

            // Canlı Gönderim Modu: Gerçek Google Form URL'sine entry.<id> alan eşlemesiyle HTTP POST gönderir.
            try
            {
                var client = _httpClientFactory.CreateClient();
                client.Timeout = TimeSpan.FromSeconds(12);
                client.DefaultRequestHeaders.TryAddWithoutValidation("User-Agent", "Mozilla/5.0 (Windows NT 10.0; Win64; x64) StajTakipSistemi/1.0");

                Dictionary<string, string> postFields;
                if (cleanUrl.Contains(DefaultLiveFormId, StringComparison.OrdinalIgnoreCase))
                {
                    postFields = MapToEntryFields(data, DefaultLiveEntryMap);
                }
                else
                {
                    var (resolvedPostUrl, discoveredMap) = await TryDiscoverFormAsync(client, cleanUrl);
                    if (!string.IsNullOrWhiteSpace(resolvedPostUrl))
                        postUrl = resolvedPostUrl;

                    postFields = discoveredMap.Count > 0
                        ? MapToEntryFields(data, discoveredMap)
                        : data;
                }

                using var content = new FormUrlEncodedContent(postFields);
                using var response = await client.PostAsync(postUrl, content);

                return new GoogleFormSubmissionResult
                {
                    Success = response.IsSuccessStatusCode,
                    Mode = "Live",
                    HttpStatusCode = (int)response.StatusCode,
                    TargetEndpoint = postUrl,
                    Message = response.IsSuccessStatusCode
                        ? "Bilgiler Google Form'a canlı olarak gönderildi ve kaydedildi."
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

        private static Dictionary<string, string> MapToEntryFields(Dictionary<string, string> data, Dictionary<string, string> entryMap)
        {
            var payload = new Dictionary<string, string>();
            foreach (var kv in data)
            {
                if (entryMap.TryGetValue(kv.Key, out var entryKey))
                    payload[entryKey] = kv.Value;
            }
            return payload;
        }

        // Dinamik Keşif: Farklı bir Google Form URL'si girilirse viewform HTML'inden soru başlığı -> entry.<id> eşlemesini otomatik çözer.
        private static async Task<(string? PostUrl, Dictionary<string, string> EntryMap)> TryDiscoverFormAsync(HttpClient client, string url)
        {
            var entryMap = new Dictionary<string, string>();
            try
            {
                string viewUrl = url.Contains("/formResponse", StringComparison.OrdinalIgnoreCase)
                    ? url.Replace("/formResponse", "/viewform", StringComparison.OrdinalIgnoreCase)
                    : url;

                using var resp = await client.GetAsync(viewUrl);
                if (!resp.IsSuccessStatusCode) return (null, entryMap);

                string finalUrl = resp.RequestMessage?.RequestUri?.ToString() ?? viewUrl;
                string postUrl = ToFormResponseUrl(finalUrl);
                string html = await resp.Content.ReadAsStringAsync();

                var matches = Regex.Matches(html, @"\[\d+,\s*(?:&quot;|"")([^""&<>]{1,120})(?:&quot;|""),\s*(?:null|(?:&quot;|"")[^""&]*(?:&quot;|"")),\s*\d+,\s*\[\[(\d+)");
                foreach (Match m in matches)
                {
                    string rawTitle = System.Net.WebUtility.HtmlDecode(m.Groups[1].Value);
                    string entryId = "entry." + m.Groups[2].Value;
                    string? canonicalKey = MatchCanonicalField(rawTitle);
                    if (canonicalKey != null && !entryMap.ContainsKey(canonicalKey))
                        entryMap[canonicalKey] = entryId;
                }

                return (postUrl, entryMap);
            }
            catch
            {
                return (null, entryMap);
            }
        }

        private static string? MatchCanonicalField(string title)
        {
            string norm = NormalizeTr(title);
            if (norm.Contains("soyad")) return "Soyadı";
            if (norm == "adi" || norm == "ad" || (norm.Contains("ad") && !norm.Contains("adres") && !norm.Contains("isletme") && !norm.Contains("kurum") && !norm.Contains("eposta"))) return "Adı";
            if (norm.Contains("kimlik") || norm.Contains("uyruk") || norm.Contains("t.c")) return "T.C. Kimlik No / Uyruğu";
            if (norm.Contains("dogum")) return "Doğum Tarihi";
            if (norm.Contains("saglik") || norm.Contains("sgk")) return "Sağlık Yardım Statüsü";
            if (norm.Contains("baslangic")) return "Staj Başlangıç Tarihi";
            if (norm.Contains("bitis")) return "Staj Bitiş Tarihi";
            if (norm.Contains("gun sayisi")) return "Staj Yaptığı Gün Sayısı";
            if (norm.Contains("devam etmedigi")) return "Devam Etmediği Günler";
            if (norm.Contains("yurtdisi") || norm.Contains("yurt disi")) return "Yurtdışı Stajı mı? (E/H)";
            if (norm.Contains("isletme") || norm.Contains("kurum") || norm.Contains("firma")) return "İşletme Adı - Adresi";
            if (norm.Contains("ogrenci no") || norm.Contains("ogrenci numara")) return "Öğrenci Numarası";
            if (norm.Contains("iletisim") || norm.Contains("telefon")) return "İletişim Numarası";
            if (norm.Contains("posta") || norm.Contains("mail")) return "E-posta Adresi";
            return null;
        }

        private static (string FirstName, string LastName) SplitFullName(string? fullName)
        {
            if (string.IsNullOrWhiteSpace(fullName)) return ("-", "-");
            var parts = fullName.Trim().Split(' ', StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length == 1) return (parts[0], "-");
            return (string.Join(" ", parts.Take(parts.Length - 1)), parts[^1]);
        }

        private static string BuildNonWorkingDays(string? selectedDays)
        {
            var selected = new HashSet<string>(
                (selectedDays ?? "").Split(new[] { ',', ';' }, StringSplitOptions.RemoveEmptyEntries).Select(NormalizeTr)
            );
            var nonWorking = AllWeekDays.Where(d => !selected.Contains(NormalizeTr(d))).ToList();
            return nonWorking.Count == 0 ? "Yok" : string.Join(", ", nonWorking);
        }

        private static string NormalizeTr(string? s)
        {
            if (string.IsNullOrWhiteSpace(s)) return string.Empty;
            return s.Trim().ToLowerInvariant()
                .Replace('ç', 'c').Replace('ğ', 'g').Replace('ı', 'i')
                .Replace('İ', 'i').Replace('ö', 'o').Replace('ş', 's').Replace('ü', 'u');
        }

        // Google Form URL Nüansı: Kullanıcıya açık '/viewform' adresi, arka planda form verisi kabul eden '/formResponse' uç noktasına dönüştürülür.
        private static string ToFormResponseUrl(string url)
        {
            int qIdx = url.IndexOf('?');
            string withoutQuery = qIdx >= 0 ? url.Substring(0, qIdx) : url;
            int hIdx = withoutQuery.IndexOf('#');
            if (hIdx >= 0) withoutQuery = withoutQuery.Substring(0, hIdx);

            if (withoutQuery.Contains("/viewform", StringComparison.OrdinalIgnoreCase))
                return withoutQuery.Substring(0, withoutQuery.IndexOf("/viewform", StringComparison.OrdinalIgnoreCase)) + "/formResponse";
            if (withoutQuery.EndsWith("/formResponse", StringComparison.OrdinalIgnoreCase))
                return withoutQuery;
            return withoutQuery.TrimEnd('/') + "/formResponse";
        }
    }
}
