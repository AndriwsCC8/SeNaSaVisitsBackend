using System.ComponentModel.DataAnnotations;

namespace SeNaSaVisits.Infrastructure.Configuration;

public sealed class SqlServerOptions
{
    public const string SectionName = "SqlServer";

    [Required]
    public string ConnectionString { get; init; } = string.Empty;
}
