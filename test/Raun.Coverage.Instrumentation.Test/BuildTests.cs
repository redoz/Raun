using System.Diagnostics;
using Xunit;

namespace Raun.Coverage.Instrumentation.Test;

/// <summary>Builds a small project with the targets the package ships.</summary>
public sealed class BuildTests : IDisposable
{
    private const string Probes = "-p:RaunBranchProbes=true";
    private const string Instrument = "-p:Instrument=TestCoverage";
    private const string Decision = "public static class D { public static int F(bool b) { if (b) return 1; return 2; } }";
    private readonly string _directory = Directory.CreateTempSubdirectory("raun-branch-probes-").FullName;

    public BuildTests()
    {
        var targets = Path.Combine(Repository(), "src", "Raun.Coverage.Runtime", "buildTransitive", "Raun.Coverage.Runtime.targets");
        Write("App.csproj", $"""
            <Project Sdk="Microsoft.NET.Sdk">
              <PropertyGroup>
                <TargetFramework>net$(BundledNETCoreAppTargetFrameworkVersion)</TargetFramework>
                <Nullable>enable</Nullable>
                <TreatWarningsAsErrors>true</TreatWarningsAsErrors>
                <_RaunInstrumentationTool Condition="'$(_RaunInstrumentationTool)' == ''">{Path.Combine(AppContext.BaseDirectory, "Raun.Coverage.Instrumentation.dll")}</_RaunInstrumentationTool>
              </PropertyGroup>
              <ItemGroup><Reference Include="{Path.Combine(AppContext.BaseDirectory, "Raun.Coverage.Runtime.dll")}" /></ItemGroup>
              <Import Project="{targets}" />
            </Project>
            """);
        Write("Decision.cs", Decision);
    }

    private string Branches => Path.Combine(_directory, "obj", "Release", "RaunBranches");

    [Fact]
    public async Task Instrumentation_alone_compiles_the_original_source()
    {
        await Succeeds("build", Instrument);
        Assert.True(IsInstrumented());
        Assert.False(HasProbes());
        Assert.False(Directory.Exists(Branches));
    }

    [Fact]
    public async Task Rewriting_is_incremental_and_follows_the_source_list_and_the_properties()
    {
        await Succeeds("build", Instrument, Probes);
        Assert.True(HasProbes());
        var stamp = Stamp();

        await Succeeds("build", Instrument, Probes);
        Assert.Equal(stamp, Stamp());
        Assert.True(HasProbes());

        Write("Added.cs", Decision.Replace("class D", "class Added", StringComparison.Ordinal));
        await Succeeds("build", Instrument, Probes);
        Assert.NotEqual(stamp, Stamp());
        Assert.True(HasProbes("Added.cs"));

        File.Delete(Path.Combine(_directory, "Added.cs"));
        await Succeeds("build", Instrument, Probes);
        Assert.True(HasProbes());
        Assert.False(HasProbes("Added.cs"));

        await Succeeds("build", Instrument);
        Assert.True(IsInstrumented());
        Assert.False(HasProbes());

        await Succeeds("build", Instrument, Probes);
        Assert.True(HasProbes());

        await Succeeds("build");
        Assert.False(IsInstrumented());
    }

    [Fact]
    public async Task Instrumented_output_is_not_shipped_unless_asked_for()
    {
        await Succeeds("build", Instrument);
        foreach (var command in new[] { "publish", "pack" })
        {
            Assert.Contains("error RAUNCOV003: App would ship assemblies compiled with Instrument=TestCoverage: App.dll. Build", await Fails(command, "--no-build"), StringComparison.Ordinal);
            await Succeeds(command, "--no-build", "-p:RaunAllowInstrumentedOutput=true");
            Assert.Contains("error RAUNCOV003", await Fails(command, Instrument), StringComparison.Ordinal);
        }
        // A plain publish recompiles, so it has nothing to refuse.
        await Succeeds("publish");
        Assert.False(IsInstrumented());
        await Succeeds("pack");
    }

