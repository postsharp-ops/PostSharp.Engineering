// Copyright (c) SharpCrafters s.r.o. See the LICENSE.md file in the root directory of this repository root for details.

using PostSharp.Engineering.BuildTools.Build;
using PostSharp.Engineering.BuildTools.Build.Model;
using PostSharp.Engineering.BuildTools.Build.Solutions;
using PostSharp.Engineering.BuildTools.Dependencies.Definitions;
using PostSharp.Engineering.BuildTools.Utilities;
using Spectre.Console.Cli;
using System;
using System.IO;
using Xunit;

namespace PostSharp.Engineering.BuildTools.Tests;

/// <summary>
/// Tests of the <see cref="BuildSettings.MultiThreaded"/> setting, which passes the <c>-mt</c> switch to MSBuild.
/// </summary>
public sealed class MultiThreadedMSBuildTests : IDisposable
{
    private readonly string _directory = Path.Combine( Path.GetTempPath(), $"msbuild-mt-{Guid.NewGuid():N}" );

    public MultiThreadedMSBuildTests()
    {
        Directory.CreateDirectory( this._directory );
        Directory.CreateDirectory( Path.Combine( this._directory, "artifacts", "logs" ) );
    }

    private string CreateCommandLine(
        bool multiThreaded,
        string projectOrSolution,
        string command,
        TestRunner testRunner = TestRunner.VSTest )
    {
        var product = new Product( MetalamaDependencies.V2026_1.Metalama ) { TestRunner = testRunner };
        var context = TestBuildContext.Create( this._directory, product );
        var settings = new BuildSettings { BuildConfiguration = BuildConfiguration.Debug, MultiThreaded = multiThreaded };
        settings.Initialize( context );

        return DotNetHelper.CreateCommandLine( context, settings, projectOrSolution, command, "", false, null );
    }

    private static bool HasSwitch( string commandLine ) => HasOption( commandLine, "-mt" );

    [Theory]
    [InlineData( "build" )]
    [InlineData( "pack" )]
    [InlineData( "restore" )]
    [InlineData( "test" )]
    public void TheSwitchIsGivenToCommandsThatRunMSBuild( string command )
        => Assert.True( HasSwitch( this.CreateCommandLine( true, "Product.sln", command ) ) );

    [Fact]
    public void TheSwitchIsNotGivenWhenTheSettingIsDisabled()
        => Assert.False( HasSwitch( this.CreateCommandLine( false, "Product.sln", "build" ) ) );

    [Fact]
    public void TheSwitchIsNotGivenToDotNetRun() => Assert.False( HasSwitch( this.CreateCommandLine( true, "Tool.csproj", "run" ) ) );

    [Fact]
    public void TheSwitchIsNotGivenToTheTestOfAnAssembly() => Assert.False( HasSwitch( this.CreateCommandLine( true, "Tests.dll", "test" ) ) );

    /// <summary>
    /// In the mode of Microsoft.Testing.Platform, the .NET SDK 10 and 11 pass the switch to the test applications, which refuse it.
    /// </summary>
    [Theory]
    [InlineData( "Product.sln" )]
    [InlineData( "Tests.csproj" )]
    public void TheSwitchIsNotGivenToATestOfMicrosoftTestingPlatform( string projectOrSolution )
        => Assert.False( HasSwitch( this.CreateCommandLine( true, projectOrSolution, "test", TestRunner.MicrosoftTestingPlatform ) ) );

    /// <summary>
    /// A product that runs its tests with Microsoft.Testing.Platform still builds with the switch.
    /// </summary>
    [Fact]
    public void TheSwitchIsGivenToABuildOfAProductOfMicrosoftTestingPlatform()
        => Assert.True( HasSwitch( this.CreateCommandLine( true, "Product.sln", "build", TestRunner.MicrosoftTestingPlatform ) ) );

