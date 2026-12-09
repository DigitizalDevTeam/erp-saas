using System.Globalization;

namespace ErpPos.ServerTray;

/// <summary>The tray's few texts in English and Portuguese (follows the Windows display language).</summary>
internal static class Texts
{
    public const string AppName = "ERP SAAS CASHIER APP";

    private static readonly bool Pt = CultureInfo.CurrentUICulture.TwoLetterISOLanguageName == "pt";

    private static readonly Dictionary<string, (string En, string Pt)> All = new()
    {
        ["Server"] = ("Server", "Servidor"),
        ["Running"] = ("Running", "A funcionar"),
        ["Busy"] = ("Starting / stopping…", "A iniciar / parar…"),
        ["Stopped"] = ("Stopped", "Parado"),
        ["NotInstalled"] = ("Not installed on this PC", "Não instalado neste PC"),
        ["NotAnswering"] = ("Not answering", "Não responde"),
        ["Open"] = ("Open Server Manager", "Abrir gestor do servidor"),
        ["Start"] = ("Start", "Iniciar"),
        ["Stop"] = ("Stop", "Parar"),
        ["Restart"] = ("Restart", "Reiniciar"),
        ["OpenApp"] = ("Open cashier app", "Abrir app de caixa"),
        ["AutoStart"] = ("Start with Windows", "Iniciar com o Windows"),
        ["Exit"] = ("Close this icon", "Fechar este ícone"),
        ["Manager"] = ("Server Manager", "Gestor do servidor"),
        ["ServerService"] = ("Server service", "Serviço do servidor"),
        ["DatabaseService"] = ("Database service", "Serviço da base de dados"),
        ["Api"] = ("Server answers", "Servidor responde"),
        ["Name"] = ("Server name", "Nome do servidor"),
        ["Version"] = ("Version", "Versão"),
        ["Port"] = ("Port", "Porta"),
        ["Addresses"] = ("Addresses (for other PCs)", "Endereços (para outros PCs)"),
        ["Since"] = ("Running since", "A funcionar desde"),
        ["Logs"] = ("Open logs folder", "Abrir pasta de registos"),
        ["Data"] = ("Open data folder", "Abrir pasta de dados"),
        ["Refresh"] = ("Refresh", "Actualizar"),
        ["DevServer"] = ("Development server (not a Windows service): start and stop it where it runs.",
            "Servidor de desenvolvimento (não é um serviço do Windows): inicie e pare-o onde corre."),
        ["NotInstalledHint"] = ("This PC is not the server. Install the app with the Server PC option to run the server here.",
            "Este PC não é o servidor. Instale a app com a opção PC Servidor para correr o servidor aqui."),
        ["AdminHint"] = ("Start, stop and restart need an administrator: Windows will ask.",
            "Iniciar, parar e reiniciar precisam de um administrador: o Windows vai pedir."),
        ["ActionFailed"] = ("The action was cancelled or failed.", "A acção foi cancelada ou falhou."),
        ["StoppedBalloon"] = ("The server stopped. Tills can't save sales until it runs again.",
            "O servidor parou. As caixas não podem guardar vendas até voltar a funcionar."),
        ["RunningBalloon"] = ("The server is running.", "O servidor está a funcionar."),
        ["ConfirmStop"] = ("Stop the server? Every till and production screen loses its connection until it is started again.",
            "Parar o servidor? Todas as caixas e ecrãs de produção perdem a ligação até ser iniciado de novo."),
        ["Ms"] = ("ms", "ms"),
        ["Yes"] = ("Yes", "Sim"),
        ["No"] = ("No", "Não"),
    };

    public static string T(string key) => All.TryGetValue(key, out var t) ? (Pt ? t.Pt : t.En) : key;

    public static string StateText(ServerState state) => T(state.ToString());
}
