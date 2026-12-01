using ErpPos.Platform.Data;
using ErpPos.Settings.Contracts;
using ErpPos.SharedKernel;
using ErpPos.Treasury.Contracts;
using ErpPos.Treasury.Domain;
using Microsoft.EntityFrameworkCore;

namespace ErpPos.Treasury.Infrastructure;

/// <summary>
/// Treasury approvals and advances (erp-saas Payment Requests, Payment Batches, Advances). A request is submitted,
/// approved or rejected by someone with the approval permission (never by the person who asked), then paid alone
/// or in a batch; a batch is approved, then paid in one go. Every payment is an ordinary treasury movement, so the
/// books, the statements and reconciliation see it like any other.
/// </summary>
public sealed class PaymentsService(ErpPosDbContext db, IDocumentNumbering numbering, IClock clock, ICurrentActor actor)
{
    public const string RequestSeries = "payment_request";
    public const string BatchSeries = "payment_batch";
    public const string AdvanceSeries = "staff_advance";
    public const string RequestSource = "pay_request";
    public const string AdvanceSource = "staff_advance";

    private DateOnly Today => DateOnly.FromDateTime(clock.UtcNow.LocalDateTime);

    // ---- requests -------------------------------------------------------------------------------

    public async Task<IReadOnlyList<PaymentRequestDto>> RequestsAsync(int? status, Func<IReadOnlyCollection<Guid>, CancellationToken, Task<IReadOnlyDictionary<Guid, string>>> names,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(names);
        var list = await db.Set<PaymentRequest>().AsNoTracking().Where(r => status == null || (int)r.Status == status)
            .OrderByDescending(r => r.Date).ThenByDescending(r => r.Number).ToListAsync(ct).ConfigureAwait(false);
        var users = list.SelectMany(r => new[] { r.RequestedBy, r.DecidedBy }).Where(u => u != null).Select(u => u!.Value).Distinct().ToList();
        var who = await names(users, ct).ConfigureAwait(false);
        var batchIds = list.Where(r => r.BatchId != null).Select(r => r.BatchId!.Value).Distinct().ToList();
        var batches = await db.Set<PaymentBatch>().AsNoTracking().Where(b => batchIds.Contains(b.Id)).ToDictionaryAsync(b => b.Id, b => b.Number, ct).ConfigureAwait(false);
        var moveIds = list.Where(r => r.MovementId != null).Select(r => r.MovementId!.Value).ToList();
        var moves = await db.Set<MoneyMovement>().AsNoTracking().Where(m => moveIds.Contains(m.Id)).ToDictionaryAsync(m => m.Id, m => m.Number, ct).ConfigureAwait(false);
        return list.Select(r => new PaymentRequestDto(r.Id, r.Number, r.Date, r.DueDate, r.Payee, r.Category, r.Amount, r.Reason, r.AccountId, (int)r.Status,
            r.RequestedBy is { } a ? who.GetValueOrDefault(a) : null, r.DecidedBy is { } d ? who.GetValueOrDefault(d) : null, r.DecisionNote,
            r.BatchId is { } b ? batches.GetValueOrDefault(b) : null, r.MovementId is { } m ? moves.GetValueOrDefault(m) : null, r.MovementId, r.CostCentreId)).ToList();
    }

    public async Task<TreasuryResult> SaveRequestAsync(Guid? id, SavePaymentRequestRequest r, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(r);
        if (string.IsNullOrWhiteSpace(r.Payee) || r.Amount <= 0)
        {
            return TreasuryResult.Fail("request.values", "Enter who is paid and an amount above zero.");
        }

        PaymentRequest req;
        if (id is { } existing)
        {
            req = (await db.Set<PaymentRequest>().FirstOrDefaultAsync(x => x.Id == existing, ct).ConfigureAwait(false))!;
            if (req is not { Status: PaymentRequestStatus.Draft or PaymentRequestStatus.Rejected })
            {
                return TreasuryResult.Fail("request.state", "Only a draft (or a rejected request) can be changed.");
            }

            req.Status = PaymentRequestStatus.Draft;
        }
        else
        {
            req = new PaymentRequest(await numbering.NextAsync(RequestSeries, r.Date, null, ct).ConfigureAwait(false), r.Date, r.Payee.Trim(), r.Amount)
            {
                RequestedBy = actor.UserId,
            };
            db.Add(req);
        }

        (req.Date, req.DueDate, req.Payee, req.Category, req.Amount, req.Reason, req.AccountId) =
            (r.Date, r.DueDate, r.Payee.Trim(), Clean(r.Category, 60), Math.Round(r.Amount, 2), Clean(r.Reason, 500), r.AccountId);
        req.CostCentreId = r.CostCentreId;
        await db.SaveChangesAsync(ct).ConfigureAwait(false);
        return TreasuryResult.Ok(req.Id, req.Number);
    }

