using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Claims;
using System.Text;
using System.Text.Json;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using StajTakipSistemi.Server.Data;
using StajTakipSistemi.Server.Models.Domain;
using StajTakipSistemi.Server.Models.DTOs;
using StajTakipSistemi.Server.Services;
using StajTakipSistemi.Server.Services.OOP_RuleEngine;

namespace StajTakipSistemi.Server.Controllers
{
    // Yönetici Controller'ı — Rol Koruması: [Authorize(Roles = "ROLE_ADMIN")] sayesinde öğrenci JWT'si ile buraya gelen her istek doğrudan 403 Forbidden ile reddedilir.
    [ApiController]
    [Route("api/[controller]")]
    [Authorize(Roles = "ROLE_ADMIN")]
    public class AdminController : ControllerBase
    {
        // Dependency Injection: Veri seti, kimlik/kilit, Ek-17 üretimi ve Google Form işlemleri somut sınıflar yerine arayüzlerden enjekte edilir.
        private readonly AppDbContext _context;
        private readonly IDatasetImportService _importService;
        private readonly IAuthService _authService;
        private readonly IEk17GeneratorService _ek17Generator;
        private readonly IGoogleFormService _googleFormService;
        private static readonly JsonSerializerOptions _jsonOptions = new()
        {
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
            PropertyNameCaseInsensitive = true
        };

        public AdminController(
            AppDbContext context,
            IDatasetImportService importService,
            IAuthService authService,
            IEk17GeneratorService ek17Generator,
            IGoogleFormService googleFormService)
        {
            _context = context;
            _importService = importService;
            _authService = authService;
            _ek17Generator = ek17Generator;
            _googleFormService = googleFormService;
        }

        // Çoklu Kriterli Filtreleme: Durum, arama, bölüm, öğretim yılı, tarih aralığı, Google Form ve sıralama parametrelerini IQueryable üzerinde tek SQL sorgusuyla çalıştırır.
        [HttpGet("documents")]
        public async Task<IActionResult> GetAllDocuments(
            [FromQuery] string? status,
            [FromQuery] string? search,
            [FromQuery] string? department,
            [FromQuery] string? academicYear,
            [FromQuery] DateTime? startDateFrom,
            [FromQuery] DateTime? startDateTo,
            [FromQuery] string? googleFormSynced,
            [FromQuery] string? sortBy)
        {
            var query = BuildFilteredDocumentsQuery(status, search, department, academicYear, startDateFrom, startDateTo, googleFormSynced, sortBy);
            var list = await query.ToListAsync();
            return Ok(list);
        }

        // Kod Tekrarını Önleme (DRY): Hem admin tablosu hem CSV dışa aktarım aynı IQueryable filtre sorgusunu (deferred execution) paylaşır.
        private IQueryable<InternshipDocument> BuildFilteredDocumentsQuery(
            string? status,
            string? search,
            string? department,
            string? academicYear,
            DateTime? startDateFrom,
            DateTime? startDateTo,
            string? googleFormSynced,
            string? sortBy)
        {
            var query = _context.InternshipDocuments.AsQueryable();

            if (!string.IsNullOrWhiteSpace(status))
            {
                query = query.Where(d => d.Status == status);
            }

            if (!string.IsNullOrWhiteSpace(department))
            {
                string dep = department.ToLower();
                query = query.Where(d => d.Department.ToLower().Contains(dep));
            }

            if (!string.IsNullOrWhiteSpace(academicYear))
            {
                string yr = academicYear.ToLower();
                query = query.Where(d => d.AcademicYear.ToLower().Contains(yr));
            }

            if (startDateFrom.HasValue)
            {
                query = query.Where(d => d.StartDate >= startDateFrom.Value.Date);
            }

            if (startDateTo.HasValue)
            {
                query = query.Where(d => d.StartDate <= startDateTo.Value.Date);
            }

            if (!string.IsNullOrWhiteSpace(googleFormSynced))
            {
                if (googleFormSynced.Equals("true", StringComparison.OrdinalIgnoreCase))
                    query = query.Where(d => d.GoogleFormSubmitted);
                else if (googleFormSynced.Equals("false", StringComparison.OrdinalIgnoreCase))
                    query = query.Where(d => !d.GoogleFormSubmitted);
            }

            if (!string.IsNullOrWhiteSpace(search))
            {
                string s = search.ToLower();
                query = query.Where(d => d.StudentFullName.ToLower().Contains(s) ||
                                         d.StudentNumber.ToLower().Contains(s) ||
                                         d.StudentTcNo.Contains(s) ||
                                         d.CompanyName.ToLower().Contains(s) ||
                                         d.Department.ToLower().Contains(s));
            }

            query = sortBy switch
            {
                "oldest" => query.OrderBy(d => d.CreatedAt),
                "studentName" => query.OrderBy(d => d.StudentFullName),
                "daysDesc" => query.OrderByDescending(d => d.DeclaredDaysCount),
                "ocrDesc" => query.OrderByDescending(d => d.OcrConfidenceScore),
                _ => query.OrderByDescending(d => d.CreatedAt)
            };

            return query;
        }

