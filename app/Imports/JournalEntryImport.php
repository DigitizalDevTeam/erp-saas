<?php

namespace App\Imports;

use App\Models\BankAccount;
use App\Models\ChartOfAccount;
use App\Models\JournalEntry;
use App\Models\JournalItem;
use App\Models\TransactionLines;
use App\Models\Utility;
use App\Support\ChartOfAccountHierarchy;
use App\Support\AccountingPeriodDate;
use App\Support\MoneyAmount;
use Illuminate\Support\Collection;
use Illuminate\Support\Facades\DB;
use Illuminate\Support\Facades\Schema;
use Maatwebsite\Excel\Concerns\Importable;
use Maatwebsite\Excel\Concerns\ToCollection;
use Maatwebsite\Excel\Concerns\WithHeadingRow;
use PhpOffice\PhpSpreadsheet\Shared\Date as ExcelDate;

/**
 * Journal Entry XLSX import.
 *
 * One row per journal line; rows sharing the same reference
 * become one journal entry. Each entry must balance (total
 * debit = total credit) and have at least two lines. Valid
 * entries are created PENDING, exactly like a manual journal
 * entry — they still need approval before they post.
 * Invalid groups are skipped whole and reported with their
 * row numbers; one bad group never blocks the rest.
 * Uploading the same file again is safe: entries that are
 * already imported are skipped and counted separately (not
 * errors) — by journal number when one was given, otherwise by
 * matching reference, date, accounting period and total amount.
 * The total is what identifies a re-import: fixing a line's
 * account code (or a typo in a description) does not make the
 * same movement a new entry, while a different amount does —
 * the amount is the money, so changing it means a different
 * entry.
 *
 * The downloadable template's example rows use the logged-in
 * company's own accounts (see exampleRows), so the file imports
 * cleanly as downloaded.
 *
 * Optional columns: `journal_number` (a whole number of the
 * user's own, e.g. from their old books; empty means the next
 * number is assigned automatically) and `year`, `month`, `day`
 * (used when `date` is empty, the same three fields as the
 * manual form — month 0–15, day valid for that month/year).
 * `date` wins when both it and year/month/day are given.
 */
class JournalEntryImport implements ToCollection, WithHeadingRow
{
    use Importable;

    /** @var array{created: int, already_imported: int, already_imported_entries: array<int, array{journal_number: int, date: string, reference: string, amount: float}>, skipped: int, errors: array<int, string>} */
    public array $result = ['created' => 0, 'updated' => 0, 'already_imported' => 0, 'already_imported_entries' => [], 'skipped' => 0, 'errors' => [], 'missing_accounts' => [], 'accounts_created' => [], 'entries' => []];

    /** @var array<string, ChartOfAccount>|null This company's accounts by code, loaded once per import. */
    protected ?array $accountsByCode = null;

    /**
     * @param bool $updateExisting         Correct entries already imported (same journal number, or same
     *                                     reference + date + period) from the file instead of skipping them.
     * @param bool $createMissingAccounts  Create an unknown account code as a sub-account of the closest
     *                                     existing account whose code it starts with (2122002 under 2122).
     */
    public function __construct(
        protected int $creatorId,
        protected bool $updateExisting = false,
        protected bool $createMissingAccounts = false,
    ) {
    }

    public function collection(Collection $rows): void
    {
        $groups = [];
        $order = [];

        foreach ($rows as $index => $row) {
            // Heading row is row 1, so the first data row is row 2.
            $rowNumber = $index + 2;
            $values = $row instanceof Collection ? $row->toArray() : (array) $row;

            if ($this->isBlankRow($values)) {
                continue;
            }

            $reference = trim((string) ($values['reference'] ?? ''));
            if ($reference === '') {
                $this->addError($rowNumber, __('Reference is required.'));
                $this->result['skipped']++;

                continue;
            }

            if (! isset($groups[$reference])) {
                $groups[$reference] = [];
                $order[] = $reference;
            }

            $groups[$reference][] = ['row' => $rowNumber, 'values' => $values];
        }

        foreach ($order as $reference) {
            $before = [
                'created' => $this->result['created'],
                'updated' => $this->result['updated'],
                'already_imported' => $this->result['already_imported'],
                'errors' => count($this->result['errors']),
            ];

            $this->importGroup($reference, $groups[$reference]);

            $this->recordEntry($reference, $groups[$reference], $before);
        }
    }

