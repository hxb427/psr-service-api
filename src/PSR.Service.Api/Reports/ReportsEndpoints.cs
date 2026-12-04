using System.Security.Claims;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using PSR.Service.Api.Auth;
using PSR.Service.Api.Common;
using PSR.Service.Api.Data;
using PSR.Service.Api.Data.Entities;

namespace PSR.Service.Api.Reports;

/// <summary>Phase 6 reporting. All aggregation is server-side over the enum/status-history/ledger tables
/// (the legacy app scanned whole tables client-side). Queries filter narrow projections in SQL and group
/// small result sets in memory — deliberately avoids EF GroupBy/Contains translation pitfalls.</summary>
public static partial class ReportsEndpoints
{
    public static IEndpointRouteBuilder MapReportsEndpoints(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/reports").WithTags("reports").RequireAuthorization();

        // Technicians may see their OWN performance / parts-used (server-forced); the rest are staff-wide.
        group.MapGet("/technician-performance", TechPerformanceAsync);
        group.MapGet("/technician-performance/{technicianId:long}", TechPerformanceDetailAsync);
        group.MapGet("/parts-used", PartsUsedAsync);
        group.MapGet("/held-items", HeldItemsAsync).RequireAuthorization("ReportsFull");
        group.MapGet("/serials", SerialLedgerAsync).RequireAuthorization("StockManage");
        group.MapGet("/service-register", ServiceRegisterAsync).RequireAuthorization("ServiceRegisterView");
        group.MapGet("/daily-summary", DailySummaryAsync).RequireAuthorization("ReportsFull");
        group.MapGet("/tat", TatAsync).RequireAuthorization("ReportsFull");
        group.MapGet("/stock-ledger", StockLedgerAsync).RequireAuthorization("ReportsFull");
        group.MapGet("/stock-analysis", StockAnalysisAsync).RequireAuthorization("ReportsFull");
        // What was actually used up, month by month, and who used it - see ReportsEndpoints.Consumption.cs.
        group.MapGet("/consumption", ConsumptionAsync).RequireAuthorization("ReportsFull");
        group.MapGet("/consumption/{partId:long}", ConsumptionItemAsync).RequireAuthorization("ReportsFull");

        return app;
    }

    private static readonly ServiceStatus[] NotYetDispatched =
        { ServiceStatus.Inward, ServiceStatus.Assigned, ServiceStatus.Acknowledged, ServiceStatus.InService,
          ServiceStatus.Completed, ServiceStatus.ReplacementApprovalPending, ServiceStatus.PendingDispatch };

    /// <summary>Technician callers are always scoped to themselves regardless of the filter they pass.</summary>
    private static long? ScopeTechnician(ClaimsPrincipal user, long? requested)
    {
        if (user.IsInRole(RoleNames.Technician)
            && !user.IsInRole(RoleNames.Admin) && !user.IsInRole(RoleNames.Manager) && !user.IsInRole(RoleNames.Supervisor))
        {
            user.TryGetUserId(out var uid);
            return uid;
        }
        return requested;
    }

    // ---------------------------------------------------------------- technician performance

    private static async Task<Results<Ok<List<TechPerformanceRow>>, FileContentHttpResult>> TechPerformanceAsync(
        AppDbContext db, ClaimsPrincipal user, DateTime? from, DateTime? to, long? technicianId, string? format, CancellationToken ct)
    {
        var scope = ScopeTechnician(user, technicianId);
        var toEx = to?.Date.AddDays(1);

        // Completed events joined to the job's technician (narrow projection, filtered in SQL).
        var completedQ = from h in db.ServiceStatusHistory.AsNoTracking()
                         where h.ToStatus == "Completed"
                         join s in db.Services on h.ServiceId equals s.Id
                         where !s.IsDeleted && s.TechnicianId != null
                         select new { TechId = s.TechnicianId!.Value, h.ServiceId, h.ChangedAt };
        if (from is { } f1) completedQ = completedQ.Where(x => x.ChangedAt >= f1.Date);
        if (toEx is { } t1) completedQ = completedQ.Where(x => x.ChangedAt < t1);
        if (scope is { } sc1) completedQ = completedQ.Where(x => x.TechId == sc1);
        var completed = await completedQ.ToListAsync(ct);

        // Net parts consumption per technician (Consumption − ConsumptionReversal).
        var movQ = db.StockMovements.AsNoTracking().Where(m => m.TechnicianId != null
            && (m.MovementType == MovementType.Consumption || m.MovementType == MovementType.ConsumptionReversal));
        if (from is { } f2) movQ = movQ.Where(m => m.CreatedAt >= f2.Date);
        if (toEx is { } t2) movQ = movQ.Where(m => m.CreatedAt < t2);
        if (scope is { } sc2) movQ = movQ.Where(m => m.TechnicianId == sc2);
        var movements = await movQ.Select(m => new { TechId = m.TechnicianId!.Value, m.MovementType, m.Quantity }).ToListAsync(ct);

        var techNames = await TechNamesAsync(db, ct);

        var rows = completed.GroupBy(x => x.TechId)
            .Select(g => new
            {
                TechId = g.Key,
                Jobs = g.Select(x => x.ServiceId).Distinct().Count(),
                Days = g.Select(x => x.ChangedAt.Date).Distinct().Count(),
            })
            .ToDictionary(x => x.TechId);
        var consumed = movements.GroupBy(m => m.TechId).ToDictionary(g => g.Key,
            g => g.Sum(m => m.MovementType == MovementType.Consumption ? m.Quantity : -m.Quantity));

        var result = rows.Keys.Union(consumed.Keys)
            .Select(id => new TechPerformanceRow(
                id, techNames.GetValueOrDefault(id, $"#{id}"),
                rows.TryGetValue(id, out var r) ? r.Jobs : 0,
                rows.TryGetValue(id, out var r2) ? r2.Days : 0,
                consumed.GetValueOrDefault(id, 0)))
            .OrderBy(x => x.TechnicianName, StringComparer.OrdinalIgnoreCase)
            .ToList();

        if (IsXlsx(format))
            return TypedResults.File(XlsxBuilder.Build("Technician performance",
                new[] { "Technician", "Completed jobs", "Distinct work days", "Parts consumed" },
                result.Select(x => (IReadOnlyList<object?>)new object?[] { x.TechnicianName, x.CompletedJobs, x.DistinctWorkDays, x.PartsConsumed })),
                XlsxMime, "technician-performance.xlsx");
        return TypedResults.Ok(result);
    }

