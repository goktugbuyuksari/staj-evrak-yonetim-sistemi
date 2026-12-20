namespace StajTakipSistemi.Server.Services;

public interface ISignatureAnalyzer
{
    void Analyze(Page page, OcrSignatureAnalysis result);
}

public record Page(int Width, int Height, byte[] Pixels, string Text)
{
    // Koordinatlar sayfa genişliği ve yüksekliğinin yüzdesidir.
    public bool HasStroke(double left, double top, double right, double bottom, bool blue = false)
    {
        int x0 = (int)(Width * left / 100), x1 = (int)(Width * right / 100);
        int y0 = (int)(Height * top / 100), y1 = (int)(Height * bottom / 100);
        int w = x1 - x0, h = y1 - y0;
        var ink = new bool[h, w];
        for (int y = 0; y < h; y++)
            for (int x = 0; x < w; x++)
            {
                int i = 4 * ((y + y0) * Width + x + x0);
                int b = Pixels[i], g = Pixels[i + 1], r = Pixels[i + 2];
                ink[y, x] = Pixels[i + 3] > 150 && (blue ? b - r > 45 && b - g > 25 : r < 110 && g < 110 && b < 145);
            }
        // Tek tek harfleri ve ince yatay çizgileri ele.
        var queue = new Queue<(int x, int y)>();
        for (int y = 0; y < h; y++)
            for (int x = 0; x < w; x++)
            {
                if (!ink[y, x]) continue;
                int minX = x, maxX = x, minY = y, maxY = y;
                queue.Enqueue((x, y));
                ink[y, x] = false;
                while (queue.TryDequeue(out var point))
                {
                    minX = Math.Min(minX, point.x); maxX = Math.Max(maxX, point.x);
                    minY = Math.Min(minY, point.y); maxY = Math.Max(maxY, point.y);
                    for (int j = Math.Max(0, point.y - 1); j <= Math.Min(h - 1, point.y + 1); j++)
                        for (int i = Math.Max(0, point.x - 1); i <= Math.Min(w - 1, point.x + 1); i++)
                            if (ink[j, i]) { ink[j, i] = false; queue.Enqueue((i, j)); }
                }
                if (maxX - minX > Width * .045 && maxY - minY > Height * .009) return true;
            }
        return false;
    }

    public bool HasStamp(double left, double top, double right, double bottom)
    {
        int count = 0;
        var columns = new HashSet<int>();
        var rows = new HashSet<int>();
        for (int y = (int)(Height * top / 100); y < Height * bottom / 100; y++)
            for (int x = (int)(Width * left / 100); x < Width * right / 100; x++)
            {
                int i = 4 * (y * Width + x);
                if (Pixels[i] - Pixels[i + 2] < 45 || Pixels[i] - Pixels[i + 1] < 25) continue;
                count++; columns.Add(x); rows.Add(y);
            }
        return count > Width * Height * .00035 && columns.Count > Width * .10 && rows.Count > Height * .03;
    }
}

public sealed class SignatureAnalyzer : ISignatureAnalyzer
{
    public void Analyze(Page page, OcrSignatureAnalysis result)
    {
        string text = page.Text.ToLower(new System.Globalization.CultureInfo("tr-TR"))
            .Replace('ı', 'i').Replace('ş', 's').Replace('ü', 'u').Replace('ö', 'o').Replace('ğ', 'g');
        bool signature, stamp;
        result.EmployerStampOrSignatureDetected = false;
        if (text.Contains("isletme kase ve imza") && text.Contains("universite onayi"))
        {
            signature = page.HasStroke(37, 59, 63, 65);
            stamp = page.HasStamp(37, 59, 63, 65.5);
            result.StudentSignatureDetected |= page.HasStroke(7, 59, 33, 65);
            result.UniversityApprovalDetected = page.HasStroke(67, 59, 93, 65);
        }
        else if (text.Contains("isveren onay") && text.Contains("danisman onay") && text.Contains("kisit 6.4"))
        {
            signature = page.HasStroke(66, 67, 94, 74.8, true) || page.HasStroke(66, 67, 94, 74.8);
            stamp = page.HasStamp(66, 75, 94, 84.8);
            result.StudentSignatureDetected |= page.HasStroke(7, 67, 34, 84, true) || page.HasStroke(7, 67, 34, 84);
            result.AdvisorSignatureDetected |= page.HasStroke(36, 67, 63, 84, true) || page.HasStroke(36, 67, 63, 84);
        }
        else if (text.Contains("zorunlu staj basvuru ve kabul formu") &&
                text.Contains("onay ve imza alanlari"))
        {
            result.RequiresReview = true;
            result.Summary = text.Contains("kurum kasesi") && text.Contains("yetkili imza")
                ? "Kaşe ve imza beyanı var. El yazısı imza doğrulanamadı. Manuel kontrol gerekli."
                : "İşveren onayı doğrulanamadı. Manuel kontrol gerekli.";
            return;
        }
        else
        {
            result.RequiresReview = true;
            result.Summary = "İmza ve kaşe görsel olarak doğrulanamadı. Manuel kontrol gerekli.";
            return;
        }
        result.AnalyzedVisually = true;
        result.EmployerSignatureMissing |= !signature;
        result.EmployerStampMissing |= !stamp;
        result.EmployerStampOrSignatureDetected = !result.EmployerSignatureMissing && !result.EmployerStampMissing;
        var messages = new List<string>();
        if (result.EmployerSignatureMissing) messages.Add("İşveren imzası tespit edilemedi.");
        if (result.EmployerStampMissing) messages.Add("Kurum kaşesi tespit edilemedi.");
        if (result.StudentSignatureDetected) messages.Add("Öğrenci onayı boş olmalı.");
        if (result.AdvisorSignatureDetected) messages.Add("Danışman onayı boş olmalı.");
        if (result.UniversityApprovalDetected) messages.Add("Üniversite onayı dolu görünüyor.");
        result.Summary = messages.Count == 0 ? "İşveren imzası ve kaşe izleri bulundu." : string.Join(" ", messages);
    }
}
