using Framework.Documents;
using Framework.Metadata;
using Framework.Persistence;
using Framework.Security;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Apps.Erp.Hooks;

public static class IndonesiaHolidaySeeder
{
    public static async Task EnsureYearAsync(IServiceProvider sp, string tenant, int year, ILogger logger, CancellationToken ct = default)
    {
        var store = sp.GetRequiredService<IDocumentStore>();
        var docs = sp.GetRequiredService<DocumentService>();
        var masters = new Masters(store, tenant);
        var name = $"Libur Nasional Indonesia {year}";

        var existing = await masters.GetAsync("HolidayList", name, ct)
            ?? (await masters.QueryAsync("HolidayList",
                [new FilterClause("from_date", "<=", D.Iso(new DateOnly(year, 1, 1))),
                 new FilterClause("to_date", ">=", D.Iso(new DateOnly(year, 12, 31)))],
                ct, take: 1)).FirstOrDefault();
        if (existing is not null)
        {
            WarnPendingDates(existing, tenant, year, logger);
            await HolidayDates.RemindAsync(sp, tenant, existing, ct);
            return;
        }

        var holidays = BuildHolidays(year);
        var list = await docs.InsertAsync(UserContext.System(tenant), "HolidayList", new Dictionary<string, object?>
        {
            ["holiday_list_name"] = name,
            ["from_date"] = D.Iso(new DateOnly(year, 1, 1)),
            ["to_date"] = D.Iso(new DateOnly(year, 12, 31)),
            ["weekly_off"] = "Saturday & Sunday",
            ["holidays"] = holidays,
        }, $"Seeded Indonesian public holidays for {year}", ct);

        WarnPendingDates(list, tenant, year, logger);
        await HolidayDates.RemindAsync(sp, tenant, list, ct);
    }

    private static List<Dictionary<string, object?>> BuildHolidays(int year)
    {
        var holidays = new List<Dictionary<string, object?>>();

        void AddFixed(int month, int day, string description) =>
            holidays.Add(Holiday(D.Iso(new DateOnly(year, month, day)), description));

        void AddCalendarBased(string description) => holidays.Add(Holiday(null, description));

        AddFixed(1, 1, "Tahun Baru Masehi");
        AddCalendarBased("Isra Mikraj Nabi Muhammad SAW");
        AddCalendarBased("Tahun Baru Imlek");
        AddCalendarBased("Hari Suci Nyepi (Tahun Baru Saka)");
        AddCalendarBased("Hari Raya Idul Fitri (Hari Pertama)");
        AddCalendarBased("Hari Raya Idul Fitri (Hari Kedua)");
        AddCalendarBased("Wafat Yesus Kristus (Jumat Agung)");
        AddCalendarBased("Hari Raya Paskah");
        AddFixed(5, 1, "Hari Buruh Internasional");
        AddCalendarBased("Kenaikan Yesus Kristus");
        AddCalendarBased("Hari Raya Idul Adha");
        AddCalendarBased("Hari Raya Waisak");
        AddFixed(6, 1, "Hari Lahir Pancasila");
        AddCalendarBased("Tahun Baru Islam");
        AddFixed(8, 17, "Hari Kemerdekaan Republik Indonesia");
        AddCalendarBased("Maulid Nabi Muhammad SAW");
        AddFixed(12, 25, "Hari Raya Natal");

        return holidays;
    }

    private static Dictionary<string, object?> Holiday(string? date, string description) => new()
    {
        ["holiday_date"] = date,
        ["description"] = description,
        ["holiday_type"] = "Public holiday",
    };

    private static void WarnPendingDates(Document list, string tenant, int year, ILogger logger)
    {
        var pending = list.Data.Rows("holidays")
            .Where(row => row.Date("holiday_date") is null)
            .Select(row => row.Str("description"))
            .Where(description => description is not null)
            .ToArray();

        if (pending.Length > 0)
            logger.LogWarning(
                "Holiday list {HolidayList} for tenant {Tenant} has public holidays with dates to be confirmed by an administrator for {Year}: {Holidays}.",
                list.Name, tenant, year, string.Join(", ", pending));
    }
}
