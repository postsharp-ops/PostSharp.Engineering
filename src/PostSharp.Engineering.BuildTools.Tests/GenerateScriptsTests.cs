// Copyright (c) SharpCrafters s.r.o. See the LICENSE.md file in the root directory of this repository root for details.

using PostSharp.Engineering.BuildTools.Build.MSBuild;
using PostSharp.Engineering.BuildTools.Build.Model;
using PostSharp.Engineering.BuildTools.Build.Solutions;
using PostSharp.Engineering.BuildTools.Build.Testing;
using PostSharp.Engineering.BuildTools.ContinuousIntegration;
using PostSharp.Engineering.BuildTools.ContinuousIntegration.Model;
using PostSharp.Engineering.BuildTools.Dependencies.Definitions;
using PostSharp.Engineering.BuildTools.Dependencies.Model;
using PostSharp.Engineering.BuildTools.Docker;
using PostSharp.Engineering.BuildTools.Utilities;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Xunit;

namespace PostSharp.Engineering.BuildTools.Tests;

public class GenerateScriptsTests
{
    // Writing 'eng/DockerMounts.g.ps1' requires the dependencies to have been fetched or restored, but the file is
    // excluded from source control and holds machine-local paths. The command must therefore still write the tracked
    // scripts and succeed, as required by the upstream merge, which regenerates the scripts after a conflict
    // resolution in a checkout that has no 'dependencies' directory.
    [Fact]
    public void Execute_SucceedsWhenTheDependenciesCannotBeRead()
    {
        // Reading the dependencies goes through MSBuild, whose assemblies are located at run time. Without this call,
        // the method that reads them cannot even be entered in a test host.
        MSBuildHelper.InitializeLocator();

        using var directory = new TempDirectory();

        var product = new Product( MetalamaDependencies.V2026_1.Metalama )
        {
            // The TeamCity settings and the Dockerfiles have their own tests and need a full product definition.
            GenerateTeamCitySettings = false,
            GenerateDockerfiles = false,
            OverriddenBuildAgentRequirements = new ContainerRequirements( ContainerHostKind.Windows )
        };

        var context = TestBuildContext.Create( directory.Path, product );

        // The directory has no 'eng/Versions.props', so the dependency configuration cannot be read.
        Assert.True( GenerateScriptsCommand.Execute( context, new CommonCommandSettings() ) );

        // The tracked generated files, which are the contract of this command, have been written.
        Assert.True( File.Exists( Path.Combine( directory.Path, "Build.ps1" ) ) );
        Assert.True( File.Exists( Path.Combine( directory.Path, "build.sh" ) ) );
        Assert.True( File.Exists( Path.Combine( directory.Path, "DockerBuild.ps1" ) ) );
        Assert.True( File.Exists( Path.Combine( directory.Path, "eng", "RunClaude.ps1" ) ) );

        // The git-ignored mount file has been skipped.
        Assert.False( File.Exists( Path.Combine( directory.Path, "eng", "DockerMounts.g.ps1" ) ) );
    }

    /// <summary>
    private static Product CreateProduct( params DockerTestsAdditionalCiBuildConfiguration[] configurations )
        => new( MetalamaDependencies.V2026_1.Metalama )
        {
            GenerateTeamCitySettings = false, GenerateDockerfiles = false, AdditionalCiBuildConfigurations = [.. configurations]
        };

