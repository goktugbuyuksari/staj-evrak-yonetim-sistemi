# Staj Evrak Doğrulama ve Yönetim Sistemi (Ek-16 / Ek-17)
**Kocaeli Üniversitesi Yazılım Mühendisliği Bölümü - Programlama Laboratuvarı III**

Bu proje, öğrencilerin staj başvuru evrakı olan **Ek-16 belgesini** sisteme yüklemesini, belgedeki bilgilerin **Nesne Yönelimli Programlama (NYP)** prensipleriyle tasarlanmış kural motoru tarafından otomatik olarak denetlenmesini, eksiklerin ve önerilerin raporlanmasını, onaylanan evrakların "Tamamlandı" statüsüne geçirilerek korunmasını ve yönetici (admin) tarafından merkezi olarak izlenmesini sağlayan tam teşekküllü bir web uygulamasıdır.

---

## 🚀 Hızlı Başlangıç (Projeyi Çalıştırma)

Projeyi çalıştırmak için terminalden sunucu projesinin bulunduğu dizine gidip `dotnet run` komutunu çalıştırınız:

```bash
cd StajTakipSistemi.Server
dotnet run
```

Sunucu başladığında tarayıcınızdan şu adrese gidiniz:
👉 **http://localhost:5180**

*(Not: Port ayarı `Properties/launchSettings.json` içerisinde tanımlıdır).*

---

## 🔑 Hazır Kullanıcı Hesapları (Giriş Bilgileri)

Sistem ilk açıldığında otomatik olarak SQLite veri tabanını oluşturur ve aşağıdaki test hesaplarını yükler:

| Rol | Kullanıcı Adı / E-posta | Şifre | Yetkiler |
| :--- | :--- | :--- | :--- |
| **Öğrenci** | `ogrenci` veya `ogrenci@ogr.kocaeli.edu.tr` | `Ogrenci123!` | Ek-16 yükleme, canlı OCR tarama, kural raporu, revize, Google Form URL testi |
| **Süper Admin** | `admin` veya `admin@kocaeli.edu.tr` | `Admin123!` | Tüm yönetim yetkileri + yönetici ekleme/silme, Ek-17 (Word/PDF), CSV raporlama, kilit açma |
| **Yönetici (Admin)** | `admin2` veya `admin2@kocaeli.edu.tr` | `Admin123!` | Başvuru/Ek-17/raporlama/veri seti yönetimi ve kilitli öğrenci/yönetici kilidi açma |

*Giriş ekranında yer alan **"Öğrenci Girişi"** ve **"Admin Girişi"** butonlarına tek tıkla basarak formu anında doldurabilirsiniz.*

---

## 🎯 Final Sunumu Demo Adımları

1. **Oturum Açma, Kayıt Olma ve 5 Hatalı Girişte Kilitleme:**
   * Giriş ekranında öğrenci kendi hesabını oluşturabilir veya yanlış şifreyi 5 kez deneyerek hesabın kilitlendiğini (`423 Locked`) görebilir.
   * Kilitlenen öğrenci veya yönetici hesabının kilidi başka bir aktif yönetici tarafından **"Güvenlik & Kilitli Hesaplar"** sekmesinden tek tıkla açılabilir.
2. **Çoklu Yönetici ve Süper Admin Koruması:**
   * Yalnızca **Süper Admin (`admin`)** yeni yönetici ekleyip silebilir; normal yöneticinin (`admin2`) Süper Admin'i silme veya yeni admin ekleme girişimleri HTTP `403 Forbidden` ile engellenir.
3. **Zorunlu Dosya, Format Kontrolü ve Canlı OCR Taraması:**
   * Dosyasız başvuru veya `.exe`/`.zip` formatları HTTP `400` ile reddedilir.
   * Ek-16 PDF/Word/Görsel yüklendiğinde **"OCR ile Tara & Formu Otomatik Doldur"** butonu belge içeriğini okuyup form alanlarını otomatik doldurur; kaşesiz/imzasız belgeler hata olarak yakalanır.
4. **13 Kurallı OOP Doğrulama Motoru:**
   * Resmi tatiller (bayramlar, 19 Mayıs, 15 Temmuz vb.) ve seçilen haftalık günler (Cumartesi dahil) dikkate alınarak net iş günü hesaplanır; 30 gün teslim kuralı, mühendis `< 5` bölümü, T.C./Yabancı kimlik no, adres/telefon, imza/kaşe ve veri seti çapraz kontrolü anında raporlanır.
5. **Revize Akışı ve Belge Değişmezliği:**
   * **"Hatalı / Eksik"** statüsündeki belge yeni/düzeltilmiş dosya ile revize edilip yeniden doğrulanabilir.
   * Tüm kurallardan geçen belge **"Tamamlandı"** statüsüne geçer, öğrenciye kilitlenir ve **Google Form'a otomatik gönderilir**.
