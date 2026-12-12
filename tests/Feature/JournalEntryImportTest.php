<?php

namespace Tests\Feature;

use App\Imports\JournalEntryImport;
use App\Models\JournalEntry;
use App\Models\User;
use Illuminate\Database\Schema\Blueprint;
use Illuminate\Http\UploadedFile;
use Illuminate\Support\Facades\DB;
use Illuminate\Support\Facades\Schema;
use PhpOffice\PhpSpreadsheet\Spreadsheet;
use PhpOffice\PhpSpreadsheet\Writer\Xlsx;
use Spatie\Permission\Models\Permission;
use Spatie\Permission\PermissionRegistrar;
use Tests\TestCase;

/**
 * Journal Entry XLSX import (2026-11-18) — Import button on the
 * Journal Entry page, XLSX only. One row per journal line; rows
 * sharing a reference become one PENDING entry (manual source),
 * exactly like the manual form. Unbalanced groups, unknown
 * accounts and missing references are skipped and reported.
 */
class JournalEntryImportTest extends TestCase
{
    private User $user;

    protected function setUp(): void
    {
        parent::setUp();

        app(PermissionRegistrar::class)->forgetCachedPermissions();
        $this->createTables();
        $this->seedPermissions();
        $this->seedBaseRows();
        $this->user = $this->makeCompanyUser();
        $this->user->givePermissionTo(['create journal entry', 'manage journal entry']);
        $this->actingAs($this->user);

        foreach (['611' => 'Inventory Cost', '111' => 'Cash', '411' => 'Sales'] as $code => $name) {
            DB::table('chart_of_accounts')->insert([
                'name' => $name, 'code' => (int) $code, 'type' => 0, 'sub_type' => 0,
                'is_enabled' => 1, 'created_by' => $this->user->id,
                'created_at' => now(), 'updated_at' => now(),
            ]);
        }
    }

    protected function tearDown(): void
    {
        app(PermissionRegistrar::class)->forgetCachedPermissions();

        foreach (['transaction_lines', 'journal_items', 'journal_entries', 'chart_of_accounts', 'users', 'roles', 'permissions', 'model_has_permissions', 'model_has_roles', 'role_has_permissions', 'settings', 'languages', 'email_templates', 'ch_messages', 'plans', 'branches', 'branch_user'] as $table) {
            Schema::dropIfExists($table);
        }

        parent::tearDown();
    }

    public function test_index_page_shows_import_button(): void
    {
        $response = $this->get(route('journal-entry.index'));
        $response->assertOk();
        $response->assertSee('Import', false);
        $response->assertSee(route('journal-entry.import.form'), false);
    }

    public function test_import_form_and_template_are_reachable(): void
    {
        $response = $this->get(route('journal-entry.import.form'));
        $response->assertOk();
        $response->assertSee('Select XLSX File', false);
        $response->assertSee(route('journal-entry.import.template'), false);

        $response = $this->get(route('journal-entry.import.template'));
        $response->assertOk();
        $this->assertStringContainsString('spreadsheetml', $response->headers->get('Content-Type'));
    }

    public function test_valid_file_creates_pending_entries(): void
    {
        $file = $this->makeXlsx([
            ['2026-11-18', 'JE-001', 'Stock purchase', '611', 500, '', 'Inventory cost'],
            ['2026-11-18', 'JE-001', 'Stock purchase', '111', '', 500, 'Cash payment'],
            ['2026-11-19', 'JE-002', 'Sale', '111', 200, '', 'Cash received'],
            ['2026-11-19', 'JE-002', 'Sale', '411', '', 200, 'Sales revenue'],
        ]);

        $response = $this->post(route('journal-entry.import'), ['file' => $file]);

        $response->assertRedirect(route('journal-entry.index'));
        $response->assertSessionHas('success', 'Imported 2 journal entries. Skipped 0 rows.');
        $this->assertSame(2, JournalEntry::count());

        $first = JournalEntry::where('reference', 'JE-001')->first();
        $this->assertNotNull($first);
        $this->assertSame(JournalEntry::STATUS_PENDING, (int) $first->status);
        $this->assertSame('manual', $first->source);
        $this->assertSame('2026-11-18', $first->date);
        $this->assertSame(11, (int) $first->accounting_period);
        $this->assertSame(2, $first->accounts()->count());
        $this->assertEquals(500, $first->totalDebit());
        $this->assertEquals(500, $first->totalCredit());

        $second = JournalEntry::where('reference', 'JE-002')->first();
        $this->assertNotNull($second);
        $this->assertSame(1, (int) $second->journal_id - (int) $first->journal_id);
    }

    public function test_unbalanced_group_is_skipped_and_valid_group_still_imports(): void
    {
        $file = $this->makeXlsx([
            ['2026-11-18', 'JE-BAD', 'Does not balance', '611', 500, '', ''],
            ['2026-11-18', 'JE-BAD', 'Does not balance', '111', '', 400, ''],
            ['2026-11-18', 'JE-OK', 'Balanced', '611', 100, '', ''],
            ['2026-11-18', 'JE-OK', 'Balanced', '111', '', 100, ''],
        ]);

        $response = $this->post(route('journal-entry.import'), ['file' => $file]);

        $response->assertRedirect(route('journal-entry.index'));
        $response->assertSessionHas('success', 'Imported 1 journal entries. Skipped 2 rows.');
        $response->assertSessionHas('import_errors');
        $this->assertSame(1, JournalEntry::count());
        $this->assertNull(JournalEntry::where('reference', 'JE-BAD')->first());
        $this->assertNotNull(JournalEntry::where('reference', 'JE-OK')->first());
        $errors = $response->getSession()->get('import_errors');
        $this->assertStringContainsString('Debit and Credit must be Equal', $errors[0]);
    }

