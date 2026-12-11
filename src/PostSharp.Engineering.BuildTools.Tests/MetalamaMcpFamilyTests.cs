// Copyright (c) SharpCrafters s.r.o. See the LICENSE.md file in the root directory of this repository root for details.

using PostSharp.Engineering.BuildTools.Dependencies.Definitions;
using Xunit;

namespace PostSharp.Engineering.BuildTools.Tests;

/// <summary>
/// Metalama.Mcp moved from the Metalama repository to a repository of its own in the 2027.0 line. It is released with
/// the other products of the family, so the consolidated product must bump, build and check it out.
/// </summary>
public class MetalamaMcpFamilyTests
{
    [Fact]
    public void MetalamaMcp_IsResolvedByName()
    {
        Assert.True( MetalamaDependencies.V2027_0.Family.TryGetDependencyDefinition( "Metalama.Mcp", out var definition ) );
        Assert.Same( MetalamaDependencies.V2027_0.MetalamaMcp, definition );
        Assert.Contains( MetalamaDependencies.V2027_0.MetalamaMcp.Dependencies, d => ReferenceEquals( d.Definition, MetalamaDependencies.V2027_0.Metalama ) );
    }

    /// <summary>
    /// A package pattern configures the NuGet package source mapping, so exactly one product of the version line may
    /// claim a given pattern.
    /// </summary>
    [Fact]
    public void MetalamaMcpPackage_IsClaimedByItsOwnProductOnly()
    {
        Assert.Contains( "Metalama.Mcp", MetalamaDependencies.V2027_0.MetalamaMcp.PackagePatterns );
        Assert.DoesNotContain( "Metalama.Mcp", MetalamaDependencies.V2027_0.Metalama.PackagePatterns );
    }

    [Fact]
    public void MetalamaDocumentation_DependsOnMetalamaMcp()
    {
        Assert.Contains(
            MetalamaDependencies.V2027_0.MetalamaDocumentation.Dependencies,
            d => ReferenceEquals( d.Definition, MetalamaDependencies.V2027_0.MetalamaMcp ) );
    }

    [Fact]
    public void MetalamaMcp_IsPartOfTheConsolidatedProduct()
    {
        Assert.Contains( MetalamaDependencies.V2027_0.Consolidated.Dependencies, d => ReferenceEquals( d.Definition, MetalamaDependencies.V2027_0.MetalamaMcp ) );
        Assert.Contains( MetalamaDependencies.V2027_0.MetalamaMcp, MetalamaDependencies.V2027_0.Consolidated.SourceDependencies );
    }
}
