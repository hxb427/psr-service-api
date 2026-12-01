using PSR.Service.Api.Data.Entities;

namespace PSR.Service.Api.Reference;

/// <summary>Rules for the two rate cards. <see cref="ServiceChargeKind"/> explains why there are two
/// and why they share a table.</summary>
internal static class ServiceChargeKinds
{
    /// <summary>Reads the card name a client sent. Accepts "InHouse", "in_house", "in-house" and
    /// "inhouse" the same way, and "field" in any case, so each client can use its own spelling.
    /// Anything else is refused rather than guessed at: listing the wrong card shows a technician the
    /// wrong prices.</summary>
    public static bool TryParse(string? value, out ServiceChargeKind kind)
    {
        switch (string.Concat((value ?? "").Where(char.IsLetter)).ToLowerInvariant())
        {
            case "inhouse": kind = ServiceChargeKind.InHouse; return true;
            case "field": kind = ServiceChargeKind.Field; return true;
            default: kind = default; return false;
        }
    }

    /// <summary>The card a caller gets when it does not name one. This is how the list follows the
    /// login: a field technician gets the field card, everyone else gets the in-house card.
    ///
    /// Defaulting by account rather than by client means the field portal app, which has never sent a
    /// kind, shows field technicians the field card without needing a new build. The desktop app names
    /// the card it wants on every call, so this default never decides what the office sees.
    ///
    /// The account flag decides, not the <c>technician</c> role. Bench and production staff hold that
    /// role too.</summary>
    public static ServiceChargeKind DefaultFor(bool isFieldTechnician) =>
        isFieldTechnician ? ServiceChargeKind.Field : ServiceChargeKind.InHouse;

    /// <summary>Why a charge cannot go on a bench job, or null when it can.
    ///
    /// A service job is bench work, and its lines go onto a PI and an invoice, so it is billed from
    /// the in-house card even when the technician holding the job is a field technician. A field
    /// charge on a bench job would bill a bench repair at the field price.
    ///
    /// There is no matching rule on a field visit, which accepts a charge from either card. That
    /// follows the same reasoning as a visit accepting a retired charge: the phone works from drafts
    /// that may be several days old. A draft saved before the field card existed holds in-house ids,
    /// and the technician has already quoted those prices to the customer.</summary>
    public static string? RefuseOnBenchJob(ServiceCharge charge) =>
        charge.Kind == ServiceChargeKind.InHouse
            ? null
            : $"'{charge.Name}' is a field service charge, billed on field visits only. "
              + "Pick a charge from the in-house list.";

    /// <summary>The card's name in a sentence, for messages and the audit log.</summary>
    public static string Label(ServiceChargeKind kind) =>
        kind == ServiceChargeKind.Field ? "field" : "in-house";
}
