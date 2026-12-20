using Microsoft.EntityFrameworkCore;
using StajTakipSistemi.Server.Models.Domain;

namespace StajTakipSistemi.Server.Data
{
    // ORM & Code-First Yaklaşımı: C# sınıfları EF Core aracılığıyla SQLite tablolarına eşlenir; SQL sorguları LINQ ile tip güvenli (SQL Injection korumalı) üretilir.
    public class AppDbContext : DbContext
    {
        public AppDbContext(DbContextOptions<AppDbContext> options) : base(options)
        {
        }

        // İlişkisel tablolar: Users tablosu StudentUser ve AdminUser için ortak tablodur; diğerleri bağımsız kayıt ve log tablolarıdır.
        public DbSet<User> Users => Set<User>();
        public DbSet<StudentUser> StudentUsers => Set<StudentUser>();
        public DbSet<AdminUser> AdminUsers => Set<AdminUser>();
        public DbSet<StudentDatasetRecord> StudentDatasetRecords => Set<StudentDatasetRecord>();
        public DbSet<InternshipDocument> InternshipDocuments => Set<InternshipDocument>();
        public DbSet<FailedLoginLog> FailedLoginLogs => Set<FailedLoginLog>();
        public DbSet<SystemLog> SystemLogs => Set<SystemLog>();

        protected override void OnModelCreating(ModelBuilder modelBuilder)
        {
            base.OnModelCreating(modelBuilder);

            // Kalıtımın Veritabanına Yansıması — TPH (Table-Per-Hierarchy): StudentUser ve AdminUser tek 'Users' tablosunda 'UserType' (STUDENT/ADMIN) ayırıcı kolonuyla tutulur (JOIN maliyeti düşer).
            modelBuilder.Entity<User>()
                .HasDiscriminator<string>("UserType")
                .HasValue<StudentUser>("STUDENT")
                .HasValue<AdminUser>("ADMIN");

            // Veri Bütünlüğü: Username ve Email üzerinde Unique Index tanımlanarak aynı kullanıcı/e-posta ile mükerrer kayıt veritabanı seviyesinde engellenir.
            modelBuilder.Entity<User>(entity =>
            {
                entity.HasKey(u => u.Id);
                entity.HasIndex(u => u.Username).IsUnique();
                entity.HasIndex(u => u.Email).IsUnique();
            });

            // Performans: Belge doğrulamada çapraz eşleşme StudentNumber veya TcNo üzerinden yapıldığı için bu iki sütun indekslenmiştir.
            modelBuilder.Entity<StudentDatasetRecord>(entity =>
            {
                entity.HasKey(s => s.Id);
                entity.HasIndex(s => s.StudentNumber);
                entity.HasIndex(s => s.TcNo);
            });

            // Filtreleme Performansı: Öğrenci kendi belgelerini (StudentUserId), admin ise durum filtrelerini (Status) hızlı sorgulasın diye indeks eklenmiştir.
            modelBuilder.Entity<InternshipDocument>(entity =>
            {
                entity.HasKey(d => d.Id);
                entity.HasIndex(d => d.StudentUserId);
                entity.HasIndex(d => d.Status);
            });
        }
    }
}
