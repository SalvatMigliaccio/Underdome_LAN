using System.ComponentModel.DataAnnotations;

namespace Underdome.Server.Hosting;

/// <summary>Sezione <c>Service</c>: nome del servizio di Windows e della sorgente dell'Event Log.</summary>
// Req: SV-01, NF-09
public sealed class ServiceOptions
{
    public const string SectionName = "Service";

    [Required(AllowEmptyStrings = false)]
    public string Name { get; set; } = string.Empty;
}
