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

            // 2) Harici OCR Aşama (Fallback): Dosya PNG/JPG görselse veya taranmış PDF'ten yerel metin çıkmadıysa önce OCR.space API, limit/bağlantı hatasında Windows Yerel Türkçe OCR denenir.
            if (isImage || (ext == ".pdf" && string.IsNullOrWhiteSpace(text)))
            {
                string apiText = await SendToOcrSpaceApiAsync(fileBytes, fileName, ext);
                if (!string.IsNullOrWhiteSpace(apiText))
                {
                    text = apiText;
                    result.ProviderUsed = "OCR.space API (Türkçe OCR)";
                }
                else
                {
                    string winText = await RunWindowsOcrFallbackAsync(fileBytes, ext);
                    if (!string.IsNullOrWhiteSpace(winText))
                    {
                        text = winText;
                        result.ProviderUsed = "Windows Yerel Türkçe OCR";
                    }
                    else if (isImage)
                    {
                        result.DetectedWarnings.Add("Harici ve yerel OCR servisleriyle metin okunamadı.");
                    }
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

        // Çevrimdışı Yedek OCR (Windows.Data.Pdf + Windows.Media.Ocr): OCR.space hız limitine (429) takıldığında veya internet yokken her türlü PDF ve görseli (PNG/JPG) satır/sütun düzeninde okur.
        private static async Task<string> RunWindowsOcrFallbackAsync(byte[] fileBytes, string ext)
        {
            if (!RuntimeInformation.IsOSPlatform(OSPlatform.Windows))
                return string.Empty;

            string tempFile = Path.Combine(Path.GetTempPath(), $"staj_ocr_{Guid.NewGuid():N}{ext}");
            string tempPs1 = Path.Combine(Path.GetTempPath(), $"staj_ocr_{Guid.NewGuid():N}.ps1");
            try
            {
                await File.WriteAllBytesAsync(tempFile, fileBytes);
                string psScript = @"
param([string]$FilePath)
[Console]::OutputEncoding = [System.Text.Encoding]::UTF8
Add-Type -AssemblyName System.Runtime.WindowsRuntime
$asTaskGeneric = ([System.WindowsRuntimeSystemExtensions].GetMethods() | Where-Object { $_.Name -eq 'AsTask' -and $_.GetParameters().Count -eq 1 -and $_.GetParameters()[0].ParameterType.Name -eq 'IAsyncOperation`1' })[0]
$asTaskAction = ([System.WindowsRuntimeSystemExtensions].GetMethods() | Where-Object { $_.Name -eq 'AsTask' -and $_.GetParameters().Count -eq 1 -and $_.GetParameters()[0].ParameterType.Name -eq 'IAsyncAction' })[0]
Function Await($WinRtTask, $ResultType) {
    $asTask = $asTaskGeneric.MakeGenericMethod($ResultType)
    $netTask = $asTask.Invoke($null, @($WinRtTask))
    $netTask.Wait(-1) | Out-Null
    $netTask.Result
}
Function AwaitAction($WinRtTask) {
    $netTask = $asTaskAction.Invoke($null, @($WinRtTask))
    $netTask.Wait(-1) | Out-Null
}
[Windows.Storage.StorageFile,Windows.Storage,ContentType=WindowsRuntime] | Out-Null
[Windows.Storage.Streams.InMemoryRandomAccessStream,Windows.Storage.Streams,ContentType=WindowsRuntime] | Out-Null
[Windows.Graphics.Imaging.BitmapDecoder,Windows.Graphics.Imaging,ContentType=WindowsRuntime] | Out-Null
[Windows.Media.Ocr.OcrEngine,Windows.Foundation,ContentType=WindowsRuntime] | Out-Null
[Windows.Data.Pdf.PdfDocument,Windows.Data.Pdf,ContentType=WindowsRuntime] | Out-Null
[Windows.Data.Pdf.PdfPageRenderOptions,Windows.Data.Pdf,ContentType=WindowsRuntime] | Out-Null

$file = Await ([Windows.Storage.StorageFile]::GetFileFromPathAsync($FilePath)) ([Windows.Storage.StorageFile])
$engine = [Windows.Media.Ocr.OcrEngine]::TryCreateFromUserProfileLanguages()
if ($null -eq $engine) { exit 0 }

$ext = [System.IO.Path]::GetExtension($FilePath).ToLowerInvariant()
$streams = @()
if ($ext -eq '.pdf') {
    $pdfDoc = Await ([Windows.Data.Pdf.PdfDocument]::LoadFromFileAsync($file)) ([Windows.Data.Pdf.PdfDocument])
    $maxPages = [Math]::Min([int]$pdfDoc.PageCount, 3)
    for ($p = 0; $p -lt $maxPages; $p++) {
        $page = $pdfDoc.GetPage([uint32]$p)
        $mem = New-Object Windows.Storage.Streams.InMemoryRandomAccessStream
        $opts = New-Object Windows.Data.Pdf.PdfPageRenderOptions
        $opts.DestinationWidth = [uint32]([Math]::Max(1600, $page.Size.Width * 2))
        AwaitAction ($page.RenderToStreamAsync($mem, $opts))
        $mem.Seek(0)
        $streams += $mem
    }
} else {
    $streams += (Await ($file.OpenAsync([Windows.Storage.FileAccessMode]::Read)) ([Windows.Storage.Streams.IRandomAccessStream]))
}

foreach ($s in $streams) {
    $decoder = Await ([Windows.Graphics.Imaging.BitmapDecoder]::CreateAsync($s)) ([Windows.Graphics.Imaging.BitmapDecoder])
    $bitmap = Await ($decoder.GetSoftwareBitmapAsync()) ([Windows.Graphics.Imaging.SoftwareBitmap])
    $res = Await ($engine.RecognizeAsync($bitmap)) ([Windows.Media.Ocr.OcrResult])
    $words = @()
    foreach ($line in $res.Lines) {
        foreach ($w in $line.Words) {
            $words += [PSCustomObject]@{ Text = $w.Text; X = $w.BoundingRect.X; Y = $w.BoundingRect.Y; R = ($w.BoundingRect.X + $w.BoundingRect.Width); H = $w.BoundingRect.Height }
        }
    }
    $rows = @()
    foreach ($w in ($words | Sort-Object Y, X)) {
        $placed = $false
        for ($i = $rows.Count - 1; $i -ge 0; $i--) {
            $tol = [Math]::Max(10, $rows[$i].H * 0.65)
            if ([Math]::Abs($w.Y - $rows[$i].Y) -le $tol) { $rows[$i].Items += $w; $placed = $true; break }
        }
        if (-not $placed) { $rows += [PSCustomObject]@{ Y = $w.Y; H = $w.H; Items = @($w) } }
    }
    foreach ($row in ($rows | Sort-Object Y)) {
        $items = $row.Items | Sort-Object X
        $sb = New-Object System.Text.StringBuilder
        $prevR = -1
        foreach ($it in $items) {
            if ($prevR -ge 0) {
                if (($it.X - $prevR) -gt ($it.H * 1.6)) { [void]$sb.Append(""`t"") } else { [void]$sb.Append(' ') }
            }
            [void]$sb.Append($it.Text)
            $prevR = $it.R
        }
        Write-Output $sb.ToString()
    }
}";
                await File.WriteAllTextAsync(tempPs1, psScript, Encoding.UTF8);

                var psi = new ProcessStartInfo
                {
                    FileName = "powershell",
                    Arguments = $"-NoProfile -ExecutionPolicy Bypass -File \"{tempPs1}\" -FilePath \"{tempFile}\"",
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    StandardOutputEncoding = Encoding.UTF8,
                    UseShellExecute = false,
                    CreateNoWindow = true
                };

                using var proc = Process.Start(psi);
                if (proc == null) return string.Empty;

                var readTask = proc.StandardOutput.ReadToEndAsync();
                var completed = await Task.WhenAny(readTask, Task.Delay(TimeSpan.FromSeconds(20)));
                if (completed != readTask)
                {
                    try { proc.Kill(true); } catch { }
                    return string.Empty;
                }

                return (await readTask).Trim();
            }
            catch
            {
                return string.Empty;
            }
            finally
            {
                try { if (File.Exists(tempFile)) File.Delete(tempFile); } catch { }
                try { if (File.Exists(tempPs1)) File.Delete(tempPs1); } catch { }
            }
        }

        // Otomatik Form Doldurma: Hem klasik 'Etiket: Değer' hem de tablolu Ek-16 ('Etiket\tDeğer') çıktılarından tüm zorunlu alanları Regex ile ayıklar.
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
            var startLabeled = Regex.Match(text, @"(?:Başlangıç|Baslangic|Basıangic|Baslangiç)\s*Tarihi\s*(?:[:\-]|\t)\s*(\d{2})\.(\d{2})\.(20\d{2})\b", RegexOptions.IgnoreCase);
            var endLabeled = Regex.Match(text, @"(?:Bitiş|Bitis)\s*Tarihi\s*(?:[:\-]|\t)\s*(\d{2})\.(\d{2})\.(20\d{2})\b", RegexOptions.IgnoreCase);
            if (startLabeled.Success)
                fields["startDate"] = $"{startLabeled.Groups[3].Value}-{startLabeled.Groups[2].Value}-{startLabeled.Groups[1].Value}";
            if (endLabeled.Success)
                fields["endDate"] = $"{endLabeled.Groups[3].Value}-{endLabeled.Groups[2].Value}-{endLabeled.Groups[1].Value}";

            if (!fields.ContainsKey("startDate") || !fields.ContainsKey("endDate"))
            {
                var dates = Regex.Matches(text, @"\b(\d{2})\.(\d{2})\.(20\d{2})\b");
                if (!fields.ContainsKey("startDate") && dates.Count >= 1)
                    fields["startDate"] = $"{dates[0].Groups[3].Value}-{dates[0].Groups[2].Value}-{dates[0].Groups[1].Value}";
                if (!fields.ContainsKey("endDate") && dates.Count >= 2)
                    fields["endDate"] = $"{dates[1].Groups[3].Value}-{dates[1].Groups[2].Value}-{dates[1].Groups[1].Value}";
            }

            var days = Regex.Match(text, @"\b(\d{1,2})\s*(?:İş\s*Günü|Is\s*Gunu|iş\s*Günü|Gün(?:ü)?|Gun(?:u)?)\b", RegexOptions.IgnoreCase);
            if (!days.Success)
                days = Regex.Match(text, @"(?:Toplam\s*İş\s*Günü|Staj\s*Gün\s*Say[ıi]s[ıi]|Staj\s*Gun\s*Sayisi)\s*(?:[:\-]|\t)\s*(\d{1,2})\b", RegexOptions.IgnoreCase);
            if (days.Success) fields["declaredDaysCount"] = days.Groups[1].Value;

            var eng = Regex.Match(text, @"(?:Mühendis|Muhendis)\s*Say[ıi]s[ıi]\s*(?:[:\-]|\t)?\s*(\d{1,3})\b", RegexOptions.IgnoreCase);
            if (!eng.Success)
                eng = Regex.Match(text, @"(?:Çalışan|Calisan)\s*Say[ıi]s[ıi]\s*(?:[:\-]|\t)?\s*(\d{1,4})\b", RegexOptions.IgnoreCase);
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
