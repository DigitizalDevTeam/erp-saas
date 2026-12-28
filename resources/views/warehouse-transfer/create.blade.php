{{ Form::open(array('url' => 'warehouse-transfer', 'class'=>'needs-validation', 'novalidate', 'id' => 'warehouse-transfer-form')) }}
<div class="modal-body">
    <div class="row">
        <div class="form-group col-lg-4">
            {{Form::label('date',__('Date'),['class'=>'form-label'])}}
            {{Form::date('date',null,array('class'=>'form-control datepicker w-100', 'id' => 'wt_date'))}}
        </div>

        <div class="col-12 mt-2">
            <label class="form-label">{{ __('Products to transfer') }}</label>
            <div class="table-responsive">
                <table class="table table-sm table-bordered align-middle mb-2" id="wt-lines-table">
                    <thead class="table-light">
                        <tr>
                            <th style="min-width: 160px;">{{ __('From Warehouse') }}<x-required></x-required></th>
                            <th style="min-width: 160px;">{{ __('To Warehouse') }}<x-required></x-required></th>
                            <th style="min-width: 200px;">{{ __('Product') }}</th>
                            <th style="width: 120px;">{{ __('Quantity') }}</th>
                            <th style="width: 44px;"></th>
                        </tr>
                    </thead>
                    <tbody id="wt-lines-body">
                        <tr class="wt-line-row">
                            <td>
                                <select class="form-control form-control-sm wt-line-from" name="items[0][from_warehouse]">
                                    <option value="">{{ __('Select Warehouse') }}</option>
                                    @foreach($from_warehouses as $warehouse)
                                        <option value="{{ $warehouse->id }}">{{ $warehouse->name }}</option>
                                    @endforeach
                                </select>
                            </td>
                            <td>
                                <select class="form-control form-control-sm wt-line-to" name="items[0][to_warehouse]">
                                    @foreach($to_warehouses as $wid => $wname)
                                        <option value="{{ $wid }}">{{ $wid === '' ? __('Select Warehouse') : $wname }}</option>
                                    @endforeach
                                </select>
                            </td>
                            <td>
                                <select class="form-control form-control-sm wt-product-select" name="items[0][product_id]">
                                    <option value="">{{ __('Select Product') }}</option>
                                </select>
                            </td>
                            <td>
                                <input type="number" step="0.0001" min="0.0001" class="form-control form-control-sm wt-qty-input" name="items[0][quantity]" placeholder="0">
                                <small class="text-muted wt-max-hint d-none"></small>
                            </td>
                            <td class="text-center">
                                <button type="button" class="btn btn-sm btn-outline-danger wt-remove-line d-none" title="{{ __('Remove') }}"><i class="ti ti-trash"></i></button>
                            </td>
                        </tr>
                    </tbody>
                </table>
            </div>
            <button type="button" class="btn btn-sm btn-outline-primary" id="wt-add-line">
                <i class="ti ti-plus"></i> {{ __('Add line') }}
            </button>
            <small class="text-muted d-block mt-1">{{ __('Each line has its own From and To warehouse, so one form can do many transfers. A new line copies the warehouses of the line above.') }}</small>
            <div class="text-xs mt-1">
                {{ __('Create warehouse here.') }} <a href="{{ route('warehouse.index') }}"><b>{{ __('Create warehouse') }}</b></a>
            </div>
        </div>

    </div>
</div>
<div class="modal-footer">
    <input type="button" value="{{__('Cancel')}}" class="btn btn-secondary" data-bs-dismiss="modal">
    <input type="submit" value="{{__('Create')}}" class="btn btn-primary">
</div>
{{ Form::close() }}