    private static async Task<Results<Ok<TechPerformanceDetail>, NotFound, ForbidHttpResult>> TechPerformanceDetailAsync(
        long technicianId, AppDbContext db, ClaimsPrincipal user, DateTime? from, DateTime? to, CancellationToken ct)
    {
        var scope = ScopeTechnician(user, technicianId);
        if (scope != technicianId) return TypedResults.Forbid();   // a technician asked for someone else
        var toEx = to?.Date.AddDays(1);

        var name = await db.Users.AsNoTracking().Where(u => u.Id == technicianId).Select(u => u.Username).FirstOrDefaultAsync(ct);
        if (name is null) return TypedResults.NotFound();

        var movQ = db.StockMovements.AsNoTracking().Where(m => m.TechnicianId == technicianId);
        if (from is { } f) movQ = movQ.Where(m => m.CreatedAt >= f.Date);
        if (toEx is { } t) movQ = movQ.Where(m => m.CreatedAt < t);
        var movements = await movQ.Select(m => new { m.MovementType, m.Quantity }).ToListAsync(ct);

        int Sum(MovementType mt) => movements.Where(m => m.MovementType == mt).Sum(m => m.Quantity);
        var consumedNet = Sum(MovementType.Consumption) - Sum(MovementType.ConsumptionReversal);

        var complQ = from h in db.ServiceStatusHistory.AsNoTracking()
                     where h.ToStatus == "Completed"
                     join s in db.Services on h.ServiceId equals s.Id
                     where !s.IsDeleted && s.TechnicianId == technicianId
                     select new { h.ServiceId, h.ChangedAt };
        if (from is { } f3) complQ = complQ.Where(x => x.ChangedAt >= f3.Date);
        if (toEx is { } t3) complQ = complQ.Where(x => x.ChangedAt < t3);
        var completions = await complQ.ToListAsync(ct);

        // Recent jobs (newest first, capped) with the party name resolved.
        var recentQ = from s in db.Services.AsNoTracking()
                      where !s.IsDeleted && s.TechnicianId == technicianId
                      join c in db.Customers on s.CustomerId equals c.Id into cg
                      from c in cg.DefaultIfEmpty()
                      join d in db.Dealers on s.DealerId equals d.Id into dg
                      from d in dg.DefaultIfEmpty()
                      orderby s.Id descending
                      select new { s.Id, s.ServiceNo, Party = c != null ? c.Name : (d != null ? d.Name : null), s.Description, s.SerialNo, s.ServiceStatus };
        var recent = (await recentQ.Take(25).ToListAsync(ct))
            .Select(x => new TechRecentJobRow(x.Id, x.ServiceNo, x.Party, x.Description, x.SerialNo, x.ServiceStatus.ToString(),
                completions.Where(cp => cp.ServiceId == x.Id).Select(cp => (DateTime?)cp.ChangedAt).FirstOrDefault()))
            .ToList();

        return TypedResults.Ok(new TechPerformanceDetail(
            technicianId, name,
            Sum(MovementType.Issue), consumedNet, Sum(MovementType.Return), Sum(MovementType.Adjustment),
            completions.Select(x => x.ServiceId).Distinct().Count(),
            completions.Select(x => x.ChangedAt.Date).Distinct().Count(),
            recent));
    }

    // ---------------------------------------------------------------- parts used

    private static async Task<Results<Ok<List<PartsUsedReportRow>>, FileContentHttpResult>> PartsUsedAsync(
        AppDbContext db, ClaimsPrincipal user, DateTime? from, DateTime? to, long? technicianId, string? search, string? format, CancellationToken ct)
    {
        var scope = ScopeTechnician(user, technicianId);
        var toEx = to?.Date.AddDays(1);

        var q = from m in db.StockMovements.AsNoTracking()
                where m.TechnicianId != null
                      && (m.MovementType == MovementType.Consumption || m.MovementType == MovementType.ConsumptionReversal)
                join p in db.Parts on m.PartId equals p.Id
                select new { TechId = m.TechnicianId!.Value, m.MovementType, m.Quantity, m.CreatedAt, p.ItemCode, PartName = p.Name };
        if (from is { } f) q = q.Where(x => x.CreatedAt >= f.Date);
        if (toEx is { } t) q = q.Where(x => x.CreatedAt < t);
        if (scope is { } sc) q = q.Where(x => x.TechId == sc);
        if (!string.IsNullOrWhiteSpace(search))
        {
            var term = search.Trim();
            q = q.Where(x => x.ItemCode.Contains(term) || x.PartName.Contains(term));
        }
        var rows = await q.ToListAsync(ct);
        var techNames = await TechNamesAsync(db, ct);

        var result = rows.GroupBy(x => new { x.TechId, x.ItemCode, x.PartName })
            .Select(g => new PartsUsedReportRow(
                g.Key.TechId, techNames.GetValueOrDefault(g.Key.TechId, $"#{g.Key.TechId}"),
                g.Key.ItemCode, g.Key.PartName,
                g.Sum(x => x.MovementType == MovementType.Consumption ? x.Quantity : -x.Quantity)))
            .Where(x => x.Quantity != 0)
            .OrderBy(x => x.TechnicianName, StringComparer.OrdinalIgnoreCase).ThenBy(x => x.ItemCode)
            .ToList();

        if (IsXlsx(format))
            return TypedResults.File(XlsxBuilder.Build("Parts used",
                new[] { "Technician", "Item code", "Part", "Quantity" },
                result.Select(x => (IReadOnlyList<object?>)new object?[] { x.TechnicianName, x.ItemCode, x.PartName, x.Quantity })),
                XlsxMime, "parts-used.xlsx");
        return TypedResults.Ok(result);
    }

    // ---------------------------------------------------------------- held items (nonzero technician balances)

    private static async Task<Results<Ok<List<HeldItemRow>>, FileContentHttpResult>> HeldItemsAsync(
        AppDbContext db, long? technicianId, string? search, string? format, CancellationToken ct)
    {
        var q = from b in db.StockBalances.AsNoTracking()
                where b.TechnicianId != StockBalance.Warehouse && b.OnHand != 0
                join p in db.Parts on b.PartId equals p.Id
                join u in db.Users on b.TechnicianId equals u.Id
                select new { b.TechnicianId, TechName = u.Username, p.ItemCode, PartName = p.Name, b.OnHand };
        if (technicianId is { } tid) q = q.Where(x => x.TechnicianId == tid);
        if (!string.IsNullOrWhiteSpace(search))
        {
            var term = search.Trim();
            q = q.Where(x => x.ItemCode.Contains(term) || x.PartName.Contains(term));
        }
        var rows = (await q.ToListAsync(ct))
            .Select(x => new HeldItemRow(x.TechnicianId, x.TechName, x.ItemCode, x.PartName, x.OnHand))
            .OrderBy(x => x.TechnicianName, StringComparer.OrdinalIgnoreCase).ThenBy(x => x.ItemCode)
            .ToList();

        if (IsXlsx(format))
            return TypedResults.File(XlsxBuilder.Build("Held items",
                new[] { "Technician", "Item code", "Part", "On hand" },
                rows.Select(x => (IReadOnlyList<object?>)new object?[] { x.TechnicianName, x.ItemCode, x.PartName, x.OnHand })),
                XlsxMime, "held-items.xlsx");
        return TypedResults.Ok(rows);
    }