    public Task<TreasuryResult> SubmitAsync(Guid id, CancellationToken ct = default) =>
        MoveAsync(id, PaymentRequestStatus.Draft, PaymentRequestStatus.Submitted, null, ct);

    public Task<TreasuryResult> CancelRequestAsync(Guid id, CancellationToken ct = default) => ChangeAsync(id, req =>
    {
        if (req.Status is PaymentRequestStatus.Paid or PaymentRequestStatus.Cancelled || req.BatchId is not null)
        {
            return "Paid requests and requests in a batch can't be cancelled.";
        }

        req.Status = PaymentRequestStatus.Cancelled;
        return null;
    }, ct);

    /// <summary>Approve or reject a submitted request; the person who asked can't decide their own request.</summary>
    public Task<TreasuryResult> DecideAsync(Guid id, DecisionRequest r, CancellationToken ct = default) => ChangeAsync(id, req =>
    {
        ArgumentNullException.ThrowIfNull(r);
        if (req.Status != PaymentRequestStatus.Submitted)
        {
            return "Only a submitted request can be approved or rejected.";
        }

        if (req.RequestedBy is { } asker && asker == actor.UserId)
        {
            return "You can't approve or reject your own request.";
        }

        if (!r.Approve && string.IsNullOrWhiteSpace(r.Note))
        {
            return "Say why the request is rejected.";
        }

        (req.Status, req.DecidedBy, req.DecidedAtUtc, req.DecisionNote) =
            (r.Approve ? PaymentRequestStatus.Approved : PaymentRequestStatus.Rejected, actor.UserId, clock.UtcNow.UtcDateTime, Clean(r.Note, 500));
        return null;
    }, ct);

    /// <summary>Pays one approved request on its own (not in a batch).</summary>
    public async Task<TreasuryResult> PayRequestAsync(Guid id, PayRequestRequest r, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(r);
        var req = await db.Set<PaymentRequest>().FirstOrDefaultAsync(x => x.Id == id, ct).ConfigureAwait(false);
        if (req is not { Status: PaymentRequestStatus.Approved } || req.BatchId is not null)
        {
            return TreasuryResult.Fail("request.state", "Only an approved request outside a batch can be paid here.");
        }

        var error = await PayAsync([req], r.AccountId, r.Date ?? Today, ct).ConfigureAwait(false);
        if (error is not null)
        {
            return TreasuryResult.Fail("request.pay", error);
        }

        await db.SaveChangesAsync(ct).ConfigureAwait(false);
        return TreasuryResult.Ok(req.Id, req.Number);
    }

    // ---- batches --------------------------------------------------------------------------------

    public async Task<IReadOnlyList<PaymentBatchDto>> BatchesAsync(Func<IReadOnlyCollection<Guid>, CancellationToken, Task<IReadOnlyDictionary<Guid, string>>> names,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(names);
        var batches = await db.Set<PaymentBatch>().AsNoTracking().OrderByDescending(b => b.Date).ThenByDescending(b => b.Number).ToListAsync(ct).ConfigureAwait(false);
        var accounts = await db.Set<MoneyAccount>().AsNoTracking().ToDictionaryAsync(a => a.Id, a => a.Name, ct).ConfigureAwait(false);
        var counts = (await db.Set<PaymentRequest>().AsNoTracking().Where(r => r.BatchId != null).Select(r => r.BatchId!.Value).ToListAsync(ct).ConfigureAwait(false))
            .GroupBy(x => x).ToDictionary(g => g.Key, g => g.Count());
        var who = await names(batches.Where(b => b.ApprovedBy != null).Select(b => b.ApprovedBy!.Value).Distinct().ToList(), ct).ConfigureAwait(false);
        return batches.Select(b => new PaymentBatchDto(b.Id, b.Number, b.Date, b.AccountId, accounts.GetValueOrDefault(b.AccountId) ?? "?", (int)b.Status, b.Total,
            counts.GetValueOrDefault(b.Id), b.Note, b.ApprovedBy is { } a ? who.GetValueOrDefault(a) : null)).ToList();
    }

