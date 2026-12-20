using System;
using System.IO;
using System.Linq;
using System.Security.Claims;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using StajTakipSistemi.Server.Data;
using StajTakipSistemi.Server.Models.Domain;
using StajTakipSistemi.Server.Models.DTOs;
using StajTakipSistemi.Server.Services.OOP_RuleEngine;
using StajTakipSistemi.Server.Services;

namespace StajTakipSistemi.Server.Controllers
{
    [ApiController]
    [Route("api/[controller]")]
    [Authorize]
    public class DocumentsController : ControllerBase
    {
        private readonly AppDbContext _context;
        private readonly IDocumentValidationEngine _validationEngine;
        private readonly IDocumentTextExtractor _textExtractor;
        private readonly IOcrService _ocrService;
        private readonly IGoogleFormService _googleFormService;
        private readonly Microsoft.AspNetCore.Hosting.IWebHostEnvironment _env;
        private static readonly string[] AllowedExtensions = { ".pdf", ".doc", ".docx", ".jpg", ".jpeg", ".png" };
        private static readonly JsonSerializerOptions _jsonOptions = new()
        {
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
            PropertyNameCaseInsensitive = true
        };

        public DocumentsController(
            AppDbContext context, 
            IDocumentValidationEngine validationEngine,
            IDocumentTextExtractor textExtractor,
            IOcrService ocrService,
            IGoogleFormService googleFormService,
            Microsoft.AspNetCore.Hosting.IWebHostEnvironment env)
        {
            _context = context;
            _validationEngine = validationEngine;
            _textExtractor = textExtractor;
            _ocrService = ocrService;
            _googleFormService = googleFormService;
            _env = env;
        }

        /// <summary>
        /// Doküman Bölüm 4.5 (Final): Yüklenen belgede anlık OCR/HTR, boş alan ve imza/kaşe ön analizi yapar
        /// </summary>
        [HttpPost("ocr-analyze")]
        public async Task<IActionResult> AnalyzeDocumentOcr([FromForm] IFormFile? file)
        {
            if (file == null || file.Length == 0)
                return BadRequest(new { success = false, message = "Lütfen analiz edilecek bir Ek-16 dosyası seçiniz." });

            string fileExt = Path.GetExtension(file.FileName).ToLowerInvariant();
            if (!AllowedExtensions.Contains(fileExt))
            {
                return BadRequest(new
                {
                    success = false,
                    message = $"Geçersiz dosya formatı ({fileExt})! Yalnızca Word (.doc/.docx), PDF, JPEG ve PNG kabul edilir."
                });
            }

            using var stream = file.OpenReadStream();
            var ocrResult = await _ocrService.AnalyzeDocumentAsync(stream, file.FileName, fileExt);

            return Ok(new
            {
                success = true,
                ocrResult
            });
        }

