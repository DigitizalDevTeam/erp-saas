<?php

namespace App\Models;

use Illuminate\Database\Eloquent\Factories\HasFactory;
use Illuminate\Database\Eloquent\Model;

class StockReport extends Model
{
    use HasFactory;

    protected $fillable = [
        'product_id',
        'quantity',
        'type',
        'type_id',
        'warehouse_loss_id',
        'warehouse_id',
        'description',
    ];

    /**
     * Every new movement records its warehouse (Product transactions
     * warehouse filter).
     */
    protected static function booted(): void
    {
        static::creating(function (StockReport $row) {
            static $hasColumn = null;
            $hasColumn ??= \Illuminate\Support\Facades\Schema::hasColumn('stock_reports', 'warehouse_id');
            if ($hasColumn && empty($row->warehouse_id)) {
                $row->warehouse_id = \App\Services\StockReportWarehouseResolver::resolve(
                    $row->type, $row->type_id, $row->product_id, $row->warehouse_loss_id
                );
            }
        });
    }

    public function warehouse()
    {
        return $this->belongsTo(warehouse::class, 'warehouse_id');
    }

    public function warehouseLoss()
    {
        return $this->belongsTo(WarehouseLoss::class, 'warehouse_loss_id');
    }


    public function product()
    {
        return $this->hasOne('App\Models\ProductService', 'id', 'product_id')->withTrashed();
    }


    //for export
    public static function products($product)
    {
        $categoryArr  = explode(',', $product);

        foreach ($categoryArr as $product)
        {
            $product    = ProductService::find($product);
            $categoryArr = isset($product) ? $product->name : "";
        }
        return $categoryArr;
    }



}