    public async Task<TreasuryResult> CreateBatchAsync(CreateBatchRequest r, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(r);
        var account = await db.Set<MoneyAccount>().AsNoTracking().FirstOrDefaultAsync(a => a.Id == r.AccountId && a.IsActive, ct).ConfigureAwait(false);
        if (account is null || account.Kind == MoneyAccountKind.Drawer)
        {
            return TreasuryResult.Fail("batch.account", "Choose the bank or cash account the batch is paid from.");
        }

        var requests = await db.Set<PaymentRequest>().Where(x => r.RequestIds.Contains(x.Id)).ToListAsync(ct).ConfigureAwait(false);
        if (requests.Count == 0 || requests.Count != r.RequestIds.Distinct().Count()
            || requests.Any(x => x.Status != PaymentRequestStatus.Approved || x.BatchId is not null))
        {
            return TreasuryResult.Fail("batch.requests", "Choose approved requests that are not in another batch.");
        }

        var batch = new PaymentBatch(await numbering.NextAsync(BatchSeries, r.Date, null, ct).ConfigureAwait(false), r.Date, account.Id)
        {
            Total = requests.Sum(x => x.Amount),
            Note = Clean(r.Note, 500),
        };
        db.Add(batch);
        foreach (var req in requests)
        {
            req.BatchId = batch.Id;
        }

        await db.SaveChangesAsync(ct).ConfigureAwait(false);
        return TreasuryResult.Ok(batch.Id, batch.Number);
    }

    public async Task<TreasuryResult> ApproveBatchAsync(Guid id, CancellationToken ct = default)
    {
        var batch = await db.Set<PaymentBatch>().FirstOrDefaultAsync(b => b.Id == id, ct).ConfigureAwait(false);
        if (batch is not { Status: PaymentBatchStatus.Draft })
        {
            return TreasuryResult.Fail("batch.state", "Only a draft batch can be approved.");
        }

        (batch.Status, batch.ApprovedBy, batch.ApprovedAtUtc) = (PaymentBatchStatus.Approved, actor.UserId, clock.UtcNow.UtcDateTime);
        await db.SaveChangesAsync(ct).ConfigureAwait(false);
        return TreasuryResult.Ok(batch.Id, batch.Number);
    }

    /// <summary>Pays every request of an approved batch from the batch's account, in one save.</summary>
    public async Task<TreasuryResult> PayBatchAsync(Guid id, CancellationToken ct = default)
    {
        var batch = await db.Set<PaymentBatch>().FirstOrDefaultAsync(b => b.Id == id, ct).ConfigureAwait(false);
        if (batch is not { Status: PaymentBatchStatus.Approved })
        {
            return TreasuryResult.Fail("batch.state", "Approve the batch before paying it.");
        }

        var requests = await db.Set<PaymentRequest>().Where(r => r.BatchId == id).OrderBy(r => r.Number).ToListAsync(ct).ConfigureAwait(false);
        var error = await PayAsync(requests, batch.AccountId, batch.Date, ct).ConfigureAwait(false);
        if (error is not null)
        {
            return TreasuryResult.Fail("batch.pay", error);
        }

        (batch.Status, batch.PaidAtUtc) = (PaymentBatchStatus.Paid, clock.UtcNow.UtcDateTime);
        await db.SaveChangesAsync(ct).ConfigureAwait(false);
        return TreasuryResult.Ok(batch.Id, batch.Number);
    }

    public async Task<TreasuryResult> CancelBatchAsync(Guid id, CancellationToken ct = default)
    {
        var batch = await db.Set<PaymentBatch>().FirstOrDefaultAsync(b => b.Id == id, ct).ConfigureAwait(false);
        if (batch is null or { Status: PaymentBatchStatus.Paid or PaymentBatchStatus.Cancelled })
        {
            return TreasuryResult.Fail("batch.state", "A paid batch can't be cancelled.");
        }

        batch.Status = PaymentBatchStatus.Cancelled;
        foreach (var req in await db.Set<PaymentRequest>().Where(r => r.BatchId == id).ToListAsync(ct).ConfigureAwait(false))
        {
            req.BatchId = null; // back to approved, free for another batch
        }

        await db.SaveChangesAsync(ct).ConfigureAwait(false);
        return TreasuryResult.Ok(batch.Id, batch.Number);
    }

