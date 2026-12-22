using System.Collections.Frozen;

namespace BetterClipboard.Core.TextView;

/// <summary>Programming languages and shells: one walk, with a table for each language.</summary>
public static partial class SyntaxHighlighter
{
    private sealed class LexerSpec
    {
        public string[] LineComments { get; init; } = [];

        public bool HashCommentAtWordStart { get; init; }

        public (string Open, string Close)[] BlockComments { get; init; } = [];

        public string Quotes { get; init; } = "\"'";

        public char Escape { get; init; } = '\\';

        public bool DoubledQuotes { get; init; }

        public string MultilineQuotes { get; init; } = string.Empty;

        public bool TripleQuotes { get; init; }

        public string StringPrefixes { get; init; } = string.Empty;

        public bool VerbatimStrings { get; init; }

        public bool HereStrings { get; init; }

        public FrozenSet<string> Keywords { get; init; } = FrozenSet<string>.Empty;

        public FrozenSet<string> Types { get; init; } = FrozenSet<string>.Empty;

        public FrozenSet<string> Literals { get; init; } = FrozenSet<string>.Empty;

        public FrozenSet<string> Builtins { get; init; } = FrozenSet<string>.Empty;

        public bool CaseInsensitive { get; init; }

        public string VariableSigils { get; init; } = string.Empty;

        public char AnnotationSigil { get; init; }

        public bool HashPreprocessor { get; init; }

        public bool RustAttributes { get; init; }

        public bool PascalCaseTypes { get; init; }

        public bool CallsAreFunctions { get; init; }

        public bool BangMacros { get; init; }

        public bool PowerShellForms { get; init; }

        public bool CommandWords { get; init; }

        public bool BatchForms { get; init; }

        public bool RubyForms { get; init; }

        public bool Lifetimes { get; init; }

        public bool PhpTags { get; init; }
    }

    private static FrozenSet<string> Words(string words, bool ignoreCase = false) =>
        words.Split(' ', StringSplitOptions.RemoveEmptyEntries).ToFrozenSet(ignoreCase ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);

    private static readonly string[] SlashComments = ["//"];

    private static readonly (string, string)[] SlashStarComments = [("/*", "*/")];

    private const string JavaScriptKeywords =
        "break case catch class const continue debugger default delete do else export extends finally for function if import in " +
        "instanceof let new return super switch this throw try typeof var void while with yield async await of static get set from as";

