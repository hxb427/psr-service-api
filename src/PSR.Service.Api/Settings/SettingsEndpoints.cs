using System.Globalization;
using System.Security.Claims;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;
using PSR.Service.Api.Audit;
using PSR.Service.Api.Auth;
using PSR.Service.Api.Data;
using PSR.Service.Api.Data.Entities;

namespace PSR.Service.Api.Settings;

/// <summary><paramref name="InvoiceGenerationEnabled"/> governs SERVICE invoices and keeps its original
/// name so an older client reading this payload still gates the right thing.</summary>
public record AppSettingsDto(
    bool InvoiceGenerationEnabled, bool SaleInvoiceGenerationEnabled,
    string MinClientVersion, int DefaultWarrantyMonths,
    bool ServiceRecordEditEnabled = false,
    bool DocumentLineEditEnabled = true,
    string MinFieldPortalVersion = "0.0.0",
    /// <summary>What a field visit is charged for attendance, or null where the caller is not shown
    /// money at all — the one figure on this payload, so it follows the same rule every rate in the
    /// system does (<see cref="PricingVisibility"/>) rather than being the back door around it.</summary>
    decimal? FieldVisitCharge = null,
    /// <summary>What the first visit charge is called. Always sent, whoever is asking: a name is not
    /// money, and an older phone that reads only <see cref="FieldVisitCharge"/> simply ignores it.</summary>
    string? FieldVisitChargeName = null,
    /// <summary>The second visit charge, offered as an alternative to the first, projected exactly as
    /// the first is. 0 = not offered.</summary>
    decimal? FieldVisitCharge2 = null,
    string? FieldVisitCharge2Name = null);

/// <summary>Null fields are left untouched, which is what lets an older client that does not know about
/// the sale switch save the settings it does know without silently turning the other one off.</summary>
public record UpdateAppSettingsRequest(
    bool InvoiceGenerationEnabled, bool? SaleInvoiceGenerationEnabled,
    string? MinClientVersion, int? DefaultWarrantyMonths,
    bool? ServiceRecordEditEnabled = null,
    bool? DocumentLineEditEnabled = null,
    string? MinFieldPortalVersion = null,
    decimal? FieldVisitCharge = null,
    string? FieldVisitChargeName = null,
    decimal? FieldVisitCharge2 = null,
    string? FieldVisitCharge2Name = null);

/// <summary>One visit charge the phone may offer. <paramref name="Option"/> is the slot (1 or 2) — what a
/// request and a phone draft refer to — and never changes; the name and the amount are the office's to
/// change, which is why a visit snapshots both rather than remembering the slot.</summary>
public record FieldVisitChargeOption(int Option, string Name, decimal Amount);

/// <summary>The two visit charges' fixed facts. A visit bills at most one of them.</summary>
public static class FieldVisitChargeOptions
{
    public const string DefaultName1 = "Field visit charge";
    public const string DefaultName2 = "Additional machine charge";

    /// <summary>Printed in the label column of an 80-character-wide receipt row and read off a phone
    /// screen; anything longer is a sentence, not a name.</summary>
    public const int MaxNameLength = 60;

    /// <summary>Capped, not just floored. The first charge is added to every service entry by default,
    /// so a slipped decimal point does not show up as one odd bill — it shows up as a week of them.</summary>
    public const decimal MaxAmount = 100_000m;

    /// <summary>A trimmed name, or why it cannot be one. Null in = null out: the client did not send
    /// it, and the stored name stays.</summary>
    public static (string? name, string? error) NormalizeName(string? raw)
    {
        if (raw is null) return (null, null);
        var trimmed = raw.Trim();
        if (trimmed.Length == 0)
            return (null, "Each visit charge needs a name — it is what the technician picks and what the receipt prints.");
        if (trimmed.Length > MaxNameLength)
            return (null, $"A visit charge name can be at most {MaxNameLength} characters.");
        return (trimmed, null);
    }

    public static bool AmountInRange(decimal amount) => amount >= 0m && amount <= MaxAmount;
}

/// <summary>What a client — possibly one too old to log in — may learn anonymously: the version
/// floor that applies to it. Served on /app-version, which the version gate exempts.</summary>
public record AppVersionDto(string MinClientVersion);

/// <summary>Reads/writes admin feature toggles. Anyone authenticated can read (so clients can grey out
/// disabled actions); only admins can change them.</summary>
public class AppSettingsService(AppDbContext db)
{
    public async Task<bool> GetBoolAsync(string key, bool fallback, CancellationToken ct)
    {
        var v = await db.AppSettings.AsNoTracking().Where(s => s.Key == key).Select(s => s.Value).FirstOrDefaultAsync(ct);
        return v is null ? fallback : v.Equals("true", StringComparison.OrdinalIgnoreCase);
    }