    public function test_unknown_account_and_missing_reference_are_skipped(): void
    {
        $file = $this->makeXlsx([
            ['2026-11-18', 'JE-NOACC', 'Unknown account', '999', 100, '', ''],
            ['2026-11-18', 'JE-NOACC', 'Unknown account', '111', '', 100, ''],
            ['2026-11-18', '', 'No reference', '611', 100, '', ''],
            ['2026-11-18', '', 'No reference', '111', '', 100, ''],
        ]);

        $response = $this->post(route('journal-entry.import'), ['file' => $file]);

        $response->assertRedirect(route('journal-entry.index'));
        $response->assertSessionHas('success', 'Imported 0 journal entries. Skipped 4 rows.');
        $this->assertSame(0, JournalEntry::count());
        $errors = $response->getSession()->get('import_errors');
        $this->assertStringContainsString('Reference is required', $errors[0]);
        $this->assertStringContainsString('Account code 999 was not found', $errors[2]);
    }

    public function test_non_xlsx_file_is_rejected(): void
    {
        $file = UploadedFile::fake()->create('import.csv', 100, 'text/csv');

        $response = $this->post(route('journal-entry.import'), ['file' => $file]);

        $response->assertSessionHas('error', 'Only XLSX files are supported.');
        $this->assertSame(0, JournalEntry::count());
    }

    public function test_real_csv_txt_and_pdf_files_are_rejected_with_visible_error(): void
    {
        $csv = "date,reference,description,account_code,debit,credit,line_description\n2026-11-18,JE-001,Test,611,500,,x\n2026-11-18,JE-001,Test,111,,500,x\n";
        foreach ([
            $this->makeRealFile('import.csv', $csv, 'text/csv'),
            $this->makeRealFile('import.txt', 'just some text', 'text/plain'),
            $this->makeRealFile('import.pdf', "%PDF-1.4\n%fake pdf\n", 'application/pdf'),
        ] as $file) {
            $response = $this->post(route('journal-entry.import'), ['file' => $file]);

            $response->assertSessionHas('error', 'Only XLSX files are supported.');
            $this->assertSame(0, JournalEntry::count());
        }
    }

    public function test_xlsx_content_with_csv_extension_is_rejected(): void
    {
        $xlsx = $this->makeXlsx([
            ['2026-11-18', 'JE-001', 'Test', '611', 500, '', ''],
            ['2026-11-18', 'JE-001', 'Test', '111', '', 500, ''],
        ]);
        $renamed = new UploadedFile($xlsx->getRealPath(), 'import.csv', 'text/csv', null, true);

        $response = $this->post(route('journal-entry.import'), ['file' => $renamed]);

        $response->assertSessionHas('error', 'Only XLSX files are supported.');
        $this->assertSame(0, JournalEntry::count());
    }

    public function test_csv_content_with_xlsx_extension_is_rejected(): void
    {
        $csv = "date,reference,description,account_code,debit,credit,line_description\n2026-11-18,JE-001,Test,611,500,,x\n2026-11-18,JE-001,Test,111,,500,x\n";
        $file = $this->makeRealFile('import.xlsx', $csv, 'application/vnd.openxmlformats-officedocument.spreadsheetml.sheet');

        $response = $this->post(route('journal-entry.import'), ['file' => $file]);

        $response->assertSessionHas('error', 'Only XLSX files are supported.');
        $this->assertSame(0, JournalEntry::count());
    }

    public function test_user_without_create_permission_is_denied(): void
    {
        $this->user->revokePermissionTo('create journal entry');

        $response = $this->post(route('journal-entry.import'), ['file' => $this->makeXlsx([])]);

        $response->assertSessionHas('error', 'Permission denied.');
        $this->assertSame(0, JournalEntry::count());
    }

    public function test_supplied_journal_number_is_used_and_auto_numbering_continues_after_it(): void
    {
        $file = $this->makeXlsxFull([
            [42, '2026-11-18', '', '', '', 'JE-NUM', 'Numbered', '611', 500, '', 'Inventory cost'],
            [42, '2026-11-18', '', '', '', 'JE-NUM', 'Numbered', '111', '', 500, 'Cash payment'],
            ['', '2026-11-19', '', '', '', 'JE-AUTO', 'Auto', '611', 100, '', ''],
            ['', '2026-11-19', '', '', '', 'JE-AUTO', 'Auto', '111', '', 100, ''],
        ]);

        $response = $this->post(route('journal-entry.import'), ['file' => $file]);

        $response->assertRedirect(route('journal-entry.index'));
        $response->assertSessionHas('success', 'Imported 2 journal entries. Skipped 0 rows.');
        $this->assertSame(42, (int) JournalEntry::where('reference', 'JE-NUM')->first()->journal_id);
        $this->assertSame(43, (int) JournalEntry::where('reference', 'JE-AUTO')->first()->journal_id);
    }

    public function test_formatted_journal_number_is_accepted(): void
    {
        $file = $this->makeXlsxFull([
            ['JE-00007', '2026-11-18', '', '', '', 'JE-FMT', 'Formatted', '611', 500, '', ''],
            ['JE-00007', '2026-11-18', '', '', '', 'JE-FMT', 'Formatted', '111', '', 500, ''],
        ]);

        $response = $this->post(route('journal-entry.import'), ['file' => $file]);

        $response->assertSessionHas('success', 'Imported 1 journal entries. Skipped 0 rows.');
        $this->assertSame(7, (int) JournalEntry::where('reference', 'JE-FMT')->first()->journal_id);
    }

    public function test_duplicate_journal_number_is_counted_already_imported_and_other_group_still_imports(): void
    {
        $file = $this->makeXlsxFull([
            [9, '2026-11-18', '', '', '', 'JE-DUP1', 'First', '611', 500, '', ''],
            [9, '2026-11-18', '', '', '', 'JE-DUP1', 'First', '111', '', 500, ''],
            [9, '2026-11-18', '', '', '', 'JE-DUP2', 'Second', '611', 100, '', ''],
            [9, '2026-11-18', '', '', '', 'JE-DUP2', 'Second', '111', '', 100, ''],
        ]);

        $response = $this->post(route('journal-entry.import'), ['file' => $file]);

        $response->assertRedirect(route('journal-entry.index'));
        $response->assertSessionHas('success', 'Imported 1 journal entries. Skipped 0 rows. Already imported 1 journal entries.');
        $response->assertSessionMissing('import_errors');
        $this->assertSame(1, JournalEntry::count());
        $this->assertNotNull(JournalEntry::where('reference', 'JE-DUP1')->first());
        $this->assertNull(JournalEntry::where('reference', 'JE-DUP2')->first());
    }

