// Copyright (c) SharpCrafters s.r.o. See the LICENSE.md file in the root directory of this repository root for details.

using PostSharp.Engineering.BuildTools.Build;
using PostSharp.Engineering.BuildTools.Build.Model;
using PostSharp.Engineering.BuildTools.ContinuousIntegration.Model;
using PostSharp.Engineering.BuildTools.ContinuousIntegration.TeamCity;
using PostSharp.Engineering.BuildTools.ContinuousIntegration.TeamCity.Generation;
using PostSharp.Engineering.BuildTools.Dependencies.Definitions;
using System;
using System.Collections.Generic;
using System.IO;
using System.Text.RegularExpressions;
using Xunit;

namespace PostSharp.Engineering.BuildTools.Tests;

/// <summary>
/// A PowerShell build configuration that consumes the dependencies of its product takes each of them as the main build
/// does, unless it reuses the last successful build of everything it depends on.
/// </summary>
public sealed class PowershellStageDependencyPickupTests
{
    private static string GenerateCode( bool reuseLastSuccessfulBuild )
    {
        var stage = new PowershellAdditionalCiBuildConfiguration( "Stage", "A stage", "Build.ps1", "test" )
        {
            BuildSnapshotDependency = BuildConfiguration.Debug,
            ConsumesProductDependencies = true,
            ReuseLastSuccessfulBuild = reuseLastSuccessfulBuild
        };

        var product = new Product( MetalamaVsxDependencies.V2027_0.MetalamaVsx ) { AdditionalCiBuildConfigurations = [stage] };

        var teamCityConfiguration = stage.TeamCityBuildConfiguration(
            new ProductProperties( product ),
            new Dictionary<BuildConfiguration, TeamCityBuildConfiguration>() );

        var writer = new StringWriter();
        teamCityConfiguration.GenerateTeamcityCode( writer );

        return writer.ToString();
    }

    private static string? GetBlock( string code, string kind, string buildTypeId )
    {
        var match = Regex.Match( code, $@"{kind}\(AbsoluteId\(""{Regex.Escape( buildTypeId )}""\)\) \{{[^}}]*\}}" );

        return match.Success ? match.Value : null;
    }

    [Fact]
    public void AStageTakesTheDependenciesFromTheChainAsTheMainBuildDoes()
    {
        var code = GenerateCode( reuseLastSuccessfulBuild: false );

        var metalama = GetBlock( code, "snapshot", "Metalama_Metalama20270_Metalama_DebugBuild" );
        Assert.NotNull( metalama );
        Assert.Contains( "reuseBuilds = ReuseBuilds.SUCCESSFUL", metalama, StringComparison.Ordinal );
        Assert.Contains( "synchronizeRevisions = false", metalama, StringComparison.Ordinal );

        foreach ( var buildTypeId in new[] { "Metalama_Metalama20270_MetalamaCompiler_ReleaseBuild", "Backstage_Backstage20270_DebugBuild" } )
        {
            Assert.Null( GetBlock( code, "snapshot", buildTypeId ) );
            var artifacts = GetBlock( code, "artifacts", buildTypeId );
            Assert.NotNull( artifacts );
            Assert.DoesNotContain( "buildRule", artifacts, StringComparison.Ordinal );
        }

        Assert.Contains( "buildRule = lastSuccessful()", GetBlock( code, "artifacts", "PostSharpGitHub_PostSharp20270_PostSharp_ReleaseBuild" ), StringComparison.Ordinal );
    }

    [Fact]
    public void AStageThatReusesTheLastSuccessfulBuildTakesEveryDependencyThatWay()
    {
        var code = GenerateCode( reuseLastSuccessfulBuild: true );

        foreach ( var buildTypeId in new[]
                 {
                     "Metalama_Metalama20270_Metalama_DebugBuild", "Metalama_Metalama20270_MetalamaCompiler_ReleaseBuild", "Backstage_Backstage20270_DebugBuild"
                 } )
        {
            Assert.Null( GetBlock( code, "snapshot", buildTypeId ) );
            Assert.Contains( "buildRule = lastSuccessful()", GetBlock( code, "artifacts", buildTypeId ), StringComparison.Ordinal );
        }
    }
}
