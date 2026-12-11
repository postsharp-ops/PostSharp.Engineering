// Copyright (c) SharpCrafters s.r.o. See the LICENSE.md file in the root directory of this repository root for details.

using PostSharp.Engineering.BuildTools.Build;
using PostSharp.Engineering.BuildTools.Build.Model;
using PostSharp.Engineering.BuildTools.ContinuousIntegration.TeamCity;
using PostSharp.Engineering.BuildTools.ContinuousIntegration.TeamCity.Generation;
using PostSharp.Engineering.BuildTools.Dependencies.Definitions;
using PostSharp.Engineering.BuildTools.Dependencies.Model;
using System;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using Xunit;
using Xunit.Abstractions;

namespace PostSharp.Engineering.BuildTools.Tests;

/// <summary>
/// <see cref="DependencyArtifactPickup.LastSuccessfulChain"/> takes the last successful build of a dependency together
/// with the builds of its transitive dependencies from that build's chain. The case that prompted it: Metalama.Vsx 2027.0
/// took Metalama and Metalama.Compiler each from its own last successful build, and its restore failed whenever the
/// compiler had been built again since the Metalama build.
/// </summary>
public sealed class LastSuccessfulChainPickupTests
{
    private readonly ITestOutputHelper _output;

    public LastSuccessfulChainPickupTests( ITestOutputHelper output )
    {
        this._output = output;
    }

    [Fact]
    public void WithLastSuccessfulChain_SetsArtifactPickup()
        => Assert.Equal(
            DependencyArtifactPickup.LastSuccessfulChain,
            MetalamaDependencies.V2027_0.Metalama.ToDependency().WithLastSuccessfulChain().ArtifactPickup );

    [Fact]
    public void WithArtifactsFromChain_SetsArtifactPickup()
        => Assert.Equal(
            DependencyArtifactPickup.FromChain,
            BackstageDependencies.V2027_0.Backstage.ToDependency().WithArtifactsFromChain().ArtifactPickup );

    [Theory]
    [InlineData( null, DependencyArtifactPickup.Snapshot, DependencyArtifactPickup.Snapshot )]
    [InlineData( null, DependencyArtifactPickup.LastSuccessfulChain, DependencyArtifactPickup.LastSuccessfulChain )]
    [InlineData( DependencyArtifactPickup.LastSuccessful, DependencyArtifactPickup.Snapshot, DependencyArtifactPickup.LastSuccessful )]
    [InlineData( DependencyArtifactPickup.LastSuccessful, DependencyArtifactPickup.LastSuccessfulChain, DependencyArtifactPickup.LastSuccessful )]
    [InlineData( DependencyArtifactPickup.FromChain, DependencyArtifactPickup.Snapshot, DependencyArtifactPickup.FromChain )]
    [InlineData( DependencyArtifactPickup.FromChain, DependencyArtifactPickup.LastSuccessfulChain, DependencyArtifactPickup.FromChain )]
    [InlineData( DependencyArtifactPickup.FromChain, DependencyArtifactPickup.FromChain, DependencyArtifactPickup.FromChain )]

    // A last-successful dependency is not in the chain, so the default build rule would take its last finished build.
    [InlineData( DependencyArtifactPickup.FromChain, DependencyArtifactPickup.LastSuccessful, DependencyArtifactPickup.LastSuccessful )]
    public void GetEffectivePickup( DependencyArtifactPickup? inherited, DependencyArtifactPickup declared, DependencyArtifactPickup expected )
        => Assert.Equal( expected, DependencyDefinition.GetEffectivePickup( inherited, declared ) );