        /// <summary>
        /// Doküman Bölüm 4.4: Evrak Yükleme
        /// Kabul edilen dosya formatları: Word (.doc/.docx), PDF, JPEG, PNG.
        /// Diğer formatlar reddedilir ve kullanıcıya uyarı verilir.
        /// </summary>
        [HttpPost("upload")]
        public async Task<IActionResult> UploadDocument([FromForm] IFormFile? file, [FromForm] string? documentData)
        {
            string? userIdStr = User.FindFirst(ClaimTypes.NameIdentifier)?.Value;
            if (!int.TryParse(userIdStr, out int userId))
                return Unauthorized(new { message = "Geçersiz kullanıcı oturumu." });

            var user = await _context.Users.FindAsync(userId);
            if (user == null)
                return Unauthorized(new { message = "Kullanıcı bulunamadı." });

            // Dosya yüklemek zorunludur (Bölüm 4.4)
            if (file == null || file.Length == 0)
            {
                return BadRequest(new
                {
                    success = false,
                    message = "Lütfen bir Ek-16 belge dosyası (.pdf, .doc, .docx, .jpg, .png) seçiniz! Dosya yüklemeden başvuru oluşturulamaz."
                });
            }

            string fileExt = Path.GetExtension(file.FileName).ToLowerInvariant();
            if (!AllowedExtensions.Contains(fileExt))
            {
                return BadRequest(new
                {
                    success = false,
                    message = $"Geçersiz dosya formatı ({fileExt})! Sistem yalnızca Word (.doc, .docx), PDF, JPEG ve PNG formatındaki Ek-16 belgelerini kabul etmektedir."
                });
            }

            string fileName = file.FileName;
            long fileSize = file.Length;
            string filePath = string.Empty;
            string extractedText = string.Empty;
            OcrAnalysisResult? ocrResult = null;

            try
            {
                string uploadsFolder = Path.Combine(_env.WebRootPath ?? Path.Combine(Directory.GetCurrentDirectory(), "wwwroot"), "uploads");
                if (!Directory.Exists(uploadsFolder))
                {
                    Directory.CreateDirectory(uploadsFolder);
                }

                string uniqueFileName = $"{Guid.NewGuid()}_{fileName}";
                string physicalPath = Path.Combine(uploadsFolder, uniqueFileName);
                filePath = $"/uploads/{uniqueFileName}";

                using (var stream = new FileStream(physicalPath, FileMode.Create))
                {
                    await file.CopyToAsync(stream);
                }

                // OCR ve metin çıkarma (Bölüm 4.5)
                using var readStream = file.OpenReadStream();
                ocrResult = await _ocrService.AnalyzeDocumentAsync(readStream, fileName, fileExt);
                extractedText = ocrResult.RawText;
                if (string.IsNullOrWhiteSpace(extractedText))
                {
                    using var fallbackStream = file.OpenReadStream();
                    extractedText = _textExtractor.ExtractText(fallbackStream, fileExt);
                }
            }
            catch { }

            // JSON verisini çözümle
            DocumentUploadDto? dto = null;
            if (!string.IsNullOrWhiteSpace(documentData))
            {
                try
                {
                    dto = JsonSerializer.Deserialize<DocumentUploadDto>(documentData, new JsonSerializerOptions
                    {
                        PropertyNameCaseInsensitive = true
                    });
                }
                catch (Exception ex)
                {
                    return BadRequest(new { success = false, message = $"Form verisi çözümlenemedi: {ex.Message}" });
                }
            }

            dto ??= new DocumentUploadDto();

            // Öğrenci ise DB verisiyle tamamla
            var studentUser = user as StudentUser;
            var doc = new InternshipDocument
            {
                StudentUserId = user.Id,
                StudentUsername = user.Username,
                FileName = fileName,
                FileExtension = fileExt,
                FileSizeBytes = fileSize,
                FilePath = filePath,
                ExtractedText = extractedText,
                StudentFullName = !string.IsNullOrWhiteSpace(dto.StudentFullName) ? dto.StudentFullName : user.FullName,
                StudentTcNo = !string.IsNullOrWhiteSpace(dto.StudentTcNo) ? dto.StudentTcNo : (studentUser?.TcNo ?? ""),
                Nationality = !string.IsNullOrWhiteSpace(dto.Nationality) ? dto.Nationality : (studentUser?.Nationality ?? "TC"),
                StudentNumber = !string.IsNullOrWhiteSpace(dto.StudentNumber) ? dto.StudentNumber : (studentUser?.StudentNumber ?? user.Username),
                Department = !string.IsNullOrWhiteSpace(dto.Department) ? dto.Department : (studentUser?.Department ?? "Yazılım Mühendisliği"),
                Address = !string.IsNullOrWhiteSpace(dto.Address) ? dto.Address : (studentUser?.ResidentialAddress ?? ""),
                PhoneNumber = !string.IsNullOrWhiteSpace(dto.PhoneNumber) ? dto.PhoneNumber : (studentUser?.PhoneNumber ?? ""),
                Email = !string.IsNullOrWhiteSpace(dto.Email) ? dto.Email : user.Email,
                FaxNumber = dto.FaxNumber,
                AcademicYear = dto.AcademicYear,
                SubmissionDate = dto.SubmissionDate != default ? dto.SubmissionDate : DateTime.Today,
                StartDate = dto.StartDate,
                EndDate = dto.EndDate,
                SelectedDaysOfWeek = dto.SelectedDaysOfWeek,
                DeclaredDaysCount = dto.DeclaredDaysCount,
                CompanyName = dto.CompanyName,
                CompanyAddress = dto.CompanyAddress,
                EngineerCount = dto.EngineerCount,
                EngineerGraduationDepartment = dto.EngineerGraduationDepartment,
                HasStudentSignature = dto.HasStudentSignature,
                HasAdvisorSignature = dto.HasAdvisorSignature,
                HasEmployerSignatureAndStamp = dto.HasEmployerSignatureAndStamp,
                GoogleFormUrl = dto.GoogleFormUrl,
                OcrResultJson = ocrResult != null ? JsonSerializer.Serialize(ocrResult, _jsonOptions) : null,
                OcrConfidenceScore = ocrResult?.ConfidenceScore ?? 0,
                Status = DocumentStatuses.Inceleniyor,
                CreatedAt = DateTime.UtcNow
            };

            // Öğrencinin Admin tarafından yüklenmiş veri tabanındaki orijinal kaydını bul
            var dbRecord = await _context.StudentDatasetRecords
                .FirstOrDefaultAsync(r => r.StudentNumber == doc.StudentNumber || r.TcNo == doc.StudentTcNo);

            try
            {
                // Kural motorunu çalıştır (13 Polimorfik Kural: Format, Tarih, Tatil, Veri Seti, OCR)
                var report = _validationEngine.ValidateDocument(doc, dbRecord);
                doc.ValidationReportJson = JsonSerializer.Serialize(report, _jsonOptions);
                doc.Status = report.FinalStatus;
                doc.IsApproved = report.IsOverallValid;

                // Doküman Bölüm 4.6 (Final): Belge "Tamamlandı" statüsüne geçtiğinde Google Form'a otomatik kaydet
                GoogleFormSubmissionResult? googleFormResult = null;
                if (doc.Status == DocumentStatuses.Tamamlandi && !string.IsNullOrWhiteSpace(doc.GoogleFormUrl))
                {
                    googleFormResult = await _googleFormService.SubmitDocumentAsync(doc, dbRecord);
                    doc.MarkGoogleFormSubmitted(
                        googleFormResult.Success,
                        JsonSerializer.Serialize(googleFormResult, _jsonOptions)
                    );
                    _context.SystemLogs.Add(new SystemLog
                    {
                        ActionType = "GOOGLE_FORM_AUTO_SUBMIT",
                        Username = user.Username,
                        Details = $"Belge 'Tamamlandı' olduğu için Google Form'a otomatik gönderildi ({googleFormResult.Mode}): {googleFormResult.Message}"
                    });
                }

                _context.InternshipDocuments.Add(doc);
                _context.SystemLogs.Add(new SystemLog
                {
                    ActionType = "DOCUMENT_UPLOAD",
                    Username = user.Username,
                    Details = $"Ek-16 belgesi yüklendi ve doğrulandı. Statü: {doc.Status}. Hata: {report.ErrorCount}, Uyarı: {report.WarningCount}, OCR Skoru: %{doc.OcrConfidenceScore:F1}"
                });

                await _context.SaveChangesAsync();

                return Ok(new
                {
                    success = true,
                    message = report.IsOverallValid
                        ? (googleFormResult?.Success == true
                            ? "Belgeniz kurallara tam uyumlu olarak doğrulandı, 'Tamamlandı' statüsüne alındı ve Google Form'a otomatik kaydedildi."
                            : "Belgeniz kurallara tam uyumlu olarak doğrulandı ve 'Tamamlandı' statüsüne alındı.")
                        : "Belgenizde eksik veya hatalı alanlar tespit edildi. Lütfen rapordaki uyarıları inceleyiniz.",
                    document = doc,
                    report = report,
                    ocrResult = ocrResult,
                    googleFormSubmission = googleFormResult
                });
            }
            catch (Exception ex)
            {
                return StatusCode(500, new
                {
                    success = false,
                    message = $"Evrak kaydedilirken veritabanı hatası oluştu: {ex.Message}. (Veritabanınız güncel değilse lütfen 'staj_takip.db' dosyasını silip sunucuyu yeniden başlatınız.)"
                });
            }
        }

