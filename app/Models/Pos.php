<?php

namespace App\Models;

use Carbon\Carbon;
use Illuminate\Database\Eloquent\Factories\HasFactory;
use Illuminate\Database\Eloquent\Model;
use Illuminate\Support\Facades\Auth;


class Pos extends Model
{
    protected $fillable = [
        'pos_id',
        'branch_id',
        'order_type',
        'table_id',
        'parent_pos_id',
        'shift_id',
        'customer_id',
        'guest_name',
        'guest_email',
        'guest_phone',
        'warehouse_id',
        'pos_date',
        'payment_method',
        'document_type',
        'category_id',
        'status',
        'shipping_display',
        'created_by',
        'pos_user_id',
        'client_order_id',
        'cancelled_at',
    ];

    protected $casts = [
        'cancelled_at' => 'datetime',
    ];

    const ORDER_TYPE_DINE_IN = 'dine_in';
    const ORDER_TYPE_TAKEAWAY = 'takeaway';
    const ORDER_TYPE_DELIVERY = 'delivery';
    const ORDER_TYPE_KIOSK = 'kiosk';
    /** A customer paying old debt at the POS (not a sale). */
    const ORDER_TYPE_BALANCE_PAYMENT = 'balance_payment';

    const DOCUMENT_TYPE_CASH_SALE = 'cash_sale';
    const DOCUMENT_TYPE_CREDIT_SALE = 'credit_sale';
    const DOCUMENT_TYPE_INTERNAL_CONSUMPTION = 'internal_consumption';
    /** Receipt (Recibo) for a debt payment taken at the POS: own numbering, never a sale. */
    const DOCUMENT_TYPE_RECEIPT = 'receipt';

    public static function normalizeDocumentType(?string $documentType, ?string $paymentMethod = null): string
    {
        $value = strtolower(trim((string) ($documentType ?? '')));
        if ($value === '') {
            $payment = strtolower(trim((string) ($paymentMethod ?? '')));
            if ($payment === 'credit') {
                return self::DOCUMENT_TYPE_CREDIT_SALE;
            }

            return self::DOCUMENT_TYPE_CASH_SALE;
        }

        $mapping = [
            'cash_sale' => self::DOCUMENT_TYPE_CASH_SALE,
            'cash' => self::DOCUMENT_TYPE_CASH_SALE,
            'credit_sale' => self::DOCUMENT_TYPE_CREDIT_SALE,
            'credit' => self::DOCUMENT_TYPE_CREDIT_SALE,
            'internal_consumption' => self::DOCUMENT_TYPE_INTERNAL_CONSUMPTION,
            'internal consumption' => self::DOCUMENT_TYPE_INTERNAL_CONSUMPTION,
            'internal-consumption' => self::DOCUMENT_TYPE_INTERNAL_CONSUMPTION,
            'receipt' => self::DOCUMENT_TYPE_RECEIPT,
        ];

        return $mapping[$value] ?? self::DOCUMENT_TYPE_CASH_SALE;
    }

    public static function documentTypeLabel(?string $documentType): string
    {
        return match (self::normalizeDocumentType($documentType)) {
            self::DOCUMENT_TYPE_CREDIT_SALE => __('Credit Sale'),
            self::DOCUMENT_TYPE_INTERNAL_CONSUMPTION => __('Internal Consumption'),
            self::DOCUMENT_TYPE_RECEIPT => __('Receipt'),
            default => __('Cash Sale'),
        };
    }

    /**
     * Settings key for the POS serial prefix of a document type.
     */
    public static function documentTypePrefixSettingKey(?string $documentType): string
    {
        return match (self::normalizeDocumentType($documentType)) {
            self::DOCUMENT_TYPE_CREDIT_SALE => 'pos_credit_prefix',
            self::DOCUMENT_TYPE_INTERNAL_CONSUMPTION => 'pos_internal_prefix',
            self::DOCUMENT_TYPE_RECEIPT => 'pos_receipt_prefix',
            default => 'pos_prefix',
        };
    }

