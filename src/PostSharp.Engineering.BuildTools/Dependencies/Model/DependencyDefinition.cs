// Copyright (c) SharpCrafters s.r.o. See the LICENSE.md file in the root directory of this repository root for details.

using JetBrains.Annotations;
using PostSharp.Engineering.BuildTools.Build;
using PostSharp.Engineering.BuildTools.Build.Model;
using PostSharp.Engineering.BuildTools.ContinuousIntegration;
using PostSharp.Engineering.BuildTools.ContinuousIntegration.Model;
using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Diagnostics.CodeAnalysis;
using System.IO;
using System.Linq;

namespace PostSharp.Engineering.BuildTools.Dependencies.Model
{
    /// <summary>
    /// Represents the definition of a dependency. Dependencies are typically defined in PostSharp.Engineering. Dependency definitions
    /// must not define any property that depends on the referencing product. Any such property must be defined in <see cref="ParametrizedDependency"/>.
    /// </summary>
    [PublicAPI]
    public class DependencyDefinition
    {
        private readonly string[]? _packagePatterns;

        [return: NotNullIfNotNull( "dependency" )]
        public static implicit operator DependencyDefinition?( ParametrizedDependency? dependency ) => dependency?.Definition;

        public ProductFamily ProductFamily { get; }

        public string Name { get; }

        public string NameWithoutDot => this.Name.Replace( ".", "", StringComparison.Ordinal );

        /// <summary>
        /// Gets the same product in the upstream family, which is the product this one is merged from, or
        /// <c>null</c> when there is none. Its <see cref="Branch"/> is the branch to merge from.
        /// </summary>
        /// <remarks>
        /// A repository added to a line after the previous line was created has no counterpart in that line, even
        /// though the family itself has an upstream family. The upstream merge command and its build configuration
        /// must not be generated for such a product: they would resolve no branch and fail when run.
        /// </remarks>
        public DependencyDefinition? UpstreamProduct
            => this.ProductFamily.UpstreamProductFamily is { } upstreamProductFamily
               && upstreamProductFamily.TryGetDependencyDefinition( this.Name, out var upstreamProduct )
                ? upstreamProduct
                : null;

        /// <summary>
        /// Gets the development branch for this product.
        /// </summary>
        /// <remarks>
        /// The development branch is the target branch for all topic and feature branches. 
        /// </remarks>
        public string Branch { get; }

        /// <summary>
        /// Gets the release branch for this product.
        /// </summary>
        /// <remarks>
        /// The release branch is the branch containing public code of the latest published version of the product.
        /// The release branch is not set for products not having their source code published.
        /// </remarks>
        public string? ReleaseBranch { get; }

        /// <summary>
        /// Forces <see cref="PublishingBranch"/> to resolve to <see cref="ReleaseBranch"/> for products that publish from
        /// the release branch even though they are not part of a consolidated build (e.g. Metalama.Vsx).
        /// </summary>
        public bool PublishesFromReleaseBranch { get; init; }

        /// <summary>
        /// Gets a value indicating whether a consolidated product of another product family builds, bumps and deploys
        /// this product. Set it on a product that is never released on its own although its own family declares no
        /// consolidated product.
        /// </summary>
        /// <remarks>
        /// Backstage is the case this exists for. Its family declares no consolidated product, but the product is
        /// released only as part of the Metalama and PostSharp lines, which both consolidate it. The flag is per product
        /// rather than per family, because the family holds products that are released on their own -- the license
        /// server is one. Without this, the product would carry a version bump configuration of its own and would tag
        /// and merge its own release branch while publishing, both of which belong to the consolidated product.
        /// </remarks>
        public bool IsConsolidatedByAnotherFamily { get; init; }

        /// <summary>
        /// Gets a value indicating whether a consolidated product releases this product, whether that consolidated
        /// product belongs to the family of this product or to another one.
        /// </summary>
        public bool IsPartOfConsolidatedBuild => this.ProductFamily.HasConsolidatedProduct || this.IsConsolidatedByAnotherFamily;

