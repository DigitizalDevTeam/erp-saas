@extends('layouts.admin')
@section('page-title')
    {{ __('Walk-in credit sales') }}
@endsection
@section('breadcrumb')
    <li class="breadcrumb-item"><a href="{{ route('dashboard') }}">{{ __('Dashboard') }}</a></li>
    <li class="breadcrumb-item"><a href="{{ route('customer-statement.index') }}">{{ __('Customer statement') }}</a></li>
    <li class="breadcrumb-item">{{ __('Walk-in credit sales') }}</li>
@endsection
@section('content')
    <div class="row"><div class="col-sm-12"><div class="card"><div class="card-body">
        <p class="text-muted mb-3">{{ __('POS credit sales saved on Walk-in, with no client. Choose the client for each one: the sale, its invoice and the debt move to that client\'s statement.') }}
            {{ __('If the sale was already paid, use Receive: the payment is recorded and the bill is cleared.') }}</p>
        @if ($rows->count())
            <div class="mb-2">
                <button type="button" class="btn btn-sm btn-success" id="wicReceiveSelected" disabled><i class="ti ti-cash"></i> {{ __('Receive selected (in full)') }} (<span id="wicSelCount">0</span>)</button>
            </div>
        @endif
        <div class="table-responsive">
            <table class="table table-sm align-middle">
                <thead>
                    <tr>
                        <th><input type="checkbox" class="form-check-input" id="wicAll"></th>
                        <th>{{ __('POS') }}</th>
                        <th>{{ __('Date') }}</th>
                        <th>{{ __('Table') }}</th>
                        <th>{{ __('Waiter') }}</th>
                        <th>{{ __('Invoice') }}</th>
                        <th class="text-end">{{ __('Credit') }}</th>
                        <th class="text-end">{{ __('Still due') }}</th>
                        <th style="min-width: 320px;">{{ __('Assign to client') }}</th>
                        <th></th>
                    </tr>
                </thead>
                <tbody>
                    @forelse ($rows as $row)
                        @php($pos = $row->pos)
                        <tr>
                            <td>@if ($pos->invoice)<input type="checkbox" class="form-check-input wic-row" value="{{ $pos->id }}" data-due="{{ round($row->due, 2) }}">@endif</td>
                            <td><a href="{{ route('pos.show', \Crypt::encrypt($pos->id)) }}" target="_blank">{{ Auth::user()->posNumberFormat($pos->pos_id) }}</a></td>
                            <td>{{ Auth::user()->dateFormat($pos->pos_date) }}</td>
                            <td>{{ $pos->table->name ?? '—' }}</td>
                            <td>{{ $pos->posUser->name ?? '—' }}</td>
                            <td>
                                @if ($pos->invoice)
                                    <a href="{{ route('invoice.show', \Crypt::encrypt($pos->invoice->id)) }}" target="_blank">{{ $pos->invoice->ref_number ?: Auth::user()->invoiceNumberFormat($pos->invoice->invoice_id) }}</a>
                                @else
                                    —
                                @endif
                            </td>
                            <td class="text-end">{{ Auth::user()->priceFormat($row->credit) }}</td>
                            <td class="text-end">{{ Auth::user()->priceFormat($row->due) }}</td>
                            <td>
                                {{ Form::open(['route' => ['walk-in-credits.assign', $pos->id], 'method' => 'POST', 'class' => 'd-flex gap-1']) }}
                                    {{ Form::select('customer_id', $customers, null, ['class' => 'form-control form-control-sm', 'required' => 'required', 'placeholder' => __('Select customer')]) }}
                                    <button type="submit" class="btn btn-sm btn-primary text-nowrap">{{ __('Assign') }}</button>
                                {{ Form::close() }}
                            </td>
                            <td>
                                @if ($pos->invoice)
                                    <button type="button" class="btn btn-sm btn-success text-nowrap wic-receive" data-id="{{ $pos->id }}" data-due="{{ round($row->due, 2) }}" data-label="{{ Auth::user()->posNumberFormat($pos->pos_id) }}"><i class="ti ti-cash"></i> {{ __('Receive') }}</button>
                                @endif
                            </td>
                        </tr>
                    @empty
                        <tr><td colspan="10" class="text-center text-muted">{{ __('No walk-in credit sales.') }}</td></tr>
                    @endforelse
                </tbody>
                @if ($rows->count())
                    <tfoot>
                        <tr class="fw-bold">
                            <td colspan="6">{{ __('Total') }} ({{ $rows->count() }})</td>
                            <td class="text-end">{{ Auth::user()->priceFormat($rows->sum('credit')) }}</td>
                            <td class="text-end">{{ Auth::user()->priceFormat($totalDue) }}</td>
                            <td colspan="2"></td>
                        </tr>
                    </tfoot>
                @endif
            </table>
        </div>
    </div></div></div></div>

    <div class="modal fade" id="wicReceiveModal" tabindex="-1" aria-hidden="true">
        <div class="modal-dialog">
            {{ Form::open(['route' => 'walk-in-credits.receive', 'method' => 'POST', 'class' => 'modal-content', 'id' => 'wicReceiveForm']) }}
                <div class="modal-header">
                    <h5 class="modal-title">{{ __('Receive payment') }} <span id="wicTitle" class="text-muted small"></span></h5>
                    <button type="button" class="btn-close" data-bs-dismiss="modal" aria-label="Close"></button>
                </div>
                <div class="modal-body">
                    <div id="wicIds"></div>
                    <div class="mb-2" id="wicAmountWrap">
                        <label class="form-label">{{ __('Amount') }}</label>
                        <input type="number" step="0.01" min="0.01" name="amount" id="wicAmount" class="form-control">
                        <small class="text-muted">{{ __('Less than the amount due = part payment; the rest stays due.') }}</small>
                    </div>
                    <div class="mb-2" id="wicTotalWrap" style="display:none">
                        <label class="form-label">{{ __('Total') }}</label>
                        <div class="form-control-plaintext fw-bold" id="wicTotal"></div>
                    </div>
                    <div class="mb-2">
                        <label class="form-label">{{ __('Date paid') }}</label>
                        <input type="date" name="date" class="form-control" value="{{ date('Y-m-d') }}" required>
                    </div>
                    <div class="mb-2">
                        <label class="form-label">{{ __('Payment method') }}</label>
                        <select name="method" class="form-control" required>
                            <option value="cash">{{ __('Cash') }}</option>
                            <option value="card">{{ __('Card') }}</option>
                            <option value="visa">Visa</option>
                            <option value="mpesa">M-Pesa</option>
                            <option value="transfer">{{ __('Transfer') }}</option>
                        </select>
                    </div>
                    <div class="mb-2">
                        <label class="form-label">{{ __('Account') }}</label>
                        <select name="account_id" class="form-control" required>
                            @foreach ($accounts as $id => $name)
                                <option value="{{ $id }}" @if (preg_match('/cash|caixa|dinheiro/i', $name)) selected @endif>{{ $name }}</option>
                            @endforeach
                        </select>
                    </div>
                </div>
                <div class="modal-footer">
                    <button type="button" class="btn btn-secondary" data-bs-dismiss="modal">{{ __('Cancel') }}</button>
                    <button type="submit" class="btn btn-success">{{ __('Receive and clear') }}</button>
                </div>
            {{ Form::close() }}
        </div>
    </div>
