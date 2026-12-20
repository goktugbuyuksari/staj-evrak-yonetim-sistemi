using System;

namespace StajTakipSistemi.Server.Models.Domain
{
    // Kalıtım (Inheritance): User taban sınıfından türetilen Yönetici sınıfı (EF Core TPH: UserType = "ADMIN").
    public class AdminUser : User
    {
        // Çoklu Yönetici & Yetki Ayrımı: Yalnızca IsSuperAdmin == true olan yönetici yeni admin ekleyip silebilir (JWT Claim'e işlenir).
        public string DepartmentTitle { get; set; } = "Staj Komisyonu";
        public bool IsSuperAdmin { get; set; } = true;

        // Role alanı protected set olduğundan yönetici rolü sadece constructor içinde güvenle atanır.
        public AdminUser()
        {
            Role = "ROLE_ADMIN";
        }

        // Çok Biçimlilik (Polymorphism): User referansı üzerinden çağrıldığında yöneticiye özel açıklama döner.
        public override string GetUserTypeDescription()
        {
            return $"Yönetici Hesabı: {FullName} ({DepartmentTitle})";
        }

        // Çok Biçimlilik: Yönetici nesnesi admin paneline erişebilir (true).
        public override bool CanAccessAdminPanel()
        {
            return true;
        }
    }
}