        // If the product is part of a consolidated build, pre-publishing takes place and the deployment is performed from the release branch.
        // If not, the deployment is performed from the default branch, and post-publishing is part of the publishing step.
        // Products with PublishesFromReleaseBranch = true also publish from the release branch even without a consolidated build.
        public string PublishingBranch
            => this.ReleaseBranch != null && (this.IsPartOfConsolidatedBuild || this.PublishesFromReleaseBranch)
                ? this.ReleaseBranch
                : this.Branch;

        public CiProjectConfiguration CiConfiguration { get; }

        public bool IsVersioned { get; }

        public bool GenerateSnapshotDependency { get; init; } = true;

        public bool IsConsolidated { get; init; }

        public string EngineeringDirectory { get; init; } = "eng";

        /// <summary>
        /// Gets or set the list of other directories (additionally to <see cref="EngineeringDirectory"/>) that should
        /// be checked out when <see cref="SourceDependenciesRequirements.EngOnly"/> is specified. 
        /// </summary>
        public string[] AdditionalEngineeringDirectories { get; init; } = [];

        public string CodeStyle { get; init; } = "Standard";

        public VcsRepository VcsRepository { get; }

        /// <summary>
        /// Gets the identifier of the TeamCity GitHub App connection that issues the build-scoped token of this
        /// repository, when the repository does not belong to the GitHub organization of
        /// <see cref="Model.ProductFamily.GitHubAppConnectionId"/>. When <c>null</c>, the value of the family is used.
        /// </summary>
        public string? GitHubAppConnectionId { get; init; }

        /// <summary>
        /// Gets the identifier of the TeamCity GitHub App connection that issues the build-scoped token of this
        /// repository, or <c>null</c> when no connection is configured.
        /// </summary>
        public string? EffectiveGitHubAppConnectionId => this.GitHubAppConnectionId ?? this.ProductFamily.GitHubAppConnectionId;

        public ParametrizedDependency[] Dependencies { get; init; } = [];

        private ImmutableDictionary<string, ParametrizedDependency>? _aliasedTransitiveDependencies;

        /// <summary>
        /// Gets the references to the transitive dependencies that inherit an alias from an aliased direct dependency,
        /// indexed by <see cref="ParametrizedDependency.Key"/>. The dictionary is empty when no direct dependency is aliased.
        /// </summary>
        /// <remarks>
        /// These references have no declaration at the consumer's use site, so they are not in <see cref="Dependencies"/>,
        /// but their key is still needed to resolve them by name. See
        /// <see cref="ParametrizedDependency.GetAliasForTransitiveDependency"/> for the rule that derives the alias.
        /// </remarks>
        public IReadOnlyDictionary<string, ParametrizedDependency> AliasedTransitiveDependencies
            => this._aliasedTransitiveDependencies ??= this.GetAliasedTransitiveDependencies();

        private ImmutableDictionary<string, ParametrizedDependency> GetAliasedTransitiveDependencies()
        {
            var builder = ImmutableDictionary.CreateBuilder<string, ParametrizedDependency>( StringComparer.Ordinal );

            foreach ( var directDependency in this.Dependencies )
            {
                if ( directDependency.Alias != null )
                {
                    PopulateRecursive( directDependency );
                }
            }

            return builder.ToImmutable();

            void PopulateRecursive( ParametrizedDependency parent )
            {
                foreach ( var child in parent.Definition.Dependencies )
                {
                    var alias = parent.GetAliasForTransitiveDependency( child.Definition );

                    if ( alias == null )
                    {
                        continue;
                    }

                    var aliasedChild = child with { Alias = alias };

                    // TryAdd also terminates the recursion on a cycle or on a diamond in the dependency graph.
                    if ( !builder.TryAdd( alias, aliasedChild ) )
                    {
                        continue;
                    }

                    PopulateRecursive( aliasedChild );
                }
            }
        }

