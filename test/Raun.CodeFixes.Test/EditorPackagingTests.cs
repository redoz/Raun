using System.Diagnostics;
using System.IO.Compression;
using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;
using System.Runtime.CompilerServices;
using System.Xml.Linq;
using Xunit;

namespace Raun.CodeFixes.Test;

public sealed class EditorPackagingTests
{
    [Fact]
    public async Task Package_exposes_editor_export_without_runtime_or_compiler_dependency_leaks()
    {
        var root = RepositoryRoot();
        var output = Path.Combine(root, "artifacts", "codefix-packaging");
        Directory.CreateDirectory(output);
        await RunDotnetAsync(root, "pack", "src/Raun/Raun.csproj", "--no-restore", "--output", output);
        var package = Directory.GetFiles(output, "Raun.*.nupkg").OrderByDescending(File.GetLastWriteTimeUtc).First();
        using var zip = ZipFile.OpenRead(package);
        var editor = Assert.Single(zip.Entries, entry => entry.FullName.EndsWith("/Raun.CodeFixes.dll", StringComparison.Ordinal));
        using (var editorStream = editor.Open())
        using (var editorBytes = new MemoryStream())
        {
            await editorStream.CopyToAsync(editorBytes);
            var editorAssembly = System.Reflection.Assembly.Load(editorBytes.ToArray());
            using var container = new System.Composition.Hosting.ContainerConfiguration()
                .WithAssembly(editorAssembly).CreateContainer();
            Assert.Contains(container.GetExports<Microsoft.CodeAnalysis.CodeFixes.CodeFixProvider>(),
                provider => provider.GetType().FullName == typeof(CreateResourceActionCodeFixProvider).FullName);
        }
        var generator = Assert.Single(zip.Entries, entry => entry.FullName.EndsWith("/Raun.Generator.dll", StringComparison.Ordinal));
        Assert.Equal(Path.GetDirectoryName(generator.FullName), Path.GetDirectoryName(editor.FullName));
        Assert.StartsWith("analyzers/dotnet/roslyn", editor.FullName);
        Assert.DoesNotContain(zip.Entries, entry => entry.FullName.Contains("Microsoft.CodeAnalysis", StringComparison.Ordinal)
            || entry.FullName.Contains("System.Composition", StringComparison.Ordinal));
        foreach (var entry in zip.Entries.Where(entry => entry.FullName.StartsWith("lib/", StringComparison.Ordinal)
                     && entry.FullName.EndsWith(".dll", StringComparison.Ordinal)).Append(generator))
        {
            using var stream = entry.Open();
            using var memory = new MemoryStream();
            await stream.CopyToAsync(memory);
            memory.Position = 0;
            using var pe = new PEReader(memory);
            var metadata = pe.GetMetadataReader();
            var references = metadata.AssemblyReferences.Select(handle => metadata.GetString(metadata.GetAssemblyReference(handle).Name));
            Assert.DoesNotContain(references, name => name.Contains("Workspaces", StringComparison.Ordinal)
                || name == "Raun.CodeFixes" || name.StartsWith("System.Composition", StringComparison.Ordinal));
        }
        using var nuspecStream = Assert.Single(zip.Entries, entry => entry.FullName.EndsWith(".nuspec", StringComparison.Ordinal)).Open();
        var nuspec = XDocument.Load(nuspecStream);
        Assert.DoesNotContain(nuspec.Descendants().Where(element => element.Name.LocalName == "dependency"),
            dependency => ((string?)dependency.Attribute("id"))?.Contains("CodeAnalysis", StringComparison.Ordinal) == true
                || (string?)dependency.Attribute("id") == "Raun.CodeFixes");
        var version = nuspec.Descendants().Single(element => element.Name.LocalName == "version").Value;
        var consumer = Path.Combine(output, "consumer");
        Directory.CreateDirectory(consumer);
        await File.WriteAllTextAsync(Path.Combine(consumer, "Directory.Build.props"), "<Project />");
        await File.WriteAllTextAsync(Path.Combine(consumer, "Directory.Build.targets"), "<Project />");
        await File.WriteAllTextAsync(Path.Combine(consumer, "Directory.Packages.props"), "<Project />");
        await File.WriteAllTextAsync(Path.Combine(consumer, "Consumer.csproj"), $$"""
            <Project Sdk="Microsoft.NET.Sdk">
              <PropertyGroup><TargetFramework>net10.0</TargetFramework><TreatWarningsAsErrors>true</TreatWarningsAsErrors><RaunGenerateProgram>false</RaunGenerateProgram></PropertyGroup>
              <ItemGroup><PackageReference Include="Raun" Version="{{version}}" /></ItemGroup>
            </Project>
            """);
        const string consumerSource = """
            public sealed record Patient(string Id) : Raun.IResource<Patient>
            {
                public static Raun.ResourceKey KeyFor(Patient value) => new(value.Id);
            }
            public sealed class Booked : Raun.CreatedAttribute
            {
                public sealed class PatientAttribute : Raun.ResourceLinkAttribute<Patient, Raun.ReadAttribute> { }
            }
            public sealed class ConsumerSteps : Raun.When
            {
                [return: Booked]
                public System.Threading.Tasks.Task<Patient> Book([Booked.Patient] Patient patient)
                    => System.Threading.Tasks.Task.FromResult(patient);
            }
            """;
        await File.WriteAllTextAsync(Path.Combine(consumer, "Consumer.cs"), consumerSource);
        var packageCache = Environment.GetEnvironmentVariable("NUGET_PACKAGES")
            ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".nuget", "packages");
        var cache = Path.Combine(output, "consumer-packages", Guid.NewGuid().ToString("N"));
        var config = new XDocument(new XElement("configuration",
            new XElement("packageSources", new XElement("clear"),
                new XElement("add", new XAttribute("key", "package"), new XAttribute("value", output)),
                new XElement("add", new XAttribute("key", "cache"), new XAttribute("value", packageCache))),
            new XElement("packageSourceMapping",
                new XElement("packageSource", new XAttribute("key", "package"), new XElement("package", new XAttribute("pattern", "Raun"))),
                new XElement("packageSource", new XAttribute("key", "cache"), new XElement("package", new XAttribute("pattern", "*"))))));
        config.Save(Path.Combine(consumer, "NuGet.Config"));
        await RunDotnetAsync(consumer, "restore", "Consumer.csproj", "--configfile", "NuGet.Config", "--packages", cache, "-p:NuGetAudit=false");
        await RunDotnetAsync(consumer, "build", "Consumer.csproj", "--no-restore", "-p:UseSharedCompilation=false");
        var deps = await File.ReadAllTextAsync(Path.Combine(consumer, "bin", "Debug", "net10.0", "Consumer.deps.json"));
        Assert.DoesNotContain("Workspaces", deps);
        Assert.DoesNotContain("Raun.CodeFixes", deps);
        await File.WriteAllTextAsync(Path.Combine(consumer, "Consumer.cs"),
            consumerSource.Replace("[Booked.Patient]", "[Raun.Read]", StringComparison.Ordinal));
        var diagnosticOutput = await RunDotnetAsync(consumer, false, "build", "Consumer.csproj", "--no-restore", "-p:UseSharedCompilation=false");
        Assert.Contains("RAUN036", diagnosticOutput);
        Assert.DoesNotContain("CS8032", diagnosticOutput);
    }

    private static Task<string> RunDotnetAsync(string workingDirectory, params string[] arguments)
        => RunDotnetAsync(workingDirectory, true, arguments);

    private static async Task<string> RunDotnetAsync(string workingDirectory, bool expectSuccess, params string[] arguments)
    {
        using var process = new Process { StartInfo = new ProcessStartInfo("dotnet")
        {
            WorkingDirectory = workingDirectory, RedirectStandardOutput = true, RedirectStandardError = true,
            UseShellExecute = false, CreateNoWindow = true,
        } };
        foreach (var argument in arguments)
            process.StartInfo.ArgumentList.Add(argument);
        Assert.True(process.Start());
        var output = process.StandardOutput.ReadToEndAsync();
        var error = process.StandardError.ReadToEndAsync();
        using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(3));
        await process.WaitForExitAsync(timeout.Token);
        var combined = await output + Environment.NewLine + await error;
        Assert.True((process.ExitCode == 0) == expectSuccess, combined);
        return combined;
    }

    private static string RepositoryRoot([CallerFilePath] string path = "")
        => Path.GetFullPath(Path.Combine(Path.GetDirectoryName(path)!, "..", ".."));
}