        /// <summary>
        /// Doküman Bölüm 4.2 & 4.7: Tamamlanan başvurular ayrı sekmede listelenir
        /// </summary>
        [HttpGet("documents/completed")]
        public async Task<IActionResult> GetCompletedDocuments()
        {
            var list = await _context.InternshipDocuments
                .Where(d => d.Status == DocumentStatuses.Tamamlandi)
                .OrderByDescending(d => d.CreatedAt)
                .ToListAsync();

            return Ok(list);
        }

        // Yönetici Statü Güncelleme (Override): Kapsüllenmiş UpdateStatus(status, isAdmin: true) çağrılır; 'Tamamlandı' yapılırsa Google Form'a otomatik gönderilir.
        [HttpPut("documents/{id}/status")]
        public async Task<IActionResult> UpdateDocumentStatus(int id, [FromBody] UpdateStatusDto dto)
        {
            var doc = await _context.InternshipDocuments.FindAsync(id);
            if (doc == null)
                return NotFound(new { message = "Belge bulunamadı." });

            doc.UpdateStatus(dto.Status, isAdmin: true);

            // Doküman 4.6 (Final): Admin belgeyi "Tamamlandı" yaptığında Google Form'a otomatik gönder
            GoogleFormSubmissionResult? gfResult = null;
            if (dto.Status == DocumentStatuses.Tamamlandi && !doc.GoogleFormSubmitted && !string.IsNullOrWhiteSpace(doc.GoogleFormUrl))
            {
                var dbRec = await _context.StudentDatasetRecords
                    .FirstOrDefaultAsync(r => r.StudentNumber == doc.StudentNumber || r.TcNo == doc.StudentTcNo);
                gfResult = await _googleFormService.SubmitDocumentAsync(doc, dbRec);
                doc.MarkGoogleFormSubmitted(gfResult.Success, JsonSerializer.Serialize(gfResult, _jsonOptions));
            }

            await _context.SaveChangesAsync();

            _context.SystemLogs.Add(new SystemLog
            {
                ActionType = "STATUS_OVERRIDE",
                Username = User.Identity?.Name ?? "Admin",
                Details = $"Belge #{id} statüsü Admin tarafından '{dto.Status}' olarak güncellendi." +
                          (gfResult != null ? $" Google Form otomatik gönderimi: {gfResult.Mode} ({(gfResult.Success ? "Başarılı" : "Hatalı")})." : "")
            });
            await _context.SaveChangesAsync();

            return Ok(new
            {
                success = true,
                message = $"Belge statüsü '{dto.Status}' olarak güncellendi.",
                document = doc,
                googleFormSubmission = gfResult
            });
        }

        [HttpDelete("documents/{id}")]
        public async Task<IActionResult> DeleteDocument(int id)
        {
            var doc = await _context.InternshipDocuments.FindAsync(id);
            if (doc == null)
                return NotFound(new { message = "Belge bulunamadı." });

            _context.InternshipDocuments.Remove(doc);
            _context.SystemLogs.Add(new SystemLog
            {
                ActionType = "DOCUMENT_DELETE",
                Username = User.Identity?.Name ?? "Admin",
                Details = $"Belge #{id} ({doc.StudentFullName} - {doc.FileName}) Admin tarafından silindi."
            });
            await _context.SaveChangesAsync();

            return Ok(new { success = true, message = "Belge admin yetkisiyle başarıyla silindi." });
        }

