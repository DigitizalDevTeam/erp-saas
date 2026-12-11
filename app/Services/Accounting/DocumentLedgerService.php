<?php

namespace App\Services\Accounting;

use App\Models\TransactionLines;

/**
 * Posts balanced transaction_lines for sales/purchase documents.
 * Bills/Invoices historically posted only one side — Trial Balance then cannot balance.
 */
class DocumentLedgerService
{
    public function __construct(private ChartAccountResolver $resolver) {}

    public function accountsPayableId(int $createdBy): ?int
    {
        return $this->resolver->resolveByCodeOrPrefix($createdBy, '421')
            ?? $this->resolver->resolveByCodeOrPrefix($createdBy, '42');
    }

    public function accountsReceivableId(int $createdBy): ?int
    {
        return $this->resolver->resolveByCodeOrPrefix($createdBy, '411')
            ?? $this->resolver->resolveByCodeOrPrefix($createdBy, '41');
    }

    /**
     * Cash (11) — where money goes when the payment account has no chart
     * link. Every company's default "cash" bank account was created
     * unlinked, so receipts into it posted only their customer side and the
     * trial balance went out of balance.
     */
    public function cashAccountId(int $createdBy): ?int
    {
        return $this->resolver->resolveByCodeOrPrefix($createdBy, '11');
    }

    /** VAT collected on sales: 44331 IVA liquidado – operações gerais (else 4433). */
    public function vatOutputAccountId(int $createdBy): ?int
    {
        return $this->resolver->resolveByCodeOrPrefix($createdBy, '44331')
            ?? $this->resolver->resolveByCodeOrPrefix($createdBy, '4433');
    }

    /**
     * One invoice line: the net amount to the sales account and the VAT to
     * IVA liquidado. Before, sales were credited VAT included and no VAT
     * liability was booked. The receivable (sum of the lines) is unchanged.
     * Without a VAT account the whole amount stays on sales, as before.
     */
    public function postSaleLine(int $createdBy, int $saleAccountId, float $amountWithVat, float $vat, int $invoiceId, int $subId, string $date): void
    {
        $vat = round(max(0.0, $vat), 2);
        $vatAccountId = $vat > 0 ? $this->vatOutputAccountId($createdBy) : null;
        $net = $vatAccountId ? $amountWithVat - $vat : $amountWithVat;

        // Always new rows (not writeLine's upsert): the VAT line shares the
        // sale line's reference/sub id, and one product can be on several lines.
        $write = function (int $accountId, float $amount) use ($createdBy, $invoiceId, $subId, $date) {
            if ($accountId <= 0 || abs($amount) < 0.0001) {
                return;
            }
            \App\Models\Utility::addTransactionLines([
                'account_id' => $accountId,
                'transaction_type' => 'Credit',
                'transaction_amount' => $amount,
                'reference' => 'Invoice',
                'reference_id' => $invoiceId,
                'reference_sub_id' => $subId,
                'date' => $date,
                'created_by' => $createdBy,
            ], 'create');
        };
        $write($saleAccountId, $net);
        if ($vatAccountId) {
            $write($vatAccountId, $vat);
        }
    }

    /**
     * Equity counterpart for opening balances (retained earnings, else share capital).
     */
    public function openingBalanceEquityId(int $createdBy): ?int
    {
        return $this->resolver->resolveByCodeOrPrefix($createdBy, '59')
            ?? $this->resolver->resolveByCodeOrPrefix($createdBy, '51');
    }

