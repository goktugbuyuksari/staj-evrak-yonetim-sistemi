using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;
using System.Text;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.IdentityModel.Tokens;
using StajTakipSistemi.Server.Data;
using StajTakipSistemi.Server.Models.Domain;

namespace StajTakipSistemi.Server.Services
{
    // Oturum açma sonucunu ve üretilen JWT token'ı taşıyan sonuç modeli
    public class AuthResult
    {
        public bool Success { get; set; }
        public string Message { get; set; } = string.Empty;
        public string? Token { get; set; }
        public string? Role { get; set; }
        public string? Username { get; set; }
        public string? FullName { get; set; }
        public int? UserId { get; set; }
        public bool IsLocked { get; set; }
        public int RemainingAttempts { get; set; } = 5;
    }

    // Soyutlama (Abstraction) & DI Sözleşmesi: Controller'lar doğrudan AuthService'e değil IAuthService arayüzüne bağlıdır.
    public interface IAuthService
    {
        Task<AuthResult> LoginAsync(string usernameOrEmail, string password, string ipAddress);
        Task InvalidateTokenAsync(string token);
        bool IsTokenInvalidated(string token);
        Task<User?> GetUserByIdAsync(int id);
        Task<bool> UnlockUserAsync(int userId, string unlockedBy = "Admin");
    }

    // Kapsülleme + Kimlik Doğrulama Servisi: DB/Config bağımlılıkları ve çıkış token karalistesi private/readonly tutulur.
    public class AuthService : IAuthService
    {
        private readonly AppDbContext _context;
        private readonly IConfiguration _config;
        // Thread-Safe Karaliste: Logout olan kullanıcının JWT'si süresi bitmeden tekrar kullanılmasın diye bellek içi eşzamanlı sözlükte tutulur.
        private static readonly ConcurrentDictionary<string, DateTime> BlacklistedTokens = new();

        public AuthService(AppDbContext context, IConfiguration config)
        {
            _context = context;
            _config = config;
        }

        // Kullanıcı girişi, 5 hatalı deneme kilit kontrolü ve oturum başlatma
        public async Task<AuthResult> LoginAsync(string usernameOrEmail, string password, string ipAddress)
        {
            if (string.IsNullOrWhiteSpace(usernameOrEmail) || string.IsNullOrWhiteSpace(password))
            {
                return new AuthResult { Success = false, Message = "Kullanıcı adı ve şifre gereklidir." };
            }

            var user = await _context.Users
                .FirstOrDefaultAsync(u => u.Username == usernameOrEmail || u.Email == usernameOrEmail);

            if (user == null)
            {
                await LogFailedAttemptAsync(usernameOrEmail, ipAddress, "Kullanıcı bulunamadı.", false);
                return new AuthResult { Success = false, Message = "Geçersiz kullanıcı adı veya şifre." };
            }

            // Kilit Kontrolü: Hem öğrenci hem admin 5 hatalı girişte 15 dk kilitlenir; süre dolduysa sayaç otomatik sıfırlanır.
            if (user.IsLocked)
            {
                if (user.LockoutEndTime.HasValue && user.LockoutEndTime.Value > DateTime.UtcNow)
                {
                    await LogFailedAttemptAsync(usernameOrEmail, ipAddress, "Hesap kilitli iken giriş denemesi.", true);
                    return new AuthResult
                    {
                        Success = false,
                        IsLocked = true,
                        Message = "Çok fazla hatalı giriş denemesi yapıldığı için hesabınız 15 dakika süreyle kilitlendi! Başka bir yetkili yönetici kilidinizi anında açabilir veya süre dolunca tekrar deneyebilirsiniz."
                    };
                }
                else
                {
                    user.ResetFailedAttempts();
                    await _context.SaveChangesAsync();
                }
            }

            // Kapsülleme Kullanımı: Şifre doğrudan karşılaştırılmaz; User.VerifyPassword() ve 5. hatada kilitleyen RecordFailedLoginAttempt() metotları çağrılır.
            if (!user.VerifyPassword(password))
            {
                bool justLocked = user.RecordFailedLoginAttempt();
                await LogFailedAttemptAsync(usernameOrEmail, ipAddress, "Hatalı şifre girildi.", justLocked);
                await _context.SaveChangesAsync();

                if (justLocked)
                {
                    return new AuthResult
                    {
                        Success = false,
                        IsLocked = true,
                        RemainingAttempts = 0,
                        Message = "5 ardışık hatalı şifre girişi yapıldı! Güvenlik kuralları gereği hesabınız 15 dakika kilitlendi."
                    };
                }

                int remaining = Math.Max(0, 5 - user.FailedLoginAttempts);
                return new AuthResult
                {
                    Success = false,
                    RemainingAttempts = remaining,
                    Message = $"Geçersiz şifre! Kalan deneme hakkınız: {remaining}"
                };
            }

            // Başarılı giriş: Hatalı deneme sayacını sıfırla ve JWT token üret
            user.ResetFailedAttempts();
            await _context.SaveChangesAsync();

            string token = GenerateJwtToken(user);

            return new AuthResult
            {
                Success = true,
                Token = token,
                Role = user.Role,
                Username = user.Username,
                FullName = user.FullName,
                UserId = user.Id,
                Message = "Giriş başarılı."
            };
        }