        /// <summary>
        /// Doküman Bölüm 4.3: Test veri setini yönetme ve listeleme
        /// </summary>
        [HttpGet("dataset")]
        public async Task<IActionResult> GetDatasetRecords([FromQuery] string? search)
        {
            var query = _context.StudentDatasetRecords.AsQueryable();
            if (!string.IsNullOrWhiteSpace(search))
            {
                string s = search.ToLower();
                query = query.Where(r => r.FullName.ToLower().Contains(s) ||
                                         r.StudentNumber.ToLower().Contains(s) ||
                                         r.TcNo.Contains(s));
            }

            var records = await query.OrderBy(r => r.StudentNumber).ToListAsync();
            return Ok(records);
        }

        /// <summary>
        /// Doküman Bölüm 4.3: Admin, test amaçlı bir veri seti yükler (CSV formatında)
        /// </summary>
        [HttpPost("dataset/upload")]
        public async Task<IActionResult> UploadDataset(IFormFile file)
        {
            if (file == null || file.Length == 0)
                return BadRequest(new { success = false, message = "Lütfen bir CSV dosyası seçiniz." });

            string ext = Path.GetExtension(file.FileName).ToLowerInvariant();
            if (ext != ".csv" && ext != ".txt")
            {
                return BadRequest(new { success = false, message = "Yalnızca .csv dosyaları desteklenmektedir." });
            }

            using var stream = file.OpenReadStream();
            var result = await _importService.ImportCsvAsync(stream);

            _context.SystemLogs.Add(new SystemLog
            {
                ActionType = "DATASET_IMPORT",
                Username = User.Identity?.Name ?? "Admin",
                Details = $"Öğrenci test veri seti yüklendi. Eklenen: {result.AddedRecords}, Güncellenen: {result.UpdatedRecords}"
            });
            await _context.SaveChangesAsync();

            return Ok(result);
        }

        [HttpGet("dataset/sample")]
        public IActionResult DownloadSampleCsv()
        {
            string csvContent = _importService.GenerateSampleCsv();
            byte[] bytes = Encoding.UTF8.GetBytes(csvContent);
            return File(bytes, "text/csv", "test_ogrenci_veriseti.csv");
        }

        /// <summary>
        /// Güvenlik ve Giriş Denetim Logları (5 hatalı deneme ve kilitlenmeler)
        /// </summary>
        [HttpGet("logs")]
        public async Task<IActionResult> GetLogs()
        {
            var failedLogins = await _context.FailedLoginLogs
                .OrderByDescending(l => l.AttemptTime)
                .Take(50)
                .ToListAsync();

            var systemLogs = await _context.SystemLogs
                .OrderByDescending(l => l.Timestamp)
                .Take(50)
                .ToListAsync();

            var lockedUsers = await _context.Users
                .Where(u => u.IsLocked)
                .Select(u => new
                {
                    u.Id,
                    u.Username,
                    u.FullName,
                    u.Email,
                    u.Role,
                    u.FailedLoginAttempts,
                    u.LockoutEndTime
                })
                .ToListAsync();

            return Ok(new
            {
                failedLogins,
                systemLogs,
                lockedUsers
            });
        }

        /// <summary>
        /// Çoklu Admin Yönetimi: Sistemdeki tüm yönetici hesaplarını ve kilit durumlarını listeler
        /// </summary>
        [HttpGet("admins")]
        public async Task<IActionResult> GetAllAdmins()
        {
            string? currentIdStr = User.FindFirst(ClaimTypes.NameIdentifier)?.Value;
            int.TryParse(currentIdStr, out int currentUserId);

            var admins = await _context.AdminUsers
                .OrderBy(a => a.Id)
                .Select(a => new
                {
                    a.Id,
                    a.Username,
                    a.FullName,
                    a.Email,
                    a.DepartmentTitle,
                    a.IsSuperAdmin,
                    a.IsLocked,
                    a.FailedLoginAttempts,
                    a.LockoutEndTime,
                    a.CreatedAt,
                    isCurrentUser = a.Id == currentUserId
                })
                .ToListAsync();

            return Ok(admins);
        }

