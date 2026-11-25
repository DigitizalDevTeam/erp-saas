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
    };

    public static string Get(string key, string language) =>
        Words.TryGetValue(key, out var w) ? (language == "en" ? w.En : w.Pt) : key;
}
