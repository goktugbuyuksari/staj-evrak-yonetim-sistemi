using System;

namespace StajTakipSistemi.Server.Models.Domain
{
    // Belge durum sabitleri: Yazım hatasını önlemek için tüm statü karşılaştırmaları bu sabitler üzerinden yapılır.
    public static class DocumentStatuses
    {
        public const string Yuklendi = "Yüklendi";
        public const string Inceleniyor = "İnceleniyor";
        public const string HataliEksik = "Hatalı / Eksik";
        public const string Onaylandi = "Onaylandı";
        public const string Tamamlandi = "Tamamlandı";
    }

    // Kapsülleme (Encapsulation): Ek-16 başvuru varlığı; durum geçişi, değişmezlik (immutability), Google Form ve Ek-17 kayıtları metotlarla korunur.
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

        // Final (Google Form): Belge 'Tamamlandı' olunca otomatik gönderim durumu, zamanı ve logu burada saklanır.
        public string? GoogleFormUrl { get; set; }
        public bool GoogleFormSubmitted { get; set; } = false;
        public DateTime? GoogleFormSubmittedAt { get; set; }
        public string? GoogleFormSubmissionLog { get; set; }

        // Belge statüsü, 13 kuralın JSON raporu ve belgeden okunan ham metin.
        public string Status { get; set; } = DocumentStatuses.Yuklendi;
        public bool IsApproved { get; set; } = false;
        public string ValidationReportJson { get; set; } = string.Empty;
        public string? ExtractedText { get; set; }

        // Final (OCR): OCR.space / yerel okuyucu analiz sonucu ve güven skoru (%) saklanır.
        public string? OcrResultJson { get; set; }
        public double OcrConfidenceScore { get; set; } = 0;

        // Final (Ek-17): Onaylı belgeden Word/PDF Ek-17 üretilip üretilmediği takip edilir.
        public bool Ek17Generated { get; set; } = false;
        public DateTime? Ek17GeneratedAt { get; set; }

        public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
        public DateTime? UpdatedAt { get; set; }

        // Kapsülleme & Değişmezlik (Immutability): 'Tamamlandı' olan belge öğrenciye kilitlenir; düzenleme yetkisi model içinde kontrol edilir.
        public bool CanStudentModify()
        {
            return Status != DocumentStatuses.Tamamlandi;
        }

        // Kapsülleme & Değişmezlik: Öğrenci yalnızca 'Hatalı / Eksik' belgeyi silebilir, 'Tamamlandı' belgeyi silemez.
        public bool CanStudentDelete()
        {
            return Status != DocumentStatuses.Tamamlandi;
        }

        // Kapsülleme: Statü ve IsApproved alanı tutarlı biçimde tek metottan güncellenir; öğrenci tamamlanmış belgeyi değiştiremez.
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

        // Kapsülleme (Final): Controller alanları elle dağıtmak yerine tek metotla Google Form durumunu, tarihini ve logunu birlikte işler.
        public void MarkGoogleFormSubmitted(bool success, string logJson)
        {
            GoogleFormSubmitted = success;
            GoogleFormSubmittedAt = DateTime.UtcNow;
            GoogleFormSubmissionLog = logJson;
            UpdatedAt = DateTime.UtcNow;
        }

        // Kapsülleme (Final): Ek-17 Word/PDF üretildiğinde tarih ve durum bilgisi tutarlı şekilde güncellenir.
        public void MarkEk17Generated()
        {
            Ek17Generated = true;
            Ek17GeneratedAt = DateTime.UtcNow;
            UpdatedAt = DateTime.UtcNow;
        }
    }
}