    public function test_reimport_of_same_file_counts_unnumbered_groups_as_already_imported(): void
    {
        $rows = [
            ['', '2026-11-18', '', '', '', 'JE-RE1', 'First', '611', 500, '', ''],
            ['', '2026-11-18', '', '', '', 'JE-RE1', 'First', '111', '', 500, ''],
            ['', '2026-11-19', '', '', '', 'JE-RE2', 'Second', '611', 100, '', ''],
            ['', '2026-11-19', '', '', '', 'JE-RE2', 'Second', '111', '', 100, ''],
        ];

        $response = $this->post(route('journal-entry.import'), ['file' => $this->makeXlsxFull($rows)]);
        $response->assertSessionHas('success', 'Imported 2 journal entries. Skipped 0 rows.');
        $this->assertSame(2, JournalEntry::count());

        // Same file again: nothing new is created, both groups count
        // as already imported, and no error is shown.
        $response = $this->post(route('journal-entry.import'), ['file' => $this->makeXlsxFull($rows)]);
        $response->assertSessionHas('success', 'Imported 0 journal entries. Skipped 0 rows. Already imported 2 journal entries.');
        $response->assertSessionMissing('import_errors');
        $this->assertSame(2, JournalEntry::count());
    }

    public function test_numbered_reimport_is_counted_already_imported(): void
    {
        $rows = [
            [9, '2026-11-18', '', '', '', 'JE-N9', 'Numbered', '611', 500, '', ''],
            [9, '2026-11-18', '', '', '', 'JE-N9', 'Numbered', '111', '', 500, ''],
        ];

        $this->post(route('journal-entry.import'), ['file' => $this->makeXlsxFull($rows)]);
        $this->assertSame(1, JournalEntry::count());

        $response = $this->post(route('journal-entry.import'), ['file' => $this->makeXlsxFull($rows)]);
        $response->assertSessionHas('success', 'Imported 0 journal entries. Skipped 0 rows. Already imported 1 journal entries.');
        $response->assertSessionMissing('import_errors');
        $this->assertSame(1, JournalEntry::count());
    }

    public function test_reimport_flashes_duplicate_entries_and_report_card_renders(): void
    {
        $rows = [
            [9, '2026-11-18', '', '', '', 'JE-N9', 'Numbered', '611', 500, '', ''],
            [9, '2026-11-18', '', '', '', 'JE-N9', 'Numbered', '111', '', 500, ''],
            ['', '2026-11-18', '', '', '', 'JE-RE1', 'First', '611', 100, '', ''],
            ['', '2026-11-18', '', '', '', 'JE-RE1', 'First', '111', '', 100, ''],
        ];

        $this->post(route('journal-entry.import'), ['file' => $this->makeXlsxFull($rows)]);
        $this->assertSame(2, JournalEntry::count());

        // Same file again: nothing new is created, and the report
        // flash lists both duplicates — number, date, reference
        // and amount — so the user can see which entries already
        // exist. The unnumbered group got the next free number
        // (10) on the first import, so the report shows that.
        $response = $this->post(route('journal-entry.import'), ['file' => $this->makeXlsxFull($rows)]);
        $response->assertSessionHas('success', 'Imported 0 journal entries. Skipped 0 rows. Already imported 2 journal entries.');
        $response->assertSessionHas('journal_import_result', [
            'created' => 0,
            'already_imported' => 2,
            'already_imported_entries' => [
                ['journal_number' => 9, 'date' => '2026-11-18', 'reference' => 'JE-N9', 'amount' => 500.0],
                ['journal_number' => 10, 'date' => '2026-11-18', 'reference' => 'JE-RE1', 'amount' => 100.0],
            ],
            'skipped' => 0,
            'errors_count' => 0,
            'updated' => 0,
            'missing_accounts' => [],
            'accounts_created' => [],
        ]);
        $this->assertSame(2, JournalEntry::count());

        // The next request renders the report card on the list
        // page, with the red heading and both duplicate rows.
        $index = $this->get(route('journal-entry.index'));
        $index->assertOk();
        $index->assertSee('Import results');
        $index->assertSee('Below data is not inserted');
        $index->assertSee('JE-N9');
        $index->assertSee('JE-RE1');
    }

    public function test_reimport_with_different_amount_lists_no_duplicate(): void
    {
        $this->post(route('journal-entry.import'), ['file' => $this->makeXlsxFull([
            ['', '2026-11-18', '', '', '', 'JE-AMT', 'Amount', '611', 500, '', ''],
            ['', '2026-11-18', '', '', '', 'JE-AMT', 'Amount', '111', '', 500, ''],
        ])]);
        $this->assertSame(1, JournalEntry::count());

        // Same reference and date, different amount: a different
        // entry, so it imports and the report lists no duplicate.
        $response = $this->post(route('journal-entry.import'), ['file' => $this->makeXlsxFull([
            ['', '2026-11-18', '', '', '', 'JE-AMT', 'Amount', '611', 600, '', ''],
            ['', '2026-11-18', '', '', '', 'JE-AMT', 'Amount', '111', '', 600, ''],
        ])]);
        $response->assertSessionHas('journal_import_result', [
            'created' => 1,
            'already_imported' => 0,
            'already_imported_entries' => [],
            'skipped' => 0,
            'errors_count' => 0,
            'updated' => 0,
            'missing_accounts' => [],
            'accounts_created' => [],
        ]);
        $this->assertSame(2, JournalEntry::count());
    }

