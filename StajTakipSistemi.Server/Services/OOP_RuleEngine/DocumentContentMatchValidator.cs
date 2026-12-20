using System;
using System.Collections.Generic;
using System.Text;
using System.Text.RegularExpressions;
using StajTakipSistemi.Server.Models.Domain;

namespace StajTakipSistemi.Server.Services.OOP_RuleEngine
{
    // Form verilerinin yüklenen belgenin gerçek metninde geçip geçmediğini Türkçe normalizasyonla denetler
    public class DocumentContentMatchValidator : BaseValidator
    {
        public override string RuleName => "Belge Metin / OCR İçerik Eşleşme Kontrolü (Bölüm 4.5)";
        public override string Category => "Metin Çıkarma / OCR";

        // Ad Soyad, TC, Öğrenci No, Bölüm, Kurum Adı ve Staj Günü belgeden okunan gerçek metin içinde aranır
        public override RuleResult Evaluate(InternshipDocument document, StudentDatasetRecord? dbRecord)
        {
            if (string.IsNullOrWhiteSpace(document.ExtractedText))
            {
                if (string.IsNullOrWhiteSpace(document.FilePath) || document.FileSizeBytes <= 0)
                {
                    return Error(
                        RuleName,
                        Category,
                        "Ek-16 belge dosyası yüklenmemiş! Dosya olmadan belge doğrulaması tamamlanamaz.",
                        "Lütfen Ek-16 belgesini (.pdf, .doc, .docx, .jpg, .png) seçip yeniden yükleyiniz.",
                        "ExtractedText"
                    );
                }

                return Warning(
                    RuleName,
                    Category,
                    "Yüklenen belgeden metin ayıklanamadı (belge taranmış/el yazısı görsel formatında olabilir).",
                    "Metin içeren PDF, Word (.docx) veya yüksek çözünürlüklü taranmış Ek-16 belgesi yükleyiniz.",
                    "ExtractedText"
                );
            }

            string normText = NormalizeTurkish(document.ExtractedText);
            var matched = new List<string>();
            var unmatched = new List<string>();

            void CheckToken(string label, string? value)
            {
                if (string.IsNullOrWhiteSpace(value)) return;
                string normVal = NormalizeTurkish(value);
                if (string.IsNullOrWhiteSpace(normVal)) return;

                if (normText.Contains(normVal, StringComparison.Ordinal))
                {
                    matched.Add(label);
                }
                else
                {
                    // Kurum adında "A.Ş." / "Ltd." gibi ekler olmadan kök isim kontrolü
                    string coreVal = Regex.Replace(normVal, @"\b(a\.s\.|a\.s|ltd\.|sti\.|san\.|tic\.)\b", "").Trim();
                    if (label == "Kurum Adı" && coreVal.Length >= 3 && normText.Contains(coreVal, StringComparison.Ordinal))
                    {
                        matched.Add(label);
                    }
                    else
                    {
                        unmatched.Add($"{label} ('{value}')");
                    }
                }
            }

            CheckToken("Ad Soyad", document.StudentFullName);
            CheckToken("Kimlik No", document.StudentTcNo);
            CheckToken("Öğrenci No", document.StudentNumber);
            CheckToken("Bölüm", document.Department);
            CheckToken("Kurum Adı", document.CompanyName);
            if (document.DeclaredDaysCount > 0)
            {
                CheckToken("Staj Gün Sayısı", document.DeclaredDaysCount.ToString());
            }

            int total = matched.Count + unmatched.Count;
            if (total > 0 && unmatched.Count == 0)
            {
                return Success(
                    RuleName,
                    Category,
                    $"Yüklenen belgenin gerçek metin/OCR içeriğinde formdaki tüm bilgiler ({matched.Count}/{total}: {string.Join(", ", matched)}) birebir doğrulandı.",
                    "ExtractedText"
                );
            }

            if (matched.Count == 0 && total > 0)
            {
                return Warning(
                    RuleName,
                    Category,
                    $"Yüklenen belgedeki metin ile form verileri uyuşmuyor ({matched.Count}/{total} eşleşme)! Belgede bulunamayan alanlar: {string.Join(", ", unmatched)}.",
                    "Doğru öğrenciye ve kuruma ait Ek-16 dosyasını yüklediğinizden emin olunuz.",
                    "ExtractedText"
                );
            }

            return Warning(
                RuleName,
                Category,
                $"Belge metninde {matched.Count}/{total} alan eşleşti ({string.Join(", ", matched)}). Belgede tespit edilemeyenler: {string.Join(", ", unmatched)}.",
                "Form bilgileri ile yüklenen belgedeki verilerin tutarlılığını kontrol ediniz.",
                "ExtractedText"
            );
        }

        // PDF ASCII karakterleri ile UTF-8 Türkçe karakterleri (ğ/g, ş/s, ı/i, İ/i, ü/u, ö/o, ç/c) doğru eşleştirir
        private static string NormalizeTurkish(string input)
        {
            if (string.IsNullOrWhiteSpace(input)) return string.Empty;
            var sb = new StringBuilder(input.Length);
            foreach (char ch in input)
            {
                char c = ch switch
                {
                    'Ç' or 'ç' => 'c',
                    'Ğ' or 'ğ' => 'g',
                    'İ' or 'I' or 'ı' => 'i',
                    'Ö' or 'ö' => 'o',
                    'Ş' or 'ş' => 's',
                    'Ü' or 'ü' => 'u',
                    'Â' or 'â' => 'a',
                    _ => char.ToLowerInvariant(ch)
                };
                if (c != '\u0307') // combining dot above temizle
                    sb.Append(c);
            }
            return Regex.Replace(sb.ToString(), @"\s+", " ").Trim();
        }
    }
}