    // ---------------------------------------------------------------- serial ledger (deployed serial-tracked units)

    private static async Task<Results<Ok<List<SerialReportRow>>, FileContentHttpResult>> SerialLedgerAsync(
        AppDbContext db, IOptions<JwtOptions> shop, string? status, string? ownerType, long? technicianId,
        long? partId, string? search, string? format, CancellationToken ct)
    {
        var q = from c in db.ComponentSerials.AsNoTracking()
                join p in db.Parts on c.PartId equals p.Id
                join u in db.Users on c.TechnicianId equals (long?)u.Id into ug
                from u in ug.DefaultIfEmpty()
                select new { c, p.ItemCode, PartName = p.Name, TechName = u != null ? u.Username : null };

        if (partId is { } pid) q = q.Where(x => x.c.PartId == pid);
        if (technicianId is { } tid) q = q.Where(x => x.c.TechnicianId == tid);
        if (!string.IsNullOrWhiteSpace(status) && Enum.TryParse<SerialStatus>(status, true, out var st))
            q = q.Where(x => x.c.Status == st);
        if (!string.IsNullOrWhiteSpace(ownerType) && Enum.TryParse<SerialOwnerType>(ownerType, true, out var ot))
            q = q.Where(x => x.c.OwnerType == ot);
        if (!string.IsNullOrWhiteSpace(search))
        {
            var v = search.Trim();
            q = q.Where(x => x.c.SerialNumber.Contains(v) || x.ItemCode.Contains(v) || x.PartName.Contains(v));
        }

        var rows = (await q.OrderBy(x => x.ItemCode).ThenBy(x => x.c.SerialNumber).Take(10_000).ToListAsync(ct))
            .Select(x => new SerialReportRow(x.c.SerialNumber, x.ItemCode, x.PartName, x.c.Status.ToString(),
                x.c.OwnerType.ToString(), x.c.OwnerRef, x.TechName, x.c.LastUpdatedAt))
            .ToList();

        if (IsXlsx(format))
            return TypedResults.File(XlsxBuilder.Build("Serial ledger",
                new[] { "Serial", "Item code", "Part", "Status", "Owner type", "Owner", "Technician", "Last updated" },
                rows.Select(x => (IReadOnlyList<object?>)new object?[] { x.SerialNumber, x.ItemCode, x.PartName, x.Status,
                    x.OwnerType, x.OwnerRef, x.TechnicianName, x.LastUpdatedAt }), shop.Value.LocalUtcOffsetHours),
                XlsxMime, "serial-ledger.xlsx");
        return TypedResults.Ok(rows);
    }

    // ---------------------------------------------------------------- service register (master export / global search)

