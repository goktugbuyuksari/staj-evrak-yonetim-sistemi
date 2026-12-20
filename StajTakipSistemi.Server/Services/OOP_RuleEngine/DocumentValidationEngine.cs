using System;
using System.Collections.Generic;
using System.Linq;
using StajTakipSistemi.Server.Models.Domain;

namespace StajTakipSistemi.Server.Services.OOP_RuleEngine
{
    // Soyutlama (DI Sözleşmesi): Controller'lar doğrudan motor sınıfına değil bu arayüze bağımlıdır (Dependency Inversion).
    public interface IDocumentValidationEngine
    {
        ValidationReport ValidateDocument(InternshipDocument document, StudentDatasetRecord? dbRecord);
    }

    // Çok Biçimlilik (Polymorphism) + Açık/Kapalı (Open/Closed): 13 farklı kural tek List<IValidationRule> içinde tutulur; yeni kural eklendiğinde motorun döngüsü değişmez.
    public class DocumentValidationEngine : IDocumentValidationEngine
    {
        // Kapsülleme: Kural listesi ve tatil servisi private readonly tutularak dış müdahale engellenir.
        private readonly List<IValidationRule> _rules;
        private readonly IHolidayService _holidayService;

        // Constructor Injection: IHolidayService arayüzü DI container tarafından enjekte edilip gün hesaplayıcı kurala aktarılır.
        public DocumentValidationEngine(IHolidayService holidayService)
        {
            _holidayService = holidayService;
            // Polimorfik kural kaydı: İlk 10 kural vize çekirdeği, son 3 kural (DocumentContentMatch, OcrEmptyFields, OcrSignatureAndStamp) final eklentileridir.
            _rules = new List<IValidationRule>
            {
                new TcIdentityValidator(),
                new ForeignIdentityValidator(),
                new AddressFormatValidator(),
                new ContactInfoValidator(),
                new AcademicTermValidator(),
                new SubmissionDateValidator(),
                new InternshipWorkDaysValidator(_holidayService),
                new EmployerApprovalValidator(),
                new EngineerCountValidator(),
                new DatasetMatchValidator(),
                new DocumentContentMatchValidator(),
                new OcrEmptyFieldsValidator(),
                new OcrSignatureAndStampValidator()
            };
        }

        public ValidationReport ValidateDocument(InternshipDocument document, StudentDatasetRecord? dbRecord)
        {
            var report = new ValidationReport
            {
                DeclaredDays = document.DeclaredDaysCount
            };

            // Önerilen teslim tarihini hesapla (Staj başlangıcından 30 gün öncesi)
            if (document.StartDate != default)
            {
                report.SuggestedSubmissionDate = document.StartDate.AddDays(-30).ToString("dd.MM.yyyy");
            }

            // Mühendis sayısı kontrolü
            report.NeedsEngineerDepartmentPrompt = document.EngineerCount < 5;

            // Çok Biçimlilik (Runtime Polymorphism): Döngü hangi somut sınıfın çalıştığını bilmez; her nesne kendi override Evaluate() metodunu işletir (if/switch zinciri yok).
            foreach (var rule in _rules)
            {
                var result = rule.Evaluate(document, dbRecord);
                report.Results.Add(result);

                if (result.Severity == RuleSeverity.Error)
                {
                    report.ErrorCount++;
                    if (rule is DatasetMatchValidator)
                    {
                        report.DatasetMismatches.Add(result.Message);
                    }
                }
                else if (result.Severity == RuleSeverity.Warning)
                {
                    report.WarningCount++;
                }
                else
                {
                    report.PassedCount++;
                }
            }

            // Karar Kuralı: En az 1 kritik Error varsa belge 'Hatalı / Eksik' olur; ErrorCount == 0 ise 'Tamamlandı' olarak onaylanır ve kilitlenir.
            report.IsOverallValid = report.ErrorCount == 0;
            if (report.IsOverallValid)
            {
                // Hata yoksa belge onaylanır ve Tamamlandı aşamasına geçebilir
                report.FinalStatus = DocumentStatuses.Tamamlandi;
            }
            else
            {
                // Hata veya eksik varsa statü Hatalı / Eksik olur
                report.FinalStatus = DocumentStatuses.HataliEksik;
            }

            return report;
        }
    }
}