    /**
     * One line of the per-entry report (the preview table): what
     * happened to this group — new, updated, duplicate or error —
     * with its date, description, line count, total and messages.
     */
    protected function recordEntry(string $reference, array $lines, array $before): void
    {
        $status = match (true) {
            $this->result['created'] > $before['created'] => 'new',
            $this->result['updated'] > $before['updated'] => 'update',
            $this->result['already_imported'] > $before['already_imported'] => 'duplicate',
            default => 'error',
        };

        $total = 0.0;
        $date = '';
        foreach ($lines as $line) {
            $total += MoneyAmount::parse($line['values']['debit'] ?? 0);
            if ($date === '') {
                $date = $this->resolveDate($line['values'])['date'] ?? '';
            }
        }

        $this->result['entries'][] = [
            'reference' => $reference,
            'date' => $date,
            'description' => $this->headerDescription($lines),
            'lines' => count($lines),
            'rows' => $lines[0]['row'].(count($lines) > 1 ? '–'.$lines[count($lines) - 1]['row'] : ''),
            'total' => round($total, 2),
            'status' => $status,
            'messages' => array_slice($this->result['errors'], $before['errors']),
        ];
    }

    /**
     * Run the whole import without keeping anything: every check,
     * duplicate match and update runs exactly as on the real
     * import, inside a transaction that is rolled back. The result
     * (counts plus `entries`) is what the real import would do.
     */
    public function preview(string $path, ?string $disk = null): array
    {
        DB::beginTransaction();
        try {
            \Maatwebsite\Excel\Facades\Excel::import($this, $path, $disk);
        } finally {
            DB::rollBack();
        }

        return $this->result;
    }

