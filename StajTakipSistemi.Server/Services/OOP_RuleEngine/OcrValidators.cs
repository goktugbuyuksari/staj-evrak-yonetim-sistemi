using System.Text.Json;
using StajTakipSistemi.Server.Models.Domain;

namespace StajTakipSistemi.Server.Services.OOP_RuleEngine
{
    // Kalıtım (BaseValidator — Final): OCR sonucundaki eksik/okunamayan alanları denetler; dosya yüklenmeden gelen başvuruları kesin Error ile reddeder.
    public class OcrEmptyFieldsValidator : BaseValidator
    {
        public override string RuleName => "OCR Boş Alan Kontrolü (Bölüm 4.5)";
        public override string Category => "OCR Kontrolü";

        private static readonly JsonSerializerOptions _opts = new() { PropertyNameCaseInsensitive = true };

        public override RuleResult Evaluate(InternshipDocument document, StudentDatasetRecord? dbRecord)
        {
            if (string.IsNullOrWhiteSpace(document.OcrResultJson))
            {
                return Error(RuleName, Category, "Ek-16 belge dosyası yüklenmediği için OCR kontrolü yapılamadı ve belge onaylanamaz!", "Lütfen geçerli bir Ek-16 dosyası (.pdf, .docx, .jpg, .png, .webp) yükleyiniz.", "OcrResultJson");
            }

            OcrAnalysisResult? ocr = null;
            try { ocr = JsonSerializer.Deserialize<OcrAnalysisResult>(document.OcrResultJson, _opts); } catch { }
            if (ocr == null)
                return Warning(RuleName, Category, "OCR verisi okunamadı.", field: "OcrResultJson");

            if (ocr.MissingFields.Count == 0 && ocr.ExtractedFields.Count >= 5)
            {
                return Success(RuleName, Category, $"OCR taraması tamamlandı (Güven: %{ocr.ConfidenceScore:F1}). Tüm zorunlu alanlar belgede bulundu.", "OcrResultJson");
            }

            if (ocr.MissingFields.Count > 0)
            {
                string missing = string.Join(", ", ocr.MissingFields);
                return Warning(RuleName, Category, $"OCR taramasında belgede şu alanlar bulunamadı: {missing}.", "Belgenin eksiksiz ve okunaklı olduğundan emin olunuz.", "OcrResultJson");
            }

            return Warning(RuleName, Category, "Belgeden yeterli metin okunamadı.", "Daha net bir PDF veya Word belgesi yükleyiniz.", "OcrResultJson");
        }
    }

    // Kalıtım (BaseValidator — Final): OcrService'in imza/kaşe analizini değerlendirir; kaşesiz, imzasız veya öğrenci/danışman imzası dolu belgeleri kesin Error ile durdurur.
    public class OcrSignatureAndStampValidator : BaseValidator
    {
        public override string RuleName => "OCR İmza ve Kaşe Kontrolü (Bölüm 4.5 & 6.4)";
        public override string Category => "OCR Kontrolü";

        private static readonly JsonSerializerOptions _opts = new() { PropertyNameCaseInsensitive = true };

        public override RuleResult Evaluate(InternshipDocument document, StudentDatasetRecord? dbRecord)
        {
            OcrSignatureAnalysis? sig = null;
            try { sig = JsonSerializer.Deserialize<OcrAnalysisResult>(document.OcrResultJson ?? "{}", _opts)?.SignatureAnalysis; }
            catch (JsonException) { }
            if (sig == null || sig.RequiresReview || !sig.AnalyzedVisually)
                return Error(RuleName, Category, sig?.RequiresReview == true ? sig.Summary : "İmza ve kaşe doğrulanamadı. Manuel kontrol gerekli.", "Net belge yükleyiniz.", "OcrResultJson");
            if (sig.EmployerSignatureMissing || sig.EmployerStampMissing || !sig.EmployerStampOrSignatureDetected || sig.StudentSignatureDetected || sig.AdvisorSignatureDetected || sig.UniversityApprovalDetected)
                return Error(RuleName, Category, sig.Summary, "Onay alanlarını kontrol edin.", "OcrResultJson");
            return Success(RuleName, Category, sig.Summary);
        }
    }
}
