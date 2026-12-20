using System;

namespace StajTakipSistemi.Server.Models.Domain
{
    // Güvenlik denetim tablosu: Başarısız giriş denemelerini, IP bilgisini ve 5. hatada kilidi tetikleyip tetiklemediğini (TriggeredLockout) kaydeder.
    public class FailedLoginLog
    {
        public int Id { get; set; }
        public string UsernameAttempted { get; set; } = string.Empty;
        public string IpAddress { get; set; } = string.Empty;
        public DateTime AttemptTime { get; set; } = DateTime.UtcNow;
        public string Reason { get; set; } = string.Empty;
        public bool TriggeredLockout { get; set; } = false;
    }

    // İşlem geçmişi (Audit Trail): Evrak yükleme, kilit açma, Ek-17 üretimi ve Google Form aktarımı gibi kritik olaylar izlenebilirlik için loglanır.
    public class SystemLog
    {
        public int Id { get; set; }
        public string ActionType { get; set; } = string.Empty;
        public string Username { get; set; } = string.Empty;
        public string Details { get; set; } = string.Empty;
        public DateTime Timestamp { get; set; } = DateTime.UtcNow;
    }
}
