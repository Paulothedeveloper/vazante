using System.Globalization;

namespace Vazante.App;

/// <summary>Textos em pt-BR, en, es, fr, de (nesta ordem). Numeros e datas pela cultura do idioma escolhido.</summary>
internal static class Loc
{
    public static readonly string[] Languages = ["pt-BR", "en", "es", "fr", "de"];
    static readonly string[] Cultures = ["pt-BR", "en-US", "es-ES", "fr-FR", "de-DE"];

    static int index = 1;
    public static CultureInfo Culture { get; private set; } = CultureInfo.GetCultureInfo("en-US");
    public static string Language => Languages[index];

    /// <summary>Chaves pedidas e nao encontradas; o teste de interface exige que fique vazio.</summary>
    public static readonly HashSet<string> Missing = [];

    public static event Action? Changed;

    public static void Set(string language)
    {
        var i = Array.FindIndex(Languages, l => l.Equals(language, StringComparison.OrdinalIgnoreCase) || l.Split('-')[0] == language.Split('-')[0]);
        index = i < 0 ? 1 : i;
        Culture = CultureInfo.GetCultureInfo(Cultures[index]);
        // Mensagens do proprio WPF (itens do menu de texto) seguem o mesmo idioma.
        CultureInfo.CurrentUICulture = CultureInfo.DefaultThreadCurrentUICulture = Culture;
        Changed?.Invoke();
    }

    public static string T(string key, params object[] args)
    {
        if (!Strings.All.TryGetValue(key, out var texts))
        {
            Missing.Add(key);
            return "??" + key;
        }
        return args.Length == 0 ? texts[index] : string.Format(Culture, Plural(texts[index], args), args);
    }

    // {0|arquivo|arquivos} escolhe pela quantidade do argumento 0. Em frances, zero tambem e singular.
    static string Plural(string text, object[] args) => System.Text.RegularExpressions.Regex.Replace(text, @"\{(\d)\|([^|}]*)\|([^}]*)\}", m =>
    {
        var count = Convert.ToString(args[m.Groups[1].Value[0] - '0'], Culture);
        return m.Groups[count == "1" || (count == "0" && Language == "fr") ? 2 : 3].Value;
    });

    /// <summary>Codigo de motivo do motor. Desconhecido: frase generica (o detalhe vai para o registro).</summary>
    public static string Reason(string code) =>
        Strings.All.ContainsKey("r." + code) ? T("r." + code)
        : code.StartsWith("erro ", StringComparison.Ordinal) ? T("r.erro", code[5..])
        : T("r.erro inesperado");

    public static string Bytes(long bytes)
    {
        string[] units = ["B", "KB", "MB", "GB", "TB"];
        double v = bytes;
        var u = 0;
        while (v >= 1023.95 && u < units.Length - 1) { v /= 1024; u++; } // 1023,95 ja arredondaria para "1.024,0"
        return v.ToString(u == 0 ? "N0" : "N1", Culture) + " " + units[u]; // espaco fixo: numero e unidade nao se separam na quebra
    }

    public static string Number(long n) => n.ToString("N0", Culture);

    public static string Date(DateTime utc) => utc.ToLocalTime().ToString("g", Culture);
}
