using System;
using System.Collections.Generic;
using System.Text.RegularExpressions;
using StajTakipSistemi.Server.Models.Domain;

namespace StajTakipSistemi.Server.Services.OOP_RuleEngine
{
    // Kalıtım (BaseValidator): Öğrencinin formda beyan ettiği bilgileri, adminin yüklediği StudentDatasetRecords tablosuyla çapraz doğrular.
    public class DatasetMatchValidator : BaseValidator
    {
        public override string RuleName => "Öğrenci Ana Veri Seti Çapraz Eşleşme Kontrolü (Bölüm 4.3)";
        public override string Category => "Veri Seti Eşleşmesi";

        // Hata/Uyarı Ayrımı: Ad, TC, Öğrenci No veya Uyruk uyuşmazlığı kritik Error (belgeyi reddeder); Bölüm/E-posta/Telefon farkı ise Warning olarak raporlanır.
        public override RuleResult Evaluate(InternshipDocument document, StudentDatasetRecord? dbRecord)
        {
            if (dbRecord == null)
            {
                return Warning(
                    RuleName,
                    Category,
                    $"'{document.StudentFullName}' (No: {document.StudentNumber}) için sistemde önceden yüklenmiş ana veri seti kaydı bulunamadı.",
                    "Admin panelinden öğrenci CSV veri setinin yüklendiğinden emin olunuz.",
                    "StudentNumber"
                );
            }

            var criticalMismatches = new List<string>();
            var minorMismatches = new List<string>();

            // 1. Ad Soyad kontrolü (PDF/OCR ASCII harf farklarını tolere etmek için Türkçe normalize ile karşılaştır)
            if (!string.Equals(NormalizeTr(document.StudentFullName), NormalizeTr(dbRecord.FullName), StringComparison.Ordinal))
            {
                criticalMismatches.Add($"Ad Soyad uyuşmuyor (Form: '{document.StudentFullName}', DB: '{dbRecord.FullName}')");
            }

            // 2. T.C. / Yabancı Kimlik No kontrolü
            if (!string.Equals(document.StudentTcNo?.Trim(), dbRecord.TcNo?.Trim(), StringComparison.Ordinal))
            {
                criticalMismatches.Add($"Kimlik No uyuşmuyor (Form: '{document.StudentTcNo}', DB: '{dbRecord.TcNo}')");
            }

            // 3. Öğrenci Numarası kontrolü
            if (!string.IsNullOrWhiteSpace(dbRecord.StudentNumber) &&
                !string.Equals(document.StudentNumber?.Trim(), dbRecord.StudentNumber.Trim(), StringComparison.OrdinalIgnoreCase))
            {
                criticalMismatches.Add($"Öğrenci No uyuşmuyor (Form: '{document.StudentNumber}', DB: '{dbRecord.StudentNumber}')");
            }

            // 4. Uyruk kontrolü
            if (!string.IsNullOrWhiteSpace(dbRecord.Nationality) &&
                !string.Equals(document.Nationality?.Trim(), dbRecord.Nationality.Trim(), StringComparison.OrdinalIgnoreCase))
            {
                criticalMismatches.Add($"Uyruk uyuşmuyor (Form: '{document.Nationality}', DB: '{dbRecord.Nationality}')");
            }

            // 5. Bölüm kontrolü
            if (!string.IsNullOrWhiteSpace(dbRecord.Department) &&
                !string.Equals(NormalizeTr(document.Department), NormalizeTr(dbRecord.Department), StringComparison.Ordinal))
            {
                minorMismatches.Add($"Bölüm farklı (Form: '{document.Department}', DB: '{dbRecord.Department}')");
            }

            // 6. E-posta kontrolü
            if (!string.IsNullOrWhiteSpace(dbRecord.Email) &&
                !string.Equals(document.Email?.Trim(), dbRecord.Email.Trim(), StringComparison.OrdinalIgnoreCase))
            {
                minorMismatches.Add($"E-posta farklı (Form: '{document.Email}', DB: '{dbRecord.Email}')");
            }

            // 7. Telefon kontrolü (sadece rakamları karşılaştır)
            string docPhoneDigits = Regex.Replace(document.PhoneNumber ?? "", @"\D", "");
            string dbPhoneDigits = Regex.Replace(dbRecord.PhoneNumber ?? "", @"\D", "");
            if (!string.IsNullOrWhiteSpace(dbPhoneDigits) && !string.IsNullOrWhiteSpace(docPhoneDigits) &&
                !docPhoneDigits.EndsWith(dbPhoneDigits) && !dbPhoneDigits.EndsWith(docPhoneDigits))
            {
                minorMismatches.Add($"Telefon farklı (Form: '{document.PhoneNumber}', DB: '{dbRecord.PhoneNumber}')");
            }

            if (criticalMismatches.Count > 0)
            {
                string allIssues = string.Join(" | ", criticalMismatches);
                if (minorMismatches.Count > 0)
                    allIssues += " | Ayrıca: " + string.Join(" | ", minorMismatches);

                return Error(
                    RuleName,
                    Category,
                    $"Öğrenci kimlik bilgileri veri tabanındaki resmi kayıtla uyuşmuyor! {allIssues}",
                    $"Resmi DB Kaydı: {dbRecord.FullName} | No: {dbRecord.StudentNumber} | TC: {dbRecord.TcNo} | Uyruk: {dbRecord.Nationality}",
                    "StudentTcNo"
                );
            }

            if (minorMismatches.Count > 0)
            {
                return Warning(
                    RuleName,
                    Category,
                    $"Temel kimlik bilgileri eşleşti ancak şu iletişim/bölüm alanlarında veri setiyle fark bulundu: {string.Join(" | ", minorMismatches)}",
                    $"Veri seti bilgileri: {dbRecord.Department}, {dbRecord.Email}, {dbRecord.PhoneNumber}",
                    "Email"
                );
            }

            return Success(
                RuleName,
                Category,
                $"Belgedeki tüm öğrenci bilgileri (Ad, TC, No, Uyruk, Bölüm, E-posta, Telefon) sistemdeki resmi veri seti kaydıyla ({dbRecord.FullName} - {dbRecord.StudentNumber}) %100 uyuşmaktadır."
            );
        }

        private static string NormalizeTr(string? s)
        {
            if (string.IsNullOrWhiteSpace(s)) return string.Empty;
            return s.Trim().ToLowerInvariant()
                .Replace('ç', 'c').Replace('ğ', 'g').Replace('ı', 'i')
                .Replace('İ', 'i').Replace('ö', 'o').Replace('ş', 's').Replace('ü', 'u');
        }
    }
}