        /// <summary>
        /// Gets the direct and transitive dependencies of this product in a build configuration.
        /// </summary>
        /// <remarks>
        /// A product that this product declares as a direct dependency is taken in the configuration of that declaration
        /// only, and not also in the configuration in which another dependency reaches it. Both would have the same
        /// <see cref="DependencyConfiguration.Key"/>, so their artifacts would be unpacked into the same directory and
        /// the build would get whichever came last. For instance, the debug build of Metalama.Vsx declares the debug
        /// build of Backstage, and also takes the release build of PostSharp, which was built against the release build
        /// of Backstage.
        /// </remarks>
        public IReadOnlySet<DependencyConfiguration> GetAllDependencies( BuildConfiguration buildConfiguration )
        {
            HashSet<DependencyConfiguration> dependencies = new();
            var directDependencyKeys = this.Dependencies.Select( d => d.Key ).ToHashSet( StringComparer.OrdinalIgnoreCase );
            PopulateRecursive( parent: null, this, buildConfiguration, inheritedPickup: null );

            return dependencies;

            void PopulateRecursive(
                ParametrizedDependency? parent,
                DependencyDefinition dependency,
                BuildConfiguration configuration,
                DependencyArtifactPickup? inheritedPickup )
            {
                foreach ( var child in dependency.Dependencies )
                {
                    var childConfiguration = child.ConfigurationMapping[configuration];

                    var effectivePickup = GetEffectivePickup( inheritedPickup, child.ArtifactPickup );

                    // A transitive dependency reached through an aliased dependency inherits that alias, so that the
                    // artifacts of the two versions of the same product are unpacked into two different directories.
                    // parent is null for the direct dependencies of the consumer, which keep the reference as declared.
                    var alias = parent?.GetAliasForTransitiveDependency( child.Definition );
                    var effectiveChild = alias == null ? child : child with { Alias = alias };

                    // A transitive dependency on a product that is also a direct dependency is the direct dependency: its
                    // own dependencies are reached from the direct declaration, in the declared configuration.
                    if ( parent != null && directDependencyKeys.Contains( effectiveChild.Key ) )
                    {
                        continue;
                    }

                    var dependencyConfiguration = new DependencyConfiguration( child, childConfiguration )
                    {
                        Parametrized = effectiveChild, EffectiveArtifactPickup = effectivePickup
                    };

                    if ( !dependencies.Add( dependencyConfiguration ) )
                    {
                        continue;
                    }

                    PopulateRecursive( effectiveChild, child, childConfiguration, GetPickupInheritedByChildren( effectivePickup ) );
                }
            }
        }

        /// <summary>
        /// Gets the pickup of a dependency given the pickup that its ancestors impose on it and the pickup it is declared with.
        /// </summary>
        /// <remarks>
        /// When an ancestor on the path from the consumer is <see cref="DependencyArtifactPickup.LastSuccessful"/>, the
        /// consumer does not trigger the build of that ancestor, so chaining the builds of its transitive dependencies is
        /// pointless: the whole subtree is <see cref="DependencyArtifactPickup.LastSuccessful"/>. A
        /// <see cref="DependencyArtifactPickup.LastSuccessful"/> declaration below a chain also stays so, because that
        /// build is not part of the chain and the default build rule would then take its last finished build, which
        /// may have failed. Otherwise, below a <see cref="DependencyArtifactPickup.LastSuccessfulChain"/> or a
        /// <see cref="DependencyArtifactPickup.FromChain"/> ancestor, the build comes from the chain of that ancestor:
        /// a snapshot dependency of its own would bring a second build of the same configuration into the chain.
        /// </remarks>
        internal static DependencyArtifactPickup GetEffectivePickup( DependencyArtifactPickup? inheritedPickup, DependencyArtifactPickup declaredPickup )
            => inheritedPickup switch
            {
                null => declaredPickup,
                DependencyArtifactPickup.LastSuccessful => DependencyArtifactPickup.LastSuccessful,
                _ => declaredPickup == DependencyArtifactPickup.LastSuccessful ? DependencyArtifactPickup.LastSuccessful : DependencyArtifactPickup.FromChain
            };

        /// <summary>
        /// Gets the pickup that a dependency with the effective pickup <paramref name="pickup"/> imposes on its own dependencies,
        /// or <c>null</c> when they keep the pickup they are declared with.
        /// </summary>
        private static DependencyArtifactPickup? GetPickupInheritedByChildren( DependencyArtifactPickup pickup )
            => pickup switch
            {
                DependencyArtifactPickup.Snapshot => null,
                DependencyArtifactPickup.LastSuccessful => DependencyArtifactPickup.LastSuccessful,
                _ => DependencyArtifactPickup.FromChain
            };

