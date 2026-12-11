// Copyright (c) SharpCrafters s.r.o. See the LICENSE.md file in the root directory of this repository root for details.

using JetBrains.Annotations;
using PostSharp.Engineering.BuildTools.Build;
using PostSharp.Engineering.BuildTools.ContinuousIntegration;
using PostSharp.Engineering.BuildTools.ContinuousIntegration.Model;
using PostSharp.Engineering.BuildTools.Dependencies.Model;
using PostSharp.Engineering.BuildTools.Tools.TeamCity;
using System;
using System.IO;

namespace PostSharp.Engineering.BuildTools.Dependencies.Definitions;

public static partial class MetalamaDependencies
{
    // ReSharper disable once InconsistentNaming

    [PublicAPI]
    public static class V2027_0
    {
        private class MetalamaDependencyDefinition : DependencyDefinition
        {
            public MetalamaDependencyDefinition(
                string dependencyName,
                VcsProvider vcsProvider,
                MetalamaGitHubOrganization? organization,
                bool isVersioned = true,
                string? parentCiProjectId = null,
                string? customCiProjectName = null,
                string? customBranch = null,
                string? customReleaseBranch = null,
                string? customRepositoryName = null,
                bool pullRequestRequiresStatusCheck = true,
                string? vcsRootProjectId = null )
                : base(
                    Family,
                    dependencyName,
                    customBranch ?? $"develop/{Family.Version}",
                    customReleaseBranch ?? $"release/{Family.Version}",
                    CreateMetalamaVcsRepository(
                        customRepositoryName ?? dependencyName,
                        vcsProvider,
                        organization,
                        customBranch == null && customReleaseBranch == null
                            ? null
                            : $"DefaultBranch_{dependencyName.Replace( ".", "", StringComparison.Ordinal )}" ),
                    TeamCityHelper.CreateConfiguration(
                        parentCiProjectId == null
                            ? TeamCityHelper.GetProjectId( dependencyName, _projectName, Family.Version )
                            : TeamCityHelper.GetProjectIdWithParentProjectId( dependencyName, parentCiProjectId ),
                        isVersioned,
                        pullRequestRequiresStatusCheck: pullRequestRequiresStatusCheck,
                        vcsRootProjectId: vcsRootProjectId ),
                    isVersioned )
            {
                this.GitHubAppConnectionId = GetGitHubAppConnectionId( organization );
            }
        }

        public static ProductFamily Family { get; } = new(
            _projectName,
            "2027.0",
            DevelopmentDependencies.Family,
            PostSharpDependencies.V2027_0.Family,
            BackstageDependencies.V2027_0.Family )
        {
            UpstreamProductFamily = V2026_1.Family,
            ConsolidatedProjectName = "Metalama.Consolidated",
            GitHubAppConnectionId = GitHubAppConnections.Metalama,

            // This family pins Visual Studio 2026 18.11, which installs the .NET 10 SDK 10.0.403 through the
            // Microsoft.NetCore.Component.SDK component. Two .NET 10 feature bands in the same build image make
            // MSBuildSDKsPath and MSBuildExtensionsPath resolve to different SDK directories, so the family uses the
            // version that Visual Studio ships instead of the default one. The families that are still on Visual
            // Studio 2022 keep the default, because Visual Studio 2022 ships no .NET 10 SDK.
            PreferredVersions = new PreferredDotNetVersions { DotNetSdk = new PreferredDotNetSdkVersions { V_10_0 = "10.0.403" } }

            // DownstreamProductFamily = V2027_1.Family
        };

        // The release build is intentionally used for the debug configuration because we want dependencies to consume the release
        // build, for performance reasons. The debug build will be used only locally, and for this we don't need a configuration here.
        public static DependencyDefinition MetalamaCompiler { get; } =
            new MetalamaDependencyDefinition(
                "Metalama.Compiler",
                VcsProvider.GitHub,
                MetalamaGitHubOrganization.Metalama )
            {
                EngineeringDirectory = "eng-Metalama",
                AdditionalEngineeringDirectories = ["eng"],
#pragma warning disable CS0618 // Type or member is obsolete
                ParametricPrivateArtifactsDirectory = Path.Combine( "artifacts", "packages", "$(MSBuildConfiguration)", "Shipping" ),
#pragma warning restore CS0618 // Type or member is obsolete
                Dependencies = [DevelopmentDependencies.PostSharpEngineering]
            };

