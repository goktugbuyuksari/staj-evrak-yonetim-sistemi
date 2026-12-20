using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Security;
using System.Text;
using StajTakipSistemi.Server.Models.Domain;

namespace StajTakipSistemi.Server.Services
{
    // Soyutlama (Final — DI Sözleşmesi): Tekli ve toplu Ek-17 Word (.docx) ve PDF üretimini AdminController'dan soyutlar.
    public interface IEk17GeneratorService
    {
        byte[] GenerateSingleEk17Docx(InternshipDocument doc, StudentDatasetRecord? dbRecord);
        byte[] GenerateSingleEk17Pdf(InternshipDocument doc, StudentDatasetRecord? dbRecord);
        byte[] GenerateBulkEk17Docx(List<InternshipDocument> completedDocs, Dictionary<string, StudentDatasetRecord> datasetMap);
        byte[] GenerateBulkEk17Pdf(List<InternshipDocument> completedDocs, Dictionary<string, StudentDatasetRecord> datasetMap);
    }

    // Tek Sorumluluk & Kod Tekrarını Önleme (DRY): Ek-17 içeriği tek ortak List<string> modelinde hazırlanır, sonra hem Word hem PDF çıktı motoruna beslenir (harici kütüphanesiz).
    public class Ek17GeneratorService : IEk17GeneratorService
    {
        // Tekil öğrenci Ek-17 satırlarını hazırlar (hem Word hem PDF için ortak veri listesi)
        private static List<string> BuildSingleEk17Lines(InternshipDocument doc, StudentDatasetRecord? dbRecord)
        {
            string sgk = dbRecord?.HealthInsuranceStatus ?? "Var";
            string birth = dbRecord?.BirthDate ?? "-";

            return new List<string>
            {
                "T.C. KOCAELİ ÜNİVERSİTESİ MÜHENDİSLİK FAKÜLTESİ",
                "EK-17: STAJ KABUL, ONAY VE SGK BİLDİRİM FORMU",
                $"Belge No: KOU-EK17-{DateTime.Now.Year}-{doc.Id:D4}  |  Tarih: {DateTime.Now:dd.MM.yyyy}",
                "------------------------------------------------------------",
                "1. ÖĞRENCİ BİLGİLERİ",
                $"Adı Soyadı        : {doc.StudentFullName}",
                $"TC / Uyruk        : {doc.StudentTcNo} ({doc.Nationality})",
                $"Öğrenci Numarası  : {doc.StudentNumber}",
                $"Doğum Tarihi      : {birth}",
                $"Bölüm / Dönem     : {doc.Department} - {doc.AcademicYear}",
                $"Telefon / E-posta : {doc.PhoneNumber} / {doc.Email}",
                $"İkametgâh Adresi  : {doc.Address}",
                $"Sağlık (SGK)      : {sgk}",
                "------------------------------------------------------------",
                "2. STAJ KURUMU VE TAKVİM BİLGİLERİ",
                $"Kurum / Firma Adı : {doc.CompanyName}",
                $"Kurum Adresi      : {(string.IsNullOrWhiteSpace(doc.CompanyAddress) ? "Belirtilmedi" : doc.CompanyAddress)}",
                $"Staj Tarihleri    : {doc.StartDate:dd.MM.yyyy} - {doc.EndDate:dd.MM.yyyy}",
                $"Çalışma Günleri   : {doc.SelectedDaysOfWeek}",
                $"Onaylı Net Süre   : {doc.DeclaredDaysCount} Net İş Günü",
                $"Mühendis Sayısı   : {doc.EngineerCount} ({doc.EngineerGraduationDepartment ?? "5+ Mühendis"})",
                "------------------------------------------------------------",
                "3. ONAY VE DOĞRULAMA",
                $"Durum             : {doc.Status}",
                $"OCR Skoru         : %{doc.OcrConfidenceScore:F1}",
                $"Google Form Kaydı : {(doc.GoogleFormSubmitted ? "Gönderildi" : "Bekliyor")}",
                "",
                "Öğrenci İmza: ..............   Staj Komisyonu: ..............   Bölüm Başkanı: .............."
            };
        }

