<?php

namespace App\Http\Controllers;

use App\Models\Bill;
use App\Models\ChartOfAccount;
use App\Models\Invoice;
use App\Models\Pos;
use App\Models\ProductExpiryLot;
use App\Models\ProductService;
use App\Models\ProductServiceCategory;
use App\Models\Purchase;
use App\Models\PurchaseProduct;
use App\Models\StockAudit;
use App\Models\StockAuditLine;
use App\Models\StockReport;
use App\Models\Utility;
use App\Models\warehouse;
use App\Models\WarehouseLoss;
use App\Models\WarehouseProduct;
use App\Models\WarehouseTransfer;
use App\Services\Accounting\JournalEntryPoster;
use Carbon\Carbon;
use Illuminate\Http\Request;
use Illuminate\Support\Facades\DB;
use Illuminate\Support\Facades\Log;
use Illuminate\Validation\Rule;

class ProductReportsController extends Controller
{
    protected function creatorId(): int
    {
        return (int) \Auth::user()->creatorId();
    }

    protected function ensureStockReport(?string $menuPermission = null): void
    {
        $user = \Auth::user();
        if ($menuPermission && $user->can($menuPermission)) {
            return;
        }
        if ($user->can('stock report')) {
            return;
        }
        abort(403, __('Permission Denied.'));
    }

    protected function printResponse(string $view, string $title, array $data = [])
    {
        return response()->view($view, array_merge($data, compact('title')));
    }

    public function index()
    {
        $this->ensureStockReport('menu.dashboard.product_system.overview');

        $kpis = $this->dashboardKpis();

        return view('reports.product.index', compact('kpis'));
    }

    /**
     * Lightweight stock overview KPIs for the product-system dashboard.
     * Unavailable workflows are returned as available=false (N/A), never as fake zeros.
     */
    protected function dashboardKpis(): array
    {
        $creatorId = $this->creatorId();
        $globalThreshold = (float) (Utility::getValByName('pos_low_stock_threshold') ?: 10);
        $today = now()->toDateString();
        $nearUntil = now()->addDays(30)->toDateString();
        $dateFrom = now()->subDays(30)->format('Y-m-d');
        $dateTo = now()->format('Y-m-d');

        $totalStockValue = (float) ProductService::query()
            ->where('created_by', $creatorId)
            ->where('type', 'product')
            ->where('quantity', '!=', 0)
            ->selectRaw('COALESCE(SUM(quantity * COALESCE(purchase_price, 0)), 0) as total')
            ->value('total');

        $stockByWarehouse = WarehouseProduct::query()
            ->join('warehouses', 'warehouse_products.warehouse_id', '=', 'warehouses.id')
            ->join('product_services', 'warehouse_products.product_id', '=', 'product_services.id')
            ->where('warehouse_products.created_by', $creatorId)
            ->where('product_services.created_by', $creatorId)
            ->where('product_services.type', 'product')
            ->groupBy('warehouses.id', 'warehouses.name')
            ->orderBy('warehouses.name')
            ->select([
                'warehouses.id',
                'warehouses.name',
                DB::raw('COALESCE(SUM(warehouse_products.quantity), 0) as qty'),
                DB::raw('COALESCE(SUM(warehouse_products.quantity * COALESCE(product_services.purchase_price, 0)), 0) as value'),
            ])
            ->get()
            ->map(function ($row) {
                return [
                    'id' => (int) $row->id,
                    'name' => (string) $row->name,
                    'qty' => round((float) $row->qty, 2),
                    'value' => round((float) $row->value, 2),
                ];
            })
            ->values()
            ->all();

        $belowMin = (int) WarehouseProduct::query()
            ->join('product_services', 'warehouse_products.product_id', '=', 'product_services.id')
            ->where('warehouse_products.created_by', $creatorId)
            ->where('product_services.created_by', $creatorId)
            ->whereIn('product_services.type', ['product', 'kit'])
            ->where(function ($qq) use ($globalThreshold) {
                $qq->where(function ($q2) {
                    $q2->whereNotNull('product_services.low_stock_threshold')
                        ->whereRaw('warehouse_products.quantity <= product_services.low_stock_threshold');
                })->orWhere(function ($q2) use ($globalThreshold) {
                    $q2->whereNull('product_services.low_stock_threshold')
                        ->whereRaw('warehouse_products.quantity <= ?', [$globalThreshold]);
                });
            })
            ->count();

        $outOfStock = (int) ProductService::query()
            ->where('created_by', $creatorId)
            ->whereIn('type', ['product', 'kit'])
            ->where('quantity', '<=', 0)
            ->count();

        $nearExpiry = (int) DB::table('product_expiry_lots as l')
            ->join('product_services as p', 'p.id', '=', 'l.product_id')
            ->where('l.created_by', $creatorId)
            ->where('p.created_by', $creatorId)
            ->where('l.quantity_remaining', '>', 0)
            ->whereNotNull('l.expiry_date')
            ->where('l.expiry_date', '>=', $today)
            ->where('l.expiry_date', '<=', $nearUntil)
            ->count();

        $expired = (int) DB::table('product_expiry_lots as l')
            ->join('product_services as p', 'p.id', '=', 'l.product_id')
            ->where('l.created_by', $creatorId)
            ->where('p.created_by', $creatorId)
            ->whereNotNull('l.expiry_date')
            ->where('l.expiry_date', '<', $today)
            ->where('l.quantity_remaining', '>', 0)
            ->count();

        $openDeliveries = (int) Purchase::query()
            ->where('created_by', $creatorId)
            ->whereIn('status', [0, 1, 2, 3]) // Draft, Sent, Unpaid, Partially Paid
            ->count();

        $highValueMovements = (int) DB::table('stock_reports as sr')
            ->join('product_services as p', 'p.id', '=', 'sr.product_id')
            ->where('sr.created_by', $creatorId)
            ->where('p.created_by', $creatorId)
            ->whereIn('sr.type', ['invoice', 'pos'])
            ->whereDate('sr.created_at', '>=', $dateFrom)
            ->whereDate('sr.created_at', '<=', $dateTo)
            ->selectRaw('COUNT(DISTINCT sr.product_id) as c')
            ->value('c');

        return [
            'total_stock_value' => [
                'available' => true,
                'value' => round($totalStockValue, 2),
                'display' => 'currency',
                'route' => 'reports.product.total-stock-value',
                'label' => __('Total stock value'),
            ],
            'stock_by_warehouse' => [
                'available' => true,
                'value' => count($stockByWarehouse),
                'warehouses' => $stockByWarehouse,
                'display' => 'warehouse_list',
                'route' => 'reports.product.warehouse-stock',
                'label' => __('Stock by warehouse'),
            ],
            'below_min' => [
                'available' => true,
                'value' => $belowMin,
                'display' => 'count',
                'route' => 'reports.product.minimum-stock-alert',
                'label' => __('Products below minimum stock'),
            ],
            'out_of_stock' => [
                'available' => true,
                'value' => $outOfStock,
                'display' => 'count',
                'route' => 'reports.product.out-of-stock',
                'label' => __('Out-of-stock products'),
            ],
            'near_expiry' => [
                'available' => true,
                'value' => $nearExpiry,
                'display' => 'count',
                'route' => 'reports.product.near-expiry',
                'label' => __('Products near expiry'),
            ],
            'expired' => [
                'available' => true,
                'value' => $expired,
                'display' => 'count',
                'route' => 'reports.product.expired-products',
                'label' => __('Expired products'),
            ],
            'open_deliveries' => [
                'available' => true,
                'value' => $openDeliveries,
                'display' => 'count',
                'route' => 'purchase.index',
                'label' => __('Open supplier deliveries'),
            ],
            'high_value_movements' => [
                'available' => true,
                'value' => $highValueMovements,
                'display' => 'count',
                'route' => 'reports.product.high-rotation',
                'label' => __('High-value stock movements'),
            ],
        ];
    }

    /**
     * Current stock per product (store check).
     */
    public function storeCheck(Request $request)
    {
        $this->ensureStockReport('menu.dashboard.product_system.store_check');

        $creatorId = $this->creatorId();
        $warehouses = warehouse::where('created_by', $creatorId)->orderBy('name')->pluck('name', 'id');
        $warehouseId = $request->filled('warehouse_id') ? (int) $request->warehouse_id : null;
        if ($warehouseId && ! $warehouses->has($warehouseId)) {
            $warehouseId = null;
        }
        $checkDate = $request->filled('check_date')
            ? Carbon::parse($request->check_date)->toDateString()
            : Carbon::now()->toDateString();

        $periodType = $request->input('period_type', 'all');
        if (! in_array($periodType, ['all', 'week', 'month', 'custom'], true)) {
            $periodType = 'all';
        }

        $periodStart = null;
        $periodEnd = null;
        $periodLabel = __('All periods');

        if ($periodType === 'week') {
            $ref = $request->filled('week_ref') ? Carbon::parse($request->week_ref) : Carbon::now();
            $periodStart = $ref->copy()->startOfWeek();
            $periodEnd = $ref->copy()->endOfWeek();
            $periodLabel = __('Week') . ': ' . $periodStart->format('Y-m-d') . ' — ' . $periodEnd->format('Y-m-d');
        } elseif ($periodType === 'month') {
            $ref = $request->filled('month_ref') && preg_match('/^\d{4}-\d{2}$/', (string) $request->month_ref)
                ? Carbon::parse($request->month_ref . '-01')
                : Carbon::now()->startOfMonth();
            $periodStart = $ref->copy()->startOfMonth();
            $periodEnd = $ref->copy()->endOfMonth();
            $periodLabel = $ref->format('F Y');
        } elseif ($periodType === 'custom') {
            if ($request->filled('date_from')) {
                $periodStart = Carbon::parse($request->date_from)->startOfDay();
            }
            if ($request->filled('date_to')) {
                $periodEnd = Carbon::parse($request->date_to)->endOfDay();
            }
            if ($periodStart && $periodEnd) {
                $periodLabel = $periodStart->format('Y-m-d') . ' — ' . $periodEnd->format('Y-m-d');
            } elseif ($periodStart) {
                $periodLabel = __('From') . ' ' . $periodStart->format('Y-m-d');
            } elseif ($periodEnd) {
                $periodLabel = __('To') . ' ' . $periodEnd->format('Y-m-d');
            } else {
                $periodLabel = __('Custom range') . ' — ' . __('set dates');
            }
        }

        $categories = ProductServiceCategory::where('created_by', $creatorId)
            ->where('type', 'product & service')
            ->orderBy('name')
            ->pluck('name', 'id');

        // Ingredients hold stock too (kitchen ingredients, barrels).
        $q = ProductService::where('created_by', $creatorId)
            ->whereIn('type', ['product', 'ingredient']);

        if ($request->filled('search')) {
            $s = '%' . trim((string) $request->search) . '%';
            $q->where(function ($qq) use ($s) {
                $qq->where('name', 'like', $s)->orWhere('sku', 'like', $s);
            });
        }

        if ($request->filled('category_id')) {
            $q->where('category_id', (int) $request->category_id);
        }

        if ($request->filled('row_filter')) {
            $rf = '%' . trim((string) $request->row_filter) . '%';
            $q->where('row_no', 'like', $rf);
        }

        if ($request->filled('column_filter')) {
            $cf = '%' . trim((string) $request->column_filter) . '%';
            $q->where('shelf_no', 'like', $cf);
        }

        // Stock filter: all = products of this warehouse (a stock row there),
        // with = quantity above 0, zero = 0 or below, everything = all products.
        $stockFilter = (string) $request->input('stock_filter', $request->input('stock_only') === '0' ? 'everything' : 'all');
        if (! in_array($stockFilter, ['all', 'with', 'zero', 'everything'], true)) {
            $stockFilter = 'all';
        }
        $stockOnly = $stockFilter !== 'everything';
        if ($warehouseId && $stockOnly) {
            $q->whereIn('id', WarehouseProduct::where('created_by', $creatorId)
                ->where('warehouse_id', $warehouseId)
                ->select('product_id'));
        }

        $products = $q->orderBy('name')->get();

        $warehouseQtyMap = [];
        if ($warehouseId && $products->isNotEmpty()) {
            $warehouseQtyMap = WarehouseProduct::where('created_by', $creatorId)
                ->where('warehouse_id', $warehouseId)
                ->whereIn('product_id', $products->pluck('id'))
                ->groupBy('product_id')
                ->selectRaw('product_id, SUM(quantity) as qty')
                ->pluck('qty', 'product_id')
                ->map(fn ($q) => (float) $q)
                ->all();
        }

        foreach ($products as $p) {
            if ($warehouseId) {
                $p->system_quantity = (float) ($warehouseQtyMap[$p->id] ?? 0);
            } else {
                $p->system_quantity = (float) ($p->quantity ?? 0);
            }
        }
        if ($stockFilter === 'with') {
            $products = $products->filter(fn ($p) => $p->system_quantity > 0)->values();
        } elseif ($stockFilter === 'zero') {
            $products = $products->filter(fn ($p) => $p->system_quantity <= 0)->values();
        }

        $history = StockAudit::with('warehouse')
            ->where('created_by', $creatorId)
            ->orderByDesc('id')
            ->limit(30)
            ->get();

        if ($request->boolean('print')) {
            return $this->printResponse('reports.product.print.store_check', __('Store check'), compact('products', 'warehouseId', 'checkDate'));
        }

        return view('reports.product.store_check', compact(
            'products',
            'categories',
            'warehouses',
            'warehouseId',
            'checkDate',
            'periodType',
            'periodStart',
            'periodEnd',
            'periodLabel',
            'history',
            'stockOnly',
            'stockFilter'
        ));
    }