    private static async Task<Results<Ok<PagedResult<ServiceRegisterRow>>, FileContentHttpResult>> ServiceRegisterAsync(
        AppDbContext db, IOptions<JwtOptions> shop,
        DateTime? from, DateTime? to, string? status, string? dispatch, long? technicianId, string? customer, string? serial,
        string? challan, string? inwardDc, string? outwardDc, string? piNo, string? invNo,
        string? warranty, string? payment, string? search, int? page, int? pageSize, string? format, CancellationToken ct)
    {
        // The dispatch narrowing goes on before the joins so it is one testable step over the jobs
        // themselves; EF composes it into the same statement either way.
        var jobs = ApplyDispatchFilter(db.Services.AsNoTracking().Where(s => !s.IsDeleted), dispatch);

        var q = from s in jobs
                join c in db.Customers on s.CustomerId equals c.Id into cg
                from c in cg.DefaultIfEmpty()
                join d in db.Dealers on s.DealerId equals d.Id into dg
                from d in dg.DefaultIfEmpty()
                join u in db.Users on s.TechnicianId equals u.Id into ug
                from u in ug.DefaultIfEmpty()
                select new { s, Party = c != null ? c.Name : (d != null ? d.Name : null), TechName = u != null ? u.Username : null };

        if (from is { } f) q = q.Where(x => x.s.DateReceived >= f.Date);
        if (to is { } t) q = q.Where(x => x.s.DateReceived < t.Date.AddDays(1));
        // PendingDispatch asks for the QUEUE, not the retired status spelling. Nothing has been written
        // as PendingDispatch since the status was retired in favour of Completed, so matching it exactly
        // answered "show me everything waiting to go out" with the handful of records old enough to
        // predate the rename — which reads as the filter being broken. Both spellings come back, which
        // is the same set the dashboard counts and the service-jobs pending-dispatch tab lists.
        //
        // Kept for the clients that still send it as a status, and because Completed is a stage in its
        // own right: picked on the service-status filter it means the queue of finished work, which is
        // narrower than the dispatch filter's "still here".
        if (IsPendingDispatchFilter(status))
            q = q.Where(x => x.s.ServiceStatus == ServiceStatus.Completed
                          || x.s.ServiceStatus == ServiceStatus.PendingDispatch);
        else if (!string.IsNullOrWhiteSpace(status) && Enum.TryParse<ServiceStatus>(status, true, out var st))
            q = q.Where(x => x.s.ServiceStatus == st);
        if (technicianId is { } tid) q = q.Where(x => x.s.TechnicianId == tid);
        if (!string.IsNullOrWhiteSpace(warranty) && Enum.TryParse<WarrantyStatus>(warranty, true, out var ws))
            q = q.Where(x => x.s.WarrantyStatus == ws);
        if (!string.IsNullOrWhiteSpace(payment) && Enum.TryParse<PaymentStatus>(payment, true, out var ps))
            q = q.Where(x => x.s.PaymentStatus == ps);
        if (!string.IsNullOrWhiteSpace(customer)) { var v = customer.Trim(); q = q.Where(x => x.Party != null && x.Party.Contains(v)); }
        if (!string.IsNullOrWhiteSpace(serial)) { var v = serial.Trim(); q = q.Where(x => x.s.SerialNo.Contains(v)); }
        if (!string.IsNullOrWhiteSpace(challan)) { var v = challan.Trim(); q = q.Where(x => x.s.ChallanNo != null && x.s.ChallanNo.Contains(v)); }
        if (!string.IsNullOrWhiteSpace(inwardDc)) { var v = inwardDc.Trim(); q = q.Where(x => x.s.InwardDcNo != null && x.s.InwardDcNo.Contains(v)); }
        if (!string.IsNullOrWhiteSpace(outwardDc)) { var v = outwardDc.Trim(); q = q.Where(x => x.s.OutwardDcNo != null && x.s.OutwardDcNo.Contains(v)); }
        if (!string.IsNullOrWhiteSpace(piNo)) { var v = piNo.Trim(); q = q.Where(x => x.s.PiNo != null && x.s.PiNo.Contains(v)); }
        if (!string.IsNullOrWhiteSpace(invNo)) { var v = invNo.Trim(); q = q.Where(x => x.s.InvNo != null && x.s.InvNo.Contains(v)); }
        if (!string.IsNullOrWhiteSpace(search))
        {
            var v = search.Trim();
            q = q.Where(x => x.s.ServiceNo.Contains(v)
                          || (x.s.PsCode != null && x.s.PsCode.Contains(v))
                          || (x.s.Description != null && x.s.Description.Contains(v))
                          || (x.s.ModelName != null && x.s.ModelName.Contains(v)));
        }

        if (IsXlsx(format))
        {
            // The slice stays a query rather than the list just read back from it: it goes in as
            // the right-hand side of the status-date join, which is what keeps the dates to these
            // jobs without an ids.Contains(). It costs a second pass over the filter. The two
            // passes are not one transaction, but dates are looked up BY JOB ID, so a job booked
            // in between them cannot land a date on the wrong row — at worst the job it pushes
            // past the 10,000 cap exports with its date columns empty.
            var slice = q.OrderByDescending(x => x.s.Id).Take(10_000);
            var all = await slice.ToListAsync(ct);
            var stamps = await StatusDatesAsync(db, slice.Select(x => x.s.Id), ct);
            // Same slice, same join, for the parts on each job — the legacy export's COMPONENTS column.
            var parts = await ComponentsAsync(db, slice.Select(x => x.s.Id), ct);
            var mapped = all.Select(x => Map(x.s, x.Party, x.TechName, stamps)).ToList();
            return TypedResults.File(XlsxBuilder.Build("Service records",
                new[] { "Service no", "Challan", "Inward DC", "Customer", "Type", "Serial", "PS code", "Model", "Description",
                        "Problem", "Components", "Status", "Warranty", "Payment", "Priority", "Total loss", "PI no", "PI date", "Invoice no",
                        "Invoice date", "Outward DC", "Outward ref", "DC date", "Technician", "Received",
                        "Service completed", "Dispatched", "Stocked", "Replaced", "Written off", "Remarks" },
                mapped.Select(x => (IReadOnlyList<object?>)new object?[] { x.ServiceNo, x.ChallanNo, x.InwardDcNo, x.CustomerName,
                    x.CustomerType, x.SerialNo, x.PsCode, x.ModelName, x.Description, x.ReportedProblem,
                    parts.GetValueOrDefault(x.Id), x.ServiceStatus,
                    x.WarrantyStatus, x.PaymentStatus, x.Priority, x.IsTotalLoss, x.PiNo, x.PiDate, x.InvNo, x.InvDate,
                    x.OutwardDcNo, x.OutwardReferenceNo, x.DcDate, x.TechnicianName, x.DateReceived,
                    x.CompletedAt, x.DispatchedAt, x.StockedAt, x.ReplacedAt, x.WrittenOffAt, x.TechnicianRemarks }),
                shop.Value.LocalUtcOffsetHours),
                XlsxMime, "service-register.xlsx");
        }

        var pageNum = page is null or < 1 ? 1 : page.Value;
        var size = pageSize is null or < 1 or > 200 ? 50 : pageSize.Value;
        var total = await q.CountAsync(ct);
        var pageQ = q.OrderByDescending(x => x.s.Id).Skip((pageNum - 1) * size).Take(size);
        var rows = await pageQ.ToListAsync(ct);
        var dates = await StatusDatesAsync(db, pageQ.Select(x => x.s.Id), ct);
        var items = rows.Select(x => Map(x.s, x.Party, x.TechName, dates)).ToList();
        return TypedResults.Ok(new PagedResult<ServiceRegisterRow>(items, pageNum, size, total));
    }

    /// <summary>Narrow the register to what is still here, or to what has gone out.
    ///
    /// Where a job is in the workflow and whether it has left the building are two different questions,
    /// and this is the second one. Asked as a single status filter they were alternatives — "everything
    /// waiting to go out" OR "everything in service" — so the desk could not ask the question it
    /// actually has, which is which of the jobs still here are at which stage. The two filters now
    /// narrow independently and AND together.
    ///
    /// "Still here" is everything that has neither been dispatched nor closed out some other way. A
    /// stocked, replaced or written-off job is never going out, so it belongs to neither half and the
    /// service-status filter is what reaches it.</summary>
    internal static IQueryable<ServiceJob> ApplyDispatchFilter(IQueryable<ServiceJob> q, string? dispatch)
        => dispatch?.Trim().ToLowerInvariant() switch
        {
            "pending" => q.Where(s => s.ServiceStatus != ServiceStatus.Dispatched
                                   && s.ServiceStatus != ServiceStatus.Stocked
                                   && s.ServiceStatus != ServiceStatus.Replaced
                                   && s.ServiceStatus != ServiceStatus.TotalLoss),
            "dispatched" => q.Where(s => s.ServiceStatus == ServiceStatus.Dispatched),
            _ => q,
        };

    /// <summary>Whether the caller asked for the pending-dispatch queue. Its own name is also a retired
    /// ServiceStatus, so the token has to be recognised BEFORE the enum parse that would otherwise
    /// narrow it to the legacy rows alone.</summary>
    private static bool IsPendingDispatchFilter(string? status) =>
        string.Equals(status?.Trim(), nameof(ServiceStatus.PendingDispatch), StringComparison.OrdinalIgnoreCase);

