<?php

namespace App\Services\PosSync;

/** An event that can't be applied as sent: answered "rejected" so the Hub quarantines it (never lost). */
class PosSyncRejected extends \RuntimeException
{
}
