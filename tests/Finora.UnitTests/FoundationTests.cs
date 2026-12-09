namespace Finora.UnitTests;

public sealed class FoundationTests
{
    [Fact]
    public void Domain_contains_only_shared_foundation_records()
    {
        var domainTypes = typeof(Finora.Domain.AssemblyMarker).Assembly.GetExportedTypes();
        Assert.Contains(domainTypes, type => type == typeof(Finora.Domain.AssemblyMarker));
        Assert.Contains(domainTypes, type => type == typeof(Finora.Domain.Entities.AppSetting));
        Assert.Contains(domainTypes, type => type == typeof(Finora.Domain.Entities.AuditLog));
        Assert.DoesNotContain(domainTypes, type => type.Namespace != "Finora.Domain" && type.Namespace != "Finora.Domain.Entities");
    }
}