        public static DependencyDefinition Metalama { get; } =
            new MetalamaDependencyDefinition(
                "Metalama",
                VcsProvider.GitHub,
                MetalamaGitHubOrganization.Metalama )
            {
                PackagePatterns =
                [
                    // Metalama.Backstage is not built here any more. It is a product customization of SharpCrafters.Backstage,
                    // which is a product of its own family. See BackstageDependencies.
                    "Metalama.Framework*",
                    "Metalama.Extensions.DependencyInjection",
                    "Metalama.Extensions.DependencyInjection.ServiceLocator",
                    "Metalama.Extensions.Metrics",
                    "Metalama.Extensions.Multicast",
                    "Metalama.Extensions.DiffEngine",
                    "Metalama.Extensions.HtmlWriter",
                    "Metalama.Patterns.Caching",
                    "Metalama.Patterns.Caching.Aspects",
                    "Metalama.Patterns.Caching.Backend",
                    "Metalama.Patterns.Caching.TestHelpers",
                    "Metalama.Patterns.Contracts",
                    "Metalama.Patterns.Immutability",
                    "Metalama.Patterns.Memoization",
                    "Metalama.Patterns.Observability",
                    "Metalama.Patterns.TestHelpers",
                    "Metalama.Patterns.Wpf",

                    // The host of the design-time pipeline in a test process, with which Metalama.Vsx tests its Metalama plugin.
                    "Metalama.DesignTime.Hosting",
                    "Metalama.Introspection.Navigation",
                    "Metalama.LinqPad",
                    "Metalama.Migration",
                    "Metalama.Testing.*",
                    "Metalama.Tool",
                    "Flashtrace*"
                ],
                Dependencies =
                [
                    DevelopmentDependencies.PostSharpEngineering,

                    // A snapshot dependency, unlike the other cross-family references: Backstage is a core component
                    // that Metalama is developed against continuously, so a Backstage build chains into this build.
                    BackstageDependencies.V2027_0.Backstage,
                    MetalamaCompiler.ToDependency(
                        new ConfigurationSpecific<BuildConfiguration>( BuildConfiguration.Release, BuildConfiguration.Release, BuildConfiguration.Public ) )
                ]
            };

        public static DependencyDefinition MetalamaPremium { get; } =
            new MetalamaDependencyDefinition(
                "Metalama.Premium",
                VcsProvider.GitHub,
                MetalamaGitHubOrganization.Metalama )
            {
                PackagePatterns =
                [
                    "Metalama.Extensions.Architecture",
                    "Metalama.Extensions.CodeFixes",
                    "Metalama.Extensions.CodeFixes.Redist",
                    "Metalama.Extensions.Interceptors",
                    "Metalama.Extensions.Interceptors.Redist",
                    "Metalama.Extensions.Validation",
                    "Metalama.Extensions.Validation.Redist",
                    "Metalama.Patterns.Caching.Backends.Azure",
                    "Metalama.Patterns.Caching.Backends.Redis",
                    "Metalama.Licensing"
                ],

                // Metalama.Premium merges the Backstage assemblies into its licensing build task, so it needs the package
                // source mapping and the version of Backstage in addition to those of Metalama.
                Dependencies = [DevelopmentDependencies.PostSharpEngineering, Metalama, BackstageDependencies.V2027_0.Backstage]
            };

        public static DependencyDefinition MetalamaSamples { get; } =
            new MetalamaDependencyDefinition(
                "Metalama.Samples",
                VcsProvider.GitHub,
                MetalamaGitHubOrganization.Metalama )
            {
                CodeStyle = "Metalama.Samples",
                PackagePatterns = ["Metalama.Documentation.QuickStart"],
                Dependencies = [DevelopmentDependencies.PostSharpEngineering, MetalamaPremium]
            };

        public static DependencyDefinition TimelessDotNetEngineer { get; } =
            new MetalamaDependencyDefinition(
                "TimelessDotNetEngineer",
                VcsProvider.GitHub,
                MetalamaGitHubOrganization.PostSharp ) { CodeStyle = "Metalama.Samples" };

