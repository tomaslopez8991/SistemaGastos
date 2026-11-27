using SistemaGastos.Application.Helpers;
using SistemaGastos.Application.Interfaces;
using SistemaGastos.Domain.Models;

internal static class UsdPesificationRegression
{
    private static void Check(bool condition, string name)
    { if (!condition) throw new Exception(name); Console.WriteLine("PASS " + name); }
    public static async Task RunAsync()
    {
        var today = new DateTime(2026, 10, 25);
        var ars = new Account { ID = 12, Name = "VISA ARS", Currency = "ARS", CreditCardFinancingAnnualRate = 36.5m,
            CreditCardFinancingVatRate = 21m, CreditCardStampTaxRate = 1.2m, DueDay = 10 };
        var usd = new Account { ID = 14, Name = "VISA USD", Currency = "USD", Balance = -80m };
        var past = new FixedExpense { ID = 1, CreditCardAccountID = 14, Currency = "USD", Amount = 60m,
            PaymentYearMonth = "2026-10", PaymentDay = 10, RolledOverDate = today };
        var source = new FixedExpense { ID = 2, CreditCardAccountID = 14, Currency = "USD", Amount = 80m,
            StatementPurchases = 20m, FinancedPrincipal = 60m, PaymentYearMonth = "2026-11", PaymentDay = 10, Active = true };
        var target = new FixedExpense { ID = 3, CreditCardAccountID = 12, Currency = "ARS", Amount = 50000m,
            StatementPurchases = 50000m, PaymentYearMonth = "2026-11", PaymentDay = 10, Active = true };
        var quotes = new Rates();
        var list = new List<FixedExpense> { past, source, target };
        Check(await CreditCardUsdPesificationHelper.ConvertOverdueAsync([ars, usd], list, quotes, today) == 1,
            "Overdue USD carried into next statement is converted once");
        Check(source.Amount == 20m && source.FinancedPrincipal == 0 && target.PesifiedUsdPrincipal == 60000m,
            "Only unpaid USD principal is moved; unexpired dollar purchases remain in USD");
        var interest = 1860m;
        var vat = 390.60m;
        var stamp = 747.01m;
        Check(target.Amount == 50000m + 60000m + interest + vat + stamp && target.FinancingInterest == interest,
            "Pesified principal is financed at ARS annual, VAT and stamp rates from its original due date");
        Check(quotes.LastDate == new DateTime(2026, 10, 10) && target.UsdPesificationDetails!.Contains("1000"),
            "Conversion freezes historical maturity exchange rate with an audit trail");
        var frozen = target.Amount;
        quotes.Historical = 9000m;
        Check(await CreditCardUsdPesificationHelper.ConvertOverdueAsync([ars, usd], list, quotes, today) == 0 && target.Amount == frozen,
            "Refreshing with another quote cannot reprice or duplicate an already converted principal");
        Check(usd.Balance == -20m && ars.Balance == -60000m,
            "Debt is reclassified between card currencies without a fictitious cash payment");
        var prior = new CreditCardProjectionHelper.StatementState(new FixedExpense { Currency = "ARS", Amount = 0,
            PaymentYearMonth = "2026-10", PaymentDay = 10 }, []);
        var reprojected = CreditCardProjectionHelper.ReprojectExistingStatement(ars, target, new DateTime(2026, 11, 1), prior, 1000m);
        Check(reprojected.PesifiedUsdPrincipal == 60000m && reprojected.FinancedPrincipal == 60000m
            && reprojected.Amount == frozen - 1000m + 600m,
            "Future reprojection preserves frozen pesification and discounts actual ARS payments");
        // Original ARS purchases gain 1.2% stamp in normal projection: 600 pesos.
        quotes.Historical = 1000m;
        var states = new Dictionary<int, CreditCardProjectionHelper.StatementState>
        {
            [12] = new(new FixedExpense { Amount = 50000m, Currency = "ARS", PaymentYearMonth = "2026-10", PaymentDay = 10 }, []),
            [14] = new(new FixedExpense { Amount = 30m, Currency = "USD", PaymentYearMonth = "2026-10", PaymentDay = 10 }, [])
        };
        await CreditCardUsdPesificationHelper.ConvertProjectedRemaindersAsync([ars, usd], states, quotes, today, 2000m);
        Check(states[12].Statement.Amount == 80000m && states[14].Statement.Amount == 0,
            "Forecast moves remaining USD to ARS using maturity quote rather than today's quote");
        var next = CreditCardProjectionHelper.ProjectNextStatement(ars, new DateTime(2026, 11, 1), 0, states[12]);
        Check(next.FinancedPrincipal == 80000m && next.FinancingInterest == 2480m,
            "Forecast charges ARS financing on combined unpaid peso principal without USD duplication");
        quotes.Historical = 0;
        source.FinancedPrincipal = 5m;
        source.Amount = 25m;
        var unchanged = source.Amount;
        try { await CreditCardUsdPesificationHelper.ConvertOverdueAsync([ars, usd], list, quotes, today); throw new Exception("Expected invalid historical quote"); }
        catch (InvalidOperationException) { }
        Check(source.Amount == unchanged && target.Amount == frozen,
            "Missing historical quote leaves the conversion balances unchanged");
        quotes.Historical = 1000m;
        var partial = new FixedExpense { ID = 20, CreditCardAccountID = 14, Currency = "USD", Amount = 50m,
            StatementPurchases = 20m, FinancedPrincipal = 60m, PaymentYearMonth = "2026-11", PaymentDay = 10 };
        var partialTarget = new FixedExpense { ID = 21, CreditCardAccountID = 12, Currency = "ARS", Amount = 0,
            StatementPurchases = 0, PaymentYearMonth = "2026-11", PaymentDay = 10 };
        await CreditCardUsdPesificationHelper.ConvertOverdueAsync([ars, usd], new List<FixedExpense> { past, partial, partialTarget }, quotes, today);
        Check(partial.Amount == 20m && partialTarget.PesifiedUsdPrincipal == 30000m,
            "USD partial payments reduce old principal before conversion, preserving new purchases");
        Check(past.Amount == 0 && target.UsdPesificationDetails!.Contains("ArchivedBalances"),
            "Previously rolled USD remainder cannot be charged again after pesification and stays in audit");
        await ProviderTestsAsync();
    }
    private static async Task ProviderTestsAsync()
    {
        using var cache = new Microsoft.Extensions.Caching.Memory.MemoryCache(new Microsoft.Extensions.Caching.Memory.MemoryCacheOptions());
        var network = new HistoricalResponses();
        using var http = new HttpClient(network);
        var provider = new SistemaGastos.Infraestructure.Services.DolarService(cache, http,
            new Microsoft.Extensions.Configuration.ConfigurationBuilder().Build());
        var date = new DateTime(2024, 1, 7);
        Check(await provider.GetDolarBolsaOnDateAsync(date) == 1000m && network.Calls == 2,
            "Historical provider uses previous published quote on a non-trading maturity date");
        Check(await provider.GetDolarBolsaOnDateAsync(date) == 1000m && network.Calls == 2,
            "Historical quotes are cached by maturity date independently from live FX");
    }
    private sealed class HistoricalResponses : HttpMessageHandler
    {
        public int Calls;
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Calls++;
            return Task.FromResult(Calls == 1 ? new HttpResponseMessage(System.Net.HttpStatusCode.NotFound)
                : new HttpResponseMessage(System.Net.HttpStatusCode.OK) { Content = new StringContent(
                    "{\"casa\":\"bolsa\",\"venta\":1000,\"fecha\":\"2024-01-05\"}") });
        }
    }
    private sealed class Rates : IDolarService
    {
        public decimal Historical = 1000m;
        public DateTime LastDate;
        public Task<decimal> GetDolarBolsaOnDateAsync(DateTime date) { LastDate = date; return Task.FromResult(Historical); }
        public Task<decimal> GetDolarBolsaAsync() => Task.FromResult(2000m);
        public Task<decimal> GetDolarTarjetaAsync() => Task.FromResult(2000m);
    }
}
