// Copyright (c) SharpCrafters s.r.o. See the LICENSE.md file in the root directory of this repository root for details.

using JetBrains.Annotations;
using PostSharp.Engineering.BuildTools.Build.Model;
using Spectre.Console.Cli;
using System;
using System.Collections.Immutable;
using System.ComponentModel;
using System.Text;
using Environment = System.Environment;

#pragma warning disable CA1305

namespace PostSharp.Engineering.BuildTools.Build
{
    /// <summary>
    /// Settings for <see cref="BuildCommand"/>, <see cref="PrepareCommand"/> and <see cref="CleanCommand"/>.
    /// </summary>
    [PublicAPI]
    public class BuildSettings : BaseBuildSettings
    {
        private string? _solutionId;

        protected override void AppendSettings( StringBuilder stringBuilder )
        {
            base.AppendSettings( stringBuilder );

            if ( this.BuildNumber != null )
            {
                stringBuilder.Append( $"--buildNumber {this.BuildNumber} " );
            }

            if ( this.BuildType != null )
            {
                stringBuilder.Append( $"--buildType {this.BuildType} " );
            }

            if ( this.Verbosity != Verbosity.Minimal )
            {
                stringBuilder.Append( $"-v {this.Verbosity} " );
            }

            if ( this.NoDependencies )
            {
                stringBuilder.Append( "--no-dependencies " );
            }

            if ( this.NoRestore )
            {
                stringBuilder.Append( "--no-restore " );
            }

            if ( this.IncludeTests )
            {
                stringBuilder.Append( "--include-tests " );
            }

            if ( this.NoConcurrency )
            {
                stringBuilder.Append( "--no-concurrency " );
            }

            this.AppendInheritedSettings( stringBuilder );

            if ( this.SolutionId != null )
            {
                stringBuilder.Append( $"--solution {this.SolutionId} " );
            }

            if ( this.LastSolution != null )
            {
                stringBuilder.Append( $"--to {this.LastSolution} " );
            }

            if ( this.Recursive )
            {
                stringBuilder.Append( "--recursive " );
            }

            if ( this.DateTag != null )
            {
                AppendDateTag( stringBuilder, this.DateTag.Value );
            }

            if ( this.NoSign )
            {
                stringBuilder.Append( "--no-sign " );
            }

            if ( this.CreateZip )
            {
                stringBuilder.Append( "--zip " );
            }

            if ( this.CreateConsolidatedDirectory )
            {
                stringBuilder.Append( "--consolidated " );
            }

            if ( this.AnalyzeCoverage )
            {
                stringBuilder.Append( "--analyze-coverage " );
            }

            if ( !string.IsNullOrEmpty( this.UserName ) )
            {
                stringBuilder.Append( $"--user {this.UserName}" );
            }
        }

        /// <summary>
        /// Appends the <c>--if-older</c> option.
        /// </summary>
        /// <remarks>
        /// The value is joined to the option with <c>=</c>. The binary form of a local <see cref="DateTime"/> is negative, and
        /// a separate argument that starts with <c>-</c> would be read as an option.
        /// </remarks>
        private static void AppendDateTag( StringBuilder stringBuilder, long dateTag )
            => stringBuilder.Append( $"--if-older={dateTag} " );

        /// <summary>
        /// Appends the options that a recursive build passes on to the build of each local dependency.
        /// <see cref="AppendSettings"/> and <see cref="GetDependencyBuildArguments"/> both call this method, so an option
        /// added here reaches both command lines.
        /// </summary>
        private void AppendInheritedSettings( StringBuilder stringBuilder )
        {
            if ( this.MultiThreaded )
            {
                stringBuilder.Append( "--mt " );
            }
        }

        /// <summary>
        /// Gets the arguments of <c>Build.ps1</c> that build a local dependency during a recursive build.
        /// </summary>
        /// <param name="dateTag">The time at which the recursive build started. A dependency that has a newer build is not built again.</param>
        /// <remarks>
        /// The dependency inherits the environment of this process, so <c>ENG_MSBUILD_MT</c> reaches it without an argument.
        /// The <c>--mt</c> argument is still required when the command line, and not the environment variable, enabled the
        /// multithreaded mode.
        /// </remarks>
        internal string GetDependencyBuildArguments( DateTime dateTag )
        {
            var stringBuilder = new StringBuilder( "build " );

            stringBuilder.Append( "--recursive " );
            AppendDateTag( stringBuilder, dateTag.ToBinary() );
            stringBuilder.Append( "--nologo " );
            this.AppendConfiguration( stringBuilder );
            this.AppendInheritedSettings( stringBuilder );

            return stringBuilder.ToString().Trim();
        }