    private static readonly FrozenDictionary<TextLanguage, LexerSpec> Specs = new Dictionary<TextLanguage, LexerSpec>
    {
        [TextLanguage.CSharp] = new()
        {
            LineComments = SlashComments,
            BlockComments = SlashStarComments,
            TripleQuotes = true,
            VerbatimStrings = true,
            StringPrefixes = "$",
            HashPreprocessor = true,
            PascalCaseTypes = true,
            CallsAreFunctions = true,
            Keywords = Words(
                "abstract as base break case catch checked class const continue default delegate do else enum event explicit " +
                "extern finally fixed for foreach goto if implicit in interface internal is lock namespace new operator out " +
                "override params private protected public readonly ref return sealed sizeof stackalloc static struct switch " +
                "this throw try typeof unchecked unsafe using virtual volatile while add alias and async await by descending " +
                "equals from get global group init into join let managed nameof not notnull on or orderby partial record " +
                "remove required scoped select set unmanaged value var when where with yield file"),
            Types = Words("bool byte char decimal double float int long object sbyte short string uint ulong ushort void nint nuint dynamic"),
            Literals = Words("true false null"),
        },
        [TextLanguage.Java] = new()
        {
            LineComments = SlashComments,
            BlockComments = SlashStarComments,
            TripleQuotes = true,
            AnnotationSigil = '@',
            PascalCaseTypes = true,
            CallsAreFunctions = true,
            Keywords = Words(
                "abstract assert break case catch class const continue default do else enum extends final finally for goto if " +
                "implements import instanceof interface native new package private protected public return static strictfp " +
                "super switch synchronized this throw throws transient try volatile while var record sealed permits yield"),
            Types = Words("boolean byte char double float int long short void"),
            Literals = Words("true false null"),
        },
        [TextLanguage.Kotlin] = new()
        {
            LineComments = SlashComments,
            BlockComments = SlashStarComments,
            TripleQuotes = true,
            AnnotationSigil = '@',
            PascalCaseTypes = true,
            CallsAreFunctions = true,
            Keywords = Words(
                "as break class continue do else for fun if in interface is object package return super this throw try typealias " +
                "typeof val var when while by catch constructor delegate dynamic field file finally get import init param property " +
                "receiver set setparam where actual abstract annotation companion const crossinline data enum expect external final " +
                "infix inline inner internal lateinit noinline open operator out override private protected public reified sealed " +
                "suspend tailrec vararg"),
            Literals = Words("true false null"),
        },
        [TextLanguage.JavaScript] = new()
        {
            LineComments = SlashComments,
            BlockComments = SlashStarComments,
            Quotes = "\"'`",
            MultilineQuotes = "`",
            AnnotationSigil = '@',
            PascalCaseTypes = true,
            CallsAreFunctions = true,
            Keywords = Words(JavaScriptKeywords),
            Literals = Words("true false null undefined NaN Infinity"),
            Builtins = Words("console document window require module exports process globalThis"),
        },
        [TextLanguage.TypeScript] = new()
        {
            LineComments = SlashComments,
            BlockComments = SlashStarComments,
            Quotes = "\"'`",
            MultilineQuotes = "`",
            AnnotationSigil = '@',
            PascalCaseTypes = true,
            CallsAreFunctions = true,
            Keywords = Words(JavaScriptKeywords + " interface type enum namespace declare abstract implements private protected public " +
                "readonly keyof infer is asserts satisfies override unique module global"),
            Types = Words("string number boolean any unknown never void object symbol bigint"),
            Literals = Words("true false null undefined NaN Infinity"),
            Builtins = Words("console document window require module exports process globalThis"),
        },
        [TextLanguage.Python] = new()
        {
            LineComments = ["#"],
            TripleQuotes = true,
            StringPrefixes = "rRbBfFuU",
            AnnotationSigil = '@',
            CallsAreFunctions = true,
            Keywords = Words(
                "and as assert async await break class continue def del elif else except finally for from global if import in is " +
                "lambda nonlocal not or pass raise return try while with yield match case"),
            Literals = Words("True False None self cls"),
            Builtins = Words(
                "print len range open str int float list dict set tuple bool type isinstance super enumerate zip map filter sorted " +
                "reversed min max sum abs any all input format repr hasattr getattr setattr id iter next object property " +
                "staticmethod classmethod bytes frozenset round divmod"),
        },
        [TextLanguage.Ruby] = new()
        {
            LineComments = ["#"],
            VariableSigils = "$",
            RubyForms = true,
            CallsAreFunctions = true,
            PascalCaseTypes = true,
            Keywords = Words(
                "alias and begin break case class def defined? do else elsif end ensure for if in module next not or redo rescue " +
                "retry return super then undef unless until when while yield"),
            Literals = Words("true false nil self"),
            Builtins = Words("require require_relative attr_accessor attr_reader attr_writer private protected public include extend " +
                "lambda proc puts print raise loop p"),
        },
        [TextLanguage.Php] = new()
        {
            LineComments = ["//", "#"],
            BlockComments = SlashStarComments,
            VariableSigils = "$",
            PhpTags = true,
            CallsAreFunctions = true,
            PascalCaseTypes = true,
            CaseInsensitive = true,
            Keywords = Words(
                "abstract and array as break callable case catch class clone const continue declare default do echo else elseif " +
                "empty enddeclare endfor endforeach endif endswitch endwhile extends final finally fn for foreach function global " +
                "goto if implements include include_once instanceof insteadof interface isset list match namespace new or print " +
                "private protected public readonly require require_once return static switch throw trait try unset use var while xor yield",
                ignoreCase: true),
            Literals = Words("true false null", ignoreCase: true),
        },
        [TextLanguage.Go] = new()
        {
            LineComments = SlashComments,
            BlockComments = SlashStarComments,
            Quotes = "\"'`",
            MultilineQuotes = "`",
            CallsAreFunctions = true,
            Keywords = Words(
                "break case chan const continue default defer else fallthrough for func go goto if import interface map package " +
                "range return select struct switch type var"),
            Types = Words("bool byte complex64 complex128 error float32 float64 int int8 int16 int32 int64 rune string uint uint8 uint16 uint32 uint64 uintptr any"),
            Literals = Words("true false nil iota"),
            Builtins = Words("append cap close complex copy delete imag len make new panic print println real recover"),
        },
        [TextLanguage.Rust] = new()
        {
            LineComments = SlashComments,
            BlockComments = SlashStarComments,
            Quotes = "\"'",
            MultilineQuotes = "\"",
            StringPrefixes = "bBrR",
            RustAttributes = true,
            Lifetimes = true,
            BangMacros = true,
            PascalCaseTypes = true,
            CallsAreFunctions = true,
            Keywords = Words(
                "as async await break const continue crate dyn else enum extern fn for if impl in let loop match mod move mut pub " +
                "ref return static struct super trait type unsafe use where while"),
            Types = Words("i8 i16 i32 i64 i128 isize u8 u16 u32 u64 u128 usize f32 f64 bool char str"),
            Literals = Words("true false self Self"),
        },
        [TextLanguage.Cpp] = new()
        {
            LineComments = SlashComments,
            BlockComments = SlashStarComments,
            HashPreprocessor = true,
            CallsAreFunctions = true,
            Keywords = Words(
                "alignas alignof and asm auto bitand bitor break case catch class compl concept const consteval constexpr constinit " +
                "const_cast continue co_await co_return co_yield decltype default delete do dynamic_cast else enum explicit export " +
                "extern for friend goto if inline mutable namespace new noexcept not operator or private protected public register " +
                "reinterpret_cast requires return sizeof static static_assert static_cast struct switch template this thread_local " +
                "throw try typedef typeid typename union using virtual volatile while xor"),
            Types = Words("bool char char8_t char16_t char32_t double float int long short signed unsigned void wchar_t size_t ssize_t " +
                "int8_t int16_t int32_t int64_t uint8_t uint16_t uint32_t uint64_t intptr_t uintptr_t std string vector map"),
            Literals = Words("true false nullptr NULL"),
        },
        [TextLanguage.PowerShell] = new()
        {
            LineComments = ["#"],
            BlockComments = [("<#", "#>")],
            Escape = '`',
            DoubledQuotes = true,
            MultilineQuotes = "\"'",
            HereStrings = true,
            VariableSigils = "$",
            PowerShellForms = true,
            CaseInsensitive = true,
            Keywords = Words(
                "begin break catch class continue data define do dynamicparam else elseif end enum exit filter finally for foreach " +
                "from function hidden if in param process return static switch throw trap try until using var while workflow parallel sequence",
                ignoreCase: true),
        },
        [TextLanguage.Shell] = new()
        {
            LineComments = ["#"],
            HashCommentAtWordStart = true,
            MultilineQuotes = "\"'`",
            Quotes = "\"'`",
            VariableSigils = "$",
            CommandWords = true,
            Keywords = Words(
                "if then else elif fi case esac for while until do done in function select time coproc return exit break continue " +
                "local export readonly declare typeset unset shift source alias set trap eval exec"),
        },
        [TextLanguage.Batch] = new()
        {
            Quotes = "\"",
            Escape = '\0',
            BatchForms = true,
            CommandWords = true,
            CaseInsensitive = true,
            Keywords = Words(
                "if else for do in goto call exit set setlocal endlocal echo off on not exist defined errorlevel equ neq lss leq gtr " +
                "geq shift pushd popd enabledelayedexpansion enableextensions", ignoreCase: true),
        },
        [TextLanguage.Sql] = new()
        {
            LineComments = ["--"],
            BlockComments = SlashStarComments,
            Quotes = "'\"",
            Escape = '\0',
            DoubledQuotes = true,
            MultilineQuotes = "'",
            CaseInsensitive = true,
            CallsAreFunctions = true,
            Keywords = Words(
                "select from where and or not insert into values update set delete create alter drop table view index trigger procedure " +
                "function database schema primary key foreign references unique check default constraint join inner left right full " +
                "outer cross on as distinct group by order having limit offset top union all except intersect case when then else end " +
                "exists in between like ilike is begin commit rollback transaction declare exec execute returns return if while with " +
                "recursive asc desc cascade grant revoke truncate merge using matched replace pragma autoincrement identity go use " +
                "over partition rows range preceding following current row fetch next only", ignoreCase: true),
            Types = Words("int integer bigint smallint tinyint decimal numeric float real double char varchar nvarchar nchar text ntext " +
                "date datetime datetime2 timestamp time bit boolean bool blob binary varbinary uuid uniqueidentifier json jsonb serial money", ignoreCase: true),
            Literals = Words("null true false", ignoreCase: true),
        },
    }.ToFrozenDictionary();