        // Toplu Ek-17 çizelge satırlarını hazırlar
        private static List<string> BuildBulkEk17Lines(List<InternshipDocument> completedDocs, Dictionary<string, StudentDatasetRecord> datasetMap)
        {
            var lines = new List<string>
            {
                "T.C. KOCAELİ ÜNİVERSİTESİ MÜHENDİSLİK FAKÜLTESİ",
                "EK-17 TOPLU STAJ ONAY VE SGK BİLDİRİM LİSTESİ",
                $"Tarih: {DateTime.Now:dd.MM.yyyy}  |  Toplam Onaylı Öğrenci: {completedDocs.Count}",
                "------------------------------------------------------------------------"
            };

            int sira = 1;
            foreach (var d in completedDocs)
            {
                datasetMap.TryGetValue(d.StudentNumber, out var rec);
                string sgk = rec?.HealthInsuranceStatus ?? "Var";
                lines.Add($"{sira}. {d.StudentNumber} | {d.StudentFullName} | TC: {d.StudentTcNo} | {d.CompanyName} | {d.StartDate:dd.MM.yyyy}-{d.EndDate:dd.MM.yyyy} ({d.DeclaredDaysCount} gün) | SGK: {sgk}");
                sira++;
            }

            lines.Add("------------------------------------------------------------------------");
            lines.Add("Staj Komisyonu Başkanı Onay / İmza: ..............................");
            return lines;
        }

        public byte[] GenerateSingleEk17Docx(InternshipDocument doc, StudentDatasetRecord? dbRecord)
            => CreateWordDocx(BuildSingleEk17Lines(doc, dbRecord));

        public byte[] GenerateBulkEk17Docx(List<InternshipDocument> completedDocs, Dictionary<string, StudentDatasetRecord> datasetMap)
            => CreateWordDocx(BuildBulkEk17Lines(completedDocs, datasetMap));

        public byte[] GenerateSingleEk17Pdf(InternshipDocument doc, StudentDatasetRecord? dbRecord)
            => CreateSimplePdf(BuildSingleEk17Lines(doc, dbRecord));

        public byte[] GenerateBulkEk17Pdf(List<InternshipDocument> completedDocs, Dictionary<string, StudentDatasetRecord> datasetMap)
            => CreateSimplePdf(BuildBulkEk17Lines(completedDocs, datasetMap));

        // Saf OpenXML (.docx) Üretimi: Ücretli kütüphane olmadan standart ECMA-376 yapısında ([Content_Types].xml, _rels/.rels, word/document.xml) ZIP paketi oluşturulur; tüm Türkçe karakterler UTF-8 desteklenir.
        private static byte[] CreateWordDocx(List<string> lines)
        {
            var paragraphs = new StringBuilder();
            for (int i = 0; i < lines.Count; i++)
            {
                string safeText = SecurityElement.Escape(lines[i]) ?? string.Empty;
                bool isHeader = i <= 1 || lines[i].StartsWith("1.") || lines[i].StartsWith("2.") || lines[i].StartsWith("3.");
                string boldXml = isHeader ? "<w:b/>" : "";
                paragraphs.Append($"<w:p><w:r><w:rPr>{boldXml}<w:sz w:val=\"20\"/></w:rPr><w:t xml:space=\"preserve\">{safeText}</w:t></w:r></w:p>");
            }

            string docXml = $@"<?xml version=""1.0"" encoding=""UTF-8"" standalone=""yes""?>
<w:document xmlns:w=""http://schemas.openxmlformats.org/wordprocessingml/2006/main"">
  <w:body>{paragraphs}</w:body>
</w:document>";

            string contentTypes = @"<?xml version=""1.0"" encoding=""UTF-8"" standalone=""yes""?>
<Types xmlns=""http://schemas.openxmlformats.org/package/2006/content-types"">
  <Default Extension=""rels"" ContentType=""application/vnd.openxmlformats-package.relationships+xml""/>
  <Default Extension=""xml"" ContentType=""application/xml""/>
  <Override PartName=""/word/document.xml"" ContentType=""application/vnd.openxmlformats-officedocument.wordprocessingml.document.main+xml""/>
</Types>";

            string rels = @"<?xml version=""1.0"" encoding=""UTF-8"" standalone=""yes""?>
<Relationships xmlns=""http://schemas.openxmlformats.org/package/2006/relationships"">
  <Relationship Id=""rId1"" Type=""http://schemas.openxmlformats.org/officeDocument/2006/relationships/officeDocument"" Target=""word/document.xml""/>
</Relationships>";

            using var ms = new MemoryStream();
            using (var zip = new ZipArchive(ms, ZipArchiveMode.Create, leaveOpen: true))
            {
                AddTextToZip(zip, "[Content_Types].xml", contentTypes);
                AddTextToZip(zip, "_rels/.rels", rels);
                AddTextToZip(zip, "word/document.xml", docXml);
            }
            return ms.ToArray();
        }