    /**
     * Persist a stock audit snapshot (system vs physical counts).
     */
    public function storeStockAudit(Request $request)
    {
        $this->ensureStockReport('menu.dashboard.product_system.store_check');

        $creatorId = $this->creatorId();

        $validated = $request->validate([
            'warehouse_id' => [
                'required',
                'integer',
                Rule::exists('warehouses', 'id')->where(fn ($q) => $q->where('created_by', $creatorId)),
            ],
            'check_date' => 'required|date',
            'period_type' => 'required|in:all,week,month,custom',
            'week_ref' => 'nullable|date',
            'month_ref' => 'nullable|string|max:7',
            'date_from' => 'nullable|date',
            'date_to' => 'nullable|date',
            'notes' => 'nullable|string|max:2000',
            'product_ids' => 'required|array|min:1',
            'product_ids.*' => 'integer',
            'physical' => 'nullable|array',
            'physical.*' => 'nullable|numeric',
        ]);

        $periodType = $validated['period_type'];
        $periodStart = null;
        $periodEnd = null;

        if ($periodType === 'week') {
            $ref = $request->filled('week_ref') ? Carbon::parse($request->week_ref) : Carbon::now();
            $periodStart = $ref->copy()->startOfWeek()->toDateString();
            $periodEnd = $ref->copy()->endOfWeek()->toDateString();
        } elseif ($periodType === 'month') {
            $ref = $request->filled('month_ref') && preg_match('/^\d{4}-\d{2}$/', (string) $request->month_ref)
                ? Carbon::parse($request->month_ref . '-01')
                : Carbon::now()->startOfMonth();
            $periodStart = $ref->copy()->startOfMonth()->toDateString();
            $periodEnd = $ref->copy()->endOfMonth()->toDateString();
        } elseif ($periodType === 'custom') {
            $periodStart = $request->filled('date_from') ? Carbon::parse($request->date_from)->toDateString() : null;
            $periodEnd = $request->filled('date_to') ? Carbon::parse($request->date_to)->toDateString() : null;
        }

        $productIds = array_values(array_unique(array_map('intval', $validated['product_ids'])));
        $warehouseId = (int) $validated['warehouse_id'];
        $checkDate = Carbon::parse($validated['check_date'])->toDateString();

        $products = ProductService::where('created_by', $creatorId)
            ->whereIn('type', ['product', 'ingredient'])
            ->whereIn('id', $productIds)
            ->get()
            ->keyBy('id');

        if ($products->count() !== count($productIds)) {
            return redirect()
                ->route('reports.product.store-check', $request->only([
                    'warehouse_id', 'check_date', 'period_type', 'week_ref', 'month_ref', 'date_from', 'date_to',
                    'search', 'category_id', 'row_filter', 'column_filter',
                ]))
                ->with('error', __('Invalid product selection.'));
        }

        $warehouseQtyMap = WarehouseProduct::where('created_by', $creatorId)
            ->where('warehouse_id', $warehouseId)
            ->whereIn('product_id', $productIds)
            ->groupBy('product_id')
            ->selectRaw('product_id, SUM(quantity) as qty')
            ->pluck('qty', 'product_id')
            ->map(fn ($q) => (float) $q)
            ->all();

        $physicalMap = $validated['physical'] ?? [];

        $audit = DB::transaction(function () use ($validated, $products, $physicalMap, $creatorId, $periodType, $periodStart, $periodEnd, $warehouseId, $checkDate, $warehouseQtyMap) {
            $audit = StockAudit::create([
                'created_by' => $creatorId,
                'warehouse_id' => $warehouseId,
                'check_date' => $checkDate,
                'period_type' => $periodType,
                'period_start' => $periodStart,
                'period_end' => $periodEnd,
                'notes' => $validated['notes'] ?? null,
            ]);

            foreach ($products as $product) {
                $pid = (int) $product->id;
                $raw = $physicalMap[$pid] ?? null;
                $physical = ($raw === '' || $raw === null) ? null : (float) $raw;
                $system = round((float) ($warehouseQtyMap[$pid] ?? 0), 4);
                $difference = $physical === null ? null : round($physical - $system, 4);

                StockAuditLine::create([
                    'stock_audit_id' => $audit->id,
                    'product_id' => $pid,
                    'product_name' => $product->name,
                    'sku' => $product->sku,
                    'category_id' => $product->category_id,
                    'row_no' => $product->row_no,
                    'shelf_no' => $product->shelf_no,
                    'system_quantity' => $system,
                    'physical_quantity' => $physical,
                    'difference' => $difference,
                ]);
            }

            return $audit;
        });

        if ($request->boolean('apply_now')) {
            $user = \Auth::user();
            if (! \App\Services\StockAuditAdjustmentService::canApply($user)) {
                return redirect()
                    ->route('reports.product.store-check.show', $audit->id)
                    ->with('error', __('Count saved, but you may not apply it to the stock. Ask a manager to press "Apply adjustment to stock".'));
            }
            try {
                $result = app(\App\Services\StockAuditAdjustmentService::class)->apply($audit, $user);
            } catch (\RuntimeException $e) {
                return redirect()->route('reports.product.store-check.show', $audit->id)->with('error', $e->getMessage());
            }
            $message = __('Count saved and applied: :count product(s) adjusted in the stock.', ['count' => $result['adjusted']]);
            if (! empty($result['skipped'])) {
                $message .= ' ' . __('Not adjusted (variants, batch or serial tracked, adjust by hand): :list', ['list' => implode(', ', $result['skipped'])]);
            }

            return redirect()->route('reports.product.store-check.show', $audit->id)->with('success', $message);
        }

        return redirect()
            ->route('reports.product.store-check.show', $audit->id)
            ->with('success', __('Count saved as draft. It is NOT applied to the stock yet.'));
    }

    public function storeCheckHistory(Request $request)
    {
        $this->ensureStockReport('menu.dashboard.product_system.store_check');

        $creatorId = $this->creatorId();
        $warehouses = warehouse::where('created_by', $creatorId)->orderBy('name')->pluck('name', 'id');

        $warehouseId = $request->filled('warehouse_id') ? (int) $request->warehouse_id : null;
        if ($warehouseId && ! $warehouses->has($warehouseId)) {
            $warehouseId = null;
        }

        $dateFrom = $request->filled('date_from') ? Carbon::parse($request->date_from)->toDateString() : null;
        $dateTo = $request->filled('date_to') ? Carbon::parse($request->date_to)->toDateString() : null;

        $query = StockAudit::with('warehouse')
            ->where('created_by', $creatorId)
            ->withCount('lines');

        if ($warehouseId) {
            $query->where('warehouse_id', $warehouseId);
        }

        if ($dateFrom) {
            $query->whereDate(DB::raw('COALESCE(check_date, DATE(created_at))'), '>=', $dateFrom);
        }
        if ($dateTo) {
            $query->whereDate(DB::raw('COALESCE(check_date, DATE(created_at))'), '<=', $dateTo);
        }

        $audits = $query
            ->orderByRaw('COALESCE(check_date, DATE(created_at)) DESC')
            ->orderByDesc('id')
            ->paginate(25)
            ->appends($request->query());

        return view('reports.product.store_check_history', compact(
            'audits',
            'warehouses',
            'warehouseId',
            'dateFrom',
            'dateTo'
        ));
    }

    public function storeCheckShow(Request $request, $id)
    {
        $this->ensureStockReport('menu.dashboard.product_system.store_check');

        $audit = StockAudit::with(['warehouse', 'lines'])
            ->where('created_by', $this->creatorId())
            ->findOrFail($id);

        // Which lines to list: counted (default), diff (differences only) or all.
        $show = $request->input('show', 'counted');
        if (! in_array($show, ['counted', 'diff', 'all'], true)) {
            $show = 'counted';
        }
        $isDiff = fn ($l) => $l->difference !== null && (float) $l->difference != 0;
        $visibleLines = $audit->lines
            ->filter(fn ($l) => match ($show) {
                'counted' => $l->physical_quantity !== null,
                'diff' => $isDiff($l),
                default => true,
            })
            ->sortBy(fn ($l) => [
                $isDiff($l) ? 0 : ($l->physical_quantity !== null ? 1 : 2),
                mb_strtolower((string) $l->product_name),
            ])
            ->values();

        if ($request->boolean('print')) {
            return view('reports.product.print.store_check_show', compact('audit', 'show', 'visibleLines'));
        }

        if ($request->input('export') === 'xlsx') {
            return \Maatwebsite\Excel\Facades\Excel::download(
                new \App\Exports\StoreCheckExport($audit, $visibleLines, $show),
                'store-check-' . $audit->id . '-' . $show . '.xlsx'
            );
        }

        return view('reports.product.store_check_show', compact('audit', 'show', 'visibleLines'));
    }

    /**
     * Apply a saved store check's differences to the warehouse stock.
     */
    public function storeCheckApply(Request $request, $id)
    {
        $this->ensureStockReport('menu.dashboard.product_system.store_check');

        $user = \Auth::user();
        if (! \App\Services\StockAuditAdjustmentService::canApply($user)) {
            return redirect()->back()->with('error', __('Permission denied.'));
        }

        $audit = StockAudit::with('warehouse')
            ->where('created_by', $this->creatorId())
            ->findOrFail($id);

        try {
            $result = app(\App\Services\StockAuditAdjustmentService::class)->apply($audit, $user);
        } catch (\RuntimeException $e) {
            return redirect()->route('reports.product.store-check.show', $audit->id)->with('error', $e->getMessage());
        }

        $message = __(':count product(s) adjusted in the stock.', ['count' => $result['adjusted']]);
        if (! empty($result['skipped'])) {
            $message .= ' ' . __('Not adjusted (variants, batch or serial tracked, adjust by hand): :list', ['list' => implode(', ', $result['skipped'])]);
        }

        return redirect()->route('reports.product.store-check.show', $audit->id)->with('success', $message);
    }

    /**
     * Warehouse-wise stock with row/shelf from product master.
     */
    public function warehouseStock(Request $request)
    {
        $this->ensureStockReport('menu.dashboard.product_system.warehouse_stock');

        $creatorId = $this->creatorId();
        $warehouses = warehouse::where('created_by', $creatorId)->orderBy('name')->get();

        $query = WarehouseProduct::query()
            ->leftJoin('product_services', 'warehouse_products.product_id', '=', 'product_services.id')
            ->join('warehouses', 'warehouse_products.warehouse_id', '=', 'warehouses.id')
            ->where('warehouse_products.created_by', $creatorId)
            ->where(function ($q) use ($creatorId) {
                $q->whereNull('product_services.id')
                    ->orWhere('product_services.created_by', $creatorId);
            })
            ->select([
                'warehouse_products.id',
                'warehouse_products.warehouse_id',
                'warehouse_products.product_id',
                'warehouse_products.quantity',
                'warehouses.name as warehouse_name',
                'product_services.sku',
                'product_services.deleted_at',
                'product_services.category_id',
                'psc.name as category_name',
            ])
            ->leftJoin('product_service_categories as psc', 'psc.id', '=', 'product_services.category_id')
            ->selectRaw('COALESCE(product_services.name, ?) as product_name_raw', [__('Product deleted')])
            ->selectRaw('COALESCE(NULLIF(warehouse_products.row_no, ""), NULLIF(product_services.row_no, "")) as row_no')
            ->selectRaw('COALESCE(NULLIF(warehouse_products.shelf_no, ""), NULLIF(product_services.shelf_no, "")) as shelf_no');

        if ($request->filled('warehouse_id')) {
            $query->where('warehouse_products.warehouse_id', (int) $request->warehouse_id);
        }
        if ($request->filled('category_id')) {
            $query->where('product_services.category_id', (int) $request->category_id);
        }
        $stockFilter = (string) $request->input('stock_filter', 'all');
        if ($stockFilter === 'with') {
            $query->where('warehouse_products.quantity', '>', 0);
        } elseif ($stockFilter === 'zero') {
            $query->where('warehouse_products.quantity', '<=', 0);
        }
        if ($request->filled('search')) {
            $s = '%' . trim((string) $request->search) . '%';
            $query->where(function ($qq) use ($s) {
                $qq->where('product_services.name', 'like', $s)
                    ->orWhere('product_services.sku', 'like', $s)
                    ->orWhereRaw('CAST(warehouse_products.product_id AS CHAR) like ?', [$s]);
            });
        }
        $categories = ProductServiceCategory::where('created_by', $creatorId)->orderBy('name')->pluck('name', 'id');

        $rows = $query->orderBy('warehouses.name')->orderBy('product_name_raw')->get()->map(function ($r) {
            $name = $r->product_name_raw ?: __('Product deleted');
            if (empty($r->sku) && (empty($r->product_name_raw) || $r->product_name_raw === __('Product deleted'))) {
                $name = __('Product deleted') . ' (#' . $r->product_id . ')';
            } elseif (! empty($r->deleted_at)) {
                $name .= ' (' . __('Product deleted') . ')';
            }
            $r->product_name = $name;

            return $r;
        });

        if ($request->boolean('print')) {
            return $this->printResponse('reports.product.print.warehouse_stock', __('Warehouse stock'), compact('rows'));
        }

        return view('reports.product.warehouse_stock', compact('rows', 'warehouses', 'categories'));
    }