        // Logout Karaliste: Program.cs içindeki OnTokenValidated olayı her istekte IsTokenInvalidated() çağırarak çıkış yapılmış token'ı 401 ile reddeder.
        public Task InvalidateTokenAsync(string token)
        {
            if (!string.IsNullOrWhiteSpace(token))
            {
                BlacklistedTokens.TryAdd(token, DateTime.UtcNow.AddHours(8));
            }
            return Task.CompletedTask;
        }

        public bool IsTokenInvalidated(string token)
        {
            return BlacklistedTokens.ContainsKey(token);
        }

        public async Task<User?> GetUserByIdAsync(int id)
        {
            return await _context.Users.FindAsync(id);
        }

        // Çoklu Admin Çapraz Kilit Açma: Kilitlenen öğrenci veya başka bir yöneticinin kilidi User.Unlock() ile açılır ve SystemLogs tablosuna işlenir.
        public async Task<bool> UnlockUserAsync(int userId, string unlockedBy = "Admin")
        {
            var user = await _context.Users.FindAsync(userId);
            if (user == null) return false;

            user.Unlock();
            string targetRoleLabel = user.Role == "ROLE_ADMIN" ? "Yönetici" : "Öğrenci";
            _context.SystemLogs.Add(new SystemLog
            {
                ActionType = "USER_UNLOCK",
                Username = unlockedBy,
                Details = $"{targetRoleLabel} hesabı '{user.Username}' ({user.FullName}) kilidi '{unlockedBy}' tarafından kaldırıldı."
            });

            await _context.SaveChangesAsync();
            return true;
        }

        // Başarısız denemeleri IP ve zaman damgasıyla kaydeder
        private async Task LogFailedAttemptAsync(string username, string ip, string reason, bool triggeredLockout)
        {
            _context.FailedLoginLogs.Add(new FailedLoginLog
            {
                UsernameAttempted = username,
                IpAddress = ip,
                AttemptTime = DateTime.UtcNow,
                Reason = reason,
                TriggeredLockout = triggeredLockout
            });
            await _context.SaveChangesAsync();
        }

        // JWT Üretimi (Stateless Auth): HMAC-SHA256 ile imzalanan 8 saatlik tokenda kullanıcı Id, Username, Role (ROLE_STUDENT/ROLE_ADMIN) claim'leri taşınır.
        private string GenerateJwtToken(User user)
        {
            var keyStr = _config["Jwt:Key"] ?? "StajTakipSistemi_SuperSecret_SecurityKey_2026_ProLab3!LongSecretKey";
            var key = new SymmetricSecurityKey(Encoding.UTF8.GetBytes(keyStr));
            var creds = new SigningCredentials(key, SecurityAlgorithms.HmacSha256);

            var claims = new List<Claim>
            {
                new Claim(ClaimTypes.NameIdentifier, user.Id.ToString()),
                new Claim(ClaimTypes.Name, user.Username),
                new Claim(ClaimTypes.Role, user.Role),
                new Claim("FullName", user.FullName)
            };

            var token = new JwtSecurityToken(
                issuer: _config["Jwt:Issuer"] ?? "StajTakipApi",
                audience: _config["Jwt:Audience"] ?? "StajTakipClient",
                claims: claims,
                expires: DateTime.UtcNow.AddHours(8),
                signingCredentials: creds
            );

            return new JwtSecurityTokenHandler().WriteToken(token);
        }
    }
}
