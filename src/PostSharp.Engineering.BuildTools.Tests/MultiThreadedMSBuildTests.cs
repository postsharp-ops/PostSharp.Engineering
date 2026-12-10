// Copyright (c) SharpCrafters s.r.o. See the LICENSE.md file in the root directory of this repository root for details.

using PostSharp.Engineering.BuildTools.Build;
using PostSharp.Engineering.BuildTools.Build.Model;
using PostSharp.Engineering.BuildTools.Build.Solutions;
using PostSharp.Engineering.BuildTools.Utilities;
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

    private string CreateCommandLine( bool multiThreaded, string projectOrSolution, string command )
    {
        var context = TestBuildContext.Create( this._directory );
        var settings = new BuildSettings { BuildConfiguration = BuildConfiguration.Debug, MultiThreaded = multiThreaded };
        settings.Initialize( context );

        return DotNetHelper.CreateCommandLine( context, settings, projectOrSolution, command, "", false, null );
    }

    private static bool HasSwitch( string commandLine ) => (" " + commandLine + " ").Contains( " -mt ", StringComparison.Ordinal );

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
    /// A recursive build passes the settings to the build of each dependency as a command line.
    /// </summary>
    [Fact]
    public void TheSettingIsPassedToTheBuildOfADependency()
    {
        var settings = new BuildSettings { MultiThreaded = true };

        Assert.Contains( "--mt", settings.ToString(), StringComparison.Ordinal );
    }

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
