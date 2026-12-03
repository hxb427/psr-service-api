using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Options;
using MySqlConnector;

namespace PSR.Service.Api.MachineTests;

/// <summary>Reads the legacy <c>passtestdata</c> table straight from the Hostinger MySQL over a
/// read-only login (EC2 reaches it directly — no PHP bridge). The ONLY thing that holds that
/// connection string. Results are cached (the table changes slowly); failures degrade to null so
/// inward/service entry still work when the source is down.</summary>
public class PasstestRepository(
    IOptions<PasstestOptions> options, IMemoryCache cache, ILogger<PasstestRepository> log)
{
    private readonly PasstestOptions _opt = options.Value;

    // Every serial-bearing column (matches the old app's lookup set).
    private static readonly string[] SerialColumns =
    {
        "m_ser_no", "m_mb_no", "m_sb_no", "m_pump_no", "m_232_no", "m_dpst_no",
        "bp_no", "stirrer_no", "printer_no", "rfid_no", "gsm_no", "solarch_no",
        "adapter_no", "battery_no", "display_no", "keypad_no", "solarpanel_no",
    };

    // Component column → human label.
    private static readonly (string Field, string Label)[] ComponentMap =
    {
        ("m_mb_no", "Mainboard"), ("m_sb_no", "Sensor board"), ("m_pump_no", "Pump"),
        ("m_232_no", "RS232"), ("m_dpst_no", "DPST"), ("bp_no", "BP"), ("stirrer_no", "Stirrer"),
        ("printer_no", "Printer"), ("rfid_no", "RFID"), ("gsm_no", "GSM"), ("solarch_no", "Solar charger"),
        ("adapter_no", "Adapter"), ("battery_no", "Battery"), ("display_no", "Display"),
        ("keypad_no", "Keypad"), ("solarpanel_no", "Solar panel"),
    };

    public bool Configured => !string.IsNullOrWhiteSpace(_opt.ConnectionString);

    /// <summary>The most recent record for a serial, or null. Callers that only want one answer — the
    /// dashboard's warranty check, the global-search serial panel — use this; inward autofill asks for
    /// every match instead, because picking the wrong one there fills a form with another unit's
    /// details.
    ///
    /// The warranty term is the dealer's, found by matching the row's Customer through
    /// <paramref name="dealers"/>. The row's own Warranty column is no longer read for the verdict.</summary>
    public async Task<MachineTestDto?> FindBySerialAsync(string serial, DealerWarrantyMatcher dealers, CancellationToken ct)
        => (await FindMatchesBySerialAsync(serial, dealers, 1, ct)).FirstOrDefault();

    /// <summary>Every passtestdata row carrying this serial in any of its serial columns, newest
    /// invoice first.
    ///
    /// More than one is normal rather than exceptional: a unit that came back through the factory is
    /// tested again and gets a second row, and a component serial is reused across the machines it
    /// was fitted to. The old lookup took whichever row the server happened to return first, so an
    /// inward form could be autofilled from a five-year-old test of the same unit.</summary>
    public async Task<List<MachineTestDto>> FindMatchesBySerialAsync(
        string serial, DealerWarrantyMatcher dealers, int limit, CancellationToken ct)
    {
        var sn = serial.Trim();
        if (sn.Length == 0 || !Configured) return [];

        // The cache is keyed by serial AND row cap: a one-row hit must not answer a request for all
        // of them. Both keys hold the same rows for the same serial, so the extra entry is cheap.
        var take = Math.Clamp(limit, 1, 50);
        var cacheKey = $"passtest:sn:{take}:{sn.ToLowerInvariant()}";
        if (!cache.TryGetValue(cacheKey, out List<Dictionary<string, string>>? rows) || rows is null)
        {
            rows = await FetchRowsAsync(sn, take, ct);
            if (rows is not null) cache.Set(cacheKey, rows, TimeSpan.FromMinutes(_opt.SerialCacheMinutes));
        }
        return rows is null ? [] : rows.Select(r => Map(r, dealers)).ToList();
    }

    /// <summary>How many serials one batch query names. Each one appears once per serial column, so
    /// this bounds the statement at a few thousand placeholders rather than letting a long register
    /// build one MySQL has to parse for longer than it takes to scan the table.</summary>
    private const int BatchSize = 150;

    /// <summary>The newest record for each of many serials: what <see cref="FindBySerialAsync"/>
    /// answers for one, for a whole list at once.
    ///
    /// For the call register, which needs a warranty verdict for every call nobody has visited yet. One
    /// lookup per call would be a full scan of an unindexed table per row, so the serials go in batches,
    /// and each batch is one scan. The answers land in the same cache entries the one-serial lookup
    /// uses, holding the same rows, so either path warms the other.
    ///
    /// <see cref="SerialBatch.Found"/> holds every serial that was answered, with null for "no factory
    /// record". A serial missing from it was not answered at all, which is what
    /// <see cref="SerialBatch.SourceDown"/> is there to say.</summary>
    public async Task<SerialBatch> FindLatestBySerialsAsync(
        IEnumerable<string> serials, DealerWarrantyMatcher dealers, CancellationToken ct)
    {
        var found = new Dictionary<string, MachineTestDto?>(StringComparer.OrdinalIgnoreCase);
        var wanted = serials.Select(s => s.Trim()).Where(s => s.Length > 0)
            .Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        if (wanted.Count == 0) return new SerialBatch(found, false);
        if (!Configured) return new SerialBatch(found, true);

        var misses = new List<string>();
        foreach (var sn in wanted)
        {
            if (cache.TryGetValue($"passtest:sn:1:{sn.ToLowerInvariant()}", out List<Dictionary<string, string>>? hit)
                && hit is not null)
                found[sn] = hit.Count == 0 ? null : Map(hit[0], dealers);
            else misses.Add(sn);
        }

        var down = false;
        foreach (var batch in misses.Chunk(BatchSize))
        {
            var rows = await FetchLatestRowsAsync(batch, ct);
            if (rows is null) { down = true; continue; }
            foreach (var sn in batch)
            {
                var row = rows.GetValueOrDefault(sn);
                cache.Set($"passtest:sn:1:{sn.ToLowerInvariant()}",
                    row is null ? new List<Dictionary<string, string>>() : [row],
                    TimeSpan.FromMinutes(_opt.SerialCacheMinutes));
                found[sn] = row is null ? null : Map(row, dealers);
            }
        }
        return new SerialBatch(found, down);
    }

    /// <summary>The newest row for each serial in <paramref name="batch"/>, keyed by that serial.
    /// Matched across the same columns, and ordered by the same text column, as
    /// <see cref="FetchRowsAsync"/>, so a serial reads the same here as it does when looked up alone.
    /// Null when the query failed.</summary>
    private async Task<Dictionary<string, Dictionary<string, string>>?> FetchLatestRowsAsync(
        IReadOnlyList<string> batch, CancellationToken ct)
    {
        try
        {
            await using var conn = await OpenAsync(ct);
            await using var cmd = conn.CreateCommand();
            // A batch is one scan for many serials, so it is allowed longer than one lookup: three
            // times the per-serial budget, which is still short of anyone giving up on the page.
            cmd.CommandTimeout = _opt.CommandTimeoutSeconds * 3;
            var names = new List<string>();
            for (var i = 0; i < batch.Count; i++)
            {
                names.Add($"@s{i}");
                cmd.Parameters.AddWithValue($"@s{i}", batch[i]);
            }
            var list = string.Join(",", names);
            var where = string.Join(" OR ", SerialColumns.Select(c => $"TRIM(`{c}`) IN ({list})"));
            cmd.CommandText = $"SELECT * FROM passtestdata WHERE {where} ORDER BY InvDate DESC";

            var wanted = new HashSet<string>(batch, StringComparer.OrdinalIgnoreCase);
            var latest = new Dictionary<string, Dictionary<string, string>>(StringComparer.OrdinalIgnoreCase);
            await using var reader = await cmd.ExecuteReaderAsync(ct);
            while (await reader.ReadAsync(ct))
            {
                var row = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                foreach (var cell in ReadCells(reader)) row[cell.Key] = cell.Value;

                // One row can carry several of the serials asked for (a machine and a board fitted to
                // it), so it is offered to each. The first row a serial sees is its newest, because
                // the statement is ordered; later ones are older tests of the same unit.
                foreach (var column in SerialColumns)
                {
                    if (!row.TryGetValue(column, out var v)) continue;
                    var sn = v.Trim();
                    if (sn.Length == 0 || !wanted.Contains(sn) || latest.ContainsKey(sn)) continue;
                    latest[sn] = new Dictionary<string, string>(row, StringComparer.OrdinalIgnoreCase)
                    {
                        ["__matchedField"] = column,
                    };
                }
            }
            return latest;
        }
        catch (Exception ex)
        {
            log.LogWarning(ex, "Passtest batch serial query failed for {Count} serials", batch.Count);
            return null;
        }
    }

    public async Task<List<string>> CustomersAsync(CancellationToken ct)
    {
        if (!Configured) return [];
        if (cache.TryGetValue("passtest:customers", out List<string>? cached) && cached is not null)
            return cached;

        try
        {
            await using var conn = await OpenAsync(ct);
            await using var cmd = conn.CreateCommand();
            cmd.CommandTimeout = _opt.CommandTimeoutSeconds;
            cmd.CommandText =
                "SELECT DISTINCT Customer FROM passtestdata " +
                "WHERE Customer IS NOT NULL AND TRIM(Customer) <> '' ORDER BY Customer";
            var list = new List<string>();
            await using var reader = await cmd.ExecuteReaderAsync(ct);
            while (await reader.ReadAsync(ct))
                if (!reader.IsDBNull(0)) list.Add(reader.GetString(0));

            cache.Set("passtest:customers", list, TimeSpan.FromMinutes(_opt.CustomersCacheMinutes));
            return list;
        }
        catch (Exception ex)
        {
            log.LogWarning(ex, "Passtest customers query failed");
            return [];
        }
    }

    /// <summary>The legacy <c>dealer_warranty</c> master — the curated dealer list, and the only
    /// legacy source that carries warranty months. Uncached (the import button must see live data).
    /// Returns null when the table is unreachable (e.g. the read-only login was never granted
    /// SELECT on it) so the caller can say so instead of reporting "no dealers found".</summary>
    public async Task<List<LegacyDealerRow>?> ScanLegacyDealersAsync(CancellationToken ct)
    {
        if (!Configured) return null;
        try
        {
            await using var conn = await OpenAsync(ct);
            await using var cmd = conn.CreateCommand();
            cmd.CommandTimeout = _opt.ScanTimeoutSeconds;
            cmd.CommandText =
                "SELECT Dealer, Warranty, Remarks FROM dealer_warranty " +
                "WHERE Dealer IS NOT NULL AND TRIM(Dealer) <> '' ORDER BY Dealer";

            var rows = new List<LegacyDealerRow>();
            await using var reader = await cmd.ExecuteReaderAsync(ct);
            while (await reader.ReadAsync(ct))
            {
                var name = reader.GetString(0).Trim();
                if (name.Length == 0) continue;
                int? months = reader.IsDBNull(1) ? null
                    : int.TryParse(reader.GetValue(1)?.ToString(), out var m) ? m : null;
                var remarks = reader.IsDBNull(2) ? null : reader.GetString(2).Trim();
                rows.Add(new LegacyDealerRow(name, months, remarks?.Length > 0 ? remarks : null));
            }
            return rows;
        }
        catch (Exception ex)
        {
            log.LogWarning(ex, "Legacy dealer_warranty scan failed");
            return null;
        }
    }

    /// <summary>Distinct customer names off passtestdata with their machine counts, bypassing the
    /// 60-minute cache used by <see cref="CustomersAsync"/> — the import button must not show
    /// hour-stale names. Grouping costs the same as DISTINCT and the count tells the admin which
    /// names are dealers and which are one-off direct customers. Null on failure.</summary>
    public async Task<List<LegacyCustomerRow>?> ScanCustomersAsync(CancellationToken ct)
    {
        if (!Configured) return null;
        try
        {
            await using var conn = await OpenAsync(ct);
            await using var cmd = conn.CreateCommand();
            cmd.CommandTimeout = _opt.ScanTimeoutSeconds;
            // Address1 + Address2 off the customer's most recent invoice — rows with a blank address
            // sort last so an old row with an address beats a new row without one. GROUP_CONCAT is
            // capped at 1024 bytes but only the first element is read, so the cap can't corrupt it.
            cmd.CommandText =
                "SELECT TRIM(Customer) AS name, COUNT(*) AS machines, " +
                "SUBSTRING_INDEX(GROUP_CONCAT(" +
                "  CONCAT_WS(', ', NULLIF(TRIM(Address1), ''), NULLIF(TRIM(Address2), '')) " +
                "  ORDER BY (CONCAT_WS('', TRIM(Address1), TRIM(Address2)) <> '') DESC, InvDate DESC " +
                "  SEPARATOR '~|~'), '~|~', 1) AS addr, " +
                "SUBSTRING_INDEX(GROUP_CONCAT(" +
                "  IFNULL(TRIM(Warranty), '') " +
                "  ORDER BY (TRIM(IFNULL(Warranty, '')) <> '') DESC, InvDate DESC " +
                "  SEPARATOR '~|~'), '~|~', 1) AS warr " +
                "FROM passtestdata " +
                "WHERE Customer IS NOT NULL AND TRIM(Customer) <> '' " +
                "GROUP BY TRIM(Customer) ORDER BY machines DESC";

            var list = new List<LegacyCustomerRow>();
            await using var reader = await cmd.ExecuteReaderAsync(ct);
            while (await reader.ReadAsync(ct))
            {
                if (reader.IsDBNull(0)) continue;
                var addr = reader.IsDBNull(2) ? null : reader.GetString(2).Trim();
                var warr = reader.IsDBNull(3) ? null : reader.GetString(3).Trim();
                list.Add(new LegacyCustomerRow(
                    reader.GetString(0), reader.GetInt32(1),
                    addr?.Length > 0 ? addr : null, warr?.Length > 0 ? warr : null));
            }
            return list;
        }
        catch (Exception ex)
        {
            log.LogWarning(ex, "Passtest customer scan failed");
            return null;
        }
    }

    /// <summary>Rows whose serial, customer or model contains <paramref name="term"/>, newest invoice
    /// first. Backs the SN Info page, so it returns whole rows in column order — a partial match can
    /// land on any of the eighteen serial columns and the point of the page is to show which.
    /// Uncached: a search is expected to reflect the server as it is now. Null on failure.</summary>
    public async Task<List<MachineRawRow>?> SearchAsync(string term, int limit, CancellationToken ct)
    {
        var q = term.Trim();
        if (q.Length == 0 || !Configured) return null;

        try
        {
            await using var conn = await OpenAsync(ct);
            await using var cmd = conn.CreateCommand();
            cmd.CommandTimeout = _opt.ScanTimeoutSeconds;

            // Column list is a fixed allowlist; only the term is user input, and it is parameterised.
            var cols = SerialColumns.Concat(["Customer", "m_model"]);
            var where = string.Join(" OR ", cols.Select(c => $"`{c}` LIKE @q"));
            cmd.CommandText = $"SELECT * FROM passtestdata WHERE {where} ORDER BY InvDate DESC LIMIT {limit}";
            cmd.Parameters.AddWithValue("@q", $"%{Escape(q)}%");

            var rows = new List<MachineRawRow>();
            await using var reader = await cmd.ExecuteReaderAsync(ct);
            while (await reader.ReadAsync(ct)) rows.Add(new MachineRawRow(ReadCells(reader)));
            return rows;
        }
        catch (Exception ex)
        {
            log.LogWarning(ex, "Passtest search failed for {Term}", q);
            return null;
        }
    }

    /// <summary>LIKE wildcards typed into the search box are literal characters, not operators — a
    /// bare "%" would otherwise match every row in the table.</summary>
    private static string Escape(string s) =>
        s.Replace("\\", "\\\\").Replace("%", "\\%").Replace("_", "\\_");

    /// <summary>Every column of the current row, in column order. Dates go in ISO rather than the
    /// host's culture: a DATE stringified as "01/02/2024" is unreadable — 1 Feb or 2 Jan depending
    /// on where the container happens to run.</summary>
    private static List<KeyValuePair<string, string>> ReadCells(System.Data.Common.DbDataReader reader)
    {
        var cells = new List<KeyValuePair<string, string>>(reader.FieldCount);
        for (var i = 0; i < reader.FieldCount; i++)
        {
            var value = reader.IsDBNull(i) ? "" : reader.GetValue(i) switch
            {
                DateTime dt => dt.ToString("yyyy-MM-dd"),
                var v => v?.ToString() ?? "",
            };
            cells.Add(new KeyValuePair<string, string>(reader.GetName(i), value));
        }
        return cells;
    }

    /// <summary>Rows whose serial columns hold <paramref name="sn"/> exactly, newest invoice first.
    /// Null (not an empty list) when the query itself failed, so the caller can tell "source down"
    /// apart from "no such serial".</summary>
    private async Task<List<Dictionary<string, string>>?> FetchRowsAsync(string sn, int limit, CancellationToken ct)
    {
        try
        {
            await using var conn = await OpenAsync(ct);
            await using var cmd = conn.CreateCommand();
            cmd.CommandTimeout = _opt.CommandTimeoutSeconds;
            // One query: OR across every serial column (case-insensitive exact — MySQL collation is CI).
            // Ordered so the newest test of a re-worked unit is the one a single-row caller sees.
            var where = string.Join(" OR ", SerialColumns.Select(c => $"TRIM(`{c}`) = @sn"));
            cmd.CommandText = $"SELECT * FROM passtestdata WHERE {where} ORDER BY InvDate DESC LIMIT {limit}";
            cmd.Parameters.AddWithValue("@sn", sn);

            var rows = new List<Dictionary<string, string>>();
            await using var reader = await cmd.ExecuteReaderAsync(ct);
            while (await reader.ReadAsync(ct))
            {
                var row = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                foreach (var cell in ReadCells(reader)) row[cell.Key] = cell.Value;

                row["__matchedField"] = SerialColumns.FirstOrDefault(c =>
                    row.TryGetValue(c, out var v) && string.Equals(v.Trim(), sn, StringComparison.OrdinalIgnoreCase)) ?? "";
                rows.Add(row);
            }
            return rows;
        }
        catch (Exception ex)
        {
            log.LogWarning(ex, "Passtest by-serial query failed for {Serial}", sn);
            return null;
        }
    }

    private async Task<MySqlConnection> OpenAsync(CancellationToken ct)
    {
        var conn = new MySqlConnection(_opt.ConnectionString);
        await conn.OpenAsync(ct);
        return conn;
    }

    private static MachineTestDto Map(Dictionary<string, string> row, DealerWarrantyMatcher dealers)
    {
        string? Get(string k) => row.TryGetValue(k, out var v) && v.Trim().Length > 0 ? v.Trim() : null;

        var invDate = ParseLegacyDate(Get("InvDate"));
        var matched = Get("__matchedField");

        var components = ComponentMap
            .Select(c => (c.Field, c.Label, Serial: Get(c.Field)))
            .Where(x => x.Serial is not null)
            .Select(x => new MachineComponentDto(x.Field, x.Label, x.Serial!))
            .ToList();

        var addr = string.Join(", ", new[] { Get("Address1"), Get("Address2") }.Where(s => s is not null));

        // The term is the dealer's: the record's customer is matched to the dealer master. No match, or
        // more than one, leaves the verdict UNKNOWN for the operator to settle by picking a dealer.
        var dealer = dealers.Resolve(Get("Customer"));
        var months = dealer.Months;
        var source = months is null ? null
            : dealer.Kind == DealerMatchKind.Selected ? "selected" : "dealer";
        var (status, expiry) = WarrantyVerdict.Compute(invDate, months);

        return new MachineTestDto(
            Get("m_model"), Get("m_ser_no"),
            matched, matched is null ? null : ComponentMap.FirstOrDefault(c => c.Field == matched).Label ?? "Machine",
            invDate, Get("Customer"), addr.Length > 0 ? addr : null,
            status, expiry, months, source, components,
            dealer.Dealer?.Id, dealer.Dealer?.Name, dealer.Kind, dealer.Candidates);
    }

    /// <summary>Warranty months out of the legacy free-text <c>Warranty</c> column. It is a VARCHAR
    /// filled in by hand, so it holds "24", "12 months" and "15/r" alike — the "/r" suffix marks a
    /// replacement unit and the months are the part before the slash. Mirrors the old app's parse.
    /// No longer feeds the warranty verdict (that is the dealer's term now); it only suggests a term
    /// for a name the dealer import has not seen in dealer_warranty.</summary>
    public static int? ParseWarrantyMonths(string? raw)
    {
        var s = raw?.Trim();
        if (string.IsNullOrEmpty(s)) return null;

        if (s.Contains('/'))
            return int.TryParse(s.Split('/')[0].Trim(), out var slashed) && slashed > 0 ? slashed : null;

        var digits = System.Text.RegularExpressions.Regex.Match(s, @"\d+");
        return digits.Success && int.TryParse(digits.Value, out var n) && n > 0 ? n : null;
    }

    /// <summary>Invoice (purchase) date. A real DATE column arrives ISO from FetchRowAsync, but the
    /// field has held free text too, so read it the way the old app did: four leading digits mean
    /// y-m-d, anything else is the Indian d-m-y it was typed in. Deliberately not DateTime.TryParse —
    /// that reads "01/02/2024" as 2 January under the invariant culture, and this data means
    /// 1 February. Guessing the wrong way round moves a warranty verdict by months.</summary>
    public static DateTime? ParseLegacyDate(string? raw)
    {
        var s = raw?.Trim();
        if (string.IsNullOrEmpty(s)) return null;

        var parts = s.Split(' ')[0].Split('/', '-');   // drop any time component
        if (parts.Length != 3) return null;
        if (!int.TryParse(parts[0], out var p0) || !int.TryParse(parts[1], out var p1)
            || !int.TryParse(parts[2], out var p2)) return null;

        var (year, month, day) = parts[0].Length == 4 ? (p0, p1, p2) : (p2, p1, p0);
        try { return new DateTime(year, month, day); }
        catch (ArgumentOutOfRangeException) { return null; }
    }
}
