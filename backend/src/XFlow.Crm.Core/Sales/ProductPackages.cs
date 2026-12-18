namespace XFlow.Crm.Core.Sales;

/// <summary>Pure rules of product packages / editions (e.g. HrOnline Basic / Standard / Enterprise).</summary>
public static class ProductPackageRules
{
    public const int MaxModules = 200;
    public const int MaxUsersLimit = 1_000_000;

    /// <summary>Item types a quotation line may have when it references a package: the licence (expands into modules) or its maintenance.</summary>
    public static readonly string[] LineItemTypes = { SalesItemTypes.License, SalesItemTypes.Maintenance };

    /// <summary>Field errors of a package version's content (user tier, price, maintenance %). Empty = valid.</summary>
    public static Dictionary<string, string> ValidateVersion(int? minUsers, int? maxUsers, decimal? listPrice, string? currency, decimal? maintenancePercent,
        int moduleCount)
    {
        var e = new Dictionary<string, string>();
        if (minUsers is < 1 or > MaxUsersLimit) e["minUsers"] = $"minUsers must be within 1..{MaxUsersLimit}.";
        if (maxUsers is < 1 or > MaxUsersLimit) e["maxUsers"] = $"maxUsers must be within 1..{MaxUsersLimit}.";
        else if (maxUsers is not null && minUsers is not null && maxUsers < minUsers) e["maxUsers"] = "maxUsers must be greater than or equal to minUsers.";
        if (listPrice is null) e["listPrice"] = "listPrice is required.";
        else if (listPrice < 0) e["listPrice"] = "listPrice must be >= 0.";
        else if (decimal.Round(listPrice.Value, 2) != listPrice.Value) e["listPrice"] = "listPrice may have at most 2 decimals.";
        if (currency is null || !System.Text.RegularExpressions.Regex.IsMatch(currency, "^[A-Z]{3}$")) e["currency"] = "currency must be an ISO 4217 code (e.g. VND).";
        if (maintenancePercent is < 0 or > 100) e["maintenancePercent"] = "maintenancePercent must be within 0..100.";
        if (moduleCount == 0) e["moduleIds"] = "A package contains at least one module.";
        else if (moduleCount > MaxModules) e["moduleIds"] = $"A package contains at most {MaxModules} modules.";
        return e;
    }

    /// <summary>"1–50 người dùng", "từ 51 người dùng", "tối đa 50 người dùng", "không giới hạn".</summary>
    public static string TierLabel(int? minUsers, int? maxUsers, string lang = "vi") => (minUsers, maxUsers, lang) switch
    {
        (null, null, "en") => "unlimited users",
        (null, null, _) => "không giới hạn người dùng",
        (null, { } max, "en") => $"up to {max} users",
        (null, { } max, _) => $"tối đa {max} người dùng",
        ({ } min, null, "en") => $"from {min} users",
        ({ } min, null, _) => $"từ {min} người dùng",
        ({ } min, { } max, "en") => $"{min}–{max} users",
        ({ } min, { } max, _) => $"{min}–{max} người dùng",
    };

    /// <summary>Unit price of a package line: the list price for the licence, list price × maintenance % for the maintenance line (rounded to 0 decimals for VND).</summary>
    public static decimal? LinePrice(string itemType, decimal listPrice, decimal? maintenancePercent, string currency)
    {
        if (itemType == SalesItemTypes.License) return listPrice;
        if (itemType != SalesItemTypes.Maintenance || maintenancePercent is null) return null;
        return decimal.Round(listPrice * maintenancePercent.Value / 100m, currency == "VND" ? 0 : 2, MidpointRounding.AwayFromZero);
    }

    /// <summary>Whether the package content changed (a new immutable version is created only then).</summary>
    public static bool ContentChanged(int? oldMin, int? oldMax, decimal oldPrice, string oldCurrency, decimal? oldMaint, IEnumerable<long> oldModules,
        int? newMin, int? newMax, decimal newPrice, string newCurrency, decimal? newMaint, IEnumerable<long> newModules) =>
        oldMin != newMin || oldMax != newMax || oldPrice != newPrice || oldCurrency != newCurrency || oldMaint != newMaint
        || !oldModules.OrderBy(x => x).SequenceEqual(newModules.Distinct().OrderBy(x => x));
}