    [Theory]
    [InlineData( BuildConfiguration.Debug )]
    [InlineData( BuildConfiguration.Release )]
    [InlineData( BuildConfiguration.Public )]
    public void MetalamaVsx20270_TakesTheTransitiveDependenciesOfMetalamaFromItsChain( BuildConfiguration configuration )
    {
        var dependencies = MetalamaVsxDependencies.V2027_0.MetalamaVsx.GetAllDependencies( configuration );

        var metalama = Assert.Single( dependencies, d => ReferenceEquals( d.Definition, MetalamaDependencies.V2027_0.Metalama ) );
        var compiler = Assert.Single( dependencies, d => ReferenceEquals( d.Definition, MetalamaDependencies.V2027_0.MetalamaCompiler ) );
        var backstage = Assert.Single( dependencies, d => ReferenceEquals( d.Definition, BackstageDependencies.V2027_0.Backstage ) );

        Assert.Equal( DependencyArtifactPickup.LastSuccessfulChain, metalama.ArtifactPickup );
        Assert.Equal( DependencyArtifactPickup.FromChain, compiler.ArtifactPickup );
        Assert.Equal( DependencyArtifactPickup.FromChain, backstage.ArtifactPickup );

        // The direct declaration of Backstage must name the configuration of Backstage that Metalama was built against,
        // otherwise that build is not in the chain and the default build rule falls back to the last finished build.
        var metalamaBackstageMapping = MetalamaDependencies.V2027_0.Metalama.Dependencies
            .Single( d => ReferenceEquals( d.Definition, BackstageDependencies.V2027_0.Backstage ) )
            .ConfigurationMapping[metalama.Configuration];

        Assert.Equal( metalamaBackstageMapping, backstage.Configuration );
    }

    [Fact]
    public void MetalamaVsx20270_KeepsLastSuccessfulForMetalama20260AndPostSharp()
    {
        var dependencies = MetalamaVsxDependencies.V2027_0.MetalamaVsx.GetAllDependencies( BuildConfiguration.Debug );

        Assert.Equal(
            DependencyArtifactPickup.LastSuccessful,
            Assert.Single( dependencies, d => d.Key == "Metalama20260" ).ArtifactPickup );

        Assert.Equal(
            DependencyArtifactPickup.LastSuccessful,
            Assert.Single( dependencies, d => d.Key == "Metalama.Compiler_20260" ).ArtifactPickup );

        Assert.Equal(
            DependencyArtifactPickup.LastSuccessful,
            Assert.Single( dependencies, d => ReferenceEquals( d.Definition, PostSharpDependencies.V2027_0.PostSharp ) ).ArtifactPickup );
    }

    [Fact]
    public void MetalamaVsx20270_DebugBuild_GeneratesAReusedSnapshotForMetalamaAndChainArtifactsForItsDependencies()
    {
        var code = this.GenerateDependencies( BuildConfiguration.Debug );

        var metalama = GetBlocks( code, "Metalama_Metalama20270_Metalama_DebugBuild" );
        Assert.Contains( "reuseBuilds = ReuseBuilds.SUCCESSFUL", metalama.Snapshot, StringComparison.Ordinal );
        Assert.Contains( "synchronizeRevisions = false", metalama.Snapshot, StringComparison.Ordinal );
        Assert.Contains( "onDependencyFailure = FailureAction.FAIL_TO_START", metalama.Snapshot, StringComparison.Ordinal );
        Assert.DoesNotContain( "buildRule", metalama.Artifacts, StringComparison.Ordinal );
        Assert.Contains( "=>dependencies/Metalama\"", metalama.Artifacts, StringComparison.Ordinal );

        foreach ( var transitive in new[] { "Metalama_Metalama20270_MetalamaCompiler_ReleaseBuild", "Backstage_Backstage20270_DebugBuild" } )
        {
            var blocks = GetBlocks( code, transitive );
            Assert.Null( blocks.Snapshot );
            Assert.NotNull( blocks.Artifacts );
            Assert.DoesNotContain( "buildRule", blocks.Artifacts, StringComparison.Ordinal );
        }

        // The released lines keep their last successful build.
        Assert.Contains( "buildRule = lastSuccessful()", GetBlocks( code, "Metalama_Metalama20260_Metalama_DebugBuild" ).Artifacts, StringComparison.Ordinal );
        Assert.Contains( "buildRule = lastSuccessful()", GetBlocks( code, "PostSharpGitHub_PostSharp20270_PostSharp_ReleaseBuild" ).Artifacts, StringComparison.Ordinal );
    }