    /// <summary>
    /// A recursive build runs <c>Build.ps1</c> of each local dependency with the arguments that
    /// <see cref="BuildSettings.GetDependencyBuildArguments"/> returns. The test parses them back with the parser of the
    /// command line, which also checks that the negative date tag is read as the value of its option.
    /// </summary>
    [Theory]
    [InlineData( true )]
    [InlineData( false )]
    public void TheBuildOfADependencyGetsTheInheritedSettings( bool multiThreaded )
    {
        var settings = new BuildSettings { BuildConfiguration = BuildConfiguration.Release, MultiThreaded = multiThreaded };
        settings.Initialize( TestBuildContext.Create( this._directory ) );

        var dateTag = DateTime.Now;
        var arguments = settings.GetDependencyBuildArguments( dateTag );

        Assert.Equal( multiThreaded, HasOption( arguments, "--mt" ) );

        var parsed = ParseBuildSettings( arguments );

        Assert.True( parsed.Recursive );
        Assert.True( parsed.NoLogo );
        Assert.Equal( dateTag.ToBinary(), parsed.DateTag );

        parsed.Initialize( TestBuildContext.Create( this._directory ) );
        Assert.Equal( BuildConfiguration.Release, parsed.BuildConfiguration );

        if ( multiThreaded )
        {
            Assert.True( parsed.MultiThreaded );
        }
    }

    private static bool HasOption( string commandLine, string option ) => (" " + commandLine + " ").Contains( $" {option} ", StringComparison.Ordinal );

    /// <summary>
    /// Parses a command line of the <c>build</c> command with the same parser as <c>Build.ps1</c>.
    /// </summary>
    private static BuildSettings ParseBuildSettings( string commandLine )
    {
        BuildSettings? result = null;

        var app = new CommandApp();

        app.Configure(
            config =>
            {
                config.PropagateExceptions();
                config.AddDelegate<BuildSettings>( "build", ( _, s ) =>
                {
                    result = s;

                    return 0;
                } );
            } );

        Assert.Equal( 0, app.Run( commandLine.Split( ' ', StringSplitOptions.RemoveEmptyEntries ) ) );

        return Assert.IsType<BuildSettings>( result );
    }

    /// <summary>
    /// The settings are written back to a command line, for example in the logs of a build.
    /// </summary>
    [Fact]
    public void TheCommandLineOfTheSettingsHasTheOption()
        => Assert.Contains( "--mt", new BuildSettings { MultiThreaded = true }.ToString(), StringComparison.Ordinal );

    /// <summary>
    /// Each case uses a variable of its own, because the environment of the process is shared by the tests that run in
    /// parallel.
    /// </summary>
    [Theory]
    [InlineData( "true", true )]
    [InlineData( "True", true )]
    [InlineData( " 1 ", true )]
    [InlineData( "false", false )]
    [InlineData( "0", false )]
    [InlineData( "yes", false )]
    [InlineData( "", false )]
    [InlineData( null, false )]
    public void TheEnvironmentVariableEnablesTheSetting( string? value, bool expected )
    {
        var name = $"ENG_TEST_{Guid.NewGuid():N}";

        Environment.SetEnvironmentVariable( name, value );

        try
        {
            Assert.Equal( expected, BuildSettings.IsEnabledByEnvironmentVariable( name ) );
        }
        finally
        {
            Environment.SetEnvironmentVariable( name, null );
        }
    }

    /// <summary>
    /// Runs a real <c>dotnet build</c>, to check that the SDK accepts the command line that the setting produces.
    /// </summary>
    [Fact]
    public void ABuildWithTheSwitchSucceeds()
    {
        File.WriteAllText(
            Path.Combine( this._directory, "Scenario.proj" ),
            """
            <Project>
                <Target Name="Build">
                    <WriteLinesToFile File="$(MSBuildThisFileDirectory)build.marker" Lines="ran" Overwrite="true" />
                </Target>
                <!-- `dotnet build` restores implicitly, and this project has no SDK to supply the target. -->
                <Target Name="Restore" />
            </Project>
            """ );

        var context = TestBuildContext.Create( this._directory );
        var settings = new BuildSettings { BuildConfiguration = BuildConfiguration.Debug, Verbosity = Verbosity.Minimal, MultiThreaded = true };
        settings.Initialize( context );

        Assert.True( new DotNetSolution( "Scenario.proj" ).Build( context, settings ) );
        Assert.True( File.Exists( Path.Combine( this._directory, "build.marker" ) ), "The `Build` target did not run." );
    }

    public void Dispose()
    {
        try
        {
            Directory.Delete( this._directory, true );
        }
        catch ( IOException )
        {
            // A leftover temporary directory is not worth failing a test over.
        }
    }
}
