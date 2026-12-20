using System;
using System.IO;
using System.IO.Compression;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml.Linq;

namespace StajTakipSistemi.Server.Services
{
    // Soyutlama (Final — DI Sözleşmesi): OcrService dosya okuma detayını bilmez; bu arayüz üzerinden .txt/.docx/.pdf metnini alır.
    public interface IDocumentTextExtractor
    {
        string ExtractText(Stream fileStream, string fileExtension);
    }

    // Kapsülleme + Tek Sorumluluk (SRP): Harici ücretli kütüphane olmadan yerel metin çıkarma işlemlerini tek sınıfta toplar.
    public class DocumentTextExtractor : IDocumentTextExtractor
    {
        public string ExtractText(Stream fileStream, string fileExtension)
        {
            if (fileStream == null || fileStream.Length == 0)
                return string.Empty;

            string ext = fileExtension.ToLowerInvariant();
            try
            {
                if (fileStream.CanSeek)
                    fileStream.Position = 0;

                if (ext == ".txt" || ext == ".csv")
                {
                    using var reader = new StreamReader(fileStream, Encoding.UTF8, leaveOpen: true);
                    return reader.ReadToEnd().Trim();
                }

                if (ext == ".docx")
                    return ReadDocxText(fileStream);

                if (ext == ".pdf")
                    return ReadPdfText(fileStream);

                return string.Empty;
            }
            catch
            {
                return string.Empty;
            }
        }

        // OpenXML Nüansı: .docx aslında bir ZIP arşividir; ZipArchive ile açılıp word/document.xml içindeki <w:t> metin düğümleri XDocument ile okunur.
        private static string ReadDocxText(Stream stream)
        {
            var sb = new StringBuilder();
            using var zip = new ZipArchive(stream, ZipArchiveMode.Read, leaveOpen: true);
            var docEntry = zip.GetEntry("word/document.xml");
            if (docEntry == null) return string.Empty;

            using var xmlStream = docEntry.Open();
            var xml = XDocument.Load(xmlStream);
            foreach (var node in xml.Descendants())
            {
                if (node.Name.LocalName == "t")
                    sb.Append(node.Value).Append(' ');
                else if (node.Name.LocalName == "p")
                    sb.AppendLine();
            }

            return sb.ToString().Trim();
        }

        // PDF Okuma Nüansı: Hem düz '(Metin) Tj' akışlarını hem de Word/Chrome'un ürettiği FlateDecode (zlib) sıkıştırılmış PDF'leri .NET'in yerleşik ZLibStream'i ile yerelde okur; resim PDF'te OcrService devreye girer.
        private static string ReadPdfText(Stream stream)
        {
            using var ms = new MemoryStream();
            stream.CopyTo(ms);
            byte[] bytes = ms.ToArray();
            string raw = Encoding.Latin1.GetString(bytes);

            var sb = new StringBuilder();
            ExtractPdfOperators(raw, sb);

            if (sb.Length == 0)
            {
                int pos = 0;
                while ((pos = raw.IndexOf("stream", pos, StringComparison.Ordinal)) != -1)
                {
                    int start = pos + 6;
                    if (start < bytes.Length && bytes[start] == '\r') start++;
                    if (start < bytes.Length && bytes[start] == '\n') start++;

                    int end = raw.IndexOf("endstream", start, StringComparison.Ordinal);
                    if (end == -1) break;

                    int len = end - start;
                    while (len > 0 && (bytes[start + len - 1] == '\n' || bytes[start + len - 1] == '\r')) len--;

                    if (len > 2)
                    {
                        try
                        {
                            using var comp = new MemoryStream(bytes, start, len);
                            using var z = new ZLibStream(comp, CompressionMode.Decompress);
                            using var sr = new StreamReader(z, Encoding.Latin1);
                            ExtractPdfOperators(sr.ReadToEnd(), sb);
                        }
                        catch { }
                    }
                    pos = end + 9;
                }
            }

            return sb.ToString().Trim();
        }

        private static void ExtractPdfOperators(string content, StringBuilder sb)
        {
            foreach (Match m in Regex.Matches(content, @"\(((?:\\.|[^\\)])*)\)\s*Tj", RegexOptions.Singleline))
            {
                string piece = UnescapePdfString(m.Groups[1].Value);
                if (!string.IsNullOrWhiteSpace(piece))
                    sb.Append(piece).Append(' ');
            }

            foreach (Match arr in Regex.Matches(content, @"\[(.*?)\]\s*TJ", RegexOptions.Singleline))
            {
                foreach (Match part in Regex.Matches(arr.Groups[1].Value, @"\(((?:\\.|[^\\)])*)\)"))
                {
                    sb.Append(UnescapePdfString(part.Groups[1].Value));
                }
                sb.Append(' ');
            }
        }

        private static string UnescapePdfString(string s) =>
            s.Replace(@"\(", "(").Replace(@"\)", ")").Replace(@"\\", "\\");
    }
}
