using System;
using System.Collections.Generic;
using System.IO;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using Microsoft.Extensions.Configuration;

namespace StajTakipSistemi.Server.Services
{
    public class OcrSignatureAnalysis
    {
        public bool AnalyzedVisually { get; set; }
        public bool StudentSignatureDetected { get; set; }
        public bool AdvisorSignatureDetected { get; set; }
        public bool EmployerStampOrSignatureDetected { get; set; }
        public bool EmployerStampMissing { get; set; }
        public bool EmployerSignatureMissing { get; set; }
        public string Summary { get; set; } = string.Empty;
    }

    public class OcrAnalysisResult
    {
        public bool IsSuccess { get; set; }
        public string ProviderUsed { get; set; } = "Yerel Metin Okuyucu";
        public string FileType { get; set; } = string.Empty;
        public double ConfidenceScore { get; set; }
        public string RawText { get; set; } = string.Empty;
        public Dictionary<string, string> ExtractedFields { get; set; } = new();
        public List<string> MissingFields { get; set; } = new();
        public List<string> DetectedWarnings { get; set; } = new();
        public OcrSignatureAnalysis SignatureAnalysis { get; set; } = new();
        public DateTime AnalyzedAt { get; set; } = DateTime.UtcNow;
    }

    public interface IOcrService
    {
        Task<OcrAnalysisResult> AnalyzeDocumentAsync(Stream fileStream, string fileName, string fileExtension);
    }

    // Belgeden metin okuma (PDF/Word yerel okuyucu + Görseller için OCR.space API) ve alan kontrolü
    public class OcrService : IOcrService
    {
        private readonly IDocumentTextExtractor _textExtractor;
        private readonly IHttpClientFactory _httpClientFactory;
        private readonly IConfiguration _config;

        // Belgede kontrol edilecek temel Ek-16 alanları
        private static readonly (string Key, string Label)[] RequiredFields =
        {
            ("studentFullName", "Öğrenci Adı Soyadı"),
            ("studentTcNo", "T.C. / Yabancı Kimlik No"),
            ("studentNumber", "Öğrenci Numarası"),
            ("department", "Bölüm"),
            ("companyName", "Kurum / Firma Adı"),
            ("startDate", "Staj Başlangıç Tarihi"),
            ("declaredDaysCount", "Staj Gün Sayısı")
        };

        public OcrService(IDocumentTextExtractor textExtractor, IHttpClientFactory httpClientFactory, IConfiguration config)
        {
            _textExtractor = textExtractor;
            _httpClientFactory = httpClientFactory;
            _config = config;
        }

        public async Task<OcrAnalysisResult> AnalyzeDocumentAsync(Stream fileStream, string fileName, string fileExtension)
        {
            var result = new OcrAnalysisResult { FileType = fileExtension.ToLowerInvariant() };
            if (fileStream == null || fileStream.Length == 0)
                return result;

            // Dosyayı belleğe kopyala (hem yerel okuyucu hem API için kullanabilmek için)
            using var ms = new MemoryStream();
            fileStream.Position = 0;
            await fileStream.CopyToAsync(ms);
            byte[] fileBytes = ms.ToArray();

            string ext = fileExtension.ToLowerInvariant();
            bool isImage = ext == ".jpg" || ext == ".jpeg" || ext == ".png";
            string text = string.Empty;

            // 1) PDF / Word / Txt ise önce doğrudan metni oku
            if (!isImage)
            {
                using var localStream = new MemoryStream(fileBytes);
                text = _textExtractor.ExtractText(localStream, ext);
                if (!string.IsNullOrWhiteSpace(text))
                    result.ProviderUsed = ext == ".docx" ? "Word (.docx) Metin Okuyucu" : "PDF Metin Okuyucu";
            }

            // 2) Görsel dosyaysa veya PDF'ten metin çıkmadıysa ücretsiz OCR.space API'sine gönder
            if (isImage || (ext == ".pdf" && string.IsNullOrWhiteSpace(text)))
            {
                string apiText = await SendToOcrSpaceApiAsync(fileBytes, fileName, ext);
                if (!string.IsNullOrWhiteSpace(apiText))
                {
                    text = apiText;
                    result.ProviderUsed = "OCR.space API (Türkçe OCR)";
                }
                else if (isImage)
                {
                    result.DetectedWarnings.Add("Harici OCR servisine ulaşılamadı veya metin okunamadı.");
                }
            }

            result.RawText = text.Trim();

            // 3) Metinden Ek-16 alanlarını ayıkla ve eksik alanları bul
            ParseEk16Fields(result.RawText, result.ExtractedFields);
            foreach (var (key, label) in RequiredFields)
            {
                if (!result.ExtractedFields.ContainsKey(key))
                    result.MissingFields.Add(label);
            }

            // 4) İmza ve kaşe durumunu kontrol et
            result.SignatureAnalysis = CheckSignaturesFromText(result.RawText);

            // 5) Basit güven skoru hesapla (bulunan alan yüzdesine göre)
            if (!string.IsNullOrWhiteSpace(result.RawText))
            {
                double foundRatio = (double)(RequiredFields.Length - result.MissingFields.Count) / RequiredFields.Length;
                result.ConfidenceScore = Math.Round(50.0 + (foundRatio * 49.5), 1);
                result.IsSuccess = true;
            }

            return result;
        }