        [Description( "Creates a numbered build (typically for an internal CI build). This option is ignored when the build configuration is 'Public'." )]
        [CommandOption( "--buildNumber" )]
        public int? BuildNumber { get; set; }

        [Description( "Specifies the name of the build type in TeamCity." )]
        [CommandOption( "--buildType" )]
        public string? BuildType { get; set; }

        [Description( "Sets the verbosity" )]
        [CommandOption( "-v|--verbosity" )]
        [DefaultValue( Verbosity.Minimal )]
        public Verbosity Verbosity { get; set; }

        [Description( "Executes only the current command, but not the previous command" )]
        [CommandOption( "--no-dependencies" )]
        public bool NoDependencies { get; set; }

        [Description( "Does not restore package before executing the command" )]
        [CommandOption( "--no-restore" )]
        public bool NoRestore { get; set; }

        [Description( "Determines whether test-only assemblies should be included in the operation" )]
        [CommandOption( "--include-tests" )]
        public bool IncludeTests { get; set; }

        [Description( "Disables concurrent processing" )]
        [CommandOption( "--no-concurrency" )]
        public bool NoConcurrency { get; set; }

        /// <summary>
        /// Gets or sets a value indicating whether MSBuild runs in its multithreaded mode, which the <c>-mt</c> switch enables.
        /// </summary>
        /// <remarks>
        /// <para>
        /// The default value comes from the <c>ENG_MSBUILD_MT</c> environment variable, which enables the mode when its value is
        /// <c>true</c> or <c>1</c>. On TeamCity, the <c>env.ENG_MSBUILD_MT</c> parameter sets this variable. The command line
        /// can enable the mode, but cannot disable it when the variable enables it.
        /// </para>
        /// <para>
        /// The switch is given to <c>dotnet</c> and to <c>MSBuild.exe</c>, except for <c>dotnet run</c> and for a
        /// <c>dotnet test</c> that runs an assembly, which do not run MSBuild. It is not given to <c>dotnet test</c> in the mode
        /// of Microsoft.Testing.Platform either, because the .NET SDK forwards it to MSBuild only from .NET 12 Preview 1.
        /// MSBuild 18.0 (.NET SDK 10.0.1xx) and later versions accept the switch.
        /// </para>
        /// </remarks>
        [Description(
            "Runs MSBuild in its multithreaded mode (the -mt switch). The default is the value of the ENG_MSBUILD_MT environment variable, "
            + "which can be set from a TeamCity parameter named env.ENG_MSBUILD_MT." )]
        [CommandOption( "--mt" )]
        public bool MultiThreaded { get; set; } = IsEnabledByEnvironmentVariable( EnvironmentVariableNames.MSBuildMultiThreaded );

        [Description( "Passed the --disable-build-servers option to dotnet build." )]
        [CommandOption( "--disable-build-servers" )]
        public bool DisableBuildServers { get; set; }

        [Description(
            "Specifies the solution that should be built: its id, its alias, or its name with or without the extension, as the `list-solutions` command shows them. "
            + "Setting this property automatically adds the --no-dependencies option." )]
        [CommandOption( "--solution" )]
        public string? SolutionId
        {
            get => this._solutionId;
            set
            {
                this._solutionId = value;
                this.NoDependencies = true;
            }
        }

        [Description(
            "Builds the solutions in their order and stops after the given solution. The value is the id, the alias, or the name with or without the extension, "
            + "as the `list-solutions` command shows them. Unlike --solution, the build is prepared, so the packages get a new version. The artifacts are not verified, "
            + "and a Public build does not accept this option." )]
        [CommandOption( "--to" )]
        public string? LastSolution { get; set; }

        /// <summary>
        /// Gets a value indicating whether the command builds only some solutions of the product, because of <see cref="SolutionId"/>
        /// or <see cref="LastSolution"/>.
        /// </summary>
        public bool IsPartialBuild => this.SolutionId != null || this.LastSolution != null;

