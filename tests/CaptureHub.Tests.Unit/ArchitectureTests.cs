using System.Reflection;
using System.Xml.Linq;

namespace CaptureHub.Tests.Unit;

/// <summary>
/// Layering from spec 03: Domain depends on nothing, Application on Domain, Infrastructure on Application, Host composes.
/// Checked against the project files (compile-independent: the compiler drops references nothing uses yet),
/// with an assembly-level check as a second line of defence.
/// </summary>
public sealed class ArchitectureTests
{
    private static readonly string Root = FindRoot();

    private static string FindRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "CaptureHub.slnx")))
        {
            dir = dir.Parent;
        }

        return dir?.FullName ?? throw new InvalidOperationException("Repository root not found.");
    }

    private static XDocument Project(string name) => XDocument.Load(Path.Combine(Root, "src", name, name + ".csproj"));

    private static IReadOnlySet<string> ProjectReferences(string name) =>
        Project(name).Descendants("ProjectReference")
            .Select(e => Path.GetFileNameWithoutExtension(((string)e.Attribute("Include")!).Replace('\\', '/')))
            .ToHashSet();

    private static IReadOnlySet<string> PackageReferences(string name) =>
        Project(name).Descendants("PackageReference").Select(e => (string)e.Attribute("Include")!).ToHashSet();

    [Fact]
    public void Domain_references_no_other_project() => Assert.Empty(ProjectReferences("CaptureHub.Domain"));

    [Fact]
    public void Application_references_only_Domain() =>
        Assert.Equal(new HashSet<string> { "CaptureHub.Domain" }, ProjectReferences("CaptureHub.Application"));

    [Fact]
    public void Infrastructure_references_only_Application() =>
        Assert.Equal(new HashSet<string> { "CaptureHub.Application" }, ProjectReferences("CaptureHub.Infrastructure"));

    [Fact]
    public void Host_composes_through_Infrastructure_only() =>
        Assert.Equal(new HashSet<string> { "CaptureHub.Infrastructure" }, ProjectReferences("CaptureHub.Host"));

    [Fact]
    public void Domain_packages_are_limited_to_NodaTime() =>
        Assert.Equal(new HashSet<string> { "NodaTime" }, PackageReferences("CaptureHub.Domain"));

    [Fact]
    public void Application_has_no_database_provider_or_web_framework() =>
        Assert.All(PackageReferences("CaptureHub.Application"), n =>
            Assert.False(n.StartsWith("Npgsql", StringComparison.Ordinal) || n.StartsWith("Microsoft.AspNetCore", StringComparison.Ordinal), n));

    [Fact]
    public void Compiled_assemblies_respect_the_layering()
    {
        static IEnumerable<string> Internal(Assembly a) =>
            a.GetReferencedAssemblies().Select(r => r.Name!).Where(n => n.StartsWith("CaptureHub.", StringComparison.Ordinal));

        Assert.Empty(Internal(typeof(Domain.AssemblyMarker).Assembly));
        Assert.All(Internal(typeof(Application.AssemblyMarker).Assembly), n => Assert.Equal("CaptureHub.Domain", n));
        Assert.DoesNotContain("CaptureHub.Host", Internal(typeof(Infrastructure.DependencyInjection).Assembly));
    }
}
