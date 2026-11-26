namespace ErpPos.Platform.Documents;

/// <summary>
/// Fixed words printed on documents, in the company document language (pt / en). Documents print
/// in the document language, not the user's UI language (AUDIT E6).
/// </summary>
public static class DocText
{
    private static readonly Dictionary<string, (string En, string Pt)> Words = new()
    {
        ["taxNumber"] = ("Tax no.", "NUIT"),
        ["page"] = ("Page", "Página"),
        ["of"] = ("of", "de"),
        ["date"] = ("Date", "Data"),
        ["number"] = ("Number", "Número"),
        ["customer"] = ("Customer", "Cliente"),
        ["description"] = ("Description", "Descrição"),
        ["qty"] = ("Qty", "Qtd"),
        ["unitPrice"] = ("Unit price", "Preço unit."),
        ["tax"] = ("Tax", "IVA"),
        ["total"] = ("Total", "Total"),
        ["subtotal"] = ("Subtotal", "Subtotal"),
        ["taxTotal"] = ("Tax", "IVA"),
        ["grandTotal"] = ("Total to pay", "Total a pagar"),
        ["paid"] = ("Paid", "Pago"),
        ["change"] = ("Change", "Troco"),
        ["cashier"] = ("Cashier", "Operador"),
        ["sample"] = ("SAMPLE — not a valid document", "EXEMPLO — documento sem validade"),
        ["invoice"] = ("Invoice", "Factura"),
        ["receipt"] = ("Receipt", "Recibo"),
        ["thanks"] = ("Thank you!", "Obrigado pela preferência!"),

        // inventory
        ["stockList"] = ("Stock list", "Lista de stock"),
        ["warehouse"] = ("Warehouse", "Armazém"),
        ["allWarehouses"] = ("All warehouses", "Todos os armazéns"),
        ["code"] = ("Code", "Código"),
        ["product"] = ("Product", "Produto"),
        ["variant"] = ("Variant", "Variante"),
        ["unit"] = ("Unit", "Unid."),
        ["avgCost"] = ("Avg. cost", "Custo médio"),
        ["value"] = ("Value", "Valor"),
        ["lot"] = ("Lot", "Lote"),
        ["expiry"] = ("Expiry", "Validade"),
        ["serials"] = ("Serials", "N.º de série"),
        ["unitCost"] = ("Unit cost", "Custo unit."),
        ["note"] = ("Note", "Observações"),
        ["reason"] = ("Reason", "Motivo"),
        ["witness"] = ("Witness", "Testemunha"),
        ["filter"] = ("Filter", "Filtro"),
        ["printedAt"] = ("Printed", "Impresso em"),
        ["voided"] = ("VOIDED", "ANULADO"),
        ["receipt_0"] = ("Opening stock", "Stock inicial"),
        ["receipt_1"] = ("Stock receipt", "Entrada de stock"),
        ["adjustment_0"] = ("Stock loss", "Quebra de stock"),
        ["adjustment_1"] = ("Stock write-off", "Abate de stock"),
        ["adjustment_2"] = ("Stock correction", "Correcção de stock"),
        ["adjustment_3"] = ("Internal use", "Consumo interno"),
        ["transferNote"] = ("Transfer note", "Guia de transferência"),
        ["from"] = ("From", "Origem"),
        ["to"] = ("To", "Destino"),
        ["status"] = ("Status", "Estado"),
        ["transfer_0"] = ("Draft", "Rascunho"),
        ["transfer_1"] = ("In transit", "Em trânsito"),
        ["transfer_2"] = ("Received", "Recebida"),
        ["transfer_3"] = ("Cancelled", "Cancelada"),
        ["sent"] = ("Sent", "Enviado"),
        ["received"] = ("Received", "Recebido"),
        ["difference"] = ("Difference", "Diferença"),
        ["countSheet"] = ("Count sheet", "Folha de contagem"),
        ["countResult"] = ("Count result", "Resultado da contagem"),
        ["system"] = ("System", "Sistema"),
        ["counted"] = ("Counted", "Contado"),
        ["countedBy"] = ("Counted by", "Contado por"),
        ["checkedBy"] = ("Checked by", "Conferido por"),
        ["dispatchedBy"] = ("Dispatched by", "Expedido por"),
        ["receivedBy"] = ("Received by", "Recebido por"),
        ["issuedBy"] = ("Issued by", "Emitido por"),
        ["authorizedBy"] = ("Authorized by", "Autorizado por"),
        ["signature"] = ("Name and signature", "Nome e assinatura"),
        ["lines"] = ("Lines", "Linhas"),
    };

    public static string Get(string key, string language) =>
        Words.TryGetValue(key, out var w) ? (language == "en" ? w.En : w.Pt) : key;
}