        private static void AddTextToZip(ZipArchive zip, string fileName, string text)
        {
            var entry = zip.CreateEntry(fileName);
            using var writer = new StreamWriter(entry.Open(), new UTF8Encoding(false));
            writer.Write(text);
        }

        // Saf PDF 1.4 Üretimi: Harici PDF kütüphanesi gerektirmeden Catalog, Pages, Page, Helvetica Font ve XRef ofset tablosu doğrudan bellek içi (MemoryStream) bayt dizisi olarak yazılır.
        private static byte[] CreateSimplePdf(List<string> lines)
        {
            var content = new StringBuilder();
            content.AppendLine("BT");
            int y = 780;

            for (int i = 0; i < lines.Count && y > 40; i++)
            {
                string font = (i <= 1) ? "F2" : "F1";
                int fontSize = (i <= 1) ? 12 : 10;
                string asciiLine = CleanForPdf(lines[i]);

                content.AppendLine($"/{font} {fontSize} Tf 1 0 0 1 45 {y} Tm ({asciiLine}) Tj");
                y -= 22;
            }
            content.AppendLine("ET");

            byte[] streamBytes = Encoding.ASCII.GetBytes(content.ToString());
            using var ms = new MemoryStream();
            var offsets = new List<long>();

            void Write(string s)
            {
                byte[] b = Encoding.ASCII.GetBytes(s);
                ms.Write(b, 0, b.Length);
            }

            Write("%PDF-1.4\n");
            offsets.Add(ms.Position); Write("1 0 obj\n<< /Type /Catalog /Pages 2 0 R >>\nendobj\n");
            offsets.Add(ms.Position); Write("2 0 obj\n<< /Type /Pages /Kids [3 0 R] /Count 1 >>\nendobj\n");
            offsets.Add(ms.Position); Write("3 0 obj\n<< /Type /Page /Parent 2 0 R /MediaBox [0 0 595 842] /Resources << /Font << /F1 4 0 R /F2 5 0 R >> >> /Contents 6 0 R >>\nendobj\n");
            offsets.Add(ms.Position); Write("4 0 obj\n<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica >>\nendobj\n");
            offsets.Add(ms.Position); Write("5 0 obj\n<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica-Bold >>\nendobj\n");
            offsets.Add(ms.Position); Write($"6 0 obj\n<< /Length {streamBytes.Length} >>\nstream\n");
            ms.Write(streamBytes, 0, streamBytes.Length);
            Write("\nendstream\nendobj\n");

            long xrefPos = ms.Position;
            Write($"xref\n0 {offsets.Count + 1}\n0000000000 65535 f \n");
            foreach (long off in offsets) Write($"{off:D10} 00000 n \n");
            Write($"trailer\n<< /Size {offsets.Count + 1} /Root 1 0 R >>\nstartxref\n{xrefPos}\n%%EOF");

            return ms.ToArray();
        }

        // PDF Font Nüansı: Gömülü standart Type1 Helvetica fontu yalnızca WinAnsi/ASCII desteklediği için Türkçe aksanlar bozulmasın diye ASCII'ye çevrilir (tam Türkçe resmi çıktı için .docx kullanılır).
        private static string CleanForPdf(string text)
        {
            return text
                .Replace("ğ", "g").Replace("Ğ", "G")
                .Replace("ş", "s").Replace("Ş", "S")
                .Replace("ı", "i").Replace("İ", "I")
                .Replace("ü", "u").Replace("Ü", "U")
                .Replace("ö", "o").Replace("Ö", "O")
                .Replace("ç", "c").Replace("Ç", "C")
                .Replace("â", "a")
                .Replace("\\", "\\\\").Replace("(", "\\(").Replace(")", "\\)");
        }
    }
}