    public function test_reimport_with_corrected_account_codes_counts_as_already_imported(): void
    {
        // Colosso's case (2026-11-25): the January file was
        // imported, two account codes were corrected in the file,
        // and the whole file was uploaded again — the same movement
        // came back as a second entry, because the old check
        // compared the lines account by account. Same reference,
        // date and total amount is the same movement, even when a
        // line moved to another account.
        foreach (['411008' => 'Customers', '44333' => 'Special operations', '44331' => 'General Operations', '72201' => 'Service sales', '7699' => 'Other', '4412' => 'Advance Tax Payments'] as $code => $name) {
            DB::table('chart_of_accounts')->insert([
                'name' => $name, 'code' => (int) $code, 'type' => 0, 'sub_type' => 0,
                'is_enabled' => 1, 'created_by' => $this->user->id,
                'created_at' => now(), 'updated_at' => now(),
            ]);
        }

        $first = [
            ['', '2026-01-12', '', '', '', 'JE-IMPORT-007', '', '411008', 67200, '', 'Factura 1229 Moc Telecom'],
            ['', '2026-01-12', '', '', '', 'JE-IMPORT-007', '', '44333', '', 11200, 'Iva Liquidado Op Especiais'],
            ['', '2026-01-12', '', '', '', 'JE-IMPORT-007', '', '4412', 14000, '', 'Retencao na fonte'],
            ['', '2026-01-12', '', '', '', 'JE-IMPORT-007', '', '72201', '', 70000, 'Venda Servico'],
        ];

        $response = $this->post(route('journal-entry.import'), ['file' => $this->makeXlsxFull($first)]);
        $response->assertSessionHas('success', 'Imported 1 journal entries. Skipped 0 rows.');
        $this->assertSame(1, JournalEntry::count());

        // Same movement, two lines corrected to other accounts,
        // same amounts: no new entry, counted as already imported.
        $corrected = [
            ['', '2026-01-12', '', '', '', 'JE-IMPORT-007', '', '411008', 67200, '', 'Factura 1229 Moc Telecom'],
            ['', '2026-01-12', '', '', '', 'JE-IMPORT-007', '', '44331', '', 11200, 'Iva Liquidado Op Especiais'],
            ['', '2026-01-12', '', '', '', 'JE-IMPORT-007', '', '4412', 14000, '', 'Retencao na fonte'],
            ['', '2026-01-12', '', '', '', 'JE-IMPORT-007', '', '7699', '', 70000, 'Venda Servico'],
        ];

        $response = $this->post(route('journal-entry.import'), ['file' => $this->makeXlsxFull($corrected)]);
        $response->assertSessionHas('success', 'Imported 0 journal entries. Skipped 0 rows. Already imported 1 journal entries.');
        $response->assertSessionMissing('import_errors');
        $this->assertSame(1, JournalEntry::count());
    }

    public function test_import_result_flash_caps_duplicate_entries_at_twenty(): void
    {
        $entries = [];
        for ($i = 1; $i <= 25; $i++) {
            $entries[] = ['journal_number' => $i, 'date' => '2026-11-18', 'reference' => 'JE-'.$i, 'amount' => 100.0];
        }

        $flash = \App\Http\Controllers\JournalEntryImportController::importResultFlash([
            'created' => 0,
            'already_imported' => 25,
            'already_imported_entries' => $entries,
            'skipped' => 0,
            'errors' => [],
        ]);

        $this->assertSame(25, $flash['already_imported']);
        $this->assertCount(20, $flash['already_imported_entries']);
        $this->assertSame(1, $flash['already_imported_entries'][0]['journal_number']);
        $this->assertSame(20, $flash['already_imported_entries'][19]['journal_number']);
    }

    public function test_reimport_with_different_amount_imports_again(): void
    {
        $this->post(route('journal-entry.import'), ['file' => $this->makeXlsxFull([
            ['', '2026-11-18', '', '', '', 'JE-AMT', 'Amount', '611', 500, '', ''],
            ['', '2026-11-18', '', '', '', 'JE-AMT', 'Amount', '111', '', 500, ''],
        ])]);
        $this->assertSame(1, JournalEntry::count());

        // Same reference and date, different amount: a different
        // entry, so it imports.
        $response = $this->post(route('journal-entry.import'), ['file' => $this->makeXlsxFull([
            ['', '2026-11-18', '', '', '', 'JE-AMT', 'Amount', '611', 600, '', ''],
            ['', '2026-11-18', '', '', '', 'JE-AMT', 'Amount', '111', '', 600, ''],
        ])]);
        $response->assertSessionHas('success', 'Imported 1 journal entries. Skipped 0 rows.');
        $this->assertSame(2, JournalEntry::count());
    }

    public function test_reimport_with_different_reference_imports_again(): void
    {
        $this->post(route('journal-entry.import'), ['file' => $this->makeXlsxFull([
            ['', '2026-11-18', '', '', '', 'JE-RA', 'First', '611', 500, '', ''],
            ['', '2026-11-18', '', '', '', 'JE-RA', 'First', '111', '', 500, ''],
        ])]);
        $this->assertSame(1, JournalEntry::count());

        // Same date and amounts, different reference: a different
        // entry, so it imports.
        $response = $this->post(route('journal-entry.import'), ['file' => $this->makeXlsxFull([
            ['', '2026-11-18', '', '', '', 'JE-RB', 'Second', '611', 500, '', ''],
            ['', '2026-11-18', '', '', '', 'JE-RB', 'Second', '111', '', 500, ''],
        ])]);
        $response->assertSessionHas('success', 'Imported 1 journal entries. Skipped 0 rows.');
        $this->assertSame(2, JournalEntry::count());
    }

    public function test_template_example_rows_use_company_accounts(): void
    {
        // Fixture company: 611 / 111 / 411 exist.
        $rows = JournalEntryImport::exampleRows($this->user->id);
        $this->assertSame('611', (string) $rows[0][7]);
        $this->assertSame('111', (string) $rows[1][7]);

        // Another company with different accounts: its own codes.
        foreach (['12' => 'Bank', '621' => 'Cost'] as $code => $name) {
            DB::table('chart_of_accounts')->insert([
                'name' => $name, 'code' => (int) $code, 'type' => 0, 'sub_type' => 0,
                'is_enabled' => 1, 'created_by' => 9999,
                'created_at' => now(), 'updated_at' => now(),
            ]);
        }
        $rows = JournalEntryImport::exampleRows(9999);
        $this->assertSame('621', (string) $rows[0][7]);
        $this->assertSame('12', (string) $rows[1][7]);

        // No accounts at all, or no company given: the generic example.
        $rows = JournalEntryImport::exampleRows(8888);
        $this->assertSame('611', (string) $rows[0][7]);
        $this->assertSame('111', (string) $rows[1][7]);
        $rows = JournalEntryImport::exampleRows();
        $this->assertSame('611', (string) $rows[0][7]);
        $this->assertSame('111', (string) $rows[1][7]);
    }

