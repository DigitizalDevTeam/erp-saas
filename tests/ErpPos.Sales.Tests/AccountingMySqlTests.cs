using ErpPos.Accounting.Domain;
using ErpPos.Accounting.Infrastructure;
using ErpPos.Inventory.Contracts;
using ErpPos.Inventory.Domain;
using ErpPos.Inventory.Infrastructure;
using ErpPos.Platform.Data;
using ErpPos.Sales.Contracts;
using ErpPos.Sales.Infrastructure;
using ErpPos.SharedKernel;
using ErpPos.Treasury.Infrastructure;
using Microsoft.EntityFrameworkCore;

namespace ErpPos.Sales.Tests;

/// <summary>
/// The posting engine on a real MySQL / MariaDB (journal counter SQL, transactions, saves).
/// Runs only when ERPPOS_TEST_DB is set to a server connection string, e.g.
/// <c>Server=127.0.0.1;Port=3306;User=root;Password=;</c>. It creates and drops its own throwaway database.
/// </summary>
public sealed class AccountingMySqlTests
{
    [Fact]
    public async Task SalesPostAndVoidOnARealDatabase()
    {
        var server = Environment.GetEnvironmentVariable("ERPPOS_TEST_DB");
        if (string.IsNullOrWhiteSpace(server))
        {
            return;
        }

        var clock = new SystemClock();
        var actor = new TillActor(Guid.NewGuid());
        var name = "erppos_acc_test_" + Guid.NewGuid().ToString("N")[..8];
        var builder = new DbContextOptionsBuilder<ErpPosDbContext>();
        DataRegistration.ConfigureDb(builder, server.TrimEnd(';') + ";Database=" + name, typeof(AccountingMySqlTests).Assembly.GetName().Name!);
        builder.AddInterceptors(new SaveHookInterceptor([new PostingHook(clock, actor)]), new AuditInterceptor(clock, actor));
        await using var db = new ErpPosDbContext(builder.Options, [new InventoryModel(), new SalesModel(), new TreasuryModel(), new AccountingModel()]);
        await db.Database.EnsureCreatedAsync();
        try
        {
            var acc = new AccountingService(db, clock, actor);
            await acc.EnsureDefaultsAsync();
            var branch = Guid.NewGuid();
            var vat = Guid.NewGuid();
            var un = new Unit("Unit", "un", UnitKind.Count, 0);
            var store = new Warehouse("B01-A", "Store", branch, WarehouseKind.Store);
            db.AddRange(un, store);
            await db.SaveChangesAsync();

            var numbering = new FakeNumbering();
            var stock = new StockService(db, clock, actor);
            var docs = new StockDocumentService(db, stock, new UnitConverter(db), numbering, actor);
            var gateway = new StockGateway(db, stock, new ConsumptionResolver(db, new UnitConverter(db)));
            var setup = new SalesSetupService(db, numbering, new OneBranch(branch), actor, gateway);
            var desk = new CashDesk(db, numbering, clock, actor);
            var sales = new PosSaleService(db, gateway, numbering, new Vat16(vat), setup, new CustomerService(db, numbering, clock), clock, actor, desk);
            var shifts = new ShiftService(db, setup, desk, new OneBranch(branch), clock);
            (await setup.CurrentTillAsync())!.WarehouseId = store.Id;
            await db.SaveChangesAsync();
            Assert.True((await shifts.OpenAsync(new OpenShiftRequest(0))).Success);

            var cola = new Product(ProductKind.StockItem, "COLA", "Cola", un.Id) { SalePrice = 116, PriceIncludesTax = true, TrackStock = true };
            db.AddRange(cola, new ProductTax(cola.Id, vat));
            await db.SaveChangesAsync();
            var today = DateOnly.FromDateTime(DateTime.UtcNow);
            Assert.True((await docs.CreateReceiptAsync(new CreateReceiptRequest(store.Id, today, 1, null, [new StockDocLine(cola.Id, 10, un.Id, 50, null, null, null)]))).Success);

            var cash = (await setup.PaymentMethodsAsync(false)).Single(m => m.Code == "CASH").Id;
            var sale = await sales.CreateAsync(new CreatePosSaleRequest(Guid.NewGuid(), 0, null, null, [new PosLineRequest(cola.Id, null, 2)], 0, 0,
                [new PosPaymentRequest(cash, 232)]), (_, _, _) => Task.FromResult(true));
            Assert.True(sale.Success, sale.ErrorMessage);
            Assert.True((await sales.VoidAsync(sale.Id!.Value, new VoidSaleRequest("Test"), null)).Success);

            var journals = await db.Set<Journal>().AsNoTracking().OrderBy(j => j.Seq).ToListAsync();
            Assert.Equal([1L, 2L, 3L], journals.Select(j => j.Seq));
            Assert.Equal(["INV000001", "POS000002", "POS000003"], journals.Select(j => j.Number));
            var tb = await acc.TrialBalanceAsync(today.AddDays(-1), today, null, "en");
            Assert.True(tb.Balanced);
            Assert.Equal(500m, tb.Rows.Single(r => r.Code == "261").ClosingDebit);
            Assert.DoesNotContain(tb.Rows, r => r.Code is "711" or "112" or "459" && (r.ClosingDebit != 0 || r.ClosingCredit != 0));
        }
        finally
        {
            await db.Database.EnsureDeletedAsync();
        }
    }
}
