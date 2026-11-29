using System;

namespace Bente24.Shared.Models
{
    public class AuditEntry
    {
        public DateTime TimestampUtc { get; set; }
        public string User { get; set; }
        public string Action { get; set; }
        public string Target { get; set; }
        public string Details { get; set; }
    }
}
