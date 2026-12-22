namespace BetterClipboard.Core.TextView;

public enum TextLanguage
{
    Markdown = 0,

    PlainText,

    Xml,

    Html,

    Json,

    Yaml,

    Ini,

    CSharp,

    Java,

    Kotlin,

    JavaScript,

    TypeScript,

    Python,

    Ruby,

    Php,

    Go,

    Rust,

    Cpp,

    PowerShell,

    Shell,

    Batch,

    Sql,

    Css,

    Diff,
}

public static class TextLanguages
{
    private static readonly Dictionary<string, TextLanguage> FenceWords = new(StringComparer.OrdinalIgnoreCase)
    {
        ["md"] = TextLanguage.Markdown, ["markdown"] = TextLanguage.Markdown,
        ["text"] = TextLanguage.PlainText, ["txt"] = TextLanguage.PlainText, ["plain"] = TextLanguage.PlainText,
        ["plaintext"] = TextLanguage.PlainText, ["console"] = TextLanguage.PlainText, ["output"] = TextLanguage.PlainText,
        ["xml"] = TextLanguage.Xml, ["xaml"] = TextLanguage.Xml, ["svg"] = TextLanguage.Xml, ["csproj"] = TextLanguage.Xml,
        ["xsd"] = TextLanguage.Xml, ["xsl"] = TextLanguage.Xml, ["xslt"] = TextLanguage.Xml, ["plist"] = TextLanguage.Xml,
        ["html"] = TextLanguage.Html, ["htm"] = TextLanguage.Html, ["xhtml"] = TextLanguage.Html, ["vue"] = TextLanguage.Html,
        ["json"] = TextLanguage.Json, ["jsonc"] = TextLanguage.Json, ["json5"] = TextLanguage.Json, ["jsonl"] = TextLanguage.Json,
        ["yaml"] = TextLanguage.Yaml, ["yml"] = TextLanguage.Yaml,
        ["ini"] = TextLanguage.Ini, ["toml"] = TextLanguage.Ini, ["cfg"] = TextLanguage.Ini, ["conf"] = TextLanguage.Ini,
        ["properties"] = TextLanguage.Ini, ["editorconfig"] = TextLanguage.Ini, ["gitconfig"] = TextLanguage.Ini,
        ["cs"] = TextLanguage.CSharp, ["csharp"] = TextLanguage.CSharp, ["c#"] = TextLanguage.CSharp,
        ["java"] = TextLanguage.Java,
        ["kotlin"] = TextLanguage.Kotlin, ["kt"] = TextLanguage.Kotlin, ["kts"] = TextLanguage.Kotlin,
        ["js"] = TextLanguage.JavaScript, ["javascript"] = TextLanguage.JavaScript, ["jsx"] = TextLanguage.JavaScript,
        ["mjs"] = TextLanguage.JavaScript, ["cjs"] = TextLanguage.JavaScript, ["node"] = TextLanguage.JavaScript,
        ["ts"] = TextLanguage.TypeScript, ["typescript"] = TextLanguage.TypeScript, ["tsx"] = TextLanguage.TypeScript,
        ["py"] = TextLanguage.Python, ["python"] = TextLanguage.Python, ["python3"] = TextLanguage.Python, ["py3"] = TextLanguage.Python,
        ["rb"] = TextLanguage.Ruby, ["ruby"] = TextLanguage.Ruby,
        ["php"] = TextLanguage.Php,
        ["go"] = TextLanguage.Go, ["golang"] = TextLanguage.Go,
        ["rs"] = TextLanguage.Rust, ["rust"] = TextLanguage.Rust,
        ["c"] = TextLanguage.Cpp, ["h"] = TextLanguage.Cpp, ["cpp"] = TextLanguage.Cpp, ["c++"] = TextLanguage.Cpp,
        ["cc"] = TextLanguage.Cpp, ["cxx"] = TextLanguage.Cpp, ["hpp"] = TextLanguage.Cpp, ["objc"] = TextLanguage.Cpp,
        ["ps1"] = TextLanguage.PowerShell, ["powershell"] = TextLanguage.PowerShell, ["pwsh"] = TextLanguage.PowerShell,
        ["psm1"] = TextLanguage.PowerShell, ["ps"] = TextLanguage.PowerShell,
        ["sh"] = TextLanguage.Shell, ["bash"] = TextLanguage.Shell, ["shell"] = TextLanguage.Shell, ["zsh"] = TextLanguage.Shell,
        ["shellscript"] = TextLanguage.Shell, ["fish"] = TextLanguage.Shell, ["ksh"] = TextLanguage.Shell,
        ["bat"] = TextLanguage.Batch, ["batch"] = TextLanguage.Batch, ["cmd"] = TextLanguage.Batch, ["dos"] = TextLanguage.Batch,
        ["sql"] = TextLanguage.Sql, ["mysql"] = TextLanguage.Sql, ["postgres"] = TextLanguage.Sql, ["postgresql"] = TextLanguage.Sql,
        ["sqlite"] = TextLanguage.Sql, ["tsql"] = TextLanguage.Sql, ["plsql"] = TextLanguage.Sql,
        ["css"] = TextLanguage.Css, ["scss"] = TextLanguage.Css, ["sass"] = TextLanguage.Css, ["less"] = TextLanguage.Css,
        ["diff"] = TextLanguage.Diff, ["patch"] = TextLanguage.Diff, ["udiff"] = TextLanguage.Diff,
    };

    /// <returns>Null for no word or an unknown one.</returns>
    public static TextLanguage? FromFenceInfo(string? info)
    {
        if (string.IsNullOrWhiteSpace(info))
        {
            return null;
        }

        // The first word only: "js title=app.js", "python {linenos}" and "{.python}" all name their language first.
        var word = info.Trim().TrimStart('{', '.').Split([' ', '\t', ',', '{', '}'], 2, StringSplitOptions.RemoveEmptyEntries).FirstOrDefault();
        return word is not null && FenceWords.TryGetValue(word, out var language) ? language : null;
    }
}
