using System.Text.RegularExpressions;
using System.Xml.Linq;
using Xunit;

namespace LiquidActivityMonitor.E2E.Tier1_FeatureCoverage;

public sealed class ZeroAiAndPackagingTier1Tests
{
    private static readonly Regex ProhibitedAiPackageRegex = new(
        @"^(OpenAI|Azure\.AI|Anthropic|Ollama|Microsoft\.SemanticKernel|LLamaSharp|LangChain)(\.|$)",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    private static readonly Regex ProhibitedAiTokenRegex = new(
        @"ollama|11434|openai|anthropic|\bllm\b|Ask AI|Health Digest",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    [Fact]
    [Trait("Tier", "Tier1")]
    [Trait("Feature", "F16")]
    [Trait("Category", "Packaging")]
    [Trait("HostEnv", "AnyWindows")]
    public void T1_F16_01_RepositoryRootAndCiWorkflow_Exist()
    {
        string repoRoot = LocateRepoRoot();

        string gitEntry = Path.Combine(repoRoot, ".git");
        Assert.True(Directory.Exists(gitEntry) || File.Exists(gitEntry), $"Missing .git in {repoRoot}");
        Assert.True(File.Exists(Path.Combine(repoRoot, "LiquidActivityMonitor.sln")));
        Assert.True(File.Exists(Path.Combine(repoRoot, "Directory.Build.props")));
        Assert.True(File.Exists(Path.Combine(repoRoot, ".github", "workflows", "windows-ci.yml")));
    }

    [Fact]
    [Trait("Tier", "Tier1")]
    [Trait("Feature", "F16")]
    [Trait("Category", "Packaging")]
    [Trait("HostEnv", "AnyWindows")]
    public void T1_F16_02_SourceCsprojFiles_ContainZeroAiPackageReferences()
    {
        string repoRoot = LocateRepoRoot();
        string srcRoot = Path.Combine(repoRoot, "src");
        string[] csprojFiles = Directory.GetFiles(srcRoot, "*.csproj", SearchOption.AllDirectories);

        Assert.NotEmpty(csprojFiles);

        foreach (string csproj in csprojFiles)
        {
            XDocument doc = XDocument.Load(csproj);
            IEnumerable<string> packageIds = doc.Descendants()
                .Where(e => string.Equals(e.Name.LocalName, "PackageReference", StringComparison.OrdinalIgnoreCase))
                .Select(e => e.Attribute("Include")?.Value)
                .Where(v => !string.IsNullOrWhiteSpace(v))!;

            foreach (string packageId in packageIds)
            {
                Assert.False(
                    ProhibitedAiPackageRegex.IsMatch(packageId),
                    $"Prohibited AI package reference '{packageId}' found in {csproj}.");
            }
        }
    }

    [Fact]
    [Trait("Tier", "Tier1")]
    [Trait("Feature", "F16")]
    [Trait("Category", "Packaging")]
    [Trait("HostEnv", "AnyWindows")]
    public void T1_F16_03_SourceCsAndXamlFiles_ContainZeroAiTokens()
    {
        string repoRoot = LocateRepoRoot();
        string srcRoot = Path.Combine(repoRoot, "src");

        IEnumerable<string> sourceFiles = Directory.EnumerateFiles(srcRoot, "*.cs", SearchOption.AllDirectories)
            .Concat(Directory.EnumerateFiles(srcRoot, "*.xaml", SearchOption.AllDirectories));

        var fileList = sourceFiles.ToList();
        Assert.NotEmpty(fileList);

        foreach (string file in fileList)
        {
            string content = File.ReadAllText(file);
            Match match = ProhibitedAiTokenRegex.Match(content);
            Assert.False(
                match.Success,
                $"Prohibited AI token '{match.Value}' found in {file}.");
        }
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
}