        // Çoklu Admin & Süper Admin Koruması: Yetki kontrolü doğrudan veritabanındaki AdminUser.IsSuperAdmin üzerinden yapılır (normal admin 403 Forbidden alır).
        [HttpPost("admins")]
        public async Task<IActionResult> CreateAdmin([FromBody] CreateAdminRequest request)
        {
            string? currentIdStr = User.FindFirst(ClaimTypes.NameIdentifier)?.Value;
            int.TryParse(currentIdStr, out int currentUserId);
            var currentAdmin = await _context.AdminUsers.FindAsync(currentUserId);
            if (currentAdmin == null || !currentAdmin.IsSuperAdmin)
            {
                return StatusCode(403, new { success = false, message = "Yeni yönetici hesabı oluşturma yetkisi yalnızca Süper Admin hesabına aittir!" });
            }

            if (string.IsNullOrWhiteSpace(request.Username) || string.IsNullOrWhiteSpace(request.Password) || string.IsNullOrWhiteSpace(request.FullName))
            {
                return BadRequest(new { success = false, message = "Kullanıcı adı, şifre ve ad soyad zorunludur." });
            }

            if (request.Password.Length < 6)
            {
                return BadRequest(new { success = false, message = "Yönetici şifresi en az 6 karakter olmalıdır." });
            }

            string uname = request.Username.Trim().ToLowerInvariant();
            if (await _context.Users.AnyAsync(u => u.Username.ToLower() == uname))
            {
                return BadRequest(new { success = false, message = "Bu kullanıcı adı zaten kayıtlıdır." });
            }

            string email = string.IsNullOrWhiteSpace(request.Email)
                ? $"{uname}@kocaeli.edu.tr"
                : request.Email.Trim();

            if (await _context.Users.AnyAsync(u => u.Email.ToLower() == email.ToLowerInvariant()))
            {
                return BadRequest(new { success = false, message = "Bu e-posta adresi zaten kayıtlıdır." });
            }

            var newAdmin = new AdminUser
            {
                Username = request.Username.Trim(),
                Email = email,
                FullName = request.FullName.Trim(),
                DepartmentTitle = string.IsNullOrWhiteSpace(request.DepartmentTitle) ? "Staj Komisyonu Üyesi" : request.DepartmentTitle.Trim(),
                IsSuperAdmin = request.IsSuperAdmin
            };
            newAdmin.SetPassword(request.Password);

            _context.AdminUsers.Add(newAdmin);
            _context.SystemLogs.Add(new SystemLog
            {
                ActionType = "ADMIN_CREATED",
                Username = User.Identity?.Name ?? "Admin",
                Details = $"Yeni yönetici hesabı oluşturuldu: {newAdmin.Username} ({newAdmin.FullName})"
            });
            await _context.SaveChangesAsync();

            return Ok(new
            {
                success = true,
                message = $"Yeni yönetici hesabı '{newAdmin.Username}' başarıyla oluşturuldu.",
                admin = new
                {
                    newAdmin.Id,
                    newAdmin.Username,
                    newAdmin.FullName,
                    newAdmin.Email,
                    newAdmin.DepartmentTitle,
                    newAdmin.IsSuperAdmin,
                    newAdmin.IsLocked
                }
            });
        }

        // Çoklu Admin Silme Koruması: 1) Yalnızca Süper Admin silebilir (403), 2) Kendi hesabını silemez, 3) Son admin silinemez, 4) Hedef Süper Admin ise silinemez.
        [HttpDelete("admins/{id}")]
        public async Task<IActionResult> DeleteAdmin(int id)
        {
            string? currentIdStr = User.FindFirst(ClaimTypes.NameIdentifier)?.Value;
            int.TryParse(currentIdStr, out int currentUserId);
            var currentAdmin = await _context.AdminUsers.FindAsync(currentUserId);

            // Sadece IsSuperAdmin == true olan yönetici başka yönetici silebilir
            if (currentAdmin == null || !currentAdmin.IsSuperAdmin)
            {
                return StatusCode(403, new { success = false, message = "Yönetici silme yetkisi yalnızca Süper Admin hesabına aittir!" });
            }

            if (currentUserId == id)
            {
                return BadRequest(new { success = false, message = "Güvenlik gereği aktif olarak oturum açtığınız kendi yönetici hesabınızı silemezsiniz." });
            }

            int totalAdmins = await _context.AdminUsers.CountAsync();
            if (totalAdmins <= 1)
            {
                return BadRequest(new { success = false, message = "Sistemde en az bir yönetici hesabı bulunmak zorundadır." });
            }

            var target = await _context.AdminUsers.FindAsync(id);
            if (target == null)
                return NotFound(new { success = false, message = "Yönetici hesabı bulunamadı." });

            // Süper Admin hesabı güvenlik gereği hiç kimse tarafından silinemez
            if (target.IsSuperAdmin)
            {
                return BadRequest(new { success = false, message = "Süper Admin hesabı sistem güvenliği gereği silinemez!" });
            }

            _context.AdminUsers.Remove(target);
            _context.SystemLogs.Add(new SystemLog
            {
                ActionType = "ADMIN_DELETED",
                Username = User.Identity?.Name ?? "Admin",
                Details = $"Yönetici hesabı '{target.Username}' ({target.FullName}) silindi."
            });
            await _context.SaveChangesAsync();

            return Ok(new { success = true, message = $"Yönetici hesabı '{target.Username}' başarıyla silindi." });
        }