    [Fact]
    public async Task A_publish_checks_the_assemblies_of_referenced_projects()
    {
        Write("Host/Host.csproj", File.ReadAllText(Path.Combine(_directory, "App.csproj"))
            .Replace("<Import ", "<ItemGroup><ProjectReference Include=\"../App.csproj\" /></ItemGroup><Import ", StringComparison.Ordinal));
        Write("App.csproj", File.ReadAllText(Path.Combine(_directory, "App.csproj"))
            .Replace("<Nullable>", "<EnableDefaultCompileItems>false</EnableDefaultCompileItems><Instrument>TestCoverage</Instrument><Nullable>", StringComparison.Ordinal)
            .Replace("<ItemGroup>", "<ItemGroup><Compile Include=\"Decision.cs\" />", StringComparison.Ordinal));
        Assert.Contains("error RAUNCOV003: Host would ship assemblies compiled with Instrument=TestCoverage: App.dll. Build", await Fails("publish", "Host/Host.csproj"), StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_tool_that_cannot_run_is_a_Raun_error()
    {
        var output = await Fails("build", Instrument, Probes, "-p:_RaunInstrumentationTool=" + Path.Combine(_directory, "App.csproj"));
        Assert.Contains("error RAUNCOV001", output, StringComparison.Ordinal);
        Assert.Contains(".NET 10 runtime or later", output, StringComparison.Ordinal);
        Assert.DoesNotContain("MSB3073", output, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Missing_probes_are_a_warning_even_when_warnings_are_errors()
    {
        var output = await Succeeds("build", Instrument, Probes, "-p:LangVersion=9.0", "-p:ImplicitUsings=disable");
        Assert.Contains("warning RAUNCOV002", output, StringComparison.Ordinal);
        Assert.True(IsInstrumented());
    }

    public void Dispose() => Directory.Delete(_directory, recursive: true);

    private void Write(string path, string contents)
    {
        var file = Path.Combine(_directory, path);
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        File.WriteAllText(file, contents);
    }

    private DateTime Stamp() => File.GetLastWriteTimeUtc(Path.Combine(Branches, "stamp"));

    private string Assembly() => File.ReadAllText(Path.Combine(_directory, "bin", "Release", "App.dll"));

    private bool IsInstrumented() => Assembly().Contains("<DynamicAnalysisData>", StringComparison.Ordinal);

    // The compiler splits document paths at the separator.
    private bool HasProbes(string file = "Decision.cs") => Assembly().Contains(file + ProbeContract.EdgeDocumentSuffix, StringComparison.Ordinal);

    private async Task<string> Succeeds(string command, params string[] arguments)
    {
        var (exitCode, output) = await Dotnet(command, arguments);
        Assert.True(exitCode == 0, output);
        return output;
    }

    private async Task<string> Fails(string command, params string[] arguments)
    {
        var (exitCode, output) = await Dotnet(command, arguments);
        Assert.True(exitCode != 0, output);
        return output;
    }

    private async Task<(int ExitCode, string Output)> Dotnet(string command, string[] arguments)
    {
        var project = arguments.Any(a => a.EndsWith("Host.csproj", StringComparison.Ordinal)) ? [] : new[] { "App.csproj" };
        var start = new ProcessStartInfo("dotnet", [command, .. project, .. arguments, "-c", "Release", "-nodeReuse:false", "-p:UseSharedCompilation=false", "-p:AppendTargetFrameworkToOutputPath=false"])
        {
            WorkingDirectory = _directory,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        // Settings of a `dotnet test` around this one would select its SDK's tasks.
        foreach (var name in start.Environment.Keys.Where(k => k.StartsWith("MSBUILD", StringComparison.OrdinalIgnoreCase)).ToArray()) { start.Environment.Remove(name); }
        using var process = Process.Start(start)!;
        var output = process.StandardOutput.ReadToEndAsync(TestContext.Current.CancellationToken);
        var error = process.StandardError.ReadToEndAsync(TestContext.Current.CancellationToken);
        await process.WaitForExitAsync(TestContext.Current.CancellationToken);
        return (process.ExitCode, await output + await error);
    }

    private static string Repository()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (!File.Exists(Path.Combine(directory.FullName, "Raun.slnx"))) { directory = directory.Parent ?? throw new InvalidOperationException("Cannot find the repository root."); }
        return directory.FullName;
    }
}
