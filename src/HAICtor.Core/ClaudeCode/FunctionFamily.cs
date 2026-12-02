namespace HAICtor.Core.ClaudeCode;

/// <summary>Famille de fonctions de HAICtor qui lisent ce que Claude Code écrit : l'alerte de changement de Claude Code dit laquelle est touchée.</summary>
public enum FunctionFamily
{
    StatusLine,
    Questions,
    Rewind,
    Permissions,
    Activity,
    History,
    Statistics,
    Extensions,
    Account,
    Other,
}

/// <summary>Libellés des familles de fonctions.</summary>
public static class FunctionFamilies
{
    /// <summary>Libellé de la famille, clé de traduction (anglais).</summary>
    public static string Label(FunctionFamily family) => family switch
    {
        FunctionFamily.StatusLine => "Status bar",
        FunctionFamily.Questions => "Questions and menus",
        FunctionFamily.Rewind => "Rewind",
        FunctionFamily.Permissions => "Permissions",
        FunctionFamily.Activity => "Session activity and state",
        FunctionFamily.History => "Session history",
        FunctionFamily.Statistics => "Statistics",
        FunctionFamily.Extensions => "Extensions",
        FunctionFamily.Account => "Account and usage",
        _ => "Other",
    };
}
