using ErpPos.Accounting.Domain;

namespace ErpPos.Accounting.Infrastructure;

/// <summary>
/// Default chart, Mozambique PGC-NIRF classes 1–8 (condensed to what the system posts today).
/// To be confirmed by the accountant (ACCOUNTING §4 q2); every account and mapping can be changed.
/// </summary>
internal static class SeedChart
{
    public sealed record Row(string Code, string Pt, string En, AccountClass Class, bool Control = false);

    public static readonly IReadOnlyList<Row> Rows =
    [
        new("1", "Meios monetários", "Cash and cash equivalents", AccountClass.Asset),
        new("11", "Caixa", "Cash", AccountClass.Asset),
        new("111", "Caixa geral (cofre)", "Main cash (safe)", AccountClass.Asset),
        new("112", "Caixa POS (gavetas)", "POS cash drawers", AccountClass.Asset),
        new("12", "Bancos", "Banks", AccountClass.Asset),
        new("121", "Depósitos à ordem", "Current accounts", AccountClass.Asset),
        new("13", "Outros meios monetários", "Other cash equivalents", AccountClass.Asset),
        new("131", "Carteiras móveis (M-Pesa, e-Mola)", "Mobile money wallets", AccountClass.Asset),
        new("132", "Valores em trânsito", "Cash in transit", AccountClass.Asset),
        new("133", "Cartões e pagamentos a receber", "Card and payment clearing", AccountClass.Asset),

        new("2", "Inventários e activos biológicos", "Inventories", AccountClass.Asset),
        new("26", "Mercadorias", "Goods for resale", AccountClass.Asset),
        new("261", "Mercadorias em armazém", "Goods in warehouses", AccountClass.Asset, Control: true),
        new("262", "Mercadorias em trânsito", "Goods in transit", AccountClass.Asset, Control: true),

        new("3", "Investimentos de capital", "Capital investments", AccountClass.Asset),
        new("32", "Activos tangíveis", "Tangible fixed assets", AccountClass.Asset),
        new("322", "Edifícios e outras construções", "Buildings", AccountClass.Asset, Control: true),
        new("323", "Equipamento básico", "Basic equipment", AccountClass.Asset, Control: true),
        new("324", "Equipamento de transporte", "Vehicles", AccountClass.Asset, Control: true),
        new("325", "Equipamento administrativo e informático", "Office and IT equipment", AccountClass.Asset, Control: true),
        new("329", "Outros activos tangíveis", "Other tangible assets", AccountClass.Asset, Control: true),
        new("38", "Amortizações acumuladas", "Accumulated depreciation", AccountClass.Asset),
        new("382", "Amortizações acumuladas – activos tangíveis", "Accumulated depreciation – tangible", AccountClass.Asset, Control: true),

        new("4", "Contas a receber e a pagar", "Receivables and payables", AccountClass.Asset),
        new("41", "Clientes", "Customers", AccountClass.Asset),
        new("411", "Clientes c/c", "Customers – current", AccountClass.Asset, Control: true),
        new("42", "Fornecedores", "Suppliers", AccountClass.Liability),
        new("421", "Fornecedores c/c", "Suppliers – current", AccountClass.Liability, Control: true),
        new("426", "Fornecedores de investimentos", "Suppliers of fixed assets", AccountClass.Liability),
        new("428", "Recepções por facturar", "Goods received not invoiced", AccountClass.Liability),
        new("44", "Estado", "State", AccountClass.Liability),
        new("4431", "IVA suportado", "VAT paid", AccountClass.Asset),
        new("4432", "IVA dedutível", "VAT deductible", AccountClass.Asset),
        new("4433", "IVA liquidado", "VAT charged", AccountClass.Liability),
        new("4435", "IVA apuramento", "VAT settlement", AccountClass.Liability),
        new("4441", "IRPS retido – trabalho dependente", "IRPS withheld – employment", AccountClass.Liability),
        new("4451", "INSS – contribuições a pagar", "INSS contributions payable", AccountClass.Liability),
        new("45", "Outros devedores e credores", "Other debtors and creditors", AccountClass.Liability),
        new("451", "Gorjetas a entregar ao pessoal", "Tips owed to staff", AccountClass.Liability),
        new("452", "Adiantamentos ao pessoal", "Staff advances", AccountClass.Asset),
        new("453", "Remunerações a pagar ao pessoal", "Salaries payable", AccountClass.Liability),
        new("454", "Outros descontos ao pessoal a entregar", "Other payroll deductions payable", AccountClass.Liability),
        new("459", "Transitória – vendas POS", "POS sales clearing", AccountClass.Liability),

        new("5", "Capital próprio", "Equity", AccountClass.Equity),
        new("51", "Capital social", "Share capital", AccountClass.Equity),
        new("59", "Resultados transitados", "Retained earnings", AccountClass.Equity),
        new("591", "Saldos de abertura", "Opening balances", AccountClass.Equity),
        new("592", "Resultados transitados (exercícios anteriores)", "Retained earnings (prior years)", AccountClass.Equity),

        new("6", "Gastos e perdas", "Expenses", AccountClass.Expense),
        new("61", "Custo dos inventários vendidos e consumidos", "Cost of goods sold", AccountClass.Expense),
        new("611", "Mercadorias", "Goods sold", AccountClass.Expense),
        new("62", "Fornecimentos e serviços de terceiros", "Supplies and services", AccountClass.Expense),
        new("621", "Despesas pagas pela caixa", "Expenses paid from the till", AccountClass.Expense),
        new("622", "Consumo interno", "Internal consumption", AccountClass.Expense),
        new("623", "Fornecimentos e serviços diversos", "Supplies and services (bought)", AccountClass.Expense),
        new("63", "Gastos com o pessoal", "Staff costs", AccountClass.Expense),
        new("631", "Remunerações do pessoal", "Salaries and wages", AccountClass.Expense),
        new("635", "Encargos sobre remunerações", "Social charges on salaries", AccountClass.Expense),
        new("66", "Amortizações do exercício", "Depreciation", AccountClass.Expense),
        new("662", "Amortizações – activos tangíveis", "Depreciation – tangible assets", AccountClass.Expense),
        new("68", "Outros gastos e perdas", "Other expenses", AccountClass.Expense),
        new("681", "Perdas em inventários (quebras)", "Stock losses", AccountClass.Expense),
        new("682", "Quebras de caixa", "Cash shortages", AccountClass.Expense),
        new("683", "Diferenças de inventário (contagem)", "Stock count shortages", AccountClass.Expense),
        new("684", "Perdas na alienação de activos", "Loss on disposal of assets", AccountClass.Expense),
        new("688", "Outros gastos", "Other expenses", AccountClass.Expense),

        new("7", "Rendimentos e ganhos", "Income", AccountClass.Income),
        new("71", "Vendas", "Sales", AccountClass.Income),
        new("711", "Vendas de mercadorias", "Sales of goods", AccountClass.Income),
        new("712", "Vendas – restauração", "Restaurant sales", AccountClass.Income),
        new("72", "Prestação de serviços", "Services", AccountClass.Income),
        new("721", "Serviços prestados", "Services rendered", AccountClass.Income),
        new("78", "Outros rendimentos e ganhos", "Other income", AccountClass.Income),
        new("781", "Ganhos em inventários (contagem)", "Stock count surpluses", AccountClass.Income),
        new("782", "Sobras de caixa", "Cash overages", AccountClass.Income),
        new("784", "Ganhos na alienação de activos", "Gain on disposal of assets", AccountClass.Income),
        new("788", "Outros rendimentos", "Other income", AccountClass.Income),

        new("8", "Resultados", "Results", AccountClass.Equity),
        new("88", "Resultado líquido do período", "Net result for the period", AccountClass.Equity),
    ];

    /// <summary>The parent is the longest other code that starts this one.</summary>
    public static string? ParentOf(string code) =>
        Rows.Where(r => r.Code.Length < code.Length && code.StartsWith(r.Code, StringComparison.Ordinal))
            .OrderByDescending(r => r.Code.Length).FirstOrDefault()?.Code;
}