6. **Tekli & Toplu Ek-17 Üretimi (Word `.docx` / PDF):**
   * Admin panelindeki **"Tamamlanan Belgeler"** sekmesinden onaylı başvurular için canlı Ek-17 önizlemesi yapılabilir; tekli veya toplu olarak **Word (`.docx`)** ve **PDF** formatında indirilebilir.
7. **Çoklu Kriterli Filtreleme, İstatistik ve CSV Raporlama:**
   * Admin panelinde arama, durum, bölüm, öğretim yılı, tarih aralığı ve Google Form durumuna göre filtreleme yapılabilir; özet istatistikler incelenip filtrelenmiş liste **CSV** olarak dışa aktarılabilir.

---

## 🏛️ Nesne Yönelimli Programlama (NYP) Mimarisi

Dersin en önemli değerlendirme kriteri olan 4 temel prensip:

1. **Kapsülleme (Encapsulation):**
   * `User.cs` sınıfında şifre hash'i, tuz (salt), hatalı deneme sayaçları ve kilit durumu `private/protected` alanlarda tutulur.
   * `InternshipDocument.cs` sınıfında statü değişimleri ve öğrenciye karşı değişmezlik kontrolleri metotlar aracılığıyla korunur.
2. **Soyutlama (Abstraction):**
   * `IValidationRule` arayüzü ve `BaseValidator` soyut sınıfı. Kural motoru kuralların iç detaylarından tamamen bağımsızdır.
   * `IHolidayService`, `IAuthService`, `IDatasetImportService`, `IDocumentTextExtractor`, `IOcrService`, `IGoogleFormService`, `IEk17GeneratorService` servis sözleşmeleri.
3. **Kalıtım (Inheritance):**
   * `User` $\rightarrow$ `StudentUser` ve `AdminUser`.
   * `BaseValidator` $\rightarrow$ `IdentityValidator` $\rightarrow$ `TcIdentityValidator` ve `ForeignIdentityValidator`.
   * Toplam 13 doğrulama kuralı: `AddressFormatValidator`, `ContactInfoValidator`, `AcademicTermValidator`, `SubmissionDateValidator`, `InternshipWorkDaysValidator`, `EmployerApprovalValidator`, `EngineerCountValidator`, `DatasetMatchValidator`, `DocumentContentMatchValidator`, `OcrEmptyFieldsValidator`, `OcrSignatureAndStampValidator`.
4. **Çok Biçimlilik (Polymorphism):**
   * `DocumentValidationEngine` içerisindeki `List<IValidationRule>` koleksiyonunda farklı kurallar tek tip referans üzerinden döngüyle çalıştırılır (`rule.Evaluate(...)`).
   * TC kimlik algoritması ve Yabancı kimlik algoritması `IdentityValidator` üzerinden polimorfik olarak yürütülür.

---

## 📁 Proje Dosya Yapısı

```
StajTakipSistemi/
├── StajTakipSistemi.Server/          # ASP.NET Core 8 Web API
│   ├── Controllers/                  # Auth, Documents, Admin Controller sınıfları
│   ├── Data/                         # EF Core AppDbContext & DbInitializer
│   ├── Models/Domain/                # NYP Varlık sınıfları (User, StudentUser, AdminUser, vb.)
│   ├── Models/DTOs/                  # Veri Transfer Nesneleri (DTOs)
│   ├── Services/OOP_RuleEngine/      # Soyutlama, Kalıtım ve Polimorfizm kural motoru
│   ├── Services/                     # Auth, Holiday, Dataset, OCR, TextExtractor, GoogleForm, Ek17Generator
│   ├── wwwroot/                      # Vue 3 & Tailwind CSS Reaktif Web Arayüzü
│   │   ├── index.html                # Tek Sayfa Uygulaması (SPA)
│   │   └── app.js                    # İstemci tarafı durum yönetimi ve API entegrasyonu
│   ├── test_ogrenci_veriseti.csv     # 12 Sütunlu test öğrenci veri seti
│   ├── Program.cs                    # Sunucu konfigürasyonu ve servis kayıtları
│   └── appsettings.json              # SQLite, JWT, OCR.space ve Google Form yapılandırması
├── Documentation/
│   ├── Staj_Takip_Sistemi_Final_Raporu.docx  # IEEE Formatında Final Proje Raporu
│   ├── Staj_Takip_Sistemi_Vize_Raporu.docx   # Vize Ara Raporu
│   └── StajTakipSistemi.uml                  # Use Case, Akış, ER ve Class PlantUML Diyagramları
└── README.md                         # Bu rehber dosyası
```

---

## 📄 IEEE Proje Raporu ve Diyagramlar

Final teslimi için hazırlanan dokümanlar:
* **Final Proje Raporu (IEEE):** [`Documentation/Staj_Takip_Sistemi_Final_Raporu.docx`](Documentation/Staj_Takip_Sistemi_Final_Raporu.docx)
* **UML Diyagramları (PlantUML):** [`Documentation/StajTakipSistemi.uml`](Documentation/StajTakipSistemi.uml)