    /// <summary>
    /// The launcher is generated for a product that declares a Docker test configuration, and not for one that does
    /// not. Emitting it everywhere would put a script into repositories with nothing for it to run, where it would
    /// read as a suite that someone had forgotten to populate.
    /// </summary>
    /// <remarks>
    /// It goes into the engineering directory, beside the other generated scripts, rather than at the repository
    /// root. The root of a product is crowded, and nothing about this script needs to be there: it resolves the
    /// repository from its own location.
    /// </remarks>
    [Fact]
    public void RunDockerTests_IsGeneratedOnlyForAProductThatDeclaresOne()
    {
        MSBuildHelper.InitializeLocator();

        using ( var directory = new TempDirectory() )
        {
            var product = CreateProduct();

            Assert.True( GenerateScriptsCommand.Execute( TestBuildContext.Create( directory.Path, product ), new CommonCommandSettings() ) );
            Assert.False( File.Exists( Path.Combine( directory.Path, product.EngineeringDirectory, "RunDockerTests.ps1" ) ) );

            // Nor at the root, which is where it used to go.
            Assert.False( File.Exists( Path.Combine( directory.Path, "RunDockerTests.ps1" ) ) );
        }

        using ( var directory = new TempDirectory() )
        {
            var product = CreateProduct(
                new DockerTestsAdditionalCiBuildConfiguration( "DockerTests", "Docker Tests", DockerTestPlatform.LinuxX64, "Tests/Containers" ) );

            Assert.True( GenerateScriptsCommand.Execute( TestBuildContext.Create( directory.Path, product ), new CommonCommandSettings() ) );

            var launcher = Path.Combine( directory.Path, product.EngineeringDirectory, "RunDockerTests.ps1" );
            Assert.True( File.Exists( launcher ) );

            // The root stays clear.
            Assert.False( File.Exists( Path.Combine( directory.Path, "RunDockerTests.ps1" ) ) );

            // The declared directory reaches the launcher through generation rather than through the arguments of the
            // configuration, so this is what proves a product's choice is honoured.
            Assert.Contains( "$DockerTestsPath = 'Tests/Containers'", File.ReadAllText( launcher ), StringComparison.Ordinal );
        }
    }

    /// <summary>
    /// The runner of the test archives is generated for a product that publishes them, and not for one that does not. The
    /// results directory of the product reaches it through generation.
    /// </summary>
    [Fact]
    public void RunTests_IsGeneratedOnlyForAProductWithTestArchives()
    {
        MSBuildHelper.InitializeLocator();

        using ( var directory = new TempDirectory() )
        {
            var product = CreateProduct();

            Assert.True( GenerateScriptsCommand.Execute( TestBuildContext.Create( directory.Path, product ), new CommonCommandSettings() ) );
            Assert.False( File.Exists( Path.Combine( directory.Path, product.EngineeringDirectory, TestArchives.ScriptName ) ) );
        }

        using ( var directory = new TempDirectory() )
        {
            var product = new Product( MetalamaDependencies.V2026_1.Metalama )
            {
                GenerateTeamCitySettings = false,
                GenerateDockerfiles = false,
                Solutions = [new DotNetSolution( "Tests.sln" ) { ContainsTestApplications = true }]
            };

            Assert.True( GenerateScriptsCommand.Execute( TestBuildContext.Create( directory.Path, product ), new CommonCommandSettings() ) );

            var runner = Path.Combine( directory.Path, product.EngineeringDirectory, TestArchives.ScriptName );
            Assert.True( File.Exists( runner ) );
            Assert.Contains( "$TestResultsPath = 'artifacts/testResults'", File.ReadAllText( runner ), StringComparison.Ordinal );
        }
    }

    /// <summary>
    /// One launcher is generated for the whole repository, so configurations that name different test directories
    /// cannot both be honoured. Silently generating one of them would leave the other platform running a suite it
    /// never declared.
    /// </summary>
    [Fact]
    public void RunDockerTests_RefusesConfigurationsThatDisagreeAboutTheDirectory()
    {
        MSBuildHelper.InitializeLocator();

        using var directory = new TempDirectory();

        var product = CreateProduct(
            new DockerTestsAdditionalCiBuildConfiguration( "A", "A", DockerTestPlatform.LinuxX64, "Tests/One" ),
            new DockerTestsAdditionalCiBuildConfiguration( "B", "B", DockerTestPlatform.WindowsX64, "Tests/Two" ) );

        var exception = Assert.Throws<InvalidOperationException>( () => GenerateScriptsCommand.Execute(
                                                                      TestBuildContext.Create( directory.Path, product ),
                                                                      new CommonCommandSettings() ) );

        Assert.Contains( "Tests/One", exception.Message, StringComparison.Ordinal );
        Assert.Contains( "Tests/Two", exception.Message, StringComparison.Ordinal );
    }