    /**
     * Total stock value: qty × purchase/sale, with and without VAT. All warehouses or one.
     */
    public function totalStockValue(Request $request)
    {
        $this->ensureStockReport('menu.dashboard.product_system.total_stock_value');

        [
            'rows' => $rows,
            'warehouses' => $warehouses,
            'totals' => $totals,
        ] = $this->totalStockValueData($request);

        if ($request->boolean('print')) {
            return $this->printResponse('reports.product.print.total_stock_value', __('Total stock value'), compact('rows', 'totals'));
        }

        return view('reports.product.total_stock_value', compact('rows', 'warehouses', 'totals'));
    }

    public function totalStockValueExport(Request $request)
    {
        $this->ensureStockReport('menu.dashboard.product_system.total_stock_value');

        ['rows' => $rows, 'totals' => $totals] = $this->totalStockValueData($request);

        $fileName = 'total_stock_value_' . date('Y-m-d_His') . '.csv';
        $headers = [
            'Content-type' => 'text/csv',
            'Content-Disposition' => "attachment; filename=$fileName",
            'Pragma' => 'no-cache',
            'Cache-Control' => 'must-revalidate, post-check=0, pre-check=0',
            'Expires' => '0',
        ];

        $callback = function () use ($rows, $totals) {
            $file = fopen('php://output', 'w');
            fprintf($file, chr(0xEF) . chr(0xBB) . chr(0xBF));
            fputcsv($file, [
                __('ID'),
                __('SKU'),
                __('Description'),
                __('Warehouse'),
                __('QTY'),
                __('Unit Price (Purchase)'),
                __('Unit Price (Sale)'),
                __('Purchase Value (without VAT)'),
                __('Purchase Value (with VAT)'),
                __('Sale Value (without VAT)'),
                __('Sale Value (with VAT)'),
            ]);

            foreach ($rows as $r) {
                fputcsv($file, [
                    $r->product_id,
                    $r->sku ?: '',
                    $r->description,
                    $r->warehouse_name ?: '',
                    $r->qty,
                    $r->unit_purchase_price ?? 0,
                    $r->unit_sale_price ?? 0,
                    $r->purchase_ex_vat,
                    $r->purchase_inc_vat,
                    $r->sale_ex_vat,
                    $r->sale_inc_vat,
                ]);
            }

            fputcsv($file, []);
            fputcsv($file, [
                '',
                '',
                __('Total'),
                '',
                $totals['qty'],
                '',
                '',
                $totals['purchase_ex_vat'],
                $totals['purchase_inc_vat'],
                $totals['sale_ex_vat'],
                $totals['sale_inc_vat'],
            ]);

            fclose($file);
        };

        return response()->stream($callback, 200, $headers);
    }

    protected function totalStockValueData(Request $request): array
    {
        $creatorId = $this->creatorId();
        $warehouses = warehouse::where('created_by', $creatorId)->orderBy('name')->get();
        $warehouseId = $request->filled('warehouse_id') ? (int) $request->warehouse_id : 0;

        if ($warehouseId > 0) {
            $query = WarehouseProduct::query()
                ->join('product_services', 'warehouse_products.product_id', '=', 'product_services.id')
                ->join('warehouses', 'warehouse_products.warehouse_id', '=', 'warehouses.id')
                ->where('warehouse_products.created_by', $creatorId)
                ->where('product_services.created_by', $creatorId)
                ->where('product_services.type', 'product')
                ->where('warehouse_products.warehouse_id', $warehouseId)
                ->where('warehouse_products.quantity', '!=', 0)
                ->select([
                    'product_services.id as product_id',
                    'product_services.sku',
                    'product_services.name',
                    'product_services.description',
                    'product_services.purchase_price',
                    'product_services.sale_price',
                    'product_services.sale_price_type',
                    'product_services.tax_id',
                    'warehouse_products.quantity as qty',
                    'warehouses.name as warehouse_name',
                ]);

            if ($request->filled('search')) {
                $s = '%' . trim((string) $request->search) . '%';
                $query->where(function ($qq) use ($s) {
                    $qq->where('product_services.name', 'like', $s)
                        ->orWhere('product_services.sku', 'like', $s)
                        ->orWhere('product_services.description', 'like', $s)
                        ->orWhere('product_services.id', 'like', $s);
                });
            }

            $raw = $query->orderBy('product_services.name')->get();
        } else {
            $query = ProductService::query()
                ->where('created_by', $creatorId)
                ->where('type', 'product')
                ->where('quantity', '!=', 0)
                ->select([
                    'id as product_id',
                    'sku',
                    'name',
                    'description',
                    'purchase_price',
                    'sale_price',
                    'sale_price_type',
                    'tax_id',
                    'quantity as qty',
                ]);

            if ($request->filled('search')) {
                $s = '%' . trim((string) $request->search) . '%';
                $query->where(function ($qq) use ($s) {
                    $qq->where('name', 'like', $s)
                        ->orWhere('sku', 'like', $s)
                        ->orWhere('description', 'like', $s)
                        ->orWhere('id', 'like', $s);
                });
            }

            $raw = $query->orderBy('name')->get();
        }

        $rows = collect();
        $totals = [
            'qty' => 0.0,
            'purchase_ex_vat' => 0.0,
            'purchase_inc_vat' => 0.0,
            'sale_ex_vat' => 0.0,
            'sale_inc_vat' => 0.0,
        ];

        foreach ($raw as $item) {
            $qty = (float) ($item->qty ?? 0);
            $purchaseUnit = (float) ($item->purchase_price ?? 0);
            $saleUnit = (float) ($item->sale_price ?? 0);
            $taxRate = (float) Utility::totalTaxRate((string) ($item->tax_id ?? ''));
            $saleType = (string) ($item->sale_price_type ?? 'exclusive');

            $purchaseEx = $qty * $purchaseUnit;
            $purchaseInc = $taxRate > 0 ? $purchaseEx * (1 + ($taxRate / 100)) : $purchaseEx;

            if ($saleType === 'inclusive') {
                $saleInc = $qty * $saleUnit;
                $saleEx = $taxRate > 0 ? $saleInc / (1 + ($taxRate / 100)) : $saleInc;
            } else {
                $saleEx = $qty * $saleUnit;
                $saleInc = $taxRate > 0 ? $saleEx * (1 + ($taxRate / 100)) : $saleEx;
            }

            $desc = trim((string) ($item->name ?? ''));
            $extra = trim((string) ($item->description ?? ''));
            if ($extra !== '') {
                $desc = $desc !== '' ? ($desc . ' — ' . $extra) : $extra;
            }

            $row = (object) [
                'product_id' => (int) $item->product_id,
                'sku' => $item->sku,
                'description' => $desc,
                'warehouse_name' => $warehouseId > 0 ? ($item->warehouse_name ?? '') : __('All warehouses'),
                'qty' => $qty,
                'unit_purchase_price' => round($purchaseUnit, 4),
                'unit_sale_price' => round($saleUnit, 4),
                'purchase_ex_vat' => round($purchaseEx, 2),
                'purchase_inc_vat' => round($purchaseInc, 2),
                'sale_ex_vat' => round($saleEx, 2),
                'sale_inc_vat' => round($saleInc, 2),
            ];

            $rows->push($row);
            $totals['qty'] += $qty;
            $totals['purchase_ex_vat'] += $purchaseEx;
            $totals['purchase_inc_vat'] += $purchaseInc;
            $totals['sale_ex_vat'] += $saleEx;
            $totals['sale_inc_vat'] += $saleInc;
        }

        foreach (['qty', 'purchase_ex_vat', 'purchase_inc_vat', 'sale_ex_vat', 'sale_inc_vat'] as $k) {
            $totals[$k] = round($totals[$k], 2);
        }

        return compact('rows', 'warehouses', 'totals');
    }

    /**
     * High-rotation / best-selling products from invoice & POS stock movements.
     */
    public function highRotation(Request $request)
    {
        $this->ensureStockReport('menu.dashboard.product_system.high_rotation');

        [
            'rows' => $rows,
            'dateFrom' => $dateFrom,
            'dateTo' => $dateTo,
            'sortBy' => $sortBy,
            'limit' => $limit,
        ] = $this->highRotationData($request);

        if ($request->boolean('print')) {
            return $this->printResponse('reports.product.print.high_rotation', __('High-value stock movements'), compact('rows', 'dateFrom', 'dateTo'));
        }

        return view('reports.product.high_rotation', compact('rows', 'dateFrom', 'dateTo', 'sortBy', 'limit'));
    }

    public function highRotationExport(Request $request)
    {
        $this->ensureStockReport('menu.dashboard.product_system.high_rotation');

        ['rows' => $rows] = $this->highRotationData($request);

        $fileName = 'high_value_stock_movements_' . date('Y-m-d_His') . '.csv';
        $headers = [
            'Content-type' => 'text/csv',
            'Content-Disposition' => "attachment; filename=$fileName",
            'Pragma' => 'no-cache',
            'Cache-Control' => 'must-revalidate, post-check=0, pre-check=0',
            'Expires' => '0',
        ];

        $callback = function () use ($rows) {
            $file = fopen('php://output', 'w');
            fprintf($file, chr(0xEF) . chr(0xBB) . chr(0xBF));
            fputcsv($file, [
                __('Rank'),
                __('ID'),
                __('SKU'),
                __('Description'),
                __('Qty sold'),
                __('Movements'),
                __('Est. sale value'),
                __('Current stock'),
                __('Rotation'),
            ]);

            foreach ($rows as $i => $r) {
                fputcsv($file, [
                    $i + 1,
                    $r->product_id,
                    $r->sku ?: '',
                    $r->description,
                    $r->qty_sold,
                    $r->movements,
                    $r->sale_value,
                    $r->current_stock,
                    $r->rotation,
                ]);
            }

            fclose($file);
        };

        return response()->stream($callback, 200, $headers);
    }

    protected function highRotationData(Request $request): array
    {
        $creatorId = $this->creatorId();
        $dateFrom = $request->input('date_from', now()->subDays(30)->format('Y-m-d'));
        $dateTo = $request->input('date_to', now()->format('Y-m-d'));
        $sortBy = in_array($request->input('sort_by'), ['qty', 'value', 'rotation'], true)
            ? $request->input('sort_by')
            : 'qty';
        $limit = max(10, min(500, (int) $request->input('limit', 50)));

        $types = ['invoice', 'pos'];
        if ($request->input('source') === 'invoice') {
            $types = ['invoice'];
        } elseif ($request->input('source') === 'pos') {
            $types = ['pos'];
        }

        $q = DB::table('stock_reports as sr')
            ->join('product_services as p', 'p.id', '=', 'sr.product_id')
            ->where('sr.created_by', $creatorId)
            ->where('p.created_by', $creatorId)
            ->whereIn('sr.type', $types)
            ->whereDate('sr.created_at', '>=', $dateFrom)
            ->whereDate('sr.created_at', '<=', $dateTo)
            ->select([
                'p.id as product_id',
                'p.sku',
                'p.name',
                'p.description',
                'p.sale_price',
                'p.quantity as current_stock',
                DB::raw('SUM(ABS(sr.quantity)) as qty_sold'),
                DB::raw('COUNT(sr.id) as movements'),
            ])
            ->groupBy('p.id', 'p.sku', 'p.name', 'p.description', 'p.sale_price', 'p.quantity');

        if ($request->filled('search')) {
            $s = '%' . trim((string) $request->search) . '%';
            $q->where(function ($qq) use ($s) {
                $qq->where('p.name', 'like', $s)
                    ->orWhere('p.sku', 'like', $s)
                    ->orWhere('p.description', 'like', $s)
                    ->orWhere('p.id', 'like', $s);
            });
        }

        $raw = $q->get();

        $rows = $raw->map(function ($item) {
            $qtySold = (float) $item->qty_sold;
            $salePrice = (float) ($item->sale_price ?? 0);
            $saleValue = round($qtySold * $salePrice, 2);
            $currentStock = (float) ($item->current_stock ?? 0);
            $rotation = $currentStock > 0
                ? round($qtySold / $currentStock, 2)
                : ($qtySold > 0 ? round($qtySold, 2) : 0);

            $desc = trim((string) ($item->name ?? ''));
            $extra = trim((string) ($item->description ?? ''));
            if ($extra !== '') {
                $desc = $desc !== '' ? ($desc . ' — ' . $extra) : $extra;
            }

            return (object) [
                'product_id' => (int) $item->product_id,
                'sku' => $item->sku,
                'description' => $desc,
                'qty_sold' => round($qtySold, 2),
                'movements' => (int) $item->movements,
                'sale_value' => $saleValue,
                'current_stock' => round($currentStock, 2),
                'rotation' => $rotation,
            ];
        });

        if ($sortBy === 'value') {
            $rows = $rows->sortByDesc('sale_value')->values();
        } elseif ($sortBy === 'rotation') {
            $rows = $rows->sortByDesc('rotation')->values();
        } else {
            $rows = $rows->sortByDesc('qty_sold')->values();
        }

        $rows = $rows->take($limit)->values();

        return compact('rows', 'dateFrom', 'dateTo', 'sortBy', 'limit');
    }