    /** @param array<int, array{row: int, values: array}> $lines */
    protected function importGroup(string $reference, array $lines): void
    {
        $parsed = [];
        $failed = false;

        foreach ($lines as $line) {
            $rowNumber = $line['row'];
            $values = $line['values'];

            $resolved = $this->resolveDate($values);
            if ($resolved === null) {
                $this->addError($rowNumber, __('Date is not valid.'));
                $failed = true;

                continue;
            }

            // Optional journal number: empty means auto-assign.
            $journalNumberRaw = trim((string) ($values['journal_number'] ?? ''));
            $journalNumber = null;
            if ($journalNumberRaw !== '') {
                $journalNumber = $this->parseJournalNumber($journalNumberRaw);
                if ($journalNumber === null) {
                    $this->addError($rowNumber, __('Journal number :number is not valid.', ['number' => $journalNumberRaw]));
                    $failed = true;

                    continue;
                }
            }

            $accountCode = $this->normaliseCode($values['account_code'] ?? '');
            $account = $accountCode !== '' ? $this->findAccount($accountCode) : null;
            $parentAccount = null;
            if ($account === null && $accountCode !== '' && $this->createMissingAccounts) {
                $parentAccount = $this->findParentAccount($accountCode);
            }
            if ($account === null && $parentAccount === null) {
                if ($accountCode === '') {
                    $this->addError($rowNumber, __('Account code is required.'));
                } else {
                    $this->result['missing_accounts'][$accountCode] = $accountCode;
                    $this->addError($rowNumber, __('Account code :code was not found.', ['code' => $accountCode]));
                }
                $failed = true;

                continue;
            }

            $debit = MoneyAmount::parse($values['debit'] ?? 0);
            $credit = MoneyAmount::parse($values['credit'] ?? 0);
            if (($debit > 0) === ($credit > 0)) {
                $this->addError($rowNumber, __('Enter either a debit or a credit amount.'));
                $failed = true;

                continue;
            }

            $parsed[] = [
                'row' => $rowNumber,
                'date' => $resolved['date'],
                'period' => $resolved['period'],
                'journal_number' => $journalNumber,
                'account' => $account,
                'account_code' => $accountCode,
                'parent_account' => $parentAccount,
                'account_name' => trim((string) ($values['account_name'] ?? '')),
                'description' => trim((string) ($values['line_description'] ?? '')),
                'debit' => $debit,
                'credit' => $credit,
            ];
        }

        if ($failed) {
            $this->result['skipped'] += count($lines);

            return;
        }

        $dates = array_unique(array_column($parsed, 'date'));
        if (count($dates) > 1) {
            $this->addError($parsed[0]['row'], __('All lines in one journal entry must have the same date.'));
            $this->result['skipped'] += count($lines);

            return;
        }

        $periods = array_unique(array_column($parsed, 'period'));
        if (count($periods) > 1) {
            $this->addError($parsed[0]['row'], __('All lines in one journal entry must have the same accounting period.'));
            $this->result['skipped'] += count($lines);

            return;
        }

        $journalNumbers = array_values(array_unique(array_filter(
            array_column($parsed, 'journal_number'),
            fn ($number) => $number !== null
        )));
        if (count($journalNumbers) > 1) {
            $this->addError($parsed[0]['row'], __('All lines in one journal entry must have the same journal number.'));
            $this->result['skipped'] += count($lines);

            return;
        }

        if (count($parsed) < 2) {
            $this->addError($parsed[0]['row'], __('Each journal entry needs at least two lines.'));
            $this->result['skipped'] += count($lines);

            return;
        }

        $totalDebit = array_sum(array_column($parsed, 'debit'));
        $totalCredit = array_sum(array_column($parsed, 'credit'));
        if (! MoneyAmount::equals($totalDebit, $totalCredit)) {
            $this->addError($parsed[0]['row'], __('Debit and Credit must be Equal.'));
            $this->result['skipped'] += count($lines);

            return;
        }

        $date = $parsed[0]['date'];
        $period = (int) $parsed[0]['period'];

        // A supplied journal number that already exists for this
        // company means the entry was already imported — skip it
        // quietly (it is NOT an error) and count it separately, so
        // the same file can be uploaded again after fixing the
        // rows that failed, without duplicating the rows that
        // already went in. Groups import one by one, so a number
        // used by an earlier group in the same file is caught too.
        $journalNumber = $journalNumbers[0] ?? null;

        // Description fallback: the entry takes the first header
        // description, or else the first line description; a line
        // without its own description takes the entry's. One
        // filled column is enough for both.
        $description = $this->headerDescription($lines);
        foreach ($parsed as $i => $line) {
            if ($line['description'] === '') {
                $parsed[$i]['description'] = $description;
            }
        }

        // Update mode: an entry already in the books (same journal
        // number, or same reference, date and period) is corrected
        // from the file — its lines, accounts, amounts and
        // descriptions are replaced — instead of being skipped or
        // imported a second time.
        if ($this->updateExisting) {
            $existing = $journalNumber !== null
                ? JournalEntry::where('created_by', $this->creatorId)->where('journal_id', $journalNumber)->first()
                : $this->findEntryToUpdate($reference, $date, $period, $parsed, $lines[0]['row']);
            if ($existing === false) {
                $this->result['skipped'] += count($lines);

                return;
            }
            if ($existing !== null) {
                if ($this->sameAsStored($existing, $description, $date, $period, $parsed)) {
                    $this->result['already_imported']++;
                    $this->recordDuplicate((int) $existing->journal_id, $date, $reference, (float) $totalCredit);
                } else {
                    $this->replaceEntry($existing, $reference, $description, $date, $period, $parsed);
                    $this->result['updated']++;
                }

                return;
            }
        }

        if ($journalNumber !== null && JournalEntry::where('created_by', $this->creatorId)->where('journal_id', $journalNumber)->exists()) {
            $this->result['already_imported']++;
            $this->recordDuplicate($journalNumber, $date, $reference, (float) $totalCredit);

            return;
        }

        // Without a journal number there is nothing to match on, so
        // the same file uploaded again would create a second
        // identical entry. Skip the group when an entry with the
        // same reference, date, accounting period and total amount
        // already exists for this company — even when a line's
        // account code was corrected in the file, the movement is
        // the same one (a different amount is a different entry).
        $identical = $journalNumber === null ? $this->findIdenticalEntry($reference, $date, $period, $parsed) : null;
        if ($identical !== null) {
            $this->result['already_imported']++;
            $this->recordDuplicate((int) $identical->journal_id, $date, $reference, (float) $totalCredit);

            return;
        }

        $this->ensureAccounts($parsed);

        $journal = new JournalEntry();
        $journal->journal_id = $journalNumber ?? $this->nextJournalNumber();
        $journal->date = $date;
        $journal->reference = $reference;
        $journal->description = $description;
        // Same guard as JournalEntryController::store: some workflow
        // tests build a minimal journal_entries schema without it.
        if ($this->hasColumn('journal_entries', 'source')) {
            $journal->source = JournalEntry::SOURCE_MANUAL;
        }
        $journal->status = JournalEntry::STATUS_PENDING;
        $journal->created_by = $this->creatorId;
        $journal->accounting_period = $period;
        $journal->save();

        foreach ($parsed as $line) {
            $item = new JournalItem();
            $item->journal = $journal->id;
            $item->account = $line['account']->id;
            $item->description = $line['description'];
            $item->debit = $line['debit'];
            $item->credit = $line['credit'];
            $item->save();
        }

        $this->result['created']++;
    }