    /// A consolidated product drives the build of the other repositories through Orchestrator.ps1, whose product list
    /// used to be maintained by hand in the consolidated repository. A product missing from that list is never bumped
    /// and never deployed, and nothing reports it, so the list is generated from the source dependencies instead.
    /// </summary>
    [Fact]
    public void Orchestrator_ListsEverySourceDependencyThenTheRepositoryItself()
    {
        MSBuildHelper.InitializeLocator();

        using var directory = new TempDirectory();

        var product = new Product( MetalamaDependencies.V2027_0.Consolidated )
        {
            GenerateTeamCitySettings = false,
            GenerateDockerfiles = false,
            OverriddenBuildAgentRequirements = new ContainerRequirements( ContainerHostKind.Windows )
        };

        Assert.True( GenerateScriptsCommand.Execute( TestBuildContext.Create( directory.Path, product ), new CommonCommandSettings() ) );

        var orchestrator = Path.Combine( directory.Path, "Orchestrator.ps1" );
        Assert.True( File.Exists( orchestrator ) );

        // The line endings of the generated file are those of the embedded resource, which differ from the ones a
        // literal in this file takes when it is checked out, so both sides are normalized before they are compared.
        var text = NormalizeLineEndings( File.ReadAllText( orchestrator ) );

        // Backstage comes first because it is declared first, which is the order the products have to be built in, and
        // the repository of the consolidated product itself comes last.
        var expectedProducts = string.Join(
            "\n",
            "$products = @(",
            "    \"$repo/source-dependencies/Backstage\",",
            "    \"$repo/source-dependencies/Metalama.Compiler\",",
            "    \"$repo/source-dependencies/Metalama\",",
            "    \"$repo/source-dependencies/Metalama.Community\",",
            "    \"$repo/source-dependencies/Metalama.Mcp\",",
            "    \"$repo/source-dependencies/Metalama.Premium\",",
            "    \"$repo/source-dependencies/Metalama.Samples\",",
            "    \"$repo/source-dependencies/Metalama.Documentation\",",
            "    \"$repo/source-dependencies/Metalama.Tests.NopCommerce\",",
            "    $repo",
            ")" );

        Assert.Contains( expectedProducts, text, StringComparison.Ordinal );

        // The hand-written script ran the last product a second time when every product had succeeded, so the
        // consolidated repository bumped, pre-published and post-published twice.
        Assert.DoesNotContain( "& $fullPath @args\n    exit 0", text, StringComparison.Ordinal );
    }

    /// <summary>
    /// Only a consolidated product drives the build of other repositories, so no other product is given the script.
    /// </summary>
    [Fact]
    public void Orchestrator_IsNotGeneratedForAnOrdinaryProduct()
    {
        MSBuildHelper.InitializeLocator();

        using var directory = new TempDirectory();

        var product = new Product( MetalamaDependencies.V2026_1.Metalama )
        {
            GenerateTeamCitySettings = false,
            GenerateDockerfiles = false,
            OverriddenBuildAgentRequirements = new ContainerRequirements( ContainerHostKind.Windows )
        };

        Assert.True( GenerateScriptsCommand.Execute( TestBuildContext.Create( directory.Path, product ), new CommonCommandSettings() ) );

        Assert.False( File.Exists( Path.Combine( directory.Path, "Orchestrator.ps1" ) ) );
    }

    /// <summary>
    /// The order is a topological sort of the dependency graph. Declaration order only breaks ties between products
    /// that no dependency relates, so that the generated script changes when the graph does and not otherwise.
    /// </summary>
    [Fact]
    public void BuildOrder_FollowsTheDependencyGraph()
    {
        var ordered = EmbeddedResourceHelper.GetBuildOrder( MetalamaDependencies.V2027_0.Consolidated.SourceDependencies )
            .Select( d => d.Name );

        Assert.Equal(
            [
                "Backstage",
                "Metalama.Compiler",
                "Metalama",
                "Metalama.Community",
                "Metalama.Mcp",
                "Metalama.Premium",
                "Metalama.Samples",
                "Metalama.Documentation",
                "Metalama.Tests.NopCommerce"
            ],
            ordered );
    }