    /**
     * Warehouse transfer / loss / delete stock movements.
     */
    public function stockMovement(Request $request)
    {
        $this->ensureStockReport('menu.dashboard.product_system.stock_movement');

        [
            'rows' => $rows,
            'dateFrom' => $dateFrom,
            'dateTo' => $dateTo,
            'sortBy' => $sortBy,
            'limit' => $limit,
        ] = $this->stockMovementData($request);

        if ($request->boolean('print')) {
            return $this->printResponse('reports.product.print.stock_movement', __('Stock Movement report'), compact('rows', 'dateFrom', 'dateTo'));
        }

        $categories = ProductServiceCategory::where('created_by', $this->creatorId())->orderBy('name')->pluck('name', 'id');
        $warehouseList = warehouse::where('created_by', $this->creatorId())->orderBy('name')->pluck('name', 'id');

        return view('reports.product.stock_movement', compact('rows', 'dateFrom', 'dateTo', 'sortBy', 'limit', 'categories', 'warehouseList'));
    }

    public function stockMovementExport(Request $request)
    {
        $this->ensureStockReport('menu.dashboard.product_system.stock_movement');

        ['rows' => $rows] = $this->stockMovementData($request);

        $fileName = 'stock_movement_report_' . date('Y-m-d_His') . '.csv';
        $headers = [
            'Content-type' => 'text/csv',
            'Content-Disposition' => "attachment; filename=$fileName",
            'Pragma' => 'no-cache',
            'Cache-Control' => 'must-revalidate, post-check=0, pre-check=0',
            'Expires' => '0',
        ];

        $callback = function () use ($rows) {
            $file = fopen('php://output', 'w');
            fprintf($file, chr(0xEF) . chr(0xBB) . chr(0xBF));
            fputcsv($file, [
                __('#'),
                __('Date'),
                __('ID'),
                __('SKU'),
                __('Description'),
                __('Category'),
                __('Movement'),
                __('From'),
                __('To'),
                __('Current stock'),
                __('Reason'),
                __('Type'),
            ]);

            foreach ($rows as $i => $r) {
                fputcsv($file, [
                    $i + 1,
                    $r->sort_date ? date('Y-m-d H:i', strtotime($r->sort_date)) : '',
                    $r->product_id,
                    $r->sku ?: '',
                    $r->description,
                    $r->category ?? '',
                    $r->movement,
                    $r->from_warehouse,
                    $r->to_warehouse,
                    $r->to_warehouse_stock !== null ? $r->to_warehouse_stock : '',
                    $r->reason,
                    $r->transaction_kind,
                ]);
            }

            fclose($file);
        };

        return response()->stream($callback, 200, $headers);
    }

    public function stockMovementDetail(Request $request, string $kind, int $id)
    {
        $this->ensureStockReport('menu.dashboard.product_system.stock_movement');
        $creatorId = $this->creatorId();

        if ($kind === 'loss') {
            $loss = WarehouseLoss::with(['warehouse', 'product'])
                ->where('created_by', $creatorId)
                ->where('id', $id)
                ->firstOrFail();

            return response()->json([
                'kind' => 'loss',
                'title' => __('Loss / write-off'),
                'write_off_no' => $loss->write_off_no,
                'product' => $loss->product->name ?? ('#' . $loss->product_id),
                'sku' => $loss->product->sku ?? '',
                'quantity' => (float) $loss->quantity,
                'date' => optional($loss->date)->format('Y-m-d'),
                'datetime' => optional($loss->created_at)->format('Y-m-d H:i:s'),
                'reason' => $loss->reason ?: '—',
                'from_warehouse' => $loss->warehouse->name ?? ('#' . $loss->warehouse_id),
                'to_warehouse' => '—',
                'performed_by' => $loss->issuer_name ?: '—',
                'authorized_by' => $loss->authorized_by ?: '—',
                'witness_name' => $loss->witness_name ?: '—',
                'unit_cost' => (float) ($loss->unit_cost ?? 0),
                'cost_of_goods' => (float) ($loss->cost_of_goods ?? 0),
                'delivery_destination' => $loss->delivery_destination ?: '—',
            ]);
        }

        if ($kind === 'delete') {
            $sr = StockReport::with('product')
                ->where('created_by', $creatorId)
                ->where('id', $id)
                ->whereIn('type', ['transfer_reversal_out', 'transfer_reversal_in', 'product_delete'])
                ->firstOrFail();

            $from = '—';
            $to = '—';
            $desc = (string) ($sr->description ?? '');
            if (preg_match('/:\s*(.+?)\s*→\s*(.+)$/u', $desc, $m)) {
                $from = trim($m[1]);
                $to = trim($m[2]);
            }

            return response()->json([
                'kind' => 'delete',
                'title' => __('Delete'),
                'product' => $sr->product->name ?? ('#' . $sr->product_id),
                'sku' => $sr->product->sku ?? '',
                'quantity' => (float) $sr->quantity,
                'date' => optional($sr->created_at)->format('Y-m-d'),
                'datetime' => optional($sr->created_at)->format('Y-m-d H:i:s'),
                'reason' => $desc !== '' ? $desc : '—',
                'from_warehouse' => $from,
                'to_warehouse' => $to,
                'performed_by' => '—',
                'type' => $sr->type,
                'reference_id' => (int) $sr->type_id,
            ]);
        }

        abort(404);
    }