    private static ServiceRegisterRow Map(
        ServiceJob s, string? party, string? tech, IReadOnlyDictionary<(long, string), DateTime> firstAt)
    {
        DateTime? At(string status) => firstAt.TryGetValue((s.Id, status), out var v) ? v : null;

        // PendingDispatch is the retired spelling of Completed, so a job that stopped there reads as
        // completed on the day it did rather than leaving the column blank. No job carries both, and
        // if one did the earlier event is still the day the work finished.
        var completed = Earliest(At("Completed"), At("PendingDispatch"));

        return new(
            s.Id, s.ServiceNo, s.ChallanNo, s.InwardDcNo, party, s.CustomerType,
            s.SerialNo, s.PsCode, s.ModelName, s.Description, s.ReportedProblem,
            s.ServiceStatus.ToString(), s.WarrantyStatus.ToString(), s.PaymentStatus.ToString(), s.Priority.ToString(), s.IsTotalLoss,
            s.PiNo, s.PiDate, s.InvNo, s.InvDate, s.OutwardDcNo, s.OutwardReferenceNo, s.DcDate,
            tech, s.DateReceived,
            completed, At("Dispatched"), At("Stocked"), At("Replaced"), At("TotalLoss"),
            s.TechnicianRemarks);
    }

    /// <summary>Every dated status event belonging to the jobs <paramref name="serviceIds"/> selects,
    /// in one query. The register wants the day each job was completed and the day it closed, and
    /// neither is a column on the job — a job carries only the status it is in NOW — so both have to
    /// come out of the status history.
    ///
    /// Exposed so a test can force the provider to translate it, because the shape here is
    /// load-bearing. History is joined to the register's OWN job query rather than to a list of ids
    /// read back from the first round trip, which avoids two things at once: an
    /// <c>ids.Contains()</c>, which hits the EF Core 9 + .NET 10 funcletizer bug this codebase works
    /// around everywhere (see ServicesEndpoints.BulkIdPredicate), and the min..max id range the TAT
    /// report uses, which drags in the history of every job that happens to sit between the first and
    /// last match — on a narrow filter over a long register, very nearly the whole table. A join also
    /// tolerates the LIMIT paging puts on the right-hand side, where MySQL rejects the same subquery
    /// under IN.</summary>
    internal static IQueryable<StatusDateRow> StatusDateQuery(AppDbContext db, IQueryable<long> serviceIds) =>
        from h in db.ServiceStatusHistory.AsNoTracking()
        where h.ToStatus == "Completed" || h.ToStatus == "PendingDispatch" || h.ToStatus == "Dispatched"
              || h.ToStatus == "Stocked" || h.ToStatus == "Replaced" || h.ToStatus == "TotalLoss"
        join id in serviceIds on h.ServiceId equals id
        select new StatusDateRow(h.ServiceId, h.ToStatus, h.ChangedAt);

    /// <summary>First event per (job, status), grouped in memory — the house pattern here, and the
    /// right answer besides: a job can re-enter a status (a dispatched unit that comes back is booked
    /// in again), and the register means the day it first got there.</summary>
    private static async Task<Dictionary<(long, string), DateTime>> StatusDatesAsync(
        AppDbContext db, IQueryable<long> serviceIds, CancellationToken ct)
    {
        var firstAt = new Dictionary<(long, string), DateTime>();
        foreach (var e in await StatusDateQuery(db, serviceIds).ToListAsync(ct))
            if (!firstAt.TryGetValue((e.ServiceId, e.ToStatus), out var seen) || e.ChangedAt < seen)
                firstAt[(e.ServiceId, e.ToStatus)] = e.ChangedAt;
        return firstAt;
    }

    /// <summary>Every part line — component fitted or replacement unit — on the jobs
    /// <paramref name="serviceIds"/> selects, in one query. Service charges are not parts and stay out.
    ///
    /// Reaches the jobs by joining to the register's own query, for the same two reasons
    /// <see cref="StatusDateQuery"/> does: no <c>ids.Contains()</c>, and MySQL accepts the export's
    /// 10,000-row LIMIT on the right-hand side of a join where it refuses it under IN. Exposed so a test
    /// can make the provider translate it.</summary>
    internal static IQueryable<ComponentLineRow> ComponentLineQuery(AppDbContext db, IQueryable<long> serviceIds) =>
        from l in db.ServiceLines.AsNoTracking()
        where l.LineType == ServiceLineType.Component || l.LineType == ServiceLineType.Replacement
        join id in serviceIds on l.ServiceId equals id
        join p in db.Parts on l.PartId equals p.Id into pg
        from p in pg.DefaultIfEmpty()
        select new ComponentLineRow(l.ServiceId, l.Id, l.LineType,
            p != null ? p.ItemCode : null, p != null ? p.Name : null, l.Description, l.Qty, l.ReplacementSerialNo);

    /// <summary>One cell of text per job, the lines in the order they were added and separated by
    /// "; ". No prices: the register is open to roles that are not shown pricing.</summary>
    private static async Task<Dictionary<long, string>> ComponentsAsync(
        AppDbContext db, IQueryable<long> serviceIds, CancellationToken ct)
    {
        var lines = await ComponentLineQuery(db, serviceIds).ToListAsync(ct);
        return lines.GroupBy(l => l.ServiceId).ToDictionary(g => g.Key,
            g => string.Join("; ", g.OrderBy(l => l.LineId).Select(DescribeComponent)));
    }

    /// <summary>"PS1234 Display board x1", with the unit's serial when the line names one, and marked
    /// when it is a replacement rather than a part fitted.</summary>
    internal static string DescribeComponent(ComponentLineRow l)
    {
        var name = string.Join(" ", new[] { l.ItemCode, l.PartName ?? l.Description }
            .Where(s => !string.IsNullOrWhiteSpace(s)));
        if (name.Length == 0) name = "(unnamed part)";
        var text = $"{name} x{l.Qty}";
        if (!string.IsNullOrWhiteSpace(l.SerialNo)) text += $" (SN: {l.SerialNo.Trim()})";
        return l.LineType == ServiceLineType.Replacement ? $"Replacement: {text}" : text;
    }

    // ---------------------------------------------------------------- daily summary

