// Copyright (c) SharpCrafters s.r.o. See the LICENSE.md file in the root directory of this repository root for details.

using PostSharp.Engineering.BuildTools.Build;
using PostSharp.Engineering.BuildTools.Build.Model;
using PostSharp.Engineering.BuildTools.Dependencies.Model;
using System;
using System.IO;
using System.Linq;

namespace PostSharp.Engineering.BuildTools.ContinuousIntegration.TeamCity.Generation;

internal class ConfigurationProperties
{
    private readonly Product _product;

    public BuildConfiguration Configuration { get; }

    public TeamCitySnapshotDependency[] SnapshotDependenciesForBuildConfiguration { get; }

    public string PrivateArtifactsDirectory { get; }

    public BuildConfigurationInfo BuildConfigurationInfo => this._product.Configurations[this.Configuration];

    public ConfigurationProperties( Product product, BuildConfiguration configuration )
    {
        this._product = product;
        this.Configuration = configuration;

        // Calculate configuration-specific artifact directory
        this.PrivateArtifactsDirectory = product.GetPrivateArtifactsRelativeDirectory( configuration ).Replace( "\\", "/", StringComparison.Ordinal );

        var dependencies = product.DependencyDefinition.GetAllDependencies( configuration )
            .Where( d => d.Definition.GenerateSnapshotDependency )
            .ToList();

        var snapshotDependencies = dependencies
            .Select( d => CreateDependencySnapshot( d, configuration, $"+:{GetPrivateArtifactsDirectory( d )}/**/*=>dependencies/{d.Key}" ) )
            .ToList();

        var sourceSnapshotDependencies = product.SourceDependencies.Where( d => d.GenerateSnapshotDependency )
            .Select( d => new TeamCitySnapshotDependency( d.CiConfiguration.BuildTypes[configuration], true ) );

        this.SnapshotDependenciesForBuildConfiguration = snapshotDependencies.Concat( sourceSnapshotDependencies ).OrderBy( d => d.ObjectId ).ToArray();
    }

    /// <summary>
    /// Gets the directory of the private artifacts of the build of a dependency, relative to its repository, with forward slashes.
    /// </summary>
    public static string GetPrivateArtifactsDirectory( DependencyConfiguration dependency )
        => dependency.Definition.GetPrivateArtifactsDirectory( dependency.Configuration ).Replace( Path.DirectorySeparatorChar, '/' );

    /// <summary>
    /// Creates the snapshot dependency of a build configuration of the product on the build of a dependency, which takes
    /// the same build of the dependency as the build of the product in the same chain.
    /// </summary>
    public static TeamCitySnapshotDependency CreateDependencySnapshot(
        DependencyConfiguration dependency,
        BuildConfiguration configuration,
        string artifactRules )
    {
        var pickup = GetArtifactPickup( dependency.ArtifactPickup, dependency.Parametrized?.ArtifactPickup, configuration );

        return new TeamCitySnapshotDependency(
            dependency.Definition.CiConfiguration.BuildTypes[dependency.Configuration],
            true,
            artifactRules,
            ReuseBuilds: pickup switch
            {
                DependencyArtifactPickup.Snapshot => ReuseBuilds.Default,
                DependencyArtifactPickup.LastSuccessful => ReuseBuilds.LastSuccessful,
                DependencyArtifactPickup.LastSuccessfulChain => ReuseBuilds.LastSuccessfulUnsynchronized,
                DependencyArtifactPickup.FromChain => ReuseBuilds.SameChainArtifactsOnly,
                _ => throw new ArgumentOutOfRangeException( nameof(dependency), pickup, "Unknown artifact pickup." )
            },
            Branch: pickup == DependencyArtifactPickup.LastSuccessful && configuration == BuildConfiguration.Public
                ? dependency.Definition.ReleaseBranch
                : null );
    }

    /// <summary>
    /// Gets the artifact pickup that a build configuration of the consumer uses for a dependency whose effective pickup is
    /// <paramref name="pickup"/> and whose pickup declared at the use site, if any, is <paramref name="declaredPickup"/>.
    /// </summary>
    /// <remarks>
    /// <para>
    /// The public build has no chain to take dependencies from. Public builds of a family released by a consolidated
    /// build exist only on its release branch, while the public build of the consumer runs on its development branch, and
    /// a snapshot dependency cannot name a branch: it would look for them on the development branch. So a
    /// <see cref="DependencyArtifactPickup.LastSuccessfulChain"/> dependency and the transitive dependencies it imposes
    /// <see cref="DependencyArtifactPickup.FromChain"/> on take <see cref="DependencyArtifactPickup.LastSuccessful"/>,
    /// pinned to the release branch: the deployment of the family makes these builds in one chain.
    /// </para>
    /// <para>
    /// A dependency declared <see cref="DependencyArtifactPickup.FromChain"/> at the use site takes a
    /// <see cref="DependencyArtifactPickup.Snapshot"/> dependency, as an undecorated declaration would. The consumer
    /// needs that dependency for itself, and the last public build on its release branch, made when it was last
    /// deployed, can be older than the consumer needs: Metalama.Vsx failed to restore a Backstage package added since.
    /// </para>
    /// </remarks>
    internal static DependencyArtifactPickup GetArtifactPickup(
        DependencyArtifactPickup pickup,
        DependencyArtifactPickup? declaredPickup,
        BuildConfiguration configuration )
        => configuration != BuildConfiguration.Public
            ? pickup
            : pickup switch
            {
                DependencyArtifactPickup.LastSuccessfulChain => DependencyArtifactPickup.LastSuccessful,
                DependencyArtifactPickup.FromChain when declaredPickup == DependencyArtifactPickup.FromChain => DependencyArtifactPickup.Snapshot,
                DependencyArtifactPickup.FromChain => DependencyArtifactPickup.LastSuccessful,
                _ => pickup
            };
}