    [Fact]
    public void MetalamaVsx20270_PublicBuild_TakesMetalamaFromTheReleaseBranchAndBuildsBackstage()
    {
        // Public builds of Metalama exist only on its release branch, and a snapshot dependency cannot name a branch.
        var code = this.GenerateDependencies( BuildConfiguration.Public );

        foreach ( var buildTypeId in new[] { "Metalama_Metalama20270_Metalama_PublicBuild", "Metalama_Metalama20270_MetalamaCompiler_PublicBuild" } )
        {
            var blocks = GetBlocks( code, buildTypeId );
            Assert.Null( blocks.Snapshot );
            Assert.Contains( "buildRule = lastSuccessful(branch = \"release/2027.0\")", blocks.Artifacts, StringComparison.Ordinal );
        }

        // The last public build of Backstage on its release branch can be older than Metalama.Vsx needs, so the public
        // build of Metalama.Vsx builds Backstage, as it did before Backstage was taken from the chain of Metalama.
        var backstage = GetBlocks( code, "Backstage_Backstage20270_PublicBuild" );
        Assert.NotNull( backstage.Snapshot );
        Assert.DoesNotContain( "reuseBuilds", backstage.Snapshot, StringComparison.Ordinal );
        Assert.DoesNotContain( "buildRule", backstage.Artifacts, StringComparison.Ordinal );
    }

    [Theory]
    [InlineData( DependencyArtifactPickup.LastSuccessfulChain, DependencyArtifactPickup.LastSuccessfulChain, BuildConfiguration.Debug, DependencyArtifactPickup.LastSuccessfulChain )]
    [InlineData( DependencyArtifactPickup.FromChain, DependencyArtifactPickup.FromChain, BuildConfiguration.Release, DependencyArtifactPickup.FromChain )]
    [InlineData( DependencyArtifactPickup.LastSuccessfulChain, DependencyArtifactPickup.LastSuccessfulChain, BuildConfiguration.Public, DependencyArtifactPickup.LastSuccessful )]

    // A transitive dependency of a LastSuccessfulChain dependency follows its parent to the release branch.
    [InlineData( DependencyArtifactPickup.FromChain, DependencyArtifactPickup.Snapshot, BuildConfiguration.Public, DependencyArtifactPickup.LastSuccessful )]
    [InlineData( DependencyArtifactPickup.FromChain, null, BuildConfiguration.Public, DependencyArtifactPickup.LastSuccessful )]

    // A dependency declared FromChain is built, as an undecorated declaration would be.
    [InlineData( DependencyArtifactPickup.FromChain, DependencyArtifactPickup.FromChain, BuildConfiguration.Public, DependencyArtifactPickup.Snapshot )]
    [InlineData( DependencyArtifactPickup.Snapshot, DependencyArtifactPickup.Snapshot, BuildConfiguration.Public, DependencyArtifactPickup.Snapshot )]
    public void GetArtifactPickup_InThePublicBuild(
        DependencyArtifactPickup pickup,
        DependencyArtifactPickup? declaredPickup,
        BuildConfiguration configuration,
        DependencyArtifactPickup expected )
        => Assert.Equal( expected, ConfigurationProperties.GetArtifactPickup( pickup, declaredPickup, configuration ) );

    private string GenerateDependencies( BuildConfiguration configuration )
    {
        var product = new Product( MetalamaVsxDependencies.V2027_0.MetalamaVsx );

        var buildConfiguration = new TeamCityBuildConfiguration( "Build", "Build", "develop/2027.0", "Vcs" )
        {
            BuildSteps = [], SnapshotDependencies = new ConfigurationProperties( product, configuration ).SnapshotDependenciesForBuildConfiguration
        };

        var writer = new StringWriter();
        buildConfiguration.GenerateTeamcityCode( writer );
        var code = writer.ToString();

        var dependencies = code.Substring( code.IndexOf( "    dependencies {", StringComparison.Ordinal ) );
        this._output.WriteLine( dependencies );

        return dependencies;
    }

    private static (string? Snapshot, string? Artifacts) GetBlocks( string code, string buildTypeId )
    {
        string? GetBlock( string kind )
        {
            var match = Regex.Match( code, $@"{kind}\(AbsoluteId\(""{Regex.Escape( buildTypeId )}""\)\) \{{[^}}]*\}}" );

            return match.Success ? match.Value : null;
        }

        return (GetBlock( "snapshot" ), GetBlock( "artifacts" ));
    }
}