        // Çapraz Kilit Açma: Hem kilitlenen öğrencinin hem de 5 hatalı girişle kilitlenen başka bir yöneticinin kilidi diğer aktif yönetici tarafından açılabilir.
        [HttpPost("users/{id}/unlock")]
        public async Task<IActionResult> UnlockUser(int id)
        {
            var target = await _context.Users.FindAsync(id);
            if (target == null)
                return NotFound(new { success = false, message = "Kullanıcı bulunamadı." });

            string unlockedBy = User.Identity?.Name ?? "Admin";
            bool ok = await _authService.UnlockUserAsync(id, unlockedBy);
            if (!ok) return NotFound(new { success = false, message = "Kullanıcı bulunamadı." });

            string roleLabel = target.Role == "ROLE_ADMIN" ? "Yönetici" : "Öğrenci";
            return Ok(new
            {
                success = true,
                message = $"{roleLabel} hesabı '{target.Username}' ({target.FullName}) kilidi '{unlockedBy}' tarafından başarıyla açıldı."
            });
        }

        // Final — Manuel Google Form Senkronizasyonu: İstenen belgeyi IGoogleFormService ile yeniden gönderir ve sonucu MarkGoogleFormSubmitted() ile işler.
        [HttpPost("documents/{id}/sync-google-form")]
        public async Task<IActionResult> SyncGoogleForm(int id)
        {
            var doc = await _context.InternshipDocuments.FindAsync(id);
            if (doc == null)
                return NotFound(new { success = false, message = "Belge bulunamadı." });

            if (string.IsNullOrWhiteSpace(doc.GoogleFormUrl))
                return BadRequest(new { success = false, message = "Bu belgeye tanımlı bir Google Form URL'si bulunmamaktadır." });

            var dbRecord = await _context.StudentDatasetRecords
                .FirstOrDefaultAsync(r => r.StudentNumber == doc.StudentNumber || r.TcNo == doc.StudentTcNo);

            var result = await _googleFormService.SubmitDocumentAsync(doc, dbRecord);
            doc.MarkGoogleFormSubmitted(result.Success, JsonSerializer.Serialize(result, _jsonOptions));

            _context.SystemLogs.Add(new SystemLog
            {
                ActionType = "GOOGLE_FORM_SYNC",
                Username = User.Identity?.Name ?? "Admin",
                Details = $"Belge #{id} ({doc.StudentFullName}) Google Form'a senkronize edildi ({result.Mode}): {result.Message}"
            });
            await _context.SaveChangesAsync();

            return Ok(new
            {
                success = result.Success,
                message = result.Message,
                submission = result,
                document = doc
            });
        }

        // Final — Tekil Ek-17 Word (.docx): Yalnızca 'Tamamlandı' belgelerden IEk17GeneratorService ile OpenXML .docx üretir ve MarkEk17Generated() ile loglar.
        [HttpGet("documents/{id}/ek17/docx")]
        public async Task<IActionResult> DownloadSingleEk17Docx(int id)
        {
            var doc = await _context.InternshipDocuments.FindAsync(id);
            if (doc == null)
                return NotFound(new { message = "Belge bulunamadı." });

            if (doc.Status != DocumentStatuses.Tamamlandi)
                return BadRequest(new { message = "Ek-17 belgesi yalnızca 'Tamamlandı' statüsündeki onaylı başvurulardan üretilebilir." });

            var dbRecord = await _context.StudentDatasetRecords
                .FirstOrDefaultAsync(r => r.StudentNumber == doc.StudentNumber || r.TcNo == doc.StudentTcNo);

            byte[] fileBytes = _ek17Generator.GenerateSingleEk17Docx(doc, dbRecord);

            doc.MarkEk17Generated();
            _context.SystemLogs.Add(new SystemLog
            {
                ActionType = "EK17_GENERATED_DOCX",
                Username = User.Identity?.Name ?? "Admin",
                Details = $"Öğrenci {doc.StudentFullName} ({doc.StudentNumber}) için Ek-17 Word (.docx) belgesi otomatik oluşturuldu."
            });
            await _context.SaveChangesAsync();

            string safeName = $"EK17_{doc.StudentNumber}_{doc.Id}.docx";
            return File(fileBytes, "application/vnd.openxmlformats-officedocument.wordprocessingml.document", safeName);
        }

