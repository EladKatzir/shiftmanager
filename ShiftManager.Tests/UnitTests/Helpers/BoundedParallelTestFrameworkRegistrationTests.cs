using System.Reflection;
using FluentAssertions;
using ShiftManager.Tests.Helpers;

namespace ShiftManager.Tests.UnitTests.Helpers;

/// <summary>
/// The assembly-level <c>[assembly: TestFramework("type name", "assembly name")]</c> names the framework by STRING, so
/// renaming or moving <see cref="BoundedParallelTestFramework"/> compiles and then quietly falls back to xunit's stock
/// framework (and its FIFO sync context: see the class comment of <see cref="BoundedParallelTestFramework"/>). This
/// resolves the registered name the way xunit does and fails if it no longer leads to that class.
/// </summary>
public sealed class BoundedParallelTestFrameworkRegistrationTests
{
    [Fact]
    public void TheTestAssembly_IsRegisteredWithTheBoundedParallelTestFramework_ByAResolvableName()
    {
        var assembly = typeof(BoundedParallelTestFramework).Assembly;

        var registrations = assembly.GetCustomAttributesData()
            .Where(a => a.AttributeType == typeof(TestFrameworkAttribute))
            .ToList();
        registrations.Should().ContainSingle("the assembly must name exactly one test framework");

        var arguments = registrations[0].ConstructorArguments;
        Type? registered = arguments.Count == 2
            ? Type.GetType($"{arguments[0].Value}, {arguments[1].Value}", throwOnError: false)   // (typeName, assemblyName), what xunit 2.5.3 resolves
            : arguments[0].Value as Type;                                                         // (Type)

        registered.Should().NotBeNull("the registered framework name must resolve to a type, or xunit uses its stock framework");
        registered.Should().Be(typeof(BoundedParallelTestFramework));
    }
}
