<?php

namespace App\Models;

use Illuminate\Database\Eloquent\Model;

class Termination extends Model
{
    protected $fillable = [
        'employee_id',
        'notice_date',
        'termination_date',
        'termination_type',
        'description',
        'created_by',
    ];

    /**
     * Deactivate employees (and their logins) of a company whose termination
     * date has arrived. Recording a termination used to change nothing, so a
     * dismissed worker stayed in the lists and could still log in. There is
     * no scheduler on the server, so this runs when terminations are saved
     * and when the employee list / payroll is opened.
     */
    public static function applyDue(int $creatorId): int
    {
        $employeeIds = static::where('created_by', $creatorId)
            ->whereDate('termination_date', '<=', date('Y-m-d'))
            ->pluck('employee_id')->unique()->all();
        if ($employeeIds === []) {
            return 0;
        }

        $employees = Employee::where('created_by', $creatorId)
            ->whereIn('id', $employeeIds)->where('is_active', 1)->get(['id', 'user_id']);
        foreach ($employees as $employee) {
            Employee::where('id', $employee->id)->update(['is_active' => 0]);
            if ($employee->user_id) {
                User::where('id', $employee->user_id)->where('created_by', $creatorId)->update(['is_active' => 0]);
            }
        }

        return $employees->count();
    }

    /** A termination entered by mistake was removed: the employee works again. */
    public static function reactivateIfNoneDue(int $employeeId, int $creatorId): void
    {
        $stillDue = static::where('created_by', $creatorId)->where('employee_id', $employeeId)
            ->whereDate('termination_date', '<=', date('Y-m-d'))->exists();
        if ($stillDue) {
            return;
        }
        $employee = Employee::where('created_by', $creatorId)->find($employeeId);
        if ($employee && ! $employee->is_active) {
            Employee::where('id', $employee->id)->update(['is_active' => 1]);
            if ($employee->user_id) {
                User::where('id', $employee->user_id)->where('created_by', $creatorId)->update(['is_active' => 1]);
            }
        }
    }

    public function terminationType()
    {
        return $this->hasOne('App\Models\TerminationType', 'id', 'termination_type');
    }

    public function employee()
    {
        return $this->hasOne('App\Models\Employee', 'id', 'employee_id');
    }
}
