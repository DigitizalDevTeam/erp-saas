<?php

namespace App\Models;

use Illuminate\Database\Eloquent\Model;
use Illuminate\Support\Facades\DB;
use Illuminate\Support\Facades\Schema;

class InvoicePayment extends Model
{
    protected $fillable = [
        'invoice_id',
        'date',
        'amount',
        'account_id',
        'payment_method',
        'order_id',
        'currency',
        'txn_id',
        'payment_type',
        'receipt',
        'reference',
        'description',
        'pos_shift_id',
        'voided_at',
    ];

    protected $casts = [
        'voided_at' => 'datetime',
    ];


    /**
     * Every receipt gets the next number of its company's own sequence (RC00001, RC00002, ...).
     * Treasury receipts already carry Treasury's number and stay out of this sequence.
     */
    protected static function booted(): void
    {
        static::creating(function (InvoicePayment $payment) {
            if ($payment->receipt_number || str_starts_with((string) $payment->description, 'Treasury receipt')
                || ! Schema::hasColumn('invoice_payments', 'receipt_number')) {
                return;
            }
            $company = (int) DB::table('invoices')->where('id', $payment->invoice_id)->value('created_by');
            if ($company <= 0) {
                return;
            }
            $last = DB::table('invoice_payments as p')
                ->join('invoices as i', 'i.id', '=', 'p.invoice_id')
                ->where('i.created_by', $company)
                ->lockForUpdate()
                ->max('p.receipt_number');
            $payment->receipt_number = (int) $last + 1;
        });
    }

    /** The number printed on a receipt: Treasury's own number, else RC + the company sequence. */
    public static function displayNumber(object $payment): string
    {
        $description = (string) ($payment->description ?? '');
        if (str_starts_with($description, 'Treasury receipt')) {
            $number = trim(substr($description, strlen('Treasury receipt')));
            if ($number !== '') {
                return $number;
            }
        }
        $sequence = (int) ($payment->receipt_number ?? 0);

        return $sequence > 0
            ? 'RC'.str_pad((string) $sequence, 5, '0', STR_PAD_LEFT)
            : 'RC'.str_pad((string) $payment->id, 6, '0', STR_PAD_LEFT);
    }

    public function bankAccount()
    {
        return $this->hasOne('App\Models\BankAccount', 'id', 'account_id');
    }

    public function posShift()
    {
        return $this->belongsTo(\App\Models\PosShift::class, 'pos_shift_id');
    }
}