    protected function stockMovementData(Request $request): array
    {
        $creatorId = $this->creatorId();
        $dateFrom = $request->input('date_from', now()->subDays(30)->format('Y-m-d'));
        $dateTo = $request->input('date_to', now()->format('Y-m-d'));
        $sortBy = in_array($request->input('sort_by'), ['date', 'qty'], true)
            ? $request->input('sort_by')
            : 'date';
        $limit = max(10, min(500, (int) $request->input('limit', 50)));
        $source = $request->input('source', '');
        $search = trim((string) $request->input('search', ''));
        $categoryId = (int) $request->input('category_id', 0);
        $warehouseId = (int) $request->input('warehouse_id', 0);
        $srHasWarehouse = \Illuminate\Support\Facades\Schema::hasColumn('stock_reports', 'warehouse_id');
        $warehouseNames = warehouse::where('created_by', $creatorId)->pluck('name', 'id');

        // Category: column on every row, optional filter.
        $withCategory = function ($q) use ($categoryId) {
            $q->leftJoin('product_service_categories as pc', 'pc.id', '=', 'p.category_id')
                ->addSelect('pc.name as category_name');
            if ($categoryId > 0) {
                $q->where('p.category_id', $categoryId);
            }

            return $q;
        };
        $describe = function ($item) {
            $desc = trim((string) ($item->name ?? ''));
            $extra = trim((string) ($item->product_description ?? ''));
            if ($extra !== '') {
                $desc = $desc !== '' ? ($desc . ' — ' . $extra) : $extra;
            }

            return $desc;
        };
        $searchIn = function ($q, array $extraColumns) use ($search) {
            if ($search === '') {
                return;
            }
            $s = '%' . $search . '%';
            $q->where(function ($qq) use ($s, $extraColumns) {
                $qq->where('p.name', 'like', $s)
                    ->orWhere('p.sku', 'like', $s)
                    ->orWhere('p.description', 'like', $s)
                    ->orWhere('p.id', 'like', $s);
                foreach ($extraColumns as $col) {
                    $qq->orWhere($col, 'like', $s);
                }
            });
        };

        $rows = collect();

        if ($source === '' || $source === 'transfer') {
            $transferQ = DB::table('warehouse_transfers as wt')
                ->join('product_services as p', 'p.id', '=', 'wt.product_id')
                ->leftJoin('warehouses as wf', 'wf.id', '=', 'wt.from_warehouse')
                ->leftJoin('warehouses as wto', 'wto.id', '=', 'wt.to_warehouse')
                ->where('wt.created_by', $creatorId)
                ->where('p.created_by', $creatorId)
                ->whereDate('wt.date', '>=', $dateFrom)
                ->whereDate('wt.date', '<=', $dateTo)
                ->select([
                    'wt.id as ref_id',
                    'wt.product_id',
                    'p.sku',
                    'p.name',
                    'p.description as product_description',
                    'wt.quantity',
                    'wt.date',
                    'wt.created_at',
                    'wf.name as from_name',
                    'wto.name as to_name',
                    DB::raw('(SELECT COALESCE(SUM(wp.quantity), 0) FROM warehouse_products wp WHERE wp.warehouse_id = wt.to_warehouse AND wp.product_id = wt.product_id) as to_stock'),
                ]);
            $withCategory($transferQ);
            if ($warehouseId > 0) {
                $transferQ->where(fn ($q) => $q->where('wt.from_warehouse', $warehouseId)->orWhere('wt.to_warehouse', $warehouseId));
            }
            $searchIn($transferQ, ['wf.name', 'wto.name']);

            foreach ($transferQ->get() as $item) {
                $rows->push((object) [
                    'detail_kind' => null,
                    'detail_id' => null,
                    'detail_url' => route('reports.product.document', ['docType' => 'warehouse_transfer', 'id' => (int) $item->ref_id]),
                    'transaction_kind' => 'transfer',
                    'product_id' => (int) $item->product_id,
                    'sku' => $item->sku,
                    'description' => $describe($item),
                    'category' => $item->category_name ?? null,
                    'movement' => round((float) $item->quantity, 2),
                    'from_warehouse' => $item->from_name ?: '—',
                    'to_warehouse' => $item->to_name ?: '—',
                    'to_warehouse_stock' => $item->to_stock !== null ? round((float) $item->to_stock, 2) : null,
                    'reason' => '—',
                    'sort_date' => $item->created_at ?: ($item->date . ' 00:00:00'),
                ]);
            }
        }

        if ($source === '' || $source === 'loss') {
            $lossQ = DB::table('warehouse_losses as wl')
                ->join('product_services as p', 'p.id', '=', 'wl.product_id')
                ->leftJoin('warehouses as wh', 'wh.id', '=', 'wl.warehouse_id')
                ->where('wl.created_by', $creatorId)
                ->where('p.created_by', $creatorId)
                ->whereDate('wl.date', '>=', $dateFrom)
                ->whereDate('wl.date', '<=', $dateTo)
                ->select([
                    'wl.id as ref_id',
                    'wl.product_id',
                    'wl.warehouse_id',
                    'p.sku',
                    'p.name',
                    'p.description as product_description',
                    'wl.quantity',
                    'wl.date',
                    'wl.created_at',
                    'wl.reason',
                    'wh.name as from_name',
                    DB::raw('(SELECT COALESCE(SUM(wp.quantity), 0) FROM warehouse_products wp WHERE wp.warehouse_id = wl.warehouse_id AND wp.product_id = wl.product_id) as wh_stock'),
                ]);
            $withCategory($lossQ);
            if ($warehouseId > 0) {
                $lossQ->where('wl.warehouse_id', $warehouseId);
            }
            $searchIn($lossQ, ['wl.reason', 'wh.name', 'wl.write_off_no']);

            foreach ($lossQ->get() as $item) {
                $rows->push((object) [
                    'detail_kind' => 'loss',
                    'detail_id' => (int) $item->ref_id,
                    'detail_url' => null,
                    'transaction_kind' => 'loss',
                    'product_id' => (int) $item->product_id,
                    'sku' => $item->sku,
                    'description' => $describe($item),
                    'category' => $item->category_name ?? null,
                    'movement' => round((float) $item->quantity, 2),
                    'from_warehouse' => $item->from_name ?: '—',
                    'to_warehouse' => '—',
                    'to_warehouse_stock' => $item->wh_stock !== null ? round((float) $item->wh_stock, 2) : null,
                    'reason' => $item->reason ?: '—',
                    'sort_date' => $item->created_at ?: ($item->date . ' 00:00:00'),
                ]);
            }
        }

        if ($source === '' || $source === 'delete') {
            $deleteQ = DB::table('stock_reports as sr')
                ->join('product_services as p', 'p.id', '=', 'sr.product_id')
                ->where('sr.created_by', $creatorId)
                ->where('p.created_by', $creatorId)
                ->whereIn('sr.type', ['transfer_reversal_out', 'product_delete'])
                ->whereDate('sr.created_at', '>=', $dateFrom)
                ->whereDate('sr.created_at', '<=', $dateTo)
                ->select([
                    'sr.id as ref_id',
                    'sr.product_id',
                    'p.sku',
                    'p.name',
                    'p.description as product_description',
                    'sr.quantity',
                    'sr.created_at',
                    'sr.description as ledger_description',
                    'sr.type',
                ]);
            $withCategory($deleteQ);
            if ($warehouseId > 0 && $srHasWarehouse) {
                $deleteQ->where('sr.warehouse_id', $warehouseId);
            }
            $searchIn($deleteQ, ['sr.description']);

            foreach ($deleteQ->get() as $item) {
                $from = '—';
                $to = '—';
                $ledgerDesc = (string) ($item->ledger_description ?? '');
                if (preg_match('/:\s*(.+?)\s*→\s*(.+)$/u', $ledgerDesc, $m)) {
                    $from = trim($m[1]);
                    $to = trim($m[2]);
                }

                $rows->push((object) [
                    'detail_kind' => 'delete',
                    'detail_id' => (int) $item->ref_id,
                    'detail_url' => null,
                    'transaction_kind' => 'delete',
                    'product_id' => (int) $item->product_id,
                    'sku' => $item->sku,
                    'description' => $describe($item),
                    'category' => $item->category_name ?? null,
                    'movement' => round((float) $item->quantity, 2),
                    'from_warehouse' => $from,
                    'to_warehouse' => $to,
                    'to_warehouse_stock' => null,
                    'reason' => $ledgerDesc !== '' ? $ledgerDesc : '—',
                    'sort_date' => $item->created_at,
                ]);
            }
        }

        // POS sales and store check / stock introduction adjustments come
        // from the stock ledger; both carry the warehouse they moved.
        $ledgerSources = [];
        if ($source === '' || $source === 'pos') {
            $ledgerSources['pos'] = ['pos'];
        }
        if ($source === '' || $source === 'adjustment') {
            $ledgerSources['adjustment'] = ['stock_adjustment', 'stock_introduction'];
        }
        foreach ($ledgerSources as $kind => $types) {
            $ledgerQ = DB::table('stock_reports as sr')
                ->join('product_services as p', 'p.id', '=', 'sr.product_id')
                ->where('sr.created_by', $creatorId)
                ->where('p.created_by', $creatorId)
                ->whereIn('sr.type', $types)
                ->whereDate('sr.created_at', '>=', $dateFrom)
                ->whereDate('sr.created_at', '<=', $dateTo)
                ->select(array_merge([
                    'sr.id as ref_id',
                    'sr.type_id',
                    'sr.type',
                    'sr.product_id',
                    'p.sku',
                    'p.name',
                    'p.description as product_description',
                    'sr.quantity',
                    'sr.created_at',
                    'sr.description as ledger_description',
                    'p.quantity as current_stock',
                ], $srHasWarehouse ? [
                    'sr.warehouse_id',
                    DB::raw('(SELECT SUM(wp.quantity) FROM warehouse_products wp WHERE wp.warehouse_id = sr.warehouse_id AND wp.product_id = sr.product_id) as wh_stock'),
                ] : []));
            $withCategory($ledgerQ);
            if ($warehouseId > 0 && $srHasWarehouse) {
                $ledgerQ->where('sr.warehouse_id', $warehouseId);
            }
            $searchIn($ledgerQ, ['sr.description']);

            foreach ($ledgerQ->get() as $item) {
                $whName = ($srHasWarehouse && ! empty($item->warehouse_id)) ? ($warehouseNames[$item->warehouse_id] ?? ('#' . $item->warehouse_id)) : '—';
                $stock = ($srHasWarehouse && ! empty($item->warehouse_id) && $item->wh_stock !== null)
                    ? round((float) $item->wh_stock, 2)
                    : ($item->current_stock !== null ? round((float) $item->current_stock, 2) : null);
                $ledgerDesc = trim((string) ($item->ledger_description ?? ''));

                if ($kind === 'pos') {
                    $rows->push((object) [
                        'detail_kind' => null,
                        'detail_id' => null,
                        'detail_url' => (int) $item->type_id > 0 ? route('reports.product.document', ['docType' => 'pos', 'id' => (int) $item->type_id]) : null,
                        'transaction_kind' => 'pos',
                        'product_id' => (int) $item->product_id,
                        'sku' => $item->sku,
                        'description' => $describe($item),
                        'category' => $item->category_name ?? null,
                        // Sales move stock out: negative movement shows the actual
                        // deducted quantity (e.g. option qty 40 -> -40).
                        'movement' => -round((float) $item->quantity, 2),
                        'from_warehouse' => $whName,
                        'to_warehouse' => '—',
                        'to_warehouse_stock' => $stock,
                        'reason' => $ledgerDesc !== '' ? $ledgerDesc : __('POS sale'),
                        'sort_date' => $item->created_at,
                    ]);
                } else {
                    // Signed: + adds stock (to the warehouse), - removes it (from it).
                    $qty = round((float) $item->quantity, 2);
                    $isStoreCheck = $item->type === 'stock_adjustment' && (int) $item->type_id > 0 && str_starts_with($ledgerDesc, 'Store Check');
                    $rows->push((object) [
                        'detail_kind' => null,
                        'detail_id' => null,
                        'detail_url' => $isStoreCheck ? route('reports.product.store-check.show', (int) $item->type_id) : null,
                        'transaction_kind' => $item->type === 'stock_introduction' ? 'stock introduction' : 'adjustment',
                        'product_id' => (int) $item->product_id,
                        'sku' => $item->sku,
                        'description' => $describe($item),
                        'category' => $item->category_name ?? null,
                        'movement' => $qty,
                        'from_warehouse' => $qty < 0 ? $whName : '—',
                        'to_warehouse' => $qty < 0 ? '—' : $whName,
                        'to_warehouse_stock' => $stock,
                        'reason' => $ledgerDesc !== '' ? $ledgerDesc : '—',
                        'sort_date' => $item->created_at,
                    ]);
                }
            }
        }

        if ($sortBy === 'qty') {
            $rows = $rows->sortByDesc('movement')->values();
        } else {
            $rows = $rows->sortByDesc('sort_date')->values();
        }

        $rows = $rows->take($limit)->values();

        return compact('rows', 'dateFrom', 'dateTo', 'sortBy', 'limit');
    }
    /**
     * Products with zero or negative on-hand quantity.
     */
    public function outOfStock(Request $request)
    {
        $this->ensureStockReport('menu.dashboard.product_system.out_of_stock');

        ['products' => $products, 'categories' => $categories] = $this->outOfStockData($request);

        if ($request->boolean('print')) {
            return $this->printResponse('reports.product.print.out_of_stock', __('Out-of-stock products'), compact('products'));
        }

        return view('reports.product.out_of_stock', compact('products', 'categories'));
    }

    public function outOfStockExport(Request $request)
    {
        $this->ensureStockReport('menu.dashboard.product_system.out_of_stock');

        ['products' => $products] = $this->outOfStockData($request);

        $fileName = 'out_of_stock_products_' . date('Y-m-d_His') . '.csv';
        $headers = [
            'Content-type' => 'text/csv',
            'Content-Disposition' => "attachment; filename=$fileName",
            'Pragma' => 'no-cache',
            'Cache-Control' => 'must-revalidate, post-check=0, pre-check=0',
            'Expires' => '0',
        ];

        $callback = function () use ($products) {
            $file = fopen('php://output', 'w');
            fprintf($file, chr(0xEF) . chr(0xBB) . chr(0xBF));
            fputcsv($file, [
                __('Product'),
                __('SKU'),
                __('Category'),
                __('Type'),
                __('Current Stock'),
                __('Sale Price'),
            ]);

            foreach ($products as $p) {
                fputcsv($file, [
                    $p->name,
                    $p->sku ?: '',
                    $p->category->name ?? '',
                    ucfirst((string) $p->type),
                    $p->quantity,
                    $p->sale_price ?? 0,
                ]);
            }

            fclose($file);
        };

        return response()->stream($callback, 200, $headers);
    }

    protected function outOfStockData(Request $request): array
    {
        $creatorId = $this->creatorId();

        $categories = ProductServiceCategory::where('created_by', $creatorId)
            ->where('type', 'product & service')
            ->orderBy('name')
            ->pluck('name', 'id');

        $q = ProductService::with('category')
            ->where('created_by', $creatorId)
            ->whereIn('type', ['product', 'kit'])
            ->where('quantity', '<=', 0);

        if ($request->filled('search')) {
            $s = '%' . trim((string) $request->search) . '%';
            $q->where(function ($qq) use ($s) {
                $qq->where('name', 'like', $s)->orWhere('sku', 'like', $s);
            });
        }

        if ($request->filled('category_id')) {
            $q->where('category_id', (int) $request->category_id);
        }

        $products = $q->orderBy('name')->get();

        return compact('products', 'categories');
    }

    /**
     * Products at or below "Low stock alert at" (or global default threshold).
     */
    public function minimumStockAlert(Request $request)
    {
        $this->ensureStockReport('menu.dashboard.product_system.minimum_stock_alert');

        [
            'rows' => $rows,
            'categories' => $categories,
            'warehouses' => $warehouses,
            'globalThreshold' => $globalThreshold,
            'warehouseId' => $warehouseId,
        ] = $this->minimumStockAlertData($request);

        if ($request->boolean('print')) {
            return $this->printResponse('reports.product.print.minimum_stock_alert', __('Minimum Stock Alert'), compact('rows', 'globalThreshold'));
        }

        return view('reports.product.minimum_stock_alert', compact('rows', 'categories', 'warehouses', 'globalThreshold', 'warehouseId'));
    }

    public function minimumStockAlertExport(Request $request)
    {
        $this->ensureStockReport('menu.dashboard.product_system.minimum_stock_alert');

        ['rows' => $rows, 'globalThreshold' => $globalThreshold] = $this->minimumStockAlertData($request);

        $fileName = 'minimum_stock_alert_' . date('Y-m-d_His') . '.csv';
        $headers = [
            'Content-type' => 'text/csv',
            'Content-Disposition' => "attachment; filename=$fileName",
            'Pragma' => 'no-cache',
            'Cache-Control' => 'must-revalidate, post-check=0, pre-check=0',
            'Expires' => '0',
        ];

        $callback = function () use ($rows, $globalThreshold) {
            $file = fopen('php://output', 'w');
            fprintf($file, chr(0xEF) . chr(0xBB) . chr(0xBF));
            fputcsv($file, [
                __('Warehouse'),
                __('Product'),
                __('SKU'),
                __('Category'),
                __('Type'),
                __('Warehouse Stock'),
                __('Low stock alert at'),
                __('Shortage'),
                __('Sale Price'),
            ]);

            foreach ($rows as $r) {
                $threshold = $r->low_stock_threshold !== null ? (float) $r->low_stock_threshold : (float) $globalThreshold;
                $stockQty = (float) $r->warehouse_quantity;
                $shortage = max(0, $threshold - $stockQty);
                fputcsv($file, [
                    $r->warehouse_name,
                    $r->product_name,
                    $r->sku ?: '',
                    $r->category_name ?: '',
                    ucfirst((string) $r->type),
                    $stockQty,
                    $threshold,
                    $shortage,
                    $r->sale_price ?? 0,
                ]);
            }

            fclose($file);
        };

        return response()->stream($callback, 200, $headers);
    }

