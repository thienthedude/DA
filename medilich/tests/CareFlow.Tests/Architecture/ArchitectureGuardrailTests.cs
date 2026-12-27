using System.Reflection;
using CareFlow.Application.UseCases;
using CareFlow.Domain;
using CareFlow.Infrastructure.Data;
using CareFlow.Web.Controllers;
using Microsoft.AspNetCore.Mvc;
using Xunit;

namespace CareFlow.Tests.Architecture;

public sealed class ArchitectureGuardrailTests
{
    [Fact]
    public void DomainLayer_HasZeroReferencesToOuterLayersOrFrameworks()
    {
        var refs = typeof(SlotRanker).Assembly.GetReferencedAssemblies().Select(a => a.Name ?? "").ToArray();
        Assert.DoesNotContain(refs, r => r.StartsWith("CareFlow.", StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain(refs, r => r.Contains("EntityFrameworkCore", StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain(refs, r => r.Contains("AspNetCore", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void ApplicationLayer_OnlyDependsOnDomain_NotInfrastructureOrEfCore()
    {
        var refs = typeof(IBookingUseCase).Assembly.GetReferencedAssemblies().Select(a => a.Name ?? "").ToArray();
        Assert.Contains("CareFlow.Domain", refs);
        Assert.DoesNotContain("CareFlow.Infrastructure", refs);
        Assert.DoesNotContain("CareFlow.Web", refs);
        Assert.DoesNotContain(refs, r => r.Contains("EntityFrameworkCore", StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain(refs, r => r.Contains("AspNetCore", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void WebControllers_NeverDependOnDbContextOrEfCoreDirectly()
    {
        var webAssembly = typeof(HomeController).Assembly;
        var controllerTypes = webAssembly.GetTypes()
            .Where(t => t.IsClass && !t.IsAbstract && typeof(ControllerBase).IsAssignableFrom(t))
            .ToArray();

        Assert.NotEmpty(controllerTypes);

        foreach (var ctrl in controllerTypes)
        {
            var ctorParamTypes = ctrl.GetConstructors()
                .SelectMany(c => c.GetParameters())
                .Select(p => p.ParameterType)
                .ToArray();

            var fieldTypes = ctrl.GetFields(BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public)
                .Select(f => f.FieldType)
                .ToArray();

            foreach (var dep in ctorParamTypes.Concat(fieldTypes))
            {
                Assert.False(dep == typeof(CareFlowDbContext),
                    $"Controller {ctrl.Name} must not depend directly on CareFlowDbContext.");
                Assert.False((dep.Namespace ?? "").StartsWith("CareFlow.Infrastructure.Data", StringComparison.Ordinal),
                    $"Controller {ctrl.Name} must not reference CareFlow.Infrastructure.Data ({dep.Name}).");
                Assert.False((dep.Namespace ?? "").StartsWith("Microsoft.EntityFrameworkCore", StringComparison.Ordinal),
                    $"Controller {ctrl.Name} must not depend on EF Core ({dep.Name}).");
            }
        }
    }
}
