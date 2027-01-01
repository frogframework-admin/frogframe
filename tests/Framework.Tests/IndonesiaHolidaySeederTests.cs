using Apps.Erp.Hooks;
using Framework.Documents;
using Framework.Persistence;
using Framework.Security;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

sealed partial class Tests
{
    [Test]
    public async Task IndonesiaHolidaySeeder_creates_fixed_dates_and_unresolved_calendar_dates_once()
    {
        await using var provider = BuildErpProvider();
        var docs = provider.GetRequiredService<DocumentService>();
        var sys = UserContext.System("acme");
        var logger = new CapturingLogger();
        const int year = 2027;

        await IndonesiaHolidaySeeder.EnsureYearAsync(provider, "acme", year, logger);
        var list = await docs.GetAsync(sys, "HolidayList", $"Libur Nasional Indonesia {year}");
        Assert.True(list is not null, "annual Indonesian holiday list created");

        var holidays = (IEnumerable<Dictionary<string, object?>>)list!.Data["holidays"]!;
        var rows = holidays.ToList();
        Assert.Equal(17, rows.Count, "national holidays included");
        Assert.Equal($"{year}-01-01", rows.Single(row => (string)row["description"]! == "Tahun Baru Masehi")["holiday_date"], "fixed date populated");
        Assert.Equal($"{year}-05-01", rows.Single(row => (string)row["description"]! == "Hari Buruh Internasional")["holiday_date"], "Labor Day populated");
        Assert.Equal($"{year}-06-01", rows.Single(row => (string)row["description"]! == "Hari Lahir Pancasila")["holiday_date"], "Pancasila Day populated");
        Assert.Equal($"{year}-08-17", rows.Single(row => (string)row["description"]! == "Hari Kemerdekaan Republik Indonesia")["holiday_date"], "Independence Day populated");
        Assert.Equal($"{year}-12-25", rows.Single(row => (string)row["description"]! == "Hari Raya Natal")["holiday_date"], "Christmas populated");
        Assert.True(rows.Where(row => (string)row["description"]! == "Hari Raya Idul Fitri (Hari Pertama)"
            || (string)row["description"]! == "Hari Raya Waisak").All(row => row["holiday_date"] is null), "calendar-based dates left blank");
        Assert.True(logger.Warnings.Any(warning => warning.Contains("Tahun Baru Imlek", StringComparison.Ordinal)), "pending dates are logged as a warning");

        await IndonesiaHolidaySeeder.EnsureYearAsync(provider, "acme", year, NullLogger.Instance);
        var unchanged = await docs.GetAsync(sys, "HolidayList", $"Libur Nasional Indonesia {year}");
        Assert.Equal(list.Version, unchanged!.Version, "existing year is not rewritten");
    }

    [Test]
    public async Task IndonesiaHolidaySeeder_does_not_create_a_second_list_when_tenant_has_a_list_for_year()
    {
        await using var provider = BuildErpProvider();
        var docs = provider.GetRequiredService<DocumentService>();
        var store = provider.GetRequiredService<IDocumentStore>();
        var sys = UserContext.System("acme");
        const int year = 2027;

        var existing = await docs.InsertAsync(sys, "HolidayList", new Dictionary<string, object?>
        {
            ["holiday_list_name"] = "Company Calendar 2027",
            ["from_date"] = $"{year}-01-01",
            ["to_date"] = $"{year}-12-31",
            ["holidays"] = new List<Dictionary<string, object?>>(),
        });

        await IndonesiaHolidaySeeder.EnsureYearAsync(provider, "acme", year, NullLogger.Instance);
        Assert.True(await store.GetAsync("acme", "HolidayList", $"Libur Nasional Indonesia {year}") is null, "covered year does not create another list");
        Assert.True(await store.GetAsync("acme", "HolidayList", existing.Name) is not null, "existing list remains intact");
    }

    private sealed class CapturingLogger : ILogger
    {
        public List<string> Warnings { get; } = [];
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel logLevel) => logLevel >= LogLevel.Warning;
        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            if (logLevel == LogLevel.Warning) Warnings.Add(formatter(state, exception));
        }
    }
}