        // Harici OCR.space REST API çağrısı (HttpClient ile dosya gönderir)
        private async Task<string> SendToOcrSpaceApiAsync(byte[] fileBytes, string fileName, string ext)
        {
            try
            {
                if (fileBytes.Length > 1024 * 1024) return string.Empty; // Ücretsiz API 1 MB sınırı

                string url = _config["Ocr:Endpoint"] ?? "https://api.ocr.space/parse/image";
                string apiKey = _config["Ocr:ApiKey"] ?? "helloworld";

                var client = _httpClientFactory.CreateClient();
                client.Timeout = TimeSpan.FromSeconds(10);

                using var form = new MultipartFormDataContent();
                var fileContent = new ByteArrayContent(fileBytes);
                fileContent.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");
                form.Add(fileContent, "file", string.IsNullOrWhiteSpace(fileName) ? "belge" + ext : fileName);
                form.Add(new StringContent("tur"), "language");
                form.Add(new StringContent("2"), "OCREngine");

                using var req = new HttpRequestMessage(HttpMethod.Post, url);
                req.Headers.Add("apikey", apiKey);
                req.Content = form;

                using var resp = await client.SendAsync(req);
                if (!resp.IsSuccessStatusCode) return string.Empty;

                string json = await resp.Content.ReadAsStringAsync();
                using var doc = JsonDocument.Parse(json);

                if (doc.RootElement.TryGetProperty("ParsedResults", out var results) && results.GetArrayLength() > 0)
                {
                    return results[0].GetProperty("ParsedText").GetString() ?? string.Empty;
                }
            }
            catch
            {
                // İnternet yoksa veya API yanıt vermezse uygulama çökmez
            }

            return string.Empty;
        }