    public function test_mismatched_journal_number_in_group_is_skipped(): void
    {
        $file = $this->makeXlsxFull([
            [10, '2026-11-18', '', '', '', 'JE-MIX', 'Mixed', '611', 500, '', ''],
            [11, '2026-11-18', '', '', '', 'JE-MIX', 'Mixed', '111', '', 500, ''],
        ]);

        $response = $this->post(route('journal-entry.import'), ['file' => $file]);

        $response->assertSessionHas('success', 'Imported 0 journal entries. Skipped 2 rows.');
        $this->assertSame(0, JournalEntry::count());
        $errors = $response->getSession()->get('import_errors');
        $this->assertStringContainsString('same journal number', $errors[0]);
    }

    public function test_zero_journal_number_is_rejected(): void
    {
        // Built cell-by-cell: fromArray() drops 0 values, so a real
        // file with a 0 typed in needs setCellValue to reproduce it.
        $file = $this->makeXlsxFullCells([
            [0, '2026-11-18', '', '', '', 'JE-ZERO', 'Zero', '611', 500, '', ''],
            [0, '2026-11-18', '', '', '', 'JE-ZERO', 'Zero', '111', '', 500, ''],
        ]);

        $response = $this->post(route('journal-entry.import'), ['file' => $file]);

        $response->assertSessionHas('success', 'Imported 0 journal entries. Skipped 2 rows.');
        $this->assertSame(0, JournalEntry::count());
        $errors = $response->getSession()->get('import_errors');
        $this->assertStringContainsString('not valid', $errors[0]);
    }

    public function test_opening_balances_month_zero_is_stored(): void
    {
        $file = $this->makeXlsxFullCells([
            ['', '', 2026, 0, 10, 'JE-OPEN', 'Opening', '611', 100, '', ''],
            ['', '', 2026, 0, 10, 'JE-OPEN', 'Opening', '111', '', 100, ''],
        ]);

        $response = $this->post(route('journal-entry.import'), ['file' => $file]);

        $response->assertSessionHas('success', 'Imported 1 journal entries. Skipped 0 rows.');
        $entry = JournalEntry::where('reference', 'JE-OPEN')->first();
        $this->assertNotNull($entry);
        $this->assertSame('2026-01-10', $entry->date);
        $this->assertSame(0, (int) $entry->accounting_period);
    }

    public function test_year_month_day_without_date_creates_entry(): void
    {
        $file = $this->makeXlsxFull([
            ['', '', 2026, 11, 18, 'JE-YMD', 'YMD entry', '611', 500, '', 'Inventory cost'],
            ['', '', 2026, 11, 18, 'JE-YMD', 'YMD entry', '111', '', 500, 'Cash payment'],
        ]);

        $response = $this->post(route('journal-entry.import'), ['file' => $file]);

        $response->assertSessionHas('success', 'Imported 1 journal entries. Skipped 0 rows.');
        $entry = JournalEntry::where('reference', 'JE-YMD')->first();
        $this->assertNotNull($entry);
        $this->assertSame('2026-11-18', $entry->date);
        $this->assertSame(11, (int) $entry->accounting_period);
        $this->assertSame(JournalEntry::STATUS_PENDING, (int) $entry->status);
    }

    public function test_date_wins_when_both_date_and_ymd_given(): void
    {
        $file = $this->makeXlsxFull([
            ['', '2026-11-18', 2025, 1, 5, 'JE-BOTH', 'Both', '611', 500, '', ''],
            ['', '2026-11-18', 2025, 1, 5, 'JE-BOTH', 'Both', '111', '', 500, ''],
        ]);

        $response = $this->post(route('journal-entry.import'), ['file' => $file]);

        $response->assertSessionHas('success', 'Imported 1 journal entries. Skipped 0 rows.');
        $entry = JournalEntry::where('reference', 'JE-BOTH')->first();
        $this->assertNotNull($entry);
        $this->assertSame('2026-11-18', $entry->date);
        $this->assertSame(11, (int) $entry->accounting_period);
    }

    public function test_invalid_year_month_day_is_skipped(): void
    {
        $file = $this->makeXlsxFull([
            ['', '', 2026, 16, 10, 'JE-BADMO', 'Bad month', '611', 100, '', ''],
            ['', '', 2026, 16, 10, 'JE-BADMO', 'Bad month', '111', '', 100, ''],
            ['', '', 2026, 2, 30, 'JE-BADDAY', 'Bad day', '611', 100, '', ''],
            ['', '', 2026, 2, 30, 'JE-BADDAY', 'Bad day', '111', '', 100, ''],
        ]);

        $response = $this->post(route('journal-entry.import'), ['file' => $file]);

        $response->assertSessionHas('success', 'Imported 0 journal entries. Skipped 4 rows.');
        $this->assertSame(0, JournalEntry::count());
        $errors = $response->getSession()->get('import_errors');
        $this->assertStringContainsString('Date is not valid', $errors[0]);
    }

    public function test_special_period_month_is_stored(): void
    {
        $file = $this->makeXlsxFull([
            ['', '', 2026, 13, 5, 'JE-YE', 'Year end', '611', 100, '', ''],
            ['', '', 2026, 13, 5, 'JE-YE', 'Year end', '111', '', 100, ''],
        ]);

        $response = $this->post(route('journal-entry.import'), ['file' => $file]);

        $response->assertSessionHas('success', 'Imported 1 journal entries. Skipped 0 rows.');
        $entry = JournalEntry::where('reference', 'JE-YE')->first();
        $this->assertNotNull($entry);
        $this->assertSame('2026-12-05', $entry->date);
        $this->assertSame(13, (int) $entry->accounting_period);
    }

    // ------------------------------------------------------------------
    // Update mode, missing accounts, description fallback, preview (2026-12-12)
    // ------------------------------------------------------------------