    /// <summary>
    /// Every product follows the products it depends on, directly or through another product. This is the property the
    /// order exists for: a product reads the versions of its dependencies, so a dependency bumped after its consumer
    /// leaves the consumer pinned to the previous version. It is asserted on the reversed input as well, because an
    /// order that merely echoed its input would satisfy the declared one by accident.
    /// </summary>
    [Fact]
    public void BuildOrder_PutsEveryDependencyBeforeItsConsumer()
    {
        AssertBuildOrder( MetalamaDependencies.V2027_0.Consolidated );
        AssertBuildOrder( PostSharpDependencies.V2027_0.Consolidated );

        static void AssertBuildOrder( DependencyDefinition consolidated )
        {
            AssertOrderOf( consolidated, consolidated.SourceDependencies );
            AssertOrderOf( consolidated, Enumerable.Reverse( consolidated.SourceDependencies ).ToArray() );
        }

        static void AssertOrderOf( DependencyDefinition consolidated, DependencyDefinition[] input )
        {
            var ordered = EmbeddedResourceHelper.GetBuildOrder( input );

            Assert.Equal( input.Length, ordered.Length );

            for ( var i = 0; i < ordered.Length; i++ )
            {
                var reachable = GetReachable( ordered[i] );

                for ( var j = i + 1; j < ordered.Length; j++ )
                {
                    Assert.False(
                        reachable.Contains( ordered[j] ),
                        $"'{consolidated.Name}' builds '{ordered[i].Name}' before '{ordered[j].Name}', which it depends on." );
                }
            }
        }

        static HashSet<DependencyDefinition> GetReachable( DependencyDefinition definition )
        {
            var reachable = new HashSet<DependencyDefinition>();
            var pending = new Stack<DependencyDefinition>();
            pending.Push( definition );

            while ( pending.Count > 0 )
            {
                var current = pending.Pop();

                foreach ( var next in current.Dependencies.Select( d => d.Definition ).Concat( current.SourceDependencies ) )
                {
                    if ( reachable.Add( next ) )
                    {
                        pending.Push( next );
                    }
                }
            }

            return reachable;
        }
    }

    /// <summary>
    /// The token of an organization other than the one of the product reaches the build as an environment variable, and
    /// the bump of a consolidated product runs in a container, so DockerBuild.ps1 has to forward it. Its name is not one
    /// of EnvironmentVariableNames.All, because which organizations a product reaches is a property of the product, so
    /// it is added to the forwarded list by the generator and a regression there would surface only during a release.
    /// </summary>
    [Fact]
    public void DockerBuild_ForwardsTheTokenOfEveryOtherOrganizationOfAConsolidatedProduct()
    {
        // Backstage is in 'postsharp-ops', while the consolidated products are in 'metalama' and 'postsharp'.
        AssertForwarded( MetalamaDependencies.V2027_0.Consolidated );
        AssertForwarded( PostSharpDependencies.V2027_0.Consolidated );

        static void AssertForwarded( DependencyDefinition consolidated )
        {
            var variables = GetForwardedEnvironmentVariables( consolidated );

            Assert.Contains( "GITHUB_TOKEN_POSTSHARP_OPS", variables );

            // The token of the organization of the product itself is still forwarded under the ordinary name.
            Assert.Contains( "GITHUB_TOKEN", variables );
        }
    }

    /// <summary>
    /// A product that reaches a single GitHub organization receives a single token, so the forwarded list is not
    /// widened for every product.
    /// </summary>
    [Fact]
    public void DockerBuild_ForwardsNoExtraTokenForAProductOfASingleOrganization()
    {
        var variables = GetForwardedEnvironmentVariables( MetalamaDependencies.V2026_1.Metalama );

        Assert.Contains( "GITHUB_TOKEN", variables );
        Assert.DoesNotContain( variables, v => v.StartsWith( "GITHUB_TOKEN_", StringComparison.Ordinal ) );
    }