        [HttpGet("my-documents")]
        public async Task<IActionResult> GetMyDocuments()
        {
            string? userIdStr = User.FindFirst(ClaimTypes.NameIdentifier)?.Value;
            if (!int.TryParse(userIdStr, out int userId))
                return Unauthorized();

            var docs = await _context.InternshipDocuments
                .Where(d => d.StudentUserId == userId)
                .OrderByDescending(d => d.CreatedAt)
                .ToListAsync();

            return Ok(docs);
        }

        [HttpGet("{id}")]
        public async Task<IActionResult> GetDocumentById(int id)
        {
            var doc = await _context.InternshipDocuments.FindAsync(id);
            if (doc == null)
                return NotFound(new { message = "Belge bulunamadı." });

            string? userIdStr = User.FindFirst(ClaimTypes.NameIdentifier)?.Value;
            string? userRole = User.FindFirst(ClaimTypes.Role)?.Value;

            if (userRole != "ROLE_ADMIN" && doc.StudentUserId.ToString() != userIdStr)
            {
                return StatusCode(403, new { message = "Bu belgeye erişim yetkiniz yoktur." });
            }

            ValidationReport? report = null;
            if (!string.IsNullOrEmpty(doc.ValidationReportJson))
            {
                try
                {
                    report = JsonSerializer.Deserialize<ValidationReport>(doc.ValidationReportJson, _jsonOptions);
                }
                catch { }
            }

            return Ok(new { document = doc, report });
        }