    public function test_update_mode_corrects_account_without_duplicating(): void
    {
        $this->post(route('journal-entry.import'), ['file' => $this->makeXlsx([
            ['2026-11-18', 'JE-FIX', 'Stock purchase', '411', 500, '', ''],
            ['2026-11-18', 'JE-FIX', 'Stock purchase', '111', '', 500, ''],
        ])]);
        $entry = JournalEntry::where('reference', 'JE-FIX')->firstOrFail();

        $response = $this->post(route('journal-entry.import'), ['update_existing' => 1, 'file' => $this->makeXlsx([
            ['2026-11-18', 'JE-FIX', 'Stock purchase corrected', '611', 500, '', ''],
            ['2026-11-18', 'JE-FIX', 'Stock purchase corrected', '111', '', 500, ''],
        ])]);

        $response->assertSessionHas('journal_import_result', fn ($r) => $r['updated'] === 1 && $r['created'] === 0 && $r['already_imported'] === 0);
        $this->assertSame(1, JournalEntry::count());
        $entry->refresh();
        $this->assertSame('Stock purchase corrected', $entry->description);
        $codes = DB::table('journal_items')->join('chart_of_accounts', 'chart_of_accounts.id', '=', 'journal_items.account')
            ->where('journal', $entry->id)->orderBy('code')->pluck('code')->map(fn ($c) => (string) $c)->all();
        $this->assertSame(['111', '611'], $codes);
    }

    public function test_update_mode_with_unchanged_file_counts_duplicate(): void
    {
        $rows = [
            ['2026-11-18', 'JE-SAME', 'Same', '611', 500, '', 'a'],
            ['2026-11-18', 'JE-SAME', 'Same', '111', '', 500, 'b'],
        ];
        $this->post(route('journal-entry.import'), ['file' => $this->makeXlsx($rows)]);
        $response = $this->post(route('journal-entry.import'), ['update_existing' => 1, 'file' => $this->makeXlsx($rows)]);

        $response->assertSessionHas('journal_import_result', fn ($r) => $r['updated'] === 0 && $r['already_imported'] === 1);
        $this->assertSame(1, JournalEntry::count());
    }

    public function test_update_mode_reposts_approved_entry_ledger_lines(): void
    {
        $this->post(route('journal-entry.import'), ['file' => $this->makeXlsx([
            ['2026-11-18', 'JE-APP', 'Approved', '411', 300, '', ''],
            ['2026-11-18', 'JE-APP', 'Approved', '111', '', 300, ''],
        ])]);
        $entry = JournalEntry::where('reference', 'JE-APP')->firstOrFail();
        $entry->status = JournalEntry::STATUS_APPROVED;
        $entry->save();
        foreach (DB::table('journal_items')->where('journal', $entry->id)->get() as $item) {
            DB::table('transaction_lines')->insert([
                'account_id' => $item->account, 'reference' => 'Journal', 'reference_id' => $entry->id,
                'reference_sub_id' => $item->id, 'date' => '2026-11-18', 'debit' => $item->debit,
                'credit' => $item->credit, 'created_by' => $this->user->id,
            ]);
        }

        $this->post(route('journal-entry.import'), ['update_existing' => 1, 'file' => $this->makeXlsx([
            ['2026-11-18', 'JE-APP', 'Approved', '611', 300, '', ''],
            ['2026-11-18', 'JE-APP', 'Approved', '111', '', 300, ''],
        ])]);

        $account611 = DB::table('chart_of_accounts')->where('code', 611)->value('id');
        $account411 = DB::table('chart_of_accounts')->where('code', 411)->value('id');
        $lines = DB::table('transaction_lines')->where('reference', 'Journal')->where('reference_id', $entry->id)->get();
        $this->assertCount(2, $lines);
        $this->assertSame(0, $lines->where('account_id', $account411)->count());
        $this->assertEquals(300, $lines->where('account_id', $account611)->sum('debit'));
        $this->assertEquals($lines->sum('debit'), $lines->sum('credit'));
    }

    public function test_update_mode_with_two_matching_entries_asks_for_journal_number(): void
    {
        foreach ([100, 200] as $amount) {
            $this->post(route('journal-entry.import'), ['file' => $this->makeXlsx([
                ['2026-11-18', 'JE-TWO', 'Two', '611', $amount, '', ''],
                ['2026-11-18', 'JE-TWO', 'Two', '111', '', $amount, ''],
            ])]);
        }
        $response = $this->post(route('journal-entry.import'), ['update_existing' => 1, 'file' => $this->makeXlsx([
            ['2026-11-18', 'JE-TWO', 'Two', '611', 150, '', ''],
            ['2026-11-18', 'JE-TWO', 'Two', '111', '', 150, ''],
        ])]);

        $this->assertSame(2, JournalEntry::count());
        $this->assertStringContainsString('journal_number', $response->getSession()->get('import_errors')[0]);
    }

    public function test_missing_account_is_created_under_parent_when_asked(): void
    {
        $response = $this->post(route('journal-entry.import'), ['create_missing_accounts' => 1, 'file' => $this->makeXlsx([
            ['2026-11-18', 'JE-NEWACC', 'New account', '611001', 100, '', ''],
            ['2026-11-18', 'JE-NEWACC', 'New account', '111', '', 100, ''],
            ['2026-11-18', 'JE-NEWACC2', 'Same new account', '611001', 50, '', ''],
            ['2026-11-18', 'JE-NEWACC2', 'Same new account', '111', '', 50, ''],
        ])]);

        $this->assertSame(2, JournalEntry::count());
        $this->assertSame(1, DB::table('chart_of_accounts')->where('code', 611001)->count());
        $response->assertSessionHas('journal_import_result', fn ($r) => count($r['accounts_created']) === 1);
    }

    public function test_missing_account_without_option_is_listed(): void
    {
        $response = $this->post(route('journal-entry.import'), ['file' => $this->makeXlsx([
            ['2026-11-18', 'JE-MISS', 'Missing', '611001', 100, '', ''],
            ['2026-11-18', 'JE-MISS', 'Missing', '111', '', 100, ''],
        ])]);

        $this->assertSame(0, JournalEntry::count());
        $this->assertSame(0, DB::table('chart_of_accounts')->where('code', 611001)->count());
        $response->assertSessionHas('journal_import_result', fn ($r) => $r['missing_accounts'] === ['611001']);
    }

    public function test_line_description_fills_empty_header_and_back(): void
    {
        $this->post(route('journal-entry.import'), ['file' => $this->makeXlsx([
            ['2026-11-18', 'JE-DESC', '', '611', 100, '', 'Only line text'],
            ['2026-11-18', 'JE-DESC', '', '111', '', 100, ''],
        ])]);

        $entry = JournalEntry::where('reference', 'JE-DESC')->firstOrFail();
        $this->assertSame('Only line text', $entry->description);
        $this->assertSame(['Only line text', 'Only line text'], DB::table('journal_items')->where('journal', $entry->id)->orderBy('id')->pluck('description')->all());
    }