    /// <summary>One treasury payment per request; refused when a cash account doesn't hold enough.</summary>
    private async Task<string?> PayAsync(IReadOnlyList<PaymentRequest> requests, Guid accountId, DateOnly date, CancellationToken ct)
    {
        var account = await db.Set<MoneyAccount>().AsNoTracking().FirstOrDefaultAsync(a => a.Id == accountId && a.IsActive, ct).ConfigureAwait(false);
        if (account is null || account.Kind == MoneyAccountKind.Drawer)
        {
            return "Choose the bank or cash account to pay from.";
        }

        var total = requests.Sum(r => r.Amount);
        if (account.Kind == MoneyAccountKind.Cash && total > await BalanceAsync(account.Id, ct).ConfigureAwait(false))
        {
            return "The cash account doesn't hold that much.";
        }

        foreach (var req in requests)
        {
            var movement = new MoneyMovement(account.Id, date, clock.UtcNow.UtcDateTime, MoneyDirection.Out, MoneyKind.Payment, req.Amount, RequestSource, req.Id)
            {
                Number = await numbering.NextAsync(TreasuryService.PaymentSource, date, null, ct).ConfigureAwait(false),
                Counterparty = req.Payee,
                Category = req.Category,
                Reference = req.Number,
                Note = req.Reason,
                CostCentreId = req.CostCentreId,
                UserId = actor.UserId,
            };
            db.Add(movement);
            (req.Status, req.MovementId, req.AccountId) = (PaymentRequestStatus.Paid, movement.Id, account.Id);
        }

        return null;
    }

    // ---- staff advances -------------------------------------------------------------------------

    public async Task<IReadOnlyList<StaffAdvanceDto>> AdvancesAsync(bool openOnly, CancellationToken ct = default)
    {
        var list = await db.Set<StaffAdvance>().AsNoTracking().Where(a => !openOnly || a.Status == StaffAdvanceStatus.Open).OrderByDescending(a => a.Date)
            .ToListAsync(ct).ConfigureAwait(false);
        var accounts = await db.Set<MoneyAccount>().AsNoTracking().ToDictionaryAsync(a => a.Id, a => a.Name, ct).ConfigureAwait(false);
        return list.Select(a => new StaffAdvanceDto(a.Id, a.Number, a.Date, a.Person, a.EmployeeId, a.Purpose, a.Amount, accounts.GetValueOrDefault(a.AccountId) ?? "?",
            a.Justified, a.Returned, a.Outstanding, (int)a.Status)).ToList();
    }

    /// <summary>Pays the advance now: money out of the account, into staff advances (452).</summary>
    public async Task<TreasuryResult> CreateAdvanceAsync(CreateAdvanceRequest r, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(r);
        if (string.IsNullOrWhiteSpace(r.Person) || r.Amount <= 0)
        {
            return TreasuryResult.Fail("advance.values", "Enter who gets the advance and the amount.");
        }

        var account = await db.Set<MoneyAccount>().AsNoTracking().FirstOrDefaultAsync(a => a.Id == r.AccountId && a.IsActive, ct).ConfigureAwait(false);
        if (account is null || account.Kind == MoneyAccountKind.Drawer)
        {
            return TreasuryResult.Fail("advance.account", "Choose the bank or cash account it is paid from.");
        }

        if (account.Kind == MoneyAccountKind.Cash && r.Amount > await BalanceAsync(account.Id, ct).ConfigureAwait(false))
        {
            return TreasuryResult.Fail("advance.not_enough", "The cash account doesn't hold that much.");
        }

        var advance = new StaffAdvance(await numbering.NextAsync(AdvanceSeries, r.Date, null, ct).ConfigureAwait(false), r.Date, r.Person.Trim(), Math.Round(r.Amount, 2), account.Id)
        {
            EmployeeId = r.EmployeeId,
            Purpose = Clean(r.Purpose, 250),
        };
        db.Add(advance);
        db.Add(new MoneyMovement(account.Id, r.Date, clock.UtcNow.UtcDateTime, MoneyDirection.Out, MoneyKind.StaffAdvance, advance.Amount, AdvanceSource, advance.Id)
        {
            Number = advance.Number,
            Counterparty = advance.Person,
            Note = advance.Purpose,
            UserId = actor.UserId,
        });
        await db.SaveChangesAsync(ct).ConfigureAwait(false);
        return TreasuryResult.Ok(advance.Id, advance.Number);
    }

