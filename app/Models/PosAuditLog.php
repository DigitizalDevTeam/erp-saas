<?php

namespace App\Models;

use Illuminate\Database\Eloquent\Model;

class PosAuditLog extends Model
{
    const ACTION_OPEN_TABLE = 'open_table';
    const ACTION_CLOSE_TABLE = 'close_table';
    const ACTION_SEND_ORDER = 'send_order';
    const ACTION_TRANSFER_ITEMS = 'transfer_items';
    const ACTION_CANCEL_ORDER = 'cancel_order';
    const ACTION_DISCOUNT = 'discount';
    const ACTION_CASH_DROP = 'cash_drop';
    const ACTION_CASH_IN = 'cash_in';
    const ACTION_CASH_OUT_EXPENSE = 'cash_out_expense';
    const ACTION_CLOSE_SHIFT = 'close_shift';
    const ACTION_REOPEN_TABLE = 'reopen_table';
    const ACTION_REFUND = 'refund';
    const ACTION_VOID_LINE = 'void_line';
    const ACTION_DELETE_LINE = 'delete_line';
    const ACTION_NEGATIVE_STOCK = 'negative_stock_sale';
    const ACTION_SWITCH_USER = 'switch_user';
    const ACTION_MOVE_TABLE = 'move_table';
    const ACTION_JOIN_TABLES = 'join_tables';
    const ACTION_SPLIT_BILL = 'split_bill';
    const ACTION_TRANSFER_TABLES = 'transfer_tables';
    const ACTION_PAYMENT_SHIFT = 'payment_shift';
    const ACTION_RECOVER_LINE = 'recover_line';
    const ACTION_RECOVER_PAYMENT = 'recover_payment';

    protected $fillable = [
        'created_by',
        'user_id',
        'action',
        'subject_type',
        'subject_id',
        'description',
        'meta',
        'ip',
    ];

    protected $casts = [
        'meta' => 'array',
    ];

    /**
     * Every action with its label, for the audit log filter.
     */
    public static function actionLabels(): array
    {
        return [
            self::ACTION_OPEN_TABLE => __('Open table'),
            self::ACTION_CLOSE_TABLE => __('Close table'),
            self::ACTION_REOPEN_TABLE => __('Reopen table'),
            self::ACTION_MOVE_TABLE => __('Move table'),
            self::ACTION_JOIN_TABLES => __('Join tables'),
            self::ACTION_TRANSFER_TABLES => __('Transfer tables'),
            self::ACTION_TRANSFER_ITEMS => __('Transfer items'),
            self::ACTION_SPLIT_BILL => __('Split bill'),
            self::ACTION_SEND_ORDER => __('Send order'),
            self::ACTION_CANCEL_ORDER => __('Cancel order'),
            self::ACTION_VOID_LINE => __('Void line'),
            self::ACTION_DELETE_LINE => __('Delete line'),
            self::ACTION_NEGATIVE_STOCK => __('Negative stock sale'),
            self::ACTION_DISCOUNT => __('Discount'),
            self::ACTION_REFUND => __('Refund'),
            self::ACTION_CASH_DROP => __('Cash drop'),
            self::ACTION_CASH_IN => __('Cash in'),
            self::ACTION_CASH_OUT_EXPENSE => __('Cash out expense'),
            self::ACTION_PAYMENT_SHIFT => __('Payment on another shift'),
            self::ACTION_RECOVER_LINE => __('Recovered line'),
            self::ACTION_RECOVER_PAYMENT => __('Recovered payment'),
            self::ACTION_CLOSE_SHIFT => __('Close shift'),
            self::ACTION_SWITCH_USER => __('Switch user'),
        ];
    }

    /**
     * Description for display. Entries are stored already translated, and
     * older Portuguese entries used wrong wording ("Tabela" for a restaurant
     * table, "ações" for stock); show the corrected wording without
     * changing the stored record.
     */
    public function displayDescription(): string
    {
        $text = (string) ($this->description ?? '');

        return strtr($text, [
            'Venda de ações negativas autorizada pelo gestor' => 'Venda com stock negativo autorizada pelo gestor',
            'Tabela aberta' => 'Mesa aberta',
            'Tabela movida' => 'Mesa movida',
            'Tabelas unidas' => 'Mesas unidas',
            'Itens transferidos entre tabelas' => 'Itens transferidos entre mesas',
            'Usuário PDV desconectado' => 'Utilizador PDV desconectado',
            'Fatura dividida por itens' => 'Conta dividida por itens',
            'pos.split_bill_item_based' => 'Conta dividida por itens',
        ]);
    }

    public function user()
    {
        return $this->belongsTo(User::class, 'user_id', 'id');
    }
}
