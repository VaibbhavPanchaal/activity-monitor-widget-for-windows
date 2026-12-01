using System.Text;
using System.Text.RegularExpressions;
using Xunit;

namespace LiquidActivityMonitor.E2E.Tier2_BoundaryAndCorner;

public sealed class ZeroAiAndPackagingTier2Tests
{
    private static readonly Regex ExtendedAiAndNetworkRegex = new(
        @"HttpClient|WebSocket|11434|ollama|openai|anthropic|\bllm\b|Ask AI|Health Digest",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    private static readonly Regex MacOsRuntimeArtifactRegex = new(
        @"NSStatusBar|osascript|LaunchAgents|SMAppService|AGX Apple Silicon|MACINTOSH HD",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    private static readonly Regex HostAppSwiftRegex = new(
        @"HostApp\.swift",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    [Fact]
    [Trait("Tier", "Tier2")]
    [Trait("Feature", "F16")]
    [Trait("Category", "Packaging")]
    [Trait("HostEnv", "AnyWindows")]
    public void T2_F16_01_SourceAndDocs_ContainZeroAiOrNetworkEndpointSymbols()
    {
        string repoRoot = LocateRepoRoot();
        string srcRoot = Path.Combine(repoRoot, "src");

        var filesToScan = new List<string>();
        filesToScan.AddRange(Directory.EnumerateFiles(srcRoot, "*.cs", SearchOption.AllDirectories));
        filesToScan.AddRange(Directory.EnumerateFiles(srcRoot, "*.xaml", SearchOption.AllDirectories));
        filesToScan.AddRange(Directory.EnumerateFiles(srcRoot, "*.csproj", SearchOption.AllDirectories));

        Assert.NotEmpty(filesToScan);

        string docsDir = Path.Combine(repoRoot, "docs");
        if (Directory.Exists(docsDir))
        {
            filesToScan.AddRange(Directory.EnumerateFiles(docsDir, "*.md", SearchOption.AllDirectories));
        }

        string readmePath = Path.Combine(repoRoot, "README.md");
        if (File.Exists(readmePath))
        {
            filesToScan.Add(readmePath);
        }

        foreach (string file in filesToScan)
        {
            string content = File.ReadAllText(file);
            Match match = ExtendedAiAndNetworkRegex.Match(content);
            Assert.False(
                match.Success,
                $"Prohibited AI/network symbol '{match.Value}' found in {file}.");
        }
    }

    [Fact]
    [Trait("Tier", "Tier2")]
    [Trait("Feature", "F16")]
    [Trait("Category", "Packaging")]
    [Trait("HostEnv", "AnyWindows")]
    public void T2_F16_03_SourceFiles_ContainZeroMacOsRuntimeArtifactsOrNonCommentHostAppSwift()
    {
        string repoRoot = LocateRepoRoot();
        string srcRoot = Path.Combine(repoRoot, "src");

        string[] csFiles = Directory.GetFiles(srcRoot, "*.cs", SearchOption.AllDirectories);
        string[] xamlFiles = Directory.GetFiles(srcRoot, "*.xaml", SearchOption.AllDirectories);
        Assert.NotEmpty(csFiles);

        foreach (string file in csFiles.Concat(xamlFiles))
        {
            string rawContent = File.ReadAllText(file);
            Match artifactMatch = MacOsRuntimeArtifactRegex.Match(rawContent);
            Assert.False(
                artifactMatch.Success,
                $"macOS runtime artifact '{artifactMatch.Value}' found in {file}.");
        }

        foreach (string csFile in csFiles)
        {
            string rawContent = File.ReadAllText(csFile);
            string strippedContent = StripCSharpComments(rawContent);
            Match hostAppMatch = HostAppSwiftRegex.Match(strippedContent);
            Assert.False(
                hostAppMatch.Success,
                $"Non-comment HostApp.swift reference found in {csFile}.");
        }

        foreach (string xamlFile in xamlFiles)
        {
            string rawContent = File.ReadAllText(xamlFile);
            Match hostAppMatch = HostAppSwiftRegex.Match(rawContent);
            Assert.False(
                hostAppMatch.Success,
                $"HostApp.swift reference found in {xamlFile}.");
        }
    }

    /// <summary>
    /// Single-pass string-literal-aware C# comment stripper preserving line endings so
    /// <c>//</c> or <c>/*</c> inside string/char/raw literals never masks non-comment tokens.
    /// </summary>
    private static string StripCSharpComments(string source)
    {
        var output = new StringBuilder(source.Length);
        var stack = new Stack<LexContext>();
        stack.Push(LexContext.CreateCode());

        int i = 0;
        int len = source.Length;

        while (i < len)
        {
            LexContext ctx = stack.Peek();

            switch (ctx.Kind)
            {
                case LexKind.Code:
                {
                    char c = source[i];
                    char next = i + 1 < len ? source[i + 1] : '\0';

                    // Inside an interpolation format specifier (from top-level ':' to closing '}'),
                    // emit format characters verbatim without entering comment, char, or string modes.
                    if (ctx.IsInterpolationHole && ctx.InFormatSpecifier)
                    {
                        if (ctx.AllowsBackslashEscapeInFormat && c == '\\')
                        {
                            output.Append('\\');
                            i++;
                            if (i < len)
                            {
                                output.Append(source[i]);
                                i++;
                            }

                            continue;
                        }

                        if (ctx.AllowsDoubleQuoteEscapeInFormat && c == '"' && next == '"')
                        {
                            output.Append("\"\"");
                            i += 2;
                            continue;
                        }

                        if (c == '}')
                        {
                            int closeRun = 0;
                            while (i + closeRun < len &&
                                   source[i + closeRun] == '}' &&
                                   closeRun < ctx.ClosingDollarCount)
                            {
                                closeRun++;
                            }

                            if (closeRun == ctx.ClosingDollarCount)
                            {
                                output.Append(source, i, closeRun);
                                i += closeRun;
                                stack.Pop();
                                continue;
                            }
                        }

                        output.Append(c);
                        i++;
                        continue;
                    }

                    // Single-line comment // ... (preserve newline)
                    if (c == '/' && next == '/')
                    {
                        output.Append("  ");
                        i += 2;
                        while (i < len && source[i] != '\r' && source[i] != '\n')
                        {
                            output.Append(' ');
                            i++;
                        }

                        continue;
                    }

                    // Multi-line comment /* ... */ (preserve line endings)
                    if (c == '/' && next == '*')
                    {
                        output.Append("  ");
                        i += 2;
                        while (i < len)
                        {
                            if (source[i] == '*' && i + 1 < len && source[i + 1] == '/')
                            {
                                output.Append("  ");
                                i += 2;
                                break;
                            }

                            if (source[i] == '\r' || source[i] == '\n')
                            {
                                output.Append(source[i]);
                            }
                            else
                            {
                                output.Append(' ');
                            }

                            i++;
                        }

                        continue;
                    }

                    // Character literal '...'
                    if (c == '\'')
                    {
                        output.Append('\'');
                        i++;
                        while (i < len)
                        {
                            char ch = source[i];
                            output.Append(ch);
                            i++;
                            if (ch == '\\' && i < len)
                            {
                                output.Append(source[i]);
                                i++;
                                continue;
                            }

                            if (ch == '\'' || ch == '\r' || ch == '\n')
                            {
                                break;
                            }
                        }

                        continue;
                    }

                    // Raw string literal: $*$*"""..."""
                    if (c == '$' || c == '"')
                    {
                        int dollarCount = 0;
                        int probe = i;
                        while (probe < len && source[probe] == '$')
                        {
                            dollarCount++;
                            probe++;
                        }

                        int quoteCount = 0;
                        while (probe < len && source[probe] == '"')
                        {
                            quoteCount++;
                            probe++;
                        }

                        if (quoteCount >= 3)
                        {
                            output.Append(source, i, probe - i);
                            i = probe;
                            stack.Push(LexContext.CreateRawString(quoteCount, dollarCount));
                            continue;
                        }
                    }

                    // $@" or @$"
                    if ((c == '$' && i + 2 < len && source[i + 1] == '@' && source[i + 2] == '"') ||
                        (c == '@' && i + 2 < len && source[i + 1] == '$' && source[i + 2] == '"'))
                    {
                        output.Append(source, i, 3);
                        i += 3;
                        stack.Push(LexContext.CreateNormalString(isVerbatim: true, isInterpolated: true));
                        continue;
                    }

                    // @"
                    if (c == '@' && next == '"')
                    {
                        output.Append("@\"");
                        i += 2;
                        stack.Push(LexContext.CreateNormalString(isVerbatim: true, isInterpolated: false));
                        continue;
                    }

                    // $"
                    if (c == '$' && next == '"')
                    {
                        output.Append("$\"");
                        i += 2;
                        stack.Push(LexContext.CreateNormalString(isVerbatim: false, isInterpolated: true));
                        continue;
                    }

                    // "
                    if (c == '"')
                    {
                        output.Append('"');
                        i++;
                        stack.Push(LexContext.CreateNormalString(isVerbatim: false, isInterpolated: false));
                        continue;
                    }

                    // Track interpolation expression boundaries when inside an interpolation hole
                    if (ctx.IsInterpolationHole)
                    {
                        if (c == '(' || c == '[')
                        {
                            ctx.ParenDepth++;
                        }
                        else if (c == ')' || c == ']')
                        {
                            if (ctx.ParenDepth > 0)
                            {
                                ctx.ParenDepth--;
                            }
                        }
                        else if (c == ':' && ctx.BraceDepth == ctx.BaseBraceDepth && ctx.ParenDepth == 0)
                        {
                            ctx.InFormatSpecifier = true;
                        }
                        else if (c == '{')
                        {
                            ctx.BraceDepth++;
                        }
                        else if (c == '}')
                        {
                            if (ctx.ClosingDollarCount > 1 && ctx.BraceDepth == 0)
                            {
                                int closeRun = 0;
                                while (i + closeRun < len && source[i + closeRun] == '}' && closeRun < ctx.ClosingDollarCount)
                                {
                                    closeRun++;
                                }

                                if (closeRun == ctx.ClosingDollarCount)
                                {
                                    output.Append(source, i, closeRun);
                                    i += closeRun;
                                    stack.Pop();
                                    continue;
                                }
                            }
                            else if (ctx.BraceDepth == ctx.BaseBraceDepth)
                            {
                                output.Append('}');
                                i++;
                                stack.Pop();
                                continue;
                            }
                            else if (ctx.BraceDepth > 0)
                            {
                                ctx.BraceDepth--;
                            }
                        }
                    }

                    output.Append(c);
                    i++;
                    break;
                }

                case LexKind.NormalString:
                {
                    char c = source[i];
                    if (ctx.IsVerbatim)
                    {
                        if (c == '"')
                        {
                            if (i + 1 < len && source[i + 1] == '"')
                            {
                                output.Append("\"\"");
                                i += 2;
                                continue;
                            }

                            output.Append('"');
                            i++;
                            stack.Pop();
                            continue;
                        }
                    }
                    else
                    {
                        if (c == '\\')
                        {
                            output.Append('\\');
                            i++;
                            if (i < len)
                            {
                                output.Append(source[i]);
                                i++;
                            }

                            continue;
                        }

                        if (c == '"')
                        {
                            output.Append('"');
                            i++;
                            stack.Pop();
                            continue;
                        }
                    }

                    if (ctx.IsInterpolated)
                    {
                        if (c == '{')
                        {
                            if (i + 1 < len && source[i + 1] == '{')
                            {
                                output.Append("{{");
                                i += 2;
                                continue;
                            }

                            output.Append('{');
                            i++;
                            stack.Push(LexContext.CreateInterpolationCode(
                                closingDollarCount: 1,
                                allowsBackslashEscapeInFormat: !ctx.IsVerbatim,
                                allowsDoubleQuoteEscapeInFormat: ctx.IsVerbatim));
                            continue;
                        }

                        if (c == '}')
                        {
                            if (i + 1 < len && source[i + 1] == '}')
                            {
                                output.Append("}}");
                                i += 2;
                                continue;
                            }
                        }
                    }

                    output.Append(c);
                    i++;
                    break;
                }

                case LexKind.RawString:
                {
                    char c = source[i];
                    if (c == '"')
                    {
                        int quoteRun = 0;
                        while (i + quoteRun < len && source[i + quoteRun] == '"' && quoteRun < ctx.RawQuoteCount)
                        {
                            quoteRun++;
                        }

                        if (quoteRun == ctx.RawQuoteCount)
                        {
                            output.Append(source, i, quoteRun);
                            i += quoteRun;
                            stack.Pop();
                            continue;
                        }
                    }

                    if (ctx.RawDollarCount > 0 && c == '{')
                    {
                        int braceRun = 0;
                        while (i + braceRun < len && source[i + braceRun] == '{')
                        {
                            braceRun++;
                        }

                        output.Append(source, i, braceRun);
                        i += braceRun;

                        if (braceRun >= ctx.RawDollarCount)
                        {
                            stack.Push(LexContext.CreateInterpolationCode(
                                closingDollarCount: ctx.RawDollarCount,
                                allowsBackslashEscapeInFormat: false,
                                allowsDoubleQuoteEscapeInFormat: false));
                        }

                        continue;
                    }

                    output.Append(c);
                    i++;
                    break;
                }
            }
        }

        return output.ToString();
    }

    private static string LocateRepoRoot()
    {
        var current = new DirectoryInfo(AppContext.BaseDirectory);
        while (current is not null)
        {
            if (File.Exists(Path.Combine(current.FullName, "LiquidActivityMonitor.sln")))
            {
                return current.FullName;
            }

            current = current.Parent;
        }

        throw new InvalidOperationException(
            $"Could not locate LiquidActivityMonitor.sln walking up from {AppContext.BaseDirectory}.");
    }

    private enum LexKind
    {
        Code,
        NormalString,
        RawString
    }

    private sealed class LexContext
    {
        public LexKind Kind { get; private init; }
        public bool IsVerbatim { get; private init; }
        public bool IsInterpolated { get; private init; }
        public int RawQuoteCount { get; private init; }
        public int RawDollarCount { get; private init; }
        public bool IsInterpolationHole { get; private init; }
        public int ClosingDollarCount { get; private init; }
        public bool AllowsBackslashEscapeInFormat { get; private init; }
        public bool AllowsDoubleQuoteEscapeInFormat { get; private init; }
        public int BaseBraceDepth { get; private init; }
        public int BraceDepth { get; set; }
        public int ParenDepth { get; set; }
        public bool InFormatSpecifier { get; set; }

        public static LexContext CreateCode() => new() { Kind = LexKind.Code };

        public static LexContext CreateInterpolationCode(
            int closingDollarCount,
            bool allowsBackslashEscapeInFormat,
            bool allowsDoubleQuoteEscapeInFormat) => new()
        {
            Kind = LexKind.Code,
            IsInterpolationHole = true,
            ClosingDollarCount = closingDollarCount,
            AllowsBackslashEscapeInFormat = allowsBackslashEscapeInFormat,
            AllowsDoubleQuoteEscapeInFormat = allowsDoubleQuoteEscapeInFormat,
            BaseBraceDepth = closingDollarCount > 1 ? 0 : 1,
            BraceDepth = closingDollarCount > 1 ? 0 : 1
        };

        public static LexContext CreateNormalString(bool isVerbatim, bool isInterpolated) => new()
        {
            Kind = LexKind.NormalString,
            IsVerbatim = isVerbatim,
            IsInterpolated = isInterpolated
        };

        public static LexContext CreateRawString(int quoteCount, int dollarCount) => new()
        {
            Kind = LexKind.RawString,
            RawQuoteCount = quoteCount,
            RawDollarCount = dollarCount
        };
    }
}
