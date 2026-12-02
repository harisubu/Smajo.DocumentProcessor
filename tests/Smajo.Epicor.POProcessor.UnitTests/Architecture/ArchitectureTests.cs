using System.Reflection;
using Smajo.Epicor.POProcessor.Application.Abstractions;
using Smajo.Epicor.POProcessor.Domain.Documents;
using Smajo.Epicor.POProcessor.Infrastructure.Pdf;

namespace Smajo.Epicor.POProcessor.UnitTests.Architecture;

/// <summary>
/// Guards the Clean Architecture dependency direction and the company naming convention.
/// </summary>
public sealed class ArchitectureTests
{
    private const string RootNamespace = "Smajo.Epicor.POProcessor";
    private const string PdfPigAssemblyPrefix = "UglyToad.PdfPig";

    private static readonly Assembly DomainAssembly = typeof(ExtractedDocument).Assembly;
    private static readonly Assembly ApplicationAssembly = typeof(IPdfTextExtractor).Assembly;
    private static readonly Assembly InfrastructureAssembly = typeof(PdfPigTextExtractor).Assembly;

    [Fact]
    public void Domain_DependsOnNoOtherProjectOrThirdPartyLibrary()
    {
        var references = ReferencedAssemblyNames(DomainAssembly);

        Assert.DoesNotContain(references, name => name.StartsWith(RootNamespace, StringComparison.Ordinal));
        Assert.All(references, name => Assert.True(
            name.StartsWith("System", StringComparison.Ordinal) || name is "netstandard" or "mscorlib",
            $"Domain must not reference '{name}'."));
    }

    [Fact]
    public void Application_DependsOnlyOnDomain()
    {
        var projectReferences = ReferencedAssemblyNames(ApplicationAssembly)
            .Where(name => name.StartsWith(RootNamespace, StringComparison.Ordinal));

        Assert.Equal([DomainAssembly.GetName().Name!], projectReferences);
    }

    [Theory]
    [MemberData(nameof(CoreAssemblies))]
    public void CoreLayers_DoNotReferencePdfPigOrPersistence(string assemblyName)
    {
        var references = ReferencedAssemblyNames(Assembly.Load(assemblyName));

        Assert.DoesNotContain(references, name => name.StartsWith(PdfPigAssemblyPrefix, StringComparison.Ordinal));
        Assert.DoesNotContain(references, name => name.StartsWith("Microsoft.EntityFrameworkCore", StringComparison.Ordinal));
        Assert.DoesNotContain(references, name => name.StartsWith("Npgsql", StringComparison.Ordinal));
    }

    public static TheoryData<string> CoreAssemblies() => new()
    {
        DomainAssembly.GetName().Name!,
        ApplicationAssembly.GetName().Name!,
    };

    [Fact]
    public void Infrastructure_DoesNotExposePdfPigTypesPublicly()
    {
        var leakingMembers = InfrastructureAssembly.GetExportedTypes()
            .SelectMany(type => type.GetMembers(BindingFlags.Public | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly))
            .Where(member => MemberTypes(member).Any(IsPdfPigType))
            .Select(member => $"{member.DeclaringType?.Name}.{member.Name}")
            .ToList();

        Assert.Empty(leakingMembers);
    }

    [Theory]
    [MemberData(nameof(AllProductionAssemblies))]
    public void Assemblies_FollowCompanyNamingConvention(string assemblyName)
    {
        var assembly = Assembly.Load(assemblyName);

        Assert.StartsWith(RootNamespace + ".", assemblyName, StringComparison.Ordinal);

        var namespaces = assembly.GetTypes()
            .Where(type => type.Namespace is not null && !IsCompilerGenerated(type))
            .Select(type => type.Namespace!)
            .Distinct();

        Assert.All(namespaces, ns => Assert.StartsWith(assemblyName, ns, StringComparison.Ordinal));
    }

    public static TheoryData<string> AllProductionAssemblies() => new()
    {
        DomainAssembly.GetName().Name!,
        ApplicationAssembly.GetName().Name!,
        InfrastructureAssembly.GetName().Name!,
    };

    private static string[] ReferencedAssemblyNames(Assembly assembly) =>
        assembly.GetReferencedAssemblies().Select(reference => reference.Name!).ToArray();

    private static bool IsPdfPigType(Type type) =>
        type.Assembly.GetName().Name!.StartsWith(PdfPigAssemblyPrefix, StringComparison.Ordinal)
        || (type.IsGenericType && type.GetGenericArguments().Any(IsPdfPigType));

    private static bool IsCompilerGenerated(Type type) =>
        type.Name.StartsWith('<') || type.Namespace!.StartsWith("Microsoft.CodeAnalysis", StringComparison.Ordinal)
        || type.Namespace!.StartsWith("System", StringComparison.Ordinal);

    private static IEnumerable<Type> MemberTypes(MemberInfo member) => member switch
    {
        MethodInfo method => method.GetParameters().Select(parameter => parameter.ParameterType).Append(method.ReturnType),
        ConstructorInfo constructor => constructor.GetParameters().Select(parameter => parameter.ParameterType),
        PropertyInfo property => [property.PropertyType],
        FieldInfo field => [field.FieldType],
        _ => [],
    };
}
