using System;
using System.IO;
using System.IO.Compression;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml.Linq;

namespace StajTakipSistemi.Server.Services
{
    public interface IDocumentTextExtractor
    {
        string ExtractText(Stream fileStream, string fileExtension);
    }

    // Yüklenen txt, docx ve pdf dosyalarından metin okuyan yardımcı servis
    public class DocumentTextExtractor : IDocumentTextExtractor
    {
        public string ExtractText(Stream fileStream, string fileExtension)
        {
            if (fileStream == null || fileStream.Length == 0)
                return string.Empty;

            string ext = fileExtension.ToLowerInvariant();
            try
            {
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

        // Word (.docx) dosyası bir ZIP arşividir; içindeki word/document.xml dosyasından yazıları okuruz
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

        // PDF içindeki (Metin) Tj bloklarını Regex ile okur
        private static string ReadPdfText(Stream stream)
        {
            var sb = new StringBuilder();
            using var reader = new StreamReader(stream, Encoding.Latin1, leaveOpen: true);
            string raw = reader.ReadToEnd();

            foreach (Match m in Regex.Matches(raw, @"\((.*?)\)\s*Tj", RegexOptions.Singleline))
            {
                string piece = m.Groups[1].Value.Replace(@"\(", "(").Replace(@"\)", ")");
                if (!string.IsNullOrWhiteSpace(piece))
                    sb.Append(piece).Append(' ');
            }

            return sb.ToString().Trim();
        }
    }
}