        // Final — Tekil Ek-17 PDF: Onaylı başvurudan kütüphanesiz saf PDF 1.4 belgesi üretir.
        [HttpGet("documents/{id}/ek17/pdf")]
        public async Task<IActionResult> DownloadSingleEk17Pdf(int id)
        {
            var doc = await _context.InternshipDocuments.FindAsync(id);
            if (doc == null)
                return NotFound(new { message = "Belge bulunamadı." });

            if (doc.Status != DocumentStatuses.Tamamlandi)
                return BadRequest(new { message = "Ek-17 belgesi yalnızca 'Tamamlandı' statüsündeki onaylı başvurulardan üretilebilir." });

            var dbRecord = await _context.StudentDatasetRecords
                .FirstOrDefaultAsync(r => r.StudentNumber == doc.StudentNumber || r.TcNo == doc.StudentTcNo);

            byte[] fileBytes = _ek17Generator.GenerateSingleEk17Pdf(doc, dbRecord);

            doc.MarkEk17Generated();
            _context.SystemLogs.Add(new SystemLog
            {
                ActionType = "EK17_GENERATED_PDF",
                Username = User.Identity?.Name ?? "Admin",
                Details = $"Öğrenci {doc.StudentFullName} ({doc.StudentNumber}) için Ek-17 PDF belgesi otomatik oluşturuldu."
            });
            await _context.SaveChangesAsync();

            string safeName = $"EK17_{doc.StudentNumber}_{doc.Id}.pdf";
            return File(fileBytes, "application/pdf", safeName);
        }

        // Final — Toplu Ek-17 Word (.docx): Tüm onaylı başvuruları SGK durumuyla eşleştirip tek Word çizelgesinde toplar.
        [HttpGet("documents/completed/ek17/docx")]
        public async Task<IActionResult> DownloadBulkEk17Docx()
        {
            var completed = await _context.InternshipDocuments
                .Where(d => d.Status == DocumentStatuses.Tamamlandi)
                .OrderBy(d => d.StudentNumber)
                .ToListAsync();

            if (completed.Count == 0)
                return BadRequest(new { message = "Ek-17 üretilecek 'Tamamlandı' statüsünde belge bulunmamaktadır." });

            var datasetMap = (await _context.StudentDatasetRecords.ToListAsync())
                .GroupBy(r => r.StudentNumber)
                .ToDictionary(g => g.Key, g => g.First());

            byte[] bytes = _ek17Generator.GenerateBulkEk17Docx(completed, datasetMap);

            foreach (var d in completed) d.MarkEk17Generated();
            _context.SystemLogs.Add(new SystemLog
            {
                ActionType = "EK17_BULK_DOCX",
                Username = User.Identity?.Name ?? "Admin",
                Details = $"{completed.Count} adet onaylı başvurudan toplu Ek-17 Word (.docx) çizelgesi oluşturuldu."
            });
            await _context.SaveChangesAsync();

            return File(bytes, "application/vnd.openxmlformats-officedocument.wordprocessingml.document", $"EK17_Toplu_Liste_{DateTime.Now:yyyyMMdd}.docx");
        }