    protected function minimumStockAlertData(Request $request): array
    {
        $creatorId = $this->creatorId();
        $globalThreshold = (float) (Utility::getValByName('pos_low_stock_threshold') ?: 10);
        if ($request->filled('threshold')) {
            $globalThreshold = (float) $request->threshold;
        }

        $categories = ProductServiceCategory::where('created_by', $creatorId)
            ->where('type', 'product & service')
            ->orderBy('name')
            ->pluck('name', 'id');

        $warehouses = warehouse::where('created_by', $creatorId)->orderBy('name')->pluck('name', 'id');
        $warehouseId = $request->filled('warehouse_id') ? (int) $request->warehouse_id : null;
        if ($warehouseId && ! $warehouses->has($warehouseId)) {
            $warehouseId = null;
        }

        $q = WarehouseProduct::query()
            ->join('product_services', 'warehouse_products.product_id', '=', 'product_services.id')
            ->join('warehouses', 'warehouse_products.warehouse_id', '=', 'warehouses.id')
            ->leftJoin('product_service_categories', 'product_services.category_id', '=', 'product_service_categories.id')
            ->where('warehouse_products.created_by', $creatorId)
            ->where('product_services.created_by', $creatorId)
            ->whereIn('product_services.type', ['product', 'kit'])
            ->where(function ($qq) use ($globalThreshold) {
                $qq->where(function ($q2) {
                    $q2->whereNotNull('product_services.low_stock_threshold')
                        ->whereRaw('warehouse_products.quantity <= product_services.low_stock_threshold');
                })->orWhere(function ($q2) use ($globalThreshold) {
                    $q2->whereNull('product_services.low_stock_threshold')
                        ->whereRaw('warehouse_products.quantity <= ?', [$globalThreshold]);
                });
            })
            ->select([
                'warehouse_products.id as warehouse_product_id',
                'warehouse_products.warehouse_id',
                'warehouse_products.product_id',
                'warehouse_products.quantity as warehouse_quantity',
                'warehouses.name as warehouse_name',
                'product_services.name as product_name',
                'product_services.sku',
                'product_services.type',
                'product_services.sale_price',
                'product_services.low_stock_threshold',
                'product_service_categories.name as category_name',
            ]);

        if ($warehouseId) {
            $q->where('warehouse_products.warehouse_id', $warehouseId);
        }

        if ($request->filled('search')) {
            $s = '%' . trim((string) $request->search) . '%';
            $q->where(function ($qq) use ($s) {
                $qq->where('product_services.name', 'like', $s)->orWhere('product_services.sku', 'like', $s);
            });
        }

        if ($request->filled('category_id')) {
            $q->where('product_services.category_id', (int) $request->category_id);
        }

        $rows = $q->orderBy('warehouses.name')
            ->orderBy('warehouse_products.quantity')
            ->orderBy('product_services.name')
            ->get();

        return compact('rows', 'categories', 'warehouses', 'globalThreshold', 'warehouseId');
    }

    /**
     * Batch/lot lines expiring within N days (still have remaining stock).
     */
    public function nearExpiry(Request $request)
    {
        $this->ensureStockReport('menu.dashboard.product_system.near_expiry');

        ['rows' => $rows, 'warehouses' => $warehouses, 'days' => $days] = $this->nearExpiryData($request);

        if ($request->boolean('print')) {
            return $this->printResponse('reports.product.print.near_expiry', __('Products near expiry'), compact('rows'));
        }

        return view('reports.product.near_expiry', compact('rows', 'warehouses', 'days'));
    }

    public function nearExpiryExport(Request $request)
    {
        $this->ensureStockReport('menu.dashboard.product_system.near_expiry');

        ['rows' => $rows, 'days' => $days] = $this->nearExpiryData($request);

        $fileName = 'products_near_expiry_' . date('Y-m-d_His') . '.csv';
        $headers = [
            'Content-type' => 'text/csv',
            'Content-Disposition' => "attachment; filename=$fileName",
            'Pragma' => 'no-cache',
            'Cache-Control' => 'must-revalidate, post-check=0, pre-check=0',
            'Expires' => '0',
        ];

        $callback = function () use ($rows) {
            $file = fopen('php://output', 'w');
            fprintf($file, chr(0xEF) . chr(0xBB) . chr(0xBF));
            fputcsv($file, [
                __('Product'),
                __('SKU'),
                __('Batch / Lot'),
                __('Warehouse'),
                __('Expiry date'),
                __('Days left'),
                __('Qty remaining'),
                __('Alert days'),
            ]);

            $today = Carbon::today();
            foreach ($rows as $r) {
                $expiry = $r->expiry_date ? Carbon::parse($r->expiry_date) : null;
                $daysLeft = $expiry ? $today->diffInDays($expiry, false) : '';
                fputcsv($file, [
                    $r->product_name,
                    $r->sku ?: '',
                    $r->batch_no ?: '',
                    $r->warehouse_name ?: '',
                    $expiry ? $expiry->format('Y-m-d') : '',
                    $daysLeft,
                    $r->quantity_remaining,
                    $r->expiry_alert_days ?? '',
                ]);
            }

            fclose($file);
        };

        return response()->stream($callback, 200, $headers);
    }

    protected function nearExpiryData(Request $request): array
    {
        $creatorId = $this->creatorId();
        $days = max(1, min(365, (int) $request->input('days', 30)));
        $today = now()->toDateString();
        $until = now()->addDays($days)->toDateString();

        $warehouses = warehouse::where('created_by', $creatorId)->orderBy('name')->get();

        $q = DB::table('product_expiry_lots as l')
            ->join('product_services as p', 'p.id', '=', 'l.product_id')
            ->leftJoin('warehouses as w', 'w.id', '=', 'l.warehouse_id')
            ->where('l.created_by', $creatorId)
            ->where('p.created_by', $creatorId)
            ->where('l.quantity_remaining', '>', 0)
            ->whereNotNull('l.expiry_date')
            ->where('l.expiry_date', '>=', $today)
            ->where('l.expiry_date', '<=', $until);

        if ($request->filled('warehouse_id')) {
            $q->where('l.warehouse_id', (int) $request->warehouse_id);
        }

        if ($request->filled('search')) {
            $s = '%' . trim((string) $request->search) . '%';
            $q->where(function ($qq) use ($s) {
                $qq->where('p.name', 'like', $s)
                    ->orWhere('p.sku', 'like', $s)
                    ->orWhere('l.batch_no', 'like', $s);
            });
        }

        if ($request->boolean('use_product_alert_days')) {
            $q->whereNotNull('p.expiry_alert_days')
                ->where('p.expiry_alert_days', '>', 0)
                ->whereRaw('l.expiry_date <= DATE_ADD(?, INTERVAL p.expiry_alert_days DAY)', [$today]);
        }

        $rows = $q->select([
                'l.id',
                'l.batch_no',
                'l.expiry_date',
                'l.mfg_date',
                'l.quantity_remaining',
                'l.warehouse_id',
                'p.name as product_name',
                'p.sku',
                'p.expiry_alert_days',
                'w.name as warehouse_name',
            ])
            ->orderBy('l.expiry_date')
            ->orderBy('p.name')
            ->get();

        return compact('rows', 'warehouses', 'days');
    }

    /**
     * Batch/lot lines that have already expired and still have remaining stock.
     */
    public function expiredProducts(Request $request)
    {
        $this->ensureStockReport('menu.dashboard.product_system.expired_products');

        ['rows' => $rows, 'warehouses' => $warehouses] = $this->expiredProductsData($request);

        if ($request->boolean('print')) {
            return $this->printResponse('reports.product.print.expired_products', __('Expired products'), compact('rows'));
        }

        return view('reports.product.expired_products', compact('rows', 'warehouses'));
    }

    public function expiredProductsExport(Request $request)
    {
        $this->ensureStockReport('menu.dashboard.product_system.expired_products');

        ['rows' => $rows] = $this->expiredProductsData($request);

        $fileName = 'expired_products_' . date('Y-m-d_His') . '.csv';
        $headers = [
            'Content-type' => 'text/csv',
            'Content-Disposition' => "attachment; filename=$fileName",
            'Pragma' => 'no-cache',
            'Cache-Control' => 'must-revalidate, post-check=0, pre-check=0',
            'Expires' => '0',
        ];

        $callback = function () use ($rows) {
            $file = fopen('php://output', 'w');
            fprintf($file, chr(0xEF) . chr(0xBB) . chr(0xBF));
            fputcsv($file, [
                __('Product'),
                __('SKU'),
                __('Batch / Lot'),
                __('Warehouse'),
                __('Expiry date'),
                __('Days overdue'),
                __('Qty remaining'),
            ]);

            $today = Carbon::today();
            foreach ($rows as $r) {
                $expiry = $r->expiry_date ? Carbon::parse($r->expiry_date) : null;
                $daysOverdue = $expiry ? $expiry->diffInDays($today) : '';
                fputcsv($file, [
                    $r->product_name,
                    $r->sku ?: '',
                    $r->batch_no ?: '',
                    $r->warehouse_name ?: '',
                    $expiry ? $expiry->format('Y-m-d') : '',
                    $daysOverdue,
                    $r->quantity_remaining,
                ]);
            }

            fclose($file);
        };

        return response()->stream($callback, 200, $headers);
    }

    protected function expiredProductsData(Request $request): array
    {
        $creatorId = $this->creatorId();
        $today = now()->toDateString();

        $warehouses = warehouse::where('created_by', $creatorId)->orderBy('name')->get();

        $q = DB::table('product_expiry_lots as l')
            ->join('product_services as p', 'p.id', '=', 'l.product_id')
            ->leftJoin('warehouses as w', 'w.id', '=', 'l.warehouse_id')
            ->where('l.created_by', $creatorId)
            ->where('p.created_by', $creatorId)
            ->whereNotNull('l.expiry_date')
            ->where('l.expiry_date', '<', $today);

        $remaining = $request->input('remaining', 'with_stock');
        if ($remaining === 'with_stock') {
            $q->where('l.quantity_remaining', '>', 0);
        } elseif ($remaining === 'depleted') {
            $q->where('l.quantity_remaining', '<=', 0);
        }

        if ($request->filled('warehouse_id')) {
            $q->where('l.warehouse_id', (int) $request->warehouse_id);
        }

        if ($request->filled('search')) {
            $s = '%' . trim((string) $request->search) . '%';
            $q->where(function ($qq) use ($s) {
                $qq->where('p.name', 'like', $s)
                    ->orWhere('p.sku', 'like', $s)
                    ->orWhere('l.batch_no', 'like', $s);
            });
        }

        $rows = $q->select([
                'l.id',
                'l.product_id',
                'l.batch_no',
                'l.expiry_date',
                'l.mfg_date',
                'l.quantity_remaining',
                'l.warehouse_id',
                'p.name as product_name',
                'p.sku',
                'p.purchase_price',
                'w.name as warehouse_name',
            ])
            ->orderBy('l.expiry_date')
            ->orderBy('p.name')
            ->get();

        return compact('rows', 'warehouses');
    }

    /**
     * Convert selected expired lots into warehouse loss write-offs.
     */
    public function convertExpiredToLoss(Request $request)
    {
        $this->ensureStockReport('menu.dashboard.product_system.expired_products');

        if (! \Auth::user()->can('create warehouse') && ! \Auth::user()->can('manage warehouse') && \Auth::user()->type !== 'company') {
            return redirect()->back()->with('error', __('Permission denied.'));
        }

        $validated = $request->validate([
            'lot_ids' => 'required|array|min:1',
            'lot_ids.*' => 'integer',
            'issuer_name' => 'nullable|string|max:150',
            'authorized_by' => 'nullable|string|max:150',
            'witness_name' => 'nullable|string|max:150',
        ]);

        $creatorId = $this->creatorId();
        $lotIds = array_values(array_unique(array_map('intval', $validated['lot_ids'])));
        $userName = \Auth::user()->name ?? __('System');
        $issuer = trim((string) ($validated['issuer_name'] ?? '')) ?: $userName;
        $authorized = trim((string) ($validated['authorized_by'] ?? '')) ?: $userName;
        $witness = trim((string) ($validated['witness_name'] ?? '')) ?: $userName;
        $date = now()->toDateString();

        $lots = ProductExpiryLot::query()
            ->where('created_by', $creatorId)
            ->whereIn('id', $lotIds)
            ->where('quantity_remaining', '>', 0)
            ->whereNotNull('expiry_date')
            ->where('expiry_date', '<', $date)
            ->get();

        if ($lots->isEmpty()) {
            return redirect()->back()->with('error', __('No expired lots with remaining stock were selected.'));
        }

        $writeOffNos = [];

        DB::transaction(function () use ($lots, $creatorId, $issuer, $authorized, $witness, $date, &$writeOffNos) {
            $byWarehouse = $lots->groupBy(function ($lot) {
                return (int) ($lot->warehouse_id ?: 0);
            });

            $seq = (int) (WarehouseLoss::where('created_by', $creatorId)->max('id') ?? 0);

            foreach ($byWarehouse as $warehouseId => $warehouseLots) {
                if ($warehouseId <= 0) {
                    continue;
                }

                $seq++;
                $writeOffNo = 'WO-' . str_pad((string) $seq, 6, '0', STR_PAD_LEFT);
                $writeOffNos[] = $writeOffNo;
                $totalCost = 0.0;

                foreach ($warehouseLots as $lot) {
                    $qty = (float) $lot->quantity_remaining;
                    if ($qty <= 0) {
                        continue;
                    }

                    $product = ProductService::where('created_by', $creatorId)->find($lot->product_id);
                    if (! $product) {
                        continue;
                    }

                    $warehouseProduct = WarehouseProduct::where('warehouse_id', $warehouseId)
                        ->where('product_id', $lot->product_id)
                        ->first();
                    $available = $warehouseProduct ? (float) $warehouseProduct->quantity : 0.0;
                    $deductQty = min($qty, $available);
                    if ($deductQty <= 0) {
                        // Still clear the expired lot remainder even if warehouse qty already zero.
                        $lot->quantity_remaining = 0;
                        $lot->save();
                        continue;
                    }

                    $unitCost = max(0, round((float) ($product->purchase_price ?? 0), 4));
                    $lineCost = round($deductQty * $unitCost, 2);
                    $totalCost += $lineCost;

                    $batchLabel = trim((string) ($lot->batch_no ?? ''));
                    $reason = __('Expired product write-off')
                        . ($batchLabel !== '' ? ' — ' . __('Batch') . ': ' . $batchLabel : '')
                        . ' — ' . __('Expiry') . ': ' . optional($lot->expiry_date)->format('Y-m-d');

                    $loss = WarehouseLoss::create([
                        'write_off_no' => $writeOffNo,
                        'warehouse_id' => $warehouseId,
                        'product_id' => (int) $lot->product_id,
                        'quantity' => $deductQty,
                        'unit_cost' => $unitCost,
                        'cost_of_goods' => $lineCost,
                        'date' => $date,
                        'reason' => $reason,
                        'issuer_name' => $issuer,
                        'authorized_by' => $authorized,
                        'witness_name' => $witness,
                        'delivery_note_required' => false,
                        'delivery_destination' => null,
                        'created_by' => $creatorId,
                    ]);
                    $seq = max($seq, (int) $loss->id);

                    Utility::warehouse_quantity('minus', $deductQty, (int) $lot->product_id, $warehouseId);
                    Utility::total_quantity('minus', $deductQty, (int) $lot->product_id);
                    Utility::addProductStock((int) $lot->product_id, $deductQty, 'warehouse_loss', $reason, $loss->id, $loss->id);

                    $lot->quantity_remaining = 0;
                    $lot->save();
                }

                $this->postExpiredLossJournal($creatorId, $date, $writeOffNo, $totalCost);
            }
        });

        if ($writeOffNos === []) {
            return redirect()->back()->with('error', __('Could not convert lots: warehouse is required on expired lots.'));
        }

        return redirect()
            ->route('warehouse-loss.index')
            ->with('success', __('Expired products converted to warehouse loss:') . ' ' . implode(', ', $writeOffNos));
    }