    private static async Task<Ok<DailySummaryDto>> DailySummaryAsync(
        AppDbContext db, DateTime? date, CancellationToken ct)
    {
        var day = (date ?? ShopClock.Today).Date;
        var next = day.AddDays(1);

        // Faithful to the legacy page: the whole summary is scoped to jobs RECEIVED on the chosen day.
        var jobsQ = from s in db.Services.AsNoTracking()
                    where !s.IsDeleted && s.DateReceived >= day && s.DateReceived < next
                    join u in db.Users on s.TechnicianId equals u.Id into ug
                    from u in ug.DefaultIfEmpty()
                    select new { s.Id, s.ServiceStatus, s.PiNo, s.OutwardDcNo, s.PaymentStatus, s.Description, TechName = u != null ? u.Username : null };
        var jobs = await jobsQ.ToListAsync(ct);

        bool PreComplete(ServiceStatus st) => st is ServiceStatus.Inward or ServiceStatus.Assigned
            or ServiceStatus.Acknowledged or ServiceStatus.InService;
        bool NotDispatched(ServiceStatus st) => st is not (ServiceStatus.Dispatched or ServiceStatus.Stocked
            or ServiceStatus.Replaced or ServiceStatus.TotalLoss);

        var servicePending = jobs.Count(j => PreComplete(j.ServiceStatus));
        var piPending = jobs.Count(j => j.ServiceStatus == ServiceStatus.Completed
            && string.IsNullOrEmpty(j.PiNo) && string.IsNullOrEmpty(j.OutwardDcNo));
        var paymentPending = jobs.Count(j => !string.IsNullOrEmpty(j.PiNo) && j.PaymentStatus != PaymentStatus.Paid);
        var dispatchPending = jobs.Count(j => NotDispatched(j.ServiceStatus));

        // Dispatched-today within the received-today set (legacy semantics).
        var ids = jobs.Select(j => j.Id).ToHashSet();
        var dispatchedEvents = await db.ServiceStatusHistory.AsNoTracking()
            .Where(h => h.ToStatus == "Dispatched" && h.ChangedAt >= day && h.ChangedAt < next)
            .Select(h => h.ServiceId).ToListAsync(ct);
        var dispatchedToday = dispatchedEvents.Where(ids.Contains).Distinct().Count();

        var techs = jobs.Where(j => j.TechName != null)
            .GroupBy(j => j.TechName!)
            .Select(g => new DailyTechBreakdownRow(g.Key, g.Count(),
                g.GroupBy(j => string.IsNullOrWhiteSpace(j.Description) ? "Unknown item" : j.Description!.Trim())
                 .Select(ig => new DailyTechItemRow(ig.Key, ig.Count()))
                 .OrderByDescending(i => i.Count).ToList()))
            .OrderByDescending(t => t.Count).ToList();

        return TypedResults.Ok(new DailySummaryDto(
            day, jobs.Count, servicePending, piPending, paymentPending, dispatchPending, dispatchedToday, techs));
    }

    // ---------------------------------------------------------------- TAT analysis

    private static async Task<Ok<TatReportDto>> TatAsync(
        AppDbContext db, DateTime? from, DateTime? to, long? technicianId, string? customer, CancellationToken ct)
    {
        var toEx = to?.Date.AddDays(1);

        var jobsQ = from s in db.Services.AsNoTracking()
                    where !s.IsDeleted
                    join c in db.Customers on s.CustomerId equals c.Id into cg
                    from c in cg.DefaultIfEmpty()
                    join d in db.Dealers on s.DealerId equals d.Id into dg
                    from d in dg.DefaultIfEmpty()
                    join u in db.Users on s.TechnicianId equals u.Id into ug
                    from u in ug.DefaultIfEmpty()
                    select new { s.Id, s.ServiceNo, s.Description, s.DateReceived, s.TechnicianId,
                                 Party = c != null ? c.Name : (d != null ? d.Name : null), TechName = u != null ? u.Username : null };
        if (from is { } f) jobsQ = jobsQ.Where(x => x.DateReceived >= f.Date);
        if (toEx is { } t) jobsQ = jobsQ.Where(x => x.DateReceived < t);
        if (technicianId is { } tid) jobsQ = jobsQ.Where(x => x.TechnicianId == tid);
        if (!string.IsNullOrWhiteSpace(customer)) { var v = customer.Trim(); jobsQ = jobsQ.Where(x => x.Party != null && x.Party.Contains(v)); }
        var jobs = await jobsQ.OrderByDescending(x => x.Id).Take(2_000).ToListAsync(ct);
        if (jobs.Count == 0) return TypedResults.Ok(new TatReportDto(new(), new()));

        // First event per (job, status) — the legacy app parsed EDITLOGS text; we read real history rows.
        var minId = jobs.Min(x => x.Id);
        var events = await db.ServiceStatusHistory.AsNoTracking()
            .Where(h => h.ServiceId >= minId
                && (h.ToStatus == "InService" || h.ToStatus == "Completed" || h.ToStatus == "Dispatched"))
            .Select(h => new { h.ServiceId, h.ToStatus, h.ChangedAt })
            .ToListAsync(ct);
        var firstEvent = events.GroupBy(e => (e.ServiceId, e.ToStatus))
            .ToDictionary(g => g.Key, g => g.Min(e => e.ChangedAt));

        var rows = new List<TatJobRow>();
        foreach (var j in jobs)
        {
            DateTime? Ev(string st) => firstEvent.TryGetValue((j.Id, st), out var v) ? v : null;
            var started = Ev("InService");
            var completedAt = Ev("Completed");
            var dispatched = Ev("Dispatched");

            static double? Leg(DateTime? a, DateTime? b)
                => a is { } x && b is { } y && y >= x ? Math.Round((y - x).TotalHours, 1) : null;

            var r2d = Leg(j.DateReceived, dispatched);
            var r2c = Leg(j.DateReceived, completedAt);
            var s2c = Leg(started, completedAt);
            var c2d = Leg(completedAt, dispatched);
            if (r2d is null && r2c is null && s2c is null && c2d is null) continue;

            rows.Add(new TatJobRow(j.Id, j.ServiceNo, j.Description, j.Party, j.TechName,
                j.DateReceived, started, completedAt, dispatched, r2d, r2c, s2c, c2d));
        }

        var legs = new List<TatLegStat>();
        void AddLeg(string key, string label, Func<TatJobRow, double?> pick)
        {
            var vals = rows.Select(pick).Where(v => v.HasValue).Select(v => v!.Value).ToList();
            if (vals.Count > 0)
                legs.Add(new TatLegStat(key, label, vals.Count,
                    Math.Round(vals.Average(), 1), vals.Min(), vals.Max()));
            else legs.Add(new TatLegStat(key, label, 0, 0, 0, 0));
        }
        AddLeg("received_to_dispatch", "Received to dispatch", r => r.ReceivedToDispatchHours);
        AddLeg("received_to_completion", "Received to completion", r => r.ReceivedToCompletionHours);
        AddLeg("started_to_completed", "Started to completed", r => r.StartedToCompletedHours);
        AddLeg("completed_to_dispatch", "Completed to dispatch", r => r.CompletedToDispatchHours);

        return TypedResults.Ok(new TatReportDto(legs, rows));
    }

    // ---------------------------------------------------------------- stock ledger

