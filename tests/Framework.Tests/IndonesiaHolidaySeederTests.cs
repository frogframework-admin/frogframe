using Apps.Erp;
using Apps.Erp.Hooks;
using Framework.Documents;
using Framework.Hooks;
using Framework.Metadata;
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

    [Test]
    public async Task Holidays_without_a_date_are_reported_until_they_are_filled_in()
    {
        await using var provider = BuildErpProvider();
        var (docs, store, _) = await MatrixSetupAsync(provider);
        var sys = UserContext.System("acme");
        var year = MatrixToday.Year;
        var check = new HolidayDatesAdminCheck(store, TimeProvider.System);

        // MatrixSetup may bring a list of its own; only the seeded one has holidays without a date.
        foreach (var l in (await docs.ListAsync(sys, "HolidayList", new ListRequest())).Items) await docs.DeleteAsync(sys, "HolidayList", (string)l["name"]!, (await docs.GetAsync(sys, "HolidayList", (string)l["name"]!)).Version);
        await IndonesiaHolidaySeeder.EnsureYearAsync(provider, "acme", year, NullLogger.Instance);
        var name = $"Libur Nasional Indonesia {year}";
        var finding = (await check.RunAsync(sys)).Single();
        Assert.Equal((12, $"/app/HolidayList/{Uri.EscapeDataString(name)}"), (finding.Count, finding.Href), "twelve holidays wait for a date");

        var list = await docs.GetAsync(sys, "HolidayList", name);

        // HR gets one notification a month, however often the application starts.
        var hr = new UserContext("hr1", "HR", "acme", new HashSet<string> { ErpRoles.HrTimeAttendance, ErpRoles.HrAdmin }, new Dictionary<string, string>());
        var inbox = new InMemoryNotificationStore();
        await using var hosted = new ServiceCollection().AddSingleton<IUserDirectory>(new TaxUsers(hr)).AddSingleton<INotificationStore>(inbox).BuildServiceProvider();
        await HolidayDates.RemindAsync(hosted, "acme", list, CancellationToken.None);
        await HolidayDates.RemindAsync(hosted, "acme", list, CancellationToken.None);
        Assert.Equal(1, inbox.ForUser("acme", "hr1").Count, "one notification");

        // Saving the list with open dates is allowed but says so.
        var saving = new HookContext { User = sys, Meta = provider.GetRequiredService<IMetadataProvider>().Current.Get("HolidayList"), Doc = list, Lookup = null!, Docs = null!, Events = [] };
        await new HolidayListHook().BeforeValidateAsync(saving, CancellationToken.None);
        Assert.True(saving.Messages.Single().StartsWith("12 holidays have no date yet", StringComparison.Ordinal), "warning while saving");

        var day = new DateOnly(year, 3, 1);
        var rows = list.Data.Rows("holidays").Select(r => new Dictionary<string, object?>(r)).ToList();
        foreach (var r in rows.Where(r => r["holiday_date"] is null)) { r["holiday_date"] = day.ToString("yyyy-MM-dd"); day = day.AddDays(1); }
        await docs.UpdateAsync(sys, "HolidayList", name, list.Version, new Dictionary<string, object?> { ["holidays"] = rows });
        Assert.Equal(0, (await check.RunAsync(sys)).Count, "nothing to report once every date is filled in");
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