        /// <summary>
        /// Doküman Bölüm 5: Tamamlandı statüsündeki belgeler bir daha güncellenemez (öğrenci için kilitli)!
        /// Düzenleme sırasında istenirse yeni Ek-16 dosyası da yüklenebilir (hem FormData hem JSON destekler).
        /// </summary>
        [HttpPut("{id}")]
        public async Task<IActionResult> UpdateDocument(int id)
        {
            var doc = await _context.InternshipDocuments.FindAsync(id);
            if (doc == null)
                return NotFound(new { message = "Belge bulunamadı." });

            string? userIdStr = User.FindFirst(ClaimTypes.NameIdentifier)?.Value;
            string? userRole = User.FindFirst(ClaimTypes.Role)?.Value;
            bool isAdmin = userRole == "ROLE_ADMIN";

            if (!isAdmin && doc.StudentUserId.ToString() != userIdStr)
            {
                return StatusCode(403, new { message = "Bu belgeyi güncelleme yetkiniz yoktur." });
            }

            // Değişmezlik Kuralı: Öğrenci Tamamlandı statüsündeki belgeyi güncelleyemez!
            if (!doc.CanStudentModify() && !isAdmin)
            {
                return BadRequest(new
                {
                    success = false,
                    message = "Bu belge 'Tamamlandı' statüsüne geçmiştir ve kilitlenmiştir. Tamamlanan belgeler öğrenci tarafından güncellenemez ve silinemez. Değişiklik için Staj Komisyonu (Admin) ile iletişime geçiniz."
                });
            }

            IFormFile? file = null;
            DocumentUploadDto? dto = null;

            if (Request.HasFormContentType)
            {
                var form = await Request.ReadFormAsync();
                file = form.Files.GetFile("file") ?? form.Files.FirstOrDefault();
                string? documentData = form["documentData"].FirstOrDefault();
                if (!string.IsNullOrWhiteSpace(documentData))
                {
                    try { dto = JsonSerializer.Deserialize<DocumentUploadDto>(documentData, _jsonOptions); }
                    catch { return BadRequest(new { success = false, message = "Form verisi okunamadı." }); }
                }
            }
            else
            {
                try { dto = await JsonSerializer.DeserializeAsync<DocumentUploadDto>(Request.Body, _jsonOptions); }
                catch { return BadRequest(new { success = false, message = "JSON verisi okunamadı." }); }
            }

            if (dto == null)
                return BadRequest(new { success = false, message = "Güncellenecek belge verisi boş olamaz." });

            // Düzenleme sırasında yeni dosya seçildiyse kaydet ve tekrar OCR çalıştır
            if (file != null && file.Length > 0)
            {
                string fileExt = Path.GetExtension(file.FileName).ToLowerInvariant();
                if (!AllowedExtensions.Contains(fileExt))
                {
                    return BadRequest(new
                    {
                        success = false,
                        message = $"Geçersiz dosya formatı ({fileExt})! Yalnızca Word (.doc, .docx), PDF, JPEG ve PNG kabul edilir."
                    });
                }

                string uploadsFolder = Path.Combine(_env.WebRootPath ?? Path.Combine(Directory.GetCurrentDirectory(), "wwwroot"), "uploads");
                if (!Directory.Exists(uploadsFolder))
                    Directory.CreateDirectory(uploadsFolder);

                string uniqueFileName = $"{Guid.NewGuid()}_{file.FileName}";
                string physicalPath = Path.Combine(uploadsFolder, uniqueFileName);
                using (var stream = new FileStream(physicalPath, FileMode.Create))
                {
                    await file.CopyToAsync(stream);
                }

                doc.FileName = file.FileName;
                doc.FileExtension = fileExt;
                doc.FileSizeBytes = file.Length;
                doc.FilePath = $"/uploads/{uniqueFileName}";

                using var readStream = file.OpenReadStream();
                var ocrResult = await _ocrService.AnalyzeDocumentAsync(readStream, file.FileName, fileExt);
                doc.ExtractedText = ocrResult.RawText;
                if (string.IsNullOrWhiteSpace(doc.ExtractedText))
                {
                    using var fallbackStream = file.OpenReadStream();
                    doc.ExtractedText = _textExtractor.ExtractText(fallbackStream, fileExt);
                }
                doc.OcrResultJson = JsonSerializer.Serialize(ocrResult, _jsonOptions);
                doc.OcrConfidenceScore = ocrResult.ConfidenceScore;
            }

            // Alanları güncelle
            doc.StudentFullName = dto.StudentFullName;
            doc.StudentTcNo = dto.StudentTcNo;
            doc.Nationality = dto.Nationality;
            doc.StudentNumber = dto.StudentNumber;
            doc.Department = dto.Department;
            doc.Address = dto.Address;
            doc.PhoneNumber = dto.PhoneNumber;
            doc.Email = dto.Email;
            doc.FaxNumber = dto.FaxNumber;
            doc.AcademicYear = dto.AcademicYear;
            doc.SubmissionDate = dto.SubmissionDate;
            doc.StartDate = dto.StartDate;
            doc.EndDate = dto.EndDate;
            doc.SelectedDaysOfWeek = dto.SelectedDaysOfWeek;
            doc.DeclaredDaysCount = dto.DeclaredDaysCount;
            doc.CompanyName = dto.CompanyName;
            doc.CompanyAddress = dto.CompanyAddress;
            doc.EngineerCount = dto.EngineerCount;
            doc.EngineerGraduationDepartment = dto.EngineerGraduationDepartment;
            doc.HasStudentSignature = dto.HasStudentSignature;
            doc.HasAdvisorSignature = dto.HasAdvisorSignature;
            doc.HasEmployerSignatureAndStamp = dto.HasEmployerSignatureAndStamp;
            doc.GoogleFormUrl = dto.GoogleFormUrl;

            // Tekrar kural motorunu çalıştır
            var dbRecord = await _context.StudentDatasetRecords
                .FirstOrDefaultAsync(r => r.StudentNumber == doc.StudentNumber || r.TcNo == doc.StudentTcNo);

            var report = _validationEngine.ValidateDocument(doc, dbRecord);
            doc.ValidationReportJson = JsonSerializer.Serialize(report, _jsonOptions);
            doc.Status = report.FinalStatus;
            doc.IsApproved = report.IsOverallValid;
            doc.UpdatedAt = DateTime.UtcNow;

            // Doküman 4.6: Güncelleme sonrası "Tamamlandı" statüsüne geçtiyse Google Form'a otomatik gönder
            if (doc.Status == DocumentStatuses.Tamamlandi && !doc.GoogleFormSubmitted && !string.IsNullOrWhiteSpace(doc.GoogleFormUrl))
            {
                var gfResult = await _googleFormService.SubmitDocumentAsync(doc, dbRecord);
                doc.MarkGoogleFormSubmitted(gfResult.Success, JsonSerializer.Serialize(gfResult, _jsonOptions));
            }

            await _context.SaveChangesAsync();

            return Ok(new
            {
                success = true,
                message = "Belge başarıyla güncellendi ve yeniden doğrulandı.",
                document = doc,
                report = report
            });
        }