    /// <summary>What the warehouse held, took in and let out over a window.
    ///
    /// Every figure is summed from the movement ledger, including the opening balance — which is the
    /// whole ledger up to the start date rather than anything stored. The balance table only knows
    /// "now", so it cannot answer what the shelf held last March, and a report that mixed a live
    /// balance with historic movements would not add up. The cost is scanning the movements; the
    /// benefit is that opening + input - outward == closing on every row, by construction.
    ///
    /// Opening, input and outward all come out of the one <see cref="WarehouseDelta"/> rule, so a
    /// movement cannot count one way inside the window and the other way before it, and a signed
    /// adjustment sorts itself: a shrinkage is a negative delta and lands in outward without being
    /// named anywhere as a special case.
    ///
    /// A window ending today therefore closes on the same number the warehouse page shows. If it ever
    /// does not, the ledger and the balance table have drifted, and the ledger is the one to trust.</summary>
    private static async Task<Results<Ok<StockLedgerDto>, FileContentHttpResult>> StockLedgerAsync(
        AppDbContext db, DateTime? from, DateTime? to, string? search, string? format, CancellationToken ct)
    {
        var fromInc = from?.Date;
        var toEx = to?.Date.AddDays(1);

        var partsQ = db.Parts.AsNoTracking().AsQueryable();
        if (!string.IsNullOrWhiteSpace(search))
        {
            var v = search.Trim();
            partsQ = partsQ.Where(p => p.ItemCode.Contains(v) || p.Name.Contains(v));
        }
        var parts = await partsQ
            .Select(p => new { p.Id, p.ItemCode, p.Name, p.Unit })
            .OrderBy(p => p.ItemCode)
            .ToListAsync(ct);
        var partIds = parts.Select(p => p.Id).ToHashSet();

        // One pass over the movements, narrowed to the parts on screen. Grouped in memory rather than
        // in SQL, the way the rest of this file does it, to stay clear of EF GroupBy translation.
        var moves = await db.StockMovements.AsNoTracking()
            .Where(m => toEx == null || m.CreatedAt < toEx)
            .Select(m => new { m.PartId, m.MovementType, m.Quantity, m.ShelfQty, m.CreatedAt })
            .ToListAsync(ct);

        var rows = new List<StockLedgerRow>(parts.Count);
        var byPart = moves.Where(m => partIds.Contains(m.PartId)).GroupBy(m => m.PartId)
            .ToDictionary(g => g.Key, g => g.ToList());

        foreach (var p in parts)
        {
            var mine = byPart.GetValueOrDefault(p.Id);
            if (mine is null) { rows.Add(new StockLedgerRow(p.Id, p.ItemCode, p.Name, p.Unit, 0, 0, 0, 0)); continue; }

            int opening = 0, input = 0, outward = 0;
            foreach (var m in mine)
            {
                // Consumption, its reversal and peer transfers move stock between technicians and
                // never touch the warehouse, so they come back as zero and are not on this report.
                var delta = WarehouseDelta(m.MovementType, m.Quantity, m.ShelfQty);
                if (delta == 0) continue;

                if (fromInc is { } f && m.CreatedAt < f) { opening += delta; continue; }
                if (delta > 0) input += delta; else outward += -delta;
            }

            rows.Add(new StockLedgerRow(p.Id, p.ItemCode, p.Name, p.Unit,
                opening, input, outward, opening + input - outward));
        }

        // Parts that never moved and hold nothing would otherwise pad the report with zero rows.
        rows = rows.Where(r => r.Opening != 0 || r.Closing != 0 || r.Input != 0 || r.Outward != 0)
            .ToList();

        if (IsXlsx(format))
            return TypedResults.File(XlsxBuilder.Build("Stock ledger",
                new[] { "Item code", "Part", "Unit", "Opening", "Input", "Outward", "Closing" },
                rows.Select(x => (IReadOnlyList<object?>)new object?[] { x.ItemCode, x.PartName, x.Unit,
                    x.Opening, x.Input, x.Outward, x.Closing })),
                XlsxMime, "stock-ledger.xlsx");

        return TypedResults.Ok(new StockLedgerDto(fromInc, to?.Date,
            rows.Sum(r => r.Opening), rows.Sum(r => r.Input), rows.Sum(r => r.Outward), rows.Sum(r => r.Closing),
            rows));
    }

    /// <summary>How a movement type changes the WAREHOUSE balance, signed: positive went on the shelf,
    /// negative came off it, zero never touched it. The stock ledger's opening, input and outward are
    /// all read off this one rule, so adding a movement type here puts it on the report correctly or
    /// leaves it off entirely, and never half of each. The technician side is deliberately not
    /// modelled here — see StockAnalysisAsync for that.
    ///
    /// Internal rather than private so a test can hold it against ConsumptionRules.Effect: the
    /// consumption report is the outward half of this rule broken out by month and part, and if the
    /// two ever disagree on a movement type then one of the two reports is wrong about the shelf.</summary>
    internal static int WarehouseDelta(MovementType type, int qty, int shelfQty = 0)
    {
        // The shelf half of a row never touched the warehouse, so it is taken off the quantity before
        // the type is applied. A row made up entirely of shelf units therefore comes out at zero and
        // falls off this report altogether, which is correct: a machine kept off a finished job and
        // later issued to a technician was never in the warehouse at either end.
        // Clamped against the positive part only: the one type with a signed quantity is Adjustment,
        // which is a correction to the warehouse by hand and never carries a shelf quantity, so a
        // negative qty passes through untouched rather than being pulled towards zero.
        var warehouseQty = qty - Math.Clamp(shelfQty, 0, Math.Max(qty, 0));
        return type switch
        {
            MovementType.Receipt or MovementType.Return or MovementType.SaleReturn or MovementType.SaleUnsold
                or MovementType.ReplacementReturn => warehouseQty,
            MovementType.Adjustment => warehouseQty,   // stored already signed; a shrinkage is negative
            MovementType.Issue or MovementType.Replacement or MovementType.Sale => -warehouseQty,
            // The one type that bypasses the shelf arithmetic above, because it is the opposite shape:
            // the units were already on the shelf and only the warehouse's claim on them is being
            // given up. So the whole quantity comes off the warehouse, and ShelfQty is 0.
            MovementType.ShelfTransfer => -qty,
            // Consumption / ConsumptionReversal / Transfer are technician-side, as is
            // CustodyCorrection; ShelfIn is shelf-side.
            _ => 0,
        };
    }

    // ---------------------------------------------------------------- detailed stock analysis

