using EquityHub.Domain;

namespace EquityHub.Application;

public interface IBrokerReportParser
{
    BrokerReport Parse(Stream input, string fileName, BrokerAccount? account = null, DateTime? asOf = null);
}

public sealed record ImportIssue(string Source, int Row, string Message, bool IsError = true);

public sealed record BrokerReport(BrokerAccount Account, DateTime? AsOf,
    IReadOnlyList<CashOperation> CashOperations, IReadOnlyList<ClosedPosition> ClosedPositions,
    IReadOnlyList<PositionSnapshot> OpenPositions, IReadOnlyList<ImportIssue> Issues)
{
    public IReadOnlyDictionary<string, string> AssetClasses { get; init; } = new Dictionary<string, string>();
    public bool IsValid => !Issues.Any(issue => issue.IsError);
}