    /**
     * Configured display prefix for a POS document type (e.g. #PDV, #CRD, #INT).
     */
    public static function documentTypePrefix(?string $documentType, ?array $settings = null): string
    {
        $settings = $settings ?? Utility::settings();
        $key = self::documentTypePrefixSettingKey($documentType);
        $defaults = [
            'pos_prefix' => '#PDV',
            'pos_credit_prefix' => '#CRD',
            'pos_internal_prefix' => '#INT',
            'pos_receipt_prefix' => '#RC',
        ];

        $prefix = $settings[$key] ?? null;
        if ($prefix === null || $prefix === '') {
            $prefix = $defaults[$key] ?? '#PDV';
        }

        return (string) $prefix;
    }

    /**
     * Prefix for the pre-payment Bill (Extrato de Conta) document number.
     * Bills are not cash-sale invoices, so they never carry the #PDV prefix.
     */
    public static function billDocumentPrefix(?array $settings = null): string
    {
        $settings = $settings ?? Utility::settings();
        $prefix = $settings['pos_bill_prefix'] ?? null;

        return ($prefix === null || $prefix === '') ? 'VAD' : (string) $prefix;
    }

    /**
     * Bill document number: same serial digits as the POS order, VAD prefix
     * (e.g. #PDV00008 cash invoice -> VAD00008 bill).
     */
    public static function billDocumentNumber($formattedNumber, ?array $settings = null): string
    {
        $digits = preg_replace('/\D+/', '', (string) $formattedNumber);
        if ($digits === '') {
            return (string) $formattedNumber;
        }

        return self::billDocumentPrefix($settings) . str_pad($digits, 5, '0', STR_PAD_LEFT);
    }

    public function branch()
    {
        return $this->belongsTo(Branch::class, 'branch_id');
    }

    public function invoice()
    {
        return $this->hasOne(Invoice::class, 'pos_id', 'id');
    }

    public function table()
    {
        return $this->belongsTo(PosTable::class, 'table_id');
    }

    public function posUser()
    {
        return $this->belongsTo(User::class, 'pos_user_id');
    }

    /** Waiter who opened the order, kept when the table is transferred (Danilo point 9). */
    public function openedBy()
    {
        return $this->belongsTo(User::class, 'opened_by_user_id');
    }

    /**
     * Waiter name to show: "Opener → Current" after a table transfer,
     * otherwise just the current waiter.
     */
    public function waiterDisplayName(?string $currentName = null): string
    {
        $current = $currentName ?? (string) ($this->posUser->name ?? '');
        if (empty($this->opened_by_user_id) || (int) $this->opened_by_user_id === (int) $this->pos_user_id) {
            return $current;
        }
        $opener = (string) ($this->openedBy->name ?? '');
        if ($opener === '' || $opener === $current) {
            return $current;
        }

        return $current === '' ? $opener : $opener . ' → ' . $current;
    }

    public function shift()
    {
        return $this->belongsTo(PosShift::class, 'shift_id');
    }

    public function customer()
    {

        return $this->hasOne('App\Models\Customer', 'id', 'customer_id');
    }
    public function warehouse()
    {
        return $this->hasOne('App\Models\warehouse', 'id', 'warehouse_id');
    }

    public function posPayment()
    {
        return $this->hasOne('App\Models\PosPayment', 'pos_id', 'id');
    }

    /** Multiple payments (split bill). Use posPayments for split, posPayment for first/legacy. */
    public function posPayments()
    {
        return $this->hasMany('App\Models\PosPayment', 'pos_id', 'id');
    }

    public function items()
    {
        return $this->hasMany('App\Models\PosProduct', 'pos_id', 'id');
    }

    public function childChecks()
    {
        return $this->hasMany(self::class, 'parent_pos_id', 'id');
    }

    public function parentCheck()
    {
        return $this->belongsTo(self::class, 'parent_pos_id', 'id');
    }
    public function taxes()
    {
        return $this->hasOne('App\Models\Tax', 'id', 'tax');
    }

    public function getSubTotal()
    {
        $subTotal = 0;
        foreach($this->items as $product)
        {

            $subTotal += ($product->price * $product->quantity);

        }

        return $subTotal;
    }