@endsection
@push('script-page')
<script>
(function () {
    var modalEl = document.getElementById('wicReceiveModal');
    if (!modalEl) return;
    var ids = document.getElementById('wicIds');
    function openModal(list, single, due, label) {
        ids.innerHTML = '';
        list.forEach(function (id) {
            var i = document.createElement('input');
            i.type = 'hidden'; i.name = 'pos_ids[]'; i.value = id; ids.appendChild(i);
        });
        var amt = document.getElementById('wicAmount');
        document.getElementById('wicAmountWrap').style.display = single ? '' : 'none';
        document.getElementById('wicTotalWrap').style.display = single ? 'none' : '';
        amt.disabled = !single;
        if (single) { amt.value = due; amt.max = due; }
        document.getElementById('wicTotal').textContent = due.toFixed(2) + ' (' + list.length + ')';
        document.getElementById('wicTitle').textContent = label;
        bootstrap.Modal.getOrCreateInstance(modalEl).show();
    }
    document.querySelectorAll('.wic-receive').forEach(function (b) {
        b.addEventListener('click', function () {
            openModal([b.dataset.id], true, parseFloat(b.dataset.due), b.dataset.label);
        });
    });
    var rows = document.querySelectorAll('.wic-row');
    var btn = document.getElementById('wicReceiveSelected');
    function refresh() {
        var n = document.querySelectorAll('.wic-row:checked').length;
        document.getElementById('wicSelCount').textContent = n;
        btn.disabled = n === 0;
    }
    rows.forEach(function (r) { r.addEventListener('change', refresh); });
    var all = document.getElementById('wicAll');
    if (all) all.addEventListener('change', function () { rows.forEach(function (r) { r.checked = all.checked; }); refresh(); });
    if (btn) btn.addEventListener('click', function () {
        var sel = Array.prototype.slice.call(document.querySelectorAll('.wic-row:checked'));
        var total = sel.reduce(function (s, r) { return s + parseFloat(r.dataset.due); }, 0);
        openModal(sel.map(function (r) { return r.value; }), false, total, '');
    });
    document.getElementById('wicReceiveForm').addEventListener('submit', function (e) {
        var b = this.querySelector('button[type=submit]');
        if (b.disabled) { e.preventDefault(); return; }
        b.disabled = true;
    });
})();
</script>
@endpush