    private static readonly FrozenSet<string> PowerShellOperators = Words(
        "-eq -ne -gt -ge -lt -le -like -notlike -match -notmatch -replace -contains -notcontains -in -notin -and -or -not -xor " +
        "-band -bor -bxor -bnot -shl -shr -is -isnot -as -split -join -f -ieq -ine -ilike -imatch -ireplace -ceq -cne -clike -cmatch -creplace",
        ignoreCase: true);

    private static LexerSpec? SpecOf(TextLanguage language) => Specs.GetValueOrDefault(language);

    private static void LexGeneric(string text, int limit, LexerSpec spec, TokenSink sink)
    {
        bool lineStart = true;    // nothing but blanks since the line's start
        bool commandStart = true; // the next word starts a command (shells, batch)
        int i = 0;
        while (i < limit)
        {
            sink.Check(i);
            char c = text[i];
            if (c == '\n')
            {
                lineStart = true;
                commandStart = true;
                i++;
                continue;
            }

            if (char.IsWhiteSpace(c))
            {
                i++;
                continue;
            }

            int next = LexGenericToken(text, i, limit, spec, sink, lineStart, ref commandStart);
            lineStart = false;
            i = next > i ? next : i + 1;
        }
    }

    private static int LexGenericToken(string text, int i, int limit, LexerSpec spec, TokenSink sink, bool lineStart, ref bool commandStart)
    {
        char c = text[i];
        char nextChar = i + 1 < limit ? text[i + 1] : '\0';

        if (spec.PhpTags && (At(text, i, limit, "<?php", ignoreCase: true) || At(text, i, limit, "?>")))
        {
            int end = text[i] == '<' ? i + 5 : i + 2;
            sink.Add(i, end, TokenKind.Preprocessor);
            return end;
        }

        if (lineStart && spec.HashPreprocessor && c == '#')
        {
            int end = LineEnd(text, i, limit);
            sink.Add(i, end, TokenKind.Preprocessor);
            return end;
        }

        if (spec.RustAttributes && c == '#' && (nextChar == '[' || (nextChar == '!' && i + 2 < limit && text[i + 2] == '[')))
        {
            int end = ScanBracketed(text, text.IndexOf('[', i, Math.Min(3, limit - i)), limit);
            sink.Add(i, end, TokenKind.Preprocessor);
            return end;
        }

        foreach (var (open, close) in spec.BlockComments)
        {
            if (At(text, i, limit, open))
            {
                int closeAt = text.IndexOf(close, i + open.Length, limit - i - open.Length, StringComparison.Ordinal);
                int end = closeAt < 0 ? limit : closeAt + close.Length;
                sink.Add(i, end, TokenKind.Comment);
                return end;
            }
        }

        foreach (var marker in spec.LineComments)
        {
            if (At(text, i, limit, marker) && (!spec.HashCommentAtWordStart || marker != "#" || i == 0 || char.IsWhiteSpace(text[i - 1]) || text[i - 1] is ';' or '(' or '|' or '&'))
            {
                int end = LineEnd(text, i, limit);
                sink.Add(i, end, TokenKind.Comment);
                return end;
            }
        }

        if (spec.BatchForms && LexBatchForm(text, i, limit, sink, lineStart, commandStart) is int batchEnd and > 0)
        {
            commandStart = false;
            return batchEnd;
        }

        if (LexStringStart(text, i, limit, spec, sink) is int stringEnd and > 0)
        {
            commandStart = false;
            return stringEnd;
        }

        if (spec.VariableSigils.Contains(c) && LexVariable(text, i, limit, spec, sink) is int variableEnd and > 0)
        {
            commandStart = false;
            return variableEnd;
        }

        if (spec.RubyForms && LexRubyForm(text, i, limit, sink) is int rubyEnd and > 0)
        {
            return rubyEnd;
        }

        if (c == spec.AnnotationSigil && c != '\0' && IsIdentifierStart(nextChar))
        {
            int end = i + 1;
            while (end < limit && (IsIdentifierPart(text[end]) || text[end] == '.'))
            {
                end++;
            }

            sink.Add(i, end, TokenKind.Preprocessor);
            return end;
        }

        if (char.IsAsciiDigit(c) || (c == '.' && char.IsAsciiDigit(nextChar)))
        {
            if (i > 0 && IsIdentifierPart(text[i - 1]))
            {
                return i + 1; // the "2" of "utf8" or "x2": part of a word
            }

            int end = ScanNumber(text, i, limit);
            sink.Add(i, end, TokenKind.Number);
            commandStart = false;
            return end;
        }

        if (spec.PowerShellForms && LexPowerShellForm(text, i, limit, sink, ref commandStart) is int psEnd and > 0)
        {
            return psEnd;
        }

        if (IsIdentifierStart(c))
        {
            return LexWord(text, i, limit, spec, sink, ref commandStart);
        }

        // These start a new command; any other character ends the place for one, so that "-f" in "if [ -f" is none.
        if (spec.CommandWords)
        {
            commandStart = c is '|' or ';' or '&' or '(' or '`' or '{';
        }

        return i + 1;
    }

