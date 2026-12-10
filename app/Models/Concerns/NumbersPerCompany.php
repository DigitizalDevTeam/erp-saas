<?php

namespace App\Models\Concerns;

use Illuminate\Support\Facades\Auth;
use Illuminate\Support\Facades\DB;

/**
 * Gives a document the next number (uid) of its company's own sequence when it is created,
 * one sequence per document kind (the flag column: credit vs debit note), and fills in the
 * company when the caller left it out. The highest number in use decides, not the newest row,
 * so two documents created in the same second never share a number.
 */
trait NumbersPerCompany
{
    abstract protected static function sequenceFlagColumn(): string;

    protected static function bootNumbersPerCompany(): void
    {
        static::creating(function ($document) {
            if (empty($document->created_by) && Auth::check()) {
                $document->created_by = Auth::user()->creatorId();
            }
            $flag = static::sequenceFlagColumn();
            $last = DB::table($document->getTable())
                ->where('created_by', (int) $document->created_by)
                ->where($flag, (int) ($document->{$flag} ?? 0))
                ->lockForUpdate()
                ->max('uid');
            $document->uid = (int) $last + 1;
        });
    }
}
