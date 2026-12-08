using ErpPos.Settings.Contracts;
using ErpPos.SharedKernel;

namespace ErpPos.Sales.Tests;

internal sealed class TillActor(Guid device) : ICurrentActor
{
    public Guid? UserId { get; } = Guid.NewGuid();

    public Guid? DeviceId { get; } = device;
}

internal sealed class OneBranch(Guid id) : IBranchDirectory
{
    public Task<IReadOnlyList<BranchSummary>> ListActiveAsync(CancellationToken cancellationToken = default) =>
        Task.FromResult<IReadOnlyList<BranchSummary>>([new BranchSummary(id, "B01", "Maputo", true, false)]);
}

internal sealed class Vat16(Guid id) : ITaxDirectory
{
    public Task<IReadOnlyList<TaxDto>> ListActiveAsync(CancellationToken cancellationToken = default) =>
        Task.FromResult<IReadOnlyList<TaxDto>>([new TaxDto(id, "IVA16", "IVA 16%", 16, 0, true)]);
}

internal sealed class FakeNumbering : IDocumentNumbering
{
    private readonly Dictionary<string, int> _next = [];

    public Task<string> NextAsync(string documentType, DateOnly businessDate, Guid? tillId = null, CancellationToken cancellationToken = default) =>
        Task.FromResult($"{documentType}-{Take(documentType)}");

    public Task<string> NextForTillAsync(string documentType, DateOnly businessDate, Guid tillId, string tillCode, CancellationToken cancellationToken = default)
    {
        var prefix = documentType switch { "pos_credit_sale" => "#CRD", "pos_internal" => "#INT", "pos_return" => "#DEV", _ => "#PDV" };
        return Task.FromResult($"{prefix}{tillCode}-{Take(documentType + tillId):00000}");
    }

    private int Take(string key)
    {
        _next[key] = _next.GetValueOrDefault(key) + 1;
        return _next[key];
    }
}

internal sealed class FakeBranding : ErpPos.Platform.Documents.IDocumentBrandingSource
{
    public Task<ErpPos.Platform.Documents.DocumentBranding> GetAsync(CancellationToken cancellationToken = default) =>
        Task.FromResult(new ErpPos.Platform.Documents.DocumentBranding("Loja Teste", "400000000", "Av. 25 de Setembro", null, null, null, "#1F6FB2", null, null, "pt", "MZN"));
}
