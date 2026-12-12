<?php

namespace App\Http\Controllers;

use App\Imports\JournalEntryImport;
use Illuminate\Http\Request;
use Illuminate\Support\Facades\Auth;
use Illuminate\Support\Facades\Storage;
use Illuminate\Support\Str;
use Maatwebsite\Excel\Facades\Excel;

/**
 * Journal Entry XLSX import.
 *
 * Same permission as creating a journal entry: the import only
 * creates PENDING entries, exactly like the manual form — they
 * still need approval before they post. XLSX only.
 */
class JournalEntryImportController extends Controller
{
    public function form()
    {
        if (! Auth::user()->can('create journal entry')) {
            return redirect()->back()->with('error', __('Permission denied.'));
        }

        return view('journalEntry.import');
    }

    public function template()
    {
        if (! Auth::user()->can('create journal entry')) {
            return redirect()->back()->with('error', __('Permission denied.'));
        }

        return Excel::download(new class implements \Maatwebsite\Excel\Concerns\FromArray, \Maatwebsite\Excel\Concerns\WithHeadings {
            public function array(): array
            {
                // The example uses the logged-in company's own
                // accounts, so the downloaded file imports cleanly
                // as-is, whichever company is logged in.
                return JournalEntryImport::exampleRows((int) Auth::user()->creatorId());
            }

            public function headings(): array
            {
                return JournalEntryImport::headings();
            }
        }, 'journal-entries-import-template.xlsx');
    }

    /**
     * Step 1 of the import: check the file without saving
     * anything. The import runs in full inside a transaction that
     * is rolled back, so the preview shows exactly what the real
     * import will do — each entry as new, update, duplicate
     * (ignored) or error, with the totals. The file is kept for
     * the confirm step under a token held in the session.
     */
    public function preview(Request $request)
    {
        if (! Auth::user()->can('create journal entry')) {
            return redirect()->back()->with('error', __('Permission denied.'));
        }

        $invalid = $this->validateUpload($request);
        if ($invalid !== null) {
            return redirect()->back()->with('error', $invalid);
        }

        // A large file (2,000+ lines) runs the whole import once for
        // the preview and once on confirm; allow it the time.
        @set_time_limit(300);

        $updateExisting = $request->boolean('update_existing');
        $createMissing = $request->boolean('create_missing_accounts');

        $token = (string) Str::uuid();
        $path = $request->file('file')->storeAs('app/journal-imports', $token.'.xlsx', 'local');

        $import = new JournalEntryImport((int) Auth::user()->creatorId(), $updateExisting, $createMissing);
        try {
            $result = $import->preview($path, 'local');
        } catch (\Throwable $e) {
            Storage::disk('local')->delete($path);

            return redirect()->route('journal-entry.index')->with('error', __('Import failed. Please check the file and try again.'));
        }

        $pending = $request->session()->get('journal_import_previews', []);
        $pending[$token] = [
            'path' => $path,
            'name' => $request->file('file')->getClientOriginalName(),
            'update_existing' => $updateExisting,
            'create_missing_accounts' => $createMissing,
        ];
        $request->session()->put('journal_import_previews', $pending);

        return view('journalEntry.import-preview', [
            'result' => $result,
            'token' => $token,
            'fileName' => $pending[$token]['name'],
            'updateExisting' => $updateExisting,
            'createMissing' => $createMissing,
        ]);
    }

    /** Step 2: import the previewed file for real. */
    public function confirm(Request $request)
    {
        if (! Auth::user()->can('create journal entry')) {
            return redirect()->back()->with('error', __('Permission denied.'));
        }

        $token = (string) $request->input('token');
        $pending = $request->session()->get('journal_import_previews', []);
        $preview = $pending[$token] ?? null;
        if ($preview === null || ! Storage::disk('local')->exists($preview['path'])) {
            return redirect()->route('journal-entry.index')->with('error', __('This import preview has expired. Please upload the file again.'));
        }

        unset($pending[$token]);
        $request->session()->put('journal_import_previews', $pending);
        @set_time_limit(300);

        $import = new JournalEntryImport((int) Auth::user()->creatorId(), (bool) $preview['update_existing'], (bool) $preview['create_missing_accounts']);
        try {
            Excel::import($import, $preview['path'], 'local');
        } catch (\Throwable $e) {
            return redirect()->route('journal-entry.index')->with('error', __('Import failed. Please check the file and try again.'));
        } finally {
            Storage::disk('local')->delete($preview['path']);
        }

        return $this->finish($import->result);
    }

