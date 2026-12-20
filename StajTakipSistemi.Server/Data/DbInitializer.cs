using System;
using System.Collections.Generic;
using System.Data;
using System.Linq;
using Microsoft.EntityFrameworkCore;
using StajTakipSistemi.Server.Models.Domain;

namespace StajTakipSistemi.Server.Data
{
    // Veritabanı Başlatıcı (Seed): Uygulama ilk açıldığında SQLite dosyasını oluşturur, eksik kolonları tamamlar ve başlangıç hesaplarını ekler.
    public static class DbInitializer
    {
        public static void Initialize(AppDbContext context)
        {
            // Code-First: staj_takip.db yoksa AppDbContext şemasına göre tüm tabloları otomatik oluşturur.
            context.Database.EnsureCreated();

            // Geriye Uyumluluk: Farklı bilgisayarda eski vize veritabanı varsa finalde eklenen OCR/GoogleForm/Ek17 kolonlarını ALTER TABLE ile otomatik ekler (veri kaybı olmadan).
            try
            {
                var conn = context.Database.GetDbConnection();
                if (conn.State != ConnectionState.Open) conn.Open();

                void EnsureColumns(string tableName, Dictionary<string, string> columns)
                {
                    var existingCols = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                    using var cmd = conn.CreateCommand();
                    cmd.CommandText = $"PRAGMA table_info({tableName});";
                    using (var reader = cmd.ExecuteReader())
                    {
                        while (reader.Read())
                        {
                            existingCols.Add(reader.GetString(1));
                        }
                    }

                    foreach (var col in columns)
                    {
                        if (!existingCols.Contains(col.Key))
                        {
                            using var alterCmd = conn.CreateCommand();
                            alterCmd.CommandText = $"ALTER TABLE {tableName} ADD COLUMN {col.Key} {col.Value};";
                            alterCmd.ExecuteNonQuery();
                        }
                    }
                }

                EnsureColumns("InternshipDocuments", new Dictionary<string, string>
                {
                    { "ExtractedText", "TEXT DEFAULT ''" },
                    { "ValidationReportJson", "TEXT DEFAULT ''" },
                    { "GoogleFormUrl", "TEXT NULL" },
                    { "GoogleFormSubmitted", "INTEGER DEFAULT 0" },
                    { "GoogleFormSubmittedAt", "TEXT NULL" },
                    { "GoogleFormSubmissionLog", "TEXT NULL" },
                    { "OcrResultJson", "TEXT NULL" },
                    { "OcrConfidenceScore", "REAL DEFAULT 0" },
                    { "Ek17Generated", "INTEGER DEFAULT 0" },
                    { "Ek17GeneratedAt", "TEXT NULL" },
                    { "FaxNumber", "TEXT NULL" },
                    { "EngineerGraduationDepartment", "TEXT NULL" },
                    { "EngineerCount", "INTEGER DEFAULT 1" },
                    { "HasEmployerSignatureAndStamp", "INTEGER DEFAULT 1" },
                    { "HasStudentSignature", "INTEGER DEFAULT 0" },
                    { "HasAdvisorSignature", "INTEGER DEFAULT 0" },
                    { "UpdatedAt", "TEXT NULL" }
                });

                EnsureColumns("Users", new Dictionary<string, string>
                {
                    { "CompletedInternshipDays", "INTEGER DEFAULT 0" },
                    { "DepartmentTitle", "TEXT NULL" },
                    { "IsSuperAdmin", "INTEGER DEFAULT 0" },
                    { "FailedLoginAttempts", "INTEGER DEFAULT 0" },
                    { "IsLocked", "INTEGER DEFAULT 0" },
                    { "LockoutEndTime", "TEXT NULL" }
                });
            }
            catch { }

            // Çoklu Admin Yapısı: Başlangıçta 1 Süper Admin (admin) ve 1 normal yönetici (admin2) eklenir; biri 5 hatalı girişle kilitlenirse diğeri kilidi açabilir.
            if (!context.AdminUsers.Any(a => a.Username == "admin"))
            {
                var admin = new AdminUser
                {
                    Username = "admin",
                    Email = "admin@kocaeli.edu.tr",
                    FullName = "Prof. Dr. Staj Komisyonu Başkanı",
                    DepartmentTitle = "Yazılım Mühendisliği Staj Komisyonu",
                    IsSuperAdmin = true
                };
                admin.SetPassword("Admin123!");
                context.AdminUsers.Add(admin);
            }

            if (!context.AdminUsers.Any(a => a.Username == "admin2"))
            {
                var admin2 = new AdminUser
                {
                    Username = "admin2",
                    Email = "admin2@kocaeli.edu.tr",
                    FullName = "Doç. Dr. Staj Komisyonu Üyesi",
                    DepartmentTitle = "Yazılım Mühendisliği Staj Komisyonu",
                    IsSuperAdmin = false
                };
                admin2.SetPassword("Admin123!");
                context.AdminUsers.Add(admin2);
            }

            // Başlangıç Öğrenci Hesabı: Şifre düz metin yazılmaz, User.SetPassword() ile salt+SHA256 kapsüllenerek kaydedilir.
            if (!context.StudentUsers.Any())
            {
                var student = new StudentUser
                {
                    Username = "ogrenci",
                    Email = "ogrenci@ogr.kocaeli.edu.tr",
                    FullName = "Göktuğ Büyüksarı",
                    StudentNumber = "250229061",
                    TcNo = "10000000146",
                    Nationality = "TC",
                    Department = "Yazılım Mühendisliği",
                    PhoneNumber = "+90 535 100 44 40",
                    ResidentialAddress = "Atatürk Mah. Cumhuriyet Cad. No: 12 Daire: 4 İzmit / Kocaeli",
                    HealthInsuranceStatus = "Var",
                    CompletedInternshipDays = 0
                };
                student.SetPassword("Ogrenci123!");
                context.StudentUsers.Add(student);
            }

            // Çapraz Doğrulama Referans Veri Seti: T.C. ve yabancı uyruklu örnek öğrenciler başlangıçta yüklenir; admin CSV ile güncelleyebilir.
            if (!context.StudentDatasetRecords.Any())
            {
                context.StudentDatasetRecords.AddRange(
                    new StudentDatasetRecord
                    {
                        FullName = "Göktuğ Büyüksarı",
                        TcNo = "10000000146",
                        Nationality = "TC",
                        StudentNumber = "250229061",
                        BirthDate = "15.05.2003",
                        ResidentialAddress = "Atatürk Mah. Cumhuriyet Cad. No: 12 Daire: 4 İzmit / Kocaeli",
                        Department = "Yazılım Mühendisliği",
                        SubmissionYear = "2025-2026",
                        CompletedInternshipDays = 0,
                        Email = "ogrenci@ogr.kocaeli.edu.tr",
                        PhoneNumber = "+90 535 100 44 40",
                        HealthInsuranceStatus = "Var"
                    },
                    new StudentDatasetRecord
                    {
                        FullName = "Ayşe Kaya",
                        TcNo = "28324716298",
                        Nationality = "TC",
                        StudentNumber = "210202002",
                        BirthDate = "22.08.2002",
                        ResidentialAddress = "İnönü Mah. İstiklal Cad. No: 45 Daire: 2 Gebze / Kocaeli",
                        Department = "Yazılım Mühendisliği",
                        SubmissionYear = "2025-2026",
                        CompletedInternshipDays = 20,
                        Email = "ayse.kaya@ogr.kocaeli.edu.tr",
                        PhoneNumber = "+90 533 222 33 44",
                        HealthInsuranceStatus = "Var"
                    },
                    new StudentDatasetRecord
                    {
                        FullName = "Ali Al-Mansoor",
                        TcNo = "99123456780",
                        Nationality = "Yabancı",
                        StudentNumber = "210202099",
                        BirthDate = "10.01.2001",
                        ResidentialAddress = "Fatih Mah. Bağdat Cad. No: 8 Daire: 6 Kadıköy / İstanbul",
                        Department = "Bilgisayar Mühendisliği",
                        SubmissionYear = "2025-2026",
                        CompletedInternshipDays = 0,
                        Email = "ali.mansoor@ogr.kocaeli.edu.tr",
                        PhoneNumber = "+90 535 459 47 56",
                        HealthInsuranceStatus = "Yok"
                    }
                );
            }

            // Test3 (Kaşeli & İmzalı Ek-16) öğrencisi Burak Yıldız veri setinde yoksa mevcut veritabanına da otomatik ekle
            if (!context.StudentDatasetRecords.Any(r => r.StudentNumber == "230202091"))
            {
                context.StudentDatasetRecords.Add(new StudentDatasetRecord
                {
                    FullName = "Burak Yıldız",
                    TcNo = "45678901234",
                    Nationality = "TC",
                    StudentNumber = "230202091",
                    BirthDate = "18.09.2003",
                    ResidentialAddress = "Cumhuriyet Mah. Özgürlük Cad. No: 18 Daire: 7 Gebze / Kocaeli",
                    Department = "Endüstri Mühendisliği",
                    SubmissionYear = "2026-2027",
                    CompletedInternshipDays = 0,
                    Email = "burak.yildiz@ogr.kocaeli.edu.tr",
                    PhoneNumber = "+90 538 777 88 99",
                    HealthInsuranceStatus = "Var"
                });
            }

            context.SaveChanges();
        }
    }
}