    private static int LexWord(string text, int i, int limit, LexerSpec spec, TokenSink sink, ref bool commandStart)
    {
        int end = i + 1;
        while (end < limit && (IsIdentifierPart(text[end]) || (spec.CommandWords && text[end] is '-' or '.' && end + 1 < limit && IsIdentifierPart(text[end + 1]))))
        {
            end++;
        }

        // Ruby's "defined?" and method names ending in ? or ! belong to the word.
        if (spec.RubyForms && end < limit && text[end] is '?' or '!' && (end + 1 >= limit || text[end + 1] != '='))
        {
            end++;
        }

        // Looked up as a span: a megabyte of code has hundreds of thousands of words, none of which needs a string.
        var word = text.AsSpan(i, end - i);
        int after = end;
        while (after < limit && text[after] is ' ' or '\t')
        {
            after++;
        }

        bool call = after < limit && text[after] == '(';
        TokenKind kind;
        if (Has(spec.Keywords, word))
        {
            // A keyword that leads a command (then, do, else, …) keeps the next word a command.
            commandStart = spec.CommandWords && IsAny(word, CommandLeadingKeywords);
            sink.Add(i, end, TokenKind.Keyword);
            return end;
        }

        kind = Has(spec.Literals, word) ? TokenKind.Literal
            : Has(spec.Types, word) ? TokenKind.Type
            : Has(spec.Builtins, word) ? TokenKind.Function
            : spec.CommandWords && commandStart ? TokenKind.Function
            : spec.BangMacros && end < limit && text[end] == '!' && (end + 1 >= limit || text[end + 1] != '=') ? TokenKind.Function
            : spec.CallsAreFunctions && call ? TokenKind.Function
            : spec.PascalCaseTypes && IsPascalCase(word) ? TokenKind.Type
            : TokenKind.Text;
        if (kind == TokenKind.Function && spec.BangMacros && end < limit && text[end] == '!')
        {
            end++; // the macro's "!" belongs to its name: println!
        }

        // A word that runs another command (sudo apt-get …) keeps the next word a command.
        commandStart = commandStart && spec.CommandWords && IsAny(word, CommandPrefixWords);
        sink.Add(i, end, kind);
        return end;
    }

