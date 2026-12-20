using System.Linq;
using System.Security.Claims;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using StajTakipSistemi.Server.Data;
using StajTakipSistemi.Server.Models.Domain;
using StajTakipSistemi.Server.Models.DTOs;
using StajTakipSistemi.Server.Services;

namespace StajTakipSistemi.Server.Controllers
{
    // Kimlik Doğrulama Controller'ı: IAuthService arayüzü constructor'dan (DI) enjekte edilir; giriş, kayıt, güvenli çıkış ve profil uçlarını yönetir.
    [ApiController]
    [Route("api/[controller]")]
    public class AuthController : ControllerBase
    {
        private readonly IAuthService _authService;
        private readonly AppDbContext _context;

        public AuthController(IAuthService authService, AppDbContext context)
        {
            _authService = authService;
            _context = context;
        }

        // Giriş Ucu: Hatalı şifrede 401 Unauthorized, 5 ardışık hatada 423 Locked, başarıda 8 saatlik JWT token döner.
        [HttpPost("login")]
        public async Task<IActionResult> Login([FromBody] LoginRequest request)
        {
            string ip = HttpContext.Connection.RemoteIpAddress?.ToString() ?? "127.0.0.1";
            var result = await _authService.LoginAsync(request.Username, request.Password, ip);

            if (!result.Success)
            {
                if (result.IsLocked)
                {
                    return StatusCode(423, result); // 423 Locked
                }
                return Unauthorized(result);
            }

            return Ok(result);
        }

        // Kendi Hesabını Oluşturma (Self-Register): Yeni StudentUser oluşturur; şifre SetPassword() ile salt+SHA256 kapsüllenerek kaydedilir.
        [HttpPost("register")]
        public async Task<IActionResult> Register([FromBody] RegisterRequest request)
        {
            if (string.IsNullOrWhiteSpace(request.Username) || string.IsNullOrWhiteSpace(request.Password))
            {
                return BadRequest(new { success = false, message = "Kullanıcı adı ve şifre zorunludur." });
            }

            if (request.Password.Length < 6)
            {
                return BadRequest(new { success = false, message = "Şifre en az 6 karakter uzunluğunda olmalıdır." });
            }

            string uname = request.Username.Trim().ToLowerInvariant();
            if (await _context.Users.AnyAsync(u => u.Username.ToLower() == uname))
            {
                return BadRequest(new { success = false, message = "Bu kullanıcı adı zaten kullanılmaktadır." });
            }

            string resolvedEmail = string.IsNullOrWhiteSpace(request.Email)
                ? $"{uname}@ogr.kocaeli.edu.tr"
                : request.Email.Trim();

            string emailLower = resolvedEmail.ToLowerInvariant();
            if (await _context.Users.AnyAsync(u => u.Email.ToLower() == emailLower))
            {
                return BadRequest(new { success = false, message = "Bu e-posta adresi zaten kullanılmaktadır." });
            }

            var student = new StudentUser
            {
                Username = request.Username.Trim(),
                Email = resolvedEmail,
                FullName = string.IsNullOrWhiteSpace(request.FullName) ? request.Username.Trim() : request.FullName.Trim(),
                StudentNumber = request.StudentNumber?.Trim() ?? "",
                TcNo = request.TcNo?.Trim() ?? "",
                Nationality = string.IsNullOrWhiteSpace(request.Nationality) ? "TC" : request.Nationality.Trim(),
                Department = string.IsNullOrWhiteSpace(request.Department) ? "Yazılım Mühendisliği" : request.Department.Trim(),
                PhoneNumber = request.PhoneNumber?.Trim() ?? "",
                ResidentialAddress = request.Address?.Trim() ?? ""
            };
            student.SetPassword(request.Password);

            _context.StudentUsers.Add(student);
            _context.SystemLogs.Add(new SystemLog
            {
                ActionType = "REGISTER",
                Username = student.Username,
                Details = $"Yeni öğrenci hesabı oluşturuldu ({student.FullName} - {student.StudentNumber})."
            });

            await _context.SaveChangesAsync();

            return Ok(new { success = true, message = "Hesabınız başarıyla oluşturuldu! Şimdi giriş yapabilirsiniz." });
        }

        // Güvenli Çıkış: JWT stateless olduğu için mevcut token InvalidateTokenAsync() ile karalisteye alınır; artık aynı tokenla istek atılamaz.
        [HttpPost("logout")]
        [Authorize]
        public async Task<IActionResult> Logout()
        {
            string authHeader = Request.Headers["Authorization"].ToString();
            if (!string.IsNullOrEmpty(authHeader) && authHeader.StartsWith("Bearer "))
            {
                string token = authHeader.Substring("Bearer ".Length).Trim();
                await _authService.InvalidateTokenAsync(token);
            }

            string username = User.Identity?.Name ?? "Bilinmeyen";
            _context.SystemLogs.Add(new SystemLog
            {
                ActionType = "LOGOUT",
                Username = username,
                Details = "Kullanıcı güvenli çıkış yaptı (Token geçersiz kılındı)."
            });
            await _context.SaveChangesAsync();

            return Ok(new { success = true, message = "Başarıyla çıkış yapıldı. Token geçersiz kılındı." });
        }

        // Aktif Profil Ucu & Çok Biçimlilik (Polymorphism): DB'den gelen soyut User nesnesi runtime tipine (StudentUser / AdminUser) göre ayrılır ve override edilmiş GetUserTypeDescription() çağrılır.
        [HttpGet("me")]
        [Authorize]
        public async Task<IActionResult> GetCurrentUser()
        {
            string? userIdStr = User.FindFirst(ClaimTypes.NameIdentifier)?.Value;
            if (!int.TryParse(userIdStr, out int userId))
            {
                return Unauthorized(new { message = "Geçersiz oturum." });
            }

            var user = await _context.Users.FindAsync(userId);
            if (user == null)
            {
                return NotFound(new { message = "Kullanıcı bulunamadı." });
            }

            if (user is StudentUser student)
            {
                return Ok(new
                {
                    id = student.Id,
                    username = student.Username,
                    fullName = student.FullName,
                    email = student.Email,
                    role = student.Role,
                    studentNumber = student.StudentNumber,
                    tcNo = student.TcNo,
                    nationality = student.Nationality,
                    department = student.Department,
                    phoneNumber = student.PhoneNumber,
                    residentialAddress = student.ResidentialAddress,
                    completedInternshipDays = student.CompletedInternshipDays,
                    healthInsuranceStatus = student.HealthInsuranceStatus,
                    userTypeDescription = student.GetUserTypeDescription()
                });
            }

            if (user is AdminUser admin)
            {
                return Ok(new
                {
                    id = admin.Id,
                    username = admin.Username,
                    fullName = admin.FullName,
                    email = admin.Email,
                    role = admin.Role,
                    departmentTitle = admin.DepartmentTitle,
                    isSuperAdmin = admin.IsSuperAdmin,
                    userTypeDescription = admin.GetUserTypeDescription()
                });
            }

            return Ok(new
            {
                id = user.Id,
                username = user.Username,
                fullName = user.FullName,
                email = user.Email,
                role = user.Role,
                userTypeDescription = user.GetUserTypeDescription()
            });
        }
    }
}
