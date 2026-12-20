using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using Microsoft.Extensions.Configuration;

namespace StajTakipSistemi.Server.Services
{
    public class OcrSignatureAnalysis
    {
        public bool RequiresReview { get; set; }
        public bool UniversityApprovalDetected { get; set; }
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
            ("endDate","Staj Bitiş Tarihi"),
            ("declaredDaysCount", "Staj Gün Sayısı")
        };

        private readonly ISignatureAnalyzer _analyzer;

        public OcrService(IDocumentTextExtractor textExtractor, IHttpClientFactory httpClientFactory, IConfiguration config, ISignatureAnalyzer analyzer)
        {
            _textExtractor = textExtractor;
            _httpClientFactory = httpClientFactory;
            _config = config;
            _analyzer = analyzer;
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
            var page = await LocalPage.ReadAsync(fileBytes, ext);
            string text = page?.Text ?? string.Empty;
            if (!string.IsNullOrWhiteSpace(text))
                result.ProviderUsed = "Windows OCR";
            else if (ext is ".doc" or ".docx" or ".pdf")
            {
                using var source = new MemoryStream(fileBytes);
                text = _textExtractor.ExtractText(source, ext);
            }

            // Harici OCR sadece metin için yedektir, görsel onay veremez.
            if (string.IsNullOrWhiteSpace(text) && ext is (".pdf" or ".jpg" or ".jpeg" or ".png")
                && _config.GetValue("Ocr:EnableRemoteFallback", true))
            {
                text = await SendToOcrSpaceApiAsync(fileBytes, fileName, ext);
                result.ProviderUsed = "OCR.space";
            }
            result.RawText = text.Trim();

            // 3) Metinden Ek-16 alanlarını ayıkla ve eksik alanları bul
            ParseEk16Fields(result.RawText.Replace("Öğrenci -", "Öğrenci-"), result.ExtractedFields);
            foreach (var (key, label) in RequiredFields)
            {
                if (!result.ExtractedFields.ContainsKey(key))
                    result.MissingFields.Add(label);
            }

            // 4) İmza ve kaşe durumunu kontrol et
            result.SignatureAnalysis = CheckSignaturesFromText(result.RawText);
            if (page != null) _analyzer.Analyze(page, result.SignatureAnalysis);
            else result.SignatureAnalysis = new OcrSignatureAnalysis { RequiresReview = true, Summary = "Görsel kontrol yapılamadı. Manuel kontrol gerekli." };

            if (result.SignatureAnalysis.RequiresReview)
                result.DetectedWarnings.Add(result.SignatureAnalysis.Summary);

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
                    form.Add(new StringContent("true"), "isTable");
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

        private static void ParseEk16Fields(string text, Dictionary<string, string> fields)
        {
            if (string.IsNullOrWhiteSpace(text)) return;

            var tcLabeled = Regex.Match(text, @"(?:T\.?\s*C\.?\s*Kimlik\s*No|TC\s*Kimlik\s*No|Kimlik\s*No|TC)\s*(?:[:\-]|\t)\s*(\d{11})\b", RegexOptions.IgnoreCase);
            if (tcLabeled.Success)
                fields["studentTcNo"] = tcLabeled.Groups[1].Value;
            else
            {
                var tc = Regex.Match(text, @"\b([1-9]\d{10})\b");
                if (tc.Success) fields["studentTcNo"] = tc.Groups[1].Value;
            }

            var no = Regex.Match(text, @"(?:Öğrenci\s*(?:No|Numaras[ıi])|Ogrenci\s*(?:No|Numaras[ıi])|(?<!Kimlik\s)(?<!Vergi\s)(?<!/\s)No)\s*(?:[:\-]|\t)\s*(\d{8,12})\b", RegexOptions.IgnoreCase);
            if (no.Success) fields["studentNumber"] = no.Groups[1].Value;

            var name = Regex.Match(text, @"(?:Ad[ıi]?\s*Soyad[ıi]?|Öğrenci|Ogrenci)\s*(?:[:\-]|\t)\s*([A-Za-zÇĞİÖŞÜçğıöşü0-9\- ]{3,45}?)(?=\t|\r|\n|\s+(?:T\.?C\.?|TC|No|Bölüm|Bolum|Kurum|İşletme|Fakülte)|$)", RegexOptions.IgnoreCase);
            if (name.Success) fields["studentFullName"] = name.Groups[1].Value.Trim();

            var dept = Regex.Match(text, @"(?:Bölüm(?:ü|\s*/\s*Program)?|Bolum(?:u|\s*/\s*Program)?)\s*(?:[:\-]|\t)\s*([A-Za-zÇĞİÖŞÜçğıöşü\.\- ]{4,55}?)(?=\t|\r|\n|\s+(?:Kurum|Firma|E-?posta|Staj|Sınıf|Sinif)|$)", RegexOptions.IgnoreCase);
            if (dept.Success) fields["department"] = dept.Groups[1].Value.Trim();

            var comp = Regex.Match(text, @"(?:İşletme\s*(?:Unvan[ıi]|Ad[ıi])|Isletme\s*(?:Unvan[ıi]|Ad[ıi])|Kurum(?:\s*Ad[ıi])?|Firma(?:\s*Ad[ıi])?)\s*(?:[:\-]|\t)\s*([A-Za-zÇĞİÖŞÜçğıöşü0-9\.\-& ]{2,75}?)(?=\t|\r|\n|\s+(?:Kurum Adresi|İşletme Adresi|Staj|Tarih|Adres|Vergi)|$)", RegexOptions.IgnoreCase);
            if (comp.Success) fields["companyName"] = comp.Groups[1].Value.Trim();

            var compAddr = Regex.Match(text, @"(?:İşletme|Isletme|Kurum|İşyeri|Isyeri)\s*Adresi\s*(?:[:\-]|\t)\s*([^\t\r\n]{3,110}?)(?=\t|\r|\n|\s+(?:Staj|Muhendis|Mühendis|Ogretim|Öğretim|Banka)|$)", RegexOptions.IgnoreCase);
            if (compAddr.Success) fields["companyAddress"] = compAddr.Groups[1].Value.Trim();

            var addr = Regex.Match(text, @"(?<!Kurum\s)(?<!İşletme\s)(?<!Isletme\s)(?<!İşyeri\s)(?:İkametg[aâ]h\s*Adresi|Ikametgah\s*Adresi|Adres)\s*(?:[:\-]|\t)\s*([^\t\r\n]{8,120}?)(?=\t|\r|\n|\s+(?:Öğretim|Ogretim|Kurum|Firma|Staj)|$)", RegexOptions.IgnoreCase);
            if (addr.Success) fields["address"] = addr.Groups[1].Value.Trim();

            var acYear = Regex.Match(text, @"\b(20\d{2}\s*-\s*20\d{2}\s+(?:Güz|Guz|Bahar|Yaz))\b", RegexOptions.IgnoreCase);
            if (acYear.Success) fields["academicYear"] = acYear.Groups[1].Value.Trim();

            var email = Regex.Match(text, @"[a-zA-Z0-9._%+\-]+@[a-zA-Z0-9.\-]+\.[a-zA-Z]{2,}");
            if (email.Success) fields["email"] = email.Value;

            // Telefonu önce 'Telefon:' veya tab sütunundan ara; yoksa sayı sınırıyla (+90/0 + 5xx) eşleştir ki TC içinden parça almasın
            var phone = Regex.Match(text, @"(?:Telefon|Tel|GSM)\s*(?:[:\-]|\t)\s*((\+90|0)?\s*5\d{2}\s*\d{3}\s*\d{2}\s*\d{2})\b", RegexOptions.IgnoreCase);
            if (phone.Success)
                fields["phoneNumber"] = phone.Groups[1].Value.Trim();
            else
            {
                var phoneFallback = Regex.Match(text, @"(?<!\d)(\+90\s*|0\s*)?5\d{2}\s*\d{3}\s*\d{2}\s*\d{2}(?!\d)");
                if (phoneFallback.Success) fields["phoneNumber"] = phoneFallback.Value.Trim();
            }

            // Başlangıç/Bitiş tarihini önce etiketinden bul (üst bilgideki belge tarihiyle karışmasın), yoksa sırayla ilk 2 tarihi al
            text = Regex.Replace(text, @"(?<=Tarihi[\t :])([O0-9Il]{2})\s*(?=\.\d{2}\.20\d{2})",
                m => m.Groups[1].Value.Replace('O', '0').Replace('l', '1').Replace('I', '1'), RegexOptions.IgnoreCase);
            var startLabeled = Regex.Match(text, @"(?:Başlangıç|Baslangic|Basıangic|Baslangiç)\s*Tarihi\s*(?:[:\-]|\t)\s*(\d{2})\.(\d{2})\.(20\d{2})\b", RegexOptions.IgnoreCase);
            var endLabeled = Regex.Match(text, @"(?:Bitiş|Bitis)\s*Tarihi\s*(?:[:\-]|\t)\s*(\d{2})\.(\d{2})\.(20\d{2})\b", RegexOptions.IgnoreCase);
            if (startLabeled.Success)
                fields["startDate"] = $"{startLabeled.Groups[3].Value}-{startLabeled.Groups[2].Value}-{startLabeled.Groups[1].Value}";
            if (endLabeled.Success)
                fields["endDate"] = $"{endLabeled.Groups[3].Value}-{endLabeled.Groups[2].Value}-{endLabeled.Groups[1].Value}";

            if (!fields.ContainsKey("startDate") || !fields.ContainsKey("endDate"))
            {
                var range = Regex.Match(text, @"Staj\s*Tarihi\s*:\s*\d{2}\.\d{2}\.20\d{2}\s*[-–]\s*\d{2}\.\d{2}\.20\d{2}", RegexOptions.IgnoreCase);
                var dates = Regex.Matches(range.Value, @"\b(\d{2})\.(\d{2})\.(20\d{2})\b");
                if (!fields.ContainsKey("startDate") && dates.Count >= 1)
                    fields["startDate"] = $"{dates[0].Groups[3].Value}-{dates[0].Groups[2].Value}-{dates[0].Groups[1].Value}";
                if (!fields.ContainsKey("endDate") && dates.Count >= 2)
                    fields["endDate"] = $"{dates[1].Groups[3].Value}-{dates[1].Groups[2].Value}-{dates[1].Groups[1].Value}";
            }

            var days = Regex.Match(text, @"\b(\d{1,2})\s*(?:İş\s*Günü|Is\s*Gunu|iş\s*Günü|Gün(?:ü)?|Gun(?:u)?)\b", RegexOptions.IgnoreCase);
            if (!days.Success)
                days = Regex.Match(text, @"(?:Toplam\s*İş\s*Günü|Staj\s*Gün\s*Say[ıi]s[ıi]|Staj\s*Gun\s*Sa[yf]isi)\s*(?:[:\-]|\t)\s*(\d{1,2})\b", RegexOptions.IgnoreCase);
            if (days.Success) fields["declaredDaysCount"] = days.Groups[1].Value;

            var eng = Regex.Match(text, @"(?:Mühendis|Muhendis)\s*Say[ıi]s[ıi]\s*(?:[:\-]|\t)?\s*(\d{1,3})\b", RegexOptions.IgnoreCase);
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

            return info;
        }
    }
}