    public function test_preview_saves_nothing_and_confirm_imports(): void
    {
        $this->post(route('journal-entry.import'), ['file' => $this->makeXlsx([
            ['2026-11-18', 'JE-DUP', 'Dup', '611', 100, '', ''],
            ['2026-11-18', 'JE-DUP', 'Dup', '111', '', 100, ''],
        ])]);

        $response = $this->post(route('journal-entry.import.preview'), ['file' => $this->makeXlsx([
            ['2026-11-18', 'JE-DUP', 'Dup', '611', 100, '', ''],
            ['2026-11-18', 'JE-DUP', 'Dup', '111', '', 100, ''],
            ['2026-11-19', 'JE-NEW', 'New one', '611', 70, '', ''],
            ['2026-11-19', 'JE-NEW', 'New one', '111', '', 70, ''],
            ['2026-11-19', 'JE-BAD', 'Bad', '999', 70, '', ''],
            ['2026-11-19', 'JE-BAD', 'Bad', '111', '', 70, ''],
        ])]);

        $response->assertOk();
        $response->assertViewIs('journalEntry.import-preview');
        $statuses = collect($response->viewData('result')['entries'])->pluck('status', 'reference')->all();
        $this->assertSame(['JE-DUP' => 'duplicate', 'JE-NEW' => 'new', 'JE-BAD' => 'error'], $statuses);
        $response->assertSee('JE-NEW', false);
        $this->assertSame(1, JournalEntry::count());

        $token = $response->viewData('token');
        $confirm = $this->post(route('journal-entry.import.confirm'), ['token' => $token]);
        $confirm->assertRedirect(route('journal-entry.index'));
        $this->assertSame(2, JournalEntry::count());
        $this->assertNotNull(JournalEntry::where('reference', 'JE-NEW')->first());

        // The token is single use.
        $this->post(route('journal-entry.import.confirm'), ['token' => $token])->assertSessionHas('error');
        $this->assertSame(2, JournalEntry::count());
    }

    public function test_preview_cancel_saves_nothing(): void
    {
        $response = $this->post(route('journal-entry.import.preview'), ['file' => $this->makeXlsx([
            ['2026-11-19', 'JE-NEW', 'New one', '611', 70, '', ''],
            ['2026-11-19', 'JE-NEW', 'New one', '111', '', 70, ''],
        ])]);
        $token = $response->viewData('token');

        $this->post(route('journal-entry.import.cancel'), ['token' => $token])->assertRedirect(route('journal-entry.index'));
        $this->post(route('journal-entry.import.confirm'), ['token' => $token])->assertSessionHas('error');
        $this->assertSame(0, JournalEntry::count());
    }

    // ------------------------------------------------------------------
    // Fixture
    // ------------------------------------------------------------------

    /** Make a real file with the given content (not a fake upload). */
    private function makeRealFile(string $name, string $content, ?string $mime = null): UploadedFile
    {
        $path = tempnam(sys_get_temp_dir(), 'je-real-');
        file_put_contents($path, $content);

        return new UploadedFile($path, $name, $mime, null, true);
    }

    /** @param array<int, array<int, mixed>> $rows */
    private function makeXlsx(array $rows): UploadedFile
    {
        $sheet = (new Spreadsheet())->getActiveSheet();
        $sheet->fromArray(
            ['date', 'reference', 'description', 'account_code', 'debit', 'credit', 'line_description'],
            null, 'A1'
        );
        $sheet->fromArray($rows, null, 'A2');

        $path = tempnam(sys_get_temp_dir(), 'je-import-').'.xlsx';
        (new Xlsx($sheet->getParent()))->save($path);

        return new UploadedFile($path, 'journal-entries.xlsx', 'application/vnd.openxmlformats-officedocument.spreadsheetml.sheet', null, true);
    }

    /** Same as makeXlsx, but with the full template headings (journal_number + year/month/day). */
    private function makeXlsxFull(array $rows): UploadedFile
    {
        $sheet = (new Spreadsheet())->getActiveSheet();
        $sheet->fromArray(JournalEntryImport::headings(), null, 'A1');
        $sheet->fromArray($rows, null, 'A2');

        $path = tempnam(sys_get_temp_dir(), 'je-import-').'.xlsx';
        (new Xlsx($sheet->getParent()))->save($path);

        return new UploadedFile($path, 'journal-entries.xlsx', 'application/vnd.openxmlformats-officedocument.spreadsheetml.sheet', null, true);
    }

    /**
     * Same as makeXlsxFull, but written cell-by-cell: fromArray()
     * drops 0 values, so files that need a real 0 (journal number
     * 0, month 0) must be built this way.
     */
    private function makeXlsxFullCells(array $rows): UploadedFile
    {
        $sheet = (new Spreadsheet())->getActiveSheet();
        foreach (JournalEntryImport::headings() as $col => $heading) {
            $sheet->setCellValue([$col + 1, 1], $heading);
        }
        foreach ($rows as $rowIndex => $row) {
            foreach ($row as $col => $value) {
                $sheet->setCellValue([$col + 1, $rowIndex + 2], $value);
            }
        }

        $path = tempnam(sys_get_temp_dir(), 'je-import-').'.xlsx';
        (new Xlsx($sheet->getParent()))->save($path);

        return new UploadedFile($path, 'journal-entries.xlsx', 'application/vnd.openxmlformats-officedocument.spreadsheetml.sheet', null, true);
    }

    private function makeCompanyUser(): User
    {
        $user = User::create([
            'name' => 'Test Company',
            'email' => 'company@test.local',
            'password' => bcrypt('password'),
            'type' => 'company',
            'created_by' => 0,
            'is_enable_login' => 1,
            'is_active' => 1,
            'lang' => 'en',
            'email_verified_at' => now(),
        ]);
        $user->default_company_id = $user->id;
        $user->plan = '1';
        $user->save();

        return $user;
    }

    private function seedPermissions(): void
    {
        foreach (['create journal entry', 'manage journal entry'] as $name) {
            Permission::create(['name' => $name, 'guard_name' => 'web']);
        }
    }