    /// <summary>Settles (part of) an advance: expenses justified are booked, cash given back goes into an account.</summary>
    public async Task<TreasuryResult> SettleAsync(Guid id, SettleAdvanceRequest r, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(r);
        var advance = await db.Set<StaffAdvance>().FirstOrDefaultAsync(a => a.Id == id, ct).ConfigureAwait(false);
        if (advance is not { Status: StaffAdvanceStatus.Open })
        {
            return TreasuryResult.Fail("advance.state", "This advance is already settled.");
        }

        if (r.Expenses < 0 || r.Returned < 0 || r.Expenses + r.Returned <= 0 || r.Expenses + r.Returned > advance.Outstanding + 0.005m)
        {
            return TreasuryResult.Fail("advance.amounts", $"Expenses + cash returned must be above zero and at most what is still open ({advance.Outstanding:N2}).");
        }

        if (r.Returned > 0)
        {
            var account = r.AccountId is { } aid ? await db.Set<MoneyAccount>().AsNoTracking().FirstOrDefaultAsync(a => a.Id == aid && a.IsActive, ct).ConfigureAwait(false) : null;
            if (account is null || account.Kind == MoneyAccountKind.Drawer)
            {
                return TreasuryResult.Fail("advance.account", "Choose the account the cash goes back into.");
            }

            db.Add(new MoneyMovement(account.Id, r.Date, clock.UtcNow.UtcDateTime, MoneyDirection.In, MoneyKind.AdvanceReturn, Math.Round(r.Returned, 2), AdvanceSource, advance.Id)
            {
                Number = advance.Number,
                Counterparty = advance.Person,
                Note = Clean(r.Note, 500),
                UserId = actor.UserId,
            });
        }

        db.Add(new AdvanceSettlement(advance.Id, r.Date, Math.Round(r.Expenses, 2), Math.Round(r.Returned, 2)) { Note = Clean(r.Note, 500) ?? advance.Number });
        advance.Justified += Math.Round(r.Expenses, 2);
        advance.Returned += Math.Round(r.Returned, 2);
        if (advance.Outstanding <= 0.005m)
        {
            advance.Status = StaffAdvanceStatus.Settled;
        }

        await db.SaveChangesAsync(ct).ConfigureAwait(false);
        return TreasuryResult.Ok(advance.Id, advance.Number);
    }

    // ---- helpers --------------------------------------------------------------------------------

    private async Task<decimal> BalanceAsync(Guid accountId, CancellationToken ct) =>
        (await db.Set<MoneyMovement>().AsNoTracking().Where(m => m.AccountId == accountId).Select(m => new { m.Direction, m.Amount }).ToListAsync(ct).ConfigureAwait(false))
            .Sum(m => m.Direction == MoneyDirection.In ? m.Amount : -m.Amount);

    private Task<TreasuryResult> MoveAsync(Guid id, PaymentRequestStatus from, PaymentRequestStatus to, string? note, CancellationToken ct) => ChangeAsync(id, req =>
    {
        if (req.Status != from)
        {
            return "This request is not in the right state for that.";
        }

        req.Status = to;
        req.DecisionNote ??= note;
        return null;
    }, ct);

    private async Task<TreasuryResult> ChangeAsync(Guid id, Func<PaymentRequest, string?> change, CancellationToken ct)
    {
        var req = await db.Set<PaymentRequest>().FirstOrDefaultAsync(x => x.Id == id, ct).ConfigureAwait(false);
        if (req is null)
        {
            return TreasuryResult.Fail("request.not_found", "Request not found.");
        }

        if (change(req) is { } error)
        {
            return TreasuryResult.Fail("request.state", error);
        }

        await db.SaveChangesAsync(ct).ConfigureAwait(false);
        return TreasuryResult.Ok(req.Id, req.Number);
    }

    private static string? Clean(string? value, int max) =>
        string.IsNullOrWhiteSpace(value) ? null : value.Trim() is var t && t.Length > max ? t[..max] : value.Trim();
}