    protected function postExpiredLossJournal(int $creatorId, string $date, string $writeOffNo, float $totalCost): void
    {
        if ($totalCost <= 0) {
            return;
        }

        $expenseAccount = ChartOfAccount::where('created_by', $creatorId)->where('code', '5025')->orderBy('id')->first();
        $inventoryAccount = ChartOfAccount::where('created_by', $creatorId)->where('code', '1510')->orderBy('id')->first();
        if (! $expenseAccount || ! $inventoryAccount) {
            Log::warning('Expired-to-loss journal skipped: missing chart accounts 5025/1510', [
                'created_by' => $creatorId,
                'write_off_no' => $writeOffNo,
            ]);

            return;
        }

        $description = __('Expired product write-off') . ' ' . $writeOffNo;
        app(JournalEntryPoster::class)->post(
            $creatorId,
            $date,
            $writeOffNo,
            $description,
            [
                [
                    'account' => (int) $expenseAccount->id,
                    'debit' => $totalCost,
                    'credit' => 0,
                    'description' => $description,
                ],
                [
                    'account' => (int) $inventoryAccount->id,
                    'debit' => 0,
                    'credit' => $totalCost,
                    'description' => $description,
                ],
            ]
        );
    }

    /**
     * All movements: stock_reports + warehouse transfers.
     */
    public const TRANSACTIONS_SCREEN_LIMIT = 500;

    public function transactions(Request $request)
    {
        $this->ensureStockReport('menu.dashboard.product_system.transactions');

        ['movements' => $movements, 'products' => $products, 'warehouses' => $warehouses, 'balanceShown' => $balanceShown] = $this->transactionsData($request);

        if ($request->boolean('print')) {
            return $this->printResponse('reports.product.print.transactions', __('Product transactions'), compact('movements', 'balanceShown'));
        }

        // Drawing thousands of rows made the page hang: the screen shows the
        // latest rows only; Export CSV still has all of them.
        $totalMovements = $movements->count();
        $screenLimit = self::TRANSACTIONS_SCREEN_LIMIT;
        $movements = $movements->take($screenLimit);

        return view('reports.product.transactions', compact('movements', 'products', 'warehouses', 'totalMovements', 'screenLimit', 'balanceShown'));
    }

    public function transactionsExport(Request $request)
    {
        $this->ensureStockReport('menu.dashboard.product_system.transactions');

        ['movements' => $movements, 'balanceShown' => $balanceShown] = $this->transactionsData($request);

        $fileName = 'product_transactions_' . date('Y-m-d_His') . '.csv';
        $headers = [
            'Content-type' => 'text/csv',
            'Content-Disposition' => "attachment; filename=$fileName",
            'Pragma' => 'no-cache',
            'Cache-Control' => 'must-revalidate, post-check=0, pre-check=0',
            'Expires' => '0',
        ];

        $callback = function () use ($movements, $balanceShown) {
            $file = fopen('php://output', 'w');
            fprintf($file, chr(0xEF) . chr(0xBB) . chr(0xBF));
            fputcsv($file, array_merge([
                __('Date'),
                __('Product'),
                __('IN / OUT'),
                __('Qty'),
            ], $balanceShown ? [__('Balance')] : [], [
                __('Type'),
                __('Warehouse'),
                __('Reference'),
            ]));

            foreach ($movements as $m) {
                $at = $m->at
                    ? ($m->at instanceof \Carbon\Carbon
                        ? $m->at->format('Y-m-d H:i')
                        : Carbon::parse($m->at)->format('Y-m-d H:i'))
                    : '';
                fputcsv($file, array_merge([
                    $at,
                    $m->product_name,
                    strtoupper((string) $m->direction),
                    $m->quantity,
                ], $balanceShown ? [$m->balance ?? ''] : [], [
                    ucfirst(str_replace('_', ' ', (string) $m->kind)),
                    $m->warehouse ?? '',
                    $m->reference,
                ]));
            }

            fclose($file);
        };

        return response()->stream($callback, 200, $headers);
    }

    protected function transactionsData(Request $request): array
    {
        $creatorId = $this->creatorId();
        $products = ProductService::withTrashed()
            ->where('created_by', $creatorId)
            ->where('type', 'product')
            ->orderBy('name')
            ->get()
            ->mapWithKeys(function ($p) {
                $label = $p->name;
                if ($p->trashed()) {
                    $label .= ' (' . __('Product deleted') . ')';
                }

                return [$p->id => $label];
            });

        $warehouses = warehouse::where('created_by', $creatorId)->orderBy('name')->pluck('name', 'id');
        $warehouseId = $request->filled('warehouse_id') ? (int) $request->warehouse_id : 0;
        $hasWarehouseColumn = \Illuminate\Support\Facades\Schema::hasColumn('stock_reports', 'warehouse_id');

        $movements = collect();

        $stockQuery = StockReport::with('product')
            ->where('created_by', $creatorId);

        if ($warehouseId > 0 && $hasWarehouseColumn) {
            $stockQuery->where('warehouse_id', $warehouseId);
        }

        if ($request->filled('product_id')) {
            $stockQuery->where('product_id', (int) $request->product_id);
        }
        if ($request->filled('movement_type')) {
            if ($request->movement_type === 'transfer') {
                $stockQuery->whereIn('type', ['transfer', 'transfer_in', 'transfer_out', 'transfer_reversal_in', 'transfer_reversal_out']);
            } else {
                $stockQuery->where('type', $request->movement_type);
            }
        }
        if ($request->filled('date_from')) {
            $stockQuery->whereDate('created_at', '>=', $request->date_from);
        }
        if ($request->filled('date_to')) {
            $stockQuery->whereDate('created_at', '<=', $request->date_to);
        }

        foreach ($stockQuery->orderByDesc('created_at')->orderByDesc('id')->limit(5000)->get() as $sr) {
            [$direction, $quantity] = $this->stockMovementDirection($sr->type, (float) $sr->quantity);
            $movements->push((object) [
                'at' => $sr->created_at,
                'product_id' => $sr->product_id,
                'product_name' => $this->formatProductLabel($sr->product, $sr->product_id),
                'direction' => $direction,
                'quantity' => $quantity,
                'kind' => $sr->type,
                'reference' => $sr->description,
                'ref_type' => $sr->type,
                'ref_id' => (int) $sr->type_id,
                'stock_report_id' => $sr->id,
                'warehouse' => $hasWarehouseColumn && $sr->warehouse_id ? ($warehouses[$sr->warehouse_id] ?? ('#' . $sr->warehouse_id)) : null,
            ]);
        }

        $wtQuery = WarehouseTransfer::with(['product', 'fromWarehouse', 'toWarehouse'])
            ->where('created_by', $creatorId);

        if ($request->filled('product_id')) {
            $wtQuery->where('product_id', (int) $request->product_id);
        }
        if ($warehouseId > 0) {
            $wtQuery->where(fn ($q) => $q->where('from_warehouse', $warehouseId)->orWhere('to_warehouse', $warehouseId));
        }
        if ($request->filled('date_from')) {
            $wtQuery->whereRaw('COALESCE(date, DATE(created_at)) >= ?', [$request->date_from]);
        }
        if ($request->filled('date_to')) {
            $wtQuery->whereRaw('COALESCE(date, DATE(created_at)) <= ?', [$request->date_to]);
        }
        if ($request->filled('movement_type')) {
            if ($request->movement_type !== 'transfer') {
                $wtQuery->whereRaw('1 = 0');
            }
        }

        $ledgerTransferIds = StockReport::where('created_by', $creatorId)
            ->whereIn('type', ['transfer_in', 'transfer_out'])
            ->where('type_id', '>', 0)
            ->pluck('type_id')
            ->unique()
            ->all();

        foreach ($wtQuery->when($ledgerTransferIds !== [], fn ($q) => $q->whereNotIn('id', $ledgerTransferIds))
            ->orderByDesc('date')->orderByDesc('id')->limit(2000)->get() as $wt) {
            $name = $this->formatProductLabel($wt->product, $wt->product_id);
            $date = $wt->date ? Carbon::parse($wt->date)->startOfDay() : $wt->created_at;
            $qty = (float) $wt->quantity;
            $from = $wt->fromWarehouse->name ?? ('#' . $wt->from_warehouse);
            $to = $wt->toWarehouse->name ?? ('#' . $wt->to_warehouse);

            if ($warehouseId <= 0 || (int) $wt->from_warehouse === $warehouseId) {
            $movements->push((object) [
                'at' => $date,
                'product_id' => $wt->product_id,
                'product_name' => $name,
                'direction' => 'out',
                'quantity' => $qty,
                'kind' => 'transfer',
                'reference' => __('Transfer out') . ': ' . $from . ' → ' . $to,
                'ref_type' => 'warehouse_transfer',
                'ref_id' => (int) $wt->id,
                'stock_report_id' => null,
                'warehouse' => $from,
            ]);
            }
            if ($warehouseId <= 0 || (int) $wt->to_warehouse === $warehouseId) {
            $movements->push((object) [
                'at' => $date,
                'product_id' => $wt->product_id,
                'product_name' => $name,
                'direction' => 'in',
                'quantity' => $qty,
                'kind' => 'transfer',
                'reference' => __('Transfer in') . ': ' . $from . ' → ' . $to,
                'ref_type' => 'warehouse_transfer',
                'ref_id' => (int) $wt->id,
                'stock_report_id' => null,
                'warehouse' => $to,
            ]);
            }
        }

        $ts = fn ($m) => $m->at instanceof \Carbon\Carbon ? $m->at->timestamp : (int) strtotime((string) $m->at);
        $movements = $movements->sort(function ($a, $b) use ($ts) {
            return [$ts($b), (int) ($b->stock_report_id ?? 0)] <=> [$ts($a), (int) ($a->stock_report_id ?? 0)];
        })->values();

        // Stock after each movement, for one product in one warehouse: start
        // from today's stock and work back through the movements (newest first).
        $balanceShown = false;
        if ($warehouseId > 0 && $request->filled('product_id')) {
            $balanceShown = true;
            $running = (float) WarehouseProduct::where('warehouse_id', $warehouseId)
                ->where('product_id', (int) $request->product_id)
                ->sum('quantity');
            foreach ($movements as $m) {
                $m->balance = round($running, 4);
                $running -= $m->direction === 'in' ? (float) $m->quantity : -(float) $m->quantity;
            }
        }

        return compact('movements', 'products', 'warehouses', 'balanceShown');
    }

    protected function formatProductLabel($product, $productId): string
    {
        if (! $product) {
            return __('Product deleted') . ' (#' . $productId . ')';
        }

        $name = $product->name ?? ('#' . $productId);
        if (method_exists($product, 'trashed') && $product->trashed()) {
            return $name . ' (' . __('Product deleted') . ')';
        }

        return $name;
    }