    private function seedBaseRows(): void
    {
        DB::table('languages')->insert([
            ['id' => 1, 'code' => 'en', 'full_name' => 'English', 'created_at' => now(), 'updated_at' => now()],
            ['id' => 2, 'code' => 'pt', 'full_name' => 'Portuguese', 'created_at' => now(), 'updated_at' => now()],
        ]);
        DB::table('settings')->insert([
            ['name' => 'default_language', 'value' => 'en', 'created_by' => 1, 'created_at' => now(), 'updated_at' => now()],
        ]);
        DB::table('plans')->insert([
            ['id' => 1, 'name' => 'Test', 'storage_limit' => -1, 'max_customers' => -1,
             'crm' => 1, 'project' => 1, 'hrm' => 1, 'account' => 1, 'pos' => 1, 'stock' => 1,
             'created_at' => now(), 'updated_at' => now()],
        ]);
    }

    private function createTables(): void
    {
        Schema::create('users', function (Blueprint $table) {
            $table->increments('id');
            $table->string('name')->nullable();
            $table->string('email')->unique();
            $table->string('password')->nullable();
            $table->string('type', 100)->nullable();
            $table->integer('created_by')->default(0);
            $table->integer('default_company_id')->nullable();
            $table->integer('is_enable_login')->default(1);
            $table->integer('is_active')->default(1);
            $table->integer('delete_status')->default(1);
            $table->string('lang')->default('en');
            $table->string('plan')->nullable();
            $table->integer('storage_limit')->default(0);
            $table->timestamp('email_verified_at')->nullable();
            $table->timestamps();
        });
        Schema::create('roles', function (Blueprint $table) {
            $table->increments('id');
            $table->string('name');
            $table->string('guard_name');
            $table->integer('created_by')->nullable();
            $table->timestamps();
        });
        Schema::create('permissions', function (Blueprint $table) {
            $table->increments('id');
            $table->string('name');
            $table->string('guard_name');
            $table->timestamps();
        });
        Schema::create('model_has_permissions', function (Blueprint $table) {
            $table->integer('permission_id');
            $table->string('model_type');
            $table->integer('model_id');
            $table->index(['model_id', 'model_type']);
        });
        Schema::create('model_has_roles', function (Blueprint $table) {
            $table->integer('role_id');
            $table->string('model_type');
            $table->integer('model_id');
            $table->index(['model_id', 'model_type']);
        });
        Schema::create('role_has_permissions', function (Blueprint $table) {
            $table->integer('permission_id');
            $table->integer('role_id');
            $table->index(['role_id', 'permission_id']);
        });
        Schema::create('settings', function (Blueprint $table) {
            $table->increments('id');
            $table->string('name')->nullable();
            $table->text('value')->nullable();
            $table->integer('created_by')->nullable();
            $table->timestamps();
        });
        Schema::create('languages', function (Blueprint $table) {
            $table->increments('id');
            $table->string('code')->nullable();
            $table->string('full_name')->nullable();
            $table->timestamps();
        });
        Schema::create('email_templates', function (Blueprint $table) {
            $table->increments('id');
            $table->string('name')->nullable();
            $table->string('slug')->nullable();
            $table->string('from')->nullable();
            $table->integer('created_by')->nullable();
            $table->timestamps();
        });
        Schema::create('ch_messages', function (Blueprint $table) {
            $table->bigIncrements('id');
            $table->integer('from_id')->nullable();
            $table->integer('to_id')->nullable();
            $table->text('body')->nullable();
            $table->timestamps();
        });
        Schema::create('plans', function (Blueprint $table) {
            $table->increments('id');
            $table->string('name')->nullable();
            $table->integer('storage_limit')->default(0);
            $table->integer('max_customers')->default(-1);
            $table->tinyInteger('crm')->default(1);
            $table->tinyInteger('project')->default(1);
            $table->tinyInteger('hrm')->default(1);
            $table->tinyInteger('account')->default(1);
            $table->tinyInteger('pos')->default(1);
            $table->tinyInteger('stock')->default(1);
            $table->timestamps();
        });
        Schema::create('branches', function (Blueprint $table) {
            $table->bigIncrements('id');
            $table->string('name')->nullable();
            $table->integer('default_warehouse_id')->nullable();
            $table->integer('created_by')->nullable();
            $table->timestamps();
        });
        Schema::create('branch_user', function (Blueprint $table) {
            $table->bigIncrements('id');
            $table->integer('branch_id');
            $table->integer('user_id');
            $table->timestamps();
        });
        Schema::create('chart_of_accounts', function (Blueprint $table) {
            $table->increments('id');
            $table->string('name');
            $table->integer('code')->default(0);
            $table->integer('type')->default(0);
            $table->integer('sub_type')->default(0);
            $table->integer('parent')->default(0);
            $table->integer('is_enabled')->default(1);
            $table->text('description')->nullable();
            $table->integer('created_by')->default(0);
            $table->timestamps();
        });
        Schema::create('journal_entries', function (Blueprint $table) {
            $table->id();
            $table->date('date');
            $table->unsignedTinyInteger('accounting_period')->nullable();
            $table->string('reference')->nullable();
            $table->text('description')->nullable();
            $table->integer('journal_id')->default(0);
            $table->string('source', 20)->nullable();
            $table->unsignedTinyInteger('status')->default(0);
            $table->integer('created_by')->default(0);
            $table->timestamps();
        });
        Schema::create('transaction_lines', function (Blueprint $table) {
            $table->id();
            $table->integer('account_id');
            $table->string('reference');
            $table->integer('reference_id');
            $table->integer('reference_sub_id');
            $table->date('date');
            $table->decimal('credit', 15, 2)->default('0.00');
            $table->decimal('debit', 15, 2)->default('0.00');
            $table->integer('created_by');
            $table->timestamps();
        });
        Schema::create('journal_items', function (Blueprint $table) {
            $table->id();
            $table->integer('journal')->default(0);
            $table->integer('account')->default(0);
            $table->text('description')->nullable();
            $table->float('debit', 15, 2)->default(0.0);
            $table->float('credit', 15, 2)->default(0.0);
            $table->timestamps();
        });
    }
}