    private static readonly string[] CommandLeadingKeywords = ["then", "do", "else", "elif", "if", "while", "until", "time", "exec"];

    private static readonly string[] CommandPrefixWords = ["sudo", "nohup", "env", "xargs", "exec", "time", "watch", "doas"];

    private static bool Has(FrozenSet<string> set, ReadOnlySpan<char> word) =>
        set.Count > 0 && set.GetAlternateLookup<ReadOnlySpan<char>>().Contains(word);

    private static bool IsAny(ReadOnlySpan<char> word, string[] words)
    {
        foreach (var candidate in words)
        {
            if (word.Equals(candidate, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }

    private static bool IsPascalCase(ReadOnlySpan<char> word)
    {
        if (word.Length < 2 || !char.IsUpper(word[0]))
        {
            return false;
        }

        foreach (char c in word[1..])
        {
            if (char.IsLower(c))
            {
                return true;
            }
        }

        return false;
    }

    private static int LexStringStart(string text, int i, int limit, LexerSpec spec, TokenSink sink)
    {
        int quoteAt = i;
        while (quoteAt < limit && quoteAt - i < 3 && spec.StringPrefixes.Contains(text[quoteAt]) && (quoteAt == i || IsIdentifierPart(text[quoteAt - 1]) || text[quoteAt - 1] is '$' or '@'))
        {
            quoteAt++;
        }

        // A prefix counts only before a quote, and only at the start of a word ("buf" is not b + "uf").
        if (quoteAt > i && (i > 0 && IsIdentifierPart(text[i - 1])))
        {
            return 0;
        }

        if (spec.VerbatimStrings && quoteAt < limit && text[quoteAt] == '@' && quoteAt + 1 < limit && text[quoteAt + 1] == '"')
        {
            int end = ScanString(text, quoteAt + 1, limit, '\0', doubledQuotes: true, multiline: true);
            sink.Add(i, end, TokenKind.String);
            return end;
        }

        if (spec.HereStrings && quoteAt == i && text[i] == '@' && i + 1 < limit && text[i + 1] is '"' or '\'')
        {
            string close = text[i + 1] + "@";
            int closeAt = text.IndexOf("\n" + close, i + 2, limit - i - 2, StringComparison.Ordinal);
            int end = closeAt < 0 ? limit : closeAt + 3;
            sink.Add(i, end, TokenKind.String);
            return end;
        }

        if (quoteAt >= limit || !spec.Quotes.Contains(text[quoteAt]))
        {
            return 0;
        }

        char quote = text[quoteAt];
        if (spec.TripleQuotes && quote is '"' or '\'' && At(text, quoteAt, limit, new string(quote, 3)))
        {
            string triple = new(quote, 3);
            int closeAt = text.IndexOf(triple, quoteAt + 3, limit - quoteAt - 3, StringComparison.Ordinal);
            int end = closeAt < 0 ? limit : closeAt + 3;
            sink.Add(i, end, TokenKind.String);
            return end;
        }

        if (spec.Lifetimes && quote == '\'' && quoteAt == i)
        {
            // 'a' and '\n' are characters; 'a (no closing quote right after one character) is a lifetime.
            bool character = (quoteAt + 2 < limit && text[quoteAt + 2] == '\'') || (quoteAt + 1 < limit && text[quoteAt + 1] == '\\');
            if (!character)
            {
                int end = quoteAt + 1;
                while (end < limit && IsIdentifierPart(text[end]))
                {
                    end++;
                }

                sink.Add(i, end, TokenKind.Type);
                return end;
            }
        }

        bool multiline = spec.MultilineQuotes.Contains(quote);
        char escape = spec.Escape;
        bool doubled = spec.DoubledQuotes;
        if (spec.PowerShellForms && quote == '\'')
        {
            escape = '\0'; // single-quoted PowerShell strings know only doubled quotes
        }

        if (spec.CommandWords && quote == '\'')
        {
            escape = '\0'; // nothing escapes inside a shell's single quotes
        }

        int stringEnd = ScanString(text, quoteAt, limit, escape, doubled, multiline);
        sink.Add(i, stringEnd, TokenKind.String);
        return stringEnd;
    }

    private static int LexVariable(string text, int i, int limit, LexerSpec spec, TokenSink sink)
    {
        if (i + 1 >= limit)
        {
            return 0;
        }

        char next = text[i + 1];
        if (next == '{')
        {
            int close = text.IndexOf('}', i + 2, Math.Min(limit, LineEnd(text, i, limit)) - i - 2);
            int end = close < 0 ? i + 2 : close + 1;
            sink.Add(i, end, TokenKind.Variable);
            return end;
        }

        if (spec.CommandWords && next is '@' or '?' or '#' or '$' or '!' or '*' or '-' or (>= '0' and <= '9'))
        {
            sink.Add(i, i + 2, TokenKind.Variable);
            return i + 2;
        }

        if (!IsIdentifierStart(next))
        {
            return 0;
        }

        int wordEnd = i + 2;
        while (wordEnd < limit && (IsIdentifierPart(text[wordEnd]) || (spec.PowerShellForms && text[wordEnd] == ':' && wordEnd + 1 < limit && IsIdentifierStart(text[wordEnd + 1]))))
        {
            wordEnd++;
        }

        var name = text.AsSpan(i + 1, wordEnd - i - 1);
        bool literal = spec.PowerShellForms && (name.Equals("true", StringComparison.OrdinalIgnoreCase) || name.Equals("false", StringComparison.OrdinalIgnoreCase) || name.Equals("null", StringComparison.OrdinalIgnoreCase));
        sink.Add(i, wordEnd, literal ? TokenKind.Literal : TokenKind.Variable);
        return wordEnd;
    }

    private static int LexPowerShellForm(string text, int i, int limit, TokenSink sink, ref bool commandStart)
    {
        char c = text[i];
        if (c == '-' && i + 1 < limit && char.IsLetter(text[i + 1]) && (i == 0 || char.IsWhiteSpace(text[i - 1]) || text[i - 1] is '(' or '{'))
        {
            int end = i + 2;
            while (end < limit && IsIdentifierPart(text[end]))
            {
                end++;
            }

            sink.Add(i, end, PowerShellOperators.Contains(text.Substring(i, end - i)) ? TokenKind.Keyword : TokenKind.AttributeName);
            commandStart = false;
            return end;
        }

        if (c == '[' && i + 1 < limit && IsIdentifierStart(text[i + 1]))
        {
            int end = i + 1;
            while (end < limit && (IsIdentifierPart(text[end]) || text[end] is '.' or '[' or ']' or ','))
            {
                if (text[end] == ']' && (end + 1 >= limit || text[end + 1] != ']'))
                {
                    break;
                }

                end++;
            }

            if (end < limit && text[end] == ']')
            {
                sink.Add(i + 1, end, TokenKind.Type);
                return end + 1;
            }

            return 0;
        }

        if (IsIdentifierStart(c))
        {
            // Verb-Noun: letters, a dash, a letter (Get-ChildItem, Invoke-RestMethod); dashes may repeat in module commands.
            int end = i + 1;
            while (end < limit && IsIdentifierPart(text[end]))
            {
                end++;
            }

            if (end + 1 < limit && text[end] == '-' && char.IsLetter(text[end + 1]))
            {
                end++;
                while (end < limit && (IsIdentifierPart(text[end]) || (text[end] == '-' && end + 1 < limit && char.IsLetter(text[end + 1]))))
                {
                    end++;
                }

                sink.Add(i, end, TokenKind.Function);
                commandStart = false;
                return end;
            }
        }

        return 0;
    }

    private static int LexBatchForm(string text, int i, int limit, TokenSink sink, bool lineStart, bool commandStart)
    {
        char c = text[i];
        if (commandStart && (At(text, i, limit, "rem", ignoreCase: true) && (i + 3 >= limit || char.IsWhiteSpace(text[i + 3]))))
        {
            int end = LineEnd(text, i, limit);
            sink.Add(i, end, TokenKind.Comment);
            return end;
        }

        if (lineStart && At(text, i, limit, "::"))
        {
            int end = LineEnd(text, i, limit);
            sink.Add(i, end, TokenKind.Comment);
            return end;
        }

        if (lineStart && c == ':' && i + 1 < limit && IsIdentifierStart(text[i + 1]))
        {
            int end = i + 1;
            while (end < limit && !char.IsWhiteSpace(text[end]))
            {
                end++;
            }

            sink.Add(i, end, TokenKind.Function);
            return end;
        }

        if (c == '%')
        {
            if (i + 1 < limit && text[i + 1] == '%' && i + 2 < limit && char.IsLetter(text[i + 2]))
            {
                sink.Add(i, i + 3, TokenKind.Variable); // %%i
                return i + 3;
            }

            if (i + 1 < limit && (char.IsAsciiDigit(text[i + 1]) || text[i + 1] == '*'))
            {
                sink.Add(i, i + 2, TokenKind.Variable); // %1, %*
                return i + 2;
            }

            if (i + 1 < limit && text[i + 1] == '~')
            {
                int end = i + 2;
                while (end < limit && char.IsAsciiLetterOrDigit(text[end]))
                {
                    end++;
                }

                sink.Add(i, end, TokenKind.Variable); // %~dp0, %~nx1
                return end;
            }

            int close = text.IndexOf('%', i + 1, LineEnd(text, i, limit) - i - 1);
            if (close > i + 1)
            {
                sink.Add(i, close + 1, TokenKind.Variable);
                return close + 1;
            }

            return 0;
        }

        if (c == '!' && i + 1 < limit && IsIdentifierStart(text[i + 1]))
        {
            int close = text.IndexOf('!', i + 1, LineEnd(text, i, limit) - i - 1);
            if (close > i + 1)
            {
                sink.Add(i, close + 1, TokenKind.Variable);
                return close + 1;
            }
        }

        if (c == '@' && commandStart)
        {
            sink.Add(i, i + 1, TokenKind.Punctuation);
            return i + 1;
        }

        return 0;
    }

    private static int LexRubyForm(string text, int i, int limit, TokenSink sink)
    {
        char c = text[i];
        if (c == ':' && i + 1 < limit && IsIdentifierStart(text[i + 1]) && (i == 0 || text[i - 1] != ':'))
        {
            int end = i + 2;
            while (end < limit && IsIdentifierPart(text[end]))
            {
                end++;
            }

            sink.Add(i, end, TokenKind.Literal);
            return end;
        }

        if (c == '@')
        {
            int start = i + 1 < limit && text[i + 1] == '@' ? i + 2 : i + 1;
            if (start < limit && IsIdentifierStart(text[start]))
            {
                int end = start + 1;
                while (end < limit && IsIdentifierPart(text[end]))
                {
                    end++;
                }

                sink.Add(i, end, TokenKind.Variable);
                return end;
            }
        }

        return 0;
    }

    private static int ScanBracketed(string text, int open, int limit)
    {
        if (open < 0)
        {
            return limit;
        }

        int depth = 0;
        for (int i = open; i < limit; i++)
        {
            if (text[i] == '[')
            {
                depth++;
            }
            else if (text[i] == ']' && --depth == 0)
            {
                return i + 1;
            }
            else if (text[i] == '\n')
            {
                return i;
            }
        }

        return limit;
    }
}
