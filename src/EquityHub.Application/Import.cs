using EquityHub.Domain;

namespace EquityHub.Application;

public sealed record ImportFile(string FileName, Stream Content, BrokerAccount? Account = null,
    DateTime? AsOf = null, string? Portfolio = null);

public sealed record ImportResult(string FileName, string Status, int Added, int Duplicates,
    IReadOnlyList<ImportIssue> Issues);

public interface IImportService
{
    IReadOnlyList<ImportResult> Import(IEnumerable<ImportFile> files);
}