    /// <summary>Where the stock went, in one answer: what the warehouse took in, what each technician
    /// was given, what they actually used, and what is still on them.
    ///
    /// Issued and used are different numbers and the gap is the point — a technician carrying six
    /// boards and using two is not a problem, a technician issued sixty and using two is. Consumed
    /// nets off ConsumptionReversal, because a completed job that was reverted hands the parts back
    /// and counting the original consumption alone reads as usage that never happened.
    ///
    /// Both halves come back in one payload whatever the caller is showing, because they are one
    /// window over one filter and splitting them into two round trips would let the two halves be
    /// read against different dates. <paramref name="segment"/> only picks which half an xlsx export
    /// writes — a workbook is one sheet, and the export should be the table on screen.</summary>
    private static async Task<Results<Ok<StockAnalysisDto>, FileContentHttpResult>> StockAnalysisAsync(
        AppDbContext db, DateTime? from, DateTime? to, long? technicianId, string? search, string? format,
        string? segment, CancellationToken ct)
    {
        var fromInc = from?.Date;
        var toEx = to?.Date.AddDays(1);

        var partsQ = db.Parts.AsNoTracking().AsQueryable();
        if (!string.IsNullOrWhiteSpace(search))
        {
            var v = search.Trim();
            partsQ = partsQ.Where(p => p.ItemCode.Contains(v) || p.Name.Contains(v));
        }
        var parts = await partsQ.Select(p => new { p.Id, p.ItemCode, p.Name, p.Unit }).ToListAsync(ct);
        var partById = parts.ToDictionary(p => p.Id);

        var movesQ = db.StockMovements.AsNoTracking().AsQueryable();
        if (fromInc is { } f) movesQ = movesQ.Where(m => m.CreatedAt >= f);
        if (toEx is { } t) movesQ = movesQ.Where(m => m.CreatedAt < t);
        var moves = await movesQ
            .Select(m => new { m.PartId, m.MovementType, m.Quantity, m.TechnicianId })
            .ToListAsync(ct);

        // What came onto the shelf over the window.
        var inward = moves
            .Where(m => m.MovementType == MovementType.Receipt && partById.ContainsKey(m.PartId))
            .GroupBy(m => m.PartId)
            .Select(g =>
            {
                var p = partById[g.Key];
                return new StockInwardRow(p.Id, p.ItemCode, p.Name, p.Unit, g.Sum(x => x.Quantity));
            })
            .OrderBy(x => x.ItemCode, StringComparer.OrdinalIgnoreCase)
            .ToList();

        // Technician side. Transfers are left out: they move stock between two technicians without
        // changing what the pair were issued or used, and attributing one would double-count it.
        var techMoves = moves.Where(m => m.TechnicianId is > 0 && partById.ContainsKey(m.PartId)
                                      && m.MovementType is MovementType.Issue
                                          or MovementType.Consumption or MovementType.ConsumptionReversal);
        if (technicianId is { } tid) techMoves = techMoves.Where(m => m.TechnicianId == tid);

        var cells = techMoves.GroupBy(m => (Tech: m.TechnicianId!.Value, m.PartId))
            .ToDictionary(g => g.Key, g => new
            {
                Issued = g.Where(x => x.MovementType == MovementType.Issue).Sum(x => x.Quantity),
                Consumed = g.Where(x => x.MovementType == MovementType.Consumption).Sum(x => x.Quantity)
                         - g.Where(x => x.MovementType == MovementType.ConsumptionReversal).Sum(x => x.Quantity),
            });

        // Current holdings, so a technician sitting on stock they were issued before the window still
        // appears. The window bounds movement, not inventory: what someone is holding is a fact about
        // now, and hiding it because it was issued in March is how it stops being counted at all.
        var holdings = await db.StockBalances.AsNoTracking()
            .Where(b => b.TechnicianId != StockBalance.Warehouse && b.OnHand != 0)
            .Select(b => new { b.TechnicianId, b.PartId, b.OnHand })
            .ToListAsync(ct);

        var keys = cells.Keys.ToHashSet();
        foreach (var h in holdings)
            if (partById.ContainsKey(h.PartId) && (technicianId is null || h.TechnicianId == technicianId))
                keys.Add((h.TechnicianId, h.PartId));

        var onHand = holdings.ToDictionary(h => (h.TechnicianId, h.PartId), h => h.OnHand);
        var techNames = await TechNamesAsync(db, ct);

        var technicians = keys.Select(k =>
            {
                var p = partById[k.PartId];
                var c = cells.GetValueOrDefault(k);
                return new TechStockRow(
                    k.Tech, techNames.GetValueOrDefault(k.Tech, $"#{k.Tech}"), p.Id, p.ItemCode, p.Name,
                    c?.Issued ?? 0, c?.Consumed ?? 0, onHand.GetValueOrDefault(k, 0));
            })
            .Where(r => r.Issued != 0 || r.Consumed != 0 || r.OnHand != 0)
            .OrderBy(r => r.TechnicianName, StringComparer.OrdinalIgnoreCase)
            .ThenBy(r => r.ItemCode, StringComparer.OrdinalIgnoreCase)
            .ToList();

        if (IsXlsx(format))
            return string.Equals(segment, "inward", StringComparison.OrdinalIgnoreCase)
                ? TypedResults.File(XlsxBuilder.Build("Inward stock",
                    new[] { "Item code", "Part", "Unit", "Received" },
                    inward.Select(x => (IReadOnlyList<object?>)new object?[] { x.ItemCode, x.PartName,
                        x.Unit, x.Received })),
                    XlsxMime, "stock-inward.xlsx")
                : TypedResults.File(XlsxBuilder.Build("Technician stock",
                    new[] { "Technician", "Item code", "Part", "Issued", "Used", "In hand" },
                    technicians.Select(x => (IReadOnlyList<object?>)new object?[] { x.TechnicianName, x.ItemCode,
                        x.PartName, x.Issued, x.Consumed, x.OnHand })),
                    XlsxMime, "stock-technicians.xlsx");

        return TypedResults.Ok(new StockAnalysisDto(inward, technicians));
    }

    // ---------------------------------------------------------------- helpers

    private const string XlsxMime = "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet";
    private static bool IsXlsx(string? format) => string.Equals(format, "xlsx", StringComparison.OrdinalIgnoreCase);

    /// <summary>The earlier of two instants, either of which may be missing.</summary>
    private static DateTime? Earliest(DateTime? a, DateTime? b)
        => a is null ? b : b is null ? a : (a <= b ? a : b);

    private static async Task<Dictionary<long, string>> TechNamesAsync(AppDbContext db, CancellationToken ct)
        => await db.Users.AsNoTracking().Select(u => new { u.Id, u.Username }).ToDictionaryAsync(x => x.Id, x => x.Username, ct);
}