    public function getTotalDiscount()
    {

        // The order discount is stored once per order on the first/single
        // payment (pos_payments.discount). Summing the per-line column would
        // multiply it by the line count.
        return (float) $this->posPayments->sum('discount');
    }



    public function getTotalTax()
    {
        $taxData = Utility::getTaxData();
        $totalTax = 0;
        foreach($this->items as $product)
        {
            // $taxes = Utility::totalTaxRate($product->tax);

            $taxArr = explode(',', $product->tax);
            $taxes = 0;
            foreach ($taxArr as $tax) {
                // $tax = TaxRate::find($tax);
                $taxes += !empty($taxData[$tax]['rate']) ? $taxData[$tax]['rate'] : 0;
            }

            $totalTax += ($taxes / 100) * ($product->price * $product->quantity);
        }

        return $totalTax;
    }
    //pos dashboard

    public function getTotal()
    {

        return ($this->getSubTotal() -$this->getTotalDiscount()) + $this->getTotalTax();
    }

    public static function getPosProductsData($month = '')
    {

        if ($month == 'true') {
            $posProducts = \DB::table('pos_products')
                ->select('pos_products.id as pos',
                    \DB::raw('SUM(pos_products.quantity) as quantity'),
                    \DB::raw('SUM(discount) as total_discount'),
                    \DB::raw('tax as tax'),
                    \DB::raw('SUM(price)  as price'))
                ->leftJoin('pos', 'pos_products.pos_id', 'pos.id')
                ->where(\DB::raw('MONTH(pos.created_at)'), '=', [date('m')])
            ->where('pos.created_by', \Auth::user()->creatorId())
                ->groupBy('pos')
                ->get()
                ->keyBy('pos');
        } else {
            $posProducts = \DB::table('pos_products')
                ->select('pos_products.id as pos',
                    \DB::raw('SUM(quantity) as quantity'),
                    \DB::raw('SUM(discount) as total_discount'),
                    \DB::raw('tax as tax'),
                    \DB::raw('SUM(price)  as price'))
                ->leftJoin('pos', 'pos_products.pos_id', 'pos.id')
            ->where('pos.created_by', \Auth::user()->creatorId())
                ->groupBy('pos')
                ->get()
                ->keyBy('pos');
        }
        $total = 0;


        foreach($posProducts as $pos)
        {
            $getTaxData = Utility::getTaxData();
            $totalTaxPrice = 0;
            if (!empty($pos->tax)) {
                foreach (explode(',', $pos->tax) as $tax) {
                    $taxPrice = \Utility::taxRate($getTaxData[$tax]['rate'], $pos->price, $pos->quantity , $pos->total_discount);
                    $totalTaxPrice += $taxPrice;
                }
            }

            $total += ($pos->price  * $pos->quantity) + $totalTaxPrice - $pos->total_discount;

        }
        return $total;

    }

    public static function totalPosAmount($month = false)
    {
        $posAmount = self::getPosProductsData($month);

        return Auth::user()->priceFormat($posAmount);
    }



    public static function getPosReportChart()
    {
        $poses = Pos::whereDate('created_at', '>', Carbon::now()->subDays(10))
            ->where('created_by', '=', Auth::user()->creatorId())->orderBy('created_at')
            ->get()->groupBy(
            function ($val){
                return Carbon::parse($val->created_at)->format('dm');
            }
        );
        $total = [];
        if(!empty($poses) && count($poses) > 0)
        {
            foreach($poses as $day => $onesale)
            {
                $totals = 0;
                foreach($onesale as $pos)
                {
                    $totals += $pos->getTotal();
                }
                $total[$day] = $totals;
            }
        }
        $m = date("m");
        $d = date("d");
        $y = date("Y");
        for($i = 0; $i <= 9; $i++)
        {
            $date                  = date('Y-m-d', mktime(0, 0, 0, $m, ($d - $i), $y));
            $posesArray['label'][] = $date;
            $date                  = date('dm', strtotime($date));
            $posesArray['value'][] = array_key_exists($date, $total) ? $total[$date] : 0;;
        }

        return $posesArray;
    }




}



