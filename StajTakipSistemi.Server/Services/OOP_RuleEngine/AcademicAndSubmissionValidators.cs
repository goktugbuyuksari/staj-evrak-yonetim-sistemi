using System;
using System.Text.RegularExpressions;
using StajTakipSistemi.Server.Models.Domain;

namespace StajTakipSistemi.Server.Services.OOP_RuleEngine
{
    // Kalıtım (BaseValidator): Öğretim yılının ardışık olmasını (örn. 2026-2027), geçerli dönemi (Güz/Bahar/Yaz) ve staj başlangıç yılıyla uyumunu denetler.
    public class AcademicTermValidator : BaseValidator
    {
        public override string RuleName => "Öğretim Yılı ve Dönem Kontrolü (Kısıt 6.1)";
        public override string Category => "Akademik";

        // 2025-2026 gibi ardışık yıl ve Güz/Bahar/Yaz dönemi kontrolü
        public override RuleResult Evaluate(InternshipDocument document, StudentDatasetRecord? dbRecord)
        {
            if (string.IsNullOrWhiteSpace(document.AcademicYear))
            {
                return Error(RuleName, Category, "Öğretim yılı ve dönemi boş bırakılamaz.", "Örn: 2025-2026 Bahar", "AcademicYear");
            }

            var match = Regex.Match(document.AcademicYear.Trim(), @"^(\d{4})\s*-\s*(\d{4})\s+(Güz|Bahar|Yaz)$", RegexOptions.IgnoreCase);
            if (!match.Success)
            {
                return Error(RuleName, Category, "Öğretim yılı formatı 'YYYY-YYYY Dönem' şeklinde olmalıdır.", "Örn: 2025-2026 Bahar", "AcademicYear");
            }

            int y1 = int.Parse(match.Groups[1].Value);
            int y2 = int.Parse(match.Groups[2].Value);
            if (y2 != y1 + 1)
            {
                return Error(RuleName, Category, "Öğretim yılı yılları ardışık olmalıdır (Örn: 2025-2026).", "Yılları ardışık giriniz.", "AcademicYear");
            }

            // Doküman 6.3: Staj tarihleri beyan edilen öğretim yılı ile uyumlu olmalıdır
            if (document.StartDate != default)
            {
                int startYear = document.StartDate.Year;
                if (startYear < y1 || startYear > y2)
                {
                    return Error(
                        RuleName,
                        Category,
                        $"Staj başlangıç yılı ({startYear}) seçilen öğretim yılı ({y1}-{y2}) ile tutarsızdır! (Kısıt 6.3)",
                        $"Öğretim yılını '{startYear - 1}-{startYear} Bahar' veya '{startYear}-{startYear + 1} Güz' şeklinde güncelleyiniz.",
                        "AcademicYear"
                    );
                }
            }

            return Success(RuleName, Category, $"Öğretim yılı, dönem ve staj tarihleri kurala uygundur ({document.AcademicYear}).", "AcademicYear");
        }
    }

    // Kalıtım (BaseValidator): Staj başlangıcı - teslim tarihi >= 30 gün şartını denetler; ihlalde dinamik olarak en geç teslim tarihini (StartDate - 30 gün) önerir.
    public class SubmissionDateValidator : BaseValidator
    {
        public override string RuleName => "30 Gün Önceden Teslim Kuralı (Kısıt 6.2)";
        public override string Category => "Tarih";

        // Teslim tarihi staj başlangıcından en az 30 gün önce olmalıdır
        public override RuleResult Evaluate(InternshipDocument document, StudentDatasetRecord? dbRecord)
        {
            if (document.StartDate == default)
            {
                return Error(RuleName, Category, "Staj başlangıç tarihi belirtilmelidir.", field: "StartDate");
            }

            DateTime submission = document.SubmissionDate != default ? document.SubmissionDate.Date : DateTime.Today;
            DateTime start = document.StartDate.Date;

            int daysDifference = (start - submission).Days;
            if (daysDifference < 30)
            {
                string suggestedDate = start.AddDays(-30).ToString("dd.MM.yyyy");
                return Error(
                    RuleName, 
                    Category, 
                    $"Staj evrakı staj başlangıç tarihinden en az 30 gün önce teslim edilmelidir! (Mevcut fark: {daysDifference} gün)", 
                    $"Önerilen en geç teslim tarihi: {suggestedDate}",
                    "SubmissionDate"
                );
            }

            return Success(RuleName, Category, $"Evrak teslim tarihi staj başlangıcından {daysDifference} gün öncedir (30 gün şartı sağlandı).", "SubmissionDate");
        }
    }
}
