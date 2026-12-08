<?php

use Illuminate\Http\Request;
use Illuminate\Support\Facades\Route;
use App\Http\Controllers\ApiController;
use App\Http\Controllers\PosPrinterAgentApiController;
/*
|--------------------------------------------------------------------------
| API Routes
|--------------------------------------------------------------------------
|
| Here is where you can register API routes for your application. These
| routes are loaded by the RouteServiceProvider within a group which
| is assigned the "api" middleware group. Enjoy building your API!
|
*/
Route::post('login', [ApiController::class, 'login']);

// Printer agent — no login; agent connects with ERP Base URL + branch only.
Route::get('printer-agent/branches', [PosPrinterAgentApiController::class, 'branches']);
Route::post('printer-agent/pair-status', [PosPrinterAgentApiController::class, 'pairStatus']);
Route::post('printer-agent/heartbeat', [PosPrinterAgentApiController::class, 'heartbeat']);
Route::get('printer-agent/logo', [PosPrinterAgentApiController::class, 'logo']);
Route::post('printer-agent/printers', [PosPrinterAgentApiController::class, 'syncPrinters']);
Route::get('printer-agent/jobs', [PosPrinterAgentApiController::class, 'jobs']);
Route::post('printer-agent/jobs/{id}/ack', [PosPrinterAgentApiController::class, 'ack']);

Route::group(['middleware' => ['auth:sanctum']], function () {

    Route::post('logout', [ApiController::class, 'logout']);
    Route::get('get-projects', [ApiController::class, 'getProjects']);
    Route::post('add-tracker', [ApiController::class, 'addTracker']);
    Route::post('stop-tracker', [ApiController::class, 'stopTracker']);
    Route::post('upload-photos', [ApiController::class, 'uploadImage']);
});

// ERP SAAS CASHIER APP — a shop's Server PC (hub) pairs with the company and downloads POS data.
Route::prefix('pos-sync/v1')->group(function () {
    Route::post('hubs/pair', [\App\Http\Controllers\Api\PosSync\PosSyncController::class, 'pair'])->middleware('throttle:10,1');
    Route::post('hubs/pair-login', [\App\Http\Controllers\Api\PosSync\PosSyncController::class, 'pairLogin'])->middleware('throttle:5,1');

    Route::middleware(['pos.hub', 'throttle:600,1'])->group(function () {
        Route::post('hubs/heartbeat', [\App\Http\Controllers\Api\PosSync\PosSyncController::class, 'heartbeat']);
        Route::get('bootstrap', [\App\Http\Controllers\Api\PosSync\PosSyncController::class, 'bootstrap']);
        Route::get('changes', [\App\Http\Controllers\Api\PosSync\PosSyncController::class, 'changes']);
        Route::get('ids', [\App\Http\Controllers\Api\PosSync\PosSyncController::class, 'ids']);
        Route::get('stock', [\App\Http\Controllers\Api\PosSync\PosSyncController::class, 'stock']);
        Route::post('push', [\App\Http\Controllers\Api\PosSync\PosSyncController::class, 'push']);
        Route::post('auth/verify', [\App\Http\Controllers\Api\PosSync\PosSyncController::class, 'verify'])->middleware('throttle:30,1');
    });
});