    /** First header description of the group, else the first line description. */
    protected function headerDescription(array $lines): string
    {
        foreach (['description', 'line_description'] as $column) {
            foreach ($lines as $line) {
                $text = trim((string) ($line['values'][$column] ?? ''));
                if ($text !== '') {
                    return $text;
                }
            }
        }

        return '';
    }

    /** @var array<string, bool> Schema checks, cached: each one queries information_schema on MySQL. */
    protected array $schemaCache = [];

    protected function hasColumn(string $table, string $column): bool
    {
        return $this->schemaCache[$table.'.'.$column] ??= Schema::hasColumn($table, $column);
    }

    protected function hasTable(string $table): bool
    {
        return $this->schemaCache[$table] ??= Schema::hasTable($table);
    }

    /** Account code as text: Excel gives whole numbers as int/float (2122002.0). */
    protected function normaliseCode(mixed $value): string
    {
        if (is_float($value) && floor($value) === $value) {
            return (string) (int) $value;
        }

        return trim((string) $value);
    }

    /** @return array<string, ChartOfAccount> */
    protected function accounts(): array
    {
        if ($this->accountsByCode === null) {
            $this->accountsByCode = [];
            foreach (ChartOfAccount::where('created_by', $this->creatorId)->get() as $account) {
                $this->accountsByCode[(string) $account->code] ??= $account;
            }
        }

        return $this->accountsByCode;
    }

    protected function findAccount(string $code): ?ChartOfAccount
    {
        return $this->accounts()[$code] ?? null;
    }

    /** Closest existing account whose code the given code starts with, e.g. 2122 for 2122002. */
    protected function findParentAccount(string $code): ?ChartOfAccount
    {
        if (! preg_match('/^\d+$/', $code)) {
            return null;
        }
        for ($length = strlen($code) - 1; $length >= 2; $length--) {
            $parent = $this->findAccount(substr($code, 0, $length));
            if ($parent !== null) {
                return $parent;
            }
        }

        return null;
    }

    /** Create the sub-accounts this group needs (validated groups only) and fill in each line's account. */
    protected function ensureAccounts(array &$parsed): void
    {
        foreach ($parsed as $i => $line) {
            if ($line['account'] !== null) {
                continue;
            }
            $account = $this->findAccount($line['account_code'])
                ?? $this->createSubAccount($line['account_code'], $line['parent_account'], $line['account_name']);
            $parsed[$i]['account'] = $account;
        }
    }

    protected function createSubAccount(string $code, ChartOfAccount $parent, string $name): ChartOfAccount
    {
        $parentName = trim((string) ($parent->name_pt_br ?? '')) ?: trim((string) $parent->name);
        $name = $name !== '' ? $name : trim($parentName.' '.$code);

        $account = new ChartOfAccount();
        $account->name = $name;
        $account->code = $code;
        $account->type = $parent->type;
        $account->sub_type = $parent->sub_type;
        $account->is_enabled = 1;
        $account->created_by = $this->creatorId;
        if ($this->hasColumn('chart_of_accounts', 'name_pt_br')) {
            $account->name_pt_br = $name;
        }
        if ($this->hasColumn('chart_of_accounts', 'is_default')) {
            $account->is_default = 0;
        }
        if ($this->hasColumn('chart_of_accounts', 'parent_account_id')) {
            $account->parent_account_id = $parent->id;
            $account->parent = $this->hasTable('chart_of_account_parents')
                ? ChartOfAccountHierarchy::legacyParentRowId((int) $parent->id)
                : 0;
        }
        $account->save();

        $this->accountsByCode[$code] = $account;
        $this->result['accounts_created'][$code] = $code.' '.$name;

        return $account;
    }

