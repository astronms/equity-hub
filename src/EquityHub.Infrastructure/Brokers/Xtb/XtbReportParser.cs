using System.Globalization;
using System.Text;
using ClosedXML.Excel;
using CsvHelper;
using CsvHelper.Configuration;
using EquityHub.Application;
using EquityHub.Domain;

namespace EquityHub.Infrastructure.Brokers.Xtb;

public sealed class XtbReportParser : IBrokerReportParser
{
    public BrokerReport Parse(Stream input, string fileName, BrokerAccount? account = null, DateTime? asOf = null)
    {
        var result = new ReportBuilder(account, asOf);
        switch (Path.GetExtension(fileName).ToLowerInvariant())
        {
            case ".xlsx":
                using (var book = new XLWorkbook(input))
                {
                    // The open-position summary supplies the account currency for all sheets.
                    var open = book.Worksheets.FirstOrDefault(sheet => ReportBuilder.IsOpen(sheet.Name));
                    if (open is not null) result.Read(open.Name, ExcelRows(open));
                    foreach (var sheet in book.Worksheets)
                        if (sheet != open) result.Read(sheet.Name, ExcelRows(sheet));
                }
                break;
            case ".csv":
                result.Read(Path.GetFileNameWithoutExtension(fileName), CsvRows(input));
                break;
            default:
                throw new NotSupportedException("Obsługiwane formaty: XLSX i CSV.");
        }
        return result.Finish();
    }

    private static IEnumerable<Row> ExcelRows(IXLWorksheet sheet)
    {
        foreach (var row in sheet.RowsUsed())
        {
            var cells = new string[row.LastCellUsed()!.Address.ColumnNumber];
            foreach (var cell in row.CellsUsed())
                cells[cell.Address.ColumnNumber - 1] = cell.DataType == XLDataType.DateTime
                    ? cell.GetDateTime().ToString("yyyy-MM-dd HH:mm:ss.FFFFFFF", CultureInfo.InvariantCulture)
                    : cell.Value.ToString(CultureInfo.InvariantCulture);
            yield return new(row.RowNumber(), cells);
        }
    }

    private static IEnumerable<Row> CsvRows(Stream input)
    {
        using var reader = new StreamReader(input, new UTF8Encoding(false, true), leaveOpen: true);
        using var csv = new CsvParser(reader, new CsvConfiguration(CultureInfo.InvariantCulture)
        {
            DetectDelimiter = true, DetectDelimiterValues = [";", ",", "\t"],
            ExceptionMessagesContainRawData = false
        });
        while (csv.Read())
            yield return new(csv.RawRow, csv.Record!);
    }
}

internal readonly record struct Row(int Number, string[] Cells);
