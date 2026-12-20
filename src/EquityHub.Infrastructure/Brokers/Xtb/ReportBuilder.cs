using System.Globalization;
using EquityHub.Application;
using EquityHub.Domain;

namespace EquityHub.Infrastructure.Brokers.Xtb;

internal sealed class ReportBuilder(BrokerAccount? account, DateTime? asOf)
{
    private string? number;
    private string? openNumber;
    private Currency? currency;
    private string? product;
    private DateTime? generated;
    private Currency AccountCurrency => currency ?? account?.Currency ?? Currency.PLN;
    private readonly List<CashOperation> cash = [];
    private readonly List<ClosedPosition> closed = [];
    private readonly List<PositionSnapshot> open = [];
    private readonly List<ImportIssue> issues = [];
    private readonly Dictionary<string, string> assetClasses = new(StringComparer.OrdinalIgnoreCase);
    private bool recognized;

    public BrokerReport Finish()
    {
        if (account is not null)
        {
            if (!account.Broker.Equals("XTB", StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("Podany rachunek nie jest rachunkiem XTB.");
            ReadCurrency(account.Currency);
            // Standard is also the default for callers that only supplied a number and currency.
            if (product is null || account.Product != "Standard") ReadProduct(account.Product);
        }
        product ??= "Standard";
        // XTB can put the parent account on Open Positions for IKE/IKZE.
        // Cash Operations and Closed Positions identify the actual subaccount.
        if (openNumber is not null && (number is null || product == "Standard"))
            ReadNumber(openNumber);
        if (account is not null) ReadNumber(account.Number.Trim());
        if (string.IsNullOrWhiteSpace(number))
            throw new InvalidDataException("Brak numeru rachunku. Podaj rachunek dla tego raportu.");
        if (currency is null && product == "Standard")
            throw new InvalidDataException("Brak waluty rachunku. Podaj rachunek dla tego raportu.");
        if (!recognized) issues.Add(new("XTB", 0, "Nie znaleziono sekcji raportu XTB."));
        var resolved = new BrokerAccount("XTB", number, AccountCurrency, product);
        return new(resolved, asOf ?? generated, cash, closed, open, issues) { AssetClasses = assetClasses };
    }

    private enum Section { Cash, Closed, Open }

    private static string Key(string? text) => string.Concat((text ?? "").Where(char.IsLetterOrDigit)).ToLowerInvariant();

    private static Section? Identify(string name) => Key(name) switch
    {
        var k when k.StartsWith("cashoperations") => Section.Cash,
        var k when k.StartsWith("closedpositions") => Section.Closed,
        var k when k.StartsWith("openpositions") => Section.Open,
        _ => null
    };

    public static bool IsOpen(string source) => Identify(source) == Section.Open;

    private void ReadNumber(string id)
    {
        if (number is not null && number != id)
            throw new InvalidDataException("Niezgodne numery rachunków.");
        number = id;
    }

    private void ReadCurrency(Currency unit)
    {
        if (currency is not null && currency != unit)
            throw new InvalidDataException("Niezgodne waluty rachunku.");
        currency = unit;
    }

    private static string? ProductName(string text)
    {
        if (text.Equals("My Trades", StringComparison.OrdinalIgnoreCase) ||
            text.Equals("Standard", StringComparison.OrdinalIgnoreCase)) return "Standard";
        if (text.Equals("IKE", StringComparison.OrdinalIgnoreCase)) return "IKE";
        if (text.Equals("IKZE", StringComparison.OrdinalIgnoreCase)) return "IKZE";
        return null;
    }

    private void ReadProduct(string? text)
    {
        if (text is null) return;
        var value = ProductName(text) ?? throw new InvalidDataException("Nieobsługiwany produkt XTB.");
        if (product is not null && product != value)
            throw new InvalidDataException("Niezgodne produkty rachunku.");
        product = value;
    }

    private static Currency? ParseCurrency(string code) => code.ToUpperInvariant() switch
    {
        "PLN" => Currency.PLN, "USD" => Currency.USD, "EUR" => Currency.EUR, _ => null
    };

    private bool ReadMetadata(Section? section, Row row, string first)
    {
        var label = Key(first);
        var second = row.Cells.ElementAtOrDefault(1)?.Trim();
        var unlabeled = string.IsNullOrWhiteSpace(row.Cells[0]) && row.Cells.Length == 2;
        if (label is "accountnumber" or "account" || (row.Number == 1 && unlabeled && section is not null))
        {
            if (!string.IsNullOrEmpty(second))
            {
                if (section == Section.Open) openNumber = second;
                else ReadNumber(second);
            }
            return true;
        }
        if (label is "dataasofreportgenerated" or "dateasofreportgenerated" or "asof" ||
            (section == Section.Open && row.Number == 3 && unlabeled))
        {
            if (string.IsNullOrEmpty(second)) return true;
            if (!DateTime.TryParseExact(second, Fields.Formats, CultureInfo.InvariantCulture,
                    DateTimeStyles.None, out var time))
                throw new InvalidDataException("Błędna data wygenerowania raportu.");
            generated = time;
            return true;
        }
        return false;
    }

    private void ReadSummary(string? name, string? code)
    {
        ReadProduct(name);
        if (!string.IsNullOrWhiteSpace(code))
            ReadCurrency(ParseCurrency(code.Trim()) ?? throw new InvalidDataException("Nieobsługiwana waluta rachunku."));
    }

    public void Read(string source, IEnumerable<Row> rows)
    {
        var section = Identify(source);
        Dictionary<string, int>? columns = null;
        Dictionary<string, int>? summary = null;
        foreach (var row in rows)
        {
            var first = row.Cells.FirstOrDefault(x => !string.IsNullOrWhiteSpace(x));
            if (first is null) continue;
            if (columns is null)
            {
                section ??= Identify(first);
                if (ReadMetadata(section, row, first)) continue;
                if (summary is not null)
                {
                    var metrics = new Fields(summary, row.Cells, AccountCurrency);
                    ReadSummary(metrics.Get("product"), metrics.Get("currency"));
                    summary = null;
                    continue;
                }
                if (section == Section.Open && row.Number == 5 && ProductName(first) is { } name)
                {
                    ReadSummary(name, row.Cells.ElementAtOrDefault(3));
                    continue;
                }
                var map = new Dictionary<string, int>();
                for (int i = 0; i < row.Cells.Length; i++)
                {
                    var raw = Key(row.Cells[i]);
                    if (raw is "opentimeutc" or "closetimeutc") map.TryAdd(raw, i);
                    var key = raw switch
                    {
                        "positionid" or "instrumentposition" => "position", "ticker" => "symbol",
                        "opentimeutc" => "opentime", "closetimeutc" => "closetime",
                        "operationid" => "id", "quantity" => "volume",
                        "currentprice" => "marketprice", "value" => "marketvalue",
                        "date" => "time", var other => other
                    };
                    map.TryAdd(key, i);
                }
                if (map.ContainsKey("metric") && map.ContainsKey("product"))
                {
                    summary = map;
                    continue;
                }
                if (!map.ContainsKey("type") && !map.ContainsKey("opentime") && !map.ContainsKey("amount")) continue;
                if (map.ContainsKey("amount") || map.ContainsKey("id")) section ??= Section.Cash;
                else if (map.ContainsKey("closetime") || map.ContainsKey("closeprice")) section ??= Section.Closed;
                else if (map.ContainsKey("opentime")) section ??= Section.Open;
                if (section is null) continue;
                recognized = true;
                string[] required = section switch
                {
                    Section.Cash => ["id", "type", "time", "amount"],
                    Section.Closed => ["position", "symbol", "type", "volume", "opentime", "openprice", "closetime", "closeprice"],
                    _ => ["position", "symbol", "type", "volume", "opentime", "openprice"]
                };
                var missing = required.Where(k => !map.ContainsKey(k)).ToArray();
                if (missing.Length > 0)
                {
                    issues.Add(new(source, row.Number, "Brak kolumn: " + string.Join(", ", missing)));
                    return;
                }
                columns = map;
                continue;
            }
            if (Key(first) is "total" or "sum" or "suma") continue;
            var fields = new Fields(columns, row.Cells, AccountCurrency);
            if (fields.Get("symbol") is { } ticker && fields.Get("category") is { } category)
                assetClasses[ticker] = category;
            ReadProduct(fields.Get("product"));
            if (section == Section.Closed && Key(first) == "profitloss" && fields.Get("position") is null) continue;
            // Grouped exports put instrument subtotals above the individual lots.
            if (section == Section.Open && fields.Get("category") is not null &&
                fields.Get("type") is null && fields.Get("opentime") is null) continue;
            try
            {
                Add(section!.Value, fields, source, row.Number);
            }
            catch (FormatException error)
            {
                issues.Add(new(source, row.Number, error.Message));
            }
        }
        if (section is not null && columns is null)
        {
            recognized = true;
            issues.Add(new(source, 0, "Brak nagłówka sekcji."));
        }
    }

    private void Add(Section section, Fields fields, string source, int row)
    {
        var type = fields.Required("type");
        if (section == Section.Cash)
        {
            var kind = Key(type) switch
            {
                "deposit" => CashKind.Deposit,
                "withdrawal" or "withdraw" => CashKind.Withdrawal,
                "dividend" or "dividends" => CashKind.Dividend,
                "withholdingtax" or "dividendtax" => CashKind.WithholdingTax,
                "interest" or "freefundsinterest" => CashKind.Interest,
                "interesttax" or "freefundsinteresttax" => CashKind.InterestTax,
                "commission" or "commissions" => CashKind.Commission,
                "currencyconversion" or "currencyexchange" => CashKind.CurrencyConversion,
                "transfer" or "internaltransfer" or "ikedeposit" or "ikzedeposit" => CashKind.InternalTransfer,
                "stockpurchase" or "stocksale" or "stocksbuy" or "stockssell" or "closedposition" => CashKind.TradeSettlement,
                "fee" or "custodyfee" => CashKind.Fee,
                _ => CashKind.Other
            };
            cash.Add(new(fields.Required("id"), fields.Time("time"), kind, fields.Amount("amount"),
                fields.Get("symbol"), type, fields.Get("comment") ?? "", fields.Get("position")));
            if (kind == CashKind.Other) issues.Add(new(source, row, "Nieznany typ operacji: " + type, false));
            return;
        }

        var side = Key(type) switch
        {
            "buy" => Side.Buy, "sell" => Side.Sell,
            _ => throw new FormatException("Nieznana strona transakcji.")
        };
        var opening = new Trade(fields.Required("position"), fields.Required("symbol"), side,
            fields.Number("volume"), fields.Time("opentime"), fields.Number("openprice"));
        if (opening.Quantity <= 0) throw new FormatException("Wolumen musi być dodatni.");
        var profit = fields.OptionalAmount("grossprofit");
        if (section == Section.Open)
        {
            open.Add(new(opening, fields.Get("marketprice") is null ? null : fields.Number("marketprice"),
                profit, fields.OptionalAmount("marketvalue")));
            return;
        }
        var closing = opening with { Side = side == Side.Buy ? Side.Sell : Side.Buy,
            Time = fields.Time("closetime"), Price = fields.Number("closeprice") };
        if (closing.Time < opening.Time) throw new FormatException("Zamknięcie przed otwarciem.");
        closed.Add(new(opening, closing, profit, fields.OptionalAmount("commission")));
    }

    private readonly struct Fields(Dictionary<string, int> columns, string[] cells, Currency currency)
    {
        public string? Get(string name) => columns.TryGetValue(name, out int i) && i < cells.Length
            && !string.IsNullOrWhiteSpace(cells[i]) ? cells[i].Trim() : null;
        public string Required(string name) => Get(name) ?? throw new FormatException("Brak wartości: " + name);

        public decimal Number(string name)
        {
            var text = Required(name).Replace(" ", "").Replace("\u00a0", "").Replace(',', '.');
            return decimal.TryParse(text, NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint | NumberStyles.AllowExponent,
                CultureInfo.InvariantCulture, out var value) ? value : throw new FormatException("Błędna liczba: " + name);
        }

        public Money Amount(string name)
        {
            var unit = Get("currency") is { } code
                ? ParseCurrency(code) ?? throw new FormatException("Nieobsługiwana waluta.")
                : currency;
            return new(Number(name), unit);
        }
        public Money? OptionalAmount(string name) => Get(name) is null ? null : Amount(name);

        public static readonly string[] Formats = ["yyyy-MM-dd HH:mm:ss.FFFFFFF", "yyyy-MM-dd HH:mm:ss", "yyyy-MM-dd HH:mm", "yyyy-MM-dd",
            "dd.MM.yyyy HH:mm:ss", "dd.MM.yyyy HH:mm", "dd.MM.yyyy", "MM/dd/yyyy HH:mm:ss", "MM/dd/yyyy",
            "yyyy.MM.dd HH:mm:ss", "yyyy-MM-ddTHH:mm:ss"];
        public DateTime Time(string name)
        {
            if (!DateTime.TryParseExact(Required(name), Formats, CultureInfo.InvariantCulture, DateTimeStyles.None, out var time))
                throw new FormatException("Błędna data: " + name);
            return columns.ContainsKey(name + "utc") ? DateTime.SpecifyKind(time, DateTimeKind.Utc) : time;
        }
    }
}