    public async Task SetBoolAsync(string key, bool value, CancellationToken ct)
        => await SetStringAsync(key, value ? "true" : "false", ct);

    public async Task<string> GetStringAsync(string key, string fallback, CancellationToken ct)
    {
        var v = await db.AppSettings.AsNoTracking().Where(s => s.Key == key).Select(s => s.Value).FirstOrDefaultAsync(ct);
        return v ?? fallback;
    }

    public async Task SetStringAsync(string key, string value, CancellationToken ct)
    {
        var row = await db.AppSettings.FirstOrDefaultAsync(s => s.Key == key, ct);
        if (row is null) db.AppSettings.Add(new AppSetting { Key = key, Value = value });
        else row.Value = value;
        await db.SaveChangesAsync(ct);
    }

    public Task<bool> InvoiceGenerationEnabledAsync(CancellationToken ct)
        => GetBoolAsync(SettingKeys.InvoiceGenerationEnabled, true, ct);

    public Task<bool> SaleInvoiceGenerationEnabledAsync(CancellationToken ct)
        => GetBoolAsync(SettingKeys.SaleInvoiceGenerationEnabled, true, ct);

    public Task<string> MinClientVersionAsync(CancellationToken ct)
        => GetStringAsync(SettingKeys.MinClientVersion, "0.0.0", ct);

    /// <summary>The Android field portal's own floor. Separate row from the desktop floor because the
    /// two apps are numbered independently.</summary>
    public Task<string> MinFieldPortalVersionAsync(CancellationToken ct)
        => GetStringAsync(SettingKeys.MinFieldPortalVersion, "0.0.0", ct);

    public async Task<int> GetIntAsync(string key, int fallback, CancellationToken ct)
    {
        var v = await db.AppSettings.AsNoTracking().Where(s => s.Key == key).Select(s => s.Value).FirstOrDefaultAsync(ct);
        return int.TryParse(v, out var i) ? i : fallback;
    }

    public Task<int> DefaultWarrantyMonthsAsync(CancellationToken ct)
        => GetIntAsync(SettingKeys.DefaultWarrantyMonths, 0, ct);

    /// <summary>Parsed invariantly, because this is a stored decimal and not something a human typed
    /// in their locale: a row written as "250.00" must read back the same on a server set to a comma
    /// decimal separator. An unparseable row reads as the fallback rather than throwing — a corrupt
    /// setting should cost the feature, not every request that touches settings.</summary>
    public async Task<decimal> GetDecimalAsync(string key, decimal fallback, CancellationToken ct)
    {
        var v = await db.AppSettings.AsNoTracking().Where(s => s.Key == key).Select(s => s.Value).FirstOrDefaultAsync(ct);
        return decimal.TryParse(v, NumberStyles.Number, CultureInfo.InvariantCulture, out var d) ? d : fallback;
    }

    /// <summary>What the shop charges for attending a field visit. 0 — the default — means it does
    /// not, and an estate that has never been told about this keeps billing exactly as it did.</summary>
    public Task<decimal> FieldVisitChargeAsync(CancellationToken ct)
        => GetDecimalAsync(SettingKeys.FieldVisitCharge, 0m, ct);

    /// <summary>The second visit charge — the alternative to the first. 0 by default, so the phone does
    /// not offer it until the office has put a figure on it.</summary>
    public Task<decimal> FieldVisitCharge2Async(CancellationToken ct)
        => GetDecimalAsync(SettingKeys.FieldVisitCharge2, 0m, ct);

    /// <summary>A stored name, or the default where there is none. A blank row reads as the default
    /// too: the update endpoint refuses to write one, but a name printed as nothing on a receipt is
    /// worse than one somebody did not choose.</summary>
    private async Task<string> NameAsync(string key, string fallback, CancellationToken ct)
    {
        var v = await GetStringAsync(key, fallback, ct);
        return string.IsNullOrWhiteSpace(v) ? fallback : v.Trim();
    }

    public Task<string> FieldVisitChargeNameAsync(CancellationToken ct)
        => NameAsync(SettingKeys.FieldVisitChargeName, FieldVisitChargeOptions.DefaultName1, ct);

    public Task<string> FieldVisitCharge2NameAsync(CancellationToken ct)
        => NameAsync(SettingKeys.FieldVisitCharge2Name, FieldVisitChargeOptions.DefaultName2, ct);

