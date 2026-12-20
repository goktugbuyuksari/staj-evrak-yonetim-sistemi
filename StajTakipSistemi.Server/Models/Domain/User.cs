using System;
using System.Security.Cryptography;
using System.Text;

namespace StajTakipSistemi.Server.Models.Domain
{
    // Soyutlama (Abstraction): User tek başına new'lenemez; StudentUser ve AdminUser ortak davranışları bu taban sınıftan miras alır.
    public abstract class User
    {
        public int Id { get; set; }
        public string Username { get; set; } = string.Empty;
        public string Email { get; set; } = string.Empty;
        public string FullName { get; set; } = string.Empty;
        // Kapsülleme: Role dışarıdan rastgele değiştirilemez (protected set), yalnızca alt sınıfların constructor'ında atanır.
        public string Role { get; protected set; } = string.Empty;
        public DateTime CreatedAt { get; set; } = DateTime.UtcNow;

        // Kapsülleme (Encapsulation): Şifre özeti, tuz (salt) ve kilit sayacı protected alanlarda saklanır; iş kuralları aşağıdaki metotlarla korunur.
        protected string _passwordHash = string.Empty;
        protected string _passwordSalt = string.Empty;
        protected int _failedLoginAttempts = 0;
        protected bool _isLocked = false;
        protected DateTime? _lockoutEndTime;

        public string PasswordHash
        {
            get => _passwordHash;
            set => _passwordHash = value;
        }

        public string PasswordSalt
        {
            get => _passwordSalt;
            set => _passwordSalt = value;
        }

        public int FailedLoginAttempts
        {
            get => _failedLoginAttempts;
            set => _failedLoginAttempts = value;
        }

        public bool IsLocked
        {
            get => _isLocked;
            set => _isLocked = value;
        }

        public DateTime? LockoutEndTime
        {
            get => _lockoutEndTime;
            set => _lockoutEndTime = value;
        }

        // Kapsülleme + Güvenlik: Düz şifre saklanmaz; her kullanıcı için 128-bit rastgele Salt üretilip SHA-256 ile özetlenir (rainbow table koruması).
        public void SetPassword(string password)
        {
            if (string.IsNullOrWhiteSpace(password))
                throw new ArgumentException("Şifre boş olamaz.");

            byte[] saltBytes = RandomNumberGenerator.GetBytes(16);
            _passwordSalt = Convert.ToBase64String(saltBytes);
            _passwordHash = HashPasswordWithSalt(password, _passwordSalt);
        }

        // Kapsülleme: Giriş şifresi aynı salt ile tekrar hash'lenip karşılaştırılır; dışarıdan ham hash mantığına erişilmez.
        public bool VerifyPassword(string inputPassword)
        {
            if (string.IsNullOrWhiteSpace(inputPassword) || string.IsNullOrEmpty(_passwordHash))
                return false;

            string computed = HashPasswordWithSalt(inputPassword, _passwordSalt);
            return _passwordHash == computed;
        }

        // Kapsülleme + Kilit Kuralı: Hem öğrenci hem admin 5 hatalı girişte kilitlenir (15 dk); sayaç artışı ve kilitleme burada tek noktada yönetilir.
        public bool RecordFailedLoginAttempt()
        {
            _failedLoginAttempts++;
            if (_failedLoginAttempts >= 5)
            {
                _isLocked = true;
                _lockoutEndTime = DateTime.UtcNow.AddMinutes(15);
                return true;
            }
            return false;
        }

        // Başarılı girişte hatalı deneme sayacını sıfırlar.
        public void ResetFailedAttempts()
        {
            _failedLoginAttempts = 0;
            _isLocked = false;
            _lockoutEndTime = null;
        }

        // Çoklu Admin Çapraz Kilit Açma: Kilitlenen öğrenci veya başka bir adminin kilidi bu kapsüllenmiş metotla açılır.
        public void Unlock()
        {
            _isLocked = false;
            _failedLoginAttempts = 0;
            _lockoutEndTime = null;
        }

        // Yardımcı hash fonksiyonu private static tutularak şifreleme detayı sınıf dışından gizlenir.
        private static string HashPasswordWithSalt(string password, string salt)
        {
            using var sha = SHA256.Create();
            byte[] combined = Encoding.UTF8.GetBytes(password + salt);
            byte[] hash = sha.ComputeHash(combined);
            return Convert.ToBase64String(hash);
        }

        // Soyutlama & Çok Biçimlilik (Polymorphism): Alt sınıflar bu metotları override etmek zorundadır; çalışma zamanında gerçek tipe göre çalışır.
        public abstract string GetUserTypeDescription();
        public abstract bool CanAccessAdminPanel();
    }
}