        public DependencyDefinition[] SourceDependencies { get; init; } = [];

        public string PrivateArtifactsDirectory
        {
            [Obsolete( "Use GetPrivateArtifactsDirectory." )]
            get;
            init;
        } = Path.Combine( "artifacts", "publish", "private" );

        [Obsolete( "This property should not be used except for Metalama.Compiler, for historical reasons. Use PrivateArtifactsDirectory." )]
        public ParametricString ParametricPrivateArtifactsDirectory { get; init; } = Path.Combine( "artifacts", "publish", "private" );

        // Metalama.Compiler uses a placeholder for the MSBuild configuration.
        public string GetPrivateArtifactsDirectory( BuildConfiguration configuration )
#pragma warning disable CS0618 // Type or member is obsolete
            => this.ParametricPrivateArtifactsDirectory.ToString( new BuildArguments() { MSBuildConfiguration = this.MSBuildConfiguration[configuration] } );
#pragma warning restore CS0618 // Type or member is obsolete

        public string PublicArtifactsDirectory { get; init; } = Path.Combine( "artifacts", "publish", "public" );

        /// <summary>
        /// Gets or sets the list of packages produced by this dependency. This list is used to configure package source mapping.
        /// The <c>*</c> wildcard is allowed.
        /// By default, the list is set to <c>MyProduct, MyProduct.*</c>.
        /// </summary>
        public string[] PackagePatterns
        {
            get => this._packagePatterns ?? [this.Name, this.Name + ".*"];
            init => this._packagePatterns = value;
        }

        /// <summary>
        /// Gets or sets the order in which products in the same family should be built. This is a poorman version of a recursive build
        /// taking dependencies into account, because PostSharp.Engineering does not know detailed dependencies.
        /// </summary>
        public int? BuildOrder { get; set; }

        // ReSharper disable once InconsistentNaming
        public ConfigurationSpecific<string> MSBuildConfiguration { get; init; } = new( "Debug", "Release", "Release" );

        /// <summary>
        /// Gets or sets the mapping between the build configuration of the referencing repo and the build configuration of the current repo.
        /// This can be overwritten by the referencing repo using <see cref="ParametrizedDependency.ConfigurationMapping"/>.
        /// Normally, choosing the configuration mapping is the concern of the referencing project and not the dependency definition,
        /// but there is an exception for PostSharp.Engineering and therefore this property is needed.
        /// </summary>
        public ConfigurationSpecific<BuildConfiguration> DefaultConfigurationMapping { get; init; } = new(
            BuildConfiguration.Debug,
            BuildConfiguration.Release,
            BuildConfiguration.Public );

        public bool ExcludeFromRecursiveBuild { get; init; }

        public bool AutoUpdateVersion { get; init; } = true;

        public ParametrizedDependency ToDependency() => this.ToDependency( this.DefaultConfigurationMapping );

        public ParametrizedDependency ToDependency( ConfigurationSpecific<BuildConfiguration> configurationMapping )
            => new( this ) { ConfigurationMapping = configurationMapping };

        /// <summary>
        /// Returns a <see cref="ParametrizedDependency"/> that references this definition under a consumer-side <paramref name="alias"/>.
        /// </summary>
        public ParametrizedDependency WithAlias( string alias ) => this.ToDependency() with { Alias = alias };

        public DependencyDefinition(
            ProductFamily productFamily,
            string dependencyName,
            string branch,
            string? releaseBranch,
            VcsRepository vcsRepository,
            CiProjectConfiguration ciProjectConfiguration,
            bool isVersioned = true )
        {
            this.ProductFamily = productFamily;

            this.Name = dependencyName;
            this.VcsRepository = vcsRepository;
            this.Branch = branch;
            this.ReleaseBranch = releaseBranch;
            this.CiConfiguration = ciProjectConfiguration;
            this.IsVersioned = isVersioned;

            productFamily.Register( this );
        }

        public override string ToString() => this.Name;
    }
}