    /**
     * Write a transaction line with an explicit company id (avoids Auth::creatorId() drift).
     */
    public function writeLine(
        int $createdBy,
        int $accountId,
        string $type,
        float $amount,
        string $reference,
        int $referenceId,
        int $referenceSubId,
        string $date
    ): void {
        if ($accountId <= 0 || abs($amount) < 0.0001) {
            return;
        }

        $line = TransactionLines::query()
            ->where('created_by', $createdBy)
            ->where('reference', $reference)
            ->where('reference_id', $referenceId)
            ->where('reference_sub_id', $referenceSubId)
            ->first() ?? new TransactionLines();

        $line->account_id = $accountId;
        $line->reference = $reference;
        $line->reference_id = $referenceId;
        $line->reference_sub_id = $referenceSubId;
        $line->date = $date;
        $line->debit = $type === 'Debit' ? round($amount, 2) : 0;
        $line->credit = $type === 'Credit' ? round($amount, 2) : 0;
        $line->created_by = $createdBy;
        $line->save();
    }

    /**
     * Ensure a document's transaction_lines debit total equals credit total
     * by posting the missing counterpart to AP (bills) or AR (invoices).
     *
     * @param  list<string>  $references
     */
    public function balanceDocumentLines(
        int $createdBy,
        int $documentId,
        array $references,
        string $counterpartType,
        string $counterpartReference,
        string $date
    ): void {
        $lines = TransactionLines::query()
            ->where('created_by', $createdBy)
            ->where('reference_id', $documentId)
            ->whereIn('reference', $references)
            ->get();

        $debit = round((float) $lines->sum('debit'), 2);
        $credit = round((float) $lines->sum('credit'), 2);
        $diff = round($debit - $credit, 2);

        TransactionLines::query()
            ->where('created_by', $createdBy)
            ->where('reference_id', $documentId)
            ->where('reference', $counterpartReference)
            ->delete();

        if (abs($diff) < 0.009) {
            return;
        }

        $accountId = $counterpartType === 'payable'
            ? $this->accountsPayableId($createdBy)
            : $this->accountsReceivableId($createdBy);

        if (! $accountId) {
            return;
        }

        if ($diff > 0) {
            $this->writeLine($createdBy, $accountId, 'Credit', abs($diff), $counterpartReference, $documentId, 0, $date);
        } else {
            $this->writeLine($createdBy, $accountId, 'Debit', abs($diff), $counterpartReference, $documentId, 0, $date);
        }
    }

    public function postBillPayment(int $createdBy, int $billId, int $paymentId, float $amount, string $date, ?int $bankChartAccountId): void
    {
        TransactionLines::query()
            ->where('created_by', $createdBy)
            ->where('reference_id', $billId)
            ->where('reference_sub_id', $paymentId)
            ->whereIn('reference', ['Bill Payment', 'Bill Payment Bank'])
            ->delete();

        $bankChartAccountId = $bankChartAccountId ?: $this->cashAccountId($createdBy);
        $apId = $this->accountsPayableId($createdBy);
        if ($apId && $amount > 0) {
            $this->writeLine($createdBy, $apId, 'Debit', $amount, 'Bill Payment', $billId, $paymentId, $date);
        }

        if ($bankChartAccountId && $amount > 0) {
            $this->writeLine($createdBy, $bankChartAccountId, 'Credit', $amount, 'Bill Payment Bank', $billId, $paymentId, $date);
        }
    }

    public function postInvoicePayment(int $createdBy, int $invoiceId, int $paymentId, float $amount, string $date, ?int $bankChartAccountId): void
    {
        TransactionLines::query()
            ->where('created_by', $createdBy)
            ->where('reference_id', $invoiceId)
            ->where('reference_sub_id', $paymentId)
            ->whereIn('reference', ['Invoice Payment', 'Invoice Payment AR'])
            ->delete();

        $bankChartAccountId = $bankChartAccountId ?: $this->cashAccountId($createdBy);

        if ($bankChartAccountId && $amount > 0) {
            $this->writeLine($createdBy, $bankChartAccountId, 'Debit', $amount, 'Invoice Payment', $invoiceId, $paymentId, $date);
        }

        $arId = $this->accountsReceivableId($createdBy);
        if ($arId && $amount > 0) {
            $this->writeLine($createdBy, $arId, 'Credit', $amount, 'Invoice Payment AR', $invoiceId, $paymentId, $date);
        }
    }
}