        // Final — Toplu Ek-17 PDF: Tüm onaylı başvuruları tek toplu PDF çizelgesi olarak indirir.
        [HttpGet("documents/completed/ek17/pdf")]
        public async Task<IActionResult> DownloadBulkEk17Pdf()
        {
            var completed = await _context.InternshipDocuments
                .Where(d => d.Status == DocumentStatuses.Tamamlandi)
                .OrderBy(d => d.StudentNumber)
                .ToListAsync();

            if (completed.Count == 0)
                return BadRequest(new { message = "Ek-17 üretilecek 'Tamamlandı' statüsünde belge bulunmamaktadır." });

            var datasetMap = (await _context.StudentDatasetRecords.ToListAsync())
                .GroupBy(r => r.StudentNumber)
                .ToDictionary(g => g.Key, g => g.First());

            byte[] bytes = _ek17Generator.GenerateBulkEk17Pdf(completed, datasetMap);

            foreach (var d in completed) d.MarkEk17Generated();
            _context.SystemLogs.Add(new SystemLog
            {
                ActionType = "EK17_BULK_PDF",
                Username = User.Identity?.Name ?? "Admin",
                Details = $"{completed.Count} adet onaylı başvurudan toplu Ek-17 PDF çizelgesi oluşturuldu."
            });
            await _context.SaveChangesAsync();

            return File(bytes, "application/pdf", $"EK17_Toplu_Liste_{DateTime.Now:yyyyMMdd}.pdf");
        }

        // Final — İstatistiksel Raporlama: LINQ GroupBy ile bölüm, dönem, kurum, ortalama OCR skoru ve ValidationReportJson'dan en sık kural ihlallerini hesaplar.
        [HttpGet("reports/summary")]
        public async Task<IActionResult> GetReportsSummary()
        {
            var docs = await _context.InternshipDocuments.ToListAsync();
            int total = docs.Count;
            int completed = docs.Count(d => d.Status == DocumentStatuses.Tamamlandi);
            int faulty = docs.Count(d => d.Status == DocumentStatuses.HataliEksik);
            int inReview = docs.Count(d => d.Status == DocumentStatuses.Inceleniyor || d.Status == DocumentStatuses.Yuklendi);
            int googleFormSynced = docs.Count(d => d.GoogleFormSubmitted);
            int ek17Count = docs.Count(d => d.Ek17Generated);
            int ocrAnalyzed = docs.Count(d => !string.IsNullOrWhiteSpace(d.OcrResultJson));
            double avgOcrScore = ocrAnalyzed > 0
                ? Math.Round(docs.Where(d => !string.IsNullOrWhiteSpace(d.OcrResultJson)).Average(d => d.OcrConfidenceScore), 1)
                : 0;

            // Bölüm bazlı dağılım
            var byDepartment = docs
                .GroupBy(d => string.IsNullOrWhiteSpace(d.Department) ? "Belirtilmedi" : d.Department)
                .Select(g => new
                {
                    department = g.Key,
                    total = g.Count(),
                    completed = g.Count(x => x.Status == DocumentStatuses.Tamamlandi),
                    faulty = g.Count(x => x.Status == DocumentStatuses.HataliEksik),
                    avgDays = Math.Round(g.Average(x => x.DeclaredDaysCount), 1)
                })
                .OrderByDescending(x => x.total)
                .ToList();

            // Öğretim yılı bazlı dağılım
            var byAcademicYear = docs
                .GroupBy(d => string.IsNullOrWhiteSpace(d.AcademicYear) ? "Belirtilmedi" : d.AcademicYear)
                .Select(g => new
                {
                    academicYear = g.Key,
                    total = g.Count(),
                    completed = g.Count(x => x.Status == DocumentStatuses.Tamamlandi)
                })
                .OrderByDescending(x => x.total)
                .ToList();

            // En çok tercih edilen staj kurumları
            var topCompanies = docs
                .Where(d => !string.IsNullOrWhiteSpace(d.CompanyName))
                .GroupBy(d => d.CompanyName.Trim())
                .Select(g => new
                {
                    companyName = g.Key,
                    count = g.Count(),
                    completed = g.Count(x => x.Status == DocumentStatuses.Tamamlandi)
                })
                .OrderByDescending(x => x.count)
                .Take(8)
                .ToList();

            // En sık ihlal edilen kural motoru kuralları (ValidationReportJson ayrıştırması)
            var ruleViolationCounts = new Dictionary<string, (int Errors, int Warnings)>();
            foreach (var d in docs)
            {
                if (string.IsNullOrWhiteSpace(d.ValidationReportJson)) continue;
                try
                {
                    var rep = JsonSerializer.Deserialize<ValidationReport>(d.ValidationReportJson, _jsonOptions);
                    if (rep?.Results == null) continue;
                    foreach (var r in rep.Results)
                    {
                        if (r.Severity == RuleSeverity.Success) continue;
                        if (!ruleViolationCounts.TryGetValue(r.RuleName, out var cur))
                            cur = (0, 0);
                        if (r.Severity == RuleSeverity.Error) cur.Errors++;
                        else if (r.Severity == RuleSeverity.Warning) cur.Warnings++;
                        ruleViolationCounts[r.RuleName] = cur;
                    }
                }
                catch { }
            }

            var topViolations = ruleViolationCounts
                .Select(kv => new
                {
                    ruleName = kv.Key,
                    errorCount = kv.Value.Errors,
                    warningCount = kv.Value.Warnings,
                    totalIssues = kv.Value.Errors + kv.Value.Warnings
                })
                .OrderByDescending(x => x.errorCount)
                .ThenByDescending(x => x.warningCount)
                .Take(8)
                .ToList();

            // Dinamik filtre seçenekleri
            var departments = docs.Select(d => d.Department).Where(x => !string.IsNullOrWhiteSpace(x)).Distinct().OrderBy(x => x).ToList();
            var academicYears = docs.Select(d => d.AcademicYear).Where(x => !string.IsNullOrWhiteSpace(x)).Distinct().OrderByDescending(x => x).ToList();

            return Ok(new
            {
                totalDocuments = total,
                completedCount = completed,
                faultyCount = faulty,
                inReviewCount = inReview,
                approvalRate = total > 0 ? Math.Round((double)completed * 100 / total, 1) : 0,
                googleFormSyncedCount = googleFormSynced,
                ek17GeneratedCount = ek17Count,
                ocrAnalyzedCount = ocrAnalyzed,
                averageOcrConfidence = avgOcrScore,
                byDepartment,
                byAcademicYear,
                topCompanies,
                topViolations,
                filterOptions = new { departments, academicYears }
            });
        }

