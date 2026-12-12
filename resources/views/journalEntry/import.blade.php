{{ Form::open(array('route' => 'journal-entry.import.preview', 'method' => 'post', 'enctype' => 'multipart/form-data', 'class' => 'needs-validation', 'novalidate')) }}
<div class="modal-body">
    <div class="row">
        <div class="col-md-12 mb-3">
            <p class="text-muted">{{ __('Import journal entries from an XLSX file. One row per journal line; rows with the same reference become one journal entry.') }}</p>
            <a href="{{ route('journal-entry.import.template') }}" class="btn btn-sm btn-secondary">
                <i class="ti ti-download"></i> {{ __('Download Template') }}
            </a>
        </div>
        <div class="col-md-12 mb-3">
            <p class="text-muted mb-1"><strong>{{ __('Columns:') }}</strong> journal_number, date, year, month, day, reference, description, account_code, debit, credit, line_description</p>
            <p class="text-muted mb-1">{{ __('Journal number is optional. If given, it must be a whole number not already used; if empty, the next number is assigned automatically.') }}</p>
            <p class="text-muted mb-1">{{ __('If date is empty, year, month and day are used instead, the same fields as on the manual journal entry form.') }}</p>
            <p class="text-muted mb-1">{{ __('If only description or only line_description is filled, it is used for both.') }}</p>
            <p class="text-muted">{{ __('Only XLSX files are supported.') }}</p>
        </div>
        <div class="col-md-12">
            {{ Form::label('file', __('Select XLSX File'), ['class' => 'form-label']) }}
            <div class="choose-file form-group">
                <label for="file" class="form-label">
                    <input type="file" class="form-control" name="file" id="file" accept=".xlsx" required>
                </label>
            </div>
        </div>
        <div class="col-md-12 mb-2">
            <div class="form-check">
                <input class="form-check-input" type="checkbox" name="update_existing" value="1" id="update_existing">
                <label class="form-check-label" for="update_existing"><strong>{{ __('Update entries already imported') }}</strong></label>
                <div class="text-muted small">{{ __('An entry with the same journal number, or the same reference and date, is corrected from the file (accounts, amounts, descriptions) instead of being skipped as a duplicate. Approved entries are re-posted.') }}</div>
            </div>
        </div>
        <div class="col-md-12">
            <div class="form-check">
                <input class="form-check-input" type="checkbox" name="create_missing_accounts" value="1" id="create_missing_accounts">
                <label class="form-check-label" for="create_missing_accounts"><strong>{{ __('Create missing sub-accounts') }}</strong></label>
                <div class="text-muted small">{{ __('An account code that does not exist is created under the closest existing account it starts with (e.g. 2122002 under 2122). Optional column: account_name.') }}</div>
            </div>
        </div>
        <div class="col-md-12 mt-3">
            <p class="text-muted mb-0"><i class="ti ti-info-circle"></i> {{ __('You will see a preview first. Nothing is saved until you confirm.') }}</p>
        </div>
    </div>
</div>
<div class="modal-footer">
    <input type="button" value="{{ __('Cancel') }}" class="btn btn-secondary" data-bs-dismiss="modal">
    <input type="submit" value="{{ __('Preview') }}" class="btn btn-primary">
</div>
{{ Form::close() }}