    /// <summary>
    /// Generates the scripts of a product and returns the environment variables that the generated DockerBuild.ps1
    /// forwards into the container.
    /// </summary>
    private static string[] GetForwardedEnvironmentVariables( DependencyDefinition definition )
    {
        MSBuildHelper.InitializeLocator();

        using var directory = new TempDirectory();

        var product = new Product( definition )
        {
            GenerateTeamCitySettings = false,
            GenerateDockerfiles = false,
            OverriddenBuildAgentRequirements = new ContainerRequirements( ContainerHostKind.Windows )
        };

        Assert.True( GenerateScriptsCommand.Execute( TestBuildContext.Create( directory.Path, product ), new CommonCommandSettings() ) );

        const string prefix = "$EnvironmentVariables = '";

        var line = Assert.Single(
            File.ReadAllLines( Path.Combine( directory.Path, "DockerBuild.ps1" ) ),
            l => l.StartsWith( prefix, StringComparison.Ordinal ) );

        return line[prefix.Length..line.LastIndexOf( '\'' )].Split( ',' );
    }

    /// <summary>
    /// DockerBuild.ps1 builds the default Dockerfile of the product when it is called without -Dockerfile, so a product
    /// whose build needs another image than build.Dockerfile can be built with a plain '.\DockerBuild.ps1 build'.
    /// </summary>
    [Theory]
    [InlineData( null, "build" )]
    [InlineData( "vs17-build", "vs17-build" )]
    public void DockerBuild_CarriesTheDefaultDockerfileOfTheProduct( string? stem, string expected )
    {
        MSBuildHelper.InitializeLocator();

        using var directory = new TempDirectory();

        var product = CreateProductWithDefaultDockerfile( stem, generateDockerfiles: false );

        Assert.True( GenerateScriptsCommand.Execute( TestBuildContext.Create( directory.Path, product ), new CommonCommandSettings() ) );

        Assert.Contains(
            $"$DefaultDockerfileStem = '{expected}'",
            File.ReadAllLines( Path.Combine( directory.Path, "DockerBuild.ps1" ) ) );
    }

    /// <summary>
    /// A default Dockerfile that no chain produces would only fail on the machine of the person who builds the product,
    /// so generate-scripts refuses it.
    /// </summary>
    [Theory]
    [InlineData( null, true )]
    [InlineData( "missing", false )]
    public void Execute_RefusesADefaultDockerfileThatIsNotGenerated( string? stem, bool succeeds )
    {
        MSBuildHelper.InitializeLocator();

        using var directory = new TempDirectory();

        var product = CreateProductWithDefaultDockerfile( stem, generateDockerfiles: true );

        Assert.Equal( succeeds, GenerateScriptsCommand.Execute( TestBuildContext.Create( directory.Path, product ), new CommonCommandSettings() ) );
    }

    // A null stem leaves the property unset, so that the default of the property is what is tested.
    private static Product CreateProductWithDefaultDockerfile( string? stem, bool generateDockerfiles )
        => stem == null
            ? new Product( MetalamaDependencies.V2026_1.Metalama )
            {
                GenerateTeamCitySettings = false,
                GenerateDockerfiles = generateDockerfiles,
                OverriddenBuildAgentRequirements = new ContainerRequirements( ContainerHostKind.Windows )
            }
            : new Product( MetalamaDependencies.V2026_1.Metalama )
            {
                GenerateTeamCitySettings = false,
                GenerateDockerfiles = generateDockerfiles,
                OverriddenBuildAgentRequirements = new ContainerRequirements( ContainerHostKind.Windows ),
                DefaultDockerfileStem = stem
            };

    private static string NormalizeLineEndings( string text ) => text.Replace( "\r\n", "\n", StringComparison.Ordinal );

    [Fact]
    public void GetUnfetchedDependencies_ReturnsTheDependenciesThatHaveNoVersionFile()
    {
        var fetched = DependencySource.CreateRestoredDependency( null, DependencyConfigurationOrigin.Default );
        fetched.VersionFile = "dependencies/Fetched/Fetched.version.props";

        var dependencies = new Dictionary<string, DependencySource>
        {
            // A feed dependency is consumed from a package feed, so it has no local directory to mount.
            ["Feed"] = DependencySource.CreateFeed( "1.0.0", DependencyConfigurationOrigin.Default ),
            ["Fetched"] = fetched,
            ["Unfetched"] = DependencySource.CreateRestoredDependency( null, DependencyConfigurationOrigin.Default )
        };

        Assert.Equal( new[] { "Unfetched" }, GenerateScriptsCommand.GetUnfetchedDependencies( dependencies ) );
    }
}