    /**
     * The stored entry the file corrects in update mode: same
     * reference, date and accounting period. Several candidates
     * are narrowed to the one with the same total; when that still
     * leaves more than one, the group is reported (false) — the
     * file then needs a journal_number to say which one.
     *
     * @return JournalEntry|null|false
     */
    protected function findEntryToUpdate(string $reference, string $date, int $period, array $parsed, int $rowNumber): JournalEntry|null|false
    {
        $candidates = JournalEntry::where('created_by', $this->creatorId)
            ->where('reference', $reference)
            ->where('date', $date)
            ->where('accounting_period', $period)
            ->get();
        if ($candidates->count() <= 1) {
            return $candidates->first();
        }

        $total = (float) array_sum(array_column($parsed, 'credit'));
        $sameTotal = $candidates->filter(
            fn ($c) => MoneyAmount::equals((float) JournalItem::where('journal', $c->id)->sum('credit'), $total)
        );
        if ($sameTotal->count() === 1) {
            return $sameTotal->first();
        }

        $this->addError($rowNumber, __('More than one entry has reference :reference on :date. Add the journal_number to say which one to update.', ['reference' => $reference, 'date' => $date]));

        return false;
    }

    /** Whether the stored entry already matches the file exactly (nothing to update). */
    protected function sameAsStored(JournalEntry $entry, string $description, string $date, int $period, array $parsed): bool
    {
        if ((string) $entry->description !== $description || (string) $entry->date !== $date || (int) $entry->accounting_period !== $period) {
            return false;
        }

        $key = fn ($account, $debit, $credit, $text) => implode('|', [$account, number_format((float) $debit, 2, '.', ''), number_format((float) $credit, 2, '.', ''), trim((string) $text)]);

        $stored = JournalItem::where('journal', $entry->id)->get()
            ->map(fn ($item) => $key($item->account, $item->debit, $item->credit, $item->description))
            ->sort()->values()->all();

        $file = [];
        foreach ($parsed as $line) {
            if ($line['account'] === null) {
                return false;
            }
            $file[] = $key($line['account']->id, $line['debit'], $line['credit'], $line['description']);
        }
        sort($file);

        return $stored === $file;
    }

    /**
     * Replace an entry's header and lines with the file's. An
     * approved entry is re-posted: its old ledger lines (and the
     * bank balance changes approval made) are taken back and the
     * new lines posted, so the books show only the corrected one.
     */
    protected function replaceEntry(JournalEntry $entry, string $reference, string $description, string $date, int $period, array $parsed): void
    {
        DB::transaction(function () use ($entry, $reference, $description, $date, $period, $parsed) {
            $this->ensureAccounts($parsed);
            $approved = (int) $entry->status === JournalEntry::STATUS_APPROVED;

            $oldItems = JournalItem::where('journal', $entry->id)->get();
            if ($approved) {
                $this->applyBankBalances($oldItems->all(), -1);
                if ($this->hasTable('transaction_lines')) {
                    TransactionLines::where('reference', 'Journal')->where('reference_id', $entry->id)->delete();
                }
            }
            JournalItem::where('journal', $entry->id)->delete();

            $entry->reference = $reference;
            $entry->description = $description;
            $entry->date = $date;
            $entry->accounting_period = $period;
            $entry->save();

            $newItems = [];
            foreach ($parsed as $line) {
                $item = new JournalItem();
                $item->journal = $entry->id;
                $item->account = $line['account']->id;
                $item->description = $line['description'];
                $item->debit = $line['debit'];
                $item->credit = $line['credit'];
                $item->save();
                $newItems[] = $item;
            }

            if ($approved) {
                $this->applyBankBalances($newItems, 1);
                if ($this->hasTable('transaction_lines')) {
                    foreach ($newItems as $item) {
                        $debit = (float) $item->debit;
                        Utility::addTransactionLines([
                            'account_id' => $item->account,
                            'transaction_type' => $debit > 0 ? 'Debit' : 'Credit',
                            'transaction_amount' => $debit > 0 ? $debit : (float) $item->credit,
                            'reference' => 'Journal',
                            'reference_id' => $entry->id,
                            'reference_sub_id' => $item->id,
                            'date' => $entry->date,
                            'created_by' => $this->creatorId,
                        ], 'create');
                    }
                }
            }
        });
    }

