using System;

namespace StajTakipSistemi.Server.Models.Domain
{
    public static class DocumentStatuses
    {
        public const string Yuklendi = "Yüklendi";
        public const string Inceleniyor = "İnceleniyor";
        public const string HataliEksik = "Hatalı / Eksik";
        public const string Onaylandi = "Onaylandı";
        public const string Tamamlandi = "Tamamlandı";
    }

    /// <summary>
    /// NYP - KAPSÜLLEME (Encapsulation): Ek-16 Staj Başvuru Belgesi Varlığı.
    /// Belge durum geçişleri ve değişmezlik (immutability) kuralları burada kapsüllenir.
    /// </summary>
    // Ek-16 staj belgesi alanları ve değişmezlik kuralları
    public class InternshipDocument
    {
        public int Id { get; set; }
        public int StudentUserId { get; set; }
        public string StudentUsername { get; set; } = string.Empty;

        // Dosya bilgileri
        public string FileName { get; set; } = string.Empty;
        public string FilePath { get; set; } = string.Empty;
        public string FileExtension { get; set; } = string.Empty;
        public long FileSizeBytes { get; set; }

        // Öğrenci Belge Alanları
        public string StudentFullName { get; set; } = string.Empty;
        public string StudentTcNo { get; set; } = string.Empty;
        public string Nationality { get; set; } = "TC"; // TC veya Yabancı
        public string StudentNumber { get; set; } = string.Empty;
        public string Department { get; set; } = string.Empty;
        public string Address { get; set; } = string.Empty;
        public string PhoneNumber { get; set; } = string.Empty;
        public string Email { get; set; } = string.Empty;
        public string? FaxNumber { get; set; } // Boş bırakılabilir (nullable)

        // Tarih ve Staj Planı Alanları
        public string AcademicYear { get; set; } = "2025-2026 Bahar";
        public DateTime SubmissionDate { get; set; } = DateTime.Today;
        public DateTime StartDate { get; set; }
        public DateTime EndDate { get; set; }
        public string SelectedDaysOfWeek { get; set; } = "Pazartesi,Salı,Çarşamba,Perşembe,Cuma";
        public int DeclaredDaysCount { get; set; } = 20;

        // İşveren ve Mühendis Alanları
        public string CompanyName { get; set; } = string.Empty;
        public string CompanyAddress { get; set; } = string.Empty;
        public int EngineerCount { get; set; } = 1;
        public string? EngineerGraduationDepartment { get; set; }

        // İmza ve Onay Alanları (Beklenen: Öğrenci ve Danışman BOŞ, İşveren DOLU)
        public bool HasStudentSignature { get; set; } = false;
        public bool HasAdvisorSignature { get; set; } = false;
        public bool HasEmployerSignatureAndStamp { get; set; } = true;

        // Google Form URL ve Otomatik Gönderim Alanları (Doküman Bölüm 4.6 - Final)
        public string? GoogleFormUrl { get; set; }
        public bool GoogleFormSubmitted { get; set; } = false;
        public DateTime? GoogleFormSubmittedAt { get; set; }
        public string? GoogleFormSubmissionLog { get; set; }

        // Belge Statüsü (Kapsüllenmiş yönetim)
        public string Status { get; set; } = DocumentStatuses.Yuklendi;
        public bool IsApproved { get; set; } = false;
        public string ValidationReportJson { get; set; } = string.Empty;
        public string? ExtractedText { get; set; }

        // OCR / Görüntü İşleme Analiz Sonuçları (Doküman Bölüm 4.5 - Final)
        public string? OcrResultJson { get; set; }
        public double OcrConfidenceScore { get; set; } = 0;

        // Ek-17 Otomatik Belge Üretim Takibi (Doküman Bölüm 4.7 - Final)
        public bool Ek17Generated { get; set; } = false;
        public DateTime? Ek17GeneratedAt { get; set; }

        public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
        public DateTime? UpdatedAt { get; set; }

        /// <summary>
        /// Doküman Bölüm 5: Tamamlandı statüsündeki belgeler bir daha öğrenci tarafından güncellenemez veya silinemez!
        /// </summary>
        // 'Tamamlandı' statüsündeki evrak öğrenci tarafından değiştirilemez
        public bool CanStudentModify()
        {
            return Status != DocumentStatuses.Tamamlandi;
        }

        // 'Tamamlandı' statüsündeki evrak öğrenci tarafından silinemez
        public bool CanStudentDelete()
        {
            return Status != DocumentStatuses.Tamamlandi;
        }

        /// <summary>
        /// Belge statüsünü güvenli bir şekilde günceller.
        /// </summary>
        public void UpdateStatus(string newStatus, bool isAdmin = false)
        {
            if (Status == DocumentStatuses.Tamamlandi && !isAdmin)
            {
                throw new InvalidOperationException("Tamamlandı statüsündeki evrak yalnızca yönetici tarafından değiştirilebilir.");
            }

            Status = newStatus;
            UpdatedAt = DateTime.UtcNow;

            if (newStatus == DocumentStatuses.Onaylandi || newStatus == DocumentStatuses.Tamamlandi)
            {
                IsApproved = true;
            }
            else
            {
                IsApproved = false;
            }
        }

        // Google Form otomatik gönderim durumunu günceller (Doküman 4.6)
        public void MarkGoogleFormSubmitted(bool success, string logJson)
        {
            GoogleFormSubmitted = success;
            GoogleFormSubmittedAt = DateTime.UtcNow;
            GoogleFormSubmissionLog = logJson;
            UpdatedAt = DateTime.UtcNow;
        }

        // Ek-17 otomatik belge üretim kaydını işler (Doküman 4.7)
        public void MarkEk17Generated()
        {
            Ek17Generated = true;
            Ek17GeneratedAt = DateTime.UtcNow;
            UpdatedAt = DateTime.UtcNow;
        }
    }
}