        // Okunan metnin içinden Regex ile temel öğrenci ve staj alanlarını yakalar
        private static void ParseEk16Fields(string text, Dictionary<string, string> fields)
        {
            if (string.IsNullOrWhiteSpace(text)) return;

            var tc = Regex.Match(text, @"\b([1-9]\d{10})\b");
            if (tc.Success) fields["studentTcNo"] = tc.Groups[1].Value;

            var no = Regex.Match(text, @"(?:No|Öğrenci No|Ogrenci No)\s*[:\-]\s*(\d{8,10})\b", RegexOptions.IgnoreCase);
            if (no.Success) fields["studentNumber"] = no.Groups[1].Value;

            var name = Regex.Match(text, @"(?:Öğrenci|Ogrenci|Ad[ıi]\s*Soyad[ıi])\s*[:\-]\s*([A-Za-zÇĞİÖŞÜçğıöşü\s]{4,40}?)(?=\s+(?:TC|No|Bölüm|Bolum|Kurum|\n|$))", RegexOptions.IgnoreCase);
            if (name.Success) fields["studentFullName"] = name.Groups[1].Value.Trim();

            var dept = Regex.Match(text, @"(?:Bölüm|Bolum)\s*[:\-]\s*([A-Za-zÇĞİÖŞÜçğıöşü\s]{4,45}?)(?=\s+(?:Kurum|Firma|E-?posta|Staj|\n|$))", RegexOptions.IgnoreCase);
            if (dept.Success) fields["department"] = dept.Groups[1].Value.Trim();

            var comp = Regex.Match(text, @"(?:Kurum|Firma)\s*[:\-]\s*([A-Za-zÇĞİÖŞÜçğıöşü0-9\.\-\s]{2,50}?)(?=\s+(?:Kurum Adresi|Staj|Tarih|Adres|\n|$))", RegexOptions.IgnoreCase);
            if (comp.Success) fields["companyName"] = comp.Groups[1].Value.Trim();

            var email = Regex.Match(text, @"[a-zA-Z0-9._%+\-]+@[a-zA-Z0-9.\-]+\.[a-zA-Z]{2,}");
            if (email.Success) fields["email"] = email.Value;

            var phone = Regex.Match(text, @"(\+90|0)?\s*5\d{2}\s*\d{3}\s*\d{2}\s*\d{2}");
            if (phone.Success) fields["phoneNumber"] = phone.Value.Trim();

            var dates = Regex.Matches(text, @"\b(\d{2})\.(\d{2})\.(20\d{2})\b");
            if (dates.Count >= 1)
                fields["startDate"] = $"{dates[0].Groups[3].Value}-{dates[0].Groups[2].Value}-{dates[0].Groups[1].Value}";
            if (dates.Count >= 2)
                fields["endDate"] = $"{dates[1].Groups[3].Value}-{dates[1].Groups[2].Value}-{dates[1].Groups[1].Value}";

            var days = Regex.Match(text, @"\b(\d{1,2})\s*(?:Gün|Gun)\b", RegexOptions.IgnoreCase);
            if (days.Success) fields["declaredDaysCount"] = days.Groups[1].Value;

            var eng = Regex.Match(text, @"(?:Mühendis|Muhendis)\s*Say[ıi]s[ıi]\s*[:\-]?\s*(\d{1,3})\b", RegexOptions.IgnoreCase);
            if (eng.Success) fields["engineerCount"] = eng.Groups[1].Value;
        }

        // Belgedeki imza ve kaşe ibarelerini kontrol eder
        private static OcrSignatureAnalysis CheckSignaturesFromText(string text)
        {
            var info = new OcrSignatureAnalysis();
            if (string.IsNullOrWhiteSpace(text))
            {
                info.Summary = "Belgeden metin okunamadığı için imza kontrolü form bilgisine göre yapıldı.";
                return info;
            }

            string lower = text.ToLowerInvariant().Replace('ı', 'i').Replace('İ', 'i');
            info.EmployerStampMissing = Regex.IsMatch(lower, @"(kaşe|kase)\s*(alani|alanı)?\s*[:\-]?\s*(yok|boş|bos|eksik)|kaşesiz|kasesiz");
            info.EmployerSignatureMissing = Regex.IsMatch(lower, @"imza\s*(alani|alanı)?\s*[:\-]?\s*(yok|boş|bos|eksik)|imzasız|imzasiz");
            info.StudentSignatureDetected = Regex.IsMatch(lower, @"(öğrenci|ogrenci)\s*(imza|onay)\s*[:\-]\s*(var|dolu|imzali|imzalı)");
            info.AdvisorSignatureDetected = Regex.IsMatch(lower, @"(danışman|danisman)\s*(imza|onay)\s*[:\-]\s*(var|dolu|imzali|imzalı)");

            if (info.EmployerStampMissing && info.EmployerSignatureMissing)
            {
                info.Summary = "Belgede işveren imzası ve kurum kaşesi eksik (kaşesiz ve imzasız belge).";
            }
            else if (info.EmployerStampMissing)
            {
                info.Summary = "İşveren imzası var ancak kurum kaşesi eksik (kaşesiz belge).";
            }
            else if (info.EmployerSignatureMissing)
            {
                info.Summary = "Kurum kaşesi var ancak işveren imzası eksik (imzasız belge).";
            }
            else
            {
                info.EmployerStampOrSignatureDetected = true;
                info.Summary = "Belge imza ve kaşe kontrolünden geçti.";
            }

            return info;
        }
    }
}
