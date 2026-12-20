using System;

namespace StajTakipSistemi.Server.Models.Domain
{
    // Kalıtım (Inheritance): User taban sınıfının şifre/kilit mekanizmasını miras alır, öğrenciye özgü alanları ekler (EF Core TPH: UserType = "STUDENT").
    public class StudentUser : User
    {
        // Öğrenciye özgü domain özellikleri (veritabanında tek Users tablosunda saklanır).
        public string StudentNumber { get; set; } = string.Empty;
        public string TcNo { get; set; } = string.Empty;
        public string Nationality { get; set; } = "TC";
        public string Department { get; set; } = string.Empty;
        public int CompletedInternshipDays { get; set; } = 0;
        public string PhoneNumber { get; set; } = string.Empty;
        public string ResidentialAddress { get; set; } = string.Empty;
        public string HealthInsuranceStatus { get; set; } = "Var";

        // Role alanı User'da protected set olduğu için yalnızca burada sabit olarak ROLE_STUDENT atanabilir.
        public StudentUser()
        {
            Role = "ROLE_STUDENT";
        }

        // Çok Biçimlilik (Polymorphism): User referansı üzerinden çağrıldığında öğrenciye özel tanım döner.
        public override string GetUserTypeDescription()
        {
            return $"Öğrenci Hesabı: {FullName} (No: {StudentNumber}, Bölüm: {Department})";
        }

        // Çok Biçimlilik: Öğrenci nesnesi admin paneline erişemez (false).
        public override bool CanAccessAdminPanel()
        {
            return false;
        }
    }
}
