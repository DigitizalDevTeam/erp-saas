<?php

namespace App\Models;

use App\Models\Concerns\NumbersPerCompany;
use Illuminate\Database\Eloquent\Model;

class DebitNote extends Model
{
    use NumbersPerCompany;

    /** Supplier debit notes and supplier credit notes each keep their own sequence. */
    protected static function sequenceFlagColumn(): string
    {
        return 'is_credit';
    }

    protected $fillable = [
        'bill',
        'vendor',
        'amount',
        'date',
    ];

    public function vendor()
    {
        return $this->hasOne('App\Models\Vender', 'vender_id', 'vendor');
    }
    public function bill_data()
    {
        return $this->hasOne('App\Models\Bill', 'id', 'bill');
    }
}