    /**
     * The bank balance change JournalEntryController::approve makes
     * for these lines ($direction 1), or its reverse (-1).
     *
     * @param array<int, JournalItem> $items
     */
    protected function applyBankBalances(array $items, int $direction): void
    {
        if (! $this->hasTable('bank_accounts')) {
            return;
        }
        foreach ($items as $item) {
            $change = (float) $item->credit - (float) $item->debit;
            if (MoneyAmount::equals($change, 0)) {
                continue;
            }
            foreach (BankAccount::where('chart_account_id', $item->account)->get() as $bankAccount) {
                $bankAccount->opening_balance = (float) $bankAccount->opening_balance + $direction * $change;
                $bankAccount->save();
            }
        }
    }

    protected function nextJournalNumber(): int
    {
        $latest = JournalEntry::where('created_by', $this->creatorId)->max('journal_id');

        return $latest === null ? 1 : ((int) $latest) + 1;
    }

    /**
     * Remember one duplicate group for the results report: the
     * journal number, date, reference and amount the user needs
     * to recognise which entry already exists. Values come from
     * the uploaded file — for an identical match they are the
     * same as the stored entry's.
     */
    protected function recordDuplicate(int $journalNumber, string $date, string $reference, float $amount): void
    {
        $this->result['already_imported_entries'][] = [
            'journal_number' => $journalNumber,
            'date' => $date,
            'reference' => $reference,
            'amount' => $amount,
        ];
    }

    /**
     * Find the entry already stored for this company with the same
     * reference, date, accounting period and total amount, or null.
     * Identity is the movement itself — reference, date, period and
     * the money — not the individual lines: correcting an account
     * code (or a description typo) in the file and re-uploading
     * must not create a second entry. A different total is a
     * different entry. Any status counts: an approved entry is
     * still the same entry.
     */
    protected function findIdenticalEntry(string $reference, string $date, int $period, array $parsed): ?JournalEntry
    {
        $total = (float) array_sum(array_column($parsed, 'credit'));

        $candidates = JournalEntry::where('created_by', $this->creatorId)
            ->where('reference', $reference)
            ->where('date', $date)
            ->where('accounting_period', $period)
            ->get();

        foreach ($candidates as $candidate) {
            $candidateTotal = (float) JournalItem::where('journal', $candidate->id)->sum('credit');
            if (MoneyAmount::equals($candidateTotal, $total)) {
                return $candidate;
            }
        }

        return null;
    }

    protected function isBlankRow(array $values): bool
    {
        foreach ($values as $value) {
            if (trim((string) $value) !== '') {
                return false;
            }
        }

        return true;
    }

    protected function parseDate(mixed $value): ?string
    {
        if ($value === null || $value === '') {
            return null;
        }

        if ($value instanceof \DateTimeInterface) {
            return $value->format('Y-m-d');
        }

        if (is_numeric($value)) {
            try {
                return ExcelDate::excelToDateTimeObject((float) $value)->format('Y-m-d');
            } catch (\Throwable) {
                return null;
            }
        }

        $timestamp = strtotime(trim((string) $value));
        if ($timestamp === false) {
            return null;
        }

        $year = (int) date('Y', $timestamp);
        if ($year < 2000 || $year > 2100) {
            return null;
        }

        return date('Y-m-d', $timestamp);
    }

