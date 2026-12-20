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

    // Soyutlama (Final — DI Sözleşmesi): Controller IOcrService ile konuşur; yarın OCR.space yerine başka OCR motoru (Tesseract/Vision) gelirse Controller değişmez.
    public interface IOcrService
    {
        Task<OcrAnalysisResult> AnalyzeDocumentAsync(Stream fileStream, string fileName, string fileExtension);
    }

    // Hibrit OCR Servisi (Final): Metinli PDF/DOCX için hızlı yerel okuyucu (IDocumentTextExtractor), taranmış görsel/PDF için OCR.space API kullanır.
    public class OcrService : IOcrService
    {
        // Kapsülleme + Constructor Injection: Bağımlılıklar private readonly tutulur ve DI container'dan arayüzlerle enjekte edilir.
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
            if (fileStream.CanSeek)
                fileStream.Position = 0;
            await fileStream.CopyToAsync(ms);
            byte[] fileBytes = ms.ToArray();

            string ext = fileExtension.ToLowerInvariant();
            bool isImage = ext == ".jpg" || ext == ".jpeg" || ext == ".png";
            string text = string.Empty;

            // 1) Hızlı Yerel Aşama: Görsel değilse önce IDocumentTextExtractor ile metni yerelde okur (internet beklemez, gecikme 0 ms).
            if (!isImage)
            {
                using var localStream = new MemoryStream(fileBytes);
                text = _textExtractor.ExtractText(localStream, ext);
                if (!string.IsNullOrWhiteSpace(text))
                    result.ProviderUsed = ext == ".docx" ? "Word (.docx) Metin Okuyucu" : "PDF Metin Okuyucu";
            }

            // 2) Harici OCR Aşama (Fallback): Dosya PNG/JPG görselse veya taranmış PDF'ten yerel metin çıkmadıysa OCR.space REST API'sine (Türkçe, Engine 2) gönderilir.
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

        // Hata Toleranslı Harici API Çağrısı: Önce Engine 2, zaman aşımı/hata olursa hızlı Engine 1 denenir; internet kesilse bile uygulama çökmez.
        private async Task<string> SendToOcrSpaceApiAsync(byte[] fileBytes, string fileName, string ext)
        {
            if (fileBytes.Length > 1024 * 1024) return string.Empty; // Ücretsiz API 1 MB sınırı

            string url = _config["Ocr:Endpoint"] ?? "https://api.ocr.space/parse/image";
            string apiKey = _config["Ocr:ApiKey"] ?? "helloworld";

            foreach (string engine in new[] { "2", "1" })
            {
                try
                {
                    var client = _httpClientFactory.CreateClient();
                    client.Timeout = TimeSpan.FromSeconds(20);

                    string mime = ext switch
                    {
                        ".png" => "image/png",
                        ".jpg" or ".jpeg" => "image/jpeg",
                        ".pdf" => "application/pdf",
                        _ => "application/octet-stream"
                    };

                    using var form = new MultipartFormDataContent();
                    var fileContent = new ByteArrayContent(fileBytes);
                    fileContent.Headers.ContentType = new MediaTypeHeaderValue(mime);
                    form.Add(fileContent, "file", string.IsNullOrWhiteSpace(fileName) ? "belge" + ext : fileName);
                    form.Add(new StringContent("tur"), "language");
                    form.Add(new StringContent(engine), "OCREngine");
                    form.Add(new StringContent(ext.TrimStart('.').ToUpperInvariant()), "filetype");

                    using var req = new HttpRequestMessage(HttpMethod.Post, url);
                    req.Headers.Add("apikey", apiKey);
                    req.Content = form;

                    using var resp = await client.SendAsync(req);
                    if (resp.StatusCode == System.Net.HttpStatusCode.TooManyRequests) break;
                    if (!resp.IsSuccessStatusCode) continue;

                    string json = await resp.Content.ReadAsStringAsync();
                    using var doc = JsonDocument.Parse(json);

                    if (doc.RootElement.TryGetProperty("ParsedResults", out var results)
                        && results.ValueKind == JsonValueKind.Array
                        && results.GetArrayLength() > 0
                        && results[0].TryGetProperty("ParsedText", out var parsedEl))
                    {
                        string parsed = parsedEl.GetString() ?? string.Empty;
                        if (!string.IsNullOrWhiteSpace(parsed))
                            return parsed;
                    }
                }
                catch
                {
                    // İnternet yoksa veya API yanıt vermezse sonraki motor denenir, uygulama çökmez
                }
            }

            return string.Empty;
        }

        // Otomatik Form Doldurma: Okunan ham metinden Regex ile TC, Öğrenci No, Ad, Bölüm, Kurum, E-posta, Telefon, Tarih ve Gün sayısı ayıklanıp arayüze döner.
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

            var comp = Regex.Match(text, @"(?:Kurum(?:\s*Ad[ıi])?|Firma(?:\s*Ad[ıi])?)\s*[:\-]\s*([A-Za-zÇĞİÖŞÜçğıöşü0-9\.\-\s]{2,50}?)(?=\s+(?:Kurum Adresi|Staj|Tarih|Adres|\n|$))", RegexOptions.IgnoreCase);
            if (comp.Success) fields["companyName"] = comp.Groups[1].Value.Trim();

            var compAddr = Regex.Match(text, @"Kurum\s*Adresi\s*[:\-]\s*([^\n]{3,90}?)(?=\s+(?:Staj|Muhendis|Mühendis|Ogretim|Öğretim|\n|$))", RegexOptions.IgnoreCase);
            if (compAddr.Success) fields["companyAddress"] = compAddr.Groups[1].Value.Trim();

            var addr = Regex.Match(text, @"(?<!Kurum\s)(?:İkametg[aâ]h\s*Adresi|Ikametgah\s*Adresi|Adres)\s*[:\-]\s*([^\n]{8,120}?)(?=\s+(?:Öğretim|Ogretim|Kurum|Firma|Staj|\n|$))", RegexOptions.IgnoreCase);
            if (addr.Success) fields["address"] = addr.Groups[1].Value.Trim();

            var acYear = Regex.Match(text, @"\b(20\d{2}\s*-\s*20\d{2}\s+(?:Güz|Guz|Bahar|Yaz))\b", RegexOptions.IgnoreCase);
            if (acYear.Success) fields["academicYear"] = acYear.Groups[1].Value.Trim();

            var email = Regex.Match(text, @"[a-zA-Z0-9._%+\-]+@[a-zA-Z0-9.\-]+\.[a-zA-Z]{2,}");
            if (email.Success) fields["email"] = email.Value;

            // Telefonu önce 'Telefon:' etiketinden ara; yoksa kelime sınırıyla (+90/0 + 5xx) eşleştir ki 11 haneli TC içinden parça almasın
            var phone = Regex.Match(text, @"(?:Telefon|Tel|GSM)\s*[:\-]\s*((\+90|0)?\s*5\d{2}\s*\d{3}\s*\d{2}\s*\d{2})\b", RegexOptions.IgnoreCase);
            if (phone.Success)
                fields["phoneNumber"] = phone.Groups[1].Value.Trim();
            else
            {
                var phoneFallback = Regex.Match(text, @"(?<!\d)(\+90\s*|0\s*)?5\d{2}\s*\d{3}\s*\d{2}\s*\d{2}(?!\d)");
                if (phoneFallback.Success) fields["phoneNumber"] = phoneFallback.Value.Trim();
            }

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

        // İmza/Kaşe Analizi & Türkçe-I Nüansı: ToLowerInvariant + 'ı/İ -> i' dönüşümüyle "Imzasiz/İmzasız/Kaşesiz" kalıpları kültür hatası olmadan yakalanır; sonuç OcrSignatureAndStampValidator'a aktarılır.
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