    /** Throw away a previewed file without importing it. */
    public function cancel(Request $request)
    {
        $token = (string) $request->input('token');
        $pending = $request->session()->get('journal_import_previews', []);
        if (isset($pending[$token])) {
            Storage::disk('local')->delete($pending[$token]['path']);
            unset($pending[$token]);
            $request->session()->put('journal_import_previews', $pending);
        }

        return redirect()->route('journal-entry.index')->with('success', __('Import cancelled. Nothing was saved.'));
    }

    /** Direct import without the preview step (kept for API-style posts and older forms). */
    public function store(Request $request)
    {
        if (! Auth::user()->can('create journal entry')) {
            return redirect()->back()->with('error', __('Permission denied.'));
        }

        $invalid = $this->validateUpload($request);
        if ($invalid !== null) {
            return redirect()->back()->with('error', $invalid);
        }

        $import = new JournalEntryImport((int) Auth::user()->creatorId(), $request->boolean('update_existing'), $request->boolean('create_missing_accounts'));

        try {
            Excel::import($import, $request->file('file'));
        } catch (\Throwable $e) {
            return redirect()->back()->with('error', __('Import failed. Please check the file and try again.'));
        }

        return $this->finish($import->result);
    }

    /**
     * The upload check shared by preview and direct import; returns
     * the error to show, or null when the file is acceptable.
     */
    protected function validateUpload(Request $request): ?string
    {
        $validator = \Validator::make($request->all(), [
            'file' => ['required', 'file', 'extensions:xlsx', 'mimes:xlsx', 'max:10240'],
        ]);

        if (! $validator->fails()) {
            return null;
        }

        // The admin layout only shows the session 'error' toast —
        // validation $errors are never rendered — so a rejected
        // file must come back as a visible session error, or the
        // upload looks like it succeeded. Both checks are needed:
        // 'extensions' rejects a real spreadsheet saved as .csv,
        // 'mimes' rejects a .csv renamed to .xlsx.
        $failed = $validator->failed();

        return isset($failed['file']['Extensions']) || isset($failed['file']['Mimes'])
            ? __('Only XLSX files are supported.')
            : $validator->errors()->first('file');
    }

    protected function finish(array $result)
    {
        $message = __('Imported :created journal entries. Skipped :skipped rows.', ['created' => $result['created'], 'skipped' => $result['skipped']]);
        if (($result['updated'] ?? 0) > 0) {
            $message .= ' '.__('Updated :updated journal entries.', ['updated' => $result['updated']]);
        }
        if (($result['already_imported'] ?? 0) > 0) {
            $message .= ' '.__('Already imported :already journal entries.', ['already' => $result['already_imported']]);
        }

        $flash = self::importResultFlash($result);

        if (! empty($result['errors'])) {
            return redirect()->route('journal-entry.index')->with('success', $message)->with('journal_import_result', $flash)->with('import_errors', array_slice($result['errors'], 0, 20));
        }

        return redirect()->route('journal-entry.index')->with('success', $message)->with('journal_import_result', $flash);
    }

    /**
     * The structured result the index view renders as the import
     * report card: the counts (imported, updated, duplicates,
     * errors, skipped rows), the duplicate entries (capped at 20
     * like the error list) and the accounts missing or created.
     *
     * @param array{created: int, already_imported: int, already_imported_entries?: array, skipped: int, errors: array} $result
     */
    public static function importResultFlash(array $result): array
    {
        return [
            'created' => (int) ($result['created'] ?? 0),
            'updated' => (int) ($result['updated'] ?? 0),
            'already_imported' => (int) ($result['already_imported'] ?? 0),
            'already_imported_entries' => array_slice($result['already_imported_entries'] ?? [], 0, 20),
            'skipped' => (int) ($result['skipped'] ?? 0),
            'errors_count' => count($result['errors'] ?? []),
            'missing_accounts' => array_values($result['missing_accounts'] ?? []),
            'accounts_created' => array_values($result['accounts_created'] ?? []),
        ];
    }
}