    /// <summary>The visit charge a visit asked for, as it stands right now — or null for a slot that
    /// does not exist. Not filtered on a zero amount: a visit charged at a figure the office has since
    /// set to nil is recorded as charged at nil, exactly as the single charge always was.</summary>
    public async Task<FieldVisitChargeOption?> FieldVisitChargeOptionAsync(int option, CancellationToken ct)
        => option switch
        {
            1 => new FieldVisitChargeOption(1, await FieldVisitChargeNameAsync(ct), await FieldVisitChargeAsync(ct)),
            2 => new FieldVisitChargeOption(2, await FieldVisitCharge2NameAsync(ct), await FieldVisitCharge2Async(ct)),
            _ => null,
        };

    /// <summary>Defaults OFF. Rewriting what a booked record says about a machine is a correction
    /// tool, so an estate that has never heard of it must not silently have it switched on.</summary>
    public Task<bool> ServiceRecordEditEnabledAsync(CancellationToken ct)
        => GetBoolAsync(SettingKeys.ServiceRecordEditEnabled, false, ct);

    /// <summary>Defaults ON, unlike the record-edit switch: hand-pricing a unit on the generate form is
    /// how the old app has always billed, so an estate that has not been told about this must keep
    /// working exactly as it did. Turning it off is what tightens billing, not turning it on.</summary>
    public Task<bool> DocumentLineEditEnabledAsync(CancellationToken ct)
        => GetBoolAsync(SettingKeys.DocumentLineEditEnabled, true, ct);
}

public static class SettingsEndpoints
{
    public static IEndpointRouteBuilder MapSettingsEndpoints(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/settings").WithTags("settings").RequireAuthorization();
        group.MapGet("/", GetAsync);
        group.MapPut("/", UpdateAsync).RequireAuthorization("SettingsManage");

        // Anonymous on purpose: a client below the floor can't authenticate (login is gated too),
        // yet still needs to learn which version it must update to.
        app.MapGet("/app-version", AppVersionAsync).WithTags("settings");
        return app;
    }

    /// <summary>The floor that applies to the caller, picked by the same X-Client-Id rule the gate
    /// uses: a client that has just been turned away asks this to learn which version it needs, and
    /// has to be told its own floor rather than the desktop one. No id sent = the desktop floor, which
    /// is what every WPF build already in the field expects.</summary>
    private static async Task<Ok<AppVersionDto>> AppVersionAsync(
        AppSettingsService settings, HttpContext http, CancellationToken ct)
    {
        var clientId = http.Request.Headers[ClientVersionGate.ClientIdHeaderName].FirstOrDefault();
        var floor = await settings.GetStringAsync(ClientVersionGate.SettingKeyFor(clientId), "0.0.0", ct);
        return TypedResults.Ok(new AppVersionDto(floor));
    }

    // The field portal reads the visit charges to quote the visit, so a technician must see them —
    // which PricingScope.Quoting already allows. The roles that see no money anywhere (store_manager,
    // accounts, inward) do not get a rate handed to them by way of the settings payload.
    private static async Task<Ok<AppSettingsDto>> GetAsync(
        AppSettingsService settings, ClaimsPrincipal user, CancellationToken ct)
        => TypedResults.Ok(await ReadAsync(settings, PricingVisibility.SellingRates(user), ct));

    /// <summary>The payload as stored. Both the read and the save answer with this, so a figure the
    /// server reformatted or refused shows up on the client as what is actually held.</summary>
    private static async Task<AppSettingsDto> ReadAsync(
        AppSettingsService settings, bool showMoney, CancellationToken ct)
        => new(
            await settings.InvoiceGenerationEnabledAsync(ct),
            await settings.SaleInvoiceGenerationEnabledAsync(ct),
            await settings.MinClientVersionAsync(ct),
            await settings.DefaultWarrantyMonthsAsync(ct),
            await settings.ServiceRecordEditEnabledAsync(ct),
            await settings.DocumentLineEditEnabledAsync(ct),
            await settings.MinFieldPortalVersionAsync(ct),
            FieldVisitCharge: showMoney ? await settings.FieldVisitChargeAsync(ct) : null,
            FieldVisitChargeName: await settings.FieldVisitChargeNameAsync(ct),
            FieldVisitCharge2: showMoney ? await settings.FieldVisitCharge2Async(ct) : null,
            FieldVisitCharge2Name: await settings.FieldVisitCharge2NameAsync(ct));

