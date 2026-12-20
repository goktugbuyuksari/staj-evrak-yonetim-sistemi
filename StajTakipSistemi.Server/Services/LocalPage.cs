using System.Diagnostics;
using System.Text;
namespace StajTakipSistemi.Server.Services;

public static class LocalPage
{
    public static async Task<Page?> ReadAsync(byte[] data, string extension)
    {
        if (!OperatingSystem.IsWindows()) return null;
        if (extension is not (".pdf" or ".png" or ".webp" or ".jpg" or ".jpeg")) return null;
        var path = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N") + extension);
        try
        {
            await File.WriteAllBytesAsync(path, data);
            var info = new ProcessStartInfo("powershell")
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                StandardOutputEncoding = Encoding.UTF8,
                ArgumentList = { "-NoProfile", "-ExecutionPolicy", "Bypass", "-File", Path.Combine(AppContext.BaseDirectory, "Read.ps1"), path }
            };
            using var process = Process.Start(info)!;
            var output = process.StandardOutput.ReadToEndAsync();
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(25));
            try { await process.WaitForExitAsync(timeout.Token); }
            catch (OperationCanceledException) { process.Kill(true); return null; }
            string[] lines = (await output).Split('\n', 2);
            if (process.ExitCode != 0 || lines.Length != 2) return null;
            var size = lines[0].Split(' ');
            int w = int.Parse(size[1]), h = int.Parse(size[2]);
            var pixels = await File.ReadAllBytesAsync(path + ".bgra");
            if (pixels.Length != 4L * w * h) return null;
            return new Page(w, h, pixels, lines[1].Trim());
        }
        catch (Exception ex) when (ex is IOException or System.ComponentModel.Win32Exception or FormatException) { return null; }
        finally { File.Delete(path); File.Delete(path + ".bgra"); }
    }
}
