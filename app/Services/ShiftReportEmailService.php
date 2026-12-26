<?php

namespace App\Services;

use App\Mail\PosEodReportMail;
use App\Models\PosShift;
use App\Models\Utility;
use App\Support\LoggedMail;
use App\Support\MailConfig;
use Barryvdh\DomPDF\Facade\Pdf;

/**
 * Emails the shift report (A4 PDF) to the addresses in
 * Settings > Email > "Shift report" when a POS shift is closed.
 *
 * The shift close calls queueForShift(), which only registers the work to
 * run after the response has been sent to the browser, so the cashier's
 * screen never waits for the PDF or the mail server. A failure never
 * touches the shift: it is logged in the email log (LoggedMail) and the
 * manual "send email" button on the shift still works.
 */
class ShiftReportEmailService
{
    public const SETTING = 'pos_shift_report_emails';

    /** @return list<string> */
    public static function recipients(int $creatorId): array
    {
        return self::parseRecipients((string) (Utility::settingsById($creatorId)[self::SETTING] ?? ''));
    }

    /** @return list<string> Valid, unique addresses from "a@x.com, b@y.com; c@z.com". */
    public static function parseRecipients(string $raw): array
    {
        $emails = array_map('trim', preg_split('/[,\s;]+/', $raw) ?: []);

        return array_values(array_unique(array_filter(
            $emails,
            fn ($e) => $e !== '' && filter_var($e, FILTER_VALIDATE_EMAIL)
        )));
    }

    /**
     * Every shift-end email, after the response: the low-stock report
     * (Settings > Email > Product Low Stock By Warehouses) and the shift
     * report PDF. Used by every screen that closes a shift.
     */
    public static function afterShiftClosed(PosShift $shift): void
    {
        $shiftId = (int) $shift->id;
        app()->terminating(function () use ($shiftId) {
            $fresh = PosShift::find($shiftId);
            if ($fresh) {
                @set_time_limit(300);
                ShiftEndLowStockReportService::sendForShift($fresh);
            }
        });
        self::queueForShift($shift);
    }

    /**
     * Run after the response (the browser already has the page). Nothing is
     * registered when no address is set, so the close costs nothing then.
     */
    public static function queueForShift(PosShift $shift): void
    {
        $creatorId = (int) ($shift->created_by ?? 0);
        if ($creatorId <= 0 || self::recipients($creatorId) === []) {
            return;
        }
        $shiftId = (int) $shift->id;
        app()->terminating(function () use ($shiftId) {
            $shift = PosShift::find($shiftId);
            if ($shift) {
                self::sendForShift($shift);
            }
        });
    }

    /** @return array{sent: int, failed: int} */
    public static function sendForShift(PosShift $shift): array
    {
        $sent = 0;
        $failed = 0;
        try {
            $creatorId = (int) ($shift->created_by ?? 0);
            $emails = $creatorId > 0 ? self::recipients($creatorId) : [];
            if ($emails === []) {
                return ['sent' => 0, 'failed' => 0];
            }

            @set_time_limit(300);
            try {
                MailConfig::apply($creatorId);
            } catch (\Throwable $e) {
            }

            $data = app(PosShiftReportService::class)->fullShiftReportData($shift, $creatorId);
            $pdf = Pdf::loadView('pos_shift.report_pdf_a4', $data)->setPaper('a4', 'portrait')->output();

            $shift->loadMissing(['branch', 'user']);
            $branch = $shift->branch->name ?? __('Branch');
            $subject = __('Shift Report') . ' #' . $shift->id . ' — ' . $branch;
            $body = implode("\n", [
                __('A POS shift has been closed. The shift report is attached as a PDF.'),
                '',
                __('Shift') . ': #' . $shift->id,
                __('Branch') . ': ' . $branch,
                __('User') . ': ' . ($shift->user->name ?? '-'),
                __('Opened At') . ': ' . ($shift->opened_at ? $shift->opened_at->format('Y-m-d H:i') : '-'),
                __('Closed At') . ': ' . ($shift->closed_at ? $shift->closed_at->format('Y-m-d H:i') : '-'),
                __('Sales Total') . ': ' . number_format((float) ($shift->sales_total ?? 0), 2),
                __('Difference') . ': ' . number_format((float) ($shift->difference ?? 0), 2),
            ]);
            $fileName = 'Shift_Report_' . $shift->id . '.pdf';

            foreach ($emails as $addr) {
                try {
                    LoggedMail::send($addr, new PosEodReportMail($subject, $body, $pdf, $fileName), [
                        'source' => 'pos_shift_report_pdf',
                        'subject' => $subject,
                        'created_by' => $creatorId,
                    ]);
                    $sent++;
                } catch (\Throwable $e) {
                    $failed++;
                }
            }
        } catch (\Throwable $e) {
            report($e);
            $failed = max($failed, 1);
        }

        return ['sent' => $sent, 'failed' => $failed];
    }
}