    private static async Task<Results<Ok<AppSettingsDto>, BadRequest<string>>> UpdateAsync(
        [FromBody] UpdateAppSettingsRequest req, ClaimsPrincipal user,
        AppSettingsService settings, AppDbContext db, IAuditService audit, IMemoryCache cache,
        HttpContext http, CancellationToken ct)
    {
        // Null = older client that doesn't know the field; leave the floor untouched.
        // Empty = clear the floor. Anything else must parse, or a typo like "1..2" would
        // lock every client out of the API at once.
        static bool TryNormalizeFloor(string? raw, out string? normalized, out string? error)
        {
            normalized = null;
            error = null;
            if (raw is null) return true;

            var trimmed = raw.Trim();
            if (trimmed.Length == 0) { normalized = "0.0.0"; return true; }
            if (ClientVersionGate.TryParse(trimmed, out var parsed)) { normalized = parsed.ToString(3); return true; }

            error = $"'{raw}' is not a valid version. Use the x.y.z form, e.g. 1.2.0.";
            return false;
        }

        if (!TryNormalizeFloor(req.MinClientVersion, out var minToStore, out var minError))
            return TypedResults.BadRequest(minError!);
        if (!TryNormalizeFloor(req.MinFieldPortalVersion, out var fieldMinToStore, out var fieldMinError))
            return TypedResults.BadRequest(fieldMinError!);

        // Null = older client that doesn't send the field. Negative is meaningless, and an absurd
        // figure would silently mark decade-old machines in warranty, so cap it at 50 years.
        if (req.DefaultWarrantyMonths is { } dwm && (dwm < 0 || dwm > 600))
            return TypedResults.BadRequest("Default warranty months must be between 0 and 600 (0 = no fallback).");

        // Capped, not just floored — see FieldVisitChargeOptions.MaxAmount.
        if (req.FieldVisitCharge is { } fvc && !FieldVisitChargeOptions.AmountInRange(fvc))
            return TypedResults.BadRequest("The field visit charge must be between 0 and 1,00,000 (0 = no charge).");
        if (req.FieldVisitCharge2 is { } fvc2 && !FieldVisitChargeOptions.AmountInRange(fvc2))
            return TypedResults.BadRequest("The second visit charge must be between 0 and 1,00,000 (0 = not offered).");
        var (visitName1, visitName1Error) = FieldVisitChargeOptions.NormalizeName(req.FieldVisitChargeName);
        if (visitName1Error is not null) return TypedResults.BadRequest(visitName1Error);
        var (visitName2, visitName2Error) = FieldVisitChargeOptions.NormalizeName(req.FieldVisitCharge2Name);
        if (visitName2Error is not null) return TypedResults.BadRequest(visitName2Error);
        // Against what the pair will be AFTER this save, not just what was sent: renaming one to what
        // the other is already called is the same clash as sending both. The technician picks between
        // them by name, and the receipt prints the name — two alike would bill one and say the other.
        if (visitName1 is not null || visitName2 is not null)
        {
            var after1 = visitName1 ?? await settings.FieldVisitChargeNameAsync(ct);
            var after2 = visitName2 ?? await settings.FieldVisitCharge2NameAsync(ct);
            if (string.Equals(after1, after2, StringComparison.OrdinalIgnoreCase))
                return TypedResults.BadRequest("The two visit charges need different names — the technician picks between them by name.");
        }

        // Managers may work the invoice switches, not the two settings that reach past billing: the
        // version floor can lock every client out of the API, and the warranty default silently
        // changes what the whole estate calls in-warranty. Compared against what is stored rather
        // than rejected on presence — the console posts every field on each save, so a manager
        // re-sending today's values must not be treated as an attempt to change them.
        var isAdmin = user.IsInRole(RoleNames.Admin);
        if (!isAdmin)
        {
            if (minToStore is not null && minToStore != await settings.MinClientVersionAsync(ct))
                return TypedResults.BadRequest("Only an admin can change the minimum allowed app version.");
            if (fieldMinToStore is not null && fieldMinToStore != await settings.MinFieldPortalVersionAsync(ct))
                return TypedResults.BadRequest("Only an admin can change the minimum allowed field portal version.");
            if (req.DefaultWarrantyMonths is { } wanted && wanted != await settings.DefaultWarrantyMonthsAsync(ct))
                return TypedResults.BadRequest("Only an admin can change the default warranty length.");
            // Also admin-only: this one decides whether managers and supervisors may rewrite booked
            // records at all, so it cannot be a switch those same roles can flip for themselves.
            if (req.ServiceRecordEditEnabled is { } wantedEdit && wantedEdit != await settings.ServiceRecordEditEnabledAsync(ct))
                return TypedResults.BadRequest("Only an admin can turn service record editing on or off.");
        }

        await settings.SetBoolAsync(SettingKeys.InvoiceGenerationEnabled, req.InvoiceGenerationEnabled, ct);
        if (req.SaleInvoiceGenerationEnabled is { } saleFlag)
            await settings.SetBoolAsync(SettingKeys.SaleInvoiceGenerationEnabled, saleFlag, ct);
        // Same tier as the two invoice switches — a billing control a manager may work — and null from
        // an older client leaves it alone rather than reading as "off".
        if (req.DocumentLineEditEnabled is { } lineEditFlag)
            await settings.SetBoolAsync(SettingKeys.DocumentLineEditEnabled, lineEditFlag, ct);
        // A manager's to set, like the invoice switches: it is a price the shop quotes, not a control
        // over what other people are allowed to do. Written invariantly so the stored row reads back
        // the same whatever the server's locale — see GetDecimalAsync.
        if (req.FieldVisitCharge is { } visitCharge)
            await settings.SetStringAsync(SettingKeys.FieldVisitCharge,
                visitCharge.ToString("0.##", CultureInfo.InvariantCulture), ct);
        // The second charge and both names sit at the same tier as the first: prices the shop quotes,
        // and what they are called on the receipt.
        if (req.FieldVisitCharge2 is { } visitCharge2)
            await settings.SetStringAsync(SettingKeys.FieldVisitCharge2,
                visitCharge2.ToString("0.##", CultureInfo.InvariantCulture), ct);
        if (visitName1 is not null)
            await settings.SetStringAsync(SettingKeys.FieldVisitChargeName, visitName1, ct);
        if (visitName2 is not null)
            await settings.SetStringAsync(SettingKeys.FieldVisitCharge2Name, visitName2, ct);
        if (req.DefaultWarrantyMonths is { } months && isAdmin)
            await settings.SetStringAsync(SettingKeys.DefaultWarrantyMonths, months.ToString(), ct);
        if (req.ServiceRecordEditEnabled is { } editFlag && isAdmin)
            await settings.SetBoolAsync(SettingKeys.ServiceRecordEditEnabled, editFlag, ct);
        if (isAdmin && (minToStore is not null || fieldMinToStore is not null))
        {
            if (minToStore is not null)
                await settings.SetStringAsync(SettingKeys.MinClientVersion, minToStore, ct);
            if (fieldMinToStore is not null)
                await settings.SetStringAsync(SettingKeys.MinFieldPortalVersion, fieldMinToStore, ct);
            // The gate caches each floor for 60s; evicting makes a raise bite immediately.
            ClientVersionGate.EvictCachedFloors(cache);
        }

        user.TryGetUserId(out var uid);
        audit.Log(uid, "settings.update", "app_settings", null,
            details: $"{SettingKeys.InvoiceGenerationEnabled}={req.InvoiceGenerationEnabled}"
                   + (req.SaleInvoiceGenerationEnabled is { } sf ? $", {SettingKeys.SaleInvoiceGenerationEnabled}={sf}" : "")
                   + (req.DocumentLineEditEnabled is { } le ? $", {SettingKeys.DocumentLineEditEnabled}={le}" : "")
                   + (minToStore is not null ? $", {SettingKeys.MinClientVersion}={minToStore}" : "")
                   + (fieldMinToStore is not null ? $", {SettingKeys.MinFieldPortalVersion}={fieldMinToStore}" : "")
                   + (req.DefaultWarrantyMonths is { } d ? $", {SettingKeys.DefaultWarrantyMonths}={d}" : "")
                   + (req.ServiceRecordEditEnabled is { } e ? $", {SettingKeys.ServiceRecordEditEnabled}={e}" : "")
                   + (req.FieldVisitCharge is { } v ? $", {SettingKeys.FieldVisitCharge}={v:0.##}" : "")
                   + (visitName1 is not null ? $", {SettingKeys.FieldVisitChargeName}={visitName1}" : "")
                   + (req.FieldVisitCharge2 is { } v2 ? $", {SettingKeys.FieldVisitCharge2}={v2:0.##}" : "")
                   + (visitName2 is not null ? $", {SettingKeys.FieldVisitCharge2Name}={visitName2}" : ""),
            ip: http.GetIp());
        await db.SaveChangesAsync(ct);

        // Money not projected here: only Admin and Manager reach this endpoint at all, and both see it.
        return TypedResults.Ok(await ReadAsync(settings, showMoney: true, ct));
    }
}