    /**
     * Resolve one line's date: the `date` column wins when it is
     * filled; otherwise year/month/day are used, exactly like the
     * manual form (month 0–15, day valid for that month/year).
     * Returns the stored date plus the accounting period, or null
     * when neither source gives a valid date.
     *
     * @return array{date: string, period: int}|null
     */
    protected function resolveDate(array $values): ?array
    {
        $rawDate = $values['date'] ?? null;
        if (is_string($rawDate)) {
            $rawDate = trim($rawDate);
        }
        if ($rawDate !== null && $rawDate !== '') {
            $date = $this->parseDate($rawDate);
            if ($date === null) {
                return null;
            }

            return ['date' => $date, 'period' => (int) date('n', strtotime($date))];
        }

        $year = $this->parseIntCell($values['year'] ?? null);
        $month = $this->parseIntCell($values['month'] ?? null);
        $day = $this->parseIntCell($values['day'] ?? null);
        if ($year === null || $month === null || $day === null) {
            return null;
        }
        if ($year < 2000 || $year > 2100 || $month < 0 || $month > 15) {
            return null;
        }
        if ($day < 1 || $day > AccountingPeriodDate::daysInPeriod($year, $month)) {
            return null;
        }

        return [
            'date' => AccountingPeriodDate::composeDate($year, $month, $day),
            'period' => $month,
        ];
    }

    /** A whole number from a cell, or null when it is empty or not a number. */
    protected function parseIntCell(mixed $value): ?int
    {
        if ($value === null || trim((string) $value) === '') {
            return null;
        }

        $text = trim((string) $value);
        if (! preg_match('/^\d+$/', $text)) {
            return null;
        }

        return (int) $text;
    }

    /**
     * The journal number for one line: a plain whole number, or the
     * number in the formatted form the list shows (e.g. JE-00001).
     * Returns null when the value is not a usable number.
     */
    protected function parseJournalNumber(string $value): ?int
    {
        if (preg_match('/^\d+$/', $value, $matches)) {
            $number = (int) $matches[0];
        } elseif (preg_match('/^[^0-9]*0*(\d+)$/', $value, $matches)) {
            $number = (int) $matches[1];
        } else {
            return null;
        }

        return $number > 0 ? $number : null;
    }

    protected function addError(int $rowNumber, string $message): void
    {
        $this->result['errors'][] = __('Row :row: :message', ['row' => $rowNumber, 'message' => $message]);
    }

    /** Template headings (the import expects these column names). */
    public static function headings(): array
    {
        return [
            'journal_number',
            'date',
            'year',
            'month',
            'day',
            'reference',
            'description',
            'account_code',
            'debit',
            'credit',
            'line_description',
        ];
    }

    /**
     * One example entry (two lines) for the downloadable template.
     * When the company is known, the example uses that company's
     * own accounts — a cost account on the debit line and a cash
     * account on the credit line — so the downloaded file imports
     * cleanly as-is, whichever company is logged in. Otherwise
     * (or when the company has no matching accounts) it falls
     * back to the generic 611 / 111 example.
     */
    public static function exampleRows(?int $creatorId = null): array
    {
        $debitCode = '611';
        $creditCode = '111';
        if ($creatorId !== null) {
            $debitCode = self::exampleAccountCode($creatorId, ['611', '61', '6']) ?? $debitCode;
            $creditCode = self::exampleAccountCode($creatorId, ['11', '12']) ?? $creditCode;
        }

        return [
            ['', '2026-11-18', '2026', '11', '18', 'JE-IMPORT-001', 'Example journal entry', $debitCode, '500', '', 'Inventory cost'],
            ['', '2026-11-18', '2026', '11', '18', 'JE-IMPORT-001', 'Example journal entry', $creditCode, '', '500', 'Cash payment'],
        ];
    }

    /**
     * First account of this company whose code starts with one of
     * the given prefixes (in order), or null when there is none.
     * Codes are integers, ordered numerically, so the smallest
     * matching code wins (e.g. 11 Cash before 1110001).
     */
    protected static function exampleAccountCode(int $creatorId, array $prefixes): ?string
    {
        foreach ($prefixes as $prefix) {
            $account = ChartOfAccount::where('created_by', $creatorId)
                ->where('code', 'like', $prefix.'%')
                ->orderBy('code')
                ->first();
            if ($account !== null) {
                return (string) $account->code;
            }
        }

        return null;
    }
}