    protected function stockDirection(string $type): string
    {
        $in = ['purchase', 'bill', 'manually', 'transfer_in', 'transfer_reversal_in'];

        return in_array($type, $in, true) ? 'in' : 'out';
    }

    /**
     * Direction and quantity as the report shows them. A negative quantity
     * undoes the movement of its type: a POS void or removed line is stored
     * as type "pos" with -qty ("quantity returned"), and stock comes back IN.
     * The report always shows a positive quantity with the real direction.
     *
     * @return array{0: string, 1: float}
     */
    public function stockMovementDirection(string $type, float $quantity): array
    {
        // Store check adjustments and stock introductions are stored signed:
        // + adds stock, - removes it (Store Check #27: -17 = 17 out).
        if (in_array($type, ['stock_adjustment', 'stock_introduction'], true)) {
            return [$quantity >= 0 ? 'in' : 'out', abs($quantity)];
        }
        $direction = $this->stockDirection($type);
        if ($quantity < 0) {
            $direction = $direction === 'in' ? 'out' : 'in';
        }

        return [$direction, abs($quantity)];
    }

    /**
     * Detail for one invoice / purchase / bill / POS / warehouse transfer.
     */
    public function document(Request $request, string $docType, int $id)
    {
        $this->ensureStockReport('menu.dashboard.product_system.transactions');

        $docType = strtolower($docType);
        $creatorId = $this->creatorId();

        if ($docType === 'invoice') {
            $doc = Invoice::with(['items.product', 'customer'])->where('created_by', $creatorId)->findOrFail($id);

            return view('reports.product.document_invoice', compact('doc'));
        }

        if ($docType === 'purchase') {
            $doc = Purchase::with(['items.product', 'vender'])->where('created_by', $creatorId)->findOrFail($id);

            return view('reports.product.document_purchase', compact('doc'));
        }

        if ($docType === 'bill') {
            $doc = Bill::with(['items.product', 'vender'])->where('created_by', $creatorId)->findOrFail($id);

            return view('reports.product.document_bill', compact('doc'));
        }

        if ($docType === 'pos') {
            $doc = Pos::with(['items.product', 'invoice'])->where('created_by', $creatorId)->findOrFail($id);

            return view('reports.product.document_pos', compact('doc'));
        }

        if ($docType === 'warehouse_transfer') {
            $doc = WarehouseTransfer::with(['product', 'fromWarehouse', 'toWarehouse'])
                ->where('created_by', $creatorId)
                ->findOrFail($id);

            return view('reports.product.document_transfer', compact('doc'));
        }

        if ($docType === 'warehouse_loss') {
            $doc = WarehouseLoss::with(['warehouse', 'product'])
                ->where('created_by', $creatorId)
                ->findOrFail($id);

            return view('reports.product.document_loss', compact('doc'));
        }

        abort(404);
    }

    /**
     * Last 5 purchase lines per product.
     */
    public function lastSupplies(Request $request)
    {
        $this->ensureStockReport('menu.dashboard.product_system.last_supplies');

        $creatorId = $this->creatorId();
        $productList = ProductService::where('created_by', $creatorId)
            ->where('type', 'product')
            ->orderBy('name')
            ->get()
            ->pluck('name', 'id');

        $lines = collect();
        $product = null;

        if ($request->filled('product_id')) {
            $product = ProductService::where('created_by', $creatorId)->find((int) $request->product_id);
            if ($product) {
                $lines = PurchaseProduct::query()
                    ->join('purchases', 'purchase_products.purchase_id', '=', 'purchases.id')
                    ->leftJoin('venders', 'purchases.vender_id', '=', 'venders.id')
                    ->where('purchases.created_by', $creatorId)
                    ->where('purchase_products.product_id', $product->id)
                    ->select([
                        'purchase_products.*',
                        'purchases.purchase_date',
                        'purchases.purchase_id as purchase_seq',
                        'purchases.id as purchase_table_id',
                        'venders.name as supplier_name',
                    ])
                    ->orderByDesc('purchases.purchase_date')
                    ->orderByDesc('purchases.id')
                    ->limit(5)
                    ->get();
            }
        }

        if ($request->boolean('print')) {
            $title = __('Last 5 supplies') . ($product ? (': ' . $product->name) : '');
            return $this->printResponse('reports.product.print.last_supplies', $title, compact('lines', 'product'));
        }

        return view('reports.product.last_supplies', compact('productList', 'lines', 'product'));
    }

    public function lastSuppliesExport(Request $request)
    {
        $this->ensureStockReport('menu.dashboard.product_system.last_supplies');

        if (!$request->filled('product_id')) {
            return redirect()->route('reports.product.last-supplies')
                ->with('error', __('Please select a product.'));
        }

        $creatorId = $this->creatorId();
        $product = ProductService::where('created_by', $creatorId)->find((int) $request->product_id);
        if (!$product) {
            return redirect()->route('reports.product.last-supplies')
                ->with('error', __('Product not found.'));
        }

        $lines = PurchaseProduct::query()
            ->join('purchases', 'purchase_products.purchase_id', '=', 'purchases.id')
            ->leftJoin('venders', 'purchases.vender_id', '=', 'venders.id')
            ->where('purchases.created_by', $creatorId)
            ->where('purchase_products.product_id', $product->id)
            ->select([
                'purchase_products.*',
                'purchases.purchase_date',
                'purchases.purchase_id as purchase_seq',
                'purchases.id as purchase_table_id',
                'venders.name as supplier_name',
            ])
            ->orderByDesc('purchases.purchase_date')
            ->orderByDesc('purchases.id')
            ->limit(5)
            ->get();

        $safeName = preg_replace('/[^A-Za-z0-9_\-]+/', '_', $product->name);
        $fileName = 'last_supplies_' . $safeName . '_' . date('Y-m-d_His') . '.csv';

        $headers = [
            'Content-type' => 'text/csv',
            'Content-Disposition' => "attachment; filename=$fileName",
            'Pragma' => 'no-cache',
            'Cache-Control' => 'must-revalidate, post-check=0, pre-check=0',
            'Expires' => '0',
        ];

        $callback = function () use ($lines, $product) {
            $file = fopen('php://output', 'w');
            fprintf($file, chr(0xEF) . chr(0xBB) . chr(0xBF));
            fputcsv($file, [
                __('Product'),
                __('Date'),
                __('Purchase #'),
                __('Supplier'),
                __('Qty'),
                __('Unit price'),
                __('Line total'),
            ]);

            foreach ($lines as $line) {
                $lineTotal = (float) $line->price * (float) $line->quantity - (float) $line->discount;
                fputcsv($file, [
                    $product->name,
                    $line->purchase_date ? Carbon::parse($line->purchase_date)->format('Y-m-d') : '',
                    \Auth::user()->purchaseNumberFormat($line->purchase_seq),
                    $line->supplier_name ?? '',
                    $line->quantity,
                    $line->price,
                    $lineTotal,
                ]);
            }

            fclose($file);
        };

        return response()->stream($callback, 200, $headers);
    }

    /**
     * Group warehouse bin stock by row / shelf (location check). Optional filters: warehouse, row, shelf.
     */
    public function locationCheck(Request $request)
    {
        $this->ensureStockReport('menu.dashboard.product_system.location_check');

        ['warehouses' => $warehouses, 'byLocation' => $byLocation, 'byLocationFallback' => $byLocationFallback] = $this->locationCheckData($request);

        if ($request->boolean('print')) {
            return $this->printResponse('reports.product.print.location_check', __('Row & column check'), compact('byLocation', 'byLocationFallback'));
        }

        return view('reports.product.location_check', compact('byLocation', 'byLocationFallback', 'warehouses'));
    }

    public function locationCheckExport(Request $request)
    {
        $this->ensureStockReport('menu.dashboard.product_system.location_check');

        ['byLocation' => $byLocation, 'byLocationFallback' => $byLocationFallback] = $this->locationCheckData($request);

        $fileName = 'location_check_' . date('Y-m-d_His') . '.csv';
        $headers = [
            'Content-type' => 'text/csv',
            'Content-Disposition' => "attachment; filename=$fileName",
            'Pragma' => 'no-cache',
            'Cache-Control' => 'must-revalidate, post-check=0, pre-check=0',
            'Expires' => '0',
        ];

        $callback = function () use ($byLocation, $byLocationFallback) {
            $file = fopen('php://output', 'w');
            fprintf($file, chr(0xEF) . chr(0xBB) . chr(0xBF));
            fputcsv($file, [
                __('Source'),
                __('Warehouse'),
                __('Row'),
                __('Shelf'),
                __('Product'),
                __('SKU'),
                __('Qty'),
            ]);

            foreach ($byLocation as $key => $group) {
                $locParts = array_pad(explode('|', $key, 3), 3, '—');
                $hdr = $group->first();
                foreach ($group as $r) {
                    fputcsv($file, [
                        __('Warehouse bins'),
                        $hdr->warehouse_name ?? '',
                        $locParts[1],
                        $locParts[2],
                        $r->product_name,
                        $r->sku ?? '',
                        $r->quantity,
                    ]);
                }
            }

            foreach ($byLocationFallback as $key => $group) {
                $fbParts = array_pad(explode('|', $key, 3), 3, '—');
                foreach ($group as $p) {
                    fputcsv($file, [
                        __('Product card location only'),
                        '',
                        $fbParts[1],
                        $fbParts[2],
                        $p->name,
                        $p->sku ?? '',
                        $p->quantity,
                    ]);
                }
            }

            fclose($file);
        };

        return response()->stream($callback, 200, $headers);
    }

    protected function locationCheckData(Request $request): array
    {
        $creatorId = $this->creatorId();

        $warehouses = warehouse::where('created_by', $creatorId)->orderBy('name')->get();

        $bins = WarehouseProduct::query()
            ->join('product_services', 'warehouse_products.product_id', '=', 'product_services.id')
            ->join('warehouses', 'warehouse_products.warehouse_id', '=', 'warehouses.id')
            ->where('warehouse_products.created_by', $creatorId)
            ->where('product_services.created_by', $creatorId)
            ->where('warehouse_products.quantity', '>', 0)
            ->where(function ($q) {
                $q->where('warehouse_products.row_no', '!=', '')
                    ->orWhere('warehouse_products.shelf_no', '!=', '');
            })
            ->select([
                'warehouse_products.warehouse_id',
                'warehouse_products.row_no',
                'warehouse_products.shelf_no',
                'warehouse_products.quantity',
                'warehouses.name as warehouse_name',
                'product_services.name as product_name',
                'product_services.sku',
            ]);

        if ($request->filled('warehouse_id')) {
            $bins->where('warehouse_products.warehouse_id', (int) $request->warehouse_id);
        }
        if ($request->filled('row_filter')) {
            $bins->where('warehouse_products.row_no', 'like', '%' . trim((string) $request->row_filter) . '%');
        }
        if ($request->filled('shelf_filter')) {
            $bins->where('warehouse_products.shelf_no', 'like', '%' . trim((string) $request->shelf_filter) . '%');
        }

        $bins = $bins
            ->orderBy('warehouses.name')
            ->orderBy('warehouse_products.row_no')
            ->orderBy('warehouse_products.shelf_no')
            ->orderBy('product_services.name')
            ->get();

        $byLocation = $bins->groupBy(function ($r) {
            $row = trim((string) ($r->row_no ?? ''));
            $shelf = trim((string) ($r->shelf_no ?? ''));

            return (int) $r->warehouse_id . '|' . ($row !== '' ? $row : '—') . '|' . ($shelf !== '' ? $shelf : '—');
        });

        $productFallback = ProductService::where('created_by', $creatorId)
            ->where('type', 'product')
            ->where('quantity', '>', 0)
            ->where(function ($q) {
                $q->where(function ($q2) {
                    $q2->whereNotNull('row_no')->where('row_no', '!=', '');
                })->orWhere(function ($q2) {
                    $q2->whereNotNull('shelf_no')->where('shelf_no', '!=', '');
                });
            })
            ->whereNotExists(function ($q) use ($creatorId) {
                $q->select(DB::raw(1))
                    ->from('warehouse_products')
                    ->whereColumn('warehouse_products.product_id', 'product_services.id')
                    ->where('warehouse_products.created_by', $creatorId)
                    ->where(function ($qq) {
                        $qq->where('warehouse_products.row_no', '!=', '')
                            ->orWhere('warehouse_products.shelf_no', '!=', '');
                    });
            })
            ->orderBy('row_no')
            ->orderBy('shelf_no')
            ->orderBy('name')
            ->get();

        $byLocationFallback = $productFallback->groupBy(function ($p) {
            $row = trim((string) ($p->row_no ?? ''));
            $shelf = trim((string) ($p->shelf_no ?? ''));

            return 'card|' . ($row !== '' ? $row : '—') . '|' . ($shelf !== '' ? $shelf : '—');
        });

        return compact('warehouses', 'byLocation', 'byLocationFallback');
    }
}