        // Final — CSV Rapor Dışa Aktarımı: Aktif filtrelerle eşleşen belgeleri Türkçe Excel uyumlu (';' ayırıcı + UTF-8 BOM) CSV dosyası olarak indirir.
        [HttpGet("reports/export-csv")]
        public async Task<IActionResult> ExportFilteredReportCsv(
            [FromQuery] string? status,
            [FromQuery] string? search,
            [FromQuery] string? department,
            [FromQuery] string? academicYear,
            [FromQuery] DateTime? startDateFrom,
            [FromQuery] DateTime? startDateTo,
            [FromQuery] string? googleFormSynced,
            [FromQuery] string? sortBy)
        {
            var docs = await BuildFilteredDocumentsQuery(status, search, department, academicYear, startDateFrom, startDateTo, googleFormSynced, sortBy).ToListAsync();

            var sb = new StringBuilder();
            sb.AppendLine("ID;OgrenciNo;AdSoyad;TCNo;Bolum;OgretimYili;Kurum;Baslangic;Bitis;NetGun;MuhendisSayisi;Statu;OCRSkoru;GoogleFormKayit;Ek17Uretildi;YuklemeTarihi");

            string Esc(string? s) => (s ?? "").Replace(";", ",").Replace("\r", " ").Replace("\n", " ");

            foreach (var d in docs)
            {
                sb.AppendLine(string.Join(";", new[]
                {
                    d.Id.ToString(),
                    Esc(d.StudentNumber),
                    Esc(d.StudentFullName),
                    Esc(d.StudentTcNo),
                    Esc(d.Department),
                    Esc(d.AcademicYear),
                    Esc(d.CompanyName),
                    d.StartDate.ToString("dd.MM.yyyy"),
                    d.EndDate.ToString("dd.MM.yyyy"),
                    d.DeclaredDaysCount.ToString(),
                    d.EngineerCount.ToString(),
                    Esc(d.Status),
                    $"%{d.OcrConfidenceScore:F1}",
                    d.GoogleFormSubmitted ? "Evet" : "Hayir",
                    d.Ek17Generated ? "Evet" : "Hayir",
                    d.CreatedAt.ToLocalTime().ToString("dd.MM.yyyy HH:mm")
                }));
            }

            // Excel'de Türkçe karakterlerin düzgün açılması için UTF-8 BOM ekle
            byte[] preamble = Encoding.UTF8.GetPreamble();
            byte[] body = Encoding.UTF8.GetBytes(sb.ToString());
            byte[] finalBytes = preamble.Concat(body).ToArray();

            return File(finalBytes, "text/csv; charset=utf-8", $"Staj_Basvurulari_Raporu_{DateTime.Now:yyyyMMdd_HHmm}.csv");
        }
    }
}