        public static DependencyDefinition MetalamaCommunity { get; } =
            new MetalamaDependencyDefinition(
                "Metalama.Community",
                VcsProvider.GitHub,
                MetalamaGitHubOrganization.Metalama ) { Dependencies = [DevelopmentDependencies.PostSharpEngineering, Metalama] };

        // The MCP server, a .NET tool. It was built in the Metalama repository until 2027.0, and is released with the
        // other products of the family, at the same version.
        public static DependencyDefinition MetalamaMcp { get; } =
            new MetalamaDependencyDefinition(
                "Metalama.Mcp",
                VcsProvider.GitHub,
                MetalamaGitHubOrganization.Metalama )
            {
                PackagePatterns = ["Metalama.Mcp"], Dependencies = [DevelopmentDependencies.PostSharpEngineering, Metalama]
            };

        public static DependencyDefinition MetalamaDocumentation { get; } =
            new MetalamaDependencyDefinition(
                "Metalama.Documentation",
                VcsProvider.GitHub,
                MetalamaGitHubOrganization.Metalama )
            {
                Dependencies = [DevelopmentDependencies.PostSharpEngineering, MetalamaSamples, MetalamaMcp], SourceDependencies = [MetalamaSamples, MetalamaCommunity]
            };

        public static DependencyDefinition NopCommerce { get; } =
            new MetalamaDependencyDefinition(
                "Metalama.Tests.NopCommerce",
                VcsProvider.GitHub,
                MetalamaGitHubOrganization.Metalama,
                false,
                parentCiProjectId: $"Metalama_Metalama{Family.VersionWithoutDots}_MetalamaTests",
                vcsRootProjectId: $"Metalama_Metalama{Family.VersionWithoutDots}",
                customBranch: $"dev/{Family.Version}" ) { Dependencies = [DevelopmentDependencies.PostSharpEngineering, Metalama] };

        public static DependencyDefinition DotNetSdkTests { get; } =
            new MetalamaDependencyDefinition(
                "Metalama.Tests.DotNetSdk",
                VcsProvider.GitHub,
                MetalamaGitHubOrganization.Metalama,
                false,
                parentCiProjectId: $"Metalama_Metalama{Family.VersionWithoutDots}_MetalamaTests",
                vcsRootProjectId: $"Metalama_Metalama{Family.VersionWithoutDots}" )
            {
                Dependencies = [DevelopmentDependencies.PostSharpEngineering, Metalama, MetalamaPremium]
            };

        public static DependencyDefinition MetalamaPerformance { get; } =
            new MetalamaDependencyDefinition(
                "Metalama.Performance",
                VcsProvider.GitHub,
                MetalamaGitHubOrganization.Metalama,
                false ) { Dependencies = [DevelopmentDependencies.PostSharpEngineering, Metalama] };

        public static DependencyDefinition Consolidated { get; } =
            new MetalamaDependencyDefinition(
                "Metalama.Consolidated",
                VcsProvider.GitHub,
                MetalamaGitHubOrganization.Metalama,
                false,
                customRepositoryName: "Metalama.Consolidated" )
            {
                IsConsolidated = true,
                Dependencies =
                [
                    DevelopmentDependencies.PostSharpEngineering,

                    // Backstage belongs to another family, but every product of this line is built and deployed
                    // against it, so it is bumped and deployed with them.
                    BackstageDependencies.V2027_0.Backstage,
                    MetalamaCompiler.ToDependency(
                        new ConfigurationSpecific<BuildConfiguration>( BuildConfiguration.Release, BuildConfiguration.Release, BuildConfiguration.Public ) ),
                    Metalama,
                    MetalamaCommunity,
                    MetalamaMcp,
                    MetalamaPremium,
                    MetalamaSamples,
                    MetalamaDocumentation
                ],
                SourceDependencies =
                [
                    BackstageDependencies.V2027_0.Backstage,
                    MetalamaCompiler,
                    Metalama,
                    MetalamaCommunity,
                    MetalamaMcp,
                    MetalamaPremium,
                    MetalamaSamples,
                    MetalamaDocumentation,
                    NopCommerce
                ]
            };
    }
}