        /// <summary>
        /// Doküman Bölüm 5: Tamamlandı statüsündeki belgeler bir daha silinemez (öğrenci için kilitli)!
        /// </summary>
        [HttpDelete("{id}")]
        public async Task<IActionResult> DeleteDocument(int id)
        {
            var doc = await _context.InternshipDocuments.FindAsync(id);
            if (doc == null)
                return NotFound(new { message = "Belge bulunamadı." });

            string? userIdStr = User.FindFirst(ClaimTypes.NameIdentifier)?.Value;
            string? userRole = User.FindFirst(ClaimTypes.Role)?.Value;
            bool isAdmin = userRole == "ROLE_ADMIN";

            if (!isAdmin && doc.StudentUserId.ToString() != userIdStr)
            {
                return StatusCode(403, new { message = "Bu belgeyi silme yetkiniz yoktur." });
            }

            if (!doc.CanStudentDelete() && !isAdmin)
            {
                return BadRequest(new
                {
                    success = false,
                    message = "Bu belge 'Tamamlandı' statüsündedir. Tamamlanan belgeler öğrenci tarafından silinemez!"
                });
            }

            _context.InternshipDocuments.Remove(doc);
            await _context.SaveChangesAsync();

            return Ok(new { success = true, message = "Belge başarıyla silindi." });
        }

        /// <summary>
        /// Doküman Bölüm 4.6 & Bölüm 3 (Final):
        /// Kullanıcı sisteme staj evrağı teslim Google Form'un URL'sini girer.
        /// Sistem URL'nin geçerli olup olmadığını kontrol eder ve form alanlarını keşfeder.
        /// </summary>
        [HttpPost("check-google-form")]
        public async Task<IActionResult> CheckGoogleForm([FromBody] CheckGoogleFormRequest req)
        {
            var result = await _googleFormService.ValidateUrlAsync(req.Url);
            return Ok(result);
        }
    }
}