        [Description( "Recursively builds any local dependency before building the current repo." )]
        [CommandOption( "--recursive" )]
        public bool Recursive { get; set; }

        [Description(
            "Does not build if there is already a build newer than the indicated date. This setting is used internally to implement --recursive, and should not be used manually." )]
        [CommandOption( "--if-older", IsHidden = true )]
        public long? DateTag { get; set; }

        [Description( "Does not sign the assemblies and packages" )]
        [CommandOption( "--no-sign" )]
        public bool NoSign { get; set; }

        [Description( "Creates a zip file with all artifacts" )]
        [CommandOption( "--zip" )]
        public bool CreateZip { get; set; }

        [Description( "Analyzes the test coverage while and after running the tests" )]
        [CommandOption( "--analyze-coverage" )]
        public bool AnalyzeCoverage { get; set; }

        // The following option is used e.g. when testing the LinqPad driver. It is not included by default because of 
        // performance of the normal build scenario.

        [Description( "Creates a directory with all packages of the current repo and all transitive dependencies." )]
        [CommandOption( "--consolidated" )]
        public bool CreateConsolidatedDirectory { get; set; }

        [Description(
            "An expression to filter the executed tests as specified at https://learn.microsoft.com/en-us/dotnet/core/testing/selective-unit-tests." )]
        [CommandOption( "--tests-filter" )]
        public string? TestsFilter { get; set; }

        [Description( "Does not clean the NuGet cache. By default, the cache is not cleaned locally, at it is cleaned on a build agent." )]
        [CommandOption( "--no-nuget-cache-cleanup" )]
        public bool NoNuGetCacheCleanup { get; set; }

        [Description( "Overrides the user name." )]
        [CommandOption( "--user" )]
        public string UserName { get; set; } = Environment.GetEnvironmentVariable( EnvironmentVariableNames.EngUserName ) ?? Environment.UserName;

        /// <summary>
        /// Determines whether an environment variable enables a boolean setting. The values <c>true</c> and <c>1</c> enable it,
        /// regardless of case. Any other value, and a variable that is not defined, leave it disabled.
        /// </summary>
        internal static bool IsEnabledByEnvironmentVariable( string name )
            => Environment.GetEnvironmentVariable( name )?.Trim().ToLowerInvariant() is "true" or "1";

        public BuildSettings WithIncludeTests( bool value )
        {
            var clone = (BuildSettings) this.MemberwiseClone();
            clone.IncludeTests = value;

            return clone;
        }

        public BuildSettings WithoutConcurrency()
        {
            var clone = (BuildSettings) this.MemberwiseClone();
            clone.NoConcurrency = true;

            return clone;
        }

        public BuildSettings WithoutLogo()
        {
            var clone = (BuildSettings) this.MemberwiseClone();
            clone.NoLogo = true;

            return clone;
        }

        public BuildSettings WithAdditionalProperties( ImmutableDictionary<string, string> properties )
        {
            if ( properties.IsEmpty )
            {
                return this;
            }

            var clone = (BuildSettings) this.MemberwiseClone();
            clone.Properties = clone.Properties.AddRange( properties );

            return clone;
        }

        public BuildSettings WithTestsFilter( string testsFilter )
        {
            var clone = (BuildSettings) this.MemberwiseClone();
            clone.TestsFilter = testsFilter;

            return clone;
        }

        /// <summary>
        /// Gets the versioning scheme of a build of a configuration of the product. A <see cref="BuildConfiguration.Public"/> build has
        /// a public version. A build of another configuration has a local version on a developer machine and, on the build server
        /// (with <see cref="BuildNumber"/>), the <see cref="BuildConfigurationInfo.VersionKind"/> of the configuration, a numbered
        /// version by default.
        /// </summary>
        public VersionSpec GetVersionSpec( Product product, BuildConfiguration configuration )
        {
            if ( configuration == BuildConfiguration.Public )
            {
                return new VersionSpec( VersionKind.Public );
            }

            if ( this.BuildNumber == null )
            {
                return new VersionSpec( VersionKind.Local );
            }

            return product.Configurations[configuration].VersionKind switch
            {
                VersionKind.Public => new VersionSpec( VersionKind.Public ),
                VersionKind.Local => new VersionSpec( VersionKind.Local ),
                _ => new VersionSpec( VersionKind.Numbered, this.BuildNumber.Value )
            };
        }
    }
}