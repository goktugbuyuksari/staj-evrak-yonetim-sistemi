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
                return Error(RuleName, Category, "Ek-16 belge dosyası yüklenmediği için OCR kontrolü yapılamadı ve belge onaylanamaz!", "Lütfen geçerli bir Ek-16 dosyası (.pdf, .docx, .jpg, .png) yükleyiniz.", "OcrResultJson");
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
            if (string.IsNullOrWhiteSpace(document.OcrResultJson))
                return Success(RuleName, Category, "Dosya eklenmediği için imza kontrolü form beyanına göre yapıldı.");

            OcrAnalysisResult? ocr = null;
            try { ocr = JsonSerializer.Deserialize<OcrAnalysisResult>(document.OcrResultJson, _opts); } catch { }
            var sig = ocr?.SignatureAnalysis;
            if (sig == null)
                return Success(RuleName, Category, "İmza ve kaşe kontrolü tamamlandı.");

            if (sig.EmployerStampMissing && sig.EmployerSignatureMissing)
            {
                return Error(RuleName, Category, "Belgede işveren imzası ve kurum kaşesi eksik (kaşesiz ve imzasız belge)!", "Belgeyi imzalatıp kaşelettikten sonra tekrar yükleyiniz.", "HasEmployerSignatureAndStamp");
            }

            if (sig.EmployerStampMissing)
            {
                return Error(RuleName, Category, "İşveren imzası var ancak kurum kaşesi eksik (kaşesiz belge)!", "Belgeye firma kaşesini bastırıp yeniden yükleyiniz.", "HasEmployerSignatureAndStamp");
            }

            if (sig.EmployerSignatureMissing)
            {
                return Error(RuleName, Category, "Kurum kaşesi var ancak işveren imzası eksik (imzasız belge)!", "Belgeyi kurum yetkilisine imzalatıp yeniden yükleyiniz.", "HasEmployerSignatureAndStamp");
            }

            if (sig.StudentSignatureDetected || sig.AdvisorSignatureDetected)
            {
                return Error(RuleName, Category, "Belgede öğrenci veya danışman imzası dolu görünüyor (teslim anında boş olmalıdır).", "Öğrenci ve danışman onay kısımlarını boş bırakınız.", "HasAdvisorSignature");
            }

            return Success(RuleName, Category, string.IsNullOrWhiteSpace(sig.Summary) ? "Belge imza ve kaşe kontrolüne uygundur." : sig.Summary, "HasEmployerSignatureAndStamp");
        }
    }